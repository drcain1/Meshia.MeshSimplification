#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf.preview;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Computed blendshape deformation envelope and rest-shrunk overlay deviation limits
    /// for FA-QEM facial blendshape protection.
    /// </summary>
    internal readonly struct FaceBlendShapeProtectionResult
    {
        internal static readonly FaceBlendShapeProtectionResult Empty = default;

        internal readonly BlendShapeDeformationData? Deformation;
        internal readonly PerVertexDeviationLimits? ExpansionLimits;

        internal bool IsEmpty => Deformation == null && ExpansionLimits == null;

        internal FaceBlendShapeProtectionResult(
            BlendShapeDeformationData? deformation,
            PerVertexDeviationLimits? expansionLimits)
        {
            Deformation = deformation;
            ExpansionLimits = expansionLimits;
        }
    }

    /// <summary>
    /// Collects animated facial, viseme, eyelid, Modular Avatar, and MMD blendshapes for a renderer
    /// and builds cached <see cref="BlendShapeDeformationData"/> plus rest-shrunk overlay
    /// <see cref="PerVertexDeviationLimits"/> for Burst-compatible FA-QEM simplification.
    /// </summary>
    [InitializeOnLoad]
    internal static class FaceBlendShapeProtection
    {
        private const int MaxCacheEntries = 24;

        private sealed class CacheEntry
        {
            internal SourceMeshRevision MeshRevision;
            internal bool HasContentFingerprint;
            internal MeshContentFingerprint ContentFingerprint;
            internal int NormalizedMaxDeltaBits;
            internal int BaseDeviationBits;
            internal string ShapesKey = "";
            internal ulong ProtectionH1;
            internal ulong ProtectionH2;
            internal int ProtectionCount;
            internal int BoneLayoutKey;
            internal FaceBlendShapeProtectionResult Result;
        }

        private static readonly List<CacheEntry> Cache = new();

        private const float MovedVertexDeltaThresholdSq = 1e-10f; // (0.01 mm)^2
        private const double NonFaceBodyVertexRatioThreshold = 0.50d;
        private const double NonFaceShapeVertexRatioThreshold = 0.80d;

        private enum BoneRegion : byte
        {
            Face = 0,
            ConfirmedNonFace = 1,
            Unknown = 2,
        }

        // Exact word-boundary tokens (camelCase / separator / digit split) prevent short English
        // substrings like "lip" or "ear" from false-matching "SkirtFlip", "HairClip", or "Tear".
        private static readonly HashSet<string> FacialBoneWordTokens = new(StringComparer.Ordinal)
        {
            "head", "eye", "eyes", "eyelid", "eyelids", "eyeball", "eyeballs", "eyebrow", "eyebrows",
            "brow", "brows", "cheek", "cheeks", "lip", "lips", "mouth", "tongue", "jaw",
            "nose", "lash", "lashes", "eyelash", "eyelashes", "manpu", "tear", "tears", "face",
            "teeth", "tooth", "chin", "pupil", "pupils", "iris",
        };

        private static readonly string[] FacialBoneSubstringTokens =
        {
            "eyelid", "eyeball", "eyebrow", "eyelash", "mouth", "tongue", "cheek", "manpu",
            "頭", "目", "眉", "頬", "口", "舌", "鼻", "涙", "顔",
        };

        private static readonly HashSet<string> NonFaceBoneWordTokens = new(StringComparer.Ordinal)
        {
            "hip", "hips", "pelvis", "spine", "chest", "upperchest", "torso", "waist", "neck",
            "shoulder", "shoulders", "clavicle", "upperarm", "lowerarm", "forearm", "arm", "arms",
            "elbow", "wrist", "hand", "hands", "finger", "fingers", "thumb", "index", "middle",
            "ring", "pinky", "little", "upperleg", "lowerleg", "thigh", "calf", "shin", "leg", "legs",
            "knee", "ankle", "foot", "feet", "toe", "toes", "heel",
            "breast", "breasts", "bust", "boob", "boobs", "butt",
            "skirt", "dress", "coat", "jacket", "shirt", "blouse", "sleeve", "sleeves", "collar",
            "ribbon", "bow", "obi", "belt", "pant", "pants", "short", "shorts", "sock", "socks",
            "shoe", "shoes", "boot", "boots", "cloth", "clothing", "outfit", "cape", "scarf",
            "apron", "frill", "lace", "tie", "hood", "hat",
            "hair", "bang", "bangs", "ahoge", "ponytail", "twintail", "braid", "sidetail",
            "tail", "wing", "wings", "ear", "ears", "horn", "horns", "kemono",
        };

        private static readonly string[] NonFaceBoneSubstringTokens =
        {
            "upperarm", "lowerarm", "forearm", "upperleg", "lowerleg", "shoulder", "clavicle",
            "pelvis", "skirt", "ribbon", "sleeve", "jacket", "blouse", "ponytail", "twintail",
            "腰", "背骨", "胸", "首", "肩", "腕", "肘", "手", "指", "脚", "足", "膝",
            "スカート", "服", "衣装", "袖", "リボン", "髪", "耳", "尻尾", "翼", "角", "帽子",
        };

        private static readonly HashSet<string> FacialShapeWordTokens = new(StringComparer.Ordinal)
        {
            "viseme", "blink", "wink", "eyelid", "eyelids", "eye", "eyes", "mouth",
            "lip", "lips", "jaw", "cheek", "cheeks", "brow", "brows", "eyebrow", "eyebrows",
            "tongue", "teeth", "tooth", "smile", "angry", "anger", "sad", "sorrow",
            "fun", "joy", "surprised", "surprise", "blush", "tear", "tears", "pupil", "lash", "lashes",
        };

        private static readonly string[] FacialShapeSubstringTokens =
        {
            "vrcv", "viseme", "blink", "wink", "eyelid", "eyeclose", "eyejoy", "eyesmile",
            "mouth", "cheek", "eyebrow", "tongue", "teeth", "smile", "angry",
            "sorrow", "surprised", "blush",
            "まばたき", "ウィンク", "笑い", "にっこり", "にやり", "びっくり", "じと目",
            "困る", "怒り", "悲しむ", "照れ", "涙", "瞳",
        };

        private static readonly HashSet<string> ExactJapaneseFacialShapeNames = new(StringComparer.Ordinal)
        {
            "あ", "い", "う", "え", "お", "ワ", "ω", "▲", "∧", "□", "上", "下", "前",
        };

        // Standard VRChat MMD world facial blendshape names (lip-sync, blink, expressions, eyes).
        private static readonly HashSet<string> StandardMmdFacialShapeNames = new(StringComparer.Ordinal)
        {
            "あ", "い", "う", "え", "お", "ワ", "ω", "▲", "∧", "□",
            "あ２", "い２", "う２", "え２", "お２",
            "にやり", "にっこり", "ぺろっ", "てへぺろ", "てへぺろ２", "口角上げ", "口角下げ", "口横広げ", "歯無し上", "歯無し下",
            "まばたき", "笑い", "ウィンク", "ウィンク２", "ウィンク右", "ｳｨﾝｸ２右", "ウィンク２右",
            "びっくり", "じと目", "なごみ", "はぅ", "悲しむ", "怒り", "困る", "真面目", "にこり",
            "上", "下", "前", "下げる", "上げる", "怒る",
            "瞳小", "瞳大", "ハイライト消", "ハイライト消し", "照れ", "青ざめ", "涙", "はぁと", "星目", "グルグル",
            "vrc.v_sil", "vrc.v_pp", "vrc.v_ff", "vrc.v_th", "vrc.v_dd", "vrc.v_kk", "vrc.v_ch",
            "vrc.v_ss", "vrc.v_nn", "vrc.v_rr", "vrc.v_aa", "vrc.v_e", "vrc.v_ih", "vrc.v_oh", "vrc.v_ou",
            "vrc.blink", "vrc.lowerlid", "vrc.blink_left", "vrc.blink_right",
            "Blink", "Blink_L", "Blink_R",
        };

        static FaceBlendShapeProtection()
        {
            Undo.undoRedoPerformed += ClearCache;
            EditorApplication.projectChanged += ClearCache;
        }

        internal static void ClearCache() => Cache.Clear();

        /// <summary>
        /// Returns true when resolved FA-QEM options enable facial blendshape deformation protection.
        /// </summary>
        internal static bool ShouldApply(in MeshSimplifierOptions options)
            => !options.AllowUnsafeGeometry && options.FaQem.Effective.PreserveFacialBlendShapes;

        /// <summary>
        /// Applies a resolved NDMF <see cref="FaceBlendShapeProtectionResult"/> to build/preview options
        /// and <see cref="FaQemInputs"/>. When NDMF filtering leaves no unprotected facial shapes to guard,
        /// clears <see cref="FaQemOptions.PreserveFacialBlendShapes"/> on the transient resolved options so
        /// <see cref="MeshSimplifier"/> does not fall back to guarding every blendshape on the mesh.
        /// </summary>
        internal static void ApplyResolved(
            ref MeshSimplifierOptions resolvedOptions,
            ref FaQemInputs? faQemInputs,
            in FaceBlendShapeProtectionResult faceResult)
        {
            if (faceResult.IsEmpty)
            {
                var faQem = resolvedOptions.FaQem.Effective;
                if (faQem.PreserveFacialBlendShapes)
                {
                    faQem.PreserveFacialBlendShapes = false;
                    resolvedOptions.FaQem = faQem;
                }
                return;
            }

            var currentInputs = faQemInputs ?? FaQemInputs.Empty;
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
            faQemInputs = FaQemInputs.Normalize(currentInputs);
        }

        /// <summary>
        /// Computes cached <see cref="BlendShapeDeformationData"/> and rest-shrunk overlay
        /// <see cref="PerVertexDeviationLimits"/> for <paramref name="renderer"/> / <paramref name="sourceMesh"/>.
        /// Shapes whose moved vertices are already 100% locked by <paramref name="protectedVertices"/> are
        /// skipped to avoid redundant work and floor inflation, and on combined full-body/mixed meshes
        /// non-facial clothing/body toggle shapes are filtered out.
        /// </summary>
        internal static FaceBlendShapeProtectionResult Calculate(
            GameObject? avatarRoot,
            Renderer? renderer,
            Mesh? sourceMesh,
            in MeshSimplifierOptions options,
            ActiveBlendShapeWeights? activeBlendShapes = null,
            ComputeContext? context = null,
            ProtectedVertexSelection? protectedVertices = null,
            Renderer? boneSourceRenderer = null)
        {
            if (sourceMesh == null || sourceMesh.blendShapeCount == 0 || sourceMesh.vertexCount == 0)
                return FaceBlendShapeProtectionResult.Empty;
            if (!ShouldApply(in options))
                return FaceBlendShapeProtectionResult.Empty;

            var effectiveBoneRenderer = boneSourceRenderer != null ? boneSourceRenderer : renderer;
            if (context != null)
            {
                context.Observe(sourceMesh);
                if (renderer != null) context.Observe(renderer);
                if (effectiveBoneRenderer != null && effectiveBoneRenderer != renderer)
                    context.Observe(effectiveBoneRenderer);
            }

            var faQem = options.FaQem.Effective;
            var normalizedMaxDelta = BlendShapeDeformationData.ResolveNormalizedMaxDeltaDeviation(faQem.MaxSurfaceDeviation);
            var baseMaxDeviation = faQem.MaxSurfaceDeviation > 0f ? faQem.MaxSurfaceDeviation : 0f;

            var guardedSet = new HashSet<int>();
            var prioritySet = new HashSet<int>();
            var mmdSet = new HashSet<int>();
            var animatedOrDescriptorSet = new HashSet<int>();

            if (avatarRoot != null && renderer != null)
            {
                var rendererRelPath = GetRelativePath(avatarRoot.transform, renderer.transform);
                CollectVrcDescriptorShapes(avatarRoot, renderer, rendererRelPath, sourceMesh, guardedSet, prioritySet, animatedOrDescriptorSet, context);
                CollectAnimatorAndModularAvatarShapes(avatarRoot, renderer, rendererRelPath, sourceMesh, guardedSet, animatedOrDescriptorSet, context);

                if (ShouldIncludeMmdFacialShapes(avatarRoot, context))
                {
                    CollectMmdFacialShapes(sourceMesh, guardedSet, mmdSet, animatedOrDescriptorSet);
                }
            }

            // Exclude purely static rest-active customization shapes (not animated/viseme/eyelid/MMD),
            // because ActiveBlendShapeDeltas already preserves the displayed rest silhouette.
            HashSet<int>? excludedSet = null;
            if (activeBlendShapes != null && !activeBlendShapes.IsEmpty)
            {
                for (var i = 0; i < activeBlendShapes.Count; i++)
                {
                    var si = activeBlendShapes[i].ShapeIndex;
                    if (!animatedOrDescriptorSet.Contains(si))
                    {
                        excludedSet ??= new HashSet<int>();
                        excludedSet.Add(si);
                    }
                }
            }

            List<int>? guardedList = null;
            if (guardedSet.Count > 0)
            {
                guardedList = guardedSet.ToList();
                guardedList.Sort();
            }

            List<int>? priorityList = null;
            if (prioritySet.Count > 0)
            {
                priorityList = prioritySet.ToList();
                priorityList.Sort();
            }

            var activeProtection = protectedVertices != null &&
                protectedVertices.Count > 0 &&
                protectedVertices.Length == sourceMesh.vertexCount
                ? protectedVertices
                : null;
            ComputeProtectionFingerprint(activeProtection, out var protH1, out var protH2, out var protCount);
            var boneLayoutKey = ComputeBoneLayoutKey(avatarRoot, effectiveBoneRenderer, context);

            var rev = SourceMeshRevision.Capture(sourceMesh);
            var hasContentFp = !EditorUtility.IsPersistent(sourceMesh);
            var contentFp = hasContentFp
                ? MeshContentFingerprint.ComputeFullOutputFingerprint(
                    sourceMesh, MeshContentFingerprint.Compute(sourceMesh, useMeshUtility: true))
                : default;
            var normBits = BitConverter.SingleToInt32Bits(normalizedMaxDelta);
            var baseDevBits = BitConverter.SingleToInt32Bits(baseMaxDeviation);
            var shapesKey = BuildShapesCacheKey(guardedList, priorityList, mmdSet, excludedSet);

            for (var i = Cache.Count - 1; i >= 0; i--)
            {
                var entry = Cache[i];
                if (entry.MeshRevision == rev &&
                    entry.HasContentFingerprint == hasContentFp &&
                    (!hasContentFp || entry.ContentFingerprint == contentFp) &&
                    entry.NormalizedMaxDeltaBits == normBits &&
                    entry.BaseDeviationBits == baseDevBits &&
                    entry.ProtectionH1 == protH1 &&
                    entry.ProtectionH2 == protH2 &&
                    entry.ProtectionCount == protCount &&
                    entry.BoneLayoutKey == boneLayoutKey &&
                    string.Equals(entry.ShapesKey, shapesKey, StringComparison.Ordinal))
                {
                    var cachedDeform = entry.Result.Deformation;
                    var cachedLimits = entry.Result.ExpansionLimits;
                    if ((cachedDeform == null || cachedDeform.VertexCount == sourceMesh.vertexCount) &&
                        (cachedLimits == null || cachedLimits.Length == sourceMesh.vertexCount))
                    {
                        return entry.Result;
                    }
                    Cache.RemoveAt(i);
                }
            }

            var isMixedWithNonFaceBody = TryClassifyVertexFaceBones(
                avatarRoot, effectiveBoneRenderer, sourceMesh, context, out var vertRegion, out var vertHasWeight);

            var filteredGuardedList = FilterCandidateShapes(
                sourceMesh,
                guardedList,
                prioritySet,
                mmdSet,
                excludedSet,
                isMixedWithNonFaceBody,
                vertRegion,
                vertHasWeight,
                activeProtection,
                out var hasAnyCandidate);

            FaceBlendShapeProtectionResult result;
            if (!hasAnyCandidate)
            {
                result = FaceBlendShapeProtectionResult.Empty;
            }
            else
            {
                var deformation = BlendShapeDeformationData.FromMesh(
                    sourceMesh,
                    guardedShapeIndices: filteredGuardedList,
                    normalizedMaxDeltaDeviation: normalizedMaxDelta,
                    penaltyStrength: BlendShapeDeformationData.DefaultPenaltyStrength,
                    priorityGuardShapeIndices: priorityList,
                    useMeshUtility: true,
                    excludedShapeIndices: excludedSet);

                var expansionLimits = deformation != null && baseMaxDeviation > 0f
                    ? deformation.BuildExpansionDeviationLimits(baseMaxDeviation)
                    : null;

                result = new FaceBlendShapeProtectionResult(deformation, expansionLimits);
            }

            if (Cache.Count >= MaxCacheEntries) Cache.RemoveAt(0);
            Cache.Add(new CacheEntry
            {
                MeshRevision = rev,
                HasContentFingerprint = hasContentFp,
                ContentFingerprint = contentFp,
                NormalizedMaxDeltaBits = normBits,
                BaseDeviationBits = baseDevBits,
                ShapesKey = shapesKey,
                ProtectionH1 = protH1,
                ProtectionH2 = protH2,
                ProtectionCount = protCount,
                BoneLayoutKey = boneLayoutKey,
                Result = result,
            });
            return result;
        }

        /// <summary>
        /// Computes an avatar-wide dependency signature covering VRC descriptor facial references,
        /// FX/Animator clips, Modular Avatar animator/shape components, and AAO MMD compatibility.
        /// </summary>
        internal static string ComputeAvatarDependencySignature(GameObject? avatarRoot)
        {
            if (avatarRoot == null) return "none";
            var h1 = 14695981039346656037UL;
            var h2 = 1099511628211UL;

            void AddInt(int value)
            {
                unchecked
                {
                    h1 = (h1 ^ (uint)value) * 1099511628211UL;
                    h2 = (h2 * 6364136223846793005UL) ^ (uint)(value + 0x9e3779b9);
                }
            }
            void AddString(string? text)
            {
                if (string.IsNullOrEmpty(text)) { AddInt(0); return; }
                AddInt(text!.Length);
                for (var i = 0; i < text.Length; i++) AddInt(text[i]);
            }

            AddInt(ShouldIncludeMmdFacialShapes(avatarRoot, null) ? 1 : 0);

            foreach (var comp in avatarRoot.GetComponents<Component>())
            {
                if (comp == null) continue;
                var type = comp.GetType();
                if (!string.Equals(type.Name, "VRCAvatarDescriptor", StringComparison.Ordinal)) continue;
                AddInt(comp.GetInstanceID());
                AddInt(EditorUtility.GetDirtyCount(comp));
                var visemeMesh = type.GetField("VisemeSkinnedMesh")?.GetValue(comp) as SkinnedMeshRenderer;
                AddInt(visemeMesh != null ? visemeMesh.GetInstanceID() : 0);
                if (type.GetField("VisemeBlendShapes")?.GetValue(comp) is string[] visemes)
                {
                    AddInt(visemes.Length);
                    for (var i = 0; i < visemes.Length; i++) AddString(visemes[i]);
                }
                var eyeSettings = type.GetField("customEyeLookSettings")?.GetValue(comp);
                if (eyeSettings != null)
                {
                    var eyeType = eyeSettings.GetType();
                    var eyelidsMesh = eyeType.GetField("eyelidsSkinnedMesh")?.GetValue(eyeSettings) as SkinnedMeshRenderer;
                    AddInt(eyelidsMesh != null ? eyelidsMesh.GetInstanceID() : 0);
                    if (eyeType.GetField("eyelidsBlendshapes")?.GetValue(eyeSettings) is int[] eyelids)
                    {
                        AddInt(eyelids.Length);
                        for (var i = 0; i < eyelids.Length; i++) AddInt(eyelids[i]);
                    }
                }
                HashControllerList(type.GetField("baseAnimationLayers")?.GetValue(comp) as IEnumerable, AddInt);
                HashControllerList(type.GetField("specialAnimationLayers")?.GetValue(comp) as IEnumerable, AddInt);
                break;
            }

            var animator = avatarRoot.GetComponent<Animator>();
            if (animator != null && animator.runtimeAnimatorController != null)
            {
                HashRuntimeController(animator.runtimeAnimatorController, AddInt);
            }

            foreach (var comp in avatarRoot.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                var typeName = comp.GetType().Name;
                if (string.Equals(typeName, "ModularAvatarMergeAnimator", StringComparison.Ordinal))
                {
                    if (RendererUtility.IsEditorOnlyInHierarchy(comp.gameObject)) continue;
                    var active = comp is not Behaviour b || b.enabled;
                    AddInt(1);
                    AddInt(comp.GetInstanceID());
                    AddInt(active ? 1 : 0);
                    AddInt(EditorUtility.GetDirtyCount(comp));
                    AddString(GetRelativePath(avatarRoot.transform, comp.transform));
                    if (active)
                    {
                        var ctrl = GetMemberValue(comp, "animator") as RuntimeAnimatorController;
                        HashRuntimeController(ctrl, AddInt);
                    }
                }
                else if (string.Equals(typeName, "ModularAvatarShapeChanger", StringComparison.Ordinal) ||
                         string.Equals(typeName, "ModularAvatarBlendshapeSync", StringComparison.Ordinal))
                {
                    if (RendererUtility.IsEditorOnlyInHierarchy(comp.gameObject)) continue;
                    var active = comp is not Behaviour b || b.enabled;
                    AddInt(2);
                    AddInt(comp.GetInstanceID());
                    AddInt(active ? 1 : 0);
                    AddInt(EditorUtility.GetDirtyCount(comp));
                }
            }

            return $"{h1:x16}{h2:x16}";
        }

        /// <summary>
        /// Computes a per-renderer dependency signature for facial blendshape protection
        /// (source mesh revision and hierarchy path relative to the avatar root).
        /// </summary>
        internal static string ComputeRendererDependencySignature(GameObject? avatarRoot, Renderer? renderer)
        {
            if (renderer == null) return "none";
            var mesh = RendererUtility.GetMesh(renderer);
            if (mesh == null || mesh.blendShapeCount == 0) return "none";
            var rev = SourceMeshRevision.Capture(mesh);
            var relPath = avatarRoot != null ? GetRelativePath(avatarRoot.transform, renderer.transform) : renderer.name;
            var activeWeights = ActiveBlendShapeWeights.FromRenderer(renderer, mesh);
            var activeHash = activeWeights != null ? activeWeights.GetHashCode() : 0;
            var boneKey = ComputeBoneLayoutKey(avatarRoot, renderer, null);
            return $"{rev.InstanceId}:{rev.DirtyCount}:{rev.VertexCount}:{rev.TriangleCount}:{rev.SubMeshCount}:{rev.BlendShapeCount}:{rev.BoundsHash}:{activeHash}:{boneKey}:{relPath}";
        }

        private static void CollectVrcDescriptorShapes(
            GameObject avatarRoot,
            Renderer renderer,
            string rendererRelPath,
            Mesh sourceMesh,
            HashSet<int> guarded,
            HashSet<int> priority,
            HashSet<int> animatedOrDescriptor,
            ComputeContext? context)
        {
            var rootBehaviours = context != null
                ? context.GetComponents<MonoBehaviour>(avatarRoot)
                : avatarRoot.GetComponents<MonoBehaviour>();
            for (var ci = 0; ci < rootBehaviours.Length; ci++)
            {
                var comp = rootBehaviours[ci];
                if (comp == null) continue;
                var type = comp.GetType();
                if (!string.Equals(type.Name, "VRCAvatarDescriptor", StringComparison.Ordinal)) continue;
                context?.Observe(comp);

                var visemeMesh = type.GetField("VisemeSkinnedMesh")?.GetValue(comp) as SkinnedMeshRenderer;
                if (IsSameRendererOrPath(avatarRoot, renderer, rendererRelPath, visemeMesh) &&
                    type.GetField("VisemeBlendShapes")?.GetValue(comp) is string[] visemeNames)
                {
                    for (var i = 0; i < visemeNames.Length; i++)
                    {
                        var name = visemeNames[i];
                        if (string.IsNullOrEmpty(name)) continue;
                        var idx = sourceMesh.GetBlendShapeIndex(name);
                        if (idx >= 0)
                        {
                            guarded.Add(idx);
                            priority.Add(idx);
                            animatedOrDescriptor.Add(idx);
                        }
                    }
                }

                var eyeSettings = type.GetField("customEyeLookSettings")?.GetValue(comp);
                if (eyeSettings != null)
                {
                    var eyeType = eyeSettings.GetType();
                    var eyelidsMesh = eyeType.GetField("eyelidsSkinnedMesh")?.GetValue(eyeSettings) as SkinnedMeshRenderer;
                    if (IsSameRendererOrPath(avatarRoot, renderer, rendererRelPath, eyelidsMesh) &&
                        eyeType.GetField("eyelidsBlendshapes")?.GetValue(eyeSettings) is int[] eyelidIndices)
                    {
                        var authoredMesh = eyelidsMesh != null ? eyelidsMesh.sharedMesh : null;
                        var remapByName = authoredMesh != null && !ReferenceEquals(authoredMesh, sourceMesh);
                        for (var i = 0; i < eyelidIndices.Length; i++)
                        {
                            var rawIdx = eyelidIndices[i];
                            var idx = rawIdx;
                            if (remapByName)
                            {
                                if (rawIdx < 0 || rawIdx >= authoredMesh!.blendShapeCount) continue;
                                idx = sourceMesh.GetBlendShapeIndex(authoredMesh.GetBlendShapeName(rawIdx));
                            }
                            if (idx >= 0 && idx < sourceMesh.blendShapeCount)
                            {
                                guarded.Add(idx);
                                priority.Add(idx);
                                animatedOrDescriptor.Add(idx);
                            }
                        }
                    }
                }

                CollectLayerClips(type.GetField("baseAnimationLayers")?.GetValue(comp) as IEnumerable, rendererRelPath, null, sourceMesh, guarded, animatedOrDescriptor, context);
                CollectLayerClips(type.GetField("specialAnimationLayers")?.GetValue(comp) as IEnumerable, rendererRelPath, null, sourceMesh, guarded, animatedOrDescriptor, context);
                break;
            }
        }

        private static void CollectAnimatorAndModularAvatarShapes(
            GameObject avatarRoot,
            Renderer renderer,
            string rendererRelPath,
            Mesh sourceMesh,
            HashSet<int> guarded,
            HashSet<int> animatedOrDescriptor,
            ComputeContext? context)
        {
            var animator = context != null
                ? context.GetComponent<Animator>(avatarRoot)
                : avatarRoot.GetComponent<Animator>();
            if (animator != null)
            {
                context?.Observe(animator);
                if (animator.runtimeAnimatorController != null)
                {
                    CollectControllerClips(animator.runtimeAnimatorController, rendererRelPath, null, sourceMesh, guarded, animatedOrDescriptor, context);
                }
            }

            var childBehaviours = context != null
                ? context.GetComponentsInChildren<MonoBehaviour>(avatarRoot, true)
                : avatarRoot.GetComponentsInChildren<MonoBehaviour>(true);
            for (var ci = 0; ci < childBehaviours.Length; ci++)
            {
                var comp = childBehaviours[ci];
                if (comp == null || RendererUtility.IsEditorOnlyInHierarchy(comp.gameObject)) continue;
                var typeName = comp.GetType().Name;
                if (string.Equals(typeName, "ModularAvatarMergeAnimator", StringComparison.Ordinal))
                {
                    context?.Observe(comp);
                    if (comp is Behaviour behaviour && !behaviour.enabled) continue;
                    var ctrl = GetMemberValue(comp, "animator") as RuntimeAnimatorController;
                    if (ctrl == null) continue;
                    var pathModeObj = GetMemberValue(comp, "pathMode");
                    var isRelative = pathModeObj != null && string.Equals(pathModeObj.ToString(), "Relative", StringComparison.Ordinal);
                    var relativePrefix = isRelative ? GetRelativePath(avatarRoot.transform, comp.transform) : null;
                    CollectControllerClips(ctrl, rendererRelPath, relativePrefix, sourceMesh, guarded, animatedOrDescriptor, context);
                }
                else if (string.Equals(typeName, "ModularAvatarShapeChanger", StringComparison.Ordinal))
                {
                    context?.Observe(comp);
                    if (comp is Behaviour behaviour && !behaviour.enabled) continue;
                    CollectShapeChangerShapes(comp, avatarRoot, renderer, rendererRelPath, sourceMesh, guarded, animatedOrDescriptor);
                }
                else if (string.Equals(typeName, "ModularAvatarBlendshapeSync", StringComparison.Ordinal))
                {
                    context?.Observe(comp);
                    if (comp is Behaviour behaviour && !behaviour.enabled) continue;
                    CollectBlendshapeSyncShapes(comp, avatarRoot, renderer, rendererRelPath, sourceMesh, guarded, animatedOrDescriptor);
                }
            }
        }

        private static void CollectLayerClips(
            IEnumerable? layers,
            string rendererRelPath,
            string? relativePrefix,
            Mesh sourceMesh,
            HashSet<int> guarded,
            HashSet<int> animatedOrDescriptor,
            ComputeContext? context)
        {
            if (layers == null) return;
            foreach (var layer in layers)
            {
                if (layer == null) continue;
                var layerType = layer.GetType();
                var isDefaultObj = layerType.GetField("isDefault")?.GetValue(layer);
                if (isDefaultObj is bool isDefault && isDefault) continue;
                var ctrl = layerType.GetField("animatorController")?.GetValue(layer) as RuntimeAnimatorController;
                if (ctrl != null)
                {
                    CollectControllerClips(ctrl, rendererRelPath, relativePrefix, sourceMesh, guarded, animatedOrDescriptor, context);
                }
            }
        }

        private static void CollectControllerClips(
            RuntimeAnimatorController controller,
            string rendererRelPath,
            string? relativePrefix,
            Mesh sourceMesh,
            HashSet<int> guarded,
            HashSet<int> animatedOrDescriptor,
            ComputeContext? context)
        {
            context?.Observe(controller);
            var clips = controller.animationClips;
            if (clips == null || clips.Length == 0) return;

            var seenClips = new HashSet<AnimationClip>();
            for (var i = 0; i < clips.Length; i++)
            {
                var clip = clips[i];
                if (clip == null || !seenClips.Add(clip)) continue;
                context?.Observe(clip);

                var bindings = AnimationUtility.GetCurveBindings(clip);
                for (var b = 0; b < bindings.Length; b++)
                {
                    var binding = bindings[b];
                    if (binding.type != typeof(SkinnedMeshRenderer)) continue;
                    if (string.IsNullOrEmpty(binding.propertyName) ||
                        !binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
                        continue;

                    var effectivePath = string.IsNullOrEmpty(relativePrefix)
                        ? binding.path
                        : (string.IsNullOrEmpty(binding.path) ? relativePrefix! : $"{relativePrefix}/{binding.path}");

                    if (!string.Equals(effectivePath, rendererRelPath, StringComparison.Ordinal))
                        continue;

                    var shapeName = binding.propertyName.Substring("blendShape.".Length);
                    var idx = sourceMesh.GetBlendShapeIndex(shapeName);
                    if (idx >= 0)
                    {
                        guarded.Add(idx);
                        animatedOrDescriptor.Add(idx);
                    }
                }
            }
        }

        private static void CollectShapeChangerShapes(
            Component comp,
            GameObject avatarRoot,
            Renderer renderer,
            string rendererRelPath,
            Mesh sourceMesh,
            HashSet<int> guarded,
            HashSet<int> animatedOrDescriptor)
        {
            if (GetMemberValue(comp, "Shapes") is not IEnumerable shapes) return;
            foreach (var item in shapes)
            {
                if (item == null) continue;
                var changeType = GetMemberValue(item, "ChangeType")?.ToString();
                if (string.Equals(changeType, "Delete", StringComparison.Ordinal)) continue;

                var targetObj = ResolveAvatarObjectReference(GetMemberValue(item, "Object"), comp);
                if (targetObj == null) continue;
                if (targetObj != renderer.gameObject &&
                    !string.Equals(GetRelativePath(avatarRoot.transform, targetObj.transform), rendererRelPath, StringComparison.Ordinal))
                    continue;

                if (GetMemberValue(item, "ShapeName") is string shapeName && !string.IsNullOrEmpty(shapeName))
                {
                    var idx = sourceMesh.GetBlendShapeIndex(shapeName);
                    if (idx >= 0)
                    {
                        guarded.Add(idx);
                        animatedOrDescriptor.Add(idx);
                    }
                }
            }
        }

        private static void CollectBlendshapeSyncShapes(
            Component comp,
            GameObject avatarRoot,
            Renderer renderer,
            string rendererRelPath,
            Mesh sourceMesh,
            HashSet<int> guarded,
            HashSet<int> animatedOrDescriptor)
        {
            if (GetMemberValue(comp, "Bindings") is not IEnumerable bindings) return;
            var compOnTarget = comp.gameObject == renderer.gameObject ||
                string.Equals(GetRelativePath(avatarRoot.transform, comp.transform), rendererRelPath, StringComparison.Ordinal);

            foreach (var item in bindings)
            {
                if (item == null) continue;
                if (compOnTarget)
                {
                    var localName = GetMemberValue(item, "LocalBlendshape") as string;
                    if (string.IsNullOrEmpty(localName))
                        localName = GetMemberValue(item, "Blendshape") as string;
                    if (!string.IsNullOrEmpty(localName))
                    {
                        var idx = sourceMesh.GetBlendShapeIndex(localName);
                        if (idx >= 0)
                        {
                            guarded.Add(idx);
                            animatedOrDescriptor.Add(idx);
                        }
                    }
                }

                var refObj = ResolveAvatarObjectReference(GetMemberValue(item, "ReferenceMesh"), comp);
                if (refObj != null &&
                    (refObj == renderer.gameObject ||
                     string.Equals(GetRelativePath(avatarRoot.transform, refObj.transform), rendererRelPath, StringComparison.Ordinal)))
                {
                    var refName = GetMemberValue(item, "Blendshape") as string;
                    if (!string.IsNullOrEmpty(refName))
                    {
                        var idx = sourceMesh.GetBlendShapeIndex(refName);
                        if (idx >= 0)
                        {
                            guarded.Add(idx);
                            animatedOrDescriptor.Add(idx);
                        }
                    }
                }
            }
        }

        private static void CollectMmdFacialShapes(
            Mesh sourceMesh,
            HashSet<int> guarded,
            HashSet<int> mmdShapes,
            HashSet<int> animatedOrDescriptor)
        {
            var count = sourceMesh.blendShapeCount;
            for (var i = 0; i < count; i++)
            {
                var name = sourceMesh.GetBlendShapeName(i);
                if (StandardMmdFacialShapeNames.Contains(name))
                {
                    guarded.Add(i);
                    mmdShapes.Add(i);
                    animatedOrDescriptor.Add(i);
                }
            }
        }

        private static List<int>? FilterCandidateShapes(
            Mesh sourceMesh,
            List<int>? guardedList,
            HashSet<int> prioritySet,
            HashSet<int> mmdSet,
            HashSet<int>? excludedSet,
            bool isMixedWithNonFaceBody,
            BoneRegion[]? vertRegion,
            bool[]? vertHasWeight,
            ProtectedVertexSelection? activeProtection,
            out bool hasAnyCandidate)
        {
            hasAnyCandidate = true;
            if (!isMixedWithNonFaceBody && activeProtection == null)
                return guardedList;

            var shapeCount = sourceMesh.blendShapeCount;
            var vertexCount = sourceMesh.vertexCount;
            var hadExplicitGuarded = guardedList != null;
            var candidates = guardedList;
            if (candidates == null)
            {
                candidates = new List<int>(shapeCount);
                for (var si = 0; si < shapeCount; si++)
                {
                    if (excludedSet != null && excludedSet.Contains(si)) continue;
                    candidates.Add(si);
                }
            }
            if (candidates.Count == 0)
            {
                hasAnyCandidate = false;
                return null;
            }

            // A moving vertex is only immune to blendshape delta/flip guards when every triangle
            // incident to it has all three vertices locked; otherwise collapsing two unlocked
            // static neighbors next to a locked moving vertex can still invert that shared triangle
            // during animation (checked by WillFaQemStarGuardShapeFlip).
            bool[]? vertexHasUnlockedIncidentTri = null;
            if (activeProtection != null)
            {
                vertexHasUnlockedIncidentTri = new bool[vertexCount];
                using var meshDataArray = MeshUtility.AcquireReadOnlyMeshData(sourceMesh);
                var data = meshDataArray[0];
                for (var sm = 0; sm < data.subMeshCount; sm++)
                {
                    var desc = data.GetSubMesh(sm);
                    if (desc.topology != MeshTopology.Triangles || desc.indexCount < 3) continue;
                    using var indices = new NativeArray<int>(desc.indexCount, Allocator.Temp);
                    data.GetIndices(indices, sm, applyBaseVertex: true);
                    for (var t = 0; t + 2 < indices.Length; t += 3)
                    {
                        var a = indices[t];
                        var b = indices[t + 1];
                        var c = indices[t + 2];
                        if ((uint)a >= (uint)vertexCount || (uint)b >= (uint)vertexCount || (uint)c >= (uint)vertexCount)
                            continue;
                        if (!activeProtection[a] || !activeProtection[b] || !activeProtection[c])
                        {
                            vertexHasUnlockedIncidentTri[a] = true;
                            vertexHasUnlockedIncidentTri[b] = true;
                            vertexHasUnlockedIncidentTri[c] = true;
                        }
                    }
                }
            }

            var deltaBuffer = new Vector3[vertexCount];
            var seenMoved = new bool[vertexCount];
            var kept = new List<int>(candidates.Count);
            var checkBoneRegions = isMixedWithNonFaceBody && vertRegion != null && vertHasWeight != null;

            for (var c = 0; c < candidates.Count; c++)
            {
                var si = candidates[c];
                if ((uint)si >= (uint)shapeCount) continue;
                if (excludedSet != null && excludedSet.Contains(si)) continue;

                var shapeName = sourceMesh.GetBlendShapeName(si);
                var isPriorityOrMmd = prioritySet.Contains(si) || mmdSet.Contains(si);
                var isFacialName = isPriorityOrMmd || IsFacialShapeName(shapeName);

                var movedVerts = 0;
                var unprotectedMovedVerts = 0;
                var weightedMovedVerts = 0;
                var confirmedNonFaceMovedVerts = 0;
                Array.Clear(seenMoved, 0, vertexCount);

                var frameCount = sourceMesh.GetBlendShapeFrameCount(si);
                for (var fi = 0; fi < frameCount; fi++)
                {
                    sourceMesh.GetBlendShapeFrameVertices(si, fi, deltaBuffer, null, null);
                    for (var v = 0; v < vertexCount; v++)
                    {
                        if (seenMoved[v]) continue;
                        var d = deltaBuffer[v];
                        var sq = d.x * d.x + d.y * d.y + d.z * d.z;
                        if (!float.IsFinite(sq) || sq <= MovedVertexDeltaThresholdSq) continue;

                        seenMoved[v] = true;
                        movedVerts++;
                        if (activeProtection == null || !activeProtection[v] || vertexHasUnlockedIncidentTri![v])
                            unprotectedMovedVerts++;
                        if (checkBoneRegions && vertHasWeight![v])
                        {
                            weightedMovedVerts++;
                            if (vertRegion![v] == BoneRegion.ConfirmedNonFace)
                                confirmedNonFaceMovedVerts++;
                        }
                    }
                }

                if (movedVerts == 0) continue;
                if (activeProtection != null && unprotectedMovedVerts == 0) continue;

                if (checkBoneRegions && !isFacialName && weightedMovedVerts > 0)
                {
                    var confirmedNonFaceRatio = (double)confirmedNonFaceMovedVerts / weightedMovedVerts;
                    // On a combined full-body/mixed mesh with affirmative non-face bones:
                    // - Bare fallback (no descriptor/clips/MMD): drop shapes weighted predominantly
                    //   (>= 50%) to confirmed non-face body/clothing/attachment bones while failing
                    //   closed on unknown/ambiguous bones.
                    // - Explicit clips: drop non-facial-named shapes overwhelmingly (>= 80%) on
                    //   confirmed non-face bones.
                    var threshold = hadExplicitGuarded ? NonFaceShapeVertexRatioThreshold : 0.50d;
                    if (confirmedNonFaceRatio >= threshold)
                        continue;
                }

                kept.Add(si);
            }

            if (kept.Count == 0)
            {
                hasAnyCandidate = false;
                return null;
            }
            return kept;
        }

        private static bool TryClassifyVertexFaceBones(
            GameObject? avatarRoot,
            Renderer? renderer,
            Mesh sourceMesh,
            ComputeContext? context,
            out BoneRegion[]? vertRegion,
            out bool[]? vertHasWeight)
        {
            vertRegion = null;
            vertHasWeight = null;
            if (renderer is not SkinnedMeshRenderer skin) return false;
            var rawBones = skin.bones;
            if (context != null)
            {
                context.Observe(skin, r => r != null && r.bones != null ? r.bones : Array.Empty<Transform>(),
                    (a, b) => a.SequenceEqual(b));
            }
            if (rawBones == null || rawBones.Length == 0) return false;

            var vertexCount = sourceMesh.vertexCount;
            using var bonesPerVertex = sourceMesh.GetBonesPerVertex();
            using var boneWeights = sourceMesh.GetAllBoneWeights();
            if (bonesPerVertex.Length != vertexCount) return false;

            Animator? animator = null;
            if (avatarRoot != null)
            {
                animator = context != null
                    ? context.GetComponent<Animator>(avatarRoot)
                    : avatarRoot.GetComponent<Animator>();
                if (animator != null && context != null)
                {
                    context.Observe(animator);
                    if (animator.avatar != null) context.Observe(animator.avatar);
                }
            }

            Dictionary<Transform, HumanBodyBones>? humanoidByTransform = null;
            Transform? headBone = null;
            if (animator != null && animator.isHuman)
            {
                headBone = animator.GetBoneTransform(HumanBodyBones.Head);
                humanoidByTransform = new Dictionary<Transform, HumanBodyBones>();
                for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
                {
                    var hb = (HumanBodyBones)i;
                    var bone = animator.GetBoneTransform(hb);
                    if (bone != null) humanoidByTransform[bone] = hb;
                }
            }

#if ENABLE_MODULAR_AVATAR
            var mappedBones = avatarRoot != null
                ? AutomaticJointProtection.MapClothingBones(avatarRoot, rawBones, context)
                : rawBones;
#else
            var mappedBones = rawBones;
#endif

            var boneCount = rawBones.Length;
            var boneRegions = new BoneRegion[boneCount];
            var humanMapping = humanoidByTransform != null ? new int[boneCount] : null;
            for (var b = 0; b < boneCount; b++)
            {
                var raw = rawBones[b];
                var mapped = b < mappedBones.Length && mappedBones[b] != null ? mappedBones[b] : raw;
                if (humanMapping != null)
                {
                    humanMapping[b] = mapped != null && humanoidByTransform!.TryGetValue(mapped, out var hbMap)
                        ? (int)hbMap
                        : (int)HumanBodyBones.LastBone;
                }
                if (raw == null)
                {
                    boneRegions[b] = BoneRegion.Face; // Fail closed.
                }
                else if (headBone != null && mapped == headBone)
                {
                    boneRegions[b] = BoneRegion.Face;
                }
                else if (humanoidByTransform != null && mapped != null && humanoidByTransform.TryGetValue(mapped, out var hb))
                {
                    boneRegions[b] = hb is HumanBodyBones.Head or HumanBodyBones.Jaw or HumanBodyBones.LeftEye or HumanBodyBones.RightEye
                        ? BoneRegion.Face
                        : BoneRegion.ConfirmedNonFace;
                }
                else if (IsFacialBoneName(raw.name))
                {
                    boneRegions[b] = BoneRegion.Face;
                }
                else if (IsConfirmedNonFaceBoneName(raw.name))
                {
                    boneRegions[b] = BoneRegion.ConfirmedNonFace;
                }
                else
                {
                    // Unknown/generic rig bones (e.g. "Bone.001", "Joint_03") must fail closed
                    // rather than falsely enabling mixed-body filtering on face-only rigs.
                    boneRegions[b] = BoneRegion.Unknown;
                }
            }

            var isAnatomicalBody = humanMapping != null &&
                HumanoidSkinningCoverage.Evaluate(humanMapping, bonesPerVertex, boneWeights).IsAnatomicalBody;

            var regionFlags = new BoneRegion[vertexCount];
            var weightedFlags = new bool[vertexCount];
            var weightedCount = 0;
            var confirmedNonFaceCount = 0;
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
                    weightedFlags[v] = true;
                    weightedCount++;
                    var region = boneRegions[bestBone];
                    regionFlags[v] = region;
                    if (region == BoneRegion.ConfirmedNonFace) confirmedNonFaceCount++;
                }
            }

            // Require affirmative body/non-face evidence before enabling mixed-mesh filtering.
            var isMixed = isAnatomicalBody ||
                (weightedCount > 0 && (double)confirmedNonFaceCount / weightedCount >= NonFaceBodyVertexRatioThreshold);
            if (!isMixed) return false;

            vertRegion = regionFlags;
            vertHasWeight = weightedFlags;
            return true;
        }

        internal static bool IsFacialBoneName(string name)
            => MatchesWordOrSubstringTokens(name, FacialBoneWordTokens, FacialBoneSubstringTokens);

        private static bool IsConfirmedNonFaceBoneName(string name)
            => MatchesWordOrSubstringTokens(name, NonFaceBoneWordTokens, NonFaceBoneSubstringTokens);

        internal static bool IsFacialShapeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (ExactJapaneseFacialShapeNames.Contains(name.Trim())) return true;
            return MatchesWordOrSubstringTokens(name, FacialShapeWordTokens, FacialShapeSubstringTokens);
        }

        private static bool MatchesWordOrSubstringTokens(
            string name,
            HashSet<string> exactWords,
            string[] substrings)
        {
            if (string.IsNullOrEmpty(name)) return false;
            // Check camelCase / separator / digit-delimited words first so short English words
            // like "lip" or "ear" match "LipPucker" / "ear_L" without false-matching "SkirtFlip" / "Tear".
            var start = -1;
            for (var i = 0; i <= name.Length; i++)
            {
                var isAsciiLetter = i < name.Length &&
                    ((name[i] >= 'a' && name[i] <= 'z') || (name[i] >= 'A' && name[i] <= 'Z'));
                if (!isAsciiLetter)
                {
                    if (start >= 0)
                    {
                        if (exactWords.Contains(name.Substring(start, i - start).ToLowerInvariant()))
                            return true;
                        start = -1;
                    }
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
                    if (exactWords.Contains(name.Substring(start, i - start).ToLowerInvariant()))
                        return true;
                    start = i;
                }
            }

            var norm = NormalizeToken(name);
            if (norm.Length == 0) return false;
            for (var i = 0; i < substrings.Length; i++)
            {
                if (norm.Contains(substrings[i])) return true;
            }
            return false;
        }

        private static string NormalizeToken(string name)
            => string.IsNullOrEmpty(name) ? string.Empty : new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        private static void ComputeProtectionFingerprint(
            ProtectedVertexSelection? selection,
            out ulong h1,
            out ulong h2,
            out int count)
        {
            if (selection == null || selection.Count == 0)
            {
                h1 = 0UL;
                h2 = 0UL;
                count = 0;
                return;
            }
            count = selection.Count;
            h1 = 14695981039346656037UL;
            h2 = 0x9E3779B97F4A7C15UL;
            unchecked
            {
                var len = selection.Length;
                h1 = (h1 ^ (uint)len) * 1099511628211UL;
                h2 = (h2 * 6364136223846793005UL) ^ (uint)count;
                for (var i = 0; i < len; i++)
                {
                    if (!selection[i]) continue;
                    h1 = (h1 ^ (uint)i) * 1099511628211UL;
                    h2 = (h2 * 6364136223846793005UL) ^ (uint)(i + 0x9e3779b9);
                }
            }
        }

        private static int ComputeBoneLayoutKey(GameObject? avatarRoot, Renderer? renderer, ComputeContext? context)
        {
            if (renderer is not SkinnedMeshRenderer skin) return 0;
            if (context != null)
            {
                context.Observe(skin, r => r != null && r.bones != null ? r.bones : Array.Empty<Transform>(),
                    (a, b) => a.SequenceEqual(b));
            }
            unchecked
            {
                var h = 17;
                if (avatarRoot != null)
                {
                    var animator = context != null
                        ? context.GetComponent<Animator>(avatarRoot)
                        : avatarRoot.GetComponent<Animator>();
                    if (animator != null)
                    {
                        if (context != null)
                        {
                            context.Observe(animator);
                            if (animator.avatar != null) context.Observe(animator.avatar);
                        }
                        h = h * 31 + (animator.isHuman ? 1 : 0);
                        h = h * 31 + (animator.avatar != null ? animator.avatar.GetInstanceID() : 0);
                        h = h * 31 + (animator.avatar != null ? EditorUtility.GetDirtyCount(animator.avatar) : 0);
                        if (animator.isHuman)
                        {
                            var head = animator.GetBoneTransform(HumanBodyBones.Head);
                            h = h * 31 + (head != null ? head.GetInstanceID() : 0);
                        }
                    }
                }
                var rawBones = skin.bones;
#if ENABLE_MODULAR_AVATAR
                var mappedBones = avatarRoot != null && rawBones != null && rawBones.Length > 0
                    ? AutomaticJointProtection.MapClothingBones(avatarRoot, rawBones, context)
                    : rawBones;
#else
                var mappedBones = rawBones;
#endif
                h = h * 31 + (rawBones?.Length ?? 0);
                if (rawBones != null)
                {
                    for (var i = 0; i < rawBones.Length; i++)
                    {
                        var b = rawBones[i];
                        var m = mappedBones != null && i < mappedBones.Length ? mappedBones[i] : b;
                        h = h * 31 + (b != null ? HashCode.Combine(b.GetInstanceID(), b.name) : 0);
                        h = h * 31 + (m != null ? m.GetInstanceID() : 0);
                    }
                }
                return h;
            }
        }

        private static bool ShouldIncludeMmdFacialShapes(GameObject avatarRoot, ComputeContext? context)
        {
            var foundTraceAndOptimize = false;
            var behaviours = context != null
                ? context.GetComponentsInChildren<MonoBehaviour>(avatarRoot, true)
                : avatarRoot.GetComponentsInChildren<MonoBehaviour>(true);
            for (var ci = 0; ci < behaviours.Length; ci++)
            {
                var comp = behaviours[ci];
                if (comp == null) continue;
                if (!string.Equals(comp.GetType().Name, "TraceAndOptimize", StringComparison.Ordinal)) continue;
                if (RendererUtility.IsEditorOnlyInHierarchy(comp.gameObject)) continue;
                context?.Observe(comp);
                if (!comp.gameObject.activeInHierarchy || (comp is Behaviour b && !b.enabled)) continue;
                foundTraceAndOptimize = true;
                var mmdValue = GetMemberValue(comp, "mmdWorldCompatibility");
                if (mmdValue is bool mmdCompat) return mmdCompat;
                return true;
            }
            return !foundTraceAndOptimize;
        }

        private static bool IsSameRendererOrPath(
            GameObject avatarRoot,
            Renderer targetRenderer,
            string targetRelPath,
            SkinnedMeshRenderer? candidate)
        {
            if (candidate == null) return false;
            if (candidate == targetRenderer) return true;
            return string.Equals(GetRelativePath(avatarRoot.transform, candidate.transform), targetRelPath, StringComparison.Ordinal);
        }

        private static GameObject? ResolveAvatarObjectReference(object? reference, Component contextComponent)
        {
            if (reference == null) return null;
            var getMethod = reference.GetType().GetMethod("Get", new[] { typeof(Component) });
            return getMethod?.Invoke(reference, new object[] { contextComponent }) as GameObject;
        }

        private static object? GetMemberValue(object instance, string memberName)
        {
            var type = instance.GetType();
            var field = type.GetField(memberName);
            if (field != null) return field.GetValue(instance);
            var prop = type.GetProperty(memberName);
            if (prop != null && prop.CanRead && prop.GetIndexParameters().Length == 0)
                return prop.GetValue(instance);
            return null;
        }

        private static void HashControllerList(IEnumerable? layers, Action<int> addInt)
        {
            if (layers == null) { addInt(0); return; }
            var count = 0;
            foreach (var layer in layers)
            {
                count++;
                if (layer == null) { addInt(0); continue; }
                var layerType = layer.GetType();
                var isDefaultObj = layerType.GetField("isDefault")?.GetValue(layer);
                var isDefault = isDefaultObj is bool b && b;
                addInt(isDefault ? 1 : 0);
                if (!isDefault)
                {
                    var ctrl = layerType.GetField("animatorController")?.GetValue(layer) as RuntimeAnimatorController;
                    HashRuntimeController(ctrl, addInt);
                }
            }
            addInt(count);
        }

        private static void HashRuntimeController(RuntimeAnimatorController? controller, Action<int> addInt)
        {
            if (controller == null) { addInt(0); return; }
            addInt(controller.GetInstanceID());
            addInt(EditorUtility.GetDirtyCount(controller));
            var clips = controller.animationClips;
            addInt(clips?.Length ?? 0);
            if (clips != null)
            {
                for (var i = 0; i < clips.Length; i++)
                {
                    var clip = clips[i];
                    if (clip == null) { addInt(0); continue; }
                    addInt(clip.GetInstanceID());
                    addInt(EditorUtility.GetDirtyCount(clip));
                }
            }
        }

        private static string GetRelativePath(Transform root, Transform target)
        {
            if (target == root) return string.Empty;
            var parts = new List<string>(4);
            var cur = target;
            while (cur != null && cur != root)
            {
                parts.Add(cur.name);
                cur = cur.parent;
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static string BuildShapesCacheKey(
            List<int>? guarded,
            List<int>? priority,
            HashSet<int> mmd,
            HashSet<int>? excluded)
        {
            var gPart = guarded == null ? "ALL" : string.Join(",", guarded);
            var pPart = priority == null ? "" : string.Join(",", priority);
            var mPart = mmd.Count == 0 ? "" : string.Join(",", mmd.OrderBy(x => x));
            var ePart = excluded == null || excluded.Count == 0
                ? ""
                : string.Join(",", excluded.OrderBy(x => x));
            return $"{gPart}|{pPart}|{mPart}|{ePart}";
        }
    }

    internal sealed class FaceProtectionCacheInvalidator : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (importedAssets.Length == 0 && deletedAssets.Length == 0 && movedAssets.Length == 0)
                return;
            FaceBlendShapeProtection.ClearCache();
#if ENABLE_MODULAR_AVATAR
            FaceSubmeshDetector.ClearCache();
#endif
        }
    }
}
