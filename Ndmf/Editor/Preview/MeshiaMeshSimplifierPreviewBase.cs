#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using nadena.dev.ndmf.preview;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor.Preview
{
    internal abstract class MeshiaMeshSimplifierPreviewBase<TDerived> : IRenderFilter
        where TDerived : MeshiaMeshSimplifierPreviewBase<TDerived>
    {
        public static readonly Dictionary<Renderer, (int proxy, int simplified)> TriangleCountCache = new();
        private static readonly Dictionary<Renderer, Node> TriangleCountOwners = new();
        private static readonly Dictionary<Renderer, SourceMeshRevision> TriangleCountRevisions = new();
        private static readonly Dictionary<Renderer, (ulong H1, ulong H2)?> TriangleCountFingerprints = new();

        internal static bool IsEditorOnlyObserved(ComputeContext context, GameObject? obj)
        {
            if (obj == null) return false;
            var isEditorOnly = false;
            for (var t = obj.transform; t != null; t = t.parent)
            {
                if (context.Observe(t.gameObject, g => g != null && g.CompareTag("EditorOnly")))
                    isEditorOnly = true;
            }
            return isEditorOnly;
        }

        internal static bool TryGetCurrentTriangleCount(Renderer renderer, out (int proxy, int simplified) count)
        {
            count = default;
            if (renderer == null || !TriangleCountCache.TryGetValue(renderer, out count)) return false;
            if (TriangleCountRevisions.TryGetValue(renderer, out var recordedRevision) && recordedRevision.IsValid)
            {
                var liveRevision = SourceMeshRevision.Capture(RendererUtility.GetMesh(renderer));
                if (liveRevision != recordedRevision)
                {
                    InvalidateTriangleCount(renderer);
                    count = default;
                    return false;
                }
            }
            return true;
        }

        internal static void InvalidateTriangleCount(Renderer? renderer)
        {
            if (renderer == null) return;
            TriangleCountCache.Remove(renderer);
            TriangleCountOwners.Remove(renderer);
            TriangleCountRevisions.Remove(renderer);
            TriangleCountFingerprints.Remove(renderer);
        }

        internal static void InvalidateTriangleCountIfOwned(Renderer? renderer, object? expectedOwner)
        {
            if (renderer == null) return;
            if (expectedOwner != null &&
                TriangleCountOwners.TryGetValue(renderer, out var owner) &&
                !ReferenceEquals(owner, expectedOwner))
                return;
            InvalidateTriangleCount(renderer);
        }

        internal static void InvalidateTriangleCountIfStale(Renderer? renderer, (ulong H1, ulong H2)? currentFingerprint)
        {
            if (renderer == null || !TriangleCountCache.ContainsKey(renderer)) return;
            if (TriangleCountRevisions.TryGetValue(renderer, out var recordedRevision) && recordedRevision.IsValid)
            {
                var liveRevision = SourceMeshRevision.Capture(RendererUtility.GetMesh(renderer));
                if (liveRevision != recordedRevision)
                {
                    InvalidateTriangleCount(renderer);
                    return;
                }
            }
            if (currentFingerprint.HasValue &&
                TriangleCountFingerprints.TryGetValue(renderer, out var recordedFingerprint) &&
                recordedFingerprint.HasValue &&
                recordedFingerprint != currentFingerprint)
            {
                InvalidateTriangleCount(renderer);
            }
        }
        public static TogglablePreviewNode PreviewControlNode { get; } = TogglablePreviewNode.Create(
            () => typeof(TDerived).Name, qualifiedName: typeof(TDerived).FullName);
        private static readonly TogglablePreviewNode[] PreviewControlNodes = { PreviewControlNode };
        public IEnumerable<TogglablePreviewNode> GetPreviewControlNodes() => PreviewControlNodes;
        public bool IsEnabled(ComputeContext context) => context.Observe(PreviewControlNode.IsEnabled);
        public static bool IsEnabled() => PreviewControlNode.IsEnabled.Value;
        public abstract ImmutableList<RenderGroup> GetTargetGroups(ComputeContext context);

        Task<IRenderFilterNode> IRenderFilter.Instantiate(RenderGroup group,
            IEnumerable<(Renderer, Renderer)> proxyPairs, ComputeContext context)
            => Build(group, proxyPairs.ToArray(), context, null, RenderAspects.Everything);

        private async Task<IRenderFilterNode> Build(RenderGroup group, (Renderer, Renderer)[] pairs,
            ComputeContext context, Node? previous, RenderAspects changes)
        {
            var renderers = pairs.Select(p => p.Item1).ToArray();
            var request = PreviewActivity.Begin(renderers);
            Prepared? prepared = null;
            var outputs = new Dictionary<Renderer, Output>();
            using var cancellation = new CancellationTokenSource();
            using var subscription = context.InvokeOnInvalidate(cancellation, c => c.Cancel());
            try
            {
                var originals = new Mesh[pairs.Length];
                for (var i = 0; i < pairs.Length; i++)
                {
                    if (pairs[i].Item1 == null || pairs[i].Item2 == null ||
                        RendererUtility.GetMesh(pairs[i].Item2) is not { } originalMesh)
                    {
                        cancellation.Cancel();
                        cancellation.Token.ThrowIfCancellationRequested();
                    }
                    originals[i] = RendererUtility.GetRequiredMesh(pairs[i].Item2);
                }

                var settings = new Settings[pairs.Length];
                var publishers = new SliderMeasurementPublisher?[pairs.Length];
                var supportsCuts = new bool[pairs.Length];
                var originalMeshes = new Mesh?[pairs.Length];
                var originalRevisions = new SourceMeshRevision[pairs.Length];
                var originalFingerprints = new (ulong H1, ulong H2)?[pairs.Length];
                var proxyRevisions = new SourceMeshRevision[pairs.Length];
                var proxyFingerprints = new (ulong H1, ulong H2)?[pairs.Length];
                for (var i = 0; i < pairs.Length; i++)
                {
                    var (original, proxy) = pairs[i];
                    if (original is SkinnedMeshRenderer skinnedOriginal)
                        context.Observe(skinnedOriginal, r => ActiveBlendShapeWeights.FromRenderer(r), (a, b) => Equals(a, b));
                    var selected = IncludesRenderer(context, group, original);
                    MeshSimplificationTarget target;
                    MeshSimplifierOptions options;
                    BitArray? bones;
                    if (selected)
                    {
                        (target, options, bones) = QueryTarget(context, group, original, proxy);
                    }
                    else
                    {
                        // Resolve unselected sibling cut eligibility from the winning standalone or
                        // cascading configuration so mixed standalone/cascading previews match builds.
                        (target, options) = CutMeshPreparation.ResolveEffectiveSiblingConfig(
                            context.GetAvatarRoot(original.gameObject), original, originals[i], context);
                        bones = null;
                    }
                    options = NdmfPlugin.ResolvePreviewOptions(context, context.GetAvatarRoot(original.gameObject), original, options);
                    options = VisibilityCutProtection.Resolve(proxy, options, context);
                    settings[i] = new Settings(selected, target, options, bones);
                    supportsCuts[i] = CutMeshPreparation.Supports(target, options);

                    var originalMesh = RendererUtility.GetMesh(original);
                    originalMeshes[i] = originalMesh;
                    originalRevisions[i] = SourceMeshRevision.Capture(originalMesh);
                    originalFingerprints[i] = SourceMeshRevision.ComputeContentFingerprint(originalMesh);
                    proxyRevisions[i] = SourceMeshRevision.Capture(originals[i]);
                    proxyFingerprints[i] = originals[i] == originalMesh
                        ? originalFingerprints[i]
                        : SourceMeshRevision.ComputeContentFingerprint(originals[i]);
                }

                // Targets only change the stopping count. Cuts, layer proximity, sampled poses and overlap regions
                // remain valid until their observations, upstream geometry, visibility, pose, or per-renderer eligibility change.
                var usesLayerProximity = UsesLayerProximity(context, group);
                var usesPoseAwareJoints = UsesPoseAwareJoints(context, group);
                var excludedHair = new bool[pairs.Length];
                HashSet<Renderer>? unsafeObstacles = null;
                if (usesLayerProximity && pairs.Length > 0)
                {
                    var avatarRoot = pairs[0].Item1 != null ? context.GetAvatarRoot(pairs[0].Item1.gameObject) : null;
                    object? layerRoleContext = null;
                    for (var i = 0; i < pairs.Length; i++)
                    {
                        LayerProximityProtection.ObserveHairClassification(context, avatarRoot, renderers[i]);
                        excludedHair[i] = LayerProximityProtection.IsExcludedFromLayerProximity(
                            avatarRoot, renderers[i], ref layerRoleContext);
                    }
                    unsafeObstacles = LayerProximityProtection.CollectUnsafeObstacleRenderers(avatarRoot, context);
                }
                var activeObstacles = usesLayerProximity
                    ? renderers.Select((r, idx) => r != null && r.gameObject.activeInHierarchy && r.enabled &&
                        !RendererUtility.IsEditorOnlyInHierarchy(r.gameObject) &&
                        !excludedHair[idx] &&
                        !(unsafeObstacles != null && unsafeObstacles.Contains(r))).ToArray()
                    : Array.Empty<bool>();
                var needLayerMask = new bool[pairs.Length];
                var needPoseMask = new bool[pairs.Length];
                var needHairMask = new bool[pairs.Length];
                for (var i = 0; i < pairs.Length; i++)
                {
                    if (!settings[i].Selected || settings[i].Options.AllowUnsafeGeometry) continue;
                    // Check effective target kind (considering Protected Areas on non-FA-QEM algorithms).
                    var isFaQem = settings[i].Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount;
                    if (!isFaQem) continue;
                    needLayerMask[i] = usesLayerProximity && !excludedHair[i] && UsesLayerProximityForRenderer(context, group, renderers[i]);
                    needPoseMask[i] = usesPoseAwareJoints && UsesPoseAwareJointsForRenderer(context, group, renderers[i]);
                    needHairMask[i] = settings[i].Options.FaQem.Effective.PreserveHairStrands;
                }
                var anyHairStrands = needHairMask.Any(x => x);
                var hairOccluders = anyHairStrands
                    ? renderers.Select(r => r != null && r.gameObject.activeInHierarchy && r.enabled &&
                        !RendererUtility.IsEditorOnlyInHierarchy(r.gameObject)).ToArray()
                    : Array.Empty<bool>();
                var poses = pairs.Select(p => new Pose(p.Item2)).ToArray();
                if (previous != null && changes == 0 &&
                    previous.Inputs.CanReuse(renderers, originals, originalRevisions, originalFingerprints,
                        proxyRevisions, proxyFingerprints, supportsCuts, poses, usesLayerProximity, activeObstacles, usesPoseAwareJoints,
                        needLayerMask, needPoseMask, needHairMask, hairOccluders))
                    prepared = previous.Inputs.Retain();
                else prepared = new Prepared(pairs, originals, originalRevisions, originalFingerprints,
                    proxyRevisions, proxyFingerprints, supportsCuts, settings, poses, usesLayerProximity, activeObstacles, usesPoseAwareJoints,
                    needLayerMask, needPoseMask, needHairMask, hairOccluders);
                prepared.Context.Invalidates(context);

                var work = new List<int>();
                for (var i = 0; i < pairs.Length; i++)
                {
                    if (!settings[i].Selected) continue;
                    publishers[i] = CaptureMeasurementPublisher(context, group, renderers[i],
                        originalMeshes[i], prepared.OriginalRevisions[i], prepared.OriginalFingerprints[i]);
                    var setting = settings[i];
                    setting.Protection = DecimationMasks.Resolve(renderers[i], prepared.Inputs[i].Mesh, QueryMasks(context, group, renderers[i]), context);
                    setting.Target = DecimationMasks.SupportedTarget(setting.Target, prepared.Inputs[i].Mesh, setting.Protection);
                    if (setting.Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount)
                    {
                        setting.Options = CutOverlapProtection.ApplyResolved(setting.Options, prepared.Protections[i]);
                        var activeShapes = ActiveBlendShapeWeights.FromRenderer(pairs[i].Item2, prepared.Inputs[i].Mesh);
                        var layerLimits = needLayerMask[i] &&
                            prepared.LayerDeviationLimits != null && i < prepared.LayerDeviationLimits.Length
                            ? prepared.LayerDeviationLimits[i]
                            : null;
                        var fingerAvatarRoot = renderers[i] != null ? context.GetAvatarRoot(renderers[i].gameObject) : null;
                        var fingerLimits = !setting.Options.AllowUnsafeGeometry
                            ? FingerDeviationProtection.Calculate(
                                fingerAvatarRoot, renderers[i], prepared.Inputs[i].Mesh, setting.Options, context)
                            : null;
                        var combinedLimits = PerVertexDeviationLimits.CombineMin(layerLimits, fingerLimits);
                        var sampledPoses = !setting.Options.AllowUnsafeGeometry &&
                            (needPoseMask[i] || needHairMask[i]) &&
                            prepared.SampledPoses != null && i < prepared.SampledPoses.Length
                            ? prepared.SampledPoses[i]
                            : null;
                        var hairWeights = needHairMask[i] &&
                            prepared.HairImportanceWeights != null && i < prepared.HairImportanceWeights.Length
                            ? prepared.HairImportanceWeights[i]
                            : null;
                        setting.FaQemInputs = FaQemInputs.Normalize(
                            new FaQemInputs(activeShapes, combinedLimits, sampledPoses, hairWeights));
                        if (!setting.Options.AllowUnsafeGeometry && FaceBlendShapeProtection.ShouldApply(setting.Options))
                        {
                            var faceResult = FaceBlendShapeProtection.Calculate(
                                fingerAvatarRoot, renderers[i], prepared.Inputs[i].Mesh, setting.Options,
                                activeShapes, context, setting.Protection, boneSourceRenderer: pairs[i].Item2);
                            FaceBlendShapeProtection.ApplyResolved(ref setting.Options, ref setting.FaQemInputs, in faceResult);
                        }
                    }
                    settings[i] = setting;
                    if (previous != null && prepared == previous.Inputs && previous.Settings[i].Same(setting) &&
                        previous.Outputs.TryGetValue(renderers[i], out var cached))
                        outputs.Add(renderers[i], cached.Retain());
                    else work.Add(i);
                }

                // Limit peak native memory on cold previews. Outdated requests stop
                // scheduling further meshes and never publish stale triangle counts.
                var cursor = 0;
                bool IsInputDestroyed(int idx)
                    => renderers[idx] == null || prepared.Originals[idx] == null || prepared.Inputs[idx].Mesh == null;
                void ThrowIfDestroyedOrCancelled(int idx)
                {
                    if (IsInputDestroyed(idx)) cancellation.Cancel();
                    cancellation.Token.ThrowIfCancellationRequested();
                }
                async Task Worker()
                {
                    while (cursor < work.Count)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        var i = work[cursor++];
                        ThrowIfDestroyedOrCancelled(i);
                        var output = new Output(new Mesh());
                        outputs.Add(renderers[i], output);
                        var setting = settings[i];
                        if (setting.Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
                            setting.Target.Value < prepared.Inputs[i].Mesh.GetTriangleCount())
                        {
                            var replay = await WaitWithCancellation(prepared.GetReplay(i, setting), cancellation.Token);
                            ThrowIfDestroyedOrCancelled(i);
                            await replay.WriteAsync((int)setting.Target.Value, output.Mesh, cancellation.Token);
                        }
                        else
                        {
                            await MeshSimplifier.SimplifyAsyncInternal(prepared.Inputs[i].Mesh, setting.Target,
                                setting.Options, setting.Bones, output.Mesh, setting.Protection, useMeshUtility: true, cancellation.Token, setting.FaQemInputs);
                        }
                    }
                }
                await Task.WhenAll(Worker(), Worker());
                for (var i = 0; i < pairs.Length; i++)
                {
                    ThrowIfDestroyedOrCancelled(i);
                    if (!prepared.IsCurrent(i))
                    {
                        cancellation.Cancel();
                        cancellation.Token.ThrowIfCancellationRequested();
                    }
                }
                return new Node(this, group, renderers, prepared, settings, outputs, request, work.Count, publishers);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested ||
                renderers.Any(r => r == null) ||
                (prepared != null && (prepared.Originals.Any(m => m == null) || prepared.Inputs.Any(inp => inp.Mesh == null))))
            {
                foreach (var output in outputs.Values) output.Dispose();
                prepared?.Dispose();
                PreviewActivity.Finish(renderers, request);
                // NDMF treats faulted tasks as errors, and older versions do not
                // retire cancelled pipeline tasks. Complete the invalidated node
                // normally so it can advance to the newest request. Keep the last
                // displayed mesh where available instead of publishing partial work.
                return previous ?? (IRenderFilterNode)new RetryNode(this, group);
            }
            catch
            {
                foreach (var output in outputs.Values) output.Dispose();
                prepared?.Dispose();
                PreviewActivity.Finish(renderers, request);
                throw;
            }
        }

        private static async Task<T> WaitWithCancellation<T>(Task<T> task, CancellationToken cancellationToken)
        {
            if (task.IsCompleted || !cancellationToken.CanBeCanceled) return await task;
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => cancelled.TrySetResult(true)))
            {
                var finished = await Task.WhenAny(task, cancelled.Task);
                if (finished != task) cancellationToken.ThrowIfCancellationRequested();
            }
            return await task;
        }

        private static void PruneTriangleCountCache()
        {
            if (TriangleCountCache.Count < 64) return;
            List<Renderer>? dead = null;
            foreach (var key in TriangleCountCache.Keys)
            {
                if (key == null)
                {
                    dead ??= new List<Renderer>();
                    dead.Add(key!);
                }
            }
            if (dead == null) return;
            foreach (var key in dead)
            {
                TriangleCountCache.Remove(key);
                TriangleCountOwners.Remove(key);
                TriangleCountRevisions.Remove(key);
                TriangleCountFingerprints.Remove(key);
            }
        }

        protected virtual bool IncludesRenderer(ComputeContext context, RenderGroup group, Renderer original) => true;
        protected virtual bool UsesLayerProximity(ComputeContext context, RenderGroup group) => false;
        protected virtual bool UsesLayerProximityForRenderer(ComputeContext context, RenderGroup group, Renderer original) => false;
        protected virtual bool UsesPoseAwareJoints(ComputeContext context, RenderGroup group) => false;
        protected virtual bool UsesPoseAwareJointsForRenderer(ComputeContext context, RenderGroup group, Renderer original) => false;
        protected delegate IDisposable? SliderMeasurementPublisher(object owner, FaQemCountProfile? profile,
            Func<Task<FaQemCountProfile>> measureAsync, int sourceCount, int requested, int produced,
            Func<Task<FaQemCountProfile>>? measureRelaxedAsync, int[]? sourceSubMeshCounts);
        protected virtual SliderMeasurementPublisher? CaptureMeasurementPublisher(
            ComputeContext context, RenderGroup group, Renderer original,
            Mesh? originalMesh, SourceMeshRevision originalRevision, (ulong H1, ulong H2)? originalFingerprint) => null;
        protected virtual IReadOnlyList<DecimationMask>? QueryMasks(
            ComputeContext context, RenderGroup group, Renderer original) => DecimationMasks.Find(original, context);
        protected abstract (MeshSimplificationTarget, MeshSimplifierOptions, BitArray?) QueryTarget(
            ComputeContext context, RenderGroup group, Renderer original, Renderer proxy);

        private sealed class RetryNode : IRenderFilterNode
        {
            private readonly MeshiaMeshSimplifierPreviewBase<TDerived> owner;
            private readonly RenderGroup group;
            internal RetryNode(MeshiaMeshSimplifierPreviewBase<TDerived> owner, RenderGroup group)
            { this.owner = owner; this.group = group; }
            public RenderAspects WhatChanged => RenderAspects.Mesh;
            public Task<IRenderFilterNode> Refresh(IEnumerable<(Renderer, Renderer)> pairs, ComputeContext context, RenderAspects changes)
                => owner.Build(group, pairs.ToArray(), context, null, RenderAspects.Everything);
        }

        private struct Settings
        {
            internal readonly bool Selected;
            internal MeshSimplificationTarget Target;
            internal ProtectedVertexSelection? Protection;
            internal FaQemInputs? FaQemInputs;
            internal MeshSimplifierOptions Options;
            internal readonly BitArray? Bones;
            internal Settings(bool selected, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? bones)
            {
                Selected = selected; Target = target; Options = options; Protection = null; FaQemInputs = null;
                Bones = bones == null ? null : (BitArray)bones.Clone();
            }
            internal bool Same(Settings other) => Selected == other.Selected && Target == other.Target && SameOptions(other);
            internal bool SameOptions(Settings other) => Equals(Protection, other.Protection) && Equals(FaQemInputs, other.FaQemInputs) && Options == other.Options && (Bones == null ? other.Bones == null : other.Bones != null &&
                    Bones.Cast<bool>().SequenceEqual(other.Bones.Cast<bool>()));
        }

        private sealed class Pose
        {
            private readonly Matrix4x4 world;
            private readonly Matrix4x4[] bones;
            private readonly float[] weights;
            internal Pose(Renderer renderer)
            {
                world = renderer.localToWorldMatrix;
                if (renderer is SkinnedMeshRenderer skin)
                {
                    bones = skin.bones.Select(b => b == null ? default : b.localToWorldMatrix).ToArray();
                    var shapeCount = skin.sharedMesh != null ? skin.sharedMesh.blendShapeCount : 0;
                    weights = shapeCount > 0
                        ? Enumerable.Range(0, shapeCount).Select(skin.GetBlendShapeWeight).ToArray()
                        : Array.Empty<float>();
                }
                else { bones = Array.Empty<Matrix4x4>(); weights = Array.Empty<float>(); }
            }
            internal bool Same(Pose other) => world.Equals(other.world) && bones.SequenceEqual(other.bones) && weights.SequenceEqual(other.weights);
        }

        private sealed class Prepared : IDisposable
        {
            internal readonly ComputeContext Context = new("Meshia prepared cut geometry");
            internal readonly List<CutMeshPreparation> Inputs = new();
            internal readonly CutOverlapProtection.Protection[] Protections;
            internal readonly PerVertexDeviationLimits?[]? LayerDeviationLimits;
            internal readonly SampledPoseData?[]? SampledPoses;
            internal readonly PerVertexImportanceWeights?[]? HairImportanceWeights;
            internal readonly Mesh[] Originals;
            internal readonly SourceMeshRevision[] OriginalRevisions;
            internal readonly (ulong H1, ulong H2)?[] OriginalFingerprints;
            private readonly SourceMeshRevision[] proxyRevisions;
            private readonly (ulong H1, ulong H2)?[] proxyFingerprints;
            private readonly Renderer[] renderers;
            private readonly bool[] supportsCuts;
            private readonly Pose[] poses;
            private readonly bool usesLayerProximity;
            private readonly bool[] activeObstacles;
            private readonly bool usesPoseAwareJoints;
            private readonly bool[] layerComputedMask;
            private readonly bool[] poseComputedMask;
            private readonly bool[] hairComputedMask;
            private readonly bool[] hairOccluders;
            private readonly Dictionary<int, (Settings settings, Task<MeshSimplifier.FaQemReplay> task)> replays = new();
            private readonly CancellationTokenSource replayCancellation = new();
            private int references = 1;
            private int activeReplays;
            private bool disposed;
            internal Prepared((Renderer, Renderer)[] pairs, Mesh[] originals, SourceMeshRevision[] originalRevisions,
                (ulong H1, ulong H2)?[] originalFingerprints,
                SourceMeshRevision[] proxyRevisions, (ulong H1, ulong H2)?[] proxyFingerprints,
                bool[] supports, Settings[] settings, Pose[] poses, bool usesLayerProximity, bool[] activeObstacles, bool usesPoseAwareJoints,
                bool[] layerComputedMask, bool[] poseComputedMask, bool[] hairComputedMask, bool[] hairOccluders)
            {
                Originals = originals; OriginalRevisions = originalRevisions; OriginalFingerprints = originalFingerprints;
                this.proxyRevisions = proxyRevisions; this.proxyFingerprints = proxyFingerprints;
                supportsCuts = supports; this.poses = poses;
                this.usesLayerProximity = usesLayerProximity;
                this.activeObstacles = activeObstacles;
                this.usesPoseAwareJoints = usesPoseAwareJoints;
                this.layerComputedMask = layerComputedMask;
                this.poseComputedMask = poseComputedMask;
                this.hairComputedMask = hairComputedMask;
                this.hairOccluders = hairOccluders;
                renderers = pairs.Select(p => p.Item1).ToArray();
                try
                {
                    var anyHair = hairComputedMask.Any(x => x);
                    var observedTransforms = new HashSet<Transform>();
                    void ObserveParents(Transform transform)
                    {
                        for (var t = transform; t != null && observedTransforms.Add(t); t = t.parent) Context.Observe(t);
                    }
                    for (var i = 0; i < pairs.Length; i++)
                    {
                        var original = pairs[i].Item1;
                        Context.Observe(original); Context.Observe(originals[i]);
                        if (usesLayerProximity || anyHair)
                        {
                            Context.ActiveInHierarchy(original.gameObject);
                            Context.Observe(original, r => r != null && r.enabled);
                            IsEditorOnlyObserved(Context, original.gameObject);
                        }
                        if (anyHair)
                        {
                            var observedMats = new HashSet<Material>();
                            void ObserveMaterials(Material[]? materials)
                            {
                                if (materials == null) return;
                                for (var m = 0; m < materials.Length; m++)
                                {
                                    var mat = materials[m];
                                    if (mat != null && observedMats.Add(mat))
                                    {
                                        Context.Observe(mat, x => x != null && HairStrandProtection.IsOpaqueOccluderMaterial(x));
                                        Context.Observe(mat, x => x != null && HairStrandProtection.IsFrontFaceCulledMaterial(x));
                                    }
                                }
                            }
                            var mats = Context.Observe(
                                original,
                                r => r != null && r.sharedMaterials != null ? r.sharedMaterials : Array.Empty<Material>(),
                                (a, b) => a.SequenceEqual(b));
                            ObserveMaterials(mats);
                            // Also observe non-hidden proxy material assets swapped in by upstream preview filters.
                            var proxy = pairs[i].Item2;
                            if (proxy != null && proxy != original)
                            {
                                var proxyMats = proxy.sharedMaterials;
                                if (proxyMats != null)
                                {
                                    for (var m = 0; m < proxyMats.Length; m++)
                                    {
                                        var mat = proxyMats[m];
                                        if (mat != null && mat.hideFlags == HideFlags.None && observedMats.Add(mat))
                                        {
                                            Context.Observe(mat, x => x != null && HairStrandProtection.IsOpaqueOccluderMaterial(x));
                                            Context.Observe(mat, x => x != null && HairStrandProtection.IsFrontFaceCulledMaterial(x));
                                        }
                                    }
                                }
                            }
                        }
                        ObserveParents(original.transform);
                        if (original is SkinnedMeshRenderer skin)
                            foreach (var bone in skin.bones) if (bone != null) ObserveParents(bone);
                        Inputs.Add(CutMeshPreparation.Prepare(original, originals[i], settings[i].Target, settings[i].Options, Context));
                    }
                    var proxyRenderers = pairs.Select(p => p.Item2).ToArray();
                    var inputMeshes = Inputs.Select(p => p.Mesh).ToArray();
                    Protections = CutOverlapProtection.CalculateResolved(proxyRenderers, inputMeshes, originals);
                    if (usesLayerProximity && pairs.Length > 1 && layerComputedMask.Any(x => x))
                    {
                        LayerDeviationLimits = LayerProximityProtection.Calculate(
                            proxyRenderers, inputMeshes, layerComputedMask, activeObstacles);
                    }
                    if (anyHair)
                    {
                        HairImportanceWeights = HairStrandProtection.Calculate(
                            proxyRenderers, inputMeshes, hairComputedMask, hairOccluders);
                    }
                    var anyPose = usesPoseAwareJoints && poseComputedMask.Any(x => x);
                    if ((anyPose || anyHair) && pairs.Length > 0 && pairs[0].Item1 != null)
                    {
                        var avatarRoot = Context.GetAvatarRoot(pairs[0].Item1.gameObject);
                        var rigSnapshot = HumanoidPoseSampler.Capture(
                            avatarRoot,
                            Context,
                            includeHumanoid: anyPose,
                            includeSwinging: true);
                        if (rigSnapshot != null)
                        {
                            var sampled = new SampledPoseData?[pairs.Length];
                            for (var i = 0; i < pairs.Length; i++)
                            {
                                if (poseComputedMask[i])
                                {
                                    sampled[i] = rigSnapshot.BuildForRenderer(
                                        pairs[i].Item1,
                                        inputMeshes[i],
                                        maxPoses: hairComputedMask[i] ? 1 : int.MaxValue,
                                        swingingOnly: false);
                                }
                                else if (hairComputedMask[i])
                                {
                                    sampled[i] = rigSnapshot.BuildForRenderer(
                                        pairs[i].Item1,
                                        inputMeshes[i],
                                        maxPoses: 1,
                                        swingingOnly: true);
                                }
                            }
                            SampledPoses = sampled;
                        }
                    }
                }
                catch { Dispose(); throw; }
            }
            private static bool FingerprintsEqual((ulong H1, ulong H2)?[] a, (ulong H1, ulong H2)?[] b)
            {
                if (a.Length != b.Length) return false;
                for (var i = 0; i < a.Length; i++)
                {
                    if (a[i] != b[i]) return false;
                }
                return true;
            }
            private static bool CoversRequiredMask(bool[] computed, bool[] required)
            {
                if (computed.Length != required.Length) return false;
                for (var i = 0; i < required.Length; i++)
                {
                    if (required[i] && !computed[i]) return false;
                }
                return true;
            }
            private static bool MatchesPoseMask(bool[] computedPose, bool[] requiredPose, bool[] currentHair)
            {
                if (computedPose.Length != requiredPose.Length || computedPose.Length != currentHair.Length) return false;
                for (var i = 0; i < requiredPose.Length; i++)
                {
                    if (requiredPose[i] && !computedPose[i]) return false;
                    // Hair entries switch between combined (humanoid + swinging) and swinging-only poses
                    // when PoseAwareJointSimplification toggles, so require exact parity on hair slots.
                    if (currentHair[i] && computedPose[i] != requiredPose[i]) return false;
                }
                return true;
            }
            internal bool CanReuse(Renderer[] currentRenderers, Mesh[] originals,
                SourceMeshRevision[] currentOriginalRevisions, (ulong H1, ulong H2)?[] currentOriginalFingerprints,
                SourceMeshRevision[] currentProxyRevisions, (ulong H1, ulong H2)?[] currentProxyFingerprints,
                bool[] supports, Pose[] currentPoses, bool currentUsesLayerProximity, bool[] currentActiveObstacles, bool currentUsesPoseAwareJoints,
                bool[] currentNeedLayerMask, bool[] currentNeedPoseMask, bool[] currentNeedHairMask, bool[] currentHairOccluders) =>
                !Context.IsInvalidated && usesLayerProximity == currentUsesLayerProximity &&
                usesPoseAwareJoints == currentUsesPoseAwareJoints &&
                CoversRequiredMask(layerComputedMask, currentNeedLayerMask) &&
                MatchesPoseMask(poseComputedMask, currentNeedPoseMask, currentNeedHairMask) &&
                hairComputedMask.SequenceEqual(currentNeedHairMask) &&
                hairOccluders.SequenceEqual(currentHairOccluders) &&
                activeObstacles.SequenceEqual(currentActiveObstacles) &&
                renderers.SequenceEqual(currentRenderers) &&
                Originals.SequenceEqual(originals) && OriginalRevisions.SequenceEqual(currentOriginalRevisions) &&
                FingerprintsEqual(OriginalFingerprints, currentOriginalFingerprints) &&
                proxyRevisions.SequenceEqual(currentProxyRevisions) &&
                FingerprintsEqual(proxyFingerprints, currentProxyFingerprints) &&
                supportsCuts.SequenceEqual(supports) &&
                poses.Length == currentPoses.Length && poses.Select((p, i) => p.Same(currentPoses[i])).All(same => same);
            internal bool IsCurrent(int index)
            {
                if (index < 0 || index >= renderers.Length || Context.IsInvalidated) return false;
                var renderer = renderers[index];
                var proxyMesh = Originals[index];
                if (renderer == null || proxyMesh == null || index >= Inputs.Count || Inputs[index].Mesh == null)
                    return false;
                var recordedOriginalRevision = OriginalRevisions[index];
                if (recordedOriginalRevision.IsValid &&
                    SourceMeshRevision.Capture(RendererUtility.GetMesh(renderer)) != recordedOriginalRevision)
                    return false;
                var recordedProxyRevision = proxyRevisions[index];
                if (recordedProxyRevision.IsValid &&
                    SourceMeshRevision.Capture(proxyMesh) != recordedProxyRevision)
                    return false;
                return true;
            }
            internal Task<MeshSimplifier.FaQemReplay> GetReplay(int index, Settings settings)
            {
                if (replays.TryGetValue(index, out var entry) && entry.settings.SameOptions(settings) &&
                    !entry.task.IsFaulted && !entry.task.IsCanceled)
                    return entry.task;
                var inputMesh = Inputs[index].Mesh;
                if (inputMesh == null || references <= 0 || replayCancellation.IsCancellationRequested)
                    return Task.FromCanceled<MeshSimplifier.FaQemReplay>(new CancellationToken(true));
                var task = TrackReplayAsync(MeshSimplifier.PrepareFaQemReplayAsync(inputMesh, settings.Options, settings.Bones, settings.Protection, replayCancellation.Token, useMeshUtility: true, settings.FaQemInputs));
                replays[index] = (settings, task);
                return task;
            }
            internal Task<MeshSimplifier.FaQemReplay> GetRelaxedReplay(int index, Settings settings)
            {
                var inputMesh = Inputs[index].Mesh;
                if (inputMesh == null || references <= 0 || replayCancellation.IsCancellationRequested)
                    return Task.FromCanceled<MeshSimplifier.FaQemReplay>(new CancellationToken(true));
                var relaxedOptions = settings.Options;
                var faQem = relaxedOptions.FaQem.Effective;
                faQem.AllowRelaxedFallback = true;
                relaxedOptions.FaQem = faQem;
                return TrackReplayAsync(MeshSimplifier.PrepareFaQemReplayAsync(inputMesh, relaxedOptions, settings.Bones, settings.Protection, replayCancellation.Token, useMeshUtility: true, settings.FaQemInputs));
            }
            private async Task<MeshSimplifier.FaQemReplay> TrackReplayAsync(Task<MeshSimplifier.FaQemReplay> replayTask)
            {
                activeReplays++;
                try
                {
                    return await replayTask;
                }
                finally
                {
                    activeReplays--;
                    TryFinalizeDispose();
                }
            }
            internal Prepared Retain() { references++; return this; }
            internal FaQemCountProfile? CompletedProfile(int index, Settings settings) =>
                replays.TryGetValue(index, out var entry) && entry.settings.SameOptions(settings) &&
                entry.task.Status == TaskStatus.RanToCompletion ? entry.task.Result.Counts : null;
            public void Dispose()
            {
                if (--references != 0) return;
                replayCancellation.Cancel();
                Context.Invalidate();
                TryFinalizeDispose();
            }
            private void TryFinalizeDispose()
            {
                if (disposed || references > 0 || activeReplays > 0) return;
                disposed = true;
                replayCancellation.Dispose();
                foreach (var input in Inputs) input.Dispose();
            }
        }

        private sealed class Output : IDisposable
        {
            internal readonly Mesh Mesh;
            private int references = 1;
            internal Output(Mesh mesh) => Mesh = mesh;
            internal Output Retain() { references++; return this; }
            public void Dispose() { if (--references == 0 && Mesh != null) UnityEngine.Object.DestroyImmediate(Mesh); }
        }

        private sealed class Node : IRenderFilterNode
        {
            private readonly MeshiaMeshSimplifierPreviewBase<TDerived> owner;
            private readonly RenderGroup group;
            private readonly Renderer[] renderers;
            internal readonly Prepared Inputs;
            internal readonly Settings[] Settings;
            internal readonly Dictionary<Renderer, Output> Outputs;
            private readonly long request;
            internal readonly int RecomputedMeshes;
            private bool disposed;
            private bool displayed;
            private readonly SliderMeasurementPublisher?[] publishers;
            private readonly List<IDisposable> measurements = new();
            internal Node(MeshiaMeshSimplifierPreviewBase<TDerived> owner, RenderGroup group, Renderer[] renderers,
                Prepared inputs, Settings[] settings, Dictionary<Renderer, Output> outputs, long request, int recomputed,
                SliderMeasurementPublisher?[] publishers)
            {
                this.owner = owner; this.group = group; this.renderers = renderers;
                Inputs = inputs; Settings = settings; Outputs = outputs; this.request = request; RecomputedMeshes = recomputed;
                this.publishers = publishers;
            }
            public RenderAspects WhatChanged => RenderAspects.Mesh;
            public Task<IRenderFilterNode> Refresh(IEnumerable<(Renderer, Renderer)> pairs, ComputeContext context, RenderAspects changes)
                => owner.Build(group, pairs.ToArray(), context, this, changes);
            public void OnFrame(Renderer original, Renderer proxy)
            {
                if (original != null && proxy != null && Outputs.TryGetValue(original, out var output) && output.Mesh != null)
                    RendererUtility.SetMesh(proxy, output.Mesh);
            }
            public void OnFrameGroup()
            {
                if (displayed) return;
                displayed = true;
                PruneTriangleCountCache();
                for (var i = 0; i < renderers.Length; i++)
                {
                    var renderer = renderers[i];
                    if (renderer == null || !Outputs.TryGetValue(renderer, out var output) || output.Mesh == null) continue;
                    if (!Inputs.IsCurrent(i))
                    {
                        InvalidateTriangleCountIfOwned(renderer, this);
                        continue;
                    }
                    var originalMesh = Inputs.Originals[i];
                    var inputMesh = Inputs.Inputs[i].Mesh;
                    var recordedOriginalRevision = Inputs.OriginalRevisions[i];
                    var recordedOriginalFingerprint = Inputs.OriginalFingerprints[i];
                    var simplifiedCount = output.Mesh.GetTriangleCount();
                    TriangleCountCache[renderer] = (originalMesh.GetTriangleCount(), simplifiedCount);
                    TriangleCountOwners[renderer] = this;
                    TriangleCountRevisions[renderer] = recordedOriginalRevision;
                    TriangleCountFingerprints[renderer] = recordedOriginalFingerprint;
                    var index = i;
                    Func<Task<FaQemCountProfile>>? measureRelaxed =
                        Settings[i].Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
                        !Settings[i].Options.AllowUnsafeGeometry &&
                        !Settings[i].Options.FaQem.Effective.AllowRelaxedFallback
                            ? () => MeasureRelaxedProfileAsync(index)
                            : null;
                    if (publishers[i]?.Invoke(this, Inputs.CompletedProfile(i, Settings[i]), () => MeasureProfileAsync(index),
                        inputMesh.GetTriangleCount(), (int)Settings[i].Target.Value, simplifiedCount, measureRelaxed,
                        DecimationMasks.GetSubMeshTriangleCounts(inputMesh)) is { } measurement)
                        measurements.Add(measurement);
                }
                PreviewActivity.Finish(renderers, request);
            }
            private async Task<FaQemCountProfile> MeasureProfileAsync(int index)
            {
                if (disposed) throw new ObjectDisposedException(nameof(Node));
                if (!Inputs.IsCurrent(index)) throw new OperationCanceledException();
                // A full-detail mesh does not need a reduction sequence until its
                // slider is lowered. Retain the prepared source while that job runs,
                // even if its preview node is replaced or the inspector is closed.
                var inputs = Inputs.Retain();
                try
                {
                    var replay = await inputs.GetReplay(index, Settings[index]);
                    if (disposed || !inputs.IsCurrent(index)) throw new OperationCanceledException();
                    return replay.Counts;
                }
                finally { inputs.Dispose(); }
            }
            private async Task<FaQemCountProfile> MeasureRelaxedProfileAsync(int index)
            {
                if (disposed) throw new ObjectDisposedException(nameof(Node));
                if (!Inputs.IsCurrent(index)) throw new OperationCanceledException();
                var inputs = Inputs.Retain();
                try
                {
                    var replay = await inputs.GetRelaxedReplay(index, Settings[index]);
                    if (disposed || !inputs.IsCurrent(index)) throw new OperationCanceledException();
                    return replay.Counts;
                }
                finally { inputs.Dispose(); }
            }
            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                foreach (var renderer in renderers)
                {
                    if (renderer != null && TriangleCountOwners.TryGetValue(renderer, out var owner) && owner == this)
                    {
                        TriangleCountOwners.Remove(renderer);
                        TriangleCountCache.Remove(renderer);
                        TriangleCountRevisions.Remove(renderer);
                        TriangleCountFingerprints.Remove(renderer);
                    }
                }
                foreach (var measurement in measurements) measurement.Dispose();
                foreach (var output in Outputs.Values) output.Dispose();
                Inputs.Dispose();
                PreviewActivity.Finish(renderers, request);
            }
        }
    }
}
