#nullable enable
using System;
using Unity.Mathematics;
using UnityEngine;

namespace MeshiaKai.MeshSimplification
{
    /// <summary>
    /// Immutable set of sampled pose skinning matrices (<c>bonePoseTransform * bindpose</c>, in avatar-local space)
    /// used by FA-QEM to evaluate geometric quadric error in bent joint poses alongside rest pose.
    /// </summary>
    public sealed class SampledPoseData : IEquatable<SampledPoseData>
    {
        /// <summary>Maximum number of sampled poses evaluated simultaneously.</summary>
        public const int MaxPoseCount = 4;

        /// <summary>Quantization step used when hashing pose matrices so tiny floating-point noise does not churn replay caches.</summary>
        private const float MatrixHashQuantization = 1e-4f;

        private readonly float4x4[] skinMatrices;
        private readonly int hash;

        /// <summary>Number of sampled poses.</summary>
        public int PoseCount { get; }

        /// <summary>Number of bone slots per pose.</summary>
        public int BoneCount { get; }

        /// <summary>True when no poses or bones are present.</summary>
        public bool IsEmpty => PoseCount == 0 || BoneCount == 0;

        /// <summary>Total number of stored matrices (<see cref="PoseCount"/> * <see cref="BoneCount"/>).</summary>
        public int MatrixCount => skinMatrices.Length;

        internal int EstimatedBytes => skinMatrices.Length * 64 + 48;

        /// <summary>Gets the skinning matrix for <paramref name="poseIndex"/> and <paramref name="boneIndex"/>.</summary>
        public float4x4 GetMatrix(int poseIndex, int boneIndex)
            => skinMatrices[poseIndex * BoneCount + boneIndex];

        internal ReadOnlySpan<float4x4> AsSpan() => skinMatrices;

        /// <summary>
        /// Creates an immutable pose table from per-pose arrays of <see cref="Matrix4x4"/> skinning matrices
        /// (each entry representing <c>bonePoseLocalToAvatar * bindpose[boneIndex]</c>).
        /// </summary>
        public SampledPoseData(Matrix4x4[][] poses)
        {
            if (poses == null) throw new ArgumentNullException(nameof(poses));
            if (poses.Length == 0)
            {
                PoseCount = 0;
                BoneCount = 0;
                skinMatrices = Array.Empty<float4x4>();
                hash = 0;
                return;
            }
            if (poses.Length > MaxPoseCount)
                throw new ArgumentOutOfRangeException(nameof(poses), $"At most {MaxPoseCount} sampled poses are supported.");

            var boneCount = poses[0]?.Length ?? 0;
            if (boneCount <= 0)
                throw new ArgumentException("Each sampled pose must contain at least one bone matrix.", nameof(poses));

            PoseCount = poses.Length;
            BoneCount = boneCount;
            skinMatrices = new float4x4[PoseCount * BoneCount];
            for (var p = 0; p < PoseCount; p++)
            {
                var pose = poses[p];
                if (pose == null || pose.Length != boneCount)
                    throw new ArgumentException("All sampled poses must have the same bone matrix count.", nameof(poses));
                var rowOffset = p * boneCount;
                for (var b = 0; b < boneCount; b++)
                {
                    var m = pose[b];
                    var f = new float4x4(
                        new float4(m.m00, m.m10, m.m20, m.m30),
                        new float4(m.m01, m.m11, m.m21, m.m31),
                        new float4(m.m02, m.m12, m.m22, m.m32),
                        new float4(m.m03, m.m13, m.m23, m.m33));
                    if (!IsFinite(f))
                        throw new ArgumentOutOfRangeException(nameof(poses), $"Pose {p} bone {b} contains non-finite matrix values.");
                    skinMatrices[rowOffset + b] = QuantizeMatrix(f);
                }
            }
            hash = ComputeHash(PoseCount, BoneCount, skinMatrices);
        }

        private SampledPoseData(int poseCount, int boneCount, float4x4[] quantizedMatrices)
        {
            PoseCount = poseCount;
            BoneCount = boneCount;
            skinMatrices = quantizedMatrices;
            hash = ComputeHash(poseCount, boneCount, quantizedMatrices);
        }

        /// <summary>Creates a pose table from a single bent pose, or <see langword="null"/> if empty.</summary>
        public static SampledPoseData? FromSinglePose(Matrix4x4[]? poseMatrices)
            => poseMatrices == null || poseMatrices.Length == 0 ? null : new SampledPoseData(new[] { poseMatrices });

        internal static SampledPoseData? FromQuantizedFlat(int poseCount, int boneCount, float4x4[] matrices)
        {
            if (poseCount <= 0 || boneCount <= 0 || matrices.Length != poseCount * boneCount) return null;
            for (var i = 0; i < matrices.Length; i++)
            {
                if (!IsFinite(matrices[i])) return null;
                matrices[i] = QuantizeMatrix(matrices[i]);
            }
            return new SampledPoseData(poseCount, boneCount, matrices);
        }

        private static bool IsFinite(in float4x4 m)
            => math.all(math.isfinite(m.c0)) && math.all(math.isfinite(m.c1)) &&
               math.all(math.isfinite(m.c2)) && math.all(math.isfinite(m.c3));

        private static float4x4 QuantizeMatrix(in float4x4 m)
        {
            static float4 Q(float4 v) => math.round(v / MatrixHashQuantization) * MatrixHashQuantization;
            return new float4x4(Q(m.c0), Q(m.c1), Q(m.c2), Q(m.c3));
        }

        private static int ComputeHash(int poseCount, int boneCount, float4x4[] matrices)
        {
            unchecked
            {
                var h = 17;
                h = h * 31 + poseCount;
                h = h * 31 + boneCount;
                for (var i = 0; i < matrices.Length; i++)
                {
                    var m = matrices[i];
                    h = h * 31 + (int)math.hash(m.c0);
                    h = h * 31 + (int)math.hash(m.c1);
                    h = h * 31 + (int)math.hash(m.c2);
                    h = h * 31 + (int)math.hash(m.c3);
                }
                return h;
            }
        }

        internal void Validate(Mesh mesh)
        {
            if (IsEmpty) return;
            var bindposeCount = mesh.bindposeCount;
            if (bindposeCount > 0 && BoneCount < bindposeCount)
            {
                throw new ArgumentException(
                    $"SampledPoseData bone count ({BoneCount}) is smaller than mesh bindpose count ({bindposeCount}).",
                    nameof(SampledPoseData));
            }
        }

        /// <inheritdoc/>
        public bool Equals(SampledPoseData? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null ||
                hash != other.hash ||
                PoseCount != other.PoseCount ||
                BoneCount != other.BoneCount ||
                skinMatrices.Length != other.skinMatrices.Length)
            {
                return false;
            }
            for (var i = 0; i < skinMatrices.Length; i++)
            {
                var a = skinMatrices[i];
                var b = other.skinMatrices[i];
                if (!math.all(a.c0 == b.c0) || !math.all(a.c1 == b.c1) ||
                    !math.all(a.c2 == b.c2) || !math.all(a.c3 == b.c3))
                    return false;
            }
            return true;
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is SampledPoseData other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => hash;
    }
}
