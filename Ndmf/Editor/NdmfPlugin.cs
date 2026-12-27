#nullable enable
using MeshiaKai.MeshSimplification.Ndmf.Editor.Preview;
using nadena.dev.ndmf;
using nadena.dev.ndmf.preview;
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Pool;

[assembly: ExportsPlugin(typeof(MeshiaKai.MeshSimplification.Ndmf.Editor.NdmfPlugin))]

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
#if ENABLE_NDMF_PLATFORM
    [RunsOnAllPlatforms]
#endif
    internal sealed class NdmfPlugin : Plugin<NdmfPlugin>
    {
        // Analysis subscribes only while building its own transient avatar clone.
        internal static event System.Action<GameObject, Renderer, Mesh, MeshSimplificationTarget,
            MeshSimplifierOptions, BitArray?, Mesh, FaQemCountProfile?, ProtectedVertexSelection?, FaQemInputs?>? MeshMeasured;
        internal static AnalysisBuildSession? ActiveAnalysisSession;

        // Scoped to one Analyze Build run so verification builds clone unchanged
        // simplified meshes directly (~1 ms) while keeping fresh assets isolated.
        internal sealed class AnalysisBuildSession : IDisposable
        {
            internal sealed class OutputKey : IEquatable<OutputKey>
            {
                private readonly MeshContentFingerprint fullHash;
                private readonly MeshSimplificationTarget target;
                private readonly FaQemReplayCache.Key replayKey;
                private readonly int hash;

                internal OutputKey(
                    MeshContentFingerprint fullHash,
                    MeshSimplificationTarget target,
                    in MeshSimplifierOptions options,
                    BitArray? preserveBones,
                    ProtectedVertexSelection? protection,
                    FaQemInputs? faQemInputs = null,
                    ulong blendShapeDeltaHash = 0UL)
                {
                    this.fullHash = fullHash;
                    this.target = target;
                    replayKey = new FaQemReplayCache.Key(fullHash, in options, preserveBones, protection, faQemInputs, blendShapeDeltaHash);
                    hash = HashCode.Combine(fullHash, target.Kind, target.Value, replayKey);
                }

                public bool Equals(OutputKey? other)
                    => ReferenceEquals(this, other) ||
                       (other != null &&
                        hash == other.hash &&
                        fullHash == other.fullHash &&
                        target.Equals(other.target) &&
                        replayKey.Equals(other.replayKey));

                public override bool Equals(object? obj) => obj is OutputKey other && Equals(other);
                public override int GetHashCode() => hash;
            }

            private readonly Dictionary<OutputKey, (Mesh Mesh, FaQemCountProfile? Profile)> outputs = new();
            internal readonly bool RecordFullProfilesForFullDetail;
            internal readonly bool CacheOutputs;
            internal int FullOutputFingerprintCallCount { get; private set; }
            internal int OutputKeyArrayAllocations { get; private set; }
            private bool disposed;

            internal void RecordOutputKeyArrayAllocation() => OutputKeyArrayAllocations++;

            internal AnalysisBuildSession(bool recordFullProfilesForFullDetail, bool cacheOutputs)
            {
                RecordFullProfilesForFullDetail = recordFullProfilesForFullDetail;
                CacheOutputs = cacheOutputs;
            }

            private MeshContentFingerprint ResolveFullHash(Mesh source, MeshContentFingerprint geometryHash)
            {
                if (EditorUtility.IsPersistent(source))
                {
                    unchecked
                    {
                        var id = (ulong)(uint)source.GetInstanceID();
                        return new MeshContentFingerprint(
                            geometryHash.H1 ^ (id * 0x9E3779B97F4A7C15UL),
                            geometryHash.H2 ^ ((id + 1UL) * 0xBF58476D1CE4E5B9UL));
                    }
                }
                FullOutputFingerprintCallCount++;
                return MeshContentFingerprint.ComputeFullOutputFingerprint(source, geometryHash);
            }

            internal bool TryReuseOutput(
                Mesh source,
                MeshContentFingerprint geometryHash,
                MeshSimplificationTarget target,
                in MeshSimplifierOptions options,
                BitArray? preserveBones,
                ProtectedVertexSelection? protection,
                out Mesh clonedOutput,
                out FaQemCountProfile? profile,
                FaQemInputs? faQemInputs = null)
                => TryReuseOutput(source, geometryHash, target, in options, preserveBones, protection,
                    out _, out clonedOutput, out profile, faQemInputs);

            internal bool TryReuseOutput(
                Mesh source,
                MeshContentFingerprint geometryHash,
                MeshSimplificationTarget target,
                in MeshSimplifierOptions options,
                BitArray? preserveBones,
                ProtectedVertexSelection? protection,
                out OutputKey? computedKey,
                out Mesh clonedOutput,
                out FaQemCountProfile? profile,
                FaQemInputs? faQemInputs = null)
            {
                computedKey = null;
                clonedOutput = null!;
                profile = null;
                if (disposed || !CacheOutputs || outputs.Count == 0) return false;
                var deltaHash = target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount
                    ? ActiveBlendShapeWeights.ComputeReplayBlendShapeDeltaHash(source, in options, faQemInputs?.ActiveBlendShapes)
                    : 0UL;
                var key = new OutputKey(ResolveFullHash(source, geometryHash), target, in options, preserveBones, protection, faQemInputs, deltaHash);
                computedKey = key;
                if (!outputs.TryGetValue(key, out var cached) || cached.Mesh == null) return false;
                clonedOutput = UnityEngine.Object.Instantiate(cached.Mesh);
                clonedOutput.name = cached.Mesh.name;
                clonedOutput.hideFlags = HideFlags.None;
                profile = cached.Profile;
                return true;
            }

            internal bool TryReuseOutput(
                Mesh source,
                MeshSimplificationTarget target,
                in MeshSimplifierOptions options,
                BitArray? preserveBones,
                ProtectedVertexSelection? protection,
                out OutputKey? computedKey,
                out Mesh clonedOutput,
                out FaQemCountProfile? profile,
                FaQemInputs? faQemInputs = null)
                => TryReuseOutput(source, MeshContentFingerprint.Compute(source, useMeshUtility: true), target, in options, preserveBones, protection,
                    out computedKey, out clonedOutput, out profile, faQemInputs);

            internal void StoreOutput(
                Mesh source,
                MeshSimplificationTarget target,
                in MeshSimplifierOptions options,
                BitArray? preserveBones,
                ProtectedVertexSelection? protection,
                Mesh simplified,
                FaQemCountProfile? profile,
                OutputKey? precomputedKey = null,
                FaQemInputs? faQemInputs = null)
                => StoreOutput(source, MeshContentFingerprint.Compute(source, useMeshUtility: true), target, in options, preserveBones, protection,
                    simplified, profile, precomputedKey, faQemInputs);

            internal void StoreOutput(
                Mesh source,
                MeshContentFingerprint geometryHash,
                MeshSimplificationTarget target,
                in MeshSimplifierOptions options,
                BitArray? preserveBones,
                ProtectedVertexSelection? protection,
                Mesh simplified,
                FaQemCountProfile? profile,
                OutputKey? precomputedKey = null,
                FaQemInputs? faQemInputs = null)
            {
                if (disposed || !CacheOutputs || simplified == null) return;
                var deltaHash = precomputedKey == null && target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount
                    ? ActiveBlendShapeWeights.ComputeReplayBlendShapeDeltaHash(source, in options, faQemInputs?.ActiveBlendShapes)
                    : 0UL;
                var key = precomputedKey ?? new OutputKey(ResolveFullHash(source, geometryHash), target, in options, preserveBones, protection, faQemInputs, deltaHash);
                if (outputs.TryGetValue(key, out var existing) && existing.Mesh != null)
                    UnityEngine.Object.DestroyImmediate(existing.Mesh);
                var template = UnityEngine.Object.Instantiate(simplified);
                template.name = simplified.name;
                template.hideFlags = HideFlags.HideAndDontSave;
                outputs[key] = (template, profile);
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                foreach (var entry in outputs.Values)
                {
                    if (entry.Mesh != null) UnityEngine.Object.DestroyImmediate(entry.Mesh);
                }
                outputs.Clear();
            }
        }

        private sealed class Work
        {
            internal readonly Renderer Renderer;
            internal readonly Mesh Source;
            internal readonly ProtectedVertexSelection? Protection;
            internal FaQemInputs? FaQemInputs;
            internal readonly bool AvoidLayerClipping;
            internal readonly bool PoseAwareJointSimplification;
            internal readonly Mesh OriginalSource;
            internal readonly CutMeshPreparation Prepared;
            internal readonly MeshSimplificationTarget Target;
            internal readonly bool IsUnsupportedMaskedNoOp;
            internal MeshSimplifierOptions Options;
            internal readonly BitArray? PreserveBones;
            internal Mesh Simplified;
            internal bool Retained;
            internal FaQemCountProfile? CountProfile;
            internal int ProtectedFloorTriangleCount = -1;
            internal Work(Renderer renderer, Mesh source, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBones, IReadOnlyList<DecimationMask>? protectedAreas = null, bool avoidLayerClipping = false, bool poseAwareJointSimplification = false)
            {
                options = VisibilityCutProtection.Resolve(renderer, options);
                Renderer = renderer; OriginalSource = source; Options = options; PreserveBones = preserveBones;
                AvoidLayerClipping = avoidLayerClipping;
                PoseAwareJointSimplification = poseAwareJointSimplification;
                Prepared = CutMeshPreparation.Prepare(renderer, source, target, options);
                Source = Prepared.Mesh;
                try
                {
                    Protection = DecimationMasks.Resolve(renderer, Source, protectedAreas);
                    IsUnsupportedMaskedNoOp = Protection != null && Protection.Count > 0 &&
                        target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount;
                    Target = DecimationMasks.SupportedTarget(target, Source, Protection);
                    FaQemInputs = !IsUnsupportedMaskedNoOp && Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount
                        ? MeshSimplification.FaQemInputs.FromActiveBlendShapes(ActiveBlendShapeWeights.FromRenderer(renderer, Source))
                        : null;
                    Simplified = new Mesh();
                }
                catch
                {
                    Prepared.Dispose();
                    throw;
                }
            }

            internal void ReplaceSimplified(Mesh replacement)
            {
                if (Simplified != null && Simplified != replacement)
                    UnityEngine.Object.DestroyImmediate(Simplified);
                Simplified = replacement;
            }
        }

        public override string DisplayName => "Meshia Kai NDMF Mesh Simplifier";
        public override string QualifiedName => "io.github.drcain1.meshia-kai";

        protected override void Configure()
        {
            InPhase(BuildPhase.Resolving).Run("Resolve References", context =>
            {
#if ENABLE_MODULAR_AVATAR
                foreach (var component in context.AvatarRootObject.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(true)) component.ResolveReferences();
#endif
                DecimationMasks.CaptureBuildBoneSnapshot(context.AvatarRootObject);
            });
            InPhase(BuildPhase.Optimizing)
                .BeforePlugin("dev.hai-vr.prefabulous.universal.GenerateTwistBones")
                .BeforePlugin("com.anatawa12.avatar-optimizer")
                .Run("Simplify meshes", Simplify)
                .PreviewingWith(new IRenderFilter[]
                {
                    new MeshiaMeshSimplifierPreview(),
#if ENABLE_MODULAR_AVATAR
                    new MeshiaCascadingAvatarMeshSimplifierPreview(),
#endif
                });

            // Prefabulous can opt into Optimizing. Let it reweight the simplified
            // meshes before AAO caches/merges them or removes referenced blendshapes.
            // String dependencies keep Prefabulous optional; earlier phases are unaffected.
            InPhase(BuildPhase.Optimizing)
                .AfterPlugin("dev.hai-vr.prefabulous.universal.GenerateTwistBones")
                .BeforePlugin("com.anatawa12.avatar-optimizer")
                .Run("Complete optional twist-bone generation", _ => { });
        }

        private static void Simplify(BuildContext context)
        {
            using (ListPool<Work>.Get(out var works))
            using (ListPool<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? Preserve, Mesh Destination)>.Get(out var batch))
            {
                try
                {
                    var autoProtectedRenderers = SelectAutomaticSkinningProtection(context.AvatarRootObject);
                    var seenRenderers = new HashSet<Renderer>();
                    foreach (var component in context.AvatarRootObject.GetComponentsInChildren<MeshiaMeshSimplifier>(true))
                    {
                        if (!component.enabled || RendererUtility.IsEditorOnlyInHierarchy(component.gameObject)) continue;
                        if (!component.TryGetComponent<Renderer>(out var renderer) || renderer is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                        if (RendererUtility.GetMesh(renderer) is not { } source || source.GetTriangleCount() == 0) continue;
                        if (!seenRenderers.Add(renderer))
                        {
                            Debug.LogWarning($"Meshia: renderer '{renderer.name}' is targeted by more than one simplifier component; keeping the first configuration and skipping duplicates.", renderer);
                            continue;
                        }
                        var options = ResolveOptions(context.AvatarRootObject, renderer, component.options, autoProtectedRenderers);
                        var work = new Work(renderer, source, component.target, options, null, component.ProtectedAreas);
                        works.Add(work);
                    }
#if ENABLE_MODULAR_AVATAR
                    // Process deepest-scope cascading components first so re-enabling a nested
                    // simplifier cleanly takes precedence over an outer component that temporarily
                    // acquired its renderers while it was disabled.
                    var cascadingComponents = context.AvatarRootObject.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(true);
                    if (cascadingComponents.Length > 1)
                    {
                        var indexed = new (MeshiaCascadingAvatarMeshSimplifier Comp, int Depth, int Order)[cascadingComponents.Length];
                        for (var ci = 0; ci < cascadingComponents.Length; ci++)
                        {
                            var c = cascadingComponents[ci];
                            indexed[ci] = (c, CutMeshPreparation.GetScopeDepth(c != null ? c.transform.parent : null), ci);
                        }
                        Array.Sort(indexed, (a, b) =>
                        {
                            var cmp = b.Depth.CompareTo(a.Depth);
                            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
                        });
                        for (var ci = 0; ci < indexed.Length; ci++) cascadingComponents[ci] = indexed[ci].Comp;
                    }
                    foreach (var component in cascadingComponents)
                    {
                        if (!component.enabled) continue;
                        foreach (var entry in component.Entries)
                        {
                            if (!entry.IsValid(component) || !entry.Enabled) continue;
                            var renderer = entry.GetTargetRenderer(component)!;
                            if (!seenRenderers.Add(renderer))
                            {
                                Debug.LogWarning($"Meshia: renderer '{renderer.name}' is targeted by more than one simplifier entry; keeping the first configuration and skipping duplicates.", renderer);
                                continue;
                            }
                            var source = RendererUtility.GetRequiredMesh(renderer);
                            var target = entry.CreateTarget(source.GetTriangleCount());
                            var (options, preserveBones) = ResolveCascadingEntryOptions(
                                context.AvatarRootObject, component, entry, cachedAutoProtected: autoProtectedRenderers);
                            var work = new Work(renderer, source, target, options, preserveBones, entry.ProtectedAreas,
                                avoidLayerClipping: component.AvoidLayerClipping && !entry.DisableProtections,
                                poseAwareJointSimplification: component.PoseAwareJointSimplification && !entry.DisableProtections);
                            works.Add(work);
                        }
                    }
#endif
                    if (works.Count > 0)
                    {
                        var legacyConflicts = SettingsMigrationTool.FindEnabledLegacyComponents(context.AvatarRootObject);
                        if (legacyConflicts.Count > 0)
                        {
                            var conflictPaths = string.Join(", ", legacyConflicts.ConvertAll(c => SettingsMigrationTool.GetHierarchyPath(c.gameObject)));
                            Debug.LogWarning(
                                $"Meshia Kai: Found {legacyConflicts.Count} enabled legacy Meshia component(s) under avatar '{context.AvatarRootObject.name}' ({conflictPaths}). Both plugins may simplify the same renderers. Run 'Tools > Meshia Kai > Migrate old settings (selected hierarchy)' or disable/remove the legacy component.",
                                legacyConflicts[0]);
                        }

                        var workByRenderer = new Dictionary<Renderer, Work>(works.Count);
                        for (var i = 0; i < works.Count; i++) workByRenderer[works[i].Renderer] = works[i];
                        var renderers = new List<Renderer>();
                        var sources = new List<Mesh>();
                        var inputs = new List<Mesh>();
                        var indexByRenderer = new Dictionary<Renderer, int>();
                        var extra = new List<CutMeshPreparation>();
                        try
                        {
                            foreach (var renderer in context.AvatarRootObject.GetComponentsInChildren<Renderer>(true))
                            {
                                if (renderer is not (SkinnedMeshRenderer or MeshRenderer) ||
                                    RendererUtility.IsEditorOnlyInHierarchy(renderer.gameObject) ||
                                    RendererUtility.GetMesh(renderer) is not { } source) continue;
                                workByRenderer.TryGetValue(renderer, out var work);
                                var prepared = work?.Prepared;
                                if (prepared == null)
                                {
                                    prepared = CutMeshPreparation.Prepare(renderer, source,
                                        new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = source.GetTriangleCount() }, MeshSimplifierOptions.Default);
                                    extra.Add(prepared);
                                }
                                indexByRenderer[renderer] = renderers.Count;
                                renderers.Add(renderer); sources.Add(source); inputs.Add(prepared.Mesh);
                            }
                            var masks = CutOverlapProtection.CalculateResolved(renderers, inputs, sources);
                            foreach (var work in works)
                            {
                                if (!work.IsUnsupportedMaskedNoOp &&
                                    work.Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
                                    indexByRenderer.TryGetValue(work.Renderer, out var index))
                                    work.Options = CutOverlapProtection.ApplyResolved(work.Options, masks[index]);
                            }
                            var anyLayerProximityRequested = false;
                            foreach (var work in works)
                            {
                                if (!work.IsUnsupportedMaskedNoOp &&
                                    work.AvoidLayerClipping &&
                                    !work.Options.AllowUnsafeGeometry &&
                                    work.Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount)
                                {
                                    anyLayerProximityRequested = true;
                                    break;
                                }
                            }
                            if (anyLayerProximityRequested)
                            {
                                var anyLayerProximity = false;
                                var layerComputeMask = new bool[renderers.Count];
                                var excludedHair = new bool[renderers.Count];
                                var hairEvaluated = new bool[renderers.Count];
                                object? layerRoleContext = null;
                                foreach (var work in works)
                                {
                                    if (!work.IsUnsupportedMaskedNoOp &&
                                        work.AvoidLayerClipping &&
                                        !work.Options.AllowUnsafeGeometry &&
                                        work.Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
                                        indexByRenderer.TryGetValue(work.Renderer, out var index))
                                    {
                                        if (!hairEvaluated[index])
                                        {
                                            excludedHair[index] = LayerProximityProtection.IsExcludedFromLayerProximity(
                                                context.AvatarRootObject, renderers[index], ref layerRoleContext);
                                            hairEvaluated[index] = true;
                                        }
                                        if (!excludedHair[index])
                                        {
                                            layerComputeMask[index] = true;
                                            anyLayerProximity = true;
                                        }
                                    }
                                }
                                if (anyLayerProximity)
                                {
                                    // Exclude meshes whose effective simplifier configuration disables protections
                                    // (AllowUnsafeGeometry/DisableProtections, e.g., hidden body/underwear layers) and
                                    // loose Hair cards from acting as tight proximity obstacles against visible garments.
                                    var unsafeObstacles = LayerProximityProtection.CollectUnsafeObstacleRenderers(context.AvatarRootObject);
                                    var layerObstacleMask = new bool[renderers.Count];
                                    for (var ri = 0; ri < renderers.Count; ri++)
                                    {
                                        var r = renderers[ri];
                                        if (!RendererUtility.IsActiveRelativeToRoot(r.gameObject, context.AvatarRootObject) || !r.enabled ||
                                            RendererUtility.IsEditorOnlyInHierarchy(r.gameObject) ||
                                            unsafeObstacles.Contains(r))
                                        {
                                            continue;
                                        }
                                        if (!hairEvaluated[ri])
                                        {
                                            excludedHair[ri] = LayerProximityProtection.IsExcludedFromLayerProximity(
                                                context.AvatarRootObject, r, ref layerRoleContext);
                                            hairEvaluated[ri] = true;
                                        }
                                        layerObstacleMask[ri] = !excludedHair[ri];
                                    }
                                    var proximityLimits = LayerProximityProtection.Calculate(renderers, inputs, layerComputeMask, layerObstacleMask);
                                    foreach (var work in works)
                                    {
                                        if (!work.IsUnsupportedMaskedNoOp &&
                                            work.AvoidLayerClipping &&
                                            !work.Options.AllowUnsafeGeometry &&
                                            work.Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
                                            indexByRenderer.TryGetValue(work.Renderer, out var index) &&
                                            layerComputeMask[index] &&
                                            proximityLimits[index] is { HasAnyLimit: true } limits)
                                        {
                                            var mergedLimits = PerVertexDeviationLimits.CombineMin(
                                                work.FaQemInputs?.PerVertexDeviationLimits, limits);
                                            work.FaQemInputs = FaQemInputs.Normalize(
                                                (work.FaQemInputs ?? MeshSimplification.FaQemInputs.Empty).WithPerVertexDeviationLimits(mergedLimits));
                                        }
                                    }
                                }
                            }
                            foreach (var work in works)
                            {
                                if (!work.IsUnsupportedMaskedNoOp &&
                                    !work.Options.AllowUnsafeGeometry &&
                                    work.Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount)
                                {
                                    var fingerLimits = FingerDeviationProtection.Calculate(
                                        context.AvatarRootObject, work.Renderer, work.Source, work.Options);
                                    if (fingerLimits != null)
                                    {
                                        var mergedLimits = PerVertexDeviationLimits.CombineMin(
                                            work.FaQemInputs?.PerVertexDeviationLimits, fingerLimits);
                                        work.FaQemInputs = FaQemInputs.Normalize(
                                            (work.FaQemInputs ?? MeshSimplification.FaQemInputs.Empty).WithPerVertexDeviationLimits(mergedLimits));
                                    }

                                    if (FaceBlendShapeProtection.ShouldApply(work.Options))
                                    {
                                        var faceResult = FaceBlendShapeProtection.Calculate(
                                            context.AvatarRootObject, work.Renderer, work.Source, work.Options,
                                            work.FaQemInputs?.ActiveBlendShapes);
                                        if (!faceResult.IsEmpty)
                                        {
                                            var currentInputs = work.FaQemInputs ?? MeshSimplification.FaQemInputs.Empty;
                                            if (faceResult.ExpansionLimits != null)
                                            {
                                                var mergedLimits = PerVertexDeviationLimits.CombineMin(
                                                    currentInputs.PerVertexDeviationLimits, faceResult.ExpansionLimits);
                                                currentInputs = currentInputs.WithPerVertexDeviationLimits(mergedLimits);
                                            }
                                            if (faceResult.Deformation != null)
                                            {
                                                currentInputs = currentInputs.WithBlendShapeDeformation(faceResult.Deformation);
                                            }
                                            work.FaQemInputs = FaQemInputs.Normalize(currentInputs);
                                        }
                                    }
                                }
                            }
                            var anyHairStrands = false;
                            var hairComputeMask = new bool[renderers.Count];
                            foreach (var work in works)
                            {
                                if (!work.IsUnsupportedMaskedNoOp &&
                                    !work.Options.AllowUnsafeGeometry &&
                                    work.Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
                                    work.Options.FaQem.Effective.PreserveHairStrands &&
                                    indexByRenderer.TryGetValue(work.Renderer, out var index))
                                {
                                    hairComputeMask[index] = true;
                                    anyHairStrands = true;
                                }
                            }
                            if (anyHairStrands)
                            {
                                var hairOccluderMask = new bool[renderers.Count];
                                for (var ri = 0; ri < renderers.Count; ri++)
                                {
                                    var r = renderers[ri];
                                    hairOccluderMask[ri] = r != null &&
                                        RendererUtility.IsActiveRelativeToRoot(r.gameObject, context.AvatarRootObject) &&
                                        r.enabled &&
                                        !RendererUtility.IsEditorOnlyInHierarchy(r.gameObject);
                                }
                                var hairWeights = HairStrandProtection.Calculate(renderers, inputs, hairComputeMask, hairOccluderMask);
                                foreach (var work in works)
                                {
                                    if (!work.IsUnsupportedMaskedNoOp &&
                                        !work.Options.AllowUnsafeGeometry &&
                                        work.Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
                                        work.Options.FaQem.Effective.PreserveHairStrands &&
                                        indexByRenderer.TryGetValue(work.Renderer, out var index) &&
                                        hairWeights[index] is { IsEmpty: false } weights)
                                    {
                                        work.FaQemInputs = FaQemInputs.Normalize(
                                            (work.FaQemInputs ?? MeshSimplification.FaQemInputs.Empty).WithPerVertexImportanceWeights(weights));
                                    }
                                }
                            }
                            var anyPoseAware = false;
                            foreach (var work in works)
                            {
                                if (!work.IsUnsupportedMaskedNoOp &&
                                    work.PoseAwareJointSimplification &&
                                    !work.Options.AllowUnsafeGeometry &&
                                    work.Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount)
                                {
                                    anyPoseAware = true;
                                    break;
                                }
                            }
                            if (anyPoseAware || anyHairStrands)
                            {
                                var rigSnapshot = HumanoidPoseSampler.Capture(
                                    context.AvatarRootObject,
                                    includeHumanoid: anyPoseAware,
                                    includeSwinging: true);
                                if (rigSnapshot != null)
                                {
                                    foreach (var work in works)
                                    {
                                        if (work.IsUnsupportedMaskedNoOp ||
                                            work.Options.AllowUnsafeGeometry ||
                                            work.Target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount)
                                            continue;
                                        var isHair = work.Options.FaQem.Effective.PreserveHairStrands;
                                        if (!work.PoseAwareJointSimplification && !isHair) continue;
                                        if (rigSnapshot.BuildForRenderer(
                                                work.Renderer,
                                                work.Source,
                                                maxPoses: isHair ? 1 : int.MaxValue,
                                                swingingOnly: !work.PoseAwareJointSimplification) is { IsEmpty: false } poseData)
                                        {
                                            work.FaQemInputs = FaQemInputs.Normalize(
                                                (work.FaQemInputs ?? MeshSimplification.FaQemInputs.Empty).WithSampledPoses(poseData));
                                        }
                                    }
                                }
                            }
                        }
                        finally { foreach (var prepared in extra) prepared.Dispose(); }
                    }
                    var batchWorks = new List<Work>(works.Count);
                    foreach (var work in works)
                    {
                        if (work.IsUnsupportedMaskedNoOp)
                        {
                            // Keep masked non-FA-QEM meshes untouched without running FA-QEM profiling.
                            var untouched = UnityEngine.Object.Instantiate(work.Source);
                            untouched.name = work.Source.name;
                            untouched.hideFlags = HideFlags.None;
                            work.ReplaceSimplified(untouched);
                            continue;
                        }
                        WarnIfSkinningProtectionCannotInspect(work);
                        batchWorks.Add(work);
                        batch.Add((work.Source, work.Target, work.Options, work.PreserveBones, work.Simplified));
                    }
                    if (batch.Count != 0)
                    {
                        var protections = batchWorks.ConvertAll(w => w.Protection);
                        var faQemInputs = batchWorks.ConvertAll(w => w.FaQemInputs);
                        if (MeshMeasured == null)
                        {
                            // Normal builds retain their existing direct simplification path.
                            var protectedFloors = new List<int>(batchWorks.Count);
                            MeshSimplifier.SimplifyBatchInternal(batch, null, protections, useMeshUtility: true, faQemInputs: faQemInputs, protectedFloorCounts: protectedFloors);
                            for (var i = 0; i < batchWorks.Count && i < protectedFloors.Count; i++)
                                batchWorks[i].ProtectedFloorTriangleCount = protectedFloors[i];
                        }
                        else
                        {
                            var profiles = new List<FaQemCountProfile?>(batchWorks.Count);
                            var session = ActiveAnalysisSession;
                            var recordFull = session == null || session.RecordFullProfilesForFullDetail;
                            var cacheOutputs = session != null && session.CacheOutputs;
                            AnalysisBuildSession.OutputKey?[]? lookupKeys = null;
                            if (cacheOutputs)
                            {
                                lookupKeys = new AnalysisBuildSession.OutputKey?[batchWorks.Count];
                                session!.RecordOutputKeyArrayAllocation();
                            }
                            MeshSimplifier.SimplifyBatchForAnalysis(
                                batch,
                                profiles,
                                protections,
                                recordFull,
                                !cacheOutputs
                                    ? null
                                    : (idx, geoHash) =>
                                    {
                                        var w = batchWorks[idx];
                                        if (session!.TryReuseOutput(w.Source, geoHash, w.Target, w.Options, w.PreserveBones, w.Protection,
                                            out var computedKey, out var cloned, out var cachedProfile, w.FaQemInputs))
                                        {
                                            w.ReplaceSimplified(cloned);
                                            return (true, cachedProfile);
                                        }
                                        lookupKeys![idx] = computedKey;
                                        return (false, null);
                                    },
                                !cacheOutputs
                                    ? null
                                    : (idx, geoHash, profile) =>
                                    {
                                        var w = batchWorks[idx];
                                        session!.StoreOutput(w.Source, geoHash, w.Target, w.Options, w.PreserveBones, w.Protection,
                                            w.Simplified, profile, lookupKeys![idx], w.FaQemInputs);
                                    },
                                useMeshUtility: true,
                                faQemInputs: faQemInputs);
                            for (var i = 0; i < batchWorks.Count; i++)
                            {
                                batchWorks[i].CountProfile = profiles[i];
                                batchWorks[i].ProtectedFloorTriangleCount = profiles[i]?.ProtectedFloorCount ?? -1;
                            }
                        }
                    }
                    foreach (var work in works) Commit(context, work);
                }
                finally
                {
                    foreach (var work in works)
                    {
                        work.Prepared.Dispose();
                        if (!work.Retained && work.Simplified != null)
                            UnityEngine.Object.DestroyImmediate(work.Simplified);
                    }
                    // Components are build-only controls. Clean them up even when a
                    // simplification or asset save throws, so a failed build cannot
                    // leave stale controls on the transient avatar clone.
                    foreach (var component in context.AvatarRootObject.GetComponentsInChildren<MeshiaMeshSimplifier>(true))
                        UnityEngine.Object.DestroyImmediate(component);
#if ENABLE_MODULAR_AVATAR
                    foreach (var component in context.AvatarRootObject.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(true))
                        UnityEngine.Object.DestroyImmediate(component);
#endif
                }
            }
        }

        internal static MeshSimplifierOptions ResolveOptions(GameObject avatarRoot, Renderer renderer,
            MeshSimplifierOptions options)
            => ResolveOptions(avatarRoot, renderer, options, cachedAutoProtected: null, includeVisibilityCut: false, mappedBones: null);

        internal static MeshSimplifierOptions ResolveOptions(GameObject avatarRoot, Renderer renderer,
            MeshSimplifierOptions options, bool includeVisibilityCut)
            => ResolveOptions(avatarRoot, renderer, options, cachedAutoProtected: null, includeVisibilityCut: includeVisibilityCut, mappedBones: null);

        internal static MeshSimplifierOptions ResolveOptions(GameObject? avatarRoot, Renderer renderer,
            MeshSimplifierOptions options, HashSet<Renderer>? cachedAutoProtected,
            bool includeVisibilityCut = false, Transform[]? mappedBones = null)
        {
            var automatic = options.SkinningProtection.Policy == SkinningProtectionPolicy.AutoDeforming
                ? HasDeformingSkinning(renderer as SkinnedMeshRenderer)
                : options.SkinningProtection.Policy == SkinningProtectionPolicy.Auto && avatarRoot != null &&
                  (cachedAutoProtected ?? SelectAutomaticSkinningProtection(avatarRoot)).Contains(renderer);
            options.SkinningProtection = options.SkinningProtection.Resolve(automatic);
            options = AutomaticJointProtection.Resolve(avatarRoot, renderer, options, mappedBones: mappedBones);
            if (includeVisibilityCut) options = VisibilityCutProtection.Resolve(renderer, options);
            return options;
        }

        internal static MeshSimplifierOptions ResolvePreviewOptions(ComputeContext context,
            GameObject? avatarRoot, Renderer renderer, MeshSimplifierOptions options, Transform[]? mappedBones = null)
        {
            var autoSelected = false;
            if (options.SkinningProtection.Policy == SkinningProtectionPolicy.AutoDeforming)
            {
                context.Observe(renderer);
                if (renderer is SkinnedMeshRenderer skinned)
                {
                    context.Observe(skinned, r => r.bones, (a, b) => System.Linq.Enumerable.SequenceEqual(a, b));
                    if (skinned.sharedMesh != null) context.Observe(skinned.sharedMesh);
                    autoSelected = HasDeformingSkinning(skinned);
                }
            }
            else if (options.SkinningProtection.Policy == SkinningProtectionPolicy.Auto && avatarRoot != null)
                autoSelected = SelectAutomaticSkinningProtection(avatarRoot, context).Contains(renderer);
            options.SkinningProtection = options.SkinningProtection.Resolve(autoSelected);
            return AutomaticJointProtection.Resolve(avatarRoot, renderer, options, context, mappedBones);
        }

#if ENABLE_MODULAR_AVATAR
        internal static (MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices) ResolveCascadingEntryOptions(
            GameObject avatarRoot, MeshiaCascadingAvatarMeshSimplifier component,
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            ComputeContext? context = null, Renderer? visibilityRenderer = null,
            HashSet<Renderer>? cachedAutoProtected = null)
        {
            var renderer = entry.GetTargetRenderer(component);
            Transform[]? mappedBones = null;
            if (renderer is SkinnedMeshRenderer skinned)
            {
                if (context != null) context.Observe(skinned, r => r.bones, (a, b) => System.Linq.Enumerable.SequenceEqual(a, b));
                mappedBones = AutomaticJointProtection.MapClothingBones(avatarRoot, skinned.bones, context);
            }
            if (context != null && avatarRoot != null)
            {
                var animator = context.GetComponent<Animator>(avatarRoot);
                if (animator != null)
                {
                    context.Observe(animator);
                    if (animator.avatar != null) context.Observe(animator.avatar);
                }
            }
            var options = MeshiaCascadingAvatarMeshSimplifier.GetJointProtectionOptions(avatarRoot, component, entry, mappedBones);
            var preserveBones = MeshiaCascadingAvatarMeshSimplifier.GetPreserveBorderEdgesBoneIndices(avatarRoot, component, entry, mappedBones);
            if (renderer != null)
            {
                options = context != null
                    ? ResolvePreviewOptions(context, avatarRoot, renderer, options, mappedBones)
                    : ResolveOptions(avatarRoot, renderer, options, cachedAutoProtected, includeVisibilityCut: false, mappedBones: mappedBones);
            }
            if (visibilityRenderer != null)
                options = VisibilityCutProtection.Resolve(visibilityRenderer, options, context);
            return (options, preserveBones);
        }
#endif

        // Bone influences, not renderer names or a unique body classification, determine eligibility.
        internal static bool HasDeformingSkinning(SkinnedMeshRenderer? renderer)
        {
            if (renderer == null || renderer.sharedMesh == null) return false;
            var bones = renderer.bones;
            Transform? first = null;
            using var weights = renderer.sharedMesh.GetAllBoneWeights();
            foreach (var weight in weights)
            {
                if (!(weight.weight > 0f) || float.IsInfinity(weight.weight) ||
                    weight.boneIndex < 0 || weight.boneIndex >= bones.Length) continue;
                var bone = bones[weight.boneIndex];
                if (bone == null) continue;
                if (first == null) first = bone;
                else if (bone != first) return true;
            }
            return false;
        }

        private static HashSet<Renderer> SelectAutomaticSkinningProtection(GameObject avatarRoot,
            ComputeContext? previewContext = null)
        {
            var selected = new HashSet<Renderer>();
            var animator = previewContext != null
                ? previewContext.GetComponent<Animator>(avatarRoot)
                : avatarRoot.GetComponent<Animator>();
            if (animator != null)
            {
                previewContext?.Observe(animator);
                if (animator.avatar != null) previewContext?.Observe(animator.avatar);
            }
            if (animator == null || !animator.isHuman) return selected;

            var humanoidByTransform = new Dictionary<Transform, HumanBodyBones>();
            for (var value = 0; value < (int)HumanBodyBones.LastBone; value++)
            {
                var bone = (HumanBodyBones)value;
                var transform = animator.GetBoneTransform(bone);
                if (transform != null) humanoidByTransform[transform] = bone;
            }

            var configured = new HashSet<SkinnedMeshRenderer>();
            // A configured object's renderer can be added or replaced without
            // changing its simplifier component or serialized options.
            previewContext?.GetComponentsInChildren<Renderer>(avatarRoot, true);
            var directComponents = previewContext != null
                ? previewContext.GetComponentsInChildren<MeshiaMeshSimplifier>(avatarRoot, true)
                : avatarRoot.GetComponentsInChildren<MeshiaMeshSimplifier>(true);
            foreach (var direct in directComponents)
            {
                previewContext?.Observe(direct);
                if (direct.enabled && direct.TryGetComponent<SkinnedMeshRenderer>(out var directRenderer))
                    configured.Add(directRenderer);
            }
#if ENABLE_MODULAR_AVATAR
            var cascadingComponents = previewContext != null
                ? previewContext.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(avatarRoot, true)
                : avatarRoot.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(true);
            foreach (var component in cascadingComponents)
            {
                previewContext?.Observe(component);
                if (!component.enabled) continue;
                foreach (var entry in component.Entries)
                    if (entry.Enabled && entry.GetTargetRenderer(component) is SkinnedMeshRenderer renderer)
                        configured.Add(renderer);
            }
#endif

            var candidates = new List<SkinnedMeshRenderer>();
            foreach (var renderer in configured)
            {
                previewContext?.Observe(renderer);
                if (renderer.sharedMesh == null) continue;
                previewContext?.Observe(renderer.sharedMesh);
                previewContext?.Observe(renderer, r => r.bones, (a, b) => System.Linq.Enumerable.SequenceEqual(a, b));
                var bones = renderer.bones;
                var mapping = new int[bones.Length];
                for (var i = 0; i < mapping.Length; i++)
                    mapping[i] = bones[i] != null && humanoidByTransform.TryGetValue(bones[i], out var human)
                        ? (int)human
                        : (int)HumanBodyBones.LastBone;
                using var bonesPerVertex = renderer.sharedMesh.GetBonesPerVertex();
                using var boneWeights = renderer.sharedMesh.GetAllBoneWeights();
                if (HumanoidSkinningCoverage.Evaluate(mapping, bonesPerVertex, boneWeights).IsAnatomicalBody)
                    candidates.Add(renderer);
            }

            // Multiple fully weighted body-like meshes can include full-body clothing.
            // Fail closed instead of guessing from renderer names or mesh size.
            if (candidates.Count == 1) selected.Add(candidates[0]);
            return selected;
        }

        private static void WarnIfSkinningProtectionCannotInspect(Work work)
        {
            if (!work.Options.SkinningProtection.Enabled || work.Renderer is not SkinnedMeshRenderer) return;
            using var bonesPerVertex = work.Source.GetBonesPerVertex();
            var maximum = 0u;
            foreach (var count in bonesPerVertex) if (count > maximum) maximum = count;
            if (maximum > 32)
                Debug.LogWarning($"Meshia: joint deformation protection is unavailable for renderer '{work.Renderer.name}' because it has vertices with more than 32 bone influences; the configured protection will reject those collapse candidates.", work.Renderer);
        }

        private static void Commit(BuildContext context, Work work)
        {
            MeshMeasured?.Invoke(context.AvatarRootObject, work.Renderer, work.Source,
                work.Target, work.Options, work.PreserveBones, work.Simplified, work.CountProfile, work.Protection, work.FaQemInputs);
            if (work.Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount)
            {
                var finalCount = work.Simplified.GetTriangleCount();
                if (work.Options.FaQem.Effective.AllowRelaxedFallback &&
                    !work.Options.AllowUnsafeGeometry &&
                    work.ProtectedFloorTriangleCount > 0 &&
                    finalCount < work.ProtectedFloorTriangleCount)
                {
                    Debug.LogWarning(MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider.Format(
                        "Meshia: '{0}' was manually reduced to {1:N0} triangles, below its protection floor of {2:N0}. Shape, seams, or deformation may degrade.",
                        work.Renderer.name, finalCount, work.ProtectedFloorTriangleCount), work.Renderer);
                }
                else if (finalCount > work.Target.Value + 1)
                {
                    Debug.LogWarning(MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider.Format(
                        "Meshia: '{0}' retained {1:N0} triangles (requested {2:N0}). Protection and topology constraints take priority over the target. Adjust another mesh or review this mesh's protections; Meshia will not disable guards automatically.",
                        work.Renderer.name, finalCount, work.Target.Value), work.Renderer);
                }
            }
            context.AssetSaver.SaveAsset(work.Simplified);
            if (work.Simplified != work.OriginalSource)
            {
                using (new ObjectRegistryScope(context.ObjectRegistry))
                    ObjectRegistry.RegisterReplacedObject(work.OriginalSource, work.Simplified);
            }
            RendererUtility.SetMesh(work.Renderer, work.Simplified);
            work.Retained = true;
        }
    }
}
