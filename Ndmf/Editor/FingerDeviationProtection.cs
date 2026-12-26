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
        /// Returns true when FA-QEM options allow automatic per-vertex finger deviation protection.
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

            var boneWorldScale = ComputeFingerWorldScale(skinned, sourceMesh, rawBones, isFingerBone);
            var worldNormalizationScale = activeLocalDiag * boneWorldScale;
            if (!float.IsFinite(worldNormalizationScale) || worldNormalizationScale <= 1e-6f) return null;

            var normalizedCap = targetWorldMeters / worldNormalizationScale;
            var globalCap = options.FaQem.Effective.MaxSurfaceDeviation;
            if (!float.IsFinite(normalizedCap) || normalizedCap <= 0f || normalizedCap >= globalCap)
                return null;

            using var bonesPerVertex = sourceMesh.GetBonesPerVertex();
            using var boneWeights = sourceMesh.GetAllBoneWeights();
            if (bonesPerVertex.Length != vertexCount) return null;

            var limits = new float[vertexCount];
            var anyConstrained = false;
            var domFingerVertices = 0;
            var domDistalVertices = 0;
            var offset = 0;
            for (var v = 0; v < vertexCount; v++)
            {
                var count = bonesPerVertex[v];
                if (offset + count > boneWeights.Length) return null;
                var fingerWeight = 0f;
                var dominantBone = -1;
                var dominantWeight = -1f;
                for (var k = 0; k < count; k++)
                {
                    var bw = boneWeights[offset + k];
                    if (bw.weight <= 0f || (uint)bw.boneIndex >= (uint)boneCount) continue;
                    if (isFingerBone[bw.boneIndex]) fingerWeight += bw.weight;
                    if (bw.weight > dominantWeight)
                    {
                        dominantWeight = bw.weight;
                        dominantBone = bw.boneIndex;
                    }
                }
                offset += count;
                if (dominantBone >= 0 && isFingerBone[dominantBone])
                {
                    domFingerVertices++;
                    if (isDistalFingerBone[dominantBone]) domDistalVertices++;
                }
                if (fingerWeight >= MinFingerWeightThreshold)
                {
                    limits[v] = normalizedCap;
                    anyConstrained = true;
                }
                else
                {
                    limits[v] = float.PositiveInfinity;
                }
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

        internal static float ResolveFingerMaxDeviationMeters(Animator animator)
        {
            var lengths = new List<float>(FingerSegmentPairs.Length);
            for (var i = 0; i < FingerSegmentPairs.Length; i++)
            {
                var (parentBone, childBone) = FingerSegmentPairs[i];
                var parent = animator.GetBoneTransform(parentBone);
                var child = animator.GetBoneTransform(childBone);
                if (parent == null || child == null) continue;
                // Using parent.position -> child.position is rotation- and translation-invariant
                // (it depends only on bone segment length and hierarchy scale, never finger bend angles).
                var dist = Vector3.Distance(parent.position, child.position);
                if (float.IsFinite(dist) && dist > 1e-4f)
                {
                    lengths.Add(dist);
                }
            }

            float rawMeters;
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
                    : 0.5f * (lengths[mid - 1] + lengths[mid]);
                rawMeters = Mathf.Clamp(median * SegmentLengthDeviationRatio, MinDeviationMeters, MaxDeviationMeters);
            }

            // Quantize to 0.01 mm so tiny floating-point jitter in world transforms never churns replay caches.
            var quantized = MathF.Floor(rawMeters / WorldCapQuantizationMeters) * WorldCapQuantizationMeters;
            return MathF.Max(MinDeviationMeters, quantized);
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

        private static float ComputeFingerWorldScale(
            SkinnedMeshRenderer skinned,
            Mesh sourceMesh,
            Transform[] rawBones,
            bool[] isFingerBone)
        {
            var maxScale = 0f;
            if (sourceMesh.bindposeCount > 0)
            {
                var bindposes = sourceMesh.bindposes;
                var limit = Math.Min(rawBones.Length, bindposes.Length);
                for (var i = 0; i < limit; i++)
                {
                    if (!isFingerBone[i]) continue;
                    var bone = rawBones[i];
                    if (bone == null) continue;
                    var scale = MaxColumnScale(bone.localToWorldMatrix * bindposes[i]);
                    if (scale > maxScale) maxScale = scale;
                }
            }
            if (maxScale <= 1e-6f)
            {
                maxScale = MaxColumnScale(skinned.localToWorldMatrix);
            }
            return maxScale;
        }

        private static float MaxColumnScale(in Matrix4x4 m)
        {
            var sx = new Vector3(m.m00, m.m10, m.m20).magnitude;
            var sy = new Vector3(m.m01, m.m11, m.m21).magnitude;
            var sz = new Vector3(m.m02, m.m12, m.m22).magnitude;
            var max = MathF.Max(sx, MathF.Max(sy, sz));
            return float.IsFinite(max) && max > 1e-6f ? max : 1f;
        }

        private static bool IsFinite(Vector3 v)
            => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    }
}
