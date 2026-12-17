#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using nadena.dev.ndmf.preview;
using Unity.Mathematics;
using UnityEngine;

namespace Meshia.MeshSimplification.Ndmf.Editor
{
    // Resolve only the palette here. Connectivity and dominant weights are checked
    // once by FA-QEM when preparing a reduction sequence, not on every slider edit.
    internal static class AutomaticJointProtection
    {
#if ENABLE_MODULAR_AVATAR
        private sealed class Mapping
        {
            internal readonly ComputeContext Context = new("Meshia clothing joint mapping");
            internal readonly Dictionary<Transform, Transform> Bones = new();
            internal readonly Dictionary<Transform, string> FailedMergeRoots = new();
            internal int Epoch;
        }
        private static readonly ConditionalWeakTable<GameObject, Mapping> Mappings = new();
        private static readonly List<WeakReference<Mapping>> ActiveMappings = new();
        private static int MappingEpoch;

        internal static void ClearMappings()
        {
            MappingEpoch++;
            for (var i = ActiveMappings.Count - 1; i >= 0; i--)
            {
                if (ActiveMappings[i].TryGetTarget(out var mapping))
                    mapping.Context.Invalidate();
                ActiveMappings.RemoveAt(i);
            }
        }

        internal static Dictionary<Transform, Transform> BuildClothingBoneMap(GameObject? root)
        {
            var bones = new Dictionary<Transform, Transform>();
            if (root == null) return bones;
            var merges = root.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>(true);
            foreach (var merge in merges)
            {
                if (merge == null || !merge.enabled) continue;
                var target = merge.mergeTargetObject;
                if (target == null || !target.transform.IsChildOf(root.transform)) continue;
                bones[merge.transform] = target.transform;
                var pairs = merge.GetBonesMapping();
                if (pairs == null) continue;
                foreach (var pair in pairs)
                {
                    if (pair.Item1 != null && pair.Item2 != null) bones[pair.Item2] = pair.Item1;
                }
            }
            return bones;
        }

        internal static Dictionary<Transform, Transform> BuildClothingBoneMapSafe(
            GameObject? root,
            out List<(Transform MergeRoot, string Error)>? failedMerges)
        {
            var bones = new Dictionary<Transform, Transform>();
            failedMerges = null;
            if (root == null) return bones;
            var merges = root.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>(true);
            foreach (var merge in merges)
            {
                if (merge == null || !merge.enabled) continue;
                try
                {
                    var target = merge.mergeTargetObject;
                    if (target == null || !target.transform.IsChildOf(root.transform)) continue;
                    var pairs = merge.GetBonesMapping();
                    bones[merge.transform] = target.transform;
                    if (pairs == null) continue;
                    foreach (var pair in pairs)
                    {
                        if (pair.Item1 != null && pair.Item2 != null) bones[pair.Item2] = pair.Item1;
                    }
                }
                catch (Exception error)
                {
                    failedMerges ??= new List<(Transform, string)>();
                    failedMerges.Add((merge.transform, error.Message));
                }
            }
            return bones;
        }

        internal static Transform? ResolveMappedBone(Transform? bone, Dictionary<Transform, Transform> boneMap)
        {
            if (bone == null || boneMap.Count == 0) return bone;
            var current = bone;
            var remaining = boneMap.Count + 1;
            while (current != null && boneMap.TryGetValue(current, out var next))
            {
                if (--remaining == 0) return null;
                current = next;
            }
            return current;
        }

        internal static Dictionary<Transform, Transform> GetClothingBoneMap(GameObject? root, ComputeContext? context = null)
            => GetClothingBoneMap(root, context, out _);

        internal static Dictionary<Transform, Transform> GetClothingBoneMap(
            GameObject? root,
            ComputeContext? context,
            out Dictionary<Transform, string>? failedMergeRoots)
        {
            failedMergeRoots = null;
            if (root == null) return new Dictionary<Transform, Transform>();
            if (context == null)
            {
                var fresh = BuildClothingBoneMapSafe(root, out var failed);
                if (failed != null && failed.Count > 0)
                {
                    failedMergeRoots = new Dictionary<Transform, string>(failed.Count);
                    for (var i = 0; i < failed.Count; i++)
                    {
                        var (mergeRoot, err) = failed[i];
                        if (mergeRoot != null && !failedMergeRoots.ContainsKey(mergeRoot))
                            failedMergeRoots[mergeRoot] = err;
                    }
                }
                return fresh;
            }

            Mapping mapping;
            if (Mappings.TryGetValue(root, out var cached) && cached.Epoch == MappingEpoch && !cached.Context.IsInvalidated)
                mapping = cached;
            else
            {
                if (Mappings.TryGetValue(root, out var stale))
                {
                    stale.Context.Invalidate();
                    Mappings.Remove(root);
                }
                mapping = new Mapping { Epoch = MappingEpoch };
                var observed = new HashSet<Transform>();
                var merges = mapping.Context.GetComponentsInChildren<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>(root, true);
                foreach (var merge in merges)
                {
                    mapping.Context.Observe(merge);
                    if (!merge.enabled) continue;
                    var target = merge.mergeTargetObject;
                    if (target == null) continue;
                    if (!target.transform.IsChildOf(root.transform))
                    {
                        mapping.Context.ObservePath(target.transform);
                        continue;
                    }
                    foreach (var rig in new[] { merge.gameObject, target })
                        foreach (var bone in mapping.Context.GetComponentsInChildren<Transform>(rig, true))
                            if (observed.Add(bone))
                            {
                                mapping.Context.ObservePath(bone);
                                mapping.Context.Observe(bone.gameObject, g => g.name);
                                mapping.Context.Observe(bone, t => (t.name, t.parent, t.GetSiblingIndex()));
                            }
                    try
                    {
                        var pairs = merge.GetBonesMapping();
                        mapping.Bones[merge.transform] = target.transform;
                        if (pairs == null) continue;
                        foreach (var pair in pairs)
                            if (pair.Item1 != null && pair.Item2 != null) mapping.Bones[pair.Item2] = pair.Item1;
                    }
                    catch (Exception error)
                    {
                        if (!mapping.FailedMergeRoots.ContainsKey(merge.transform))
                            mapping.FailedMergeRoots[merge.transform] = error.Message;
                    }
                }
                Mappings.Add(root, mapping);
                if (ActiveMappings.Count >= 64)
                    ActiveMappings.RemoveAll(w => !w.TryGetTarget(out _));
                ActiveMappings.Add(new WeakReference<Mapping>(mapping));
            }
            mapping.Context.Invalidates(context);
            if (mapping.FailedMergeRoots.Count > 0)
                failedMergeRoots = mapping.FailedMergeRoots;
            return mapping.Bones;
        }

        internal static Transform[] MapClothingBones(GameObject? root, Transform[] bones, ComputeContext? context = null)
        {
            if (root == null || bones.Length == 0) return bones;
            var boneMap = GetClothingBoneMap(root, context);
            if (boneMap.Count == 0) return bones;
            var mapped = (Transform[])bones.Clone();
            for (var i = 0; i < mapped.Length; i++)
            {
                var remaining = boneMap.Count + 1;
                while (mapped[i] != null && boneMap.TryGetValue(mapped[i], out var next))
                {
                    if (--remaining == 0) { mapped[i] = null!; break; }
                    mapped[i] = next;
                }
            }
            return mapped;
        }
#endif
        private static readonly (HumanBodyBones upper, HumanBodyBones lower)[] Joints =
        {
            (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg),
            (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg),
            (HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot),
            (HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot),
            (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm),
            (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm),
            (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand),
            (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand),
        };

        internal static MeshSimplifierOptions Resolve(GameObject? root, Renderer renderer,
            MeshSimplifierOptions options, ComputeContext? context = null, Transform[]? mappedBones = null)
        {
            options.SkinningProtection.AutomaticJointBonePairs.Clear();
            if (options.AllowUnsafeGeometry || options.SkinningProtection.Policy != SkinningProtectionPolicy.AutoDeforming ||
                renderer is not SkinnedMeshRenderer skin || root == null) return options;
            var animator = context != null ? context.GetComponent<Animator>(root) : root.GetComponent<Animator>();
            if (animator == null) return options;
            context?.Observe(animator);
            if (animator.avatar != null) context?.Observe(animator.avatar);
            if (!animator.isHuman) return options;
            var bones = mappedBones ?? skin.bones;
#if ENABLE_MODULAR_AVATAR
            if (mappedBones == null) bones = MapClothingBones(root, bones, context);
#endif
            foreach (var joint in Joints)
            {
                var upper = animator.GetBoneTransform(joint.upper);
                var lower = animator.GetBoneTransform(joint.lower);
                if (upper == null || lower == null || upper == lower) continue;
                AddPair(ref options.SkinningProtection, bones, upper, lower, renderer);
            }
            return options;
        }

        internal static void AddPair(ref SkinningProtectionOptions protection, Transform[] bones, Transform upper, Transform lower, Renderer? renderer = null)
        {
            // Keep duplicate palette slots: the mesh may use any of them.
            for (var a = 0; a < bones.Length; a++)
                if (bones[a] == upper)
                    for (var b = 0; b < bones.Length; b++)
                        if (bones[b] == lower)
                        {
                            if (protection.AutomaticJointBonePairs.Length == protection.AutomaticJointBonePairs.Capacity)
                            {
                                Debug.LogWarning($"Meshia: '{(renderer != null ? renderer.name : "renderer")}' exceeded the {protection.AutomaticJointBonePairs.Capacity}-pair automatic joint protection limit; keeping the first {protection.AutomaticJointBonePairs.Capacity} pairs.", renderer);
                                return;
                            }
                            protection.AutomaticJointBonePairs.Add(new int2(a, b));
                        }
        }
    }
}
