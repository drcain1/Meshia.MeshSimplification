#nullable enable
using System;
using UnityEngine;

namespace MeshiaKai.MeshSimplification
{
    /// <summary>
    /// Immutable auxiliary runtime inputs for FA-QEM simplification (active rest blendshape weights,
    /// per-vertex cross-layer deviation caps, and sampled bent-pose skinning matrices).
    /// Participates in replay cache keys and analysis output keys so preview, build, and count profiles stay identical.
    /// </summary>
    public sealed class FaQemInputs : IEquatable<FaQemInputs>
    {
        /// <summary>An empty auxiliary input container.</summary>
        public static FaQemInputs Empty { get; } = new(activeBlendShapes: null, perVertexDeviationLimits: null, sampledPoses: null, perVertexImportanceWeights: null);

        private readonly int hash;

        /// <summary>Non-zero blendshape weights active on the mesh at rest, or <see langword="null"/> if none.</summary>
        public ActiveBlendShapeWeights? ActiveBlendShapes { get; }

        /// <summary>Optional per-vertex normalized surface deviation caps, or <see langword="null"/> if unconstrained.</summary>
        public PerVertexDeviationLimits? PerVertexDeviationLimits { get; }

        /// <summary>Optional sampled bent-pose skinning matrices for pose-aware joint QEM, or <see langword="null"/> if unused.</summary>
        public SampledPoseData? SampledPoses { get; }

        /// <summary>Optional per-vertex importance weights for hair-strand preservation, or <see langword="null"/> if uniform.</summary>
        public PerVertexImportanceWeights? PerVertexImportanceWeights { get; }

        /// <summary>True when no auxiliary inputs are populated.</summary>
        public bool IsEmpty =>
            (ActiveBlendShapes == null || ActiveBlendShapes.IsEmpty) &&
            (PerVertexDeviationLimits == null || !PerVertexDeviationLimits.HasAnyLimit) &&
            (SampledPoses == null || SampledPoses.IsEmpty) &&
            (PerVertexImportanceWeights == null || PerVertexImportanceWeights.IsEmpty);

        internal int EstimatedBytes =>
            56 +
            (ActiveBlendShapes?.EstimatedBytes ?? 0) +
            (PerVertexDeviationLimits?.EstimatedBytes ?? 0) +
            (SampledPoses?.EstimatedBytes ?? 0) +
            (PerVertexImportanceWeights?.EstimatedBytes ?? 0);

        /// <summary>Creates an immutable auxiliary input container.</summary>
        public FaQemInputs(
            ActiveBlendShapeWeights? activeBlendShapes = null,
            PerVertexDeviationLimits? perVertexDeviationLimits = null,
            SampledPoseData? sampledPoses = null,
            PerVertexImportanceWeights? perVertexImportanceWeights = null)
        {
            ActiveBlendShapes = activeBlendShapes != null && !activeBlendShapes.IsEmpty ? activeBlendShapes : null;
            PerVertexDeviationLimits = perVertexDeviationLimits != null && perVertexDeviationLimits.HasAnyLimit ? perVertexDeviationLimits : null;
            SampledPoses = sampledPoses != null && !sampledPoses.IsEmpty ? sampledPoses : null;
            PerVertexImportanceWeights = perVertexImportanceWeights != null && !perVertexImportanceWeights.IsEmpty ? perVertexImportanceWeights : null;
            hash = HashCode.Combine(ActiveBlendShapes, PerVertexDeviationLimits, SampledPoses, PerVertexImportanceWeights);
        }

        /// <summary>Returns <see langword="null"/> when <paramref name="inputs"/> is null or empty.</summary>
        public static FaQemInputs? Normalize(FaQemInputs? inputs)
            => inputs == null || inputs.IsEmpty ? null : inputs;

        /// <summary>Creates a normalized <see cref="FaQemInputs"/> carrying only active blendshape weights, or <see langword="null"/> if empty.</summary>
        public static FaQemInputs? FromActiveBlendShapes(ActiveBlendShapeWeights? activeBlendShapes)
            => activeBlendShapes == null || activeBlendShapes.IsEmpty ? null : new FaQemInputs(activeBlendShapes: activeBlendShapes);

        /// <summary>Creates a normalized <see cref="FaQemInputs"/> carrying only per-vertex deviation limits, or <see langword="null"/> if empty.</summary>
        public static FaQemInputs? FromPerVertexDeviationLimits(PerVertexDeviationLimits? perVertexDeviationLimits)
            => perVertexDeviationLimits == null || !perVertexDeviationLimits.HasAnyLimit ? null : new FaQemInputs(perVertexDeviationLimits: perVertexDeviationLimits);

        /// <summary>Creates a normalized <see cref="FaQemInputs"/> carrying only sampled bent poses, or <see langword="null"/> if empty.</summary>
        public static FaQemInputs? FromSampledPoses(SampledPoseData? sampledPoses)
            => sampledPoses == null || sampledPoses.IsEmpty ? null : new FaQemInputs(sampledPoses: sampledPoses);

        /// <summary>Creates a normalized <see cref="FaQemInputs"/> carrying only per-vertex importance weights, or <see langword="null"/> if empty.</summary>
        public static FaQemInputs? FromPerVertexImportanceWeights(PerVertexImportanceWeights? perVertexImportanceWeights)
            => perVertexImportanceWeights == null || perVertexImportanceWeights.IsEmpty ? null : new FaQemInputs(perVertexImportanceWeights: perVertexImportanceWeights);

        /// <summary>Returns a copy with <see cref="ActiveBlendShapes"/> replaced.</summary>
        public FaQemInputs WithActiveBlendShapes(ActiveBlendShapeWeights? activeBlendShapes)
            => new(activeBlendShapes, PerVertexDeviationLimits, SampledPoses, PerVertexImportanceWeights);

        /// <summary>Returns a copy with <see cref="PerVertexDeviationLimits"/> replaced.</summary>
        public FaQemInputs WithPerVertexDeviationLimits(PerVertexDeviationLimits? perVertexDeviationLimits)
            => new(ActiveBlendShapes, perVertexDeviationLimits, SampledPoses, PerVertexImportanceWeights);

        /// <summary>Returns a copy with <see cref="SampledPoses"/> replaced.</summary>
        public FaQemInputs WithSampledPoses(SampledPoseData? sampledPoses)
            => new(ActiveBlendShapes, PerVertexDeviationLimits, sampledPoses, PerVertexImportanceWeights);

        /// <summary>Returns a copy with <see cref="PerVertexImportanceWeights"/> replaced.</summary>
        public FaQemInputs WithPerVertexImportanceWeights(PerVertexImportanceWeights? perVertexImportanceWeights)
            => new(ActiveBlendShapes, PerVertexDeviationLimits, SampledPoses, perVertexImportanceWeights);

        internal void Validate(MeshSimplificationTarget target, Mesh mesh)
        {
            if (IsEmpty) return;
            if (target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount) return;
            ActiveBlendShapes?.Validate(mesh.blendShapeCount);
            PerVertexDeviationLimits?.Validate(mesh.vertexCount);
            SampledPoses?.Validate(mesh);
            PerVertexImportanceWeights?.Validate(mesh.vertexCount);
        }

        /// <inheritdoc/>
        public bool Equals(FaQemInputs? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null || hash != other.hash) return false;
            return Equals(ActiveBlendShapes, other.ActiveBlendShapes) &&
                   Equals(PerVertexDeviationLimits, other.PerVertexDeviationLimits) &&
                   Equals(SampledPoses, other.SampledPoses) &&
                   Equals(PerVertexImportanceWeights, other.PerVertexImportanceWeights);
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is FaQemInputs other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => hash;
    }
}
