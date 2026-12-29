#nullable enable
#if ENABLE_MODULAR_AVATAR

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using nadena.dev.ndmf.preview;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor.Preview
{
    internal class MeshiaCascadingAvatarMeshSimplifierPreview : MeshiaMeshSimplifierPreviewBase<MeshiaCascadingAvatarMeshSimplifierPreview>
    {
        private static readonly Dictionary<(MeshiaCascadingAvatarMeshSimplifier, int), SliderMeasurement> SliderMeasurements = new();
        private static readonly Dictionary<(MeshiaCascadingAvatarMeshSimplifier, int), int> SliderPublicationVersions = new();

        internal static int GetPublicationVersion(MeshiaCascadingAvatarMeshSimplifier? component, int index)
            => component != null && SliderPublicationVersions.TryGetValue((component, index), out var version) ? version : 0;

        private static void PrunePublicationVersions()
        {
            if (SliderPublicationVersions.Count < 64) return;
            List<(MeshiaCascadingAvatarMeshSimplifier, int)>? dead = null;
            foreach (var key in SliderPublicationVersions.Keys)
            {
                if (key.Item1 == null)
                {
                    dead ??= new List<(MeshiaCascadingAvatarMeshSimplifier, int)>();
                    dead.Add(key);
                }
            }
            if (dead == null) return;
            foreach (var key in dead) SliderPublicationVersions.Remove(key);
        }

        // Managed count curves only: no preview mesh or native allocation escapes its node.
        private sealed class SliderMeasurement : IDisposable
        {
            internal readonly Renderer OriginalRenderer;
            internal readonly object? Owner;
            internal readonly MeasuredMeshResponse Response;
            internal readonly Func<bool> IsCurrent;
            private readonly (MeshiaCascadingAvatarMeshSimplifier, int) key;
            internal SliderMeasurement((MeshiaCascadingAvatarMeshSimplifier, int) key, Renderer originalRenderer, object? owner,
                MeasuredMeshResponse response, Func<bool> isCurrent)
            { this.key = key; OriginalRenderer = originalRenderer; Owner = owner; Response = response; IsCurrent = isCurrent; }
            public void Dispose()
            {
                if (SliderMeasurements.TryGetValue(key, out var current) && current == this) SliderMeasurements.Remove(key);
                Response.Dispose();
            }
        }

        internal static bool TryGetSliderMeasurement(MeshiaCascadingAvatarMeshSimplifier component, int index,
            out MeasuredMeshResponse response)
            => TryGetSliderMeasurement(component, index, out response, verifyContentFingerprint: false, precomputedFingerprint: null);

        internal static bool TryGetSliderMeasurement(
            MeshiaCascadingAvatarMeshSimplifier component,
            int index,
            out MeasuredMeshResponse response,
            bool verifyContentFingerprint,
            (ulong H1, ulong H2)? precomputedFingerprint = null)
        {
            response = null!;
            if (!IsEnabled() || component == null || index < 0 || index >= component.Entries.Count ||
                !SliderMeasurements.TryGetValue((component, index), out var measurement))
                return false;
            var entry = component.Entries[index];
            var renderer = entry.GetTargetRenderer(component);
            var uncutSource = renderer != null ? RendererUtility.GetMesh(renderer) : null;
            var refPath = entry.RendererObjectReference.referencePath ?? string.Empty;
            var sameRenderer = renderer != null && measurement.OriginalRenderer == renderer;
            var resolvedFingerprint = precomputedFingerprint;
            if (verifyContentFingerprint && !resolvedFingerprint.HasValue && sameRenderer &&
                measurement.Response.SourceFingerprint.HasValue &&
                measurement.Response.MatchesIdentity(renderer, uncutSource, refPath, verifyContentFingerprint: false))
            {
                resolvedFingerprint = SourceMeshRevision.ComputeContentFingerprint(uncutSource);
            }
            var identityMatches = measurement.Response.MatchesIdentity(
                renderer, uncutSource, refPath, verifyContentFingerprint, resolvedFingerprint);
            if (!identityMatches)
            {
                if (sameRenderer)
                {
                    measurement.Dispose();
                    InvalidateTriangleCountIfOwned(measurement.OriginalRenderer, measurement.Owner);
                    InvalidateTriangleCountIfStale(measurement.OriginalRenderer, resolvedFingerprint);
                    CutMeshPreparation.Invalidate(measurement.OriginalRenderer);
                }
                return false;
            }
            if (!measurement.IsCurrent())
            {
                return false;
            }
            response = measurement.Response;
            return true;
        }

        private static bool SameEntry(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry a,
            string aMasks,
            MeshiaCascadingAvatarMeshSimplifierRendererEntry b,
            string bMasks)
            => aMasks == bMasks &&
               (a with { ProtectedAreas = null!, ProtectionCycleBackup = default })
                   .Equals(b with { ProtectedAreas = null!, ProtectionCycleBackup = default });

        protected override SliderMeasurementPublisher? CaptureMeasurementPublisher(
            ComputeContext context, RenderGroup group, Renderer original,
            Mesh? originalMesh, SourceMeshRevision originalRevision, (ulong H1, ulong H2)? originalFingerprint)
        {
            var (component, index) = group.GetData<(MeshiaCascadingAvatarMeshSimplifier, int)>();
            if (index < 0) (component, index) = FindGroupedTarget(context, original);
            if (component == null || index < 0 || index >= component.Entries.Count ||
                component.Entries[index].Algorithm != MeshiaCascadingSimplificationAlgorithm.FaQem) return null;
            var entry = component.Entries[index];
            if (originalMesh == null || !originalRevision.IsValid) return null;
            var originalRefPath = entry.RendererObjectReference.referencePath ?? string.Empty;
            var snapshot = entry with { TargetTriangleCount = 0, CutBudgetVersion = 0, Fixed = false, ProtectedAreas = null!, ProtectionCycleBackup = default };
            var snapshotMasks = DecimationMasks.ContentSignature(entry.ProtectedAreas);
            var snapshotAvoidLayerClipping = component.AvoidLayerClipping;
            var snapshotPoseAwareJoints = component.PoseAwareJointSimplification;
            bool Current()
            {
                if (component == null || original == null || originalMesh == null || context.IsInvalidated ||
                    !component.isActiveAndEnabled || index >= component.Entries.Count ||
                    component.AvoidLayerClipping != snapshotAvoidLayerClipping ||
                    component.PoseAwareJointSimplification != snapshotPoseAwareJoints)
                    return false;
                var current = component.Entries[index];
                if (current.GetTargetRenderer(component) != original) return false;
                var liveMesh = RendererUtility.GetMesh(original);
                if (liveMesh != originalMesh || SourceMeshRevision.Capture(liveMesh) != originalRevision)
                    return false;
                return SameEntry(snapshot, snapshotMasks,
                    current with { TargetTriangleCount = 0, CutBudgetVersion = 0, Fixed = false, ProtectionCycleBackup = default },
                    DecimationMasks.ContentSignature(current.ProtectedAreas));
            }
            return (owner, profile, measureAsync, source, requested, produced, measureRelaxedAsync, sourceSubMeshCounts) =>
            {
                if (!Current())
                {
                    var liveMesh = original != null ? RendererUtility.GetMesh(original) : null;
                    if (liveMesh != originalMesh || SourceMeshRevision.Capture(liveMesh) != originalRevision)
                        InvalidateTriangleCountIfOwned(original, owner);
                    return null;
                }
                int Evaluate(int count) => profile != null && profile.TryGetOutput(count, out var output) ? output
                    : throw new InvalidOperationException("Preview counts must be measured asynchronously.");
                var response = new MeasuredMeshResponse(
                    index, source, requested, produced, Evaluate,
                    countProfile: profile,
                    measureProfileAsync: measureAsync,
                    rendererInstanceId: original.GetInstanceID(),
                    sourceMeshInstanceId: originalMesh.GetInstanceID(),
                    rendererReferencePath: originalRefPath,
                    sourceMeshRevision: originalRevision,
                    sourceMeshFingerprint: originalFingerprint,
                    enforcesProtectionFloor: !entry.DisableProtections && !entry.Options.AllowUnsafeGeometry,
                    measureRelaxedProfileAsync: measureRelaxedAsync,
                    sourceSubMeshCounts: sourceSubMeshCounts);
                var measurement = new SliderMeasurement((component, index), original, owner, response, Current);
                SliderMeasurements[(component, index)] = measurement;
                PrunePublicationVersions();
                SliderPublicationVersions[(component, index)] = GetPublicationVersion(component, index) + 1;
                return measurement;
            };
        }

        internal static RenderGroup CreateRenderGroup(Renderer renderer,
            MeshiaCascadingAvatarMeshSimplifier component, int index)
        {
#if ENABLE_NDMF_EXPLICIT_RENDER_GROUP_EQUALITY
            // Match the legacy tuple equality: component identity plus entry index.
            return RenderGroup.For(renderer).WithData((component, index),
                EqualityComparer<(MeshiaCascadingAvatarMeshSimplifier, int)>.Default);
#else
            // NDMF before 1.13 does not expose the explicit-comparer overload.
            return RenderGroup.For(renderer).WithData((component, index));
#endif
        }

        public override ImmutableList<RenderGroup> GetTargetGroups(ComputeContext context)
        {
            var groups = new List<RenderGroup>();
            foreach (var root in context.GetAvatarRoots())
            {
                if (root == null || context.ActiveInHierarchy(root) is false) continue;
                var components = context.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(root, true)
                    .Where(c => context.ActiveAndEnabled(c))
                    .OrderByDescending(c => CutMeshPreparation.GetScopeDepth(c.transform.parent))
                    .ToArray();
                if (components.Length == 0) continue;

                var candidateRenderers = context.GetComponentsInChildren<Renderer>(root, true);
                var rendererList = new List<Renderer>(candidateRenderers.Length);
                foreach (var r in candidateRenderers)
                {
                    if (r == null || r is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                    if (IsEditorOnlyObserved(context, r.gameObject)) continue;
                    // Observe mesh assignment before filtering so an empty renderer that later receives a mesh invalidates group discovery.
                    context.Observe(r);
                    if (r is MeshRenderer)
                    {
                        var mf = context.GetComponent<MeshFilter>(r.gameObject);
                        if (mf != null) context.Observe(mf);
                    }
                    var m = RendererUtility.GetMesh(r);
                    if (m == null) continue;
                    context.Observe(m);
                    if (m.GetTriangleCount() > 0) rendererList.Add(r);
                }
                var renderers = rendererList.ToArray();
                var hasLayerProximity = components.Any(c => context.Observe(c, x => x != null && x.AvoidLayerClipping));
                var hasHairStrands = components.Any(c => context.Observe(c, x =>
                    x != null && x.Entries.Any(e => e.Enabled && !e.DisableProtections &&
                        e.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem &&
                        !e.Options.AllowUnsafeGeometry && e.Options.FaQem.Effective.PreserveHairStrands)));
                var hasCuts = false;
                foreach (var renderer in renderers)
                {
                    var mesh = RendererUtility.GetRequiredMesh(renderer);
                    if (CutMeshPreparation.HasCuts(renderer, mesh,
                        new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = mesh.GetTriangleCount() },
                        MeshSimplifierOptions.Default, context))
                    {
                        hasCuts = true;
                        break;
                    }
                }
                if (hasCuts || hasLayerProximity || hasHairStrands)
                {
#if ENABLE_NDMF_EXPLICIT_RENDER_GROUP_EQUALITY
                    groups.Add(RenderGroup.For(renderers).WithData((components[0], -1),
                        EqualityComparer<(MeshiaCascadingAvatarMeshSimplifier, int)>.Default));
#else
                    groups.Add(RenderGroup.For(renderers).WithData((components[0], -1)));
#endif
                    continue;
                }
                var claimedRenderers = new HashSet<Renderer>();
                foreach (var component in components)
                {
                    var targetCount = context.Observe(component, c => c != null ? c.Entries.Count : 0);
                    for (int i = 0; i < targetCount; i++)
                    {
                        var index = i;
                        var targetEnabled = context.Observe(component, c => c != null && index < c.Entries.Count && c.Entries[index].IsValid(c) && c.Entries[index].Enabled);
                        if (!targetEnabled) continue;

                        var renderer = component.Entries[index].GetTargetRenderer(component)!;
                        if (!claimedRenderers.Add(renderer)) continue;
                        groups.Add(CreateRenderGroup(renderer, component, index));
                    }
                }
            }
            return groups.ToImmutableList();
        }

        private static (MeshiaCascadingAvatarMeshSimplifier?, int) FindGroupedTarget(ComputeContext context, Renderer renderer)
        {
            if (renderer == null) return (null, -1);
            var root = context.GetAvatarRoot(renderer.gameObject);
            if (root == null) return (null, -1);
            MeshiaCascadingAvatarMeshSimplifier? bestComp = null;
            var bestIndex = -1;
            var bestDepth = -1;
            foreach (var component in context.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(root, true))
            {
                if (!context.ActiveAndEnabled(component)) continue;
                context.Observe(component);
                var depth = CutMeshPreparation.GetScopeDepth(component.transform.parent);
                if (depth <= bestDepth) continue;
                var index = component.Entries.FindIndex(e => e.Enabled && e.IsValid(component) && e.GetTargetRenderer(component) == renderer);
                if (index >= 0)
                {
                    bestComp = component;
                    bestIndex = index;
                    bestDepth = depth;
                }
            }
            return (bestComp, bestIndex);
        }

        protected override bool IncludesRenderer(ComputeContext context, RenderGroup group, Renderer original)
            => group.GetData<(MeshiaCascadingAvatarMeshSimplifier, int)>().Item2 >= 0 || FindGroupedTarget(context, original).Item2 >= 0;

        protected override bool UsesLayerProximity(ComputeContext context, RenderGroup group)
        {
            var (component, _) = group.GetData<(MeshiaCascadingAvatarMeshSimplifier, int)>();
            if (component == null) return false;
            var root = context.GetAvatarRoot(component.gameObject);
            if (root == null) return context.Observe(component, c => c != null && c.AvoidLayerClipping);
            foreach (var c in context.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(root, true))
            {
                if (context.ActiveAndEnabled(c) && context.Observe(c, x => x != null && x.AvoidLayerClipping))
                    return true;
            }
            return false;
        }

        protected override bool UsesLayerProximityForRenderer(ComputeContext context, RenderGroup group, Renderer original)
        {
            var (component, index) = group.GetData<(MeshiaCascadingAvatarMeshSimplifier, int)>();
            if (index < 0) (component, index) = FindGroupedTarget(context, original);
            if (component == null || index < 0 || index >= component.Entries.Count) return false;
            return context.Observe(component, c => c != null && c.AvoidLayerClipping) &&
                   !component.Entries[index].DisableProtections;
        }

        protected override bool UsesPoseAwareJoints(ComputeContext context, RenderGroup group)
        {
            var (component, _) = group.GetData<(MeshiaCascadingAvatarMeshSimplifier, int)>();
            if (component == null) return false;
            var root = context.GetAvatarRoot(component.gameObject);
            if (root == null) return context.Observe(component, c => c != null && c.PoseAwareJointSimplification);
            foreach (var c in context.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(root, true))
            {
                if (context.ActiveAndEnabled(c) && context.Observe(c, x => x != null && x.PoseAwareJointSimplification))
                    return true;
            }
            return false;
        }

        protected override bool UsesPoseAwareJointsForRenderer(ComputeContext context, RenderGroup group, Renderer original)
        {
            var (component, index) = group.GetData<(MeshiaCascadingAvatarMeshSimplifier, int)>();
            if (index < 0) (component, index) = FindGroupedTarget(context, original);
            if (component == null || index < 0 || index >= component.Entries.Count) return false;
            return context.Observe(component, c => c != null && c.PoseAwareJointSimplification) &&
                   !component.Entries[index].DisableProtections;
        }

        protected override IReadOnlyList<DecimationMask>? QueryMasks(ComputeContext context, RenderGroup group, Renderer original)
        {
            var (component, index) = group.GetData<(MeshiaCascadingAvatarMeshSimplifier, int)>();
            if (index < 0) (component, index) = FindGroupedTarget(context, original);
            if (component == null || index < 0) return null;
            context.Observe(component, c => c != null && index < c.Entries.Count ? DecimationMasks.Configuration(c.Entries[index].ProtectedAreas) : "");
            return index < component.Entries.Count ? component.Entries[index].ProtectedAreas : null;
        }

        protected override (MeshSimplificationTarget, MeshSimplifierOptions, BitArray?) QueryTarget(ComputeContext context, RenderGroup group, Renderer original, Renderer proxy)
        {
            var data = group.GetData<(MeshiaCascadingAvatarMeshSimplifier, int)>();
            var component = data.Item1;
            var index = data.Item2;
            if (index < 0)
            {
                var resolved = FindGroupedTarget(context, original);
                component = resolved.Item1!; index = resolved.Item2;
            }

            var observed = context.Observe(component,
                c => c != null && index < c.Entries.Count
                    ? ((MeshiaCascadingAvatarMeshSimplifierRendererEntry?)(c.Entries[index] with { ProtectedAreas = null!, ProtectionCycleBackup = default }), DecimationMasks.Configuration(c.Entries[index].ProtectedAreas))
                    : ((MeshiaCascadingAvatarMeshSimplifierRendererEntry?)null, ""),
                (a, b) => a.Item2 == b.Item2 && (ReferenceEquals(a.Item1, b.Item1) || (a.Item1 != null && a.Item1.Equals(b.Item1))));
            var cascadingTarget = observed.Item1;
            var proxyMesh = RendererUtility.GetRequiredMesh(proxy);
            if (cascadingTarget == null)
            {
                return (new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = proxyMesh.GetTriangleCount()
                }, MeshSimplifierOptions.Default, null);
            }
            var target = cascadingTarget.CreateTarget(proxyMesh.GetTriangleCount());

            var avatarRoot = context.GetAvatarRoot(original.gameObject);
            Transform[]? mappedBones = null;
            if (original is SkinnedMeshRenderer skinned)
            {
                context.Observe(skinned, r => r.bones, (a, b) => a.SequenceEqual(b));
                mappedBones = AutomaticJointProtection.MapClothingBones(avatarRoot, skinned.bones, context);
            }
            if (avatarRoot != null)
            {
                var animator = context.GetComponent<Animator>(avatarRoot);
                if (animator != null)
                {
                    context.Observe(animator);
                    if (animator.avatar != null) context.Observe(animator.avatar);
                }
            }
            var preserveBorderEdgeBoneIndices = MeshiaCascadingAvatarMeshSimplifier.GetPreserveBorderEdgesBoneIndices(avatarRoot, component, cascadingTarget, mappedBones);
            return (target, MeshiaCascadingAvatarMeshSimplifier.GetJointProtectionOptions(avatarRoot, component, cascadingTarget, mappedBones), preserveBorderEdgeBoneIndices);
        }
    }
}

#endif
