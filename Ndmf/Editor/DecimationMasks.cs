#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using nadena.dev.ndmf.preview;
using UnityEditor;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    // Selections are immutable managed snapshots. Native copies belong to each simplification job.
    [InitializeOnLoad]
    internal static class DecimationMasks
    {
        private sealed class CacheEntry
        {
            internal Mesh Mesh = null!;
            internal string Key = "";
            internal ProtectedVertexSelection Selection = null!;
            internal readonly ComputeContext Geometry = new("Meshia protected-area selection");
        }

        private sealed class BlendShapeCountsCacheEntry
        {
            internal Mesh Mesh = null!;
            internal float Threshold;
            internal int[] Counts = Array.Empty<int>();
            internal readonly ComputeContext Geometry = new("Meshia blendshape vertex counts");
        }

        private sealed class MaskStatsCacheEntry
        {
            internal Mesh Mesh = null!;
            internal string Key = "";
            internal bool Valid;
            internal int ProtectedVertices;
            internal int ProtectedTriangles;
            internal readonly ComputeContext Geometry = new("Meshia protected-area stats");
        }

        internal sealed class BuildBoneSnapshot
        {
            internal readonly Dictionary<Transform, string> AuthoredRawName = new();
            internal readonly Dictionary<Transform, string> AuthoredCanonicalName = new();
            internal readonly Dictionary<SkinnedMeshRenderer, Dictionary<Transform, HashSet<string>>> RendererMergedAliases = new();
            internal readonly Dictionary<SkinnedMeshRenderer, string> InvalidRenderers = new();
            internal string? CaptureError;
        }

        private const int MaxBoneHierarchyDepth = 256;
        private static readonly List<CacheEntry> Cache = new();
        private static readonly List<BlendShapeCountsCacheEntry> BlendShapeCountsCache = new();
        private static readonly List<MaskStatsCacheEntry> MaskStatsCache = new();
        private static readonly ConditionalWeakTable<GameObject, BuildBoneSnapshot> BuildBoneSnapshots = new();
        private static readonly char[] FilterSeparators = { ',', ';' };

        static DecimationMasks()
        {
            Undo.undoRedoPerformed += Clear;
            EditorApplication.projectChanged += Clear;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
        }

        internal static void OnHierarchyChanged()
        {
            // NDMF's hidden preview scene fires EditorApplication.hierarchyChanged whenever
            // proxy GameObjects are created or refreshed. Clearing AutomaticJointProtection
            // mappings here would invalidate live NDMF preview nodes in an infinite loop;
            // AutomaticJointProtection tracks real avatar rigs via NDMF's ObjectWatcher
            // (which ignores preview scenes) plus synchronous MergeSignature checks.
            ClearMaskCaches();
        }

        internal static void Clear()
        {
            ClearMaskCaches();
#if ENABLE_MODULAR_AVATAR
            AutomaticJointProtection.ClearMappings();
#endif
        }

        private static void ClearMaskCaches()
        {
            for (var i = 0; i < Cache.Count; i++)
                Cache[i].Geometry.Invalidate();
            Cache.Clear();
            for (var i = 0; i < BlendShapeCountsCache.Count; i++)
                BlendShapeCountsCache[i].Geometry.Invalidate();
            BlendShapeCountsCache.Clear();
            for (var i = 0; i < MaskStatsCache.Count; i++)
                MaskStatsCache[i].Geometry.Invalidate();
            MaskStatsCache.Clear();
            BoneWeightScenePicker.ClearHoverCache();
        }

        private static bool HasActiveBoneWeightMask(GameObject avatarRoot)
        {
            foreach (var single in avatarRoot.GetComponentsInChildren<MeshiaMeshSimplifier>(true))
            {
                if (single != null && single.enabled && single.ProtectedAreas != null &&
                    single.ProtectedAreas.Any(m => m != null && m.Enabled && m.Kind == DecimationMaskKind.BoneWeights))
                    return true;
            }
#if ENABLE_MODULAR_AVATAR
            foreach (var cascade in avatarRoot.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(true))
            {
                if (cascade == null || !cascade.enabled || cascade.Entries == null) continue;
                for (var i = 0; i < cascade.Entries.Count; i++)
                {
                    var entry = cascade.Entries[i];
                    if (entry != null && entry.Enabled && entry.ProtectedAreas != null &&
                        entry.ProtectedAreas.Any(m => m != null && m.Enabled && m.Kind == DecimationMaskKind.BoneWeights))
                        return true;
                }
            }
#endif
            return false;
        }

        internal static void CaptureBuildBoneSnapshot(GameObject? avatarRoot)
        {
            if (avatarRoot == null) return;
            BuildBoneSnapshots.Remove(avatarRoot);

            BuildBoneSnapshot snapshot;
            try
            {
                if (!HasActiveBoneWeightMask(avatarRoot)) return;

                snapshot = new BuildBoneSnapshot();
                Dictionary<Transform, Transform> boneMap;
                List<(Transform MergeRoot, string Error)>? failedMerges = null;
#if ENABLE_MODULAR_AVATAR
                boneMap = AutomaticJointProtection.BuildClothingBoneMapSafe(avatarRoot, out failedMerges);
#else
                boneMap = new Dictionary<Transform, Transform>();
#endif
                var cyclicTransforms = new HashSet<Transform>();
                var allTransforms = avatarRoot.GetComponentsInChildren<Transform>(true);
                for (var i = 0; i < allTransforms.Length; i++)
                {
                    var t = allTransforms[i];
                    if (t == null) continue;
                    snapshot.AuthoredRawName[t] = t.name;
                    if (!TryMapBone(t, boneMap, out var mapped))
                    {
                        cyclicTransforms.Add(t);
                        snapshot.AuthoredCanonicalName[t] = t.name;
                    }
                    else
                    {
                        snapshot.AuthoredCanonicalName[t] = (mapped ?? t).name;
                    }
                }

                Dictionary<Transform, string>? failedMergeRoots = null;
                if (failedMerges != null && failedMerges.Count > 0)
                {
                    failedMergeRoots = new Dictionary<Transform, string>(failedMerges.Count);
                    for (var i = 0; i < failedMerges.Count; i++)
                    {
                        var (mergeRoot, err) = failedMerges[i];
                        if (mergeRoot != null && !failedMergeRoots.ContainsKey(mergeRoot))
                            failedMergeRoots[mergeRoot] = err;
                    }
                }

                var stopAt = avatarRoot.transform;
                var renderers = avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                for (var r = 0; r < renderers.Length; r++)
                {
                    var skin = renderers[r];
                    if (skin == null) continue;
                    var rawBones = skin.bones;
                    if (rawBones == null || rawBones.Length == 0) continue;
                    Dictionary<Transform, HashSet<string>>? aliasesByTarget = null;
                    string? rendererError = null;
                    for (var i = 0; i < rawBones.Length && rendererError == null; i++)
                    {
                        var raw = rawBones[i];
                        if (raw == null) continue;

                        // 1. Walk raw hierarchy to detect failed merge subtrees, depth limits, cycles, and capture merged aliases.
                        var cur = raw;
                        var visitedRaw = new HashSet<Transform>();
                        var rawSteps = 0;
                        while (cur != null)
                        {
                            if (!visitedRaw.Add(cur))
                            {
                                rendererError = "Bone hierarchy cycle detected.";
                                break;
                            }
                            if (++rawSteps > MaxBoneHierarchyDepth)
                            {
                                rendererError = "Bone hierarchy exceeded the maximum supported depth.";
                                break;
                            }
                            if (TryFindFailedMergeAlongMapping(cur, stopAt, boneMap, failedMergeRoots, out var mergeError))
                            {
                                rendererError = $"Failed to resolve Modular Avatar bone mapping: {mergeError}";
                                break;
                            }
                            if (cyclicTransforms.Contains(cur) || !TryMapBone(cur, boneMap, out var mapped))
                            {
                                rendererError = "Cyclic Modular Avatar bone mapping detected.";
                                break;
                            }
                            if (mapped != null && mapped != cur && !string.Equals(cur.name, mapped.name, StringComparison.Ordinal))
                            {
                                aliasesByTarget ??= new Dictionary<Transform, HashSet<string>>();
                                if (!aliasesByTarget.TryGetValue(mapped, out var aliases))
                                {
                                    aliases = new HashSet<string>(StringComparer.Ordinal);
                                    aliasesByTarget[mapped] = aliases;
                                }
                                aliases.Add(cur.name);
                            }
                            if (cur == stopAt || mapped == stopAt) break;
                            cur = cur.parent;
                        }

                        if (rendererError != null) break;

                        // 2. Walk mapped ancestor chain to detect chained failed merges, mapped-parent cycles, or excessive effective depth.
                        var mappedCurStart = raw;
                        var visitedMapped = new HashSet<Transform>();
                        var mappedSteps = 0;
                        while (mappedCurStart != null)
                        {
                            if (!visitedMapped.Add(mappedCurStart))
                            {
                                rendererError = "Bone hierarchy cycle detected.";
                                break;
                            }
                            if (++mappedSteps > MaxBoneHierarchyDepth)
                            {
                                rendererError = "Bone hierarchy exceeded the maximum supported depth.";
                                break;
                            }
                            if (TryFindFailedMergeAlongMapping(mappedCurStart, stopAt, boneMap, failedMergeRoots, out var chainedError))
                            {
                                rendererError = $"Failed to resolve Modular Avatar bone mapping: {chainedError}";
                                break;
                            }
                            if (cyclicTransforms.Contains(mappedCurStart) || !TryMapBone(mappedCurStart, boneMap, out var mappedNode))
                            {
                                rendererError = "Cyclic Modular Avatar bone mapping detected.";
                                break;
                            }
                            var effective = mappedNode ?? mappedCurStart;
                            if (mappedCurStart == stopAt || effective == stopAt) break;
                            mappedCurStart = effective.parent;
                        }
                    }

                    if (rendererError != null)
                    {
                        snapshot.InvalidRenderers[skin] = rendererError;
                    }
                    else if (aliasesByTarget != null)
                    {
                        snapshot.RendererMergedAliases[skin] = aliasesByTarget;
                    }
                }
            }
            catch (Exception error)
            {
                snapshot = new BuildBoneSnapshot
                {
                    CaptureError = $"Failed to capture bone snapshot: {error.Message}",
                };
            }

            BuildBoneSnapshots.Add(avatarRoot, snapshot);
        }

        private static string FormatThreshold(float threshold)
            => threshold.ToString("R", CultureInfo.InvariantCulture);

        private static string LengthPrefix(string? value)
            => string.IsNullOrEmpty(value) ? "0:" : $"{value!.Length}:{value}";

        private static string FormatNames(IEnumerable<string>? names)
        {
            if (names == null) return "0:";
            var ordered = names
                .Where(n => !string.IsNullOrEmpty(n))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();
            if (ordered.Length == 0) return "0:";
            var sb = new StringBuilder();
            sb.Append(ordered.Length).Append(':');
            for (var i = 0; i < ordered.Length; i++)
                sb.Append(ordered[i].Length).Append(':').Append(ordered[i]).Append(',');
            return sb.ToString();
        }

        private static string FormatMaterialSlots(IEnumerable<int>? slots)
        {
            if (slots == null) return "";
            return string.Join(",", slots.Distinct().OrderBy(s => s));
        }

        private static string MaskSignature(DecimationMask m, bool includeTextureContent)
        {
            if (m.Kind == DecimationMaskKind.BlendShape)
            {
                return $"B:{m.Enabled}:{(int)m.BlendShapeMode}:{FormatNames(m.BlendShapeNames)}:{LengthPrefix(m.BlendShapeFilter)}:{FormatThreshold(m.BlendShapeDeltaThreshold)}:{FormatThreshold(m.BlendShapeExpandRadius)}";
            }

            if (m.Kind == DecimationMaskKind.MaterialSlots)
            {
                return $"M:{m.Enabled}:{FormatMaterialSlots(m.MaterialSlotIndices)}";
            }

            if (m.Kind == DecimationMaskKind.BoneWeights)
            {
                if (includeTextureContent)
                {
                    var selector = m.BoneWeightMode == BoneWeightProtectionMode.Selected
                        ? FormatNames(m.BoneNames)
                        : LengthPrefix(m.BoneNameFilter);
                    return $"W:{m.Enabled}:{(int)m.BoneWeightMode}:{selector}:{m.IncludeChildBones}:{FormatThreshold(m.BoneWeightThreshold)}:{FormatThreshold(m.BoneWeightExpandRadius)}";
                }
                return $"W:{m.Enabled}:{(int)m.BoneWeightMode}:{FormatNames(m.BoneNames)}:{LengthPrefix(m.BoneNameFilter)}:{m.IncludeChildBones}:{FormatThreshold(m.BoneWeightThreshold)}:{FormatThreshold(m.BoneWeightExpandRadius)}";
            }

            var texture = m.Texture != null ? m.Texture : null;
            var sourceMesh = m.SourceMesh != null ? m.SourceMesh : null;
            if (!includeTextureContent)
            {
                return $"P:{m.Enabled}:{m.MaterialSlot}:{texture?.GetInstanceID()}:{sourceMesh?.GetInstanceID()}";
            }

            if (texture == null)
            {
                return $"P:{m.MaterialSlot}:{sourceMesh?.GetInstanceID()}:null";
            }

            return $"P:{m.MaterialSlot}:{sourceMesh?.GetInstanceID()}:{texture.GetInstanceID()}:{texture.imageContentsHash}:{texture.updateCount}:{texture.width}:{texture.height}:{texture.wrapModeU}:{texture.wrapModeV}";
        }

        internal static string Configuration(IEnumerable<DecimationMask>? masks) => masks == null
            ? ""
            : string.Join("|", masks.Where(m => m != null).Select(m => LengthPrefix(MaskSignature(m, includeTextureContent: false))));

        internal static string ContentSignature(IEnumerable<DecimationMask>? masks) => masks == null
            ? ""
            : string.Join("|", masks.Where(m => m != null && m.Enabled).Select(m => LengthPrefix(MaskSignature(m, includeTextureContent: true))));

        internal static List<DecimationMask>? Find(Renderer renderer, ComputeContext? context = null)
        {
            var single = renderer.GetComponent<MeshiaMeshSimplifier>();
            if (single != null && single.enabled)
            {
                context?.Observe(single, c => Configuration(c.ProtectedAreas));
                return single.ProtectedAreas;
            }

#if ENABLE_MODULAR_AVATAR
            var root = nadena.dev.ndmf.runtime.RuntimeUtil.FindAvatarInParents(renderer.transform);
            var scope = root != null ? root.transform : renderer.transform.root;
            foreach (var component in scope.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(true))
            {
                // Build clones and toggleable avatar objects can be inactive.
                // A hierarchy's visibility must not discard explicit protection.
                if (!component.enabled) continue;
                var entry = component.Entries.Find(e => e.Enabled && e.GetTargetRenderer(component) == renderer);
                if (entry == null) continue;
                context?.Observe(component, c => Configuration(c.Entries.Find(e => e.GetTargetRenderer(c) == renderer)?.ProtectedAreas));
                return entry.ProtectedAreas;
            }
#endif
            return null;
        }

        internal static ProtectedVertexSelection? Resolve(Renderer renderer, Mesh input, ComputeContext? context = null)
            => Resolve(renderer, input, Find(renderer, context), context);

        internal static ProtectedVertexSelection? Resolve(
            Renderer renderer,
            Mesh input,
            IReadOnlyList<DecimationMask>? explicitMasks,
            ComputeContext? context = null)
        {
            var masks = explicitMasks?.Where(m => m != null && m.Enabled).ToArray();
            if (masks == null || masks.Length == 0)
                return null;
            context?.Observe(renderer);
            context?.Observe(input);
            var authoring = RendererUtility.GetMesh(renderer);
            if (authoring != null)
                context?.Observe(authoring);
            var hasPaintedMasks = false;
            var hasBoneMasks = false;
            foreach (var mask in masks)
            {
                if (mask.Kind == DecimationMaskKind.PaintedTexture)
                {
                    hasPaintedMasks = true;
                    if (mask.SourceMesh != null)
                        context?.Observe(mask.SourceMesh);
                    if (mask.Texture != null)
                        context?.Observe(mask.Texture, t => (t.imageContentsHash, t.updateCount, t.width, t.height, t.wrapModeU, t.wrapModeV));
                }
                else if (mask.Kind == DecimationMaskKind.BoneWeights)
                {
                    hasBoneMasks = true;
                }
            }
            BoneRigContext? boneRig = null;
            string? key = null;
            ProtectedVertexSelection selection;
            var failed = false;
            try
            {
                var boneKey = "";
                if (hasBoneMasks)
                {
                    var fp = MeshContentFingerprint.Compute(input, useMeshUtility: true);
                    if (renderer is SkinnedMeshRenderer skin)
                    {
                        boneRig = CaptureBoneRig(skin, context, strict: true);
                        boneKey = $"{boneRig.PaletteKey}:{fp.H1:x16}{fp.H2:x16}";
                    }
                    else
                    {
                        boneKey = $"non-skinned:{renderer.GetInstanceID()}:{fp.H1:x16}{fp.H2:x16}";
                    }
                }
                key = $"{(hasPaintedMasks && authoring != null ? authoring.GetInstanceID() : 0)}|{boneKey}|" +
                    string.Join("|", masks.Select(m => LengthPrefix(MaskSignature(m, includeTextureContent: true))));
                var cached = Cache.Find(c => c.Mesh == input && c.Key == key && !c.Geometry.IsInvalidated);
                if (cached != null)
                    return cached.Selection;

                if (hasPaintedMasks)
                {
                    if (authoring == null)
                        throw new InvalidOperationException("The renderer has no source mesh.");
                    if (masks.Any(m => m.Kind == DecimationMaskKind.PaintedTexture && m.SourceMesh != null && !SameLayout(m.SourceMesh, input)) ||
                        (!ReferenceEquals(authoring, input) && !SameLayout(authoring, input)))
                        throw new InvalidOperationException("An earlier build step changed this mesh's UV layout or material slots.");
                }
                selection = Select(renderer, input, masks, boneRig);
            }
            catch (Exception error)
            {
                failed = true;
                Debug.LogWarning($"Meshia: '{renderer.name}' is kept unchanged because its protected areas cannot be resolved. {error.Message}", renderer);
                selection = new ProtectedVertexSelection(Enumerable.Repeat(true, input.vertexCount));
            }

            if (key != null)
            {
                var entry = new CacheEntry { Mesh = input, Key = key, Selection = selection };
                var observedOk = false;
                try
                {
                    entry.Geometry.Observe(input);
                    if (hasPaintedMasks)
                    {
                        if (authoring != null && !ReferenceEquals(authoring, input))
                            entry.Geometry.Observe(authoring);
                        foreach (var mask in masks)
                            if (mask.Kind == DecimationMaskKind.PaintedTexture && mask.SourceMesh != null && !ReferenceEquals(mask.SourceMesh, input))
                                entry.Geometry.Observe(mask.SourceMesh);
                    }
                    if (hasBoneMasks)
                    {
                        entry.Geometry.Observe(renderer);
                        if (boneRig != null)
                            ObserveBoneRig(boneRig, entry.Geometry);
                    }
                    observedOk = true;
                }
                catch (Exception error)
                {
                    entry.Geometry.Invalidate();
                    if (!failed)
                    {
                        Debug.LogWarning($"Meshia: '{renderer.name}' is kept unchanged because its protected areas cannot be resolved. {error.Message}", renderer);
                        selection = new ProtectedVertexSelection(Enumerable.Repeat(true, input.vertexCount));
                    }
                }
                if (observedOk)
                {
                    if (Cache.Count >= 64)
                    {
                        Cache[0].Geometry.Invalidate();
                        Cache.RemoveAt(0);
                    }
                    Cache.Add(entry);
                }
            }
            return selection;
        }

        internal static MeshSimplificationTarget SupportedTarget(MeshSimplificationTarget target, Mesh mesh, ProtectedVertexSelection? selection)
        {
            if (selection != null && selection.Count > 0 && target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount)
                return new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = mesh.GetTriangleCount() };
            return target;
        }

        internal static bool HasFilterTokens(string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter)) return false;
            foreach (var raw in filter!.Split(FilterSeparators))
                if (!string.IsNullOrWhiteSpace(raw))
                    return true;
            return false;
        }

        internal static bool MatchesNameFilter(string name, string? filter)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrWhiteSpace(filter))
                return false;
            var tokens = filter!.Split(FilterSeparators);
            for (var i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i].Trim();
                if (token.Length == 0) continue;
                if (token.IndexOf('*') >= 0 || token.IndexOf('?') >= 0)
                {
                    var pattern = "^" + Regex.Escape(token).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                    if (Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase))
                        return true;
                }
                else if (name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool MatchesBlendShapeFilter(string shapeName, string? filter)
            => MatchesNameFilter(shapeName, filter);

        internal static int[] ResolveMaterialSlotIndices(Mesh mesh, DecimationMask mask, out List<int>? missingSlots)
        {
            missingSlots = null;
            if (mask.MaterialSlotIndices == null || mask.MaterialSlotIndices.Count == 0)
                return Array.Empty<int>();
            var subMeshCount = mesh.subMeshCount;
            var seen = new HashSet<int>();
            var valid = new List<int>();
            for (var i = 0; i < mask.MaterialSlotIndices.Count; i++)
            {
                var slot = mask.MaterialSlotIndices[i];
                if (!seen.Add(slot)) continue;
                if (slot >= 0 && slot < subMeshCount)
                {
                    valid.Add(slot);
                }
                else
                {
                    missingSlots ??= new List<int>();
                    missingSlots.Add(slot);
                }
            }
            valid.Sort();
            missingSlots?.Sort();
            return valid.ToArray();
        }

        internal static int[] GetSubMeshTriangleCounts(Mesh mesh)
        {
            var counts = new int[mesh.subMeshCount];
            for (var sub = 0; sub < counts.Length; sub++)
            {
                if (mesh.GetTopology(sub) == MeshTopology.Triangles)
                    counts[sub] = (int)(mesh.GetIndexCount(sub) / 3);
            }
            return counts;
        }

        internal static bool TryMeasureMaskStats(Mesh mesh, DecimationMask mask, out int protectedVertices, out int protectedTriangles)
            => TryMeasureMaskStats(null, mesh, mask, out protectedVertices, out protectedTriangles);

        internal static bool TryMeasureMaskStats(Renderer? renderer, Mesh mesh, DecimationMask mask, out int protectedVertices, out int protectedTriangles)
        {
            protectedVertices = 0;
            protectedTriangles = 0;
            if (mesh == null || mask == null)
                return false;

            var probe = new DecimationMask
            {
                Enabled = true,
                Kind = mask.Kind,
                MaterialSlot = mask.MaterialSlot,
                Texture = mask.Texture,
                SourceMesh = mask.SourceMesh,
                BlendShapeMode = mask.BlendShapeMode,
                BlendShapeNames = mask.BlendShapeNames,
                BlendShapeFilter = mask.BlendShapeFilter,
                BlendShapeDeltaThreshold = mask.BlendShapeDeltaThreshold,
                BlendShapeExpandRadius = mask.BlendShapeExpandRadius,
                MaterialSlotIndices = mask.MaterialSlotIndices,
                BoneWeightMode = mask.BoneWeightMode,
                BoneNames = mask.BoneNames,
                BoneNameFilter = mask.BoneNameFilter,
                IncludeChildBones = mask.IncludeChildBones,
                BoneWeightThreshold = mask.BoneWeightThreshold,
                BoneWeightExpandRadius = mask.BoneWeightExpandRadius,
            };
            BoneRigContext? boneRig = null;
            string? key = null;
            var valid = false;
            var verts = 0;
            var tris = 0;
            try
            {
                var bonePrefix = "";
                if (probe.Kind == DecimationMaskKind.BoneWeights)
                {
                    var fp = MeshContentFingerprint.Compute(mesh, useMeshUtility: true);
                    if (renderer is SkinnedMeshRenderer skin)
                    {
                        boneRig = CaptureBoneRig(skin, null, strict: true);
                        bonePrefix = $"{boneRig.PaletteKey}:{fp.H1:x16}{fp.H2:x16}|";
                    }
                    else
                    {
                        bonePrefix = renderer != null
                            ? $"non-skinned:{renderer.GetInstanceID()}:{fp.H1:x16}{fp.H2:x16}|"
                            : $"non-skinned:null:{fp.H1:x16}{fp.H2:x16}|";
                    }
                }
                key = bonePrefix + MaskSignature(probe, includeTextureContent: true);
                var cached = MaskStatsCache.Find(c => c.Mesh == mesh && c.Key == key && !c.Geometry.IsInvalidated);
                if (cached != null)
                {
                    protectedVertices = cached.ProtectedVertices;
                    protectedTriangles = cached.ProtectedTriangles;
                    return cached.Valid;
                }

                var selection = Select(renderer, mesh, new[] { probe }, boneRig);
                verts = selection.Count;
                for (var sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    var subTris = MeshDataHelpers.ReadSubMeshTrianglesEditor(mesh, sub);
                    for (var i = 0; i < subTris.Length; i += 3)
                    {
                        if (selection[subTris[i]] && selection[subTris[i + 1]] && selection[subTris[i + 2]])
                            tris++;
                    }
                }
                valid = true;
            }
            catch
            {
                valid = false;
                verts = 0;
                tris = 0;
            }

            if (key != null)
            {
                var entry = new MaskStatsCacheEntry
                {
                    Mesh = mesh,
                    Key = key,
                    Valid = valid,
                    ProtectedVertices = verts,
                    ProtectedTriangles = tris,
                };
                var observedOk = false;
                try
                {
                    entry.Geometry.Observe(mesh);
                    if (boneRig != null)
                    {
                        if (renderer != null) entry.Geometry.Observe(renderer);
                        ObserveBoneRig(boneRig, entry.Geometry);
                    }
                    observedOk = true;
                }
                catch
                {
                    entry.Geometry.Invalidate();
                    valid = false;
                    verts = 0;
                    tris = 0;
                }
                if (observedOk)
                {
                    if (MaskStatsCache.Count >= 64)
                    {
                        MaskStatsCache[0].Geometry.Invalidate();
                        MaskStatsCache.RemoveAt(0);
                    }
                    MaskStatsCache.Add(entry);
                }
            }
            protectedVertices = verts;
            protectedTriangles = tris;
            return valid;
        }

        internal static int[] ResolveBlendShapeIndices(Mesh mesh, DecimationMask mask, out List<string>? missingNames)
        {
            missingNames = null;
            var count = mesh.blendShapeCount;
            switch (mask.BlendShapeMode)
            {
                case BlendShapeProtectionMode.All:
                {
                    var all = new int[count];
                    for (var i = 0; i < count; i++) all[i] = i;
                    return all;
                }
                case BlendShapeProtectionMode.Selected:
                {
                    if (mask.BlendShapeNames == null || mask.BlendShapeNames.Count == 0)
                        return Array.Empty<int>();
                    var seenNames = new HashSet<string>(StringComparer.Ordinal);
                    var indices = new List<int>();
                    for (var i = 0; i < mask.BlendShapeNames.Count; i++)
                    {
                        var name = mask.BlendShapeNames[i];
                        if (string.IsNullOrWhiteSpace(name) || !seenNames.Add(name))
                            continue;
                        var index = mesh.GetBlendShapeIndex(name);
                        if (index >= 0)
                        {
                            indices.Add(index);
                        }
                        else
                        {
                            missingNames ??= new List<string>();
                            missingNames.Add(name);
                        }
                    }
                    indices.Sort();
                    return indices.ToArray();
                }
                case BlendShapeProtectionMode.NameFilter:
                {
                    if (!HasFilterTokens(mask.BlendShapeFilter) || count == 0)
                        return Array.Empty<int>();
                    var indices = new List<int>();
                    for (var i = 0; i < count; i++)
                    {
                        if (MatchesBlendShapeFilter(mesh.GetBlendShapeName(i), mask.BlendShapeFilter))
                            indices.Add(i);
                    }
                    return indices.ToArray();
                }
                default:
                    throw new InvalidOperationException($"Unsupported blendshape protection mode '{mask.BlendShapeMode}'.");
            }
        }

        internal static int[] GetBlendShapeMovedVertexCounts(Mesh mesh, float threshold)
        {
            var clampedThreshold = float.IsNaN(threshold) || float.IsInfinity(threshold) || threshold < 0f
                ? DecimationMask.DefaultBlendShapeDeltaThreshold
                : threshold;
            var cached = BlendShapeCountsCache.Find(c => c.Mesh == mesh && c.Threshold.Equals(clampedThreshold) && !c.Geometry.IsInvalidated);
            if (cached != null)
                return cached.Counts;

            var shapeCount = mesh.blendShapeCount;
            var vertexCount = mesh.vertexCount;
            var counts = new int[shapeCount];
            if (shapeCount > 0 && vertexCount > 0)
            {
                var thresholdSq = (double)clampedThreshold * clampedThreshold;
                var deltaBuffer = new Vector3[vertexCount];
                var moved = new bool[vertexCount];
                for (var shapeIndex = 0; shapeIndex < shapeCount; shapeIndex++)
                {
                    Array.Clear(moved, 0, vertexCount);
                    var frameCount = mesh.GetBlendShapeFrameCount(shapeIndex);
                    for (var frame = 0; frame < frameCount; frame++)
                    {
                        mesh.GetBlendShapeFrameVertices(shapeIndex, frame, deltaBuffer, null, null);
                        for (var v = 0; v < vertexCount; v++)
                        {
                            if (moved[v]) continue;
                            var d = deltaBuffer[v];
                            var sq = (double)d.x * d.x + (double)d.y * d.y + (double)d.z * d.z;
                            if (sq > thresholdSq || double.IsNaN(sq))
                                moved[v] = true;
                        }
                    }
                    var total = 0;
                    for (var v = 0; v < vertexCount; v++)
                        if (moved[v]) total++;
                    counts[shapeIndex] = total;
                }
            }

            if (BlendShapeCountsCache.Count >= 16)
            {
                BlendShapeCountsCache[0].Geometry.Invalidate();
                BlendShapeCountsCache.RemoveAt(0);
            }
            var entry = new BlendShapeCountsCacheEntry { Mesh = mesh, Threshold = clampedThreshold, Counts = counts };
            entry.Geometry.Observe(mesh);
            BlendShapeCountsCache.Add(entry);
            return counts;
        }

        private static bool SameLayout(Mesh source, Mesh input)
        {
            if (ReferenceEquals(source, input))
                return true;
            if (source.vertexCount != input.vertexCount || source.subMeshCount != input.subMeshCount)
                return false;
            var sourceUv = MeshDataHelpers.ReadUv0Editor(source);
            var inputUv = MeshDataHelpers.ReadUv0Editor(input);
            if (sourceUv.Length != inputUv.Length)
                return false;
            for (var i = 0; i < sourceUv.Length; i++)
            {
                if (!sourceUv[i].x.Equals(inputUv[i].x) || !sourceUv[i].y.Equals(inputUv[i].y))
                    return false;
            }
            for (var slot = 0; slot < source.subMeshCount; slot++)
            {
                var topology = source.GetTopology(slot);
                if (topology != input.GetTopology(slot))
                    return false;
                if (topology != MeshTopology.Triangles)
                    continue;
                var original = MeshDataHelpers.ReadSubMeshTrianglesEditor(source, slot);
                var faces = new HashSet<(int, int, int)>(original.Length / 3);
                for (var i = 0; i < original.Length; i += 3)
                    faces.Add((original[i], original[i + 1], original[i + 2]));
                var prepared = MeshDataHelpers.ReadSubMeshTrianglesEditor(input, slot);
                for (var i = 0; i < prepared.Length; i += 3)
                    if (!faces.Contains((prepared[i], prepared[i + 1], prepared[i + 2])))
                        return false;
            }

            return true;
        }

        internal sealed class BonePickerItem
        {
            internal string CanonicalName = string.Empty;
            internal string RawName = string.Empty;
            internal string FullPath = string.Empty;
            internal Transform Transform = null!;
            internal int Depth;
            internal int ParentIndex = -1;
            internal int VertexCount;
            internal int AnyWeightVertexCount;
            internal int DuplicateNameCount = 1;
            internal bool IsInSkinBones;
        }

        internal sealed class BoneRigContext
        {
            internal SkinnedMeshRenderer Renderer = null!;
            internal GameObject? AvatarRoot;
            internal Transform[] RawBones = Array.Empty<Transform>();
            internal Transform?[] MappedBones = Array.Empty<Transform?>();
            internal Dictionary<Transform, Transform> BoneMap = new();
            internal Dictionary<Transform, HashSet<string>>? MergedAliases;
            internal BuildBoneSnapshot? Snapshot;
            internal string PaletteKey = string.Empty;
        }

        private static GameObject? FindAvatarRoot(Transform transform)
        {
#if ENABLE_MODULAR_AVATAR
            var avatarRoot = nadena.dev.ndmf.runtime.RuntimeUtil.FindAvatarInParents(transform);
            if (avatarRoot != null) return avatarRoot.gameObject;
#endif
            var animator = transform.GetComponentInParent<Animator>(true);
            if (animator != null) return animator.gameObject;
            return transform.root != null ? transform.root.gameObject : null;
        }

        private static bool TryMapBone(Transform? bone, Dictionary<Transform, Transform> boneMap, out Transform? mapped)
        {
            mapped = bone;
            if (bone == null || boneMap.Count == 0) return true;
            var current = bone;
            var remaining = boneMap.Count + 1;
            while (current != null && boneMap.TryGetValue(current, out var next))
            {
                if (--remaining == 0)
                {
                    mapped = null;
                    return false;
                }
                current = next;
            }
            mapped = current;
            return true;
        }

        private static bool TryFindFailedMergeError(
            Transform? start,
            Transform? stopAt,
            Dictionary<Transform, string>? failedMergeRoots,
            out string? error)
        {
            error = null;
            if (start == null || failedMergeRoots == null || failedMergeRoots.Count == 0)
                return false;
            var cur = start;
            var visited = new HashSet<Transform>();
            var steps = 0;
            while (cur != null && visited.Add(cur) && steps++ < MaxBoneHierarchyDepth)
            {
                if (failedMergeRoots.TryGetValue(cur, out error))
                    return true;
                if (stopAt != null && cur == stopAt)
                    break;
                cur = cur.parent;
            }
            return false;
        }

        private static bool TryFindFailedMergeAlongMapping(
            Transform? bone,
            Transform? stopAt,
            Dictionary<Transform, Transform> boneMap,
            Dictionary<Transform, string>? failedMergeRoots,
            out string? error)
        {
            error = null;
            if (bone == null || failedMergeRoots == null || failedMergeRoots.Count == 0)
                return false;
            var current = bone;
            var remaining = boneMap.Count + 1;
            while (current != null)
            {
                if (TryFindFailedMergeError(current, stopAt, failedMergeRoots, out error))
                    return true;
                if (!boneMap.TryGetValue(current, out var next) || --remaining == 0)
                    break;
                current = next;
            }
            return false;
        }

        private static Transform? MapBoneStrict(Transform? bone, Dictionary<Transform, Transform> boneMap)
        {
            if (!TryMapBone(bone, boneMap, out var mapped))
                throw new InvalidOperationException("Cyclic Modular Avatar bone mapping detected.");
            return mapped;
        }

        private static string GetCanonicalName(BuildBoneSnapshot? snapshot, Transform transform)
            => snapshot != null && snapshot.AuthoredCanonicalName.TryGetValue(transform, out var authored)
                ? authored
                : transform.name;

        private static string GetRawName(BuildBoneSnapshot? snapshot, Transform transform)
            => snapshot != null && snapshot.AuthoredRawName.TryGetValue(transform, out var authored)
                ? authored
                : transform.name;

        internal static string GetBoneCanonicalName(BoneRigContext rig, Transform transform)
            => GetCanonicalName(rig.Snapshot, transform);

        internal static BoneRigContext CaptureBoneRig(SkinnedMeshRenderer skin, ComputeContext? context = null, bool strict = true)
        {
            var avatarRoot = FindAvatarRoot(skin.transform);
            BuildBoneSnapshot? snapshot = null;
            if (avatarRoot != null)
                BuildBoneSnapshots.TryGetValue(avatarRoot, out snapshot);
            if (strict && snapshot != null)
            {
                if (!string.IsNullOrEmpty(snapshot.CaptureError))
                    throw new InvalidOperationException(snapshot.CaptureError);
                if (snapshot.InvalidRenderers.TryGetValue(skin, out var invalidReason))
                    throw new InvalidOperationException(invalidReason);
            }

            var rawBones = skin.bones ?? Array.Empty<Transform>();
            Dictionary<Transform, Transform> boneMap;
            Dictionary<Transform, string>? failedMergeRoots = null;
#if ENABLE_MODULAR_AVATAR
            boneMap = AutomaticJointProtection.GetClothingBoneMap(avatarRoot, context, out failedMergeRoots);
#else
            boneMap = new Dictionary<Transform, Transform>();
#endif
            Dictionary<Transform, HashSet<string>>? mergedAliases = null;
            if (snapshot != null && snapshot.RendererMergedAliases.TryGetValue(skin, out var snapshotAliases))
            {
                if (boneMap.Count == 0)
                {
                    mergedAliases = snapshotAliases;
                }
                else
                {
                    mergedAliases = new Dictionary<Transform, HashSet<string>>(snapshotAliases.Count);
                    foreach (var kv in snapshotAliases)
                        mergedAliases[kv.Key] = new HashSet<string>(kv.Value, StringComparer.Ordinal);
                }
            }

            var observed = context != null ? new HashSet<Transform>() : null;
            var stopAt = avatarRoot != null ? avatarRoot.transform : null;
            if (boneMap.Count > 0 || (failedMergeRoots != null && failedMergeRoots.Count > 0))
            {
                for (var i = 0; i < rawBones.Length; i++)
                {
                    var cur = rawBones[i];
                    var visitedRaw = new HashSet<Transform>();
                    var steps = 0;
                    while (cur != null)
                    {
                        if (!visitedRaw.Add(cur))
                        {
                            if (strict) throw new InvalidOperationException("Bone hierarchy cycle detected.");
                            break;
                        }
                        if (++steps > MaxBoneHierarchyDepth)
                        {
                            if (strict) throw new InvalidOperationException("Bone hierarchy exceeded the maximum supported depth.");
                            break;
                        }
                        if (strict && TryFindFailedMergeAlongMapping(cur, stopAt, boneMap, failedMergeRoots, out var mergeError))
                            throw new InvalidOperationException($"Failed to resolve Modular Avatar bone mapping: {mergeError}");
                        Transform? mapped;
                        if (strict)
                            mapped = MapBoneStrict(cur, boneMap);
                        else if (!TryMapBone(cur, boneMap, out mapped))
                            mapped = cur;

                        if (observed != null && context != null && observed.Add(cur))
                        {
                            context.ObservePath(cur);
                            context.Observe(cur.gameObject, g => g.name);
                            context.Observe(cur, t => (t.name, t.parent));
                        }

                        if (mapped != null && mapped != cur)
                        {
                            var rawName = GetRawName(snapshot, cur);
                            var canonicalName = GetCanonicalName(snapshot, mapped);
                            if (!string.Equals(rawName, canonicalName, StringComparison.Ordinal))
                            {
                                mergedAliases ??= new Dictionary<Transform, HashSet<string>>();
                                if (!mergedAliases.TryGetValue(mapped, out var aliases))
                                {
                                    aliases = new HashSet<string>(StringComparer.Ordinal);
                                    mergedAliases[mapped] = aliases;
                                }
                                aliases.Add(rawName);
                            }
                        }
                        if (stopAt != null && (cur == stopAt || mapped == stopAt)) break;
                        cur = cur.parent;
                    }
                }
            }

            var mappedBones = new Transform?[rawBones.Length];
            ulong h1 = 14695981039346656037UL;
            ulong h2 = 1099511628211UL;
            void MixInt(int value)
            {
                unchecked
                {
                    h1 = (h1 ^ (uint)value) * 1099511628211UL;
                    h2 = (h2 * 6364136223846793005UL) ^ (uint)(value + 0x9e3779b9);
                }
            }
            void MixString(string? text)
            {
                if (string.IsNullOrEmpty(text))
                {
                    MixInt(0);
                    return;
                }
                MixInt(text!.Length);
                for (var i = 0; i < text.Length; i++) MixInt(text[i]);
            }
            void MixAliases(Transform target)
            {
                if (mergedAliases == null || !mergedAliases.TryGetValue(target, out var aliases) || aliases.Count == 0)
                {
                    MixInt(0);
                    return;
                }
                var sorted = aliases.OrderBy(a => a, StringComparer.Ordinal).ToArray();
                MixInt(sorted.Length);
                for (var a = 0; a < sorted.Length; a++) MixString(sorted[a]);
            }

            MixInt(snapshot != null ? 1 : 0);
            MixInt(rawBones.Length);
            for (var i = 0; i < rawBones.Length; i++)
            {
                var raw = rawBones[i];
                Transform? mapped;
                if (strict)
                    mapped = MapBoneStrict(raw, boneMap);
                else if (!TryMapBone(raw, boneMap, out mapped))
                    mapped = raw;
                mappedBones[i] = mapped;
                if (raw == null)
                {
                    MixInt(-1);
                    continue;
                }
                var effectiveMapped = mapped ?? raw;
                MixInt(raw.GetInstanceID());
                MixString(GetRawName(snapshot, raw));
                MixInt(effectiveMapped.GetInstanceID());
                MixString(GetCanonicalName(snapshot, effectiveMapped));
                MixAliases(effectiveMapped);

                // Walk ancestors to include parent chain in palette hash and observations.
                var visited = new HashSet<Transform>();
                var cur = raw;
                var steps = 0;
                while (cur != null)
                {
                    if (!visited.Add(cur))
                    {
                        if (strict) throw new InvalidOperationException("Bone hierarchy cycle detected.");
                        break;
                    }
                    if (++steps > MaxBoneHierarchyDepth)
                    {
                        if (strict) throw new InvalidOperationException("Bone hierarchy exceeded the maximum supported depth.");
                        break;
                    }
                    if (strict && TryFindFailedMergeAlongMapping(cur, stopAt, boneMap, failedMergeRoots, out var chainedMergeError))
                        throw new InvalidOperationException($"Failed to resolve Modular Avatar bone mapping: {chainedMergeError}");
                    Transform? mappedCur;
                    if (strict)
                        mappedCur = MapBoneStrict(cur, boneMap) ?? cur;
                    else
                        mappedCur = TryMapBone(cur, boneMap, out var mc) && mc != null ? mc : cur;
                    if (observed != null && context != null)
                    {
                        if (observed.Add(cur))
                        {
                            context.ObservePath(cur);
                            context.Observe(cur.gameObject, g => g.name);
                            context.Observe(cur, t => (t.name, t.parent));
                        }
                        if (mappedCur != cur && observed.Add(mappedCur))
                        {
                            context.ObservePath(mappedCur);
                            context.Observe(mappedCur.gameObject, g => g.name);
                            context.Observe(mappedCur, t => (t.name, t.parent));
                        }
                    }
                    MixString(GetCanonicalName(snapshot, mappedCur));
                    MixString(GetRawName(snapshot, cur));
                    MixAliases(mappedCur);
                    if (stopAt != null && (cur == stopAt || mappedCur == stopAt)) break;
                    cur = mappedCur.parent;
                }
            }

            return new BoneRigContext
            {
                Renderer = skin,
                AvatarRoot = avatarRoot,
                RawBones = rawBones,
                MappedBones = mappedBones,
                BoneMap = boneMap,
                MergedAliases = mergedAliases,
                Snapshot = snapshot,
                PaletteKey = $"{skin.GetInstanceID()}:{h1:x16}{h2:x16}",
            };
        }

        private static void ObserveBoneRig(BoneRigContext rig, ComputeContext context)
        {
#if ENABLE_MODULAR_AVATAR
            if (rig.AvatarRoot != null)
                AutomaticJointProtection.GetClothingBoneMap(rig.AvatarRoot, context);
#endif
            var observed = new HashSet<Transform>();
            var stopAt = rig.AvatarRoot != null ? rig.AvatarRoot.transform : null;
            for (var i = 0; i < rig.RawBones.Length; i++)
            {
                if (rig.BoneMap.Count > 0)
                {
                    var rawCur = rig.RawBones[i];
                    var visitedRaw = new HashSet<Transform>();
                    var rawSteps = 0;
                    while (rawCur != null)
                    {
                        if (!visitedRaw.Add(rawCur))
                            throw new InvalidOperationException("Bone hierarchy cycle detected.");
                        if (++rawSteps > MaxBoneHierarchyDepth)
                            throw new InvalidOperationException("Bone hierarchy exceeded the maximum supported depth.");
                        var mappedRaw = MapBoneStrict(rawCur, rig.BoneMap) ?? rawCur;
                        if (observed.Add(rawCur))
                        {
                            context.ObservePath(rawCur);
                            context.Observe(rawCur.gameObject, g => g.name);
                            context.Observe(rawCur, t => (t.name, t.parent));
                        }
                        if (mappedRaw != rawCur && observed.Add(mappedRaw))
                        {
                            context.ObservePath(mappedRaw);
                            context.Observe(mappedRaw.gameObject, g => g.name);
                            context.Observe(mappedRaw, t => (t.name, t.parent));
                        }
                        if (stopAt != null && (rawCur == stopAt || mappedRaw == stopAt)) break;
                        rawCur = rawCur.parent;
                    }
                }

                var cur = rig.RawBones[i];
                var visited = new HashSet<Transform>();
                var steps = 0;
                while (cur != null)
                {
                    if (!visited.Add(cur))
                        throw new InvalidOperationException("Bone hierarchy cycle detected.");
                    if (++steps > MaxBoneHierarchyDepth)
                        throw new InvalidOperationException("Bone hierarchy exceeded the maximum supported depth.");
                    var mappedCur = MapBoneStrict(cur, rig.BoneMap) ?? cur;
                    if (observed.Add(cur))
                    {
                        context.ObservePath(cur);
                        context.Observe(cur.gameObject, g => g.name);
                        context.Observe(cur, t => (t.name, t.parent));
                    }
                    if (mappedCur != cur && observed.Add(mappedCur))
                    {
                        context.ObservePath(mappedCur);
                        context.Observe(mappedCur.gameObject, g => g.name);
                        context.Observe(mappedCur, t => (t.name, t.parent));
                    }
                    if (stopAt != null && (cur == stopAt || mappedCur == stopAt)) break;
                    cur = mappedCur.parent;
                }
            }
        }

        private static bool IsWeightMatch(float combinedWeight, float threshold)
            => combinedWeight > 0f && (threshold <= 0f || combinedWeight >= threshold - 1e-6f);

        private static bool MatchTransformNames(
            BoneRigContext rig,
            Transform raw,
            Transform mapped,
            HashSet<string> names,
            HashSet<string>? matchedNames)
        {
            var hit = false;
            var canonicalName = GetCanonicalName(rig.Snapshot, mapped);
            if (names.Contains(canonicalName))
            {
                matchedNames?.Add(canonicalName);
                hit = true;
            }
            var rawName = GetRawName(rig.Snapshot, raw);
            if (!string.Equals(rawName, canonicalName, StringComparison.Ordinal) && names.Contains(rawName))
            {
                matchedNames?.Add(rawName);
                hit = true;
            }
            if (rig.MergedAliases != null && rig.MergedAliases.TryGetValue(mapped, out var aliases))
            {
                foreach (var alias in aliases)
                {
                    if (names.Contains(alias))
                    {
                        matchedNames?.Add(alias);
                        hit = true;
                    }
                }
            }
            return hit;
        }

        private static bool MatchTransformFilter(
            BoneRigContext rig,
            Transform raw,
            Transform mapped,
            string? filter)
        {
            var canonicalName = GetCanonicalName(rig.Snapshot, mapped);
            if (MatchesNameFilter(canonicalName, filter)) return true;
            var rawName = GetRawName(rig.Snapshot, raw);
            if (!string.Equals(rawName, canonicalName, StringComparison.Ordinal) && MatchesNameFilter(rawName, filter))
                return true;
            if (rig.MergedAliases != null && rig.MergedAliases.TryGetValue(mapped, out var aliases))
            {
                foreach (var alias in aliases)
                {
                    if (MatchesNameFilter(alias, filter))
                        return true;
                }
            }
            return false;
        }

        private static bool SlotMatchesName(BoneRigContext rig, int slot, HashSet<string> names, HashSet<string>? matchedNames = null)
        {
            var raw = rig.RawBones[slot];
            if (raw == null) return false;
            var mapped = rig.MappedBones[slot] ?? raw;
            return MatchTransformNames(rig, raw, mapped, names, matchedNames);
        }

        private static bool SlotMatchesFilter(BoneRigContext rig, int slot, string? filter)
        {
            var raw = rig.RawBones[slot];
            if (raw == null) return false;
            var mapped = rig.MappedBones[slot] ?? raw;
            return MatchTransformFilter(rig, raw, mapped, filter);
        }

        private static bool AncestorMatchesName(BoneRigContext rig, int slot, HashSet<string> names, HashSet<string>? matchedNames = null)
        {
            var raw = rig.RawBones[slot];
            if (raw == null) return false;
            var mappedStart = rig.MappedBones[slot] ?? raw;
            var stopAt = rig.AvatarRoot != null ? rig.AvatarRoot.transform : null;
            var cur = mappedStart.parent;
            var visited = new HashSet<Transform> { raw, mappedStart };
            var hit = false;
            var steps = 0;
            while (cur != null)
            {
                if (!visited.Add(cur))
                    throw new InvalidOperationException("Bone hierarchy cycle detected.");
                if (++steps > MaxBoneHierarchyDepth)
                    throw new InvalidOperationException("Bone hierarchy exceeded the maximum supported depth.");
                var mappedCur = MapBoneStrict(cur, rig.BoneMap) ?? cur;
                if (stopAt != null && (cur == stopAt || mappedCur == stopAt)) break;
                if (MatchTransformNames(rig, cur, mappedCur, names, matchedNames))
                    hit = true;
                cur = mappedCur.parent;
            }
            return hit;
        }

        private static bool AncestorMatchesFilter(BoneRigContext rig, int slot, string? filter)
        {
            var raw = rig.RawBones[slot];
            if (raw == null) return false;
            var mappedStart = rig.MappedBones[slot] ?? raw;
            var stopAt = rig.AvatarRoot != null ? rig.AvatarRoot.transform : null;
            var cur = mappedStart.parent;
            var visited = new HashSet<Transform> { raw, mappedStart };
            var steps = 0;
            while (cur != null)
            {
                if (!visited.Add(cur))
                    throw new InvalidOperationException("Bone hierarchy cycle detected.");
                if (++steps > MaxBoneHierarchyDepth)
                    throw new InvalidOperationException("Bone hierarchy exceeded the maximum supported depth.");
                var mappedCur = MapBoneStrict(cur, rig.BoneMap) ?? cur;
                if (stopAt != null && (cur == stopAt || mappedCur == stopAt)) break;
                if (MatchTransformFilter(rig, cur, mappedCur, filter)) return true;
                cur = mappedCur.parent;
            }
            return false;
        }

        internal static bool[] ResolveBoneSlotMask(
            BoneRigContext rig,
            DecimationMask mask,
            out int directMatchedSlotCount,
            out int totalMatchedSlotCount,
            out int matchedUniqueBoneCount,
            out List<string>? missingNames)
        {
            var slotCount = rig.RawBones.Length;
            var matched = new bool[slotCount];
            directMatchedSlotCount = 0;
            totalMatchedSlotCount = 0;
            matchedUniqueBoneCount = 0;
            missingNames = null;

            var matchedBoneNames = new HashSet<string>(StringComparer.Ordinal);
            switch (mask.BoneWeightMode)
            {
                case BoneWeightProtectionMode.Selected:
                {
                    if (mask.BoneNames == null || mask.BoneNames.Count == 0)
                        return matched;
                    var orderedDistinct = new List<string>();
                    var nameSet = new HashSet<string>(StringComparer.Ordinal);
                    for (var i = 0; i < mask.BoneNames.Count; i++)
                    {
                        var name = mask.BoneNames[i];
                        if (!string.IsNullOrWhiteSpace(name) && nameSet.Add(name))
                            orderedDistinct.Add(name);
                    }
                    if (nameSet.Count == 0)
                        return matched;

                    var foundNames = new HashSet<string>(StringComparer.Ordinal);
                    for (var slot = 0; slot < slotCount; slot++)
                    {
                        var direct = SlotMatchesName(rig, slot, nameSet, foundNames);
                        var viaAncestor = mask.IncludeChildBones && AncestorMatchesName(rig, slot, nameSet, foundNames);
                        if (direct) directMatchedSlotCount++;
                        if (direct || viaAncestor)
                        {
                            matched[slot] = true;
                            totalMatchedSlotCount++;
                            var t = rig.MappedBones[slot] ?? rig.RawBones[slot];
                            var canonical = t != null ? GetCanonicalName(rig.Snapshot, t) : null;
                            if (!string.IsNullOrEmpty(canonical)) matchedBoneNames.Add(canonical!);
                        }
                    }

                    for (var i = 0; i < orderedDistinct.Count; i++)
                    {
                        if (!foundNames.Contains(orderedDistinct[i]))
                        {
                            missingNames ??= new List<string>();
                            missingNames.Add(orderedDistinct[i]);
                        }
                    }
                    matchedUniqueBoneCount = matchedBoneNames.Count;
                    return matched;
                }
                case BoneWeightProtectionMode.NameFilter:
                {
                    if (!HasFilterTokens(mask.BoneNameFilter) || slotCount == 0)
                        return matched;
                    for (var slot = 0; slot < slotCount; slot++)
                    {
                        var direct = SlotMatchesFilter(rig, slot, mask.BoneNameFilter);
                        var viaAncestor = mask.IncludeChildBones && AncestorMatchesFilter(rig, slot, mask.BoneNameFilter);
                        if (direct) directMatchedSlotCount++;
                        if (direct || viaAncestor)
                        {
                            matched[slot] = true;
                            totalMatchedSlotCount++;
                            var t = rig.MappedBones[slot] ?? rig.RawBones[slot];
                            var canonical = t != null ? GetCanonicalName(rig.Snapshot, t) : null;
                            if (!string.IsNullOrEmpty(canonical)) matchedBoneNames.Add(canonical!);
                        }
                    }
                    matchedUniqueBoneCount = matchedBoneNames.Count;
                    return matched;
                }
                default:
                    throw new InvalidOperationException($"Unsupported bone weight protection mode '{mask.BoneWeightMode}'.");
            }
        }

        internal static bool[] ResolveBoneSlotMask(
            SkinnedMeshRenderer skin,
            DecimationMask mask,
            out int matchedUniqueBoneCount,
            out int totalUniqueSkinBoneCount,
            out List<string>? missingNames)
        {
            var rig = CaptureBoneRig(skin, null, strict: true);
            var uniqueSkinNames = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < rig.RawBones.Length; i++)
            {
                var t = rig.MappedBones[i] ?? rig.RawBones[i];
                if (t != null) uniqueSkinNames.Add(GetCanonicalName(rig.Snapshot, t));
            }
            totalUniqueSkinBoneCount = uniqueSkinNames.Count;
            return ResolveBoneSlotMask(rig, mask, out _, out _, out matchedUniqueBoneCount, out missingNames);
        }

        internal static bool TryResolveDroppedBone(
            SkinnedMeshRenderer skin,
            Transform dragged,
            out string canonicalName,
            out bool requiresIncludeChildren)
        {
            canonicalName = string.Empty;
            requiresIncludeChildren = false;
            if (skin == null || dragged == null) return false;
            var rig = CaptureBoneRig(skin, null, strict: false);
            var mappedDragged = TryMapBone(dragged, rig.BoneMap, out var md) && md != null ? md : dragged;
            var stopAt = rig.AvatarRoot != null ? rig.AvatarRoot.transform : null;

            for (var i = 0; i < rig.RawBones.Length; i++)
            {
                var raw = rig.RawBones[i];
                if (raw == null) continue;
                var mapped = rig.MappedBones[i] ?? raw;
                if (raw == dragged || mapped == mappedDragged || mapped == dragged)
                {
                    canonicalName = GetCanonicalName(rig.Snapshot, mapped);
                    requiresIncludeChildren = false;
                    return true;
                }
            }

            if (stopAt != null && (dragged == stopAt || mappedDragged == stopAt))
                return false;

            for (var i = 0; i < rig.RawBones.Length; i++)
            {
                var raw = rig.RawBones[i];
                if (raw == null) continue;
                var mappedStart = rig.MappedBones[i] ?? raw;
                var cur = mappedStart.parent;
                var visited = new HashSet<Transform> { raw, mappedStart };
                var steps = 0;
                while (cur != null && visited.Add(cur) && steps++ < MaxBoneHierarchyDepth)
                {
                    var mappedCur = TryMapBone(cur, rig.BoneMap, out var mc) && mc != null ? mc : cur;
                    if (stopAt != null && (cur == stopAt || mappedCur == stopAt)) break;
                    if (cur == dragged || mappedCur == mappedDragged || mappedCur == dragged)
                    {
                        canonicalName = GetCanonicalName(rig.Snapshot, mappedCur);
                        requiresIncludeChildren = true;
                        return true;
                    }
                    cur = mappedCur.parent;
                }
            }

            return false;
        }

        internal static List<string> ResolveDroppedBoneDescendantNames(SkinnedMeshRenderer skin, Transform dragged)
        {
            var result = new List<string>();
            if (skin == null || dragged == null) return result;
            var rig = CaptureBoneRig(skin, null, strict: false);
            var mappedDragged = TryMapBone(dragged, rig.BoneMap, out var md) && md != null ? md : dragged;
            var stopAt = rig.AvatarRoot != null ? rig.AvatarRoot.transform : null;
            if (stopAt != null && (dragged == stopAt || mappedDragged == stopAt))
                return result;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < rig.RawBones.Length; i++)
            {
                var raw = rig.RawBones[i];
                if (raw == null) continue;
                var mappedStart = rig.MappedBones[i] ?? raw;
                var cur = mappedStart;
                var visited = new HashSet<Transform>();
                var steps = 0;
                while (cur != null && visited.Add(cur) && steps++ < MaxBoneHierarchyDepth)
                {
                    var mappedCur = TryMapBone(cur, rig.BoneMap, out var mc) && mc != null ? mc : cur;
                    if (stopAt != null && (cur == stopAt || mappedCur == stopAt)) break;
                    if (cur == dragged || mappedCur == mappedDragged || mappedCur == dragged)
                    {
                        var canonical = GetCanonicalName(rig.Snapshot, mappedStart);
                        if (!string.IsNullOrEmpty(canonical) && seen.Add(canonical))
                            result.Add(canonical);
                        break;
                    }
                    cur = mappedCur.parent;
                }
            }
            return result;
        }

        internal static BonePickerItem[] GetBonePickerItems(SkinnedMeshRenderer skin, Mesh mesh, float threshold)
        {
            if (skin == null || mesh == null) return Array.Empty<BonePickerItem>();
            var clampedThreshold = float.IsNaN(threshold) || float.IsInfinity(threshold)
                ? DecimationMask.DefaultBoneWeightThreshold
                : Mathf.Clamp01(threshold);
            var rig = CaptureBoneRig(skin, null, strict: false);
            var snapshot = rig.Snapshot;
            var slotCount = rig.RawBones.Length;
            if (slotCount == 0) return Array.Empty<BonePickerItem>();

            // Map each bone slot to its transform node and build true hierarchy nodes without collapsing duplicate names.
            var stopAt = rig.AvatarRoot != null ? rig.AvatarRoot.transform : null;
            var skinTransforms = new HashSet<Transform>();
            for (var i = 0; i < slotCount; i++)
            {
                var t = rig.MappedBones[i] ?? rig.RawBones[i];
                if (t != null) skinTransforms.Add(t);
            }

            var byTransform = new Dictionary<Transform, BonePickerItem>();
            var nodes = new List<BonePickerItem>();
            var transformToNodeIndex = new Dictionary<Transform, int>();
            var slotToNodeIndex = new int[slotCount];
            for (var i = 0; i < slotCount; i++) slotToNodeIndex[i] = -1;

            string BuildPath(Transform t)
            {
                var parts = new List<string>();
                var cur = t;
                var visited = new HashSet<Transform>();
                var steps = 0;
                while (cur != null && visited.Add(cur) && steps++ < MaxBoneHierarchyDepth)
                {
                    if (stopAt != null && cur == stopAt) break;
                    parts.Add(GetCanonicalName(snapshot, cur));
                    cur = cur.parent;
                }
                parts.Reverse();
                return string.Join("/", parts);
            }

            int GetOrAddNode(Transform mapped, Transform raw, bool inSkin)
            {
                if (transformToNodeIndex.TryGetValue(mapped, out var existingIdx))
                {
                    if (inSkin) nodes[existingIdx].IsInSkinBones = true;
                    return existingIdx;
                }
                var item = new BonePickerItem
                {
                    CanonicalName = GetCanonicalName(snapshot, mapped),
                    RawName = GetRawName(snapshot, raw),
                    FullPath = BuildPath(mapped),
                    Transform = mapped,
                    IsInSkinBones = inSkin,
                };
                var idx = nodes.Count;
                nodes.Add(item);
                byTransform[mapped] = item;
                transformToNodeIndex[mapped] = idx;
                return idx;
            }

            for (var i = 0; i < slotCount; i++)
            {
                var raw = rig.RawBones[i];
                if (raw == null) continue;
                var mapped = rig.MappedBones[i] ?? raw;
                slotToNodeIndex[i] = GetOrAddNode(mapped, raw, inSkin: true);

                var cur = mapped.parent;
                var visited = new HashSet<Transform> { raw, mapped };
                var steps = 0;
                while (cur != null && visited.Add(cur) && steps++ < MaxBoneHierarchyDepth)
                {
                    var mappedCur = TryMapBone(cur, rig.BoneMap, out var mc) && mc != null ? mc : cur;
                    if (stopAt != null && (cur == stopAt || mappedCur == stopAt) && !skinTransforms.Contains(mappedCur))
                        break;
                    GetOrAddNode(mappedCur, cur, inSkin: skinTransforms.Contains(mappedCur));
                    cur = mappedCur.parent;
                }
            }

            var nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < nodes.Count; i++)
            {
                var name = nodes[i].CanonicalName;
                nameCounts[name] = nameCounts.TryGetValue(name, out var c) ? c + 1 : 1;
            }
            for (var i = 0; i < nodes.Count; i++)
                nodes[i].DuplicateNameCount = nameCounts[nodes[i].CanonicalName];

            // Accumulate per-transform vertex counts from Mesh bone weights.
            var vertexCount = mesh.vertexCount;
            using var bonesPerVertex = mesh.GetBonesPerVertex();
            using var allWeights = mesh.GetAllBoneWeights();
            if (vertexCount > 0 && bonesPerVertex.Length == vertexCount && nodes.Count > 0)
            {
                var threshCounts = new int[nodes.Count];
                var anyCounts = new int[nodes.Count];
                var vertSums = new float[nodes.Count];
                var touched = new List<int>(8);
                var offset = 0;
                for (var v = 0; v < vertexCount; v++)
                {
                    var count = bonesPerVertex[v];
                    touched.Clear();
                    for (var j = 0; j < count; j++)
                    {
                        var bw = allWeights[offset + j];
                        if (float.IsNaN(bw.weight) || float.IsInfinity(bw.weight) || bw.weight <= 0f || (uint)bw.boneIndex >= (uint)slotCount)
                            continue;
                        var ni = slotToNodeIndex[bw.boneIndex];
                        if (ni < 0) continue;
                        if (vertSums[ni] == 0f) touched.Add(ni);
                        vertSums[ni] += bw.weight;
                    }
                    offset += count;
                    for (var t = 0; t < touched.Count; t++)
                    {
                        var ni = touched[t];
                        var sum = vertSums[ni];
                        vertSums[ni] = 0f;
                        if (sum > 0f) anyCounts[ni]++;
                        if (IsWeightMatch(sum, clampedThreshold)) threshCounts[ni]++;
                    }
                }

                for (var i = 0; i < nodes.Count; i++)
                {
                    nodes[i].VertexCount = threshCounts[i];
                    nodes[i].AnyWeightVertexCount = anyCounts[i];
                }
            }

            // Build parent-child adjacency among collected transforms, then emit DFS pre-order.
            var childrenMap = new Dictionary<Transform, List<BonePickerItem>>();
            var roots = new List<BonePickerItem>();
            foreach (var item in nodes)
            {
                var p = item.Transform.parent;
                var mappedP = p != null ? (TryMapBone(p, rig.BoneMap, out var mp) && mp != null ? mp : p) : null;
                if (mappedP != null && mappedP != item.Transform && byTransform.ContainsKey(mappedP))
                {
                    if (!childrenMap.TryGetValue(mappedP, out var list))
                    {
                        list = new List<BonePickerItem>();
                        childrenMap[mappedP] = list;
                    }
                    list.Add(item);
                }
                else
                {
                    roots.Add(item);
                }
            }

            static int CompareSiblings(BonePickerItem a, BonePickerItem b)
            {
                var sa = a.Transform.GetSiblingIndex();
                var sb = b.Transform.GetSiblingIndex();
                var cmp = sa.CompareTo(sb);
                if (cmp != 0) return cmp;
                cmp = StringComparer.OrdinalIgnoreCase.Compare(a.CanonicalName, b.CanonicalName);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.FullPath, b.FullPath);
            }

            roots.Sort(CompareSiblings);
            foreach (var list in childrenMap.Values) list.Sort(CompareSiblings);

            var ordered = new List<BonePickerItem>(nodes.Count);
            var emittedTransforms = new HashSet<Transform>();
            void Emit(BonePickerItem node, int depth, int parentIndex)
            {
                if (!emittedTransforms.Add(node.Transform))
                    return;
                node.Depth = depth;
                node.ParentIndex = parentIndex;
                var myIndex = ordered.Count;
                ordered.Add(node);
                if (childrenMap.TryGetValue(node.Transform, out var kids))
                {
                    for (var i = 0; i < kids.Count; i++)
                        Emit(kids[i], depth + 1, myIndex);
                }
            }

            for (var i = 0; i < roots.Count; i++)
                Emit(roots[i], 0, -1);

            if (ordered.Count < nodes.Count)
            {
                var remaining = new List<BonePickerItem>();
                for (var i = 0; i < nodes.Count; i++)
                    if (!emittedTransforms.Contains(nodes[i].Transform))
                        remaining.Add(nodes[i]);
                remaining.Sort(CompareSiblings);
                for (var i = 0; i < remaining.Count; i++)
                    Emit(remaining[i], 0, -1);
            }

            return ordered.ToArray();
        }

        internal static ProtectedVertexSelection Select(Mesh mesh, IEnumerable<DecimationMask> masks)
            => Select(null, mesh, masks, null);

        internal static ProtectedVertexSelection Select(Renderer? renderer, Mesh mesh, IEnumerable<DecimationMask> masks)
            => Select(renderer, mesh, masks, null);

        private static ProtectedVertexSelection Select(Renderer? renderer, Mesh mesh, IEnumerable<DecimationMask> masks, BoneRigContext? boneRig)
        {
            var vertexCount = mesh.vertexCount;
            var selected = new bool[vertexCount];
            Vector2[]? uv = null;
            Vector3[]? deltaBuffer = null;
            Vector3[]? positions = null;
            SurfaceGraph? surfaceGraph = null;
            var hasReadBoneWeights = false;
            byte[]? cachedBonesPerVertex = null;
            BoneWeight1[]? cachedAllWeights = null;

            foreach (var mask in masks.Where(m => m != null && m.Enabled))
            {
                if (mask.Kind == DecimationMaskKind.BoneWeights)
                {
                    if (float.IsNaN(mask.BoneWeightThreshold) || float.IsInfinity(mask.BoneWeightThreshold) ||
                        mask.BoneWeightThreshold < 0f || mask.BoneWeightThreshold > 1f)
                        throw new InvalidOperationException("Bone weight threshold must be a finite number between 0 and 1.");
                    if (float.IsNaN(mask.BoneWeightExpandRadius) || float.IsInfinity(mask.BoneWeightExpandRadius) ||
                        mask.BoneWeightExpandRadius < 0f)
                        throw new InvalidOperationException("Bone weight expand radius must be a finite non-negative number.");
                    if (renderer is not SkinnedMeshRenderer skin)
                        throw new InvalidOperationException("Bone weight protection requires a SkinnedMeshRenderer.");

                    boneRig ??= CaptureBoneRig(skin, null, strict: true);
                    if (boneRig.RawBones.Length == 0)
                        throw new InvalidOperationException("This mesh has no bone weights.");

                    var matchedSlots = ResolveBoneSlotMask(boneRig, mask, out _, out var matchedSlotCount, out _, out var missingBones);
                    switch (mask.BoneWeightMode)
                    {
                        case BoneWeightProtectionMode.Selected:
                            if (mask.BoneNames == null || !mask.BoneNames.Any(n => !string.IsNullOrWhiteSpace(n)))
                                throw new InvalidOperationException("Select at least one bone or remove the empty entry.");
                            if (missingBones != null && missingBones.Count > 0)
                                throw new InvalidOperationException($"Selected bone '{missingBones[0]}' was not found on this renderer.");
                            break;
                        case BoneWeightProtectionMode.NameFilter:
                            if (!HasFilterTokens(mask.BoneNameFilter))
                                throw new InvalidOperationException("Enter a bone name filter or remove the empty entry.");
                            if (matchedSlotCount == 0)
                                throw new InvalidOperationException($"No bones matched filter '{mask.BoneNameFilter.Trim()}'.");
                            break;
                    }

                    if (vertexCount == 0)
                        continue;

                    if (!hasReadBoneWeights)
                    {
                        using var bpv = mesh.GetBonesPerVertex();
                        using var bw = mesh.GetAllBoneWeights();
                        if (bpv.Length != vertexCount)
                            throw new InvalidOperationException("This mesh has no bone weights.");
                        cachedBonesPerVertex = bpv.ToArray();
                        cachedAllWeights = bw.ToArray();
                        var totalWeightRefs = 0;
                        for (var v = 0; v < vertexCount; v++)
                            totalWeightRefs += cachedBonesPerVertex[v];
                        if (totalWeightRefs != cachedAllWeights.Length)
                            throw new InvalidOperationException("Mesh bone weight data is malformed.");
                        var rawBones = boneRig.RawBones;
                        for (var i = 0; i < cachedAllWeights.Length; i++)
                        {
                            var w = cachedAllWeights[i];
                            if (float.IsNaN(w.weight) || float.IsInfinity(w.weight))
                                throw new InvalidOperationException("Mesh contains non-finite bone weights.");
                            if (w.weight <= 0f) continue;
                            if ((uint)w.boneIndex >= (uint)rawBones.Length)
                                throw new InvalidOperationException($"Mesh bone weight references out-of-range bone index {w.boneIndex} (renderer has {rawBones.Length} bones).");
                            if (rawBones[w.boneIndex] == null)
                                throw new InvalidOperationException($"Mesh has positive bone weights on missing bone slot {w.boneIndex}.");
                        }
                        hasReadBoneWeights = true;
                    }

                    if (matchedSlotCount == 0)
                        continue;

                    var threshold = mask.BoneWeightThreshold;
                    var expandRadius = mask.BoneWeightExpandRadius;
                    var entrySelected = expandRadius > 0f ? new bool[vertexCount] : selected;
                    var anyProtected = false;
                    var boneCount = matchedSlots.Length;
                    var offset = 0;
                    for (var v = 0; v < vertexCount; v++)
                    {
                        var count = cachedBonesPerVertex![v];
                        if (entrySelected[v])
                        {
                            offset += count;
                            continue;
                        }
                        var combined = 0f;
                        for (var j = 0; j < count; j++)
                        {
                            var w = cachedAllWeights![offset + j];
                            if (w.weight > 0f && (uint)w.boneIndex < (uint)boneCount && matchedSlots[w.boneIndex])
                                combined += w.weight;
                        }
                        offset += count;
                        if (IsWeightMatch(combined, threshold))
                        {
                            entrySelected[v] = true;
                            anyProtected = true;
                        }
                    }

                    if (expandRadius > 0f && anyProtected)
                    {
                        positions ??= MeshDataHelpers.ReadVerticesEditor(mesh);
                        surfaceGraph ??= SurfaceGraph.Build(mesh, positions);
                        surfaceGraph.Expand(entrySelected, expandRadius, selected);
                    }
                    continue;
                }

                if (mask.Kind == DecimationMaskKind.BlendShape)
                {
                    if (float.IsNaN(mask.BlendShapeDeltaThreshold) || float.IsInfinity(mask.BlendShapeDeltaThreshold) || mask.BlendShapeDeltaThreshold < 0f)
                        throw new InvalidOperationException("Blendshape move threshold must be a finite non-negative number.");
                    if (float.IsNaN(mask.BlendShapeExpandRadius) || float.IsInfinity(mask.BlendShapeExpandRadius) || mask.BlendShapeExpandRadius < 0f)
                        throw new InvalidOperationException("Blendshape expand radius must be a finite non-negative number.");

                    var indices = ResolveBlendShapeIndices(mesh, mask, out var missingNames);
                    switch (mask.BlendShapeMode)
                    {
                        case BlendShapeProtectionMode.Selected:
                            if (mask.BlendShapeNames == null || !mask.BlendShapeNames.Any(n => !string.IsNullOrWhiteSpace(n)))
                                throw new InvalidOperationException("Select at least one blendshape or remove the empty entry.");
                            if (missingNames != null && missingNames.Count > 0)
                                throw new InvalidOperationException($"Selected blendshape '{missingNames[0]}' was not found on this mesh.");
                            break;
                        case BlendShapeProtectionMode.NameFilter:
                            if (!HasFilterTokens(mask.BlendShapeFilter))
                                throw new InvalidOperationException("Enter a blendshape filter or remove the empty entry.");
                            if (indices.Length == 0)
                                throw new InvalidOperationException($"No blendshapes matched filter '{mask.BlendShapeFilter.Trim()}'.");
                            break;
                    }

                    if (indices.Length == 0 || vertexCount == 0)
                        continue;

                    deltaBuffer ??= new Vector3[vertexCount];
                    var thresholdSq = (double)mask.BlendShapeDeltaThreshold * mask.BlendShapeDeltaThreshold;
                    var expandRadius = mask.BlendShapeExpandRadius;
                    var entrySelected = expandRadius > 0f ? new bool[vertexCount] : selected;
                    var anyMoved = false;

                    for (var i = 0; i < indices.Length; i++)
                    {
                        var shapeIndex = indices[i];
                        var frameCount = mesh.GetBlendShapeFrameCount(shapeIndex);
                        for (var frame = 0; frame < frameCount; frame++)
                        {
                            mesh.GetBlendShapeFrameVertices(shapeIndex, frame, deltaBuffer, null, null);
                            for (var v = 0; v < vertexCount; v++)
                            {
                                if (entrySelected[v]) continue;
                                var d = deltaBuffer[v];
                                var sq = (double)d.x * d.x + (double)d.y * d.y + (double)d.z * d.z;
                                if (sq > thresholdSq || double.IsNaN(sq))
                                {
                                    entrySelected[v] = true;
                                    anyMoved = true;
                                }
                            }
                        }
                    }

                    if (expandRadius > 0f && anyMoved)
                    {
                        positions ??= MeshDataHelpers.ReadVerticesEditor(mesh);
                        surfaceGraph ??= SurfaceGraph.Build(mesh, positions);
                        surfaceGraph.Expand(entrySelected, expandRadius, selected);
                    }
                    continue;
                }

                if (mask.Kind == DecimationMaskKind.MaterialSlots)
                {
                    if (mask.MaterialSlotIndices == null || mask.MaterialSlotIndices.Count == 0)
                        throw new InvalidOperationException("Select at least one material slot or remove the empty entry.");
                    var seenSlots = new HashSet<int>();
                    for (var i = 0; i < mask.MaterialSlotIndices.Count; i++)
                    {
                        var slot = mask.MaterialSlotIndices[i];
                        if (!seenSlots.Add(slot)) continue;
                        if (slot < 0 || slot >= mesh.subMeshCount)
                            throw new InvalidOperationException($"Selected material slot {slot} was not found on this mesh.");
                        var topology = mesh.GetTopology(slot);
                        var indices = topology == MeshTopology.Triangles
                            ? MeshDataHelpers.ReadSubMeshTrianglesEditor(mesh, slot)
                            : MeshDataHelpers.ReadSubMeshIndicesEditor(mesh, slot);
                        for (var j = 0; j < indices.Length; j++)
                        {
                            var v = indices[j];
                            if ((uint)v < (uint)vertexCount)
                                selected[v] = true;
                        }
                    }
                    continue;
                }

                uv ??= MeshDataHelpers.ReadUv0Editor(mesh);
                if (uv.Length != vertexCount)
                    throw new InvalidOperationException("UV0 is missing.");
                if (mask.Texture == null)
                    throw new InvalidOperationException("Assign a mask texture or remove the empty mask entry.");
                if (mask.MaterialSlot < 0 || mask.MaterialSlot >= mesh.subMeshCount)
                    throw new InvalidOperationException("The mask material slot is missing.");
                if (mesh.GetTopology(mask.MaterialSlot) != MeshTopology.Triangles)
                    throw new InvalidOperationException("The mask material slot does not contain triangle geometry.");
                var image = ReadMask(mask.Texture);
                var sampler = new Coverage(image, mask.Texture.width, mask.Texture.height, mask.Texture.wrapModeU, mask.Texture.wrapModeV);
                var triangles = MeshDataHelpers.ReadSubMeshTrianglesEditor(mesh, mask.MaterialSlot);
                for (var i = 0; i < triangles.Length; i += 3)
                {
                    var a = triangles[i];
                    var b = triangles[i + 1];
                    var c = triangles[i + 2];
                    if (sampler.Intersects(uv[a], uv[b], uv[c]))
                        selected[a] = selected[b] = selected[c] = true;
                }
            }

            // Preserve coincident split vertices as well, without welding their different attributes.
            positions ??= MeshDataHelpers.ReadVerticesEditor(mesh);
            var protectedPositions = new HashSet<Vector3>();
            for (var i = 0; i < selected.Length; i++)
                if (selected[i])
                    protectedPositions.Add(positions[i]);
            for (var i = 0; i < selected.Length; i++)
                if (protectedPositions.Contains(positions[i]))
                    selected[i] = true;
            return new ProtectedVertexSelection(selected);
        }

        // Position-welded surface graph for geodesic radius expansion around blendshape vertices:
        // flows across UV/normal seams without jumping across air gaps to disconnected parts.
        private sealed class SurfaceGraph
        {
            private readonly int[] vertexToGroup;
            private readonly int groupCount;
            private readonly List<(int neighbor, float length)>[] adjacency;

            private SurfaceGraph(int[] vertexToGroup, int groupCount, List<(int neighbor, float length)>[] adjacency)
            {
                this.vertexToGroup = vertexToGroup;
                this.groupCount = groupCount;
                this.adjacency = adjacency;
            }

            internal static SurfaceGraph Build(Mesh mesh, Vector3[] positions)
            {
                var vertexCount = positions.Length;
                var vertexToGroup = new int[vertexCount];
                var groupPositions = new List<Vector3>(vertexCount);
                var posToGroup = new Dictionary<Vector3, int>(vertexCount);
                for (var v = 0; v < vertexCount; v++)
                {
                    var p = positions[v];
                    if (!posToGroup.TryGetValue(p, out var group))
                    {
                        group = groupPositions.Count;
                        posToGroup[p] = group;
                        groupPositions.Add(p);
                    }
                    vertexToGroup[v] = group;
                }

                var groupCount = groupPositions.Count;
                var adjacency = new List<(int neighbor, float length)>[groupCount];
                for (var i = 0; i < groupCount; i++)
                    adjacency[i] = new List<(int, float)>(6);

                void AddEdge(int ga, int gb)
                {
                    if (ga == gb) return;
                    var len = Vector3.Distance(groupPositions[ga], groupPositions[gb]);
                    if (float.IsNaN(len) || float.IsInfinity(len)) return;
                    adjacency[ga].Add((gb, len));
                    adjacency[gb].Add((ga, len));
                }

                for (var sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    var tris = MeshDataHelpers.ReadSubMeshTrianglesEditor(mesh, sub);
                    for (var i = 0; i < tris.Length; i += 3)
                    {
                        var ga = vertexToGroup[tris[i]];
                        var gb = vertexToGroup[tris[i + 1]];
                        var gc = vertexToGroup[tris[i + 2]];
                        AddEdge(ga, gb);
                        AddEdge(gb, gc);
                        AddEdge(gc, ga);
                    }
                }

                return new SurfaceGraph(vertexToGroup, groupCount, adjacency);
            }

            internal void Expand(bool[] seedVertices, float radius, bool[] destination)
            {
                var dist = new float[groupCount];
                for (var i = 0; i < groupCount; i++) dist[i] = float.PositiveInfinity;

                var heap = new List<(float dist, int node)>();
                void HeapPush(float d, int node)
                {
                    heap.Add((d, node));
                    var idx = heap.Count - 1;
                    while (idx > 0)
                    {
                        var parent = (idx - 1) >> 1;
                        if (heap[parent].dist <= heap[idx].dist) break;
                        (heap[parent], heap[idx]) = (heap[idx], heap[parent]);
                        idx = parent;
                    }
                }
                (float dist, int node) HeapPop()
                {
                    var top = heap[0];
                    var last = heap.Count - 1;
                    heap[0] = heap[last];
                    heap.RemoveAt(last);
                    var idx = 0;
                    while (true)
                    {
                        var left = (idx << 1) + 1;
                        if (left >= heap.Count) break;
                        var right = left + 1;
                        var smallest = right < heap.Count && heap[right].dist < heap[left].dist ? right : left;
                        if (heap[idx].dist <= heap[smallest].dist) break;
                        (heap[idx], heap[smallest]) = (heap[smallest], heap[idx]);
                        idx = smallest;
                    }
                    return top;
                }

                for (var v = 0; v < seedVertices.Length; v++)
                {
                    if (!seedVertices[v]) continue;
                    var g = vertexToGroup[v];
                    if (dist[g] > 0f)
                    {
                        dist[g] = 0f;
                        HeapPush(0f, g);
                    }
                }

                var limit = radius * (1f + 1e-5f);
                while (heap.Count > 0)
                {
                    var (d, u) = HeapPop();
                    if (d > limit) break;
                    if (d > dist[u]) continue;
                    var edges = adjacency[u];
                    for (var i = 0; i < edges.Count; i++)
                    {
                        var (v, len) = edges[i];
                        var nd = d + len;
                        if (nd <= limit && nd < dist[v])
                        {
                            dist[v] = nd;
                            HeapPush(nd, v);
                        }
                    }
                }

                for (var v = 0; v < destination.Length; v++)
                {
                    if (dist[vertexToGroup[v]] <= limit)
                        destination[v] = true;
                }
            }
        }

        private static Color32[] ReadMask(Texture2D texture)
        {
            if (texture.isReadable)
                return texture.GetPixels32(0);
            var previous = RenderTexture.active;
            var filter = texture.filterMode;
            var changedFilter = filter != FilterMode.Point;
            var rt = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32,
                texture.isDataSRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
            var copy = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false, !texture.isDataSRGB);
            var srgb = GL.sRGBWrite;
            try
            {
                if (changedFilter) texture.filterMode = FilterMode.Point;
                GL.sRGBWrite = texture.isDataSRGB && QualitySettings.activeColorSpace == ColorSpace.Linear;
                Graphics.Blit(texture, rt);
                RenderTexture.active = rt;
                copy.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
                return copy.GetPixels32();
            }
            finally
            {
                if (changedFilter) texture.filterMode = filter;
                GL.sRGBWrite = srgb;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        // A summed-area table rejects empty regions; recursive rectangle intersection catches paint
        // inside triangles without scanning every texel in large UV faces.
        private sealed class Coverage
        {
            private readonly int width, height;
            private readonly int[] sums;
            private readonly TextureWrapMode wrapU, wrapV;
            internal Coverage(Color32[] pixels, int width, int height, TextureWrapMode u, TextureWrapMode v)
            {
                this.width = width;
                this.height = height;
                wrapU = u;
                wrapV = v;
                sums = new int[(width + 1) * (height + 1)];
                for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                        sums[(y + 1) * (width + 1) + x + 1] = (pixels[y * width + x].r >= 128 ? 1 : 0)
                            + sums[y * (width + 1) + x + 1]
                            + sums[(y + 1) * (width + 1) + x]
                            - sums[y * (width + 1) + x];
            }

            private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

            private int Sum(int x0, int y0, int x1, int y1) =>
                sums[y1 * (width + 1) + x1] - sums[y0 * (width + 1) + x1] - sums[y1 * (width + 1) + x0] + sums[y0 * (width + 1) + x0];

            internal bool Intersects(Vector2 a, Vector2 b, Vector2 c)
            {
                if (Sum(0, 0, width, height) == 0)
                    return false;
                // Check every coordinate explicitly before Vector2.Min/Max, which silently drop NaN.
                if (!IsFinite(a.x) || !IsFinite(a.y) || !IsFinite(b.x) || !IsFinite(b.y) || !IsFinite(c.x) || !IsFinite(c.y))
                    return true;
                var min = Vector2.Min(a, Vector2.Min(b, c));
                var max = Vector2.Max(a, Vector2.Max(b, c));
                var repeatU = wrapU == TextureWrapMode.Repeat || wrapU == TextureWrapMode.Mirror;
                var repeatV = wrapV == TextureWrapMode.Repeat || wrapV == TextureWrapMode.Mirror;
                // Clamp outside the tile conservatively covers the projected bounding region.
                if ((!repeatU && (min.x < 0 || max.x > 1)) || (!repeatV && (min.y < 0 || max.y > 1)))
                    return true;
                if (max.x - min.x > 8 || max.y - min.y > 8 || Mathf.Abs(min.x) > 100000 || Mathf.Abs(min.y) > 100000)
                    return true;
                var txMin = repeatU ? Mathf.FloorToInt(min.x) : 0;
                var txMax = repeatU ? (max.x > min.x ? Mathf.CeilToInt(max.x) - 1 : txMin) : 0;
                var tyMin = repeatV ? Mathf.FloorToInt(min.y) : 0;
                var tyMax = repeatV ? (max.y > min.y ? Mathf.CeilToInt(max.y) - 1 : tyMin) : 0;
                for (var ty = tyMin; ty <= tyMax; ty++)
                    for (var tx = txMin; tx <= txMax; tx++)
                    {
                        Vector2 Local(Vector2 p)
                        {
                            p -= new Vector2(tx, ty);
                            if (wrapU == TextureWrapMode.Mirror && (tx & 1) != 0)
                                p.x = 1 - p.x;
                            if (wrapV == TextureWrapMode.Mirror && (ty & 1) != 0)
                                p.y = 1 - p.y;
                            return new Vector2(p.x * width, p.y * height);
                        }

                        if (Hit(Local(a), Local(b), Local(c), 0, 0, width, height))
                            return true;
                    }

                return false;
            }

            private bool Hit(Vector2 a, Vector2 b, Vector2 c, int x0, int y0, int x1, int y1)
            {
                if (Sum(x0, y0, x1, y1) == 0 || !Overlap(a, b, c, x0, y0, x1, y1))
                    return false;
                if ((x1 - x0 == 1 && y1 - y0 == 1) || Sum(x0, y0, x1, y1) == (x1 - x0) * (y1 - y0))
                    return true;
                if (x1 - x0 >= y1 - y0)
                {
                    var mid = (x0 + x1) / 2;
                    return Hit(a, b, c, x0, y0, mid, y1) || Hit(a, b, c, mid, y0, x1, y1);
                }
                else
                {
                    var mid = (y0 + y1) / 2;
                    return Hit(a, b, c, x0, y0, x1, mid) || Hit(a, b, c, x0, mid, x1, y1);
                }
            }

            private static bool Overlap(Vector2 a, Vector2 b, Vector2 c, float x0, float y0, float x1, float y1)
            {
                if (Mathf.Max(a.x, Mathf.Max(b.x, c.x)) < x0 || Mathf.Min(a.x, Mathf.Min(b.x, c.x)) > x1 || Mathf.Max(a.y, Mathf.Max(b.y, c.y)) < y0 || Mathf.Min(a.y, Mathf.Min(b.y, c.y)) > y1)
                    return false;
                return Axis(a, b, c, b - a, x0, y0, x1, y1) && Axis(a, b, c, c - b, x0, y0, x1, y1) && Axis(a, b, c, a - c, x0, y0, x1, y1);
            }

            private static bool Axis(Vector2 a, Vector2 b, Vector2 c, Vector2 edge, float x0, float y0, float x1, float y1)
            {
                var n = new Vector2(-edge.y, edge.x);
                var center = new Vector2((x0 + x1) * .5f, (y0 + y1) * .5f);
                var radius = Mathf.Abs(n.x) * (x1 - x0) * .5f + Mathf.Abs(n.y) * (y1 - y0) * .5f;
                var d = Vector2.Dot(center, n);
                var da = Vector2.Dot(a, n);
                var db = Vector2.Dot(b, n);
                var dc = Vector2.Dot(c, n);
                return Mathf.Max(da, Mathf.Max(db, dc)) >= d - radius - 1e-5f && Mathf.Min(da, Mathf.Min(db, dc)) <= d + radius + 1e-5f;
            }
        }
    }
}
