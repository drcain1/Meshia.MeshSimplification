#nullable enable
using System;
using Unity.Collections;
using Unity.Mathematics;

namespace MeshiaKai.MeshSimplification
{
    /// <summary>Optional constraints for preserving skinned joint deformation.</summary>
    [Serializable]
    public struct SkinningProtectionOptions : IEquatable<SkinningProtectionOptions>
    {
        public bool Enabled;
        /// <summary>Serialization-compatible policy. Zero is the pre-policy Legacy mode.</summary>
        public SkinningProtectionPolicy Policy;
        /// <summary>FA-QEM: retains source joint-transition rings and their immediate support vertices.</summary>
        public bool PreserveJointTransitions;
        /// <summary>Optional mesh bone indices for joint-transition protection. Empty means all bones. Resolved by NDMF from its humanoid selection; not serialized.</summary>
        [NonSerialized] public FixedList512Bytes<int> JointProtectionBoneIndices;
        /// <summary>NDMF-resolved anatomical bone pairs. Only connected dominant-weight transitions between these pairs receive automatic FA-QEM joint support.</summary>
        [NonSerialized] public FixedList512Bytes<int2> AutomaticJointBonePairs;
        /// <summary>Build-resolved bones whose nonzero membership controls mesh visibility. Independent of deformation guards; not serialized.</summary>
        [NonSerialized] public FixedList4096Bytes<int> VisibilityBoneIndices;
        /// <summary>Conservative fallback when the visibility-bone list exceeds capacity; not serialized.</summary>
        [NonSerialized] public bool PreserveAllBoneMembership;
        public float Strength;
        public float MaxWeightDistance;
        public float MaxDiscardedWeight;

        public static SkinningProtectionOptions Default => new()
        {
            Enabled = false,
            Policy = SkinningProtectionPolicy.Legacy,
            Strength = 1f,
            MaxWeightDistance = .25f,
            MaxDiscardedWeight = .1f,
        };

        public readonly void Validate()
        {
            if (!Finite(Strength) || Strength < 0f || !Finite(MaxWeightDistance) || MaxWeightDistance < 0f || MaxWeightDistance > 1f ||
                !Finite(MaxDiscardedWeight) || MaxDiscardedWeight < 0f || MaxDiscardedWeight > 1f)
                throw new ArgumentOutOfRangeException(nameof(SkinningProtectionOptions), "Skinning protection values must be finite and within their supported ranges.");
        }

        /// <summary>Returns the build-resolved copy without changing serialized component settings.</summary>
        public readonly SkinningProtectionOptions Resolve(bool autoSelected)
        {
            var resolved = this;
            resolved.Enabled = Policy switch
            {
                SkinningProtectionPolicy.Legacy => Enabled,
                SkinningProtectionPolicy.Auto => autoSelected,
                SkinningProtectionPolicy.AutoDeforming => autoSelected,
                SkinningProtectionPolicy.On => true,
                SkinningProtectionPolicy.Off => false,
                _ => throw new ArgumentOutOfRangeException(nameof(Policy), Policy, "Unknown skinning protection policy."),
            };
            return resolved;
        }

        public readonly bool Equals(SkinningProtectionOptions other)
            => Enabled == other.Enabled && Policy == other.Policy && PreserveJointTransitions == other.PreserveJointTransitions &&
               AutomaticJointBonePairs.Equals(other.AutomaticJointBonePairs) &&
               JointProtectionBoneIndices.Equals(other.JointProtectionBoneIndices) &&
               VisibilityBoneIndices.Equals(other.VisibilityBoneIndices) && PreserveAllBoneMembership == other.PreserveAllBoneMembership && Strength == other.Strength &&
               MaxWeightDistance == other.MaxWeightDistance && MaxDiscardedWeight == other.MaxDiscardedWeight;
        public override readonly bool Equals(object? obj) => obj is SkinningProtectionOptions other && Equals(other);
        public override readonly int GetHashCode() => HashCode.Combine(HashCode.Combine(Enabled, Policy, PreserveJointTransitions, JointProtectionBoneIndices, Strength, MaxWeightDistance, MaxDiscardedWeight), VisibilityBoneIndices, PreserveAllBoneMembership, AutomaticJointBonePairs);
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
