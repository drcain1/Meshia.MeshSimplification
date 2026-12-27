// Swinging PhysBone/DynamicBone curl pose sampling adapted from SwingingBones.cs in
// touma-tw/Meshia.MeshSimplification at commit 29596ac02f46b524b8be5debebbe964d4a893688 (4.3.0;
// 6de2aab2076125f64c3254af6b12d704a001de33), and bent humanoid pose-space QEM sampling modeled on
// PoseSampler.cs at commit 352e7b655b04a933dbdc59bf1554195aeac4dbe8 (4.2.1).
// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// Original MIT license and copyright notice retained in Licenses/TOUMA-MIT.txt.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using nadena.dev.ndmf.preview;
using Unity.Mathematics;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Samples representative bent humanoid poses and swinging PhysBone/DynamicBone curl poses
    /// using a lightweight hidden skeleton mirror, producing per-renderer <see cref="SampledPoseData"/>
    /// skinning matrices that honor Modular Avatar <c>MergeArmature</c> bone mappings without
    /// triggering preview rebuild loops.
    /// </summary>
    internal static class HumanoidPoseSampler
    {
        internal const float SwingingBoneBendAngle = 20f;

        private sealed class SwingingFields
        {
            internal FieldInfo? Root;
            internal FieldInfo? Roots;
            internal FieldInfo? Ignored;
            internal FieldInfo? EndpointPosition;
            internal bool DefaultRootToComponentTransform;
        }

        private static readonly Dictionary<Type, SwingingFields?> SwingingFieldsByType = new();
        private static Dictionary<string, int>? s_muscleIndexByName;

        private static SwingingFields? GetSwingingFields(Type type)
        {
            if (SwingingFieldsByType.TryGetValue(type, out var cached)) return cached;
            SwingingFields? found = null;
            for (var t = type; t != null && found == null; t = t.BaseType)
            {
                if (string.Equals(t.Name, "VRCPhysBoneBase", StringComparison.Ordinal) ||
                    string.Equals(t.Name, "VRCPhysBone", StringComparison.Ordinal))
                {
                    found = new SwingingFields
                    {
                        Root = t.GetField("rootTransform"),
                        Ignored = t.GetField("ignoreTransforms"),
                        EndpointPosition = t.GetField("endpointPosition"),
                        DefaultRootToComponentTransform = true,
                    };
                }
                else if (string.Equals(t.Name, "DynamicBone", StringComparison.Ordinal))
                {
                    found = new SwingingFields
                    {
                        Root = t.GetField("m_Root"),
                        Roots = t.GetField("m_Roots"),
                        Ignored = t.GetField("m_Exclusions"),
                        DefaultRootToComponentTransform = false,
                    };
                }
            }
            SwingingFieldsByType[type] = found;
            return found;
        }

        private static Dictionary<string, int> MuscleIndexByName
        {
            get
            {
                if (s_muscleIndexByName != null) return s_muscleIndexByName;
                var names = HumanTrait.MuscleName;
                var map = new Dictionary<string, int>(names.Length, StringComparer.Ordinal);
                for (var i = 0; i < names.Length; i++)
                {
                    if (!string.IsNullOrEmpty(names[i]) && !map.ContainsKey(names[i]))
                        map[names[i]] = i;
                }
                return s_muscleIndexByName = map;
            }
        }

        internal sealed class RigSnapshot
        {
            private readonly Transform avatarRoot;
            private readonly Matrix4x4 avatarWorldToLocal;
            private readonly Dictionary<Transform, Matrix4x4>[] poseDeltas;
            private readonly Dictionary<Transform, Matrix4x4>[]? swingingOnlyPoseDeltas;
            private readonly HashSet<Transform> swingingBones;
            private readonly Dictionary<Transform, Transform> clothingBoneMap;

            internal int PoseCount => poseDeltas.Length;
            internal bool HasSwingingBones => swingingBones.Count > 0;

            internal RigSnapshot(
                Transform avatarRoot,
                Matrix4x4 avatarWorldToLocal,
                Dictionary<Transform, Matrix4x4>[] poseDeltas,
                Dictionary<Transform, Matrix4x4>[]? swingingOnlyPoseDeltas,
                HashSet<Transform> swingingBones,
                Dictionary<Transform, Transform> clothingBoneMap)
            {
                this.avatarRoot = avatarRoot;
                this.avatarWorldToLocal = avatarWorldToLocal;
                this.poseDeltas = poseDeltas;
                this.swingingOnlyPoseDeltas = swingingOnlyPoseDeltas;
                this.swingingBones = swingingBones;
                this.clothingBoneMap = clothingBoneMap;
            }

            /// <summary>
            /// Builds <see cref="SampledPoseData"/> for a skinned mesh renderer by resolving each bone slot
            /// through MA bone merges to its nearest posed ancestor (humanoid joint or swinging PhysBone).
            /// Returns <see langword="null"/> for unskinned or rigid single-motion meshes so they incur zero overhead.
            /// </summary>
            internal SampledPoseData? BuildForRenderer(
                Renderer? renderer,
                Mesh? inputMesh,
                int maxPoses = int.MaxValue,
                bool swingingOnly = false)
            {
                if (renderer is not SkinnedMeshRenderer skinned || inputMesh == null) return null;
                var activeDeltas = swingingOnly ? swingingOnlyPoseDeltas : poseDeltas;
                if (activeDeltas == null || activeDeltas.Length == 0 || maxPoses <= 0) return null;
                if (swingingOnly && swingingBones.Count == 0) return null;
                var bindposeCount = inputMesh.bindposeCount;
                if (bindposeCount <= 0) return null;
                var bones = skinned.bones;
                if (bones == null || bones.Length == 0) return null;
                var bindposes = inputMesh.bindposes;
                if (bindposes.Length == 0) return null;

                var boneCount = bindposes.Length;
                var nearestPosed = new Transform?[boneCount];
                var distinctAncestors = new HashSet<Transform>();
                var hasStationarySlot = false;
                var anySwinging = false;
                var pose0Map = activeDeltas[0];

                for (var b = 0; b < boneCount; b++)
                {
                    var orig = b < bones.Length ? bones[b] : null;
                    if (orig == null) continue;
                    var ancestor = FindNearestPosedAncestor(orig, pose0Map, swingingOnly);
                    nearestPosed[b] = ancestor;
                    if (ancestor != null)
                    {
                        distinctAncestors.Add(ancestor);
                        if (swingingBones.Contains(ancestor)) anySwinging = true;
                    }
                    else
                    {
                        hasStationarySlot = true;
                    }
                }

                if (swingingOnly && !anySwinging) return null;

                // Single-motion rigid accessories (e.g. weighted solely to one humanoid/swinging bone, or purely stationary)
                // undergo a rigid transform in every pose, so pose QEM equals rest QEM and can be skipped with zero overhead.
                var motionGroups = distinctAncestors.Count + (hasStationarySlot ? 1 : 0);
                if (distinctAncestors.Count == 0 || motionGroups < 2) return null;

                var poseCount = Math.Min(activeDeltas.Length, maxPoses);
                var flat = new float4x4[poseCount * boneCount];
                for (var b = 0; b < boneCount; b++)
                {
                    var orig = b < bones.Length ? bones[b] : null;
                    if (orig == null)
                    {
                        for (var p = 0; p < poseCount; p++)
                            flat[p * boneCount + b] = float4x4.identity;
                        continue;
                    }
                    var slotRestLocal = avatarWorldToLocal * orig.localToWorldMatrix;
                    var ancestor = nearestPosed[b];
                    var bindpose = bindposes[b];
                    for (var p = 0; p < poseCount; p++)
                    {
                        var posedSlot = ancestor != null && activeDeltas[p].TryGetValue(ancestor, out var delta)
                            ? delta * slotRestLocal
                            : slotRestLocal;
                        var m = posedSlot * bindpose;
                        flat[p * boneCount + b] = new float4x4(
                            new float4(m.m00, m.m10, m.m20, m.m30),
                            new float4(m.m01, m.m11, m.m21, m.m31),
                            new float4(m.m02, m.m12, m.m22, m.m32),
                            new float4(m.m03, m.m13, m.m23, m.m33));
                    }
                }
                return SampledPoseData.FromQuantizedFlat(poseCount, boneCount, flat);
            }

            private Transform? ResolveMappedBone(Transform? bone)
            {
#if ENABLE_MODULAR_AVATAR
                return AutomaticJointProtection.ResolveMappedBone(bone, clothingBoneMap);
#else
                return bone;
#endif
            }

            private Transform? FindNearestPosedAncestor(
                Transform? originalBone,
                Dictionary<Transform, Matrix4x4> poseMap,
                bool swingingOnly)
            {
                bool Matches(Transform candidate)
                    => poseMap.ContainsKey(candidate) && (!swingingOnly || swingingBones.Contains(candidate));

                var current = originalBone;
                var guard = 0;
                while (current != null && guard++ < 128)
                {
                    if (Matches(current)) return current;
                    var mapped = ResolveMappedBone(current);
                    if (mapped != null && mapped != current)
                    {
                        var mappedCur = mapped;
                        var mappedGuard = 0;
                        while (mappedCur != null && mappedGuard++ < 128)
                        {
                            if (Matches(mappedCur)) return mappedCur;
                            if (mappedCur == avatarRoot) break;
                            mappedCur = mappedCur.parent;
                        }
                    }
                    if (current == avatarRoot) break;
                    current = current.parent;
                }
                return null;
            }
        }

        private readonly struct SwingingChain
        {
            internal readonly Transform Root;
            internal readonly HashSet<Transform>? Ignored;
            internal readonly Vector3 EndpointPosition;

            internal SwingingChain(Transform root, HashSet<Transform>? ignored, Vector3 endpointPosition)
            {
                Root = root;
                Ignored = ignored;
                EndpointPosition = endpointPosition;
            }
        }

        /// <summary>
        /// Captures two representative poses (deep bend + forward PhysBone curl, and reach/spread/twist +
        /// perpendicular sideways PhysBone curl) for <paramref name="avatarRoot"/> by mirroring only the
        /// needed skeleton chains into a transient hidden root while suppressing hierarchy-change invalidation.
        /// </summary>
        internal static RigSnapshot? Capture(
            GameObject? avatarRoot,
            ComputeContext? context = null,
            bool includeHumanoid = true,
            bool includeSwinging = true)
        {
            if (avatarRoot == null || (!includeHumanoid && !includeSwinging)) return null;

            var rootTransform = avatarRoot.transform;
            var rootScale = rootTransform.lossyScale;
            var rootScaleVol = Mathf.Abs(rootScale.x * rootScale.y * rootScale.z);
            if (!float.IsFinite(rootScaleVol) || rootScaleVol <= 1e-12f) return null;

            var neededTransforms = new HashSet<Transform> { rootTransform };
            var trackedBones = new List<Transform>(64);
            var trackedSet = new HashSet<Transform>();
            var humanoidBoneSet = new HashSet<Transform>();

            void AddNeededAncestors(Transform bone)
            {
                for (var t = bone; t != null && neededTransforms.Add(t); t = t.parent)
                {
                    if (t == rootTransform) break;
                }
            }

            void TrackWithAncestors(Transform bone)
            {
                if (trackedSet.Add(bone)) trackedBones.Add(bone);
                AddNeededAncestors(bone);
            }

            Animator? animator = null;
            Avatar? avatar = null;
            var hasHumanoid = false;
            if (includeHumanoid)
            {
                animator = context != null
                    ? context.GetComponent<Animator>(avatarRoot)
                    : avatarRoot.GetComponent<Animator>();
                if (animator != null)
                {
                    if (context != null) context.Observe(animator);
                    avatar = animator.avatar;
                    if (avatar != null && avatar.isValid && avatar.isHuman)
                    {
                        if (context != null) context.Observe(avatar);
                        var humanCount = 0;
                        for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
                        {
                            var bone = animator.GetBoneTransform((HumanBodyBones)i);
                            if (bone == null || !bone.IsChildOf(rootTransform)) continue;
                            humanoidBoneSet.Add(bone);
                            TrackWithAncestors(bone);
                            humanCount++;
                        }
                        hasHumanoid = humanCount >= 2;
                    }
                }
            }

            var swingingChains = new List<SwingingChain>();
            var swingingBoneSet = new HashSet<Transform>();
            if (includeSwinging)
            {
                CollectSwingingChains(avatarRoot, rootTransform, context, swingingChains, swingingBoneSet, TrackWithAncestors);
            }

            if (!hasHumanoid && swingingBoneSet.Count == 0) return null;

            Dictionary<Transform, Transform> clothingBoneMap;
#if ENABLE_MODULAR_AVATAR
            clothingBoneMap = AutomaticJointProtection.GetClothingBoneMap(avatarRoot, context);
#else
            clothingBoneMap = new Dictionary<Transform, Transform>();
#endif

            // Ensure Modular Avatar MergeArmature target bones (and their ancestors) are present
            // in the mirror so unmerged prefab PhysBones follow their mapped humanoid parents during Preview.
            // Use a worklist so transitive MergeArmature chains are fully resolved.
            var maReparentPairs = new List<(Transform Orig, Transform Mapped)>();
            if (clothingBoneMap.Count > 0)
            {
                var pending = new Queue<Transform>(neededTransforms);
                var processed = new HashSet<Transform>();
                while (pending.Count > 0)
                {
                    var orig = pending.Dequeue();
                    if (orig == rootTransform || !processed.Add(orig)) continue;
#if ENABLE_MODULAR_AVATAR
                    var mapped = AutomaticJointProtection.ResolveMappedBone(orig, clothingBoneMap);
#else
                    Transform? mapped = orig;
#endif
                    if (mapped != null && mapped != orig && mapped.IsChildOf(rootTransform))
                    {
                        for (var t = mapped; t != null && neededTransforms.Add(t); t = t.parent)
                        {
                            pending.Enqueue(t);
                            if (t == rootTransform) break;
                        }
                        maReparentPairs.Add((orig, mapped));
                    }
                }
            }

            if (context != null)
            {
                foreach (var t in neededTransforms) context.Observe(t);
            }

            var avatarWorldToLocal = rootTransform.worldToLocalMatrix;
            if (!IsFiniteMatrix(avatarWorldToLocal)) return null;
            var restLocalByBone = new Dictionary<Transform, Matrix4x4>(trackedBones.Count);
            foreach (var bone in trackedBones)
                restLocalByBone[bone] = avatarWorldToLocal * bone.localToWorldMatrix;

            GameObject? mirrorRoot = null;
            HumanPoseHandler? handler = null;
            var mirrorCreated = false;
#if ENABLE_MODULAR_AVATAR
            MeshiaCascadingAvatarMeshSimplifierEditor.SuppressHierarchyChangeDepth++;
#endif
            try
            {
                try
                {
                    mirrorRoot = new GameObject(avatarRoot.name) { hideFlags = HideFlags.HideAndDontSave };
                    mirrorCreated = true;
                    mirrorRoot.transform.localPosition = Vector3.zero;
                    mirrorRoot.transform.localRotation = Quaternion.identity;
                    mirrorRoot.transform.localScale = rootTransform.localScale;

                    var mirrorByOrig = new Dictionary<Transform, Transform>(neededTransforms.Count)
                    {
                        [rootTransform] = mirrorRoot.transform,
                    };
                    MirrorNeededChildren(rootTransform, mirrorRoot.transform, neededTransforms, mirrorByOrig);

                    HumanPose[]? poseConfigs = null;
                    if (hasHumanoid && avatar != null)
                    {
                        var mirrorAnimator = mirrorRoot.AddComponent<Animator>();
                        mirrorAnimator.avatar = avatar;
                        handler = new HumanPoseHandler(avatar, mirrorRoot.transform);
                        var restPose = default(HumanPose);
                        handler.GetHumanPose(ref restPose);
                        if (restPose.muscles != null && restPose.muscles.Length > 0)
                        {
                            poseConfigs = BuildRepresentativePoses(restPose);
                        }
                        else
                        {
                            handler.Dispose();
                            handler = null;
                            hasHumanoid = false;
                        }
                    }

                    if (!hasHumanoid && swingingBoneSet.Count == 0) return null;

                    // Virtually reparent MA MergeArmature mirror nodes under their mapped avatar target
                    // AFTER HumanPoseHandler binds the humanoid skeleton, preserving exact rest-pose
                    // transforms so unmerged prefab hair/clothing PhysBones ride with Head/Hips in Preview.
                    // Keep consecutive swinging-chain descendants attached to their swinging mirror parent
                    // so cumulative swinging curls are never severed by reparenting child bones onto
                    // stationary target bones.
                    for (var i = 0; i < maReparentPairs.Count; i++)
                    {
                        var (orig, mapped) = maReparentPairs[i];
                        if (swingingBoneSet.Contains(orig) &&
                            orig.parent != null &&
                            swingingBoneSet.Contains(orig.parent))
                            continue;
                        if (!mirrorByOrig.TryGetValue(orig, out var mirrorOrig) ||
                            !mirrorByOrig.TryGetValue(mapped, out var mirrorMapped) ||
                            mirrorOrig == mirrorMapped ||
                            mirrorMapped.IsChildOf(mirrorOrig))
                            continue;
                        var lossy = mirrorMapped.lossyScale;
                        if (Mathf.Abs(lossy.x * lossy.y * lossy.z) <= 1e-12f) continue;
                        mirrorOrig.name = "__ma_" + mirrorOrig.name;
                        mirrorOrig.SetParent(mirrorMapped, worldPositionStays: true);
                    }

                    var restMirroredLocal = new Dictionary<Transform, (Vector3 Pos, Quaternion Rot, Vector3 Scale)>(mirrorByOrig.Count);
                    foreach (var kv in mirrorByOrig)
                    {
                        var mt = kv.Value;
                        restMirroredLocal[mt] = (mt.localPosition, mt.localRotation, mt.localScale);
                    }

                    const int poseCount = 2;
                    var deltas = new Dictionary<Transform, Matrix4x4>[poseCount];
                    Dictionary<Transform, Matrix4x4>[]? swingingOnlyDeltas = null;
                    var mirrorWorldToLocal = mirrorRoot.transform.worldToLocalMatrix;
                    var actualSwinging = new HashSet<Transform>();
                    var combinedSwingingGraph = swingingChains.Count > 0
                        ? BuildCombinedSwingingGraph(swingingChains, mirrorByOrig)
                        : null;

                    void ResetMirrorToRest()
                    {
                        foreach (var kv in restMirroredLocal)
                        {
                            kv.Key.localPosition = kv.Value.Pos;
                            kv.Key.localRotation = kv.Value.Rot;
                            kv.Key.localScale = kv.Value.Scale;
                        }
                    }

                    Dictionary<Transform, Matrix4x4> SampleCurrentDeltas(bool includeHumanoidBones)
                    {
                        var poseDeltaMap = new Dictionary<Transform, Matrix4x4>(trackedBones.Count);
                        foreach (var origBone in trackedBones)
                        {
                            if (!mirrorByOrig.TryGetValue(origBone, out var mirrorBone)) continue;
                            var isActiveHumanoid = includeHumanoidBones && handler != null && humanoidBoneSet.Contains(origBone);
                            var isActiveSwinging = actualSwinging.Contains(origBone);
                            if (!isActiveHumanoid && !isActiveSwinging) continue;
                            var mPose = mirrorWorldToLocal * mirrorBone.localToWorldMatrix;
                            var mRest = restLocalByBone[origBone];
                            poseDeltaMap[origBone] = Mathf.Abs(mRest.determinant) > 1e-12f
                                ? mPose * mRest.inverse
                                : Matrix4x4.identity;
                        }
                        return poseDeltaMap;
                    }

                    for (var p = 0; p < poseCount; p++)
                    {
                        ResetMirrorToRest();

                        if (handler != null && poseConfigs != null && p < poseConfigs.Length)
                        {
                            var pose = poseConfigs[p];
                            handler.SetHumanPose(ref pose);
                        }

                        if (combinedSwingingGraph != null)
                        {
                            BendSwingingGraph(mirrorRoot.transform, combinedSwingingGraph, mirrorByOrig, sideways: p == 1, actualSwinging);
                        }

                        deltas[p] = SampleCurrentDeltas(includeHumanoidBones: true);
                    }

                    if (combinedSwingingGraph != null)
                    {
                        if (handler == null)
                        {
                            swingingOnlyDeltas = deltas;
                        }
                        else
                        {
                            // Capture pure swinging-only deltas from rest (without humanoid joint bends)
                            // so hair renderers with PoseAwareJointSimplification=false stay continuous
                            // across stationary scalp roots even when sharing a RigSnapshot with humanoid poses.
                            swingingOnlyDeltas = new Dictionary<Transform, Matrix4x4>[poseCount];
                            for (var p = 0; p < poseCount; p++)
                            {
                                ResetMirrorToRest();
                                BendSwingingGraph(mirrorRoot.transform, combinedSwingingGraph, mirrorByOrig, sideways: p == 1, actualSwinging);
                                swingingOnlyDeltas[p] = SampleCurrentDeltas(includeHumanoidBones: false);
                            }
                        }
                    }

                    if (!hasHumanoid && actualSwinging.Count == 0) return null;
                    return new RigSnapshot(rootTransform, avatarWorldToLocal, deltas, swingingOnlyDeltas, actualSwinging, clothingBoneMap);
                }
                catch (Exception)
                {
                    return null;
                }
                finally
                {
                    // Always dispose the native HumanPoseHandler BEFORE destroying the mirrored hierarchy.
                    handler?.Dispose();
                    if (mirrorRoot != null) UnityEngine.Object.DestroyImmediate(mirrorRoot);
                }
            }
            finally
            {
#if ENABLE_MODULAR_AVATAR
                if (mirrorCreated)
                {
                    MeshiaCascadingAvatarMeshSimplifierEditor.MarkInternalHierarchyMutation();
                }
                MeshiaCascadingAvatarMeshSimplifierEditor.SuppressHierarchyChangeDepth =
                    Math.Max(0, MeshiaCascadingAvatarMeshSimplifierEditor.SuppressHierarchyChangeDepth - 1);
#endif
            }
        }

        /// <summary>
        /// Computes a dependency signature over the humanoid rig, swinging PhysBone/DynamicBone
        /// components and bone hierarchies, and Modular Avatar MergeArmature mappings so analysis
        /// build and on-demand caches invalidate when any pose input changes.
        /// </summary>
        internal static string ComputePoseDependencySignature(
            GameObject? avatarRoot,
            bool includeHumanoid,
            bool includeSwinging)
        {
            if (avatarRoot == null || (!includeHumanoid && !includeSwinging)) return "off";
            ulong h1 = 14695981039346656037UL;
            ulong h2 = 1099511628211UL;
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
            var hashedTransforms = new HashSet<Transform>();
            void AddTransformChain(Transform? t)
            {
                for (var cur = t; cur != null && cur != avatarRoot.transform && hashedTransforms.Add(cur); cur = cur.parent)
                {
                    AddInt(cur.GetInstanceID());
                    var lp = cur.localPosition;
                    AddInt(Mathf.RoundToInt(lp.x * 10000f));
                    AddInt(Mathf.RoundToInt(lp.y * 10000f));
                    AddInt(Mathf.RoundToInt(lp.z * 10000f));
                    var lr = cur.localRotation;
                    if (lr.w < 0f) { lr.x = -lr.x; lr.y = -lr.y; lr.z = -lr.z; lr.w = -lr.w; }
                    AddInt(Mathf.RoundToInt(lr.x * 10000f));
                    AddInt(Mathf.RoundToInt(lr.y * 10000f));
                    AddInt(Mathf.RoundToInt(lr.z * 10000f));
                    AddInt(Mathf.RoundToInt(lr.w * 10000f));
                    var ls = cur.localScale;
                    AddInt(Mathf.RoundToInt(ls.x * 10000f));
                    AddInt(Mathf.RoundToInt(ls.y * 10000f));
                    AddInt(Mathf.RoundToInt(ls.z * 10000f));
                }
            }

            AddInt(includeHumanoid ? 1 : 0);
            AddInt(includeSwinging ? 1 : 0);
            var rootTransform = avatarRoot.transform;
            var rootScale = rootTransform.lossyScale;
            AddInt(Mathf.RoundToInt(rootScale.x * 10000f));
            AddInt(Mathf.RoundToInt(rootScale.y * 10000f));
            AddInt(Mathf.RoundToInt(rootScale.z * 10000f));

            if (includeHumanoid)
            {
                var animator = avatarRoot.GetComponent<Animator>();
                AddInt(animator != null ? animator.GetInstanceID() : 0);
                var avatar = animator != null ? animator.avatar : null;
                AddInt(avatar != null && avatar.isValid && avatar.isHuman ? avatar.GetInstanceID() : 0);
                if (animator != null && avatar != null && avatar.isValid && avatar.isHuman)
                {
                    for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
                    {
                        var bone = animator.GetBoneTransform((HumanBodyBones)i);
                        AddInt(bone != null && bone.IsChildOf(rootTransform) ? bone.GetInstanceID() : 0);
                        if (bone != null && bone.IsChildOf(rootTransform)) AddTransformChain(bone);
                    }
                }
            }

            if (includeSwinging)
            {
                var behaviours = avatarRoot.GetComponentsInChildren<MonoBehaviour>(true);
                var rootsBuffer = new List<Transform>(4);
                var rootSeen = new HashSet<Transform>();
                var stack = new Stack<Transform>();
                var visited = new HashSet<Transform>();
                for (var bi = 0; bi < behaviours.Length; bi++)
                {
                    var comp = behaviours[bi];
                    if (comp == null) continue;
                    var fields = GetSwingingFields(comp.GetType());
                    if (fields == null) continue;
                    var compActive = comp.enabled &&
                        RendererUtility.IsActiveRelativeToRoot(comp.gameObject, avatarRoot) &&
                        !RendererUtility.IsEditorOnlyInHierarchy(comp.gameObject);
                    AddInt(comp.GetInstanceID());
                    AddInt(compActive ? 1 : 0);
                    if (!compActive) continue;

                    rootsBuffer.Clear();
                    rootSeen.Clear();
                    if (fields.Root?.GetValue(comp) is Transform primaryRoot && primaryRoot != null && rootSeen.Add(primaryRoot))
                        rootsBuffer.Add(primaryRoot);
                    if (fields.Roots?.GetValue(comp) is IList multiRoots && multiRoots.Count > 0)
                    {
                        for (var i = 0; i < multiRoots.Count; i++)
                        {
                            if (multiRoots[i] is Transform extraRoot && extraRoot != null && rootSeen.Add(extraRoot))
                                rootsBuffer.Add(extraRoot);
                        }
                    }
                    if (rootsBuffer.Count == 0 && fields.DefaultRootToComponentTransform && comp.transform != null)
                        rootsBuffer.Add(comp.transform);

                    HashSet<Transform>? ignoredSet = null;
                    if (fields.Ignored?.GetValue(comp) is IList ignores && ignores.Count > 0)
                    {
                        AddInt(ignores.Count);
                        for (var i = 0; i < ignores.Count; i++)
                        {
                            if (ignores[i] is Transform ignored && ignored != null)
                            {
                                ignoredSet ??= new HashSet<Transform>();
                                ignoredSet.Add(ignored);
                                AddInt(ignored.GetInstanceID());
                            }
                        }
                    }
                    else AddInt(0);

                    var ep = fields.EndpointPosition?.GetValue(comp) is Vector3 endpoint ? endpoint : Vector3.zero;
                    if (IsFiniteVector(ep))
                    {
                        AddInt(Mathf.RoundToInt(ep.x * 10000f));
                        AddInt(Mathf.RoundToInt(ep.y * 10000f));
                        AddInt(Mathf.RoundToInt(ep.z * 10000f));
                    }
                    else AddInt(-999999);

                    AddInt(rootsBuffer.Count);
                    for (var ri = 0; ri < rootsBuffer.Count; ri++)
                    {
                        var chainRoot = rootsBuffer[ri];
                        var validRoot = chainRoot != null &&
                            chainRoot.IsChildOf(rootTransform) &&
                            RendererUtility.IsActiveRelativeToRoot(chainRoot.gameObject, avatarRoot) &&
                            !RendererUtility.IsEditorOnlyInHierarchy(chainRoot.gameObject);
                        AddInt(chainRoot != null ? chainRoot.GetInstanceID() : 0);
                        AddInt(validRoot ? 1 : 0);
                        if (!validRoot) continue;
                        stack.Clear();
                        visited.Clear();
                        stack.Push(chainRoot!);
                        while (stack.Count > 0)
                        {
                            var cur = stack.Pop();
                            if (cur == null || !visited.Add(cur)) continue;
                            if (ignoredSet != null && ignoredSet.Contains(cur)) continue;
                            if (cur != chainRoot && (!cur.gameObject.activeSelf || cur.gameObject.CompareTag("EditorOnly")))
                                continue;
                            AddInt(cur.GetInstanceID());
                            AddInt(cur.childCount);
                            AddTransformChain(cur);
                            for (var c = 0; c < cur.childCount; c++) stack.Push(cur.GetChild(c));
                        }
                    }
                }
            }

#if ENABLE_MODULAR_AVATAR
            AddString(AutomaticJointProtection.ComputeMergeArmatureSignature(avatarRoot));
#endif
            return $"{h1:x16}{h2:x16}";
        }

        private static void ObserveActiveAndTagRelativeToRoot(GameObject obj, GameObject root, ComputeContext context)
        {
            var current = obj.transform;
            var rootTransform = root.transform;
            var reachedRoot = false;
            while (current != null)
            {
                var go = current.gameObject;
                if (!reachedRoot)
                {
                    context.Observe(go, g => g.activeSelf);
                    if (current == rootTransform) reachedRoot = true;
                }
                context.Observe(go, g => g.CompareTag("EditorOnly"));
                current = current.parent;
            }
        }

        private static void CollectSwingingChains(
            GameObject avatarRoot,
            Transform rootTransform,
            ComputeContext? context,
            List<SwingingChain> chains,
            HashSet<Transform> swingingBoneSet,
            Action<Transform> trackWithAncestors)
        {
            var behaviours = context != null
                ? context.GetComponentsInChildren<MonoBehaviour>(avatarRoot, true)
                : avatarRoot.GetComponentsInChildren<MonoBehaviour>(true);
            var stack = new Stack<Transform>();
            var visited = new HashSet<Transform>();
            var rootsBuffer = new List<Transform>(4);
            var rootSeen = new HashSet<Transform>();
            foreach (var comp in behaviours)
            {
                if (comp == null) continue;
                var fields = GetSwingingFields(comp.GetType());
                if (fields == null) continue;
                if (context != null)
                {
                    context.Observe(comp);
                    ObserveActiveAndTagRelativeToRoot(comp.gameObject, avatarRoot, context);
                }
                if (!comp.enabled || !IsActiveRelativeToRoot(comp.gameObject, avatarRoot) ||
                    RendererUtility.IsEditorOnlyInHierarchy(comp.gameObject))
                    continue;

                rootsBuffer.Clear();
                rootSeen.Clear();
                if (fields.Root?.GetValue(comp) is Transform primaryRoot && primaryRoot != null && rootSeen.Add(primaryRoot))
                    rootsBuffer.Add(primaryRoot);
                if (fields.Roots?.GetValue(comp) is IList multiRoots && multiRoots.Count > 0)
                {
                    for (var i = 0; i < multiRoots.Count; i++)
                    {
                        if (multiRoots[i] is Transform extraRoot && extraRoot != null && rootSeen.Add(extraRoot))
                            rootsBuffer.Add(extraRoot);
                    }
                }
                if (rootsBuffer.Count == 0 && fields.DefaultRootToComponentTransform && comp.transform != null)
                    rootsBuffer.Add(comp.transform);

                HashSet<Transform>? ignoredSet = null;
                if (fields.Ignored?.GetValue(comp) is IList ignores && ignores.Count > 0)
                {
                    for (var i = 0; i < ignores.Count; i++)
                    {
                        if (ignores[i] is Transform ignored && ignored != null)
                        {
                            ignoredSet ??= new HashSet<Transform>();
                            ignoredSet.Add(ignored);
                        }
                    }
                }

                var endpointPosition = fields.EndpointPosition?.GetValue(comp) is Vector3 ep ? ep : Vector3.zero;

                for (var ri = 0; ri < rootsBuffer.Count; ri++)
                {
                    var chainRoot = rootsBuffer[ri];
                    if (chainRoot == null || !chainRoot.IsChildOf(rootTransform)) continue;
                    if (context != null) ObserveActiveAndTagRelativeToRoot(chainRoot.gameObject, avatarRoot, context);
                    if (!IsActiveRelativeToRoot(chainRoot.gameObject, avatarRoot) ||
                        RendererUtility.IsEditorOnlyInHierarchy(chainRoot.gameObject))
                        continue;

                    chains.Add(new SwingingChain(chainRoot, ignoredSet, endpointPosition));
                    stack.Clear();
                    visited.Clear();
                    stack.Push(chainRoot);
                    while (stack.Count > 0)
                    {
                        var current = stack.Pop();
                        if (current == null || !visited.Add(current)) continue;
                        if (ignoredSet != null && ignoredSet.Contains(current)) continue;
                        if (current != chainRoot)
                        {
                            if (context != null)
                            {
                                context.Observe(current.gameObject, g => g.activeSelf);
                                context.Observe(current.gameObject, g => g.CompareTag("EditorOnly"));
                            }
                            if (!current.gameObject.activeSelf || current.gameObject.CompareTag("EditorOnly")) continue;
                        }
                        swingingBoneSet.Add(current);
                        trackWithAncestors(current);
                        if (context != null)
                            context.Observe(current, t => t != null ? t.childCount : -1);
                        for (var i = 0; i < current.childCount; i++)
                            stack.Push(current.GetChild(i));
                    }
                }
            }
        }

        private sealed class CombinedSwingingGraph
        {
            internal readonly HashSet<Transform> Nodes = new();
            internal readonly Dictionary<Transform, List<Transform>> Children = new();
            internal readonly Dictionary<Transform, Vector3> Endpoints = new();
            internal readonly HashSet<Transform> HasParent = new();
            internal readonly List<Transform> OrderedRoots = new();
        }

        private static CombinedSwingingGraph BuildCombinedSwingingGraph(
            List<SwingingChain> chains,
            Dictionary<Transform, Transform> mirrorByOrig)
        {
            var graph = new CombinedSwingingGraph();
            var childSets = new Dictionary<Transform, HashSet<Transform>>();
            var rootSet = new HashSet<Transform>();
            var visited = new HashSet<Transform>();
            var stack = new Stack<Transform>();

            for (var ci = 0; ci < chains.Count; ci++)
            {
                var chain = chains[ci];
                if (chain.Root == null || !mirrorByOrig.ContainsKey(chain.Root)) continue;
                if (chain.Ignored != null && chain.Ignored.Contains(chain.Root)) continue;

                if (rootSet.Add(chain.Root))
                    graph.OrderedRoots.Add(chain.Root);

                var validEndpoint = IsFiniteVector(chain.EndpointPosition) && chain.EndpointPosition.sqrMagnitude > 1e-8f
                    ? chain.EndpointPosition
                    : Vector3.zero;

                visited.Clear();
                stack.Clear();
                stack.Push(chain.Root);
                while (stack.Count > 0)
                {
                    var bone = stack.Pop();
                    if (bone == null || !visited.Add(bone)) continue;
                    if (chain.Ignored != null && chain.Ignored.Contains(bone)) continue;
                    if (!mirrorByOrig.ContainsKey(bone)) continue;
                    graph.Nodes.Add(bone);

                    if (validEndpoint != Vector3.zero)
                    {
                        if (!graph.Endpoints.TryGetValue(bone, out var existing) ||
                            existing == Vector3.zero ||
                            PreferEndpoint(validEndpoint, existing))
                        {
                            graph.Endpoints[bone] = validEndpoint;
                        }
                    }

                    for (var c = 0; c < bone.childCount; c++)
                    {
                        var child = bone.GetChild(c);
                        if (child == null || !child.gameObject.activeSelf || child.gameObject.CompareTag("EditorOnly"))
                            continue;
                        if (chain.Ignored != null && chain.Ignored.Contains(child)) continue;
                        if (!mirrorByOrig.ContainsKey(child)) continue;

                        if (!childSets.TryGetValue(bone, out var set))
                        {
                            set = new HashSet<Transform>();
                            childSets[bone] = set;
                        }
                        if (set.Add(child))
                        {
                            graph.HasParent.Add(child);
                        }
                        stack.Push(child);
                    }
                }
            }

            // Materialize children in deterministic original hierarchy order so component enumeration order
            // never changes branch count, primary child direction, or curl outcome.
            foreach (var kv in childSets)
            {
                var parent = kv.Key;
                var allowed = kv.Value;
                var ordered = new List<Transform>(allowed.Count);
                for (var c = 0; c < parent.childCount; c++)
                {
                    var child = parent.GetChild(c);
                    if (allowed.Contains(child)) ordered.Add(child);
                }
                graph.Children[parent] = ordered;
            }

            return graph;
        }

        private static bool PreferEndpoint(Vector3 candidate, Vector3 existing)
        {
            var candLen = candidate.sqrMagnitude;
            var existLen = existing.sqrMagnitude;
            if (candLen != existLen) return candLen > existLen;
            if (candidate.x != existing.x) return candidate.x > existing.x;
            if (candidate.y != existing.y) return candidate.y > existing.y;
            return candidate.z > existing.z;
        }

        private static void BendSwingingGraph(
            Transform mirrorAvatarRoot,
            CombinedSwingingGraph graph,
            Dictionary<Transform, Transform> mirrorByOrig,
            bool sideways,
            HashSet<Transform> actualSwinging)
        {
            // Order roots in deterministic parent-before-descendant DFS order of the actual mirror
            // hierarchy (post-MA reparenting) so independent nested roots separated by an ignore list
            // always bend parent-before-child regardless of PhysBone component enumeration order.
            var rootOrigByMirror = new Dictionary<Transform, Transform>(graph.OrderedRoots.Count);
            for (var i = 0; i < graph.OrderedRoots.Count; i++)
            {
                var origRoot = graph.OrderedRoots[i];
                if (mirrorByOrig.TryGetValue(origRoot, out var mirrorNode) && !rootOrigByMirror.ContainsKey(mirrorNode))
                    rootOrigByMirror[mirrorNode] = origRoot;
            }
            var hierarchyOrderedRoots = new List<Transform>(graph.OrderedRoots.Count);
            void CollectRootsDfs(Transform mirrorNode)
            {
                if (rootOrigByMirror.TryGetValue(mirrorNode, out var origRoot))
                    hierarchyOrderedRoots.Add(origRoot);
                for (var c = 0; c < mirrorNode.childCount; c++)
                    CollectRootsDfs(mirrorNode.GetChild(c));
            }
            CollectRootsDfs(mirrorAvatarRoot);

            var bent = new HashSet<Transform>();
            // Start from top-level roots (not driven as children of another swinging bone) first so nested
            // chains inherit their parent's curl; then sweep any remaining roots (e.g. defensive cycle guard).
            for (var pass = 0; pass < 2; pass++)
            {
                for (var i = 0; i < hierarchyOrderedRoots.Count; i++)
                {
                    var root = hierarchyOrderedRoots[i];
                    if (pass == 0 && graph.HasParent.Contains(root)) continue;
                    if (bent.Contains(root)) continue;
                    BendRecursive(root, Vector3.zero);
                }
            }

            void BendRecursive(Transform bone, Vector3 axis)
            {
                if (!mirrorByOrig.TryGetValue(bone, out var copy) || !bent.Add(bone))
                    return;

                graph.Children.TryGetValue(bone, out var validChildren);
                var validChildCount = validChildren != null ? validChildren.Count : 0;

                // Keep multi-branch container roots stationary (e.g. a hair/skirt root owning many chains);
                // curl every bone along individual strand chains (including single-bone endpointPosition chains).
                var direction = Vector3.zero;
                var shouldCurl = false;
                if (validChildCount == 1 || (validChildCount > 1 && axis != Vector3.zero))
                {
                    var delta = mirrorByOrig[validChildren![0]].position - copy.position;
                    if (IsFiniteVector(delta) && delta.sqrMagnitude > 1e-12f)
                    {
                        direction = delta.normalized;
                        shouldCurl = true;
                    }
                }
                else if (validChildCount == 0 &&
                    graph.Endpoints.TryGetValue(bone, out var endpointPosition) &&
                    IsFiniteVector(endpointPosition) &&
                    endpointPosition.sqrMagnitude > 1e-8f)
                {
                    var worldDir = copy.TransformDirection(endpointPosition);
                    if (IsFiniteVector(worldDir) && worldDir.sqrMagnitude > 1e-12f)
                    {
                        direction = worldDir.normalized;
                        shouldCurl = true;
                    }
                }

                if (shouldCurl)
                {
                    if (IsFiniteVector(direction) && direction != Vector3.zero &&
                        (axis == Vector3.zero || Mathf.Abs(Vector3.Dot(axis, direction)) > 0.7f))
                    {
                        var reference = Mathf.Abs(Vector3.Dot(direction, mirrorAvatarRoot.forward)) < 0.9f
                            ? mirrorAvatarRoot.forward
                            : mirrorAvatarRoot.up;
                        var candidateAxis = Vector3.Cross(direction, reference);
                        if (IsFiniteVector(candidateAxis) && candidateAxis.sqrMagnitude > 1e-12f)
                        {
                            axis = candidateAxis.normalized;
                            if (sideways)
                            {
                                var sideAxis = Vector3.Cross(direction, axis);
                                axis = IsFiniteVector(sideAxis) && sideAxis.sqrMagnitude > 1e-12f
                                    ? sideAxis.normalized
                                    : Vector3.zero;
                            }
                        }
                        else
                        {
                            axis = Vector3.zero;
                        }
                    }
                    if (IsFiniteVector(axis) && axis.sqrMagnitude > 1e-12f)
                    {
                        var q = Quaternion.AngleAxis(SwingingBoneBendAngle, axis) * copy.rotation;
                        if (IsFiniteQuaternion(q))
                        {
                            copy.rotation = q;
                            actualSwinging.Add(bone);
                        }
                    }
                }
                else if (IsFiniteVector(axis) && axis.sqrMagnitude > 1e-12f)
                {
                    // Leaf tip of a bending chain still inherits its parent's curl; mark it swinging too.
                    actualSwinging.Add(bone);
                }

                if (validChildren != null)
                {
                    for (var c = 0; c < validChildren.Count; c++)
                        BendRecursive(validChildren[c], axis);
                }
            }
        }

        private static bool IsFiniteVector(Vector3 v)
            => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);

        private static bool IsFiniteQuaternion(Quaternion q)
            => float.IsFinite(q.x) && float.IsFinite(q.y) && float.IsFinite(q.z) && float.IsFinite(q.w);

        private static bool IsFiniteMatrix(in Matrix4x4 m)
            => float.IsFinite(m.m00) && float.IsFinite(m.m01) && float.IsFinite(m.m02) && float.IsFinite(m.m03) &&
               float.IsFinite(m.m10) && float.IsFinite(m.m11) && float.IsFinite(m.m12) && float.IsFinite(m.m13) &&
               float.IsFinite(m.m20) && float.IsFinite(m.m21) && float.IsFinite(m.m22) && float.IsFinite(m.m23) &&
               float.IsFinite(m.m30) && float.IsFinite(m.m31) && float.IsFinite(m.m32) && float.IsFinite(m.m33);

        private static bool IsActiveRelativeToRoot(GameObject obj, GameObject root)
            => RendererUtility.IsActiveRelativeToRoot(obj, root);

        private static void MirrorNeededChildren(
            Transform origParent,
            Transform mirrorParent,
            HashSet<Transform> needed,
            Dictionary<Transform, Transform> mirrorByOrig)
        {
            var childCount = origParent.childCount;
            for (var i = 0; i < childCount; i++)
            {
                var child = origParent.GetChild(i);
                if (!needed.Contains(child)) continue;
                var clone = new GameObject(child.name) { hideFlags = HideFlags.HideAndDontSave };
                var ct = clone.transform;
                ct.SetParent(mirrorParent, false);
                ct.localPosition = child.localPosition;
                ct.localRotation = child.localRotation;
                ct.localScale = child.localScale;
                mirrorByOrig[child] = ct;
                MirrorNeededChildren(child, ct, needed, mirrorByOrig);
            }
        }

        private static HumanPose[] BuildRepresentativePoses(HumanPose restPose)
        {
            var muscleCount = restPose.muscles.Length;
            var map = MuscleIndexByName;

            HumanPose ClonePose()
            {
                var muscles = new float[muscleCount];
                Array.Copy(restPose.muscles, muscles, muscleCount);
                return new HumanPose
                {
                    bodyPosition = restPose.bodyPosition,
                    bodyRotation = restPose.bodyRotation,
                    muscles = muscles,
                };
            }

            void SetMuscle(float[] muscles, string name, float value)
            {
                if (map.TryGetValue(name, out var idx) && (uint)idx < (uint)muscles.Length)
                    muscles[idx] = value;
            }

            void SetMusclesEndingWith(float[] muscles, string suffix, float value)
            {
                foreach (var kv in map)
                {
                    if (kv.Key.EndsWith(suffix, StringComparison.Ordinal) && (uint)kv.Value < (uint)muscles.Length)
                        muscles[kv.Value] = value;
                }
            }

            // Pose 0: Deep bend (squat/sit knees & hips, bent elbows, flexed wrists/ankles, curled fingers).
            var deepBend = ClonePose();
            var m0 = deepBend.muscles;
            SetMuscle(m0, "Left Forearm Stretch", -0.85f);
            SetMuscle(m0, "Right Forearm Stretch", -0.85f);
            SetMuscle(m0, "Left Lower Leg Stretch", -0.85f);
            SetMuscle(m0, "Right Lower Leg Stretch", -0.85f);
            SetMuscle(m0, "Left Upper Leg Front-Back", 0.65f);
            SetMuscle(m0, "Right Upper Leg Front-Back", 0.65f);
            SetMuscle(m0, "Spine Front-Back", -0.35f);
            SetMuscle(m0, "Chest Front-Back", -0.35f);
            SetMuscle(m0, "Left Hand Down-Up", 0.55f);
            SetMuscle(m0, "Right Hand Down-Up", 0.55f);
            SetMuscle(m0, "Left Foot Up-Down", 0.45f);
            SetMuscle(m0, "Right Foot Up-Down", 0.45f);
            SetMuscle(m0, "Neck Nod Down-Up", -0.40f);
            SetMuscle(m0, "Head Nod Down-Up", -0.40f);
            SetMusclesEndingWith(m0, " 1 Stretched", -0.75f);
            SetMusclesEndingWith(m0, " 2 Stretched", -0.75f);
            SetMusclesEndingWith(m0, " 3 Stretched", -0.75f);

            // Pose 1: Reach, spread & twist (raised/twisted arms, spread legs, torso twist, spread fingers).
            var reachTwist = ClonePose();
            var m1 = reachTwist.muscles;
            SetMuscle(m1, "Left Arm Down-Up", 0.80f);
            SetMuscle(m1, "Right Arm Down-Up", 0.80f);
            SetMuscle(m1, "Left Arm Front-Back", 0.50f);
            SetMuscle(m1, "Right Arm Front-Back", 0.50f);
            SetMuscle(m1, "Left Arm Twist In-Out", 0.55f);
            SetMuscle(m1, "Right Arm Twist In-Out", 0.55f);
            SetMuscle(m1, "Left Forearm Stretch", -0.35f);
            SetMuscle(m1, "Right Forearm Stretch", -0.35f);
            SetMuscle(m1, "Left Forearm Twist In-Out", 0.55f);
            SetMuscle(m1, "Right Forearm Twist In-Out", 0.55f);
            SetMuscle(m1, "Left Upper Leg In-Out", 0.60f);
            SetMuscle(m1, "Right Upper Leg In-Out", 0.60f);
            SetMuscle(m1, "Left Upper Leg Twist In-Out", 0.45f);
            SetMuscle(m1, "Right Upper Leg Twist In-Out", 0.45f);
            SetMuscle(m1, "Left Lower Leg Stretch", -0.45f);
            SetMuscle(m1, "Right Lower Leg Stretch", -0.45f);
            SetMuscle(m1, "Spine Twist Left-Right", 0.55f);
            SetMuscle(m1, "Chest Twist Left-Right", 0.55f);
            SetMuscle(m1, "Left Hand In-Out", 0.50f);
            SetMuscle(m1, "Right Hand In-Out", 0.50f);
            SetMusclesEndingWith(m1, " Spread", 0.60f);
            SetMusclesEndingWith(m1, " 1 Stretched", -0.30f);

            return new[] { deepBend, reachTwist };
        }
    }
}
