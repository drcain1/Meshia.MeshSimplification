#nullable enable
using System;
using System.Collections.Generic;
using nadena.dev.ndmf.preview;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    // Optional integrations return an owned copy only when they actually remove faces.
    // The same preparation is used by builds, preview proxies and measurement inputs.
    internal sealed class CutMeshPreparation : IDisposable
    {
        internal delegate Mesh? PrepareCuts(Renderer renderer, Mesh input, ComputeContext? context);
        internal delegate bool CheckCuts(Renderer renderer, Mesh input, ComputeContext? context);
        private static PrepareCuts? prepare;
        private static CheckCuts? checkCuts;
        private static readonly Dictionary<Renderer, (Mesh source, SourceMeshRevision revision, (ulong H1, ulong H2)? contentFingerprint, int count, int[] subMeshCounts)> Counts = new();
        internal readonly Mesh Mesh;
        internal readonly bool Changed;

        private CutMeshPreparation(Mesh input, Mesh? prepared)
        {
            Mesh = prepared != null ? prepared : input;
            Changed = prepared != null && prepared != input;
        }

        internal static void Register(PrepareCuts callback, CheckCuts? hasCuts = null)
        {
            prepare = callback;
            checkCuts = hasCuts;
            Invalidate();
        }
        internal static void Invalidate() => Counts.Clear();
        internal static void Invalidate(Renderer? renderer)
        {
            if (renderer != null) Counts.Remove(renderer);
        }

        internal static bool Supports(MeshSimplificationTarget target, MeshSimplifierOptions options)
            // Linear, clamped interpolation keeps unselected blendshape deltas inside
            // their tolerance. Other algorithms and extrapolation need separate support.
            => target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
               !options.UseBarycentricCoordinateInterpolation;

        internal static bool HasCuts(Renderer renderer, Mesh input,
            MeshSimplificationTarget target, MeshSimplifierOptions options, ComputeContext? context = null)
        {
            if (!Supports(target, options)) return false;
            if (checkCuts != null) return checkCuts(renderer, input, context);
            using var prepared = Prepare(renderer, input, target, options, context);
            return prepared.Changed;
        }

        internal static CutMeshPreparation Prepare(Renderer renderer, Mesh input,
            MeshSimplificationTarget target, MeshSimplifierOptions options, ComputeContext? context = null)
            => new(input, Supports(target, options) ? prepare?.Invoke(renderer, input, context) : null);

        internal static int GetScopeDepth(Transform? scopeOrigin)
        {
            var depth = 0;
            for (var t = scopeOrigin; t != null; t = t.parent) depth++;
            return depth;
        }

        /// <summary>
        /// Resolves a sibling renderer's effective simplifier (target, options) using the same precedence
        /// as <see cref="NdmfPlugin"/> (enabled standalone <c>MeshiaMeshSimplifier</c> first, then enabled
        /// <c>MeshiaCascadingAvatarMeshSimplifier</c> entries ordered deepest-scope-first; untargeted
        /// siblings fall back to default FA-QEM). When <paramref name="context"/> is supplied, observes
        /// relevant simplifier components so mixed standalone/cascading previews stay in parity with builds.
        /// </summary>
        internal static (MeshSimplificationTarget Target, MeshSimplifierOptions Options) ResolveEffectiveSiblingConfig(
            GameObject? avatarRoot,
            Renderer sibling,
            Mesh rawSiblingMesh,
            ComputeContext? context = null)
        {
            if (sibling != null)
            {
                var standalone = context != null
                    ? context.GetComponent<MeshiaMeshSimplifier>(sibling.gameObject)
                    : sibling.GetComponent<MeshiaMeshSimplifier>();
                if (standalone != null)
                {
                    var standaloneEnabled = context != null
                        ? context.ActiveAndEnabled(standalone)
                        : standalone.enabled;
                    var isEditorOnly = context != null
                        ? Preview.MeshiaMeshSimplifierPreviewBase<Preview.MeshiaMeshSimplifierPreview>.IsEditorOnlyObserved(context, standalone.gameObject)
                        : RendererUtility.IsEditorOnlyInHierarchy(standalone.gameObject);
                    if (standaloneEnabled && !isEditorOnly)
                    {
                        if (context != null)
                        {
                            var t = context.Observe(standalone, s => s != null ? s.target : default, (x, y) => x == y);
                            var o = context.Observe(standalone, s => s != null ? s.options : MeshSimplifierOptions.Default, (x, y) => x == y);
                            return (t, o);
                        }
                        return (standalone.target, standalone.options);
                    }
                }
            }

#if ENABLE_MODULAR_AVATAR
            if (avatarRoot != null && sibling != null)
            {
                var cascadings = context != null
                    ? context.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(avatarRoot, true)
                    : avatarRoot.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(true);
                if (cascadings.Length > 0)
                {
                    MeshiaCascadingAvatarMeshSimplifier? bestComp = null;
                    MeshiaCascadingAvatarMeshSimplifierRendererEntry? bestEntry = null;
                    var bestDepth = -1;
                    for (var i = 0; i < cascadings.Length; i++)
                    {
                        var cascading = cascadings[i];
                        if (cascading == null) continue;
                        var enabled = context != null
                            ? context.ActiveAndEnabled(cascading)
                            : cascading.enabled;
                        var isEditorOnly = context != null
                            ? Preview.MeshiaMeshSimplifierPreviewBase<Preview.MeshiaMeshSimplifierPreview>.IsEditorOnlyObserved(context, cascading.gameObject)
                            : RendererUtility.IsEditorOnlyInHierarchy(cascading.gameObject);
                        if (!enabled || isEditorOnly) continue;
                        if (context != null) context.Observe(cascading);
                        var depth = GetScopeDepth(cascading.transform.parent);
                        if (depth <= bestDepth) continue;
                        for (var e = 0; e < cascading.Entries.Count; e++)
                        {
                            var entry = cascading.Entries[e];
                            if (!entry.Enabled || !entry.IsValid(cascading)) continue;
                            if (entry.GetTargetRenderer(cascading) != sibling) continue;
                            bestComp = cascading;
                            bestEntry = entry;
                            bestDepth = depth;
                            break;
                        }
                    }
                    if (bestComp != null && bestEntry != null)
                    {
                        return (bestEntry.CreateTarget(rawSiblingMesh.GetTriangleCount()), bestEntry.Options);
                    }
                }
            }
#endif

            return (
                new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = rawSiblingMesh.GetTriangleCount(),
                },
                MeshSimplifierOptions.Default);
        }

        private static int[] ReadSubMeshTriangleCounts(Mesh mesh)
        {
            var counts = new int[mesh.subMeshCount];
            for (var s = 0; s < counts.Length; s++)
            {
                if (mesh.GetTopology(s) == MeshTopology.Triangles)
                    counts[s] = (int)(mesh.GetIndexCount(s) / 3);
            }
            return counts;
        }

        internal static int PreparedTriangleCount(Renderer renderer, Mesh input,
            MeshSimplificationTarget target, MeshSimplifierOptions options,
            (ulong H1, ulong H2)? contentFingerprint = null)
            => PreparedTriangleCount(renderer, input, target, options, out _, contentFingerprint);

        internal static int PreparedTriangleCount(Renderer renderer, Mesh input,
            MeshSimplificationTarget target, MeshSimplifierOptions options,
            out int[] subMeshCounts,
            (ulong H1, ulong H2)? contentFingerprint = null)
        {
            if (prepare == null || !Supports(target, options))
            {
                subMeshCounts = ReadSubMeshTriangleCounts(input);
                return input.GetTriangleCount();
            }
            var revision = SourceMeshRevision.Capture(input);
            if (Counts.TryGetValue(renderer, out var cached) &&
                cached.source == input &&
                cached.revision == revision &&
                (!contentFingerprint.HasValue || cached.contentFingerprint == contentFingerprint))
            {
                subMeshCounts = cached.subMeshCounts;
                return cached.count;
            }
            PruneDeadCounts();
            using var prepared = Prepare(renderer, input, target, options);
            var count = prepared.Mesh.GetTriangleCount();
            subMeshCounts = ReadSubMeshTriangleCounts(prepared.Mesh);
            Counts[renderer] = (input, revision, contentFingerprint, count, subMeshCounts);
            return count;
        }

        private static void PruneDeadCounts()
        {
            if (Counts.Count < 32) return;
            List<Renderer>? dead = null;
            foreach (var key in Counts.Keys)
            {
                if (key == null)
                {
                    dead ??= new List<Renderer>();
                    dead.Add(key!);
                }
            }
            if (dead == null) return;
            foreach (var key in dead) Counts.Remove(key);
        }

        public void Dispose()
        {
            if (Changed) UnityEngine.Object.DestroyImmediate(Mesh);
        }
    }
}
