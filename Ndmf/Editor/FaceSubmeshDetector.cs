#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Submesh classification result for a detected <see cref="AvatarMeshRole.Face"/> renderer.
    /// Distinguishes pure-face meshes from mixed meshes that combine face geometry with non-face
    /// attachments (such as hair, animal ears, halos, or torso/limb body submeshes).
    /// </summary>
    internal readonly struct FaceSubmeshAnalysis
    {
        internal static readonly FaceSubmeshAnalysis NotFace = new(
            isFaceRenderer: false,
            isMixedMesh: false,
            faceSubmeshIndices: Array.Empty<int>(),
            nonFaceSubmeshIndices: Array.Empty<int>(),
            faceTriangleCount: 0,
            nonFaceTriangleCount: 0);

        internal readonly bool IsFaceRenderer;
        internal readonly bool IsMixedMesh;
        internal readonly int[] FaceSubmeshIndices;
        internal readonly int[] NonFaceSubmeshIndices;
        internal readonly int FaceTriangleCount;
        internal readonly int NonFaceTriangleCount;

        internal bool HasFaceSubmeshes => FaceSubmeshIndices != null && FaceSubmeshIndices.Length > 0;
        internal bool HasNonFaceSubmeshes => NonFaceSubmeshIndices != null && NonFaceSubmeshIndices.Length > 0;

        internal FaceSubmeshAnalysis(
            bool isFaceRenderer,
            bool isMixedMesh,
            int[] faceSubmeshIndices,
            int[] nonFaceSubmeshIndices,
            int faceTriangleCount,
            int nonFaceTriangleCount)
        {
            IsFaceRenderer = isFaceRenderer;
            IsMixedMesh = isMixedMesh;
            FaceSubmeshIndices = faceSubmeshIndices;
            NonFaceSubmeshIndices = nonFaceSubmeshIndices;
            FaceTriangleCount = faceTriangleCount;
            NonFaceTriangleCount = nonFaceTriangleCount;
        }
    }

    /// <summary>
    /// Fail-closed submesh classifier for <see cref="AvatarMeshRole.Face"/> renderers.
    /// Any submesh with facial blendshape motion, face-material naming, or dominant Head/Eye/Jaw/facial-bone
    /// skinning is classified as a face submesh so ambiguous submeshes stay protected.
    /// </summary>
    [InitializeOnLoad]
    internal static class FaceSubmeshDetector
    {
        private const int MinNonFaceTriangles = 200;
        private const double MinNonFaceTriangleRatio = 0.05d;
        private const double NonFaceBoneDominanceThreshold = 0.80d;
        private const float BlendShapeDeltaThresholdSq = 1e-8f; // (1e-4)^2
        private const int MaxCacheEntries = 32;

        private sealed class CacheEntry
        {
            internal int MeshInstanceId;
            internal int MeshDirtyCount;
            internal int RendererInstanceId;
            internal int RootInstanceId;
            internal int MaterialKey;
            internal int BoneKey;
            internal int ContextKey;
            internal FaceSubmeshAnalysis Analysis;
        }

        private static readonly List<CacheEntry> Cache = new();

        private static readonly string[] FaceMaterialTokens =
        {
            "face", "eye", "lash", "brow", "mouth", "lip", "tooth", "teeth", "tongue",
            "blush", "cheek", "tear", "manpu", "skinhead",
            "顔", "目", "眉", "口", "まつげ", "頬", "歯", "舌", "涙",
        };

        private static readonly string[] ExplicitNonFaceMaterialSubstrings =
        {
            "hair", "halo", "horn", "wing", "tail", "cloth", "dress", "shirt", "jacket",
            "skirt", "ribbon", "choker", "collar", "kemonomimi", "animalear", "catear", "foxear", "dogear", "wolfear",
            "髪", "ヘア", "ヘイロー", "耳", "尻尾", "翼", "角", "服", "リボン",
        };

        private static readonly HashSet<string> ExplicitNonFaceMaterialWordTokens = new(StringComparer.Ordinal)
        {
            "ear", "ears", "hat", "hats", "body", "torso", "pin", "pins",
        };

        private static readonly string[] FacialBoneTokens =
        {
            "head", "eye", "eyelid", "brow", "cheek", "lip", "mouth", "tongue", "jaw",
            "nose", "lash", "manpu", "tear", "face",
            "頭", "目", "眉", "頬", "口", "舌", "鼻", "涙", "顔",
        };

        private static readonly string[] FacialShapeTokens =
        {
            "vrcv", "viseme", "blink", "wink", "eyelid", "eyeclose", "eyejoy", "eyesmile",
            "mouth", "lip", "jaw", "cheek", "brow", "tongue", "teeth", "smile", "angry",
            "sad", "sorrow", "fun", "joy", "surprised", "blush", "tear",
            "まばたき", "ウィンク", "笑い", "にっこり", "にやり", "びっくり", "じと目",
            "困る", "怒り", "悲しむ", "照れ", "涙", "瞳",
        };

        private static readonly HashSet<string> ExactJapaneseFacialShapeNames = new(StringComparer.Ordinal)
        {
            "あ", "い", "う", "え", "お", "ワ", "ω", "▲", "∧", "□", "上", "下", "前",
        };

        static FaceSubmeshDetector()
        {
            Undo.undoRedoPerformed += ClearCache;
            EditorApplication.projectChanged += ClearCache;
        }

        internal static void ClearCache() => Cache.Clear();

        /// <summary>
        /// Classifies submeshes on <paramref name="renderer"/> into face vs non-face slots.
        /// Returns <see cref="FaceSubmeshAnalysis.NotFace"/> for non-face renderers.
        /// </summary>
        internal static FaceSubmeshAnalysis Analyze(AvatarProtectionPreset.PresetContext context, Renderer? renderer)
        {
            if (context == null || renderer == null) return FaceSubmeshAnalysis.NotFace;
            if (AvatarProtectionPreset.ClassifyRenderer(context, renderer) != AvatarMeshRole.Face)
                return FaceSubmeshAnalysis.NotFace;

            var mesh = RendererUtility.GetMesh(renderer);
            if (mesh == null) return FaceSubmeshAnalysis.NotFace;

            var subMeshCount = mesh.subMeshCount;
            if (subMeshCount <= 0) return FaceSubmeshAnalysis.NotFace;

            var rev = SourceMeshRevision.Capture(mesh);
            var rootId = context.Root != null ? context.Root.GetInstanceID() : 0;
            var rendererId = renderer.GetInstanceID();
            var materialKey = ComputeMaterialKey(renderer);
            var boneKey = ComputeBoneKey(renderer);
            var contextKey = ComputeContextKey(context);

            for (var i = Cache.Count - 1; i >= 0; i--)
            {
                var c = Cache[i];
                if (c.MeshInstanceId == rev.InstanceId &&
                    c.MeshDirtyCount == rev.DirtyCount &&
                    c.RendererInstanceId == rendererId &&
                    c.RootInstanceId == rootId &&
                    c.MaterialKey == materialKey &&
                    c.BoneKey == boneKey &&
                    c.ContextKey == contextKey)
                {
                    return c.Analysis;
                }
            }

            var analysis = ComputeAnalysis(context, renderer, mesh);
            if (Cache.Count >= MaxCacheEntries) Cache.RemoveAt(0);
            Cache.Add(new CacheEntry
            {
                MeshInstanceId = rev.InstanceId,
                MeshDirtyCount = rev.DirtyCount,
                RendererInstanceId = rendererId,
                RootInstanceId = rootId,
                MaterialKey = materialKey,
                BoneKey = boneKey,
                ContextKey = contextKey,
                Analysis = analysis,
            });
            return analysis;
        }

        /// <summary>
        /// Returns true when every detected face submesh in <paramref name="analysis"/> is covered by
        /// at least one enabled <see cref="DecimationMaskKind.MaterialSlots"/> mask on <paramref name="entry"/>.
        /// </summary>
        internal static bool AreAllFaceSubmeshesProtected(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry? entry,
            in FaceSubmeshAnalysis analysis)
        {
            if (entry == null || !analysis.HasFaceSubmeshes || entry.ProtectedAreas == null || entry.ProtectedAreas.Count == 0)
                return false;

            HashSet<int>? maskedSlots = null;
            for (var i = 0; i < entry.ProtectedAreas.Count; i++)
            {
                var mask = entry.ProtectedAreas[i];
                if (mask == null || !mask.Enabled || mask.Kind != DecimationMaskKind.MaterialSlots) continue;
                if (mask.MaterialSlotIndices == null || mask.MaterialSlotIndices.Count == 0) continue;
                maskedSlots ??= new HashSet<int>();
                for (var j = 0; j < mask.MaterialSlotIndices.Count; j++)
                    maskedSlots.Add(mask.MaterialSlotIndices[j]);
            }

            if (maskedSlots == null) return false;
            for (var i = 0; i < analysis.FaceSubmeshIndices.Length; i++)
            {
                if (!maskedSlots.Contains(analysis.FaceSubmeshIndices[i])) return false;
            }
            return true;
        }

        private static FaceSubmeshAnalysis ComputeAnalysis(
            AvatarProtectionPreset.PresetContext context,
            Renderer renderer,
            Mesh mesh)
        {
            var subMeshCount = mesh.subMeshCount;
            var vertexCount = mesh.vertexCount;
            var subTriCounts = new int[subMeshCount];
            var subVerts = new HashSet<int>[subMeshCount];
            var totalTriangles = 0;

            for (var s = 0; s < subMeshCount; s++)
            {
                var set = new HashSet<int>();
                subVerts[s] = set;
                if (mesh.GetTopology(s) != MeshTopology.Triangles) continue;
                var tris = MeshDataHelpers.ReadSubMeshTrianglesEditor(mesh, s);
                var triCount = tris.Length / 3;
                subTriCounts[s] = triCount;
                totalTriangles += triCount;
                for (var i = 0; i < tris.Length; i++)
                {
                    var vi = tris[i];
                    if ((uint)vi < (uint)vertexCount) set.Add(vi);
                }
            }

            // Single-submesh face renderer cannot be mixed.
            if (subMeshCount < 2 || vertexCount == 0 || totalTriangles == 0)
            {
                var allFace = new List<int>(subMeshCount);
                for (var s = 0; s < subMeshCount; s++)
                    if (subTriCounts[s] > 0) allFace.Add(s);
                return new FaceSubmeshAnalysis(
                    isFaceRenderer: true,
                    isMixedMesh: false,
                    faceSubmeshIndices: allFace.ToArray(),
                    nonFaceSubmeshIndices: Array.Empty<int>(),
                    faceTriangleCount: totalTriangles,
                    nonFaceTriangleCount: 0);
            }

            // Map each vertex to the submeshes referencing it (most vertices belong to 1 submesh).
            var vertexFirstSub = new int[vertexCount];
            Array.Fill(vertexFirstSub, -1);
            Dictionary<int, List<int>>? multiSubVerts = null;
            for (var s = 0; s < subMeshCount; s++)
            {
                foreach (var v in subVerts[s])
                {
                    if (vertexFirstSub[v] < 0)
                    {
                        vertexFirstSub[v] = s;
                    }
                    else
                    {
                        multiSubVerts ??= new Dictionary<int, List<int>>();
                        if (!multiSubVerts.TryGetValue(v, out var list))
                        {
                            list = new List<int>(2) { vertexFirstSub[v] };
                            multiSubVerts[v] = list;
                        }
                        list.Add(s);
                    }
                }
            }

            // 1. Inspect blendshape activity per submesh.
            var descriptorFaceShapes = CollectVrcDescriptorFaceShapes(context.Root, renderer, mesh);
            var subTouchedByVrcShape = new bool[subMeshCount];
            var subFacialShapeCount = new int[subMeshCount];
            var subAnyShapeCount = new int[subMeshCount];
            var subFacialMovedVerts = new HashSet<int>[subMeshCount];
            for (var s = 0; s < subMeshCount; s++) subFacialMovedVerts[s] = new HashSet<int>();

            var shapeCount = mesh.blendShapeCount;
            if (shapeCount > 0)
            {
                var deltaBuffer = new Vector3[vertexCount];
                var touchedSubs = new bool[subMeshCount];
                for (var si = 0; si < shapeCount; si++)
                {
                    var shapeName = mesh.GetBlendShapeName(si);
                    var isVrcShape = descriptorFaceShapes.Contains(si);
                    var isFacialShape = isVrcShape || IsFacialShapeName(shapeName);
                    Array.Clear(touchedSubs, 0, subMeshCount);

                    var frameCount = mesh.GetBlendShapeFrameCount(si);
                    for (var fi = 0; fi < frameCount; fi++)
                    {
                        mesh.GetBlendShapeFrameVertices(si, fi, deltaBuffer, null, null);
                        for (var v = 0; v < vertexCount; v++)
                        {
                            var d = deltaBuffer[v];
                            var sq = d.x * d.x + d.y * d.y + d.z * d.z;
                            if (sq <= BlendShapeDeltaThresholdSq) continue;

                            var firstSub = vertexFirstSub[v];
                            if (firstSub < 0) continue;
                            if (multiSubVerts != null && multiSubVerts.TryGetValue(v, out var subs))
                            {
                                for (var k = 0; k < subs.Count; k++)
                                {
                                    var sub = subs[k];
                                    touchedSubs[sub] = true;
                                    if (isFacialShape) subFacialMovedVerts[sub].Add(v);
                                }
                            }
                            else
                            {
                                touchedSubs[firstSub] = true;
                                if (isFacialShape) subFacialMovedVerts[firstSub].Add(v);
                            }
                        }
                    }

                    for (var s = 0; s < subMeshCount; s++)
                    {
                        if (!touchedSubs[s]) continue;
                        subAnyShapeCount[s]++;
                        if (isVrcShape) subTouchedByVrcShape[s] = true;
                        if (isFacialShape) subFacialShapeCount[s]++;
                    }
                }
            }

            // 2. Inspect dominant bone classification per submesh (for SkinnedMeshRenderer).
            var hasSkinning = false;
            var subNonFaceBoneRatio = new double[subMeshCount];
            if (renderer is SkinnedMeshRenderer skinned && skinned.bones != null && skinned.bones.Length > 0)
            {
                using var bonesPerVertex = mesh.GetBonesPerVertex();
                using var boneWeights = mesh.GetAllBoneWeights();
                if (bonesPerVertex.Length == vertexCount)
                {
                    hasSkinning = true;
                    var bones = skinned.bones;
                    var boneCount = bones.Length;
                    var isFaceBone = new bool[boneCount];
                    for (var b = 0; b < boneCount; b++)
                    {
                        isFaceBone[b] = IsFaceBone(context, bones[b]);
                    }

                    var vertDominantIsNonFace = new bool[vertexCount];
                    var vertHasValidWeight = new bool[vertexCount];
                    var offset = 0;
                    for (var v = 0; v < vertexCount; v++)
                    {
                        var count = bonesPerVertex[v];
                        if (offset + count > boneWeights.Length) break;
                        var bestBone = -1;
                        var bestWeight = -1f;
                        for (var k = 0; k < count; k++)
                        {
                            var bw = boneWeights[offset + k];
                            if (bw.weight > bestWeight && bw.weight > 0f && (uint)bw.boneIndex < (uint)boneCount)
                            {
                                bestWeight = bw.weight;
                                bestBone = bw.boneIndex;
                            }
                        }
                        offset += count;
                        if (bestBone >= 0)
                        {
                            vertHasValidWeight[v] = true;
                            vertDominantIsNonFace[v] = !isFaceBone[bestBone];
                        }
                    }

                    for (var s = 0; s < subMeshCount; s++)
                    {
                        var weighted = 0;
                        var nonFace = 0;
                        foreach (var v in subVerts[s])
                        {
                            if (!vertHasValidWeight[v]) continue;
                            weighted++;
                            if (vertDominantIsNonFace[v]) nonFace++;
                        }
                        subNonFaceBoneRatio[s] = weighted > 0 ? (double)nonFace / weighted : 0d;
                    }
                }
            }

            // 3. Fail-closed per-submesh classification.
            var materials = renderer.sharedMaterials;
            var faceIndices = new List<int>(subMeshCount);
            var nonFaceIndices = new List<int>(subMeshCount);
            var faceTris = 0;
            var nonFaceTris = 0;

            for (var s = 0; s < subMeshCount; s++)
            {
                if (subTriCounts[s] <= 0) continue;

                var matName = materials != null && s < materials.Length && materials[s] != null
                    ? materials[s].name
                    : string.Empty;
                var hasExplicitNonFaceMat = HasExplicitNonFaceMaterialName(matName);
                var hasFaceMat = HasFaceMaterialName(matName) && !hasExplicitNonFaceMat;

                // Strict facial vetoes (fail-closed -> Face).
                var hasFacialShapeActivity =
                    subTouchedByVrcShape[s] ||
                    subFacialShapeCount[s] >= 3 ||
                    (subVerts[s].Count > 0 &&
                     (subFacialMovedVerts[s].Count >= 10 || (double)subFacialMovedVerts[s].Count / subVerts[s].Count >= 0.05d));

                var isNonFace = false;
                if (!hasFacialShapeActivity && !hasFaceMat)
                {
                    if (hasSkinning && subNonFaceBoneRatio[s] >= NonFaceBoneDominanceThreshold)
                    {
                        isNonFace = true;
                    }
                    else if (subAnyShapeCount[s] == 0 && hasExplicitNonFaceMat)
                    {
                        isNonFace = true;
                    }
                }

                if (isNonFace)
                {
                    nonFaceIndices.Add(s);
                    nonFaceTris += subTriCounts[s];
                }
                else
                {
                    faceIndices.Add(s);
                    faceTris += subTriCounts[s];
                }
            }

            var minNonFaceThreshold = Math.Max(MinNonFaceTriangles, (int)(totalTriangles * MinNonFaceTriangleRatio));
            var isMixed = faceIndices.Count > 0 &&
                nonFaceIndices.Count > 0 &&
                nonFaceTris >= minNonFaceThreshold;

            if (!isMixed)
            {
                var allFace = new List<int>(subMeshCount);
                for (var s = 0; s < subMeshCount; s++)
                    if (subTriCounts[s] > 0) allFace.Add(s);
                return new FaceSubmeshAnalysis(
                    isFaceRenderer: true,
                    isMixedMesh: false,
                    faceSubmeshIndices: allFace.ToArray(),
                    nonFaceSubmeshIndices: Array.Empty<int>(),
                    faceTriangleCount: totalTriangles,
                    nonFaceTriangleCount: 0);
            }

            return new FaceSubmeshAnalysis(
                isFaceRenderer: true,
                isMixedMesh: true,
                faceSubmeshIndices: faceIndices.ToArray(),
                nonFaceSubmeshIndices: nonFaceIndices.ToArray(),
                faceTriangleCount: faceTris,
                nonFaceTriangleCount: nonFaceTris);
        }

        private static bool IsFaceBone(AvatarProtectionPreset.PresetContext context, Transform? rawBone)
        {
            if (rawBone == null) return true; // Fail closed on null bone slots.
            var mapped = AutomaticJointProtection.ResolveMappedBone(rawBone, context.ClothingBoneMap) ?? rawBone;
            if (mapped == context.HeadBone) return true;
            if (context.HumanoidByTransform.TryGetValue(mapped, out var hb))
            {
                return hb is HumanBodyBones.Head or HumanBodyBones.Jaw or HumanBodyBones.LeftEye or HumanBodyBones.RightEye;
            }
            var norm = AvatarProtectionPreset.Normalize(rawBone.name);
            for (var i = 0; i < FacialBoneTokens.Length; i++)
            {
                if (norm.Contains(FacialBoneTokens[i])) return true;
            }
            return false;
        }

        private static HashSet<int> CollectVrcDescriptorFaceShapes(GameObject root, Renderer renderer, Mesh mesh)
        {
            var result = new HashSet<int>();
            if (root == null || renderer is not SkinnedMeshRenderer skinned) return result;

            foreach (var comp in root.GetComponents<Component>())
            {
                if (comp == null) continue;
                var type = comp.GetType();
                if (!string.Equals(type.Name, "VRCAvatarDescriptor", StringComparison.Ordinal)) continue;

                var visemeMesh = type.GetField("VisemeSkinnedMesh")?.GetValue(comp) as SkinnedMeshRenderer;
                if (visemeMesh == skinned &&
                    type.GetField("VisemeBlendShapes")?.GetValue(comp) is string[] visemeNames)
                {
                    for (var i = 0; i < visemeNames.Length; i++)
                    {
                        var name = visemeNames[i];
                        if (string.IsNullOrEmpty(name)) continue;
                        var idx = mesh.GetBlendShapeIndex(name);
                        if (idx >= 0) result.Add(idx);
                    }
                }

                var eyeSettings = type.GetField("customEyeLookSettings")?.GetValue(comp);
                if (eyeSettings != null)
                {
                    var eyeType = eyeSettings.GetType();
                    var eyelidsMesh = eyeType.GetField("eyelidsSkinnedMesh")?.GetValue(eyeSettings) as SkinnedMeshRenderer;
                    if (eyelidsMesh == skinned &&
                        eyeType.GetField("eyelidsBlendshapes")?.GetValue(eyeSettings) is int[] eyelidIndices)
                    {
                        var authoredMesh = eyelidsMesh != null ? eyelidsMesh.sharedMesh : null;
                        var remapByName = authoredMesh != null && !ReferenceEquals(authoredMesh, mesh);
                        for (var i = 0; i < eyelidIndices.Length; i++)
                        {
                            var rawIdx = eyelidIndices[i];
                            var idx = rawIdx;
                            if (remapByName)
                            {
                                if (rawIdx < 0 || rawIdx >= authoredMesh!.blendShapeCount) continue;
                                idx = mesh.GetBlendShapeIndex(authoredMesh.GetBlendShapeName(rawIdx));
                            }
                            if (idx >= 0 && idx < mesh.blendShapeCount) result.Add(idx);
                        }
                    }
                }
                break;
            }

            return result;
        }

        private static bool IsFacialShapeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (ExactJapaneseFacialShapeNames.Contains(name.Trim())) return true;
            var norm = AvatarProtectionPreset.Normalize(name);
            if (norm.Length == 0) return false;
            for (var i = 0; i < FacialShapeTokens.Length; i++)
            {
                if (norm.Contains(FacialShapeTokens[i])) return true;
            }
            return false;
        }

        private static bool HasFaceMaterialName(string name)
        {
            var norm = AvatarProtectionPreset.Normalize(name);
            if (norm.Length == 0) return false;
            for (var i = 0; i < FaceMaterialTokens.Length; i++)
            {
                if (norm.Contains(FaceMaterialTokens[i])) return true;
            }
            return false;
        }

        private static bool HasExplicitNonFaceMaterialName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            var norm = AvatarProtectionPreset.Normalize(name);
            for (var i = 0; i < ExplicitNonFaceMaterialSubstrings.Length; i++)
            {
                if (norm.Contains(ExplicitNonFaceMaterialSubstrings[i])) return true;
            }

            // Match short word tokens ("ear", "ears", "hat", "body", etc.) only on identifier/camelCase
            // boundaries so words like "tear", "wear", or "heart" never match "ear".
            var start = -1;
            for (var i = 0; i <= name.Length; i++)
            {
                var isLetter = i < name.Length && char.IsLetter(name[i]);
                if (!isLetter)
                {
                    if (start >= 0 && IsExplicitNonFaceWord(name, start, i - start))
                        return true;
                    start = -1;
                    continue;
                }
                if (start < 0)
                {
                    start = i;
                    continue;
                }
                var prev = name[i - 1];
                var curr = name[i];
                var camelBoundary = (char.IsLower(prev) && char.IsUpper(curr)) ||
                    (char.IsUpper(prev) && char.IsUpper(curr) && i + 1 < name.Length && char.IsLower(name[i + 1]));
                if (camelBoundary)
                {
                    if (IsExplicitNonFaceWord(name, start, i - start))
                        return true;
                    start = i;
                }
            }
            return false;
        }

        private static bool IsExplicitNonFaceWord(string source, int start, int length)
        {
            if (length < 3 || length > 6) return false;
            return ExplicitNonFaceMaterialWordTokens.Contains(source.Substring(start, length).ToLowerInvariant());
        }

        private static int ComputeMaterialKey(Renderer renderer)
        {
            unchecked
            {
                var mats = renderer.sharedMaterials;
                var h = 17;
                h = h * 31 + (mats?.Length ?? 0);
                if (mats != null)
                {
                    for (var i = 0; i < mats.Length; i++)
                    {
                        var m = mats[i];
                        h = h * 31 + (m != null ? HashCode.Combine(m.GetInstanceID(), m.name) : 0);
                    }
                }
                return h;
            }
        }

        private static int ComputeBoneKey(Renderer renderer)
        {
            if (renderer is not SkinnedMeshRenderer skinned) return 0;
            unchecked
            {
                var bones = skinned.bones;
                var h = 17;
                h = h * 31 + (bones?.Length ?? 0);
                if (bones != null)
                {
                    for (var i = 0; i < bones.Length; i++)
                    {
                        var b = bones[i];
                        h = h * 31 + (b != null ? HashCode.Combine(b.GetInstanceID(), b.name) : 0);
                    }
                }
                return h;
            }
        }

        private static int ComputeContextKey(AvatarProtectionPreset.PresetContext context)
            => HashCode.Combine(
                context.HeadBone != null ? context.HeadBone.GetInstanceID() : 0,
                context.VisemeRenderer != null ? context.VisemeRenderer.GetInstanceID() : 0,
                context.EyelidsRenderer != null ? context.EyelidsRenderer.GetInstanceID() : 0);
    }
}
#endif
