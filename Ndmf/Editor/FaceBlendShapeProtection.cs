#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf.preview;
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
            internal int MeshInstanceId;
            internal int MeshDirtyCount;
            internal int NormalizedMaxDeltaBits;
            internal int BaseDeviationBits;
            internal string ShapesKey = "";
            internal FaceBlendShapeProtectionResult Result;
        }

        private static readonly List<CacheEntry> Cache = new();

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
        /// Computes cached <see cref="BlendShapeDeformationData"/> and rest-shrunk overlay
        /// <see cref="PerVertexDeviationLimits"/> for <paramref name="renderer"/> / <paramref name="sourceMesh"/>.
        /// </summary>
        internal static FaceBlendShapeProtectionResult Calculate(
            GameObject? avatarRoot,
            Renderer? renderer,
            Mesh? sourceMesh,
            in MeshSimplifierOptions options,
            ActiveBlendShapeWeights? activeBlendShapes = null,
            ComputeContext? context = null)
        {
            if (sourceMesh == null || sourceMesh.blendShapeCount == 0 || sourceMesh.vertexCount == 0)
                return FaceBlendShapeProtectionResult.Empty;
            if (!ShouldApply(in options))
                return FaceBlendShapeProtectionResult.Empty;

            if (context != null)
            {
                context.Observe(sourceMesh);
                if (renderer != null) context.Observe(renderer);
            }

            var faQem = options.FaQem.Effective;
            var normalizedMaxDelta = BlendShapeDeformationData.ResolveNormalizedMaxDeltaDeviation(faQem.MaxSurfaceDeviation);
            var baseMaxDeviation = faQem.MaxSurfaceDeviation > 0f ? faQem.MaxSurfaceDeviation : 0f;

            var guardedSet = new HashSet<int>();
            var prioritySet = new HashSet<int>();
            var animatedOrDescriptorSet = new HashSet<int>();

            if (avatarRoot != null && renderer != null)
            {
                var rendererRelPath = GetRelativePath(avatarRoot.transform, renderer.transform);
                CollectVrcDescriptorShapes(avatarRoot, renderer, rendererRelPath, sourceMesh, guardedSet, prioritySet, animatedOrDescriptorSet, context);
                CollectAnimatorAndModularAvatarShapes(avatarRoot, renderer, rendererRelPath, sourceMesh, guardedSet, animatedOrDescriptorSet, context);

                if (ShouldIncludeMmdFacialShapes(avatarRoot, context))
                {
                    CollectMmdFacialShapes(sourceMesh, guardedSet, animatedOrDescriptorSet);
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

            var rev = SourceMeshRevision.Capture(sourceMesh);
            var normBits = BitConverter.SingleToInt32Bits(normalizedMaxDelta);
            var baseDevBits = BitConverter.SingleToInt32Bits(baseMaxDeviation);
            var shapesKey = BuildShapesCacheKey(guardedList, priorityList, excludedSet);

            for (var i = Cache.Count - 1; i >= 0; i--)
            {
                var entry = Cache[i];
                if (entry.MeshInstanceId == rev.InstanceId &&
                    entry.MeshDirtyCount == rev.DirtyCount &&
                    entry.NormalizedMaxDeltaBits == normBits &&
                    entry.BaseDeviationBits == baseDevBits &&
                    string.Equals(entry.ShapesKey, shapesKey, StringComparison.Ordinal))
                {
                    return entry.Result;
                }
            }

            var deformation = BlendShapeDeformationData.FromMesh(
                sourceMesh,
                guardedShapeIndices: guardedList,
                normalizedMaxDeltaDeviation: normalizedMaxDelta,
                penaltyStrength: BlendShapeDeformationData.DefaultPenaltyStrength,
                priorityGuardShapeIndices: priorityList,
                useMeshUtility: true,
                excludedShapeIndices: excludedSet);

            var expansionLimits = deformation != null && baseMaxDeviation > 0f
                ? deformation.BuildExpansionDeviationLimits(baseMaxDeviation)
                : null;

            var result = new FaceBlendShapeProtectionResult(deformation, expansionLimits);
            if (Cache.Count >= MaxCacheEntries) Cache.RemoveAt(0);
            Cache.Add(new CacheEntry
            {
                MeshInstanceId = rev.InstanceId,
                MeshDirtyCount = rev.DirtyCount,
                NormalizedMaxDeltaBits = normBits,
                BaseDeviationBits = baseDevBits,
                ShapesKey = shapesKey,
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
            return $"{rev.InstanceId}:{rev.DirtyCount}:{mesh.blendShapeCount}:{activeHash}:{relPath}";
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
            HashSet<int> animatedOrDescriptor)
        {
            var count = sourceMesh.blendShapeCount;
            for (var i = 0; i < count; i++)
            {
                var name = sourceMesh.GetBlendShapeName(i);
                if (StandardMmdFacialShapeNames.Contains(name))
                {
                    guarded.Add(i);
                    animatedOrDescriptor.Add(i);
                }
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
            HashSet<int>? excluded)
        {
            var gPart = guarded == null ? "ALL" : string.Join(",", guarded);
            var pPart = priority == null ? "" : string.Join(",", priority);
            var ePart = excluded == null || excluded.Count == 0
                ? ""
                : string.Join(",", excluded.OrderBy(x => x));
            return $"{gPart}|{pPart}|{ePart}";
        }
    }
}
