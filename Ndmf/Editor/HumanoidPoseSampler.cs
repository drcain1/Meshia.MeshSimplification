#nullable enable
using System;
using System.Collections.Generic;
using nadena.dev.ndmf.preview;
using Unity.Mathematics;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Samples representative bent humanoid poses using a lightweight hidden skeleton mirror and
    /// <see cref="HumanPoseHandler"/>, producing per-renderer <see cref="SampledPoseData"/> skinning matrices
    /// that honor Modular Avatar <c>MergeArmature</c> bone mappings without triggering preview rebuild loops.
    /// </summary>
    internal static class HumanoidPoseSampler
    {
        private static Dictionary<string, int>? s_muscleIndexByName;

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
            private readonly Dictionary<Transform, Matrix4x4>[] humanoidPoseDeltas;
            private readonly Dictionary<Transform, Transform> clothingBoneMap;

            internal int PoseCount => humanoidPoseDeltas.Length;

            internal RigSnapshot(
                Transform avatarRoot,
                Matrix4x4 avatarWorldToLocal,
                Dictionary<Transform, Matrix4x4>[] humanoidPoseDeltas,
                Dictionary<Transform, Transform> clothingBoneMap)
            {
                this.avatarRoot = avatarRoot;
                this.avatarWorldToLocal = avatarWorldToLocal;
                this.humanoidPoseDeltas = humanoidPoseDeltas;
                this.clothingBoneMap = clothingBoneMap;
            }

            /// <summary>
            /// Builds <see cref="SampledPoseData"/> for a skinned mesh renderer by resolving each bone slot
            /// through MA bone merges to its nearest humanoid ancestor. Returns <see langword="null"/> for
            /// unskinned or rigid single-humanoid-bone meshes so they incur zero runtime overhead.
            /// </summary>
            internal SampledPoseData? BuildForRenderer(Renderer? renderer, Mesh? inputMesh)
            {
                if (renderer is not SkinnedMeshRenderer skinned || inputMesh == null) return null;
                var bindposeCount = inputMesh.bindposeCount;
                if (bindposeCount <= 0) return null;
                var bones = skinned.bones;
                if (bones == null || bones.Length == 0) return null;
                var bindposes = inputMesh.bindposes;
                if (bindposes.Length == 0) return null;

                var boneCount = bindposes.Length;
                var nearestHumanoid = new Transform?[boneCount];
                var distinctAncestors = new HashSet<Transform>();
                var hasStationarySlot = false;
                var pose0Map = humanoidPoseDeltas[0];

                for (var b = 0; b < boneCount; b++)
                {
                    var orig = b < bones.Length ? bones[b] : null;
                    if (orig == null) continue;
                    var mapped = ResolveMappedBone(orig);
                    var ancestor = FindNearestHumanoidAncestor(mapped, pose0Map);
                    nearestHumanoid[b] = ancestor;
                    if (ancestor != null) distinctAncestors.Add(ancestor);
                    else hasStationarySlot = true;
                }

                // Single-motion rigid accessories (e.g. weighted solely to one humanoid bone, or purely stationary)
                // undergo a rigid transform in every pose, so pose QEM equals rest QEM and can be skipped with zero overhead.
                // Meshes blending a moving humanoid bone against a stationary non-humanoid bone still deform and are kept.
                var motionGroups = distinctAncestors.Count + (hasStationarySlot ? 1 : 0);
                if (distinctAncestors.Count == 0 || motionGroups < 2) return null;

                var poseCount = humanoidPoseDeltas.Length;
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
                    var ancestor = nearestHumanoid[b];
                    var bindpose = bindposes[b];
                    for (var p = 0; p < poseCount; p++)
                    {
                        var posedSlot = ancestor != null && humanoidPoseDeltas[p].TryGetValue(ancestor, out var delta)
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

            private Transform? FindNearestHumanoidAncestor(Transform? bone, Dictionary<Transform, Matrix4x4> poseMap)
            {
                var current = bone;
                var guard = 0;
                while (current != null && guard++ < 128)
                {
                    if (poseMap.ContainsKey(current)) return current;
                    if (current == avatarRoot) break;
                    current = current.parent;
                }
                return null;
            }
        }

        /// <summary>
        /// Captures two representative humanoid bent poses (deep bend/curl + reach/spread/twist)
        /// for <paramref name="avatarRoot"/> by mirroring only the humanoid skeleton chain into a
        /// transient hidden root while suppressing inspector hierarchy-change invalidation.
        /// </summary>
        internal static RigSnapshot? Capture(GameObject? avatarRoot, ComputeContext? context = null)
        {
            if (avatarRoot == null) return null;
            var animator = context != null
                ? context.GetComponent<Animator>(avatarRoot)
                : avatarRoot.GetComponent<Animator>();
            if (animator == null) return null;
            if (context != null) context.Observe(animator);
            var avatar = animator.avatar;
            if (avatar == null || !avatar.isValid || !avatar.isHuman) return null;
            if (context != null) context.Observe(avatar);

            var rootTransform = avatarRoot.transform;
            var humanoidBones = new List<Transform>(55);
            var neededTransforms = new HashSet<Transform> { rootTransform };
            for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var bone = animator.GetBoneTransform((HumanBodyBones)i);
                if (bone == null || !bone.IsChildOf(rootTransform)) continue;
                if (!humanoidBones.Contains(bone)) humanoidBones.Add(bone);
                for (var t = bone; t != null && neededTransforms.Add(t); t = t.parent)
                {
                    if (t == rootTransform) break;
                }
            }
            if (humanoidBones.Count < 2) return null;

            if (context != null)
            {
                foreach (var t in neededTransforms) context.Observe(t);
            }

            Dictionary<Transform, Transform> clothingBoneMap;
#if ENABLE_MODULAR_AVATAR
            clothingBoneMap = AutomaticJointProtection.GetClothingBoneMap(avatarRoot, context);
#else
            clothingBoneMap = new Dictionary<Transform, Transform>();
#endif

            var avatarWorldToLocal = rootTransform.worldToLocalMatrix;
            var restLocalByBone = new Dictionary<Transform, Matrix4x4>(humanoidBones.Count);
            foreach (var bone in humanoidBones)
                restLocalByBone[bone] = avatarWorldToLocal * bone.localToWorldMatrix;

            GameObject? mirrorRoot = null;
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

                    var mirrorAnimator = mirrorRoot.AddComponent<Animator>();
                    mirrorAnimator.avatar = avatar;

                    using var handler = new HumanPoseHandler(avatar, mirrorRoot.transform);
                    var restPose = default(HumanPose);
                    handler.GetHumanPose(ref restPose);
                    if (restPose.muscles == null || restPose.muscles.Length == 0) return null;

                    var poseConfigs = BuildRepresentativePoses(restPose);
                    var deltas = new Dictionary<Transform, Matrix4x4>[poseConfigs.Length];
                    var mirrorWorldToLocal = mirrorRoot.transform.worldToLocalMatrix;

                    for (var p = 0; p < poseConfigs.Length; p++)
                    {
                        var pose = poseConfigs[p];
                        handler.SetHumanPose(ref pose);
                        var poseDeltas = new Dictionary<Transform, Matrix4x4>(humanoidBones.Count);
                        foreach (var origBone in humanoidBones)
                        {
                            if (!mirrorByOrig.TryGetValue(origBone, out var mirrorBone)) continue;
                            var mPose = mirrorWorldToLocal * mirrorBone.localToWorldMatrix;
                            var mRest = restLocalByBone[origBone];
                            poseDeltas[origBone] = mPose * mRest.inverse;
                        }
                        deltas[p] = poseDeltas;
                    }

                    return new RigSnapshot(rootTransform, avatarWorldToLocal, deltas, clothingBoneMap);
                }
                catch (Exception)
                {
                    return null;
                }
                finally
                {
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
