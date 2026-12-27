// Importance-weight and strand-guard threshold design/defaults adapted for FA-QEM from
// touma-tw/Meshia.MeshSimplification (HairConstraints.cs, HairStrandJobs.cs) at commit
// 4e8e251a2e8845e9987eb6285eecf5a3606924e6 (4.2.7).
// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// Original MIT license and copyright notice retained in Licenses/TOUMA-MIT.txt.
#nullable enable
using System;
using Unity.Mathematics;

namespace MeshiaKai.MeshSimplification
{
    /// <summary>
    /// Immutable quantized per-vertex importance weights for FA-QEM hair-strand preservation
    /// (combining multi-view visibility and inverse strand width so hidden inner locks simplify
    /// before visible and thin outer strands) plus an optional strand-guard threshold.
    /// </summary>
    public sealed class PerVertexImportanceWeights : IEquatable<PerVertexImportanceWeights>
    {
        /// <summary>Quantization step used to stabilize replay cache keys against floating-point jitter.</summary>
        public const float QuantizationStep = 0.001f;

        /// <summary>Minimum positive quantized weight.</summary>
        public const float MinWeight = 0.001f;

        /// <summary>Maximum quantized weight.</summary>
        public const float MaxWeight = 65f;

        /// <summary>Default minimum weight at which a vertex receives strand-break deferral.</summary>
        public const float DefaultGuardThreshold = 0.25f;

        private const ushort MaxWeightBucket = 65000;
        // Distinct sentinel bucket strictly above MaxWeightBucket so finite thresholds > MaxWeight
        // neither clamp down to 65f (which would falsely guard 65f vertices) nor collide in cache keys.
        private const ushort AboveMaxGuardBucket = 65001;
        private const ushort UnitWeightBucket = 1000;

        private readonly ushort[] quantizedWeights;
        private readonly ushort quantizedGuardThreshold;
        private readonly int hash;

        internal int EstimatedBytes => quantizedWeights.Length * sizeof(ushort) + 48;

        /// <summary>Number of source vertices addressed by this table.</summary>
        public int Length => quantizedWeights.Length;

        /// <summary>Minimum importance weight at which a vertex receives strand-break protection. Zero disables the threshold.</summary>
        public float GuardThreshold => quantizedGuardThreshold * QuantizationStep;

        /// <summary>True when weights are populated.</summary>
        public bool IsEmpty => quantizedWeights.Length == 0;

        /// <summary>Gets the quantized positive importance weight for <paramref name="index"/>.</summary>
        public float this[int index] => quantizedWeights[index] * QuantizationStep;

        private PerVertexImportanceWeights(ushort[] quantizedWeights, ushort quantizedGuardThreshold)
        {
            this.quantizedWeights = quantizedWeights;
            this.quantizedGuardThreshold = quantizedGuardThreshold;
            unchecked
            {
                var h = 17;
                h = h * 31 + quantizedWeights.Length;
                h = h * 31 + quantizedGuardThreshold;
                for (var i = 0; i < quantizedWeights.Length; i++)
                    h = h * 31 + quantizedWeights[i];
                hash = h;
            }
        }

        /// <summary>
        /// Creates a quantized immutable importance weight table from per-vertex non-negative weights.
        /// Returns <see langword="null"/> when <paramref name="weights"/> is empty.
        /// </summary>
        public static PerVertexImportanceWeights? FromWeights(
            ReadOnlySpan<float> weights,
            float guardThreshold = DefaultGuardThreshold)
        {
            if (weights.IsEmpty) return null;
            if (!float.IsFinite(guardThreshold) || guardThreshold < 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(guardThreshold),
                    $"Strand guard threshold must be finite and non-negative (got {guardThreshold}).");
            }

            var quantized = new ushort[weights.Length];
            for (var i = 0; i < weights.Length; i++)
            {
                var w = weights[i];
                if (!float.IsFinite(w) || w < 0f)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(weights),
                        $"Per-vertex importance weight at index {i} must be finite and non-negative (got {w}).");
                }
                var clamped = math.clamp(w, MinWeight, MaxWeight);
                var bucket = (int)math.round((double)clamped / (double)QuantizationStep);
                quantized[i] = (ushort)math.clamp(bucket, 1, MaxWeightBucket);
            }

            ushort guardBucket;
            if (guardThreshold <= 0f)
            {
                guardBucket = 0;
            }
            else if (guardThreshold > MaxWeight)
            {
                guardBucket = AboveMaxGuardBucket;
            }
            else
            {
                guardBucket = (ushort)math.clamp((int)math.round((double)guardThreshold / (double)QuantizationStep), 1, MaxWeightBucket);
            }

            return new PerVertexImportanceWeights(quantized, guardBucket);
        }

        /// <summary>
        /// Creates a quantized immutable importance weight table from per-vertex non-negative weights.
        /// Returns <see langword="null"/> when <paramref name="weights"/> is empty.
        /// </summary>
        public static PerVertexImportanceWeights? FromWeights(
            float[] weights,
            float guardThreshold = DefaultGuardThreshold)
        {
            if (weights == null) throw new ArgumentNullException(nameof(weights));
            return FromWeights(weights.AsSpan(), guardThreshold);
        }

        internal void Validate(int vertexCount)
        {
            if (Length != vertexCount)
            {
                throw new ArgumentException(
                    $"Per-vertex importance weight count ({Length}) does not match the source mesh vertex count ({vertexCount}).",
                    nameof(PerVertexImportanceWeights));
            }
        }

        /// <inheritdoc/>
        public bool Equals(PerVertexImportanceWeights? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null ||
                hash != other.hash ||
                quantizedGuardThreshold != other.quantizedGuardThreshold ||
                quantizedWeights.Length != other.quantizedWeights.Length)
            {
                return false;
            }
            for (var i = 0; i < quantizedWeights.Length; i++)
            {
                if (quantizedWeights[i] != other.quantizedWeights[i]) return false;
            }
            return true;
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is PerVertexImportanceWeights other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => hash;
    }
}
