#nullable enable
using System;
using Unity.Mathematics;
using UnityEngine;

namespace MeshiaKai.MeshSimplification
{
    /// <summary>
    /// Immutable quantized per-vertex maximum surface deviation limits in normalized mesh coordinates
    /// (fraction of source mesh bounds diagonal). Used by FA-QEM's <c>FaQemSurfaceEnvelope</c> to
    /// prevent tightly layered avatar garments from poking through each other.
    /// </summary>
    public sealed class PerVertexDeviationLimits : IEquatable<PerVertexDeviationLimits>
    {
        /// <summary>Normalized quantization step used to stabilize replay cache keys against floating-point jitter.</summary>
        public const float QuantizationStep = 1e-5f;

        /// <summary>Normalized limits above this value are treated as unconstrained.</summary>
        public const float MaxNormalizedLimit = 0.5f;

        /// <summary>Maximum non-zero quantized bucket for limits at or below <see cref="MaxNormalizedLimit"/>.</summary>
        private const ushort MaxLimitBucket = 50000;

        /// <summary>Reserved bucket representing a strict zero cap for positive sub-step requests below <see cref="QuantizationStep"/>.</summary>
        private const ushort StrictZeroBucket = ushort.MaxValue;

        private readonly ushort[] quantizedLimits;
        private readonly int hash;

        internal int EstimatedBytes => quantizedLimits.Length * sizeof(ushort) + 48;

        /// <summary>Number of source vertices addressed by this table.</summary>
        public int Length => quantizedLimits.Length;

        /// <summary>Number of source vertices that have a finite deviation cap.</summary>
        public int ConstrainedCount { get; }

        /// <summary>True when at least one vertex has a finite deviation cap.</summary>
        public bool HasAnyLimit => ConstrainedCount > 0;

        /// <summary>
        /// Gets the quantized maximum normalized surface deviation for <paramref name="index"/>,
        /// or <see cref="float.PositiveInfinity"/> when unconstrained.
        /// </summary>
        public float this[int index]
        {
            get
            {
                var q = quantizedLimits[index];
                if (q == 0) return float.PositiveInfinity;
                if (q == StrictZeroBucket) return 0f;
                return q * QuantizationStep;
            }
        }

        private PerVertexDeviationLimits(ushort[] quantizedLimits, int constrainedCount)
        {
            this.quantizedLimits = quantizedLimits;
            ConstrainedCount = constrainedCount;
            unchecked
            {
                var h = 17;
                h = h * 31 + quantizedLimits.Length;
                h = h * 31 + constrainedCount;
                for (var i = 0; i < quantizedLimits.Length; i++)
                    h = h * 31 + quantizedLimits[i];
                hash = h;
            }
        }

        /// <summary>
        /// Creates a quantized immutable limit table from normalized per-vertex limits.
        /// Pass <see cref="float.PositiveInfinity"/> for unconstrained vertices.
        /// Returns <see langword="null"/> when no vertex has a finite limit at or below <see cref="MaxNormalizedLimit"/>.
        /// </summary>
        public static PerVertexDeviationLimits? FromNormalizedLimits(ReadOnlySpan<float> normalizedLimits)
        {
            if (normalizedLimits.IsEmpty) return null;
            var quantized = new ushort[normalizedLimits.Length];
            var constrainedCount = 0;
            for (var i = 0; i < normalizedLimits.Length; i++)
            {
                var limit = normalizedLimits[i];
                if (float.IsPositiveInfinity(limit))
                {
                    quantized[i] = 0;
                    continue;
                }
                if (!float.IsFinite(limit) || limit <= 0f)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(normalizedLimits),
                        $"Per-vertex deviation limit at index {i} must be positive or +Infinity (got {limit}).");
                }
                if (limit > MaxNormalizedLimit)
                {
                    quantized[i] = 0;
                    continue;
                }
                // Quantize conservatively with floor in double precision, then verify against the
                // exact float32 decoded product so the effective cap never exceeds the requested limit
                // even at float32 ULP boundaries. Positive sub-step limits (< QuantizationStep) map to
                // StrictZeroBucket (0f) rather than loosening up to 1e-5.
                var bucket = (int)math.floor((double)limit / (double)QuantizationStep);
                if (bucket > MaxLimitBucket) bucket = MaxLimitBucket;
                while (bucket > 0 && bucket * QuantizationStep > limit)
                {
                    bucket--;
                }
                quantized[i] = bucket <= 0
                    ? StrictZeroBucket
                    : (ushort)bucket;
                constrainedCount++;
            }
            return constrainedCount == 0 ? null : new PerVertexDeviationLimits(quantized, constrainedCount);
        }

        /// <summary>
        /// Creates a quantized immutable limit table from normalized per-vertex limits.
        /// Returns <see langword="null"/> when no vertex is constrained.
        /// </summary>
        public static PerVertexDeviationLimits? FromNormalizedLimits(float[] normalizedLimits)
        {
            if (normalizedLimits == null) throw new ArgumentNullException(nameof(normalizedLimits));
            return FromNormalizedLimits(normalizedLimits.AsSpan());
        }

        /// <summary>
        /// Combines two per-vertex deviation tables by taking the stricter (minimum) cap at every vertex.
        /// Returns <see langword="null"/> when neither table constrains any vertex.
        /// </summary>
        public static PerVertexDeviationLimits? CombineMin(PerVertexDeviationLimits? first, PerVertexDeviationLimits? second)
        {
            if (first == null || !first.HasAnyLimit) return second != null && second.HasAnyLimit ? second : null;
            if (second == null || !second.HasAnyLimit) return first;
            if (first.Length != second.Length)
            {
                throw new ArgumentException(
                    $"Cannot combine per-vertex deviation limits of different lengths ({first.Length} vs {second.Length}).");
            }

            var length = first.Length;
            var merged = new ushort[length];
            var constrainedCount = 0;
            var sameAsFirst = true;
            var sameAsSecond = true;
            for (var i = 0; i < length; i++)
            {
                var qa = first.quantizedLimits[i];
                var qb = second.quantizedLimits[i];
                ushort q;
                if (qa == 0) q = qb;
                else if (qb == 0) q = qa;
                else if (qa == StrictZeroBucket || qb == StrictZeroBucket) q = StrictZeroBucket;
                else q = qa <= qb ? qa : qb;
                merged[i] = q;
                if (q != 0) constrainedCount++;
                if (q != qa) sameAsFirst = false;
                if (q != qb) sameAsSecond = false;
            }

            if (constrainedCount == 0) return null;
            if (sameAsFirst) return first;
            if (sameAsSecond) return second;
            return new PerVertexDeviationLimits(merged, constrainedCount);
        }

        internal void Validate(int vertexCount)
        {
            if (Length != vertexCount)
            {
                throw new ArgumentException(
                    $"Per-vertex deviation limit count ({Length}) does not match the source mesh vertex count ({vertexCount}).",
                    nameof(PerVertexDeviationLimits));
            }
        }

        /// <inheritdoc/>
        public bool Equals(PerVertexDeviationLimits? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null ||
                hash != other.hash ||
                ConstrainedCount != other.ConstrainedCount ||
                quantizedLimits.Length != other.quantizedLimits.Length)
            {
                return false;
            }
            for (var i = 0; i < quantizedLimits.Length; i++)
            {
                if (quantizedLimits[i] != other.quantizedLimits[i]) return false;
            }
            return true;
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is PerVertexDeviationLimits other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => hash;
    }
}
