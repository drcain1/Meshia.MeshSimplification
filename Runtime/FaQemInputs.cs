#nullable enable
using System;
using UnityEngine;

namespace MeshiaKai.MeshSimplification
{
    /// <summary>
    /// Immutable auxiliary runtime inputs for FA-QEM simplification (such as active rest blendshape weights).
    /// Participates in replay cache keys and analysis output keys so preview, build, and count profiles stay identical.
    /// </summary>
    public sealed class FaQemInputs : IEquatable<FaQemInputs>
    {
        /// <summary>An empty auxiliary input container.</summary>
        public static FaQemInputs Empty { get; } = new(activeBlendShapes: null);

        private readonly int hash;

        /// <summary>Non-zero blendshape weights active on the mesh at rest, or <see langword="null"/> if none.</summary>
        public ActiveBlendShapeWeights? ActiveBlendShapes { get; }

        /// <summary>True when no auxiliary inputs are populated.</summary>
        public bool IsEmpty => ActiveBlendShapes == null || ActiveBlendShapes.IsEmpty;

        /// <summary>Creates an immutable auxiliary input container.</summary>
        public FaQemInputs(ActiveBlendShapeWeights? activeBlendShapes = null)
        {
            ActiveBlendShapes = activeBlendShapes != null && !activeBlendShapes.IsEmpty ? activeBlendShapes : null;
            hash = HashCode.Combine(ActiveBlendShapes);
        }

        /// <summary>Returns <see langword="null"/> when <paramref name="inputs"/> is null or empty.</summary>
        public static FaQemInputs? Normalize(FaQemInputs? inputs)
            => inputs == null || inputs.IsEmpty ? null : inputs;

        /// <summary>Creates a normalized <see cref="FaQemInputs"/> carrying only active blendshape weights, or <see langword="null"/> if empty.</summary>
        public static FaQemInputs? FromActiveBlendShapes(ActiveBlendShapeWeights? activeBlendShapes)
            => activeBlendShapes == null || activeBlendShapes.IsEmpty ? null : new FaQemInputs(activeBlendShapes);

        /// <summary>Returns a copy with <see cref="ActiveBlendShapes"/> replaced.</summary>
        public FaQemInputs WithActiveBlendShapes(ActiveBlendShapeWeights? activeBlendShapes)
            => new(activeBlendShapes);

        internal void Validate(MeshSimplificationTarget target, Mesh mesh)
        {
            if (IsEmpty) return;
            if (target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount) return;
            ActiveBlendShapes?.Validate(mesh.blendShapeCount);
        }

        /// <inheritdoc/>
        public bool Equals(FaQemInputs? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null || hash != other.hash) return false;
            return Equals(ActiveBlendShapes, other.ActiveBlendShapes);
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is FaQemInputs other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => hash;
    }
}
