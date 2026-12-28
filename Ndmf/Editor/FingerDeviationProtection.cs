#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf.preview;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Automatically computes tight per-vertex normalized surface deviation caps for humanoid
    /// finger vertices inside larger meshes (such as full-body <c>SkinnedMeshRenderer</c>s).
    /// Because FA-QEM's global <c>MaxSurfaceDeviation</c> scales with the entire mesh's bounding
    /// diagonal (~1.4–1.7 m on a full body), a 0.001–0.002 body tolerance permits 1.5–3.4 mm of
    /// drift on slender fingers and single-bone fingertips. Clamping finger-weighted vertices to a
    /// finger-scale world tolerance preserves smooth shafts and rounded fingertips while letting
    /// the rest of the body simplify freely.
    /// </summary>
    internal static class FingerDeviationProtection
    {
        /// <summary>Fallback world-space finger deviation cap (0.25 mm) when bone lengths are unavailable.</summary>
        internal const float DefaultMaxDeviationMeters = 0.00025f;

        /// <summary>Ratio of median humanoid finger-bone segment length used for scale-adaptive capping (~0.25 mm for 20 mm segments).</summary>
        internal const float SegmentLengthDeviationRatio = 0.0125f;

        /// <summary>Lower world-space clamp (0.05 mm) for miniature/chibi avatars.</summary>
        internal const float MinDeviationMeters = 0.00005f;

        /// <summary>Upper world-space clamp (0.40 mm) for large avatars.</summary>
        internal const float MaxDeviationMeters = 0.00040f;

        /// <summary>World-space cap quantization step (0.01 mm) for replay-cache stability.</summary>
        private const float WorldCapQuantizationMeters = 0.00001f;

        /// <summary>Minimum combined humanoid finger bone weight required for a vertex to receive the finger deviation cap.</summary>
        internal const float MinFingerWeightThreshold = 0.20f;

        /// <summary>
        /// Minimum fraction of finger-dominant vertices for a non-body mesh without distal fingertips
        /// (e.g. fingerless gloves) to receive finger caps, matching <c>AvatarProtectionPreset</c>'s
        /// threshold separating real handwear from long-sleeve sweater/jacket cuffs.
        /// </summary>
        private const double DominantFingerRatioThreshold = 0.12d;

        private static bool IsDistalFingerBone(HumanBodyBones hb) => hb is
            HumanBodyBones.LeftThumbDistal or
            HumanBodyBones.LeftIndexDistal or
            HumanBodyBones.LeftMiddleDistal or
            HumanBodyBones.LeftRingDistal or
            HumanBodyBones.LeftLittleDistal or
            HumanBodyBones.RightThumbDistal or
            HumanBodyBones.RightIndexDistal or
            HumanBodyBones.RightMiddleDistal or
            HumanBodyBones.RightRingDistal or
            HumanBodyBones.RightLittleDistal;

        private static readonly (HumanBodyBones Parent, HumanBodyBones Child)[] FingerSegmentPairs =
        {
            (HumanBodyBones.LeftThumbProximal, HumanBodyBones.LeftThumbIntermediate),
            (HumanBodyBones.LeftThumbIntermediate, HumanBodyBones.LeftThumbDistal),
            (HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftIndexIntermediate),
            (HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal),
            (HumanBodyBones.LeftMiddleProximal, HumanBodyBones.LeftMiddleIntermediate),
            (HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal),
            (HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftRingIntermediate),
            (HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal),
            (HumanBodyBones.LeftLittleProximal, HumanBodyBones.LeftLittleIntermediate),
            (HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal),
            (HumanBodyBones.RightThumbProximal, HumanBodyBones.RightThumbIntermediate),
            (HumanBodyBones.RightThumbIntermediate, HumanBodyBones.RightThumbDistal),
            (HumanBodyBones.RightIndexProximal, HumanBodyBones.RightIndexIntermediate),
            (HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal),
            (HumanBodyBones.RightMiddleProximal, HumanBodyBones.RightMiddleIntermediate),
            (HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal),
            (HumanBodyBones.RightRingProximal, HumanBodyBones.RightRingIntermediate),
            (HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightRingDistal),
            (HumanBodyBones.RightLittleProximal, HumanBodyBones.RightLittleIntermediate),
            (HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal),
        };

        /// <summary>
        /// Returns true when resolved FA-QEM options allow automatic per-vertex finger deviation protection.
        /// Respects <c>AllowUnsafeGeometry</c> (<c>DisableProtections</c>), disabled skinning protection,
        /// hair-strand mode, and explicit <c>MaxSurfaceDeviation &lt;= 0</c>.
        /// </summary>
        internal static bool ShouldApply(in MeshSimplifierOptions options)
        {
            if (options.AllowUnsafeGeometry) return false;
            if (!options.SkinningProtection.Enabled) return false;
            var faQem = options.FaQem.Effective;
            if (faQem.PreserveHairStrands) return false;
            return faQem.MaxSurfaceDeviation > 0f;
        }

        /// <summary>
        /// Conservative eligibility check for unresolved serialized options (where policies such as
        /// <c>AutoDeforming</c>, <c>Auto</c>, or <c>On</c> have not yet populated <c>SkinningProtection.Enabled</c>),
        /// used for analysis dependency fingerprinting so preset entries never drop finger cache keys.
        /// </summary>
        internal static bool MayApply(in MeshSimplifierOptions options)
        {
            if (options.AllowUnsafeGeometry) return false;
            var skinning = options.SkinningProtection;
            var mayEnable = skinning.Policy switch
            {
                SkinningProtectionPolicy.Legacy => skinning.Enabled,
                SkinningProtectionPolicy.Off => false,
                SkinningProtectionPolicy.On => true,
                SkinningProtectionPolicy.Auto => true,
                SkinningProtectionPolicy.AutoDeforming => true,
                _ => false,
            };
            if (!mayEnable) return false;
            var faQem = options.FaQem.Effective;
            return !faQem.PreserveHairStrands && faQem.MaxSurfaceDeviation > 0f;
        }

        /// <summary>
        /// Computes quantized normalized per-vertex deviation caps for humanoid finger vertices on
        /// <paramref name="renderer"/> / <paramref name="sourceMesh"/>, or returns <see langword="null"/>
        /// when not applicable or when the mesh's global <c>MaxSurfaceDeviation</c> is already at least as tight.
        /// Works on both readable and non-Read/Write imported meshes.
        /// </summary>
        internal static PerVertexDeviationLimits? Calculate(
            GameObject? avatarRoot,
            Renderer? renderer,
            Mesh? sourceMesh,
            in MeshSimplifierOptions options,
            ComputeContext? context = null)
        {
            if (avatarRoot == null || renderer is not SkinnedMeshRenderer skinned || sourceMesh == null)
                return null;
            if (!ShouldApply(in options))
                return null;

            var vertexCount = sourceMesh.vertexCount;
            if (vertexCount == 0) return null;

            var animator = context != null
                ? context.GetComponent<Animator>(avatarRoot)
                : avatarRoot.GetComponent<Animator>();
            if (animator == null) return null;
            if (context != null)
            {
                context.Observe(animator);
                if (animator.avatar != null) context.Observe(animator.avatar);
            }
            if (!animator.isHuman) return null;

            var rawBones = skinned.bones;
            if (context != null)
            {
                context.Observe(skinned, r => r != null ? r.bones : Array.Empty<Transform>(), (a, b) => a.SequenceEqual(b));
            }
            if (rawBones == null || rawBones.Length == 0) return null;

            var humanoidByTransform = new Dictionary<Transform, HumanBodyBones>();
            var fingerBones = new HashSet<Transform>();
            for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var hb = (HumanBodyBones)i;
                var bone = animator.GetBoneTransform(hb);
                if (bone == null) continue;
                humanoidByTransform[bone] = hb;
                if (i >= (int)HumanBodyBones.LeftThumbProximal && i <= (int)HumanBodyBones.RightLittleDistal)
                    fingerBones.Add(bone);
            }
            if (fingerBones.Count == 0) return null;

#if ENABLE_MODULAR_AVATAR
            var mappedBones = AutomaticJointProtection.MapClothingBones(avatarRoot, rawBones, context);
#else
            var mappedBones = rawBones;
#endif
            var boneCount = mappedBones.Length;
            var humanMapping = new int[boneCount];
            var isFingerBone = new bool[boneCount];
            var isDistalFingerBone = new bool[boneCount];
            var matchedBoneCount = 0;
            for (var i = 0; i < boneCount; i++)
            {
                var mapped = mappedBones[i];
                if (mapped != null && humanoidByTransform.TryGetValue(mapped, out var hb))
                {
                    humanMapping[i] = (int)hb;
                    if (fingerBones.Contains(mapped))
                    {
                        isFingerBone[i] = true;
                        isDistalFingerBone[i] = IsDistalFingerBone(hb);
                        matchedBoneCount++;
                    }
                }
                else
                {
                    humanMapping[i] = (int)HumanBodyBones.LastBone;
                }
            }
            if (matchedBoneCount == 0) return null;

            if (context != null)
            {
                ObserveFingerScale(context, avatarRoot, skinned, animator, rawBones, isFingerBone);
            }

            var targetWorldMeters = ResolveFingerMaxDeviationMeters(animator);
            var activeLocalDiag = ComputeActiveLocalDiagonal(sourceMesh);
            if (!float.IsFinite(activeLocalDiag) || activeLocalDiag <= 1e-6f) return null;

            var globalCap = options.FaQem.Effective.MaxSurfaceDeviation;
            var fallbackScale = ComputeSpectralNorm3x3(skinned.localToWorldMatrix);
            var boneScales = ComputeBoneWorldScales(skinned, sourceMesh, rawBones, fallbackScale);

            using var bonesPerVertex = sourceMesh.GetBonesPerVertex();
            using var boneWeights = sourceMesh.GetAllBoneWeights();
            if (bonesPerVertex.Length != vertexCount) return null;

            var limits = new float[vertexCount];
            var anyConstrained = false;
            var domFingerVertices = 0;
            var domDistalVertices = 0;
            bool[]? usedBoneMask = context != null ? new bool[boneCount] : null;
            var offset = 0;
            for (var v = 0; v < vertexCount; v++)
            {
                var count = bonesPerVertex[v];
                if (offset + count > boneWeights.Length) return null;
                var fingerWeight = 0f;
                var totalWeight = 0f;
                var blendedScale = 0f;
                var dominantBone = -1;
                var dominantWeight = -1f;
                for (var k = 0; k < count; k++)
                {
                    var bw = boneWeights[offset + k];
                    if (bw.weight <= 0f || (uint)bw.boneIndex >= (uint)boneCount) continue;
                    totalWeight += bw.weight;
                    blendedScale += bw.weight * boneScales[bw.boneIndex];
                    if (isFingerBone[bw.boneIndex]) fingerWeight += bw.weight;
                    if (bw.weight > dominantWeight)
                    {
                        dominantWeight = bw.weight;
                        dominantBone = bw.boneIndex;
                    }
                }
                if (dominantBone >= 0 && isFingerBone[dominantBone])
                {
                    domFingerVertices++;
                    if (isDistalFingerBone[dominantBone]) domDistalVertices++;
                }
                if (fingerWeight >= MinFingerWeightThreshold)
                {
                    var vertexScale = totalWeight > 1e-6f ? blendedScale / totalWeight : fallbackScale;
                    if (!float.IsFinite(vertexScale) || vertexScale <= 1e-6f) vertexScale = fallbackScale;
                    var worldNormalizationScale = activeLocalDiag * vertexScale;
                    var normalizedCap = worldNormalizationScale > 1e-6f
                        ? targetWorldMeters / worldNormalizationScale
                        : float.PositiveInfinity;
                    if (float.IsFinite(normalizedCap) && normalizedCap > 0f && normalizedCap < globalCap)
                    {
                        limits[v] = normalizedCap;
                        anyConstrained = true;
                        if (usedBoneMask != null)
                        {
                            for (var k = 0; k < count; k++)
                            {
                                var bw = boneWeights[offset + k];
                                if (bw.weight > 0f && (uint)bw.boneIndex < (uint)boneCount)
                                    usedBoneMask[bw.boneIndex] = true;
                            }
                        }
                    }
                    else
                    {
                        limits[v] = float.PositiveInfinity;
                    }
                }
                else
                {
                    limits[v] = float.PositiveInfinity;
                }
                offset += count;
            }

            if (context != null && usedBoneMask != null)
            {
                ObserveExtraBones(context, rawBones, usedBoneMask, isFingerBone);
            }

            if (!anyConstrained) return null;

            // Skip long-sleeve sweaters/jackets whose cuffs briefly brush proximal/thumb bones
            // (< 12% finger-dominant, no distal fingertips, and not an anatomical body mesh).
            var hasDedicatedFingers = domDistalVertices > 0 ||
                (double)domFingerVertices / vertexCount >= DominantFingerRatioThreshold ||
                HumanoidSkinningCoverage.Evaluate(humanMapping, bonesPerVertex, boneWeights).IsAnatomicalBody;
            if (!hasDedicatedFingers) return null;

            return PerVertexDeviationLimits.FromNormalizedLimits(limits);
        }

        /// <summary>
        /// Computes an avatar-wide dependency signature for automatic finger deviation protection
        /// (humanoid avatar identity, quantized segment lengths, root/finger scale, and MA MergeArmature state).
        /// </summary>
        internal static string ComputeAvatarDependencySignature(GameObject? avatarRoot)
        {
            if (avatarRoot == null) return "none";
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

            var rootScale = avatarRoot.transform.lossyScale;
            AddInt(Mathf.RoundToInt(rootScale.x * 10000f));
            AddInt(Mathf.RoundToInt(rootScale.y * 10000f));
            AddInt(Mathf.RoundToInt(rootScale.z * 10000f));

            var animator = avatarRoot.GetComponent<Animator>();
            var isHuman = animator != null && animator.isHuman;
            AddInt(isHuman ? 1 : 0);
            AddInt(animator != null && animator.avatar != null ? animator.avatar.GetInstanceID() : 0);
            if (isHuman && animator != null)
            {
                AddInt(Mathf.RoundToInt(ResolveFingerMaxDeviationMeters(animator) / WorldCapQuantizationMeters));
                for (var i = (int)HumanBodyBones.LeftThumbProximal; i <= (int)HumanBodyBones.RightLittleDistal; i++)
                {
                    var bone = animator.GetBoneTransform((HumanBodyBones)i);
                    AddInt(bone != null ? bone.GetInstanceID() : 0);
                }
                for (var i = 0; i < FingerSegmentPairs.Length; i++)
                {
                    var (parentBone, childBone) = FingerSegmentPairs[i];
                    var parent = animator.GetBoneTransform(parentBone);
                    var child = animator.GetBoneTransform(childBone);
                    if (parent == null || child == null) { AddInt(0); continue; }
                    var dist = ComputeSegmentLengthMeters(parent, child);
                    AddInt(double.IsFinite(dist) ? (int)Math.Round(dist * 100000d) : -1);
                }
            }
#if ENABLE_MODULAR_AVATAR
            AddString(AutomaticJointProtection.ComputeMergeArmatureSignature(avatarRoot));
#endif
            return $"{h1:x16}{h2:x16}";
        }

        /// <summary>
        /// Computes a per-renderer dependency signature covering bone identities and exact
        /// bindpose-relative skinning spectral norms so analysis caches invalidate whenever bone
        /// bindings, shear, or hierarchy scales cross any deviation quantization boundary.
        /// </summary>
        internal static string ComputeRendererDependencySignature(Renderer? renderer)
        {
            if (renderer is not SkinnedMeshRenderer skinned) return "none";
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
            var fallbackScale = ComputeSpectralNorm3x3(skinned.localToWorldMatrix);
            AddInt(BitConverter.SingleToInt32Bits(fallbackScale));
            var mesh = skinned.sharedMesh;
            var bindposes = mesh != null && mesh.bindposeCount > 0 ? mesh.bindposes : null;
            var bones = skinned.bones;
            AddInt(bones != null ? bones.Length : -1);
            if (bones != null)
            {
                for (var i = 0; i < bones.Length; i++)
                {
                    var bone = bones[i];
                    if (bone == null) { AddInt(0); continue; }
                    AddInt(bone.GetInstanceID());
                    var scale = bindposes != null && i < bindposes.Length
                        ? ComputeSpectralNorm3x3(bone.localToWorldMatrix * bindposes[i])
                        : ComputeSpectralNorm3x3(bone.localToWorldMatrix);
                    AddInt(BitConverter.SingleToInt32Bits(scale));
                }
            }
            if (mesh != null)
            {
                var rev = SourceMeshRevision.Capture(mesh);
                AddInt(rev.InstanceId);
                AddInt(rev.DirtyCount);
                AddInt(rev.VertexCount);
                AddInt(rev.TriangleCount);
                AddInt(rev.SubMeshCount);
                AddInt(rev.BlendShapeCount);
                AddInt(rev.BoundsHash);
            }
            return $"{h1:x16}{h2:x16}";
        }

        internal static float ResolveFingerMaxDeviationMeters(Animator animator)
        {
            var lengths = new List<double>(FingerSegmentPairs.Length);
            for (var i = 0; i < FingerSegmentPairs.Length; i++)
            {
                var (parentBone, childBone) = FingerSegmentPairs[i];
                var parent = animator.GetBoneTransform(parentBone);
                var child = animator.GetBoneTransform(childBone);
                if (parent == null || child == null) continue;
                var dist = ComputeSegmentLengthMeters(parent, child);
                if (double.IsFinite(dist) && dist > 1e-4d)
                {
                    lengths.Add(dist);
                }
            }

            double rawMeters;
            if (lengths.Count == 0)
            {
                rawMeters = DefaultMaxDeviationMeters;
            }
            else
            {
                lengths.Sort();
                var mid = lengths.Count / 2;
                var median = (lengths.Count & 1) == 1
                    ? lengths[mid]
                    : 0.5d * (lengths[mid - 1] + lengths[mid]);
                rawMeters = Math.Clamp(median * (double)SegmentLengthDeviationRatio, MinDeviationMeters, MaxDeviationMeters);
            }

            // Quantize to 0.01 mm in double precision (with tiny epsilon against float32 boundary jitter)
            // so world translation or floating-point noise never churns replay caches.
            var quantized = Math.Floor((rawMeters + 1e-11d) / WorldCapQuantizationMeters) * WorldCapQuantizationMeters;
            return (float)Math.Max(MinDeviationMeters, quantized);
        }

        /// <summary>
        /// Computes the world-space distance between <paramref name="parent"/> and <paramref name="child"/>
        /// without subtracting absolute world positions, avoiding float32 translation-dependent cancellation.
        /// </summary>
        private static double ComputeSegmentLengthMeters(Transform parent, Transform child)
        {
            if (child.parent == parent)
            {
                var vec = parent.TransformVector(child.localPosition);
                return Math.Sqrt((double)vec.x * vec.x + (double)vec.y * vec.y + (double)vec.z * vec.z);
            }

            // Find lowest common ancestor (if any) and compute displacement in ancestor-local space.
            var parentAncestors = new HashSet<Transform>();
            for (var t = parent; t != null; t = t.parent) parentAncestors.Add(t);
            Transform? lca = null;
            for (var t = child; t != null; t = t.parent)
            {
                if (parentAncestors.Contains(t)) { lca = t; break; }
            }
            if (lca != null)
            {
                var pInLca = ComputePositionRelativeToAncestor(parent, lca);
                var cInLca = ComputePositionRelativeToAncestor(child, lca);
                var worldDelta = lca.TransformVector(new Vector3(
                    (float)(cInLca.x - pInLca.x),
                    (float)(cInLca.y - pInLca.y),
                    (float)(cInLca.z - pInLca.z)));
                return Math.Sqrt((double)worldDelta.x * worldDelta.x + (double)worldDelta.y * worldDelta.y + (double)worldDelta.z * worldDelta.z);
            }

            var fallback = child.position - parent.position;
            return Math.Sqrt((double)fallback.x * fallback.x + (double)fallback.y * fallback.y + (double)fallback.z * fallback.z);
        }

        private static (double x, double y, double z) ComputePositionRelativeToAncestor(Transform node, Transform ancestor)
        {
            // Walk up from node to ancestor applying each node's local TRS to the accumulated point (0,0,0).
            var px = 0d; var py = 0d; var pz = 0d;
            for (var cur = node; cur != null && cur != ancestor; cur = cur.parent)
            {
                var s = cur.localScale;
                var sx = px * s.x; var sy = py * s.y; var sz = pz * s.z;
                var q = cur.localRotation;
                var rotated = q * new Vector3((float)sx, (float)sy, (float)sz);
                var lp = cur.localPosition;
                px = (double)rotated.x + lp.x;
                py = (double)rotated.y + lp.y;
                pz = (double)rotated.z + lp.z;
            }
            return (px, py, pz);
        }

        private static void ObserveFingerScale(
            ComputeContext context,
            GameObject avatarRoot,
            SkinnedMeshRenderer skinned,
            Animator animator,
            Transform[] rawBones,
            bool[] isFingerBone)
        {
            var observed = new HashSet<Transform>();
            void ObserveChain(Transform? t)
            {
                for (var cur = t; cur != null && observed.Add(cur); cur = cur.parent)
                {
                    context.Observe(cur, x => QuantizeVector(x.localScale));
                }
            }

            ObserveChain(avatarRoot.transform);
            ObserveChain(skinned.transform);
            for (var i = 0; i < rawBones.Length; i++)
            {
                if (isFingerBone[i] && rawBones[i] != null)
                {
                    ObserveChain(rawBones[i]);
                }
            }
            for (var i = 0; i < FingerSegmentPairs.Length; i++)
            {
                var (parentBone, childBone) = FingerSegmentPairs[i];
                var parent = animator.GetBoneTransform(parentBone);
                var child = animator.GetBoneTransform(childBone);
                if (parent != null && child != null)
                {
                    ObserveChain(parent);
                    context.Observe(child, c => QuantizeVector(c.localPosition));
                }
            }
        }

        private static void ObserveExtraBones(
            ComputeContext context,
            Transform[] rawBones,
            bool[] usedBoneMask,
            bool[] alreadyObservedMask)
        {
            var observed = new HashSet<Transform>();
            for (var i = 0; i < rawBones.Length && i < usedBoneMask.Length; i++)
            {
                if (!usedBoneMask[i] || (i < alreadyObservedMask.Length && alreadyObservedMask[i])) continue;
                for (var cur = rawBones[i]; cur != null && observed.Add(cur); cur = cur.parent)
                    context.Observe(cur, x => QuantizeVector(x.localScale));
            }
        }

        private static (int, int, int) QuantizeVector(Vector3 v)
            => (Mathf.RoundToInt(v.x * 10000f), Mathf.RoundToInt(v.y * 10000f), Mathf.RoundToInt(v.z * 10000f));

        private static float ComputeActiveLocalDiagonal(Mesh sourceMesh)
        {
            var vertices = MeshDataHelpers.ReadVerticesEditor(sourceMesh);
            if (vertices.Length == 0) return 0f;

            var triangles = MeshDataHelpers.ReadAllTrianglesEditor(sourceMesh);
            var min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            var any = false;

            if (triangles.Length >= 3)
            {
                for (var i = 0; i < triangles.Length; i++)
                {
                    var vi = triangles[i];
                    if ((uint)vi >= (uint)vertices.Length) continue;
                    var p = vertices[vi];
                    if (!IsFinite(p)) continue;
                    any = true;
                    if (p.x < min.x) min.x = p.x;
                    if (p.y < min.y) min.y = p.y;
                    if (p.z < min.z) min.z = p.z;
                    if (p.x > max.x) max.x = p.x;
                    if (p.y > max.y) max.y = p.y;
                    if (p.z > max.z) max.z = p.z;
                }
            }

            if (!any)
            {
                for (var i = 0; i < vertices.Length; i++)
                {
                    var p = vertices[i];
                    if (!IsFinite(p)) continue;
                    any = true;
                    if (p.x < min.x) min.x = p.x;
                    if (p.y < min.y) min.y = p.y;
                    if (p.z < min.z) min.z = p.z;
                    if (p.x > max.x) max.x = p.x;
                    if (p.y > max.y) max.y = p.y;
                    if (p.z > max.z) max.z = p.z;
                }
            }

            return any ? Vector3.Distance(min, max) : 0f;
        }

        private static float[] ComputeBoneWorldScales(
            SkinnedMeshRenderer skinned,
            Mesh sourceMesh,
            Transform[] rawBones,
            float fallbackScale)
        {
            var scales = new float[rawBones.Length];
            for (var i = 0; i < scales.Length; i++) scales[i] = fallbackScale;
            if (sourceMesh.bindposeCount > 0)
            {
                var bindposes = sourceMesh.bindposes;
                var limit = Math.Min(rawBones.Length, bindposes.Length);
                for (var i = 0; i < limit; i++)
                {
                    var bone = rawBones[i];
                    if (bone == null) continue;
                    var scale = ComputeSpectralNorm3x3(bone.localToWorldMatrix * bindposes[i]);
                    if (float.IsFinite(scale) && scale > 1e-6f) scales[i] = scale;
                }
            }
            return scales;
        }

        /// <summary>
        /// Computes the largest singular value (spectral norm) of the upper-left 3x3 linear part of
        /// <paramref name="m"/> via closed-form symmetric 3x3 eigenvalues of <c>M^T M</c>.
        /// Exact for rotations (1.0), non-uniform scales, and sheared hierarchies.
        /// </summary>
        private static float ComputeSpectralNorm3x3(in Matrix4x4 m)
        {
            double a00 = m.m00, a01 = m.m01, a02 = m.m02;
            double a10 = m.m10, a11 = m.m11, a12 = m.m12;
            double a20 = m.m20, a21 = m.m21, a22 = m.m22;

            // Symmetric positive semi-definite G = M^T M.
            var g00 = a00 * a00 + a10 * a10 + a20 * a20;
            var g11 = a01 * a01 + a11 * a11 + a21 * a21;
            var g22 = a02 * a02 + a12 * a12 + a22 * a22;
            var g01 = a00 * a01 + a10 * a11 + a20 * a21;
            var g02 = a00 * a02 + a10 * a12 + a20 * a22;
            var g12 = a01 * a02 + a11 * a12 + a21 * a22;

            var p1 = g01 * g01 + g02 * g02 + g12 * g12;
            double maxEig;
            if (p1 <= 1e-24d)
            {
                maxEig = Math.Max(g00, Math.Max(g11, g22));
            }
            else
            {
                var q = (g00 + g11 + g22) / 3d;
                var b00 = g00 - q;
                var b11 = g11 - q;
                var b22 = g22 - q;
                var p2 = b00 * b00 + b11 * b11 + b22 * b22 + 2d * p1;
                var p = Math.Sqrt(p2 / 6d);
                if (!(p > 1e-24d))
                {
                    maxEig = Math.Max(g00, Math.Max(g11, g22));
                }
                else
                {
                    var invP = 1d / p;
                    var c00 = b00 * invP; var c11 = b11 * invP; var c22 = b22 * invP;
                    var c01 = g01 * invP; var c02 = g02 * invP; var c12 = g12 * invP;
                    var det = c00 * (c11 * c22 - c12 * c12)
                            - c01 * (c01 * c22 - c12 * c02)
                            + c02 * (c01 * c12 - c11 * c02);
                    var r = Math.Clamp(det * 0.5d, -1d, 1d);
                    var phi = Math.Acos(r) / 3d;
                    maxEig = q + 2d * p * Math.Cos(phi);
                }
            }

            if (!double.IsFinite(maxEig) || !(maxEig > 1e-12d)) return 1f;
            var sigma = (float)Math.Sqrt(maxEig);
            return float.IsFinite(sigma) && sigma > 1e-6f ? sigma : 1f;
        }

        private static bool IsFinite(Vector3 v)
            => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    }
}
