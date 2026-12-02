#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Meshia.MeshSimplification.Ndmf
{
    public enum DecimationMaskKind
    {
        PaintedTexture = 0,
        BlendShape = 1,
        MaterialSlots = 2,
    }

    public enum BlendShapeProtectionMode
    {
        All = 0,
        Selected = 1,
        NameFilter = 2,
    }

    /// <summary>Selects mesh geometry to keep unchanged, via a UV0 mask texture or blendshape vertex movement.</summary>
    [Serializable]
    public sealed class DecimationMask
    {
        public const float DefaultBlendShapeDeltaThreshold = 1e-5f;

        public bool Enabled = true;
        public DecimationMaskKind Kind = DecimationMaskKind.PaintedTexture;

        [Min(0)]
        public int MaterialSlot;
        public Texture2D? Texture;
        [HideInInspector]
        public Mesh? SourceMesh;

        public BlendShapeProtectionMode BlendShapeMode = BlendShapeProtectionMode.Selected;
        public List<string> BlendShapeNames = new();
        public string BlendShapeFilter = string.Empty;
        [Min(0f)]
        public float BlendShapeDeltaThreshold = DefaultBlendShapeDeltaThreshold;
        [Min(0f)]
        public float BlendShapeExpandRadius;

        public List<int> MaterialSlotIndices = new();
    }
}
