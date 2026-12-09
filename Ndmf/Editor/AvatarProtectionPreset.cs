#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf.runtime;
using UnityEngine;

namespace Meshia.MeshSimplification.Ndmf.Editor
{
    internal enum AvatarProtectionLevel { Conservative, Aggressive, Extreme }

    internal enum AvatarMeshRole
    {
        FallbackProtected,
        Face,
        Body,
        Hands,
        Hair,
        PhysBoneClothing,
        Clothing,
        Rigid,
    }

    internal readonly struct AvatarPresetRoleSummary
    {
        internal readonly int FaceCount;
        internal readonly int BodyAndHandsCount;
        internal readonly int HairCount;
        internal readonly int PhysBoneCount;
        internal readonly int FallbackCount;
        internal readonly int StandardCount;

        internal int ProtectedCount => FaceCount + BodyAndHandsCount + HairCount + PhysBoneCount + FallbackCount;

        internal AvatarPresetRoleSummary(int face, int bodyAndHands, int hair, int fallback, int standard, int physBone = 0)
        {
            FaceCount = face;
            BodyAndHandsCount = bodyAndHands;
            HairCount = hair;
            PhysBoneCount = physBone;
            FallbackCount = fallback;
            StandardCount = standard;
        }
    }

    /// <summary>One-time preset selection. It does not change build-time policy resolution.</summary>
    internal static class AvatarProtectionPreset
    {
        // Dominant-vertex thresholds separating real bodies/gloves (>=22% fingers or >=27–71% hands)
        // from long-sleeve jackets/sweaters whose cuffs briefly touch wrists (<=11.5% hands, <=5.2% fingers).
        private const double DominantHandThreshold = 0.20d;
        private const double DominantFingerThreshold = 0.12d;
        // Minimum dominant-vertex ratio for clothing/accessories actively driven by VRChat PhysBones
        // (skirts, swaying coats, ribbons, tails) without catching slight hip/butt weight bleed on tights.
        private const double DominantPhysBoneThreshold = 0.10d;

        // World-space surface deviation targets (meters) and safe relative fraction clamps.
        private const float AggressiveOpenTargetMeters = 0.0010f;
        private const float AggressiveOpenMinFrac = 0.0010f;
        private const float AggressiveOpenMaxFrac = 0.0025f;
        private const float AggressivePhysBoneMaxFrac = 0.0015f;

        private const float ExtremeOpenTargetMeters = 0.0030f;
        private const float ExtremeOpenMinFrac = 0.0020f;
        private const float ExtremeOpenMaxFrac = 0.0050f;

        private const float ExtremeHairTargetMeters = 0.0015f;
        private const float ExtremeHairMinFrac = 0.0012f;
        private const float ExtremeHairMaxFrac = 0.0020f;

        private const float ExtremeMaskedProtectedCap = 0.0020f;

        private static readonly string[] HairTokens =
        {
            "hair", "bang", "ponytail", "pony", "twintail", "lowtwin", "braid",
            "odango", "ahoge", "chignon", "sidetail",
            "髪", "ヘア", "ツインテ", "ポニテ", "お団子", "アホ毛",
        };

        private static readonly string[] HeadHairSubpartTokens =
        {
            "bun", "twin", "sideburn",
        };

        private static readonly string[] HandwearNameTokens =
        {
            "glove", "mitt", "nail", "claw", "手袋", "グローブ", "爪",
        };

        private static readonly string[] StrongHandBoneTokens =
        {
            "hand", "wrist", "finger", "thumb", "pinky", "手首", "指",
        };

        private static readonly string[] AmbiguousFingerBoneTokens =
        {
            "index", "middle", "ring", "little",
        };

        private static readonly string[] NonFingerBoneExclusions =
        {
            "earring", "string", "spring", "keyring", "hair", "skirt", "ribbon", "tail", "chain", "bell", "collar", "choker",
        };

        private static readonly string[] FacialBlendShapeTokens =
        {
            "vrcv", "viseme", "blink", "wink", "eyelid", "mouth", "cheekpuff", "jawopen", "lips", "まばたき",
        };

        internal sealed class PresetContext
        {
            internal readonly GameObject Root;
            internal readonly Animator? Animator;
            internal readonly Dictionary<Transform, HumanBodyBones> HumanoidByTransform = new();
            internal readonly Transform? HeadBone;
            internal readonly HashSet<Transform> HandBones = new();
            internal readonly HashSet<string> HandNames = new();
            internal readonly HashSet<Transform> FingerBones = new();
            internal readonly HashSet<string> FingerNames = new();
            internal readonly HashSet<Transform> PhysBoneTransforms = new();
            internal readonly HashSet<Transform> MappedPhysBoneTransforms = new();
            internal readonly Dictionary<Transform, Transform> ClothingBoneMap;
            internal readonly SkinnedMeshRenderer? VisemeRenderer;
            internal readonly SkinnedMeshRenderer? EyelidsRenderer;

            internal PresetContext(GameObject root)
            {
                Root = root;
                Animator = root.GetComponent<Animator>();
                if (Animator != null && Animator.isHuman)
                {
                    HeadBone = Animator.GetBoneTransform(HumanBodyBones.Head);
                    for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
                    {
                        var hb = (HumanBodyBones)i;
                        var bone = Animator.GetBoneTransform(hb);
                        if (bone == null) continue;
                        HumanoidByTransform[bone] = hb;
                        if ((MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones & (1ul << i)) == 0) continue;
                        HandBones.Add(bone);
                        var normalized = Normalize(bone.name);
                        if (normalized.Length > 0) HandNames.Add(normalized);
                        if (hb != HumanBodyBones.LeftHand && hb != HumanBodyBones.RightHand)
                        {
                            FingerBones.Add(bone);
                            if (normalized.Length > 0) FingerNames.Add(normalized);
                        }
                    }
                }
                ClothingBoneMap = AutomaticJointProtection.BuildClothingBoneMap(root);
                CollectPhysBoneTransforms(root, ClothingBoneMap, PhysBoneTransforms, MappedPhysBoneTransforms);
                ResolveVrcFaceRenderers(root, out VisemeRenderer, out EyelidsRenderer);
            }
        }

        internal static PresetContext CreateContext(MeshiaCascadingAvatarMeshSimplifier component)
        {
            var root = RuntimeUtil.FindAvatarInParents(component.transform)?.gameObject
                ?? component.GetComponentInParent<Animator>()?.gameObject
                ?? (component.transform.parent != null ? component.transform.parent.gameObject : component.gameObject);
            return new PresetContext(root);
        }

        internal static AvatarPresetRoleSummary Apply(MeshiaCascadingAvatarMeshSimplifier component, AvatarProtectionLevel level)
        {
            var context = CreateContext(component);
            int face = 0, bodyHands = 0, hair = 0, physBone = 0, fallback = 0, standard = 0;
            foreach (var entry in component.Entries)
            {
                var role = ApplyToEntry(context, component, entry, level);
                if (!entry.IsValid(component)) continue;
                switch (role)
                {
                    case AvatarMeshRole.Face: face++; break;
                    case AvatarMeshRole.Body:
                    case AvatarMeshRole.Hands: bodyHands++; break;
                    case AvatarMeshRole.Hair: hair++; break;
                    case AvatarMeshRole.PhysBoneClothing: physBone++; break;
                    case AvatarMeshRole.FallbackProtected: fallback++; break;
                    default: standard++; break;
                }
            }
            return new AvatarPresetRoleSummary(face, bodyHands, hair, fallback, standard, physBone);
        }

        internal static AvatarMeshRole ApplyToEntry(
            PresetContext context,
            MeshiaCascadingAvatarMeshSimplifier component,
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            AvatarProtectionLevel level)
        {
            var renderer = entry.GetTargetRenderer(component);
            var role = ClassifyRenderer(context, renderer);
            ComputeEntryPreset(entry, renderer, role, level, out var options, out var jointBones);
            entry.DisableProtections = false;
            entry.Options = options;
            entry.PreserveJointTransitionsBones = jointBones;
            return role;
        }

        internal static AvatarProtectionLevel? DetectActiveLevel(
            MeshiaCascadingAvatarMeshSimplifier component,
            AvatarProtectionLevel? preferredOnTie = null)
        {
            if (component == null || component.Entries == null || component.Entries.Count == 0) return null;
            var context = CreateContext(component);
            var validEntries = new List<(MeshiaCascadingAvatarMeshSimplifierRendererEntry Entry, Renderer? Renderer, AvatarMeshRole Role)>();
            foreach (var entry in component.Entries)
            {
                if (!entry.IsValid(component)) continue;
                if (entry.DisableProtections) return null;
                var renderer = entry.GetTargetRenderer(component);
                validEntries.Add((entry, renderer, ClassifyRenderer(context, renderer)));
            }
            if (validEntries.Count == 0) return null;

            bool Matches(AvatarProtectionLevel level)
            {
                for (var i = 0; i < validEntries.Count; i++)
                {
                    var item = validEntries[i];
                    ComputeEntryPreset(item.Entry, item.Renderer, item.Role, level, out var expectedOptions, out var expectedJoints);
                    if (!item.Entry.Options.Equals(expectedOptions) || item.Entry.PreserveJointTransitionsBones != expectedJoints)
                        return false;
                }
                return true;
            }

            if (preferredOnTie.HasValue && Matches(preferredOnTie.Value))
                return preferredOnTie.Value;
            if (Matches(AvatarProtectionLevel.Conservative)) return AvatarProtectionLevel.Conservative;
            if (Matches(AvatarProtectionLevel.Aggressive)) return AvatarProtectionLevel.Aggressive;
            if (Matches(AvatarProtectionLevel.Extreme)) return AvatarProtectionLevel.Extreme;
            return null;
        }

        internal static bool IsProtectedRole(AvatarMeshRole role)
            => role is AvatarMeshRole.FallbackProtected or AvatarMeshRole.Face or AvatarMeshRole.Body or AvatarMeshRole.Hands or AvatarMeshRole.Hair or AvatarMeshRole.PhysBoneClothing;

        internal static void ComputeEntryPreset(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            Renderer? renderer,
            AvatarMeshRole role,
            AvatarProtectionLevel level,
            out MeshSimplifierOptions options,
            out ulong jointBones)
        {
            if (level == AvatarProtectionLevel.Conservative)
            {
                options = MeshSimplifierOptions.ConservativeAvatar;
                jointBones = MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultJointBones;
                return;
            }

            options = MeshSimplifierOptions.ExtremeAvatar;
            jointBones = MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultJointBones;

            var isProtected = IsProtectedRole(role);
            if (!isProtected)
            {
                options.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                options.SkinningProtection.Enabled = false;
                options.SkinningProtection.PreserveJointTransitions = false;
                options.FaQem.MaxSurfaceDeviation = level == AvatarProtectionLevel.Extreme
                    ? ComputeWorldScaledDeviation(renderer, ExtremeOpenTargetMeters, ExtremeOpenMinFrac, ExtremeOpenMaxFrac)
                    : ComputeWorldScaledDeviation(renderer, AggressiveOpenTargetMeters, AggressiveOpenMinFrac, AggressiveOpenMaxFrac);
                return;
            }

            // Protected roles under Aggressive / Extreme:
            // - Body / Hands / Face / Hair: keep AutoDeforming + PreserveJointTransitions = true with
            //   DefaultHandBones (finger/palm rings) while AutomaticJointProtection protects elbows,
            //   knees, wrists, and ankles via exact 2-sided pairs (no collateral hip/shoulder/toe/twist locks).
            //   Hair/Face have no hand/limb bones so GetJointProtectionOptions clears the transition list at build
            //   time with zero triangle cost while keeping the inspector icon green (geometry + deformation).
            // - FallbackProtected: keep full DefaultJointBones fail-closed.
            options.SkinningProtection.PreserveJointTransitions = true;
            jointBones = role == AvatarMeshRole.FallbackProtected
                ? MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultJointBones
                : MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones;

            if (role == AvatarMeshRole.PhysBoneClothing && level == AvatarProtectionLevel.Aggressive)
            {
                // Keep world-scaled ~1 mm surface deviation on PhysBone clothing under Aggressive
                // (capped below Extreme's ceiling so Aggressive is never looser than Extreme on small meshes)
                // while retaining AutoDeforming bone-weight protection across swaying chains.
                options.FaQem.MaxSurfaceDeviation = ComputeWorldScaledDeviation(
                    renderer, AggressiveOpenTargetMeters, AggressiveOpenMinFrac, AggressivePhysBoneMaxFrac);
                return;
            }

            if (level != AvatarProtectionLevel.Extreme) return;

            if (HasConfiguredProtectedArea(entry))
            {
                // When the user explicitly enabled a protected mesh and locked its sensitive area with
                // a configured mask, allow Extreme's looser deviation on the unlocked portion.
                // Cap Face/Hair/Hands/PhysBone/Fallback at 0.002 so smaller head/hand/cloth meshes stay visually safe.
                options.FaQem.MaxSurfaceDeviation = role == AvatarMeshRole.Body
                    ? ComputeWorldScaledDeviation(renderer, ExtremeOpenTargetMeters, ExtremeOpenMinFrac, ExtremeOpenMaxFrac)
                    : ExtremeMaskedProtectedCap;
            }
            else if (role is AvatarMeshRole.Hair or AvatarMeshRole.PhysBoneClothing)
            {
                // Modestly relax unmasked Hair and PhysBone clothing under Extreme while keeping
                // AutoDeforming weight & border guards and staying below typical double-wall cloth thickness.
                options.FaQem.MaxSurfaceDeviation = ComputeWorldScaledDeviation(
                    renderer, ExtremeHairTargetMeters, ExtremeHairMinFrac, ExtremeHairMaxFrac);
            }
        }

        internal static bool HasConfiguredProtectedArea(MeshiaCascadingAvatarMeshSimplifierRendererEntry entry)
        {
            if (entry == null || !entry.Enabled || entry.ProtectedAreas == null) return false;
            for (var i = 0; i < entry.ProtectedAreas.Count; i++)
            {
                var mask = entry.ProtectedAreas[i];
                if (mask == null || !mask.Enabled) continue;
                switch (mask.Kind)
                {
                    case DecimationMaskKind.PaintedTexture:
                        if (mask.Texture != null) return true;
                        break;
                    case DecimationMaskKind.BlendShape:
                        if (mask.BlendShapeMode == BlendShapeProtectionMode.All ||
                            (mask.BlendShapeMode == BlendShapeProtectionMode.Selected &&
                             mask.BlendShapeNames != null && mask.BlendShapeNames.Any(n => !string.IsNullOrEmpty(n))) ||
                            (mask.BlendShapeMode == BlendShapeProtectionMode.NameFilter &&
                             !string.IsNullOrWhiteSpace(mask.BlendShapeFilter)))
                            return true;
                        break;
                    case DecimationMaskKind.MaterialSlots:
                        if (mask.MaterialSlotIndices != null && mask.MaterialSlotIndices.Count > 0) return true;
                        break;
                }
            }
            return false;
        }

        internal static bool TryGetWorldBoundsDiagonal(Renderer? renderer, out float worldDiagonal)
        {
            worldDiagonal = 0f;
            if (renderer == null) return false;
            var mesh = RendererUtility.GetMesh(renderer);
            if (mesh == null) return false;
            var size = mesh.bounds.size;
            var scale = renderer.transform.lossyScale;
            var scaled = new Vector3(
                size.x * Mathf.Abs(scale.x),
                size.y * Mathf.Abs(scale.y),
                size.z * Mathf.Abs(scale.z));
            var diag = scaled.magnitude;
            if (float.IsNaN(diag) || float.IsInfinity(diag) || diag <= 1e-4f) return false;
            worldDiagonal = diag;
            return true;
        }

        internal static float ComputeWorldScaledDeviation(Renderer? renderer, float targetMeters, float minFrac, float maxFrac)
        {
            if (!TryGetWorldBoundsDiagonal(renderer, out var worldDiag))
                return minFrac;
            var fraction = Mathf.Clamp(targetMeters / worldDiag, minFrac, maxFrac);
            return (float)Math.Round(fraction, 4);
        }

        internal static AvatarMeshRole ClassifyRenderer(PresetContext context, Renderer? renderer)
        {
            if (renderer == null) return AvatarMeshRole.FallbackProtected;
            var mesh = RendererUtility.GetMesh(renderer);
            if (mesh == null || !mesh.isReadable) return AvatarMeshRole.FallbackProtected;

            if (IsFaceByDescriptorOrName(context, renderer)) return AvatarMeshRole.Face;

            var isHairByMetadata = HasHairMetadata(context, renderer, mesh);

            if (renderer is not SkinnedMeshRenderer skin)
                return isHairByMetadata ? AvatarMeshRole.Hair : AvatarMeshRole.Rigid;

            var bones = skin.bones;
            using var bonesPerVertex = mesh.GetBonesPerVertex();
            using var weights = mesh.GetAllBoneWeights();
            var vertexCount = mesh.vertexCount;
            if (bonesPerVertex.Length != vertexCount)
            {
                // Unskinned SkinnedMeshRenderer (no vertex weights).
                if (HasFacialBlendShapes(mesh)) return AvatarMeshRole.Face;
                return isHairByMetadata ? AvatarMeshRole.Hair : AvatarMeshRole.Rigid;
            }

            var boneCount = bones != null ? bones.Length : 0;
            var mappedBones = boneCount > 0 ? new Transform?[boneCount] : Array.Empty<Transform?>();
            var humanMapping = boneCount > 0 ? new int[boneCount] : Array.Empty<int>();
            var isHandBone = boneCount > 0 ? new bool[boneCount] : Array.Empty<bool>();
            var isFingerBone = boneCount > 0 ? new bool[boneCount] : Array.Empty<bool>();
            var isUnderHead = boneCount > 0 ? new bool[boneCount] : Array.Empty<bool>();
            var isPhysBone = boneCount > 0 ? new bool[boneCount] : Array.Empty<bool>();

            for (var i = 0; i < boneCount; i++)
            {
                var raw = bones![i];
                var mapped = AutomaticJointProtection.ResolveMappedBone(raw, context.ClothingBoneMap);
                mappedBones[i] = mapped;
                if (mapped != null && context.HumanoidByTransform.TryGetValue(mapped, out var hb))
                {
                    humanMapping[i] = (int)hb;
                    if ((MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones & (1ul << (int)hb)) != 0)
                    {
                        isHandBone[i] = true;
                        if (hb != HumanBodyBones.LeftHand && hb != HumanBodyBones.RightHand)
                            isFingerBone[i] = true;
                    }
                }
                else
                {
                    humanMapping[i] = (int)HumanBodyBones.LastBone;
                    if (raw != null)
                    {
                        var norm = Normalize(raw.name);
                        isHandBone[i] = context.HandBones.Contains(raw) || context.HandNames.Contains(norm) || IsHandBoneName(norm);
                        isFingerBone[i] = context.FingerBones.Contains(raw) || context.FingerNames.Contains(norm) || IsFingerBoneName(norm);
                    }
                }
                if (raw != null && context.HeadBone != null)
                    isUnderHead[i] = IsDescendantOfHead(raw, context.HeadBone, context.ClothingBoneMap);
                isPhysBone[i] = (raw != null && context.PhysBoneTransforms.Contains(raw)) ||
                    (mapped != null && context.MappedPhysBoneTransforms.Contains(mapped));
            }

            var usedBones = new HashSet<int>();
            var domHandVertices = 0;
            var domFingerVertices = 0;
            var anyHandVertices = 0;
            var headVertices = 0;
            var domPhysBoneVertices = 0;
            var offset = 0;

            for (var v = 0; v < vertexCount; v++)
            {
                var count = bonesPerVertex[v];
                if (offset + count > weights.Length) return AvatarMeshRole.FallbackProtected;
                var dominantIndex = -1;
                var dominantWeight = -1f;
                var vertexHasHand = false;
                var headWeight = 0f;
                for (var k = 0; k < count; k++)
                {
                    var bw = weights[offset++];
                    if (float.IsNaN(bw.weight) || float.IsInfinity(bw.weight)) return AvatarMeshRole.FallbackProtected;
                    if (bw.weight <= 0f) continue;
                    if (bw.boneIndex < 0 || bw.boneIndex >= boneCount || bones![bw.boneIndex] == null)
                        return AvatarMeshRole.FallbackProtected;
                    usedBones.Add(bw.boneIndex);
                    if (bw.weight > dominantWeight)
                    {
                        dominantWeight = bw.weight;
                        dominantIndex = bw.boneIndex;
                    }
                    if (isHandBone[bw.boneIndex]) vertexHasHand = true;
                    if (isUnderHead[bw.boneIndex]) headWeight += bw.weight;
                }
                if (vertexHasHand) anyHandVertices++;
                if (headWeight >= 0.5f) headVertices++;
                if (dominantIndex >= 0)
                {
                    if (isHandBone[dominantIndex]) domHandVertices++;
                    if (isFingerBone[dominantIndex]) domFingerVertices++;
                    if (isPhysBone[dominantIndex]) domPhysBoneVertices++;
                }
            }

            // Head-dominated mesh with facial/viseme blendshapes is a Face even if renamed.
            if (vertexCount > 0 && (double)headVertices / vertexCount >= 0.5d && HasFacialBlendShapes(mesh))
                return AvatarMeshRole.Face;

            // Anatomical full body (covers Body_base, Body_b, Luchika_Body, etc. regardless of name).
            if (boneCount > 0 && HumanoidSkinningCoverage.Evaluate(humanMapping, bonesPerVertex, weights).IsAnatomicalBody)
                return AvatarMeshRole.Body;

            // Dedicated hand/glove/nail meshes vs long-sleeve cuffs.
            if (vertexCount > 0)
            {
                var domHandRatio = (double)domHandVertices / vertexCount;
                var domFingerRatio = (double)domFingerVertices / vertexCount;
                if (domHandRatio >= DominantHandThreshold ||
                    domFingerRatio >= DominantFingerThreshold ||
                    (anyHandVertices > 0 && (HasHandwearName(renderer.name) || HasHandwearName(mesh.name))))
                    return AvatarMeshRole.Hands;
            }

            if (isHairByMetadata) return AvatarMeshRole.Hair;

            foreach (var index in usedBones)
            {
                if (IsHair(bones![index].name)) return AvatarMeshRole.Hair;
            }

            if (vertexCount > 0 && (double)headVertices / vertexCount >= 0.5d &&
                (HasHeadHairSubpartName(renderer.name) || HasHeadHairSubpartName(mesh.name)))
                return AvatarMeshRole.Hair;

            if (usedBones.Count >= 2 && vertexCount > 0 &&
                (double)domPhysBoneVertices / vertexCount >= DominantPhysBoneThreshold)
                return AvatarMeshRole.PhysBoneClothing;

            return usedBones.Count >= 2 ? AvatarMeshRole.Clothing : AvatarMeshRole.Rigid;
        }

        // Compatibility helper retained for unit tests exercising bone-set detection directly.
        internal static bool NeedsProtection(Renderer? renderer, HashSet<Transform> handBones, HashSet<string> handNames)
        {
            if (renderer == null) return true;
            var root = RuntimeUtil.FindAvatarInParents(renderer.transform)?.gameObject
                ?? renderer.GetComponentInParent<Animator>()?.gameObject
                ?? renderer.transform.root.gameObject;
            var context = new PresetContext(root);
            foreach (var b in handBones) context.HandBones.Add(b);
            foreach (var n in handNames) context.HandNames.Add(n);
            return IsProtectedRole(ClassifyRenderer(context, renderer));
        }

        private static bool IsFaceByDescriptorOrName(PresetContext context, Renderer renderer)
        {
            if (renderer == context.VisemeRenderer || renderer == context.EyelidsRenderer) return true;
            return string.Equals(renderer.name, "Body", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(renderer.name, "Face", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(renderer.name, "顔", StringComparison.Ordinal);
        }

        private static bool HasHairMetadata(PresetContext context, Renderer renderer, Mesh mesh)
        {
            if (IsHair(renderer.name) || IsHair(mesh.name)) return true;

            // Inspect ancestor prefab/container names strictly below the avatar root.
            var parent = renderer.transform.parent;
            while (parent != null && parent != context.Root.transform)
            {
                if (IsHair(parent.name)) return true;
                parent = parent.parent;
            }

            var materials = renderer.sharedMaterials;
            if (materials != null)
            {
                for (var i = 0; i < materials.Length; i++)
                {
                    if (materials[i] != null && IsHair(materials[i].name)) return true;
                }
            }
            return false;
        }

        private static bool IsDescendantOfHead(Transform bone, Transform headBone, Dictionary<Transform, Transform> clothingBoneMap)
        {
            var current = bone;
            var guard = 64;
            while (current != null && guard-- > 0)
            {
                if (current == headBone) return true;
                if (clothingBoneMap.TryGetValue(current, out var mapped))
                {
                    if (mapped == headBone) return true;
                    current = mapped;
                    continue;
                }
                current = current.parent;
            }
            return false;
        }

        private static bool HasFacialBlendShapes(Mesh mesh)
        {
            var count = mesh.blendShapeCount;
            if (count < 4) return false;
            var matches = 0;
            for (var i = 0; i < count; i++)
            {
                var name = Normalize(mesh.GetBlendShapeName(i));
                for (var t = 0; t < FacialBlendShapeTokens.Length; t++)
                {
                    if (name.Contains(FacialBlendShapeTokens[t]))
                    {
                        matches++;
                        if (matches >= 4) return true;
                        break;
                    }
                }
            }
            return false;
        }

        private static void CollectPhysBoneTransforms(
            GameObject root,
            Dictionary<Transform, Transform> clothingBoneMap,
            HashSet<Transform> physBoneTransforms,
            HashSet<Transform> mappedPhysBoneTransforms)
        {
            var stack = new Stack<Transform>();
            var visited = new HashSet<Transform>();
            foreach (var comp in root.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                var type = comp.GetType();
                if (!string.Equals(type.Name, "VRCPhysBone", StringComparison.Ordinal)) continue;
                if (comp is Behaviour behaviour && !behaviour.enabled) continue;

                var rootTransform = type.GetField("rootTransform")?.GetValue(comp) as Transform;
                // Avoid C# '??' on UnityEngine.Object: serialized unassigned VRCPhysBone.rootTransform
                // references are Unity fake-null objects that bypass '??' and would skip the component.
                if (rootTransform == null) rootTransform = comp.transform;
                if (rootTransform == null) continue;

                HashSet<Transform>? ignoreSet = null;
                if (type.GetField("ignoreTransforms")?.GetValue(comp) is System.Collections.IEnumerable ignores)
                {
                    foreach (var item in ignores)
                    {
                        if (item is Transform ignored && ignored != null)
                        {
                            ignoreSet ??= new HashSet<Transform>();
                            ignoreSet.Add(ignored);
                        }
                    }
                }

                stack.Clear();
                visited.Clear();
                stack.Push(rootTransform);
                while (stack.Count > 0)
                {
                    var current = stack.Pop();
                    if (current == null || !visited.Add(current)) continue;
                    if (ignoreSet != null && ignoreSet.Contains(current)) continue;
                    physBoneTransforms.Add(current);
                    var mapped = AutomaticJointProtection.ResolveMappedBone(current, clothingBoneMap);
                    if (mapped != null) mappedPhysBoneTransforms.Add(mapped);
                    for (var i = 0; i < current.childCount; i++)
                        stack.Push(current.GetChild(i));
                }
            }
        }

        private static void ResolveVrcFaceRenderers(
            GameObject root,
            out SkinnedMeshRenderer? visemeRenderer,
            out SkinnedMeshRenderer? eyelidsRenderer)
        {
            visemeRenderer = null;
            eyelidsRenderer = null;
            foreach (var comp in root.GetComponents<Component>())
            {
                if (comp == null) continue;
                var type = comp.GetType();
                if (!string.Equals(type.Name, "VRCAvatarDescriptor", StringComparison.Ordinal)) continue;
                var visemeField = type.GetField("VisemeSkinnedMesh");
                if (visemeField != null)
                {
                    var candidate = visemeField.GetValue(comp) as SkinnedMeshRenderer;
                    if (candidate != null) visemeRenderer = candidate;
                }
                var eyeSettingsField = type.GetField("customEyeLookSettings");
                if (eyeSettingsField != null)
                {
                    var eyeSettings = eyeSettingsField.GetValue(comp);
                    if (eyeSettings != null)
                    {
                        var eyelidsField = eyeSettings.GetType().GetField("eyelidsSkinnedMesh");
                        if (eyelidsField != null)
                        {
                            var candidate = eyelidsField.GetValue(eyeSettings) as SkinnedMeshRenderer;
                            if (candidate != null) eyelidsRenderer = candidate;
                        }
                    }
                }
                break;
            }
        }

        private static string Normalize(string name)
            => string.IsNullOrEmpty(name) ? string.Empty : new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        private static bool IsHair(string name)
        {
            var norm = Normalize(name);
            if (norm.Length == 0) return false;
            for (var i = 0; i < HairTokens.Length; i++)
                if (norm.Contains(HairTokens[i])) return true;
            return false;
        }

        private static bool HasHeadHairSubpartName(string name)
        {
            var norm = Normalize(name);
            if (norm.Length == 0) return false;
            for (var i = 0; i < HeadHairSubpartTokens.Length; i++)
                if (norm.Contains(HeadHairSubpartTokens[i])) return true;
            return false;
        }

        private static bool HasHandwearName(string name)
        {
            var norm = Normalize(name);
            if (norm.Length == 0) return false;
            for (var i = 0; i < HandwearNameTokens.Length; i++)
                if (norm.Contains(HandwearNameTokens[i])) return true;
            return false;
        }

        private static bool IsHandBoneName(string normalizedName)
        {
            if (normalizedName.Length == 0) return false;
            for (var i = 0; i < StrongHandBoneTokens.Length; i++)
                if (normalizedName.Contains(StrongHandBoneTokens[i])) return true;
            return IsFingerBoneName(normalizedName);
        }

        private static bool IsFingerBoneName(string normalizedName)
        {
            if (normalizedName.Length == 0) return false;
            if (normalizedName.Contains("finger") || normalizedName.Contains("thumb") ||
                normalizedName.Contains("pinky") || normalizedName.Contains("指"))
                return true;
            for (var i = 0; i < NonFingerBoneExclusions.Length; i++)
                if (normalizedName.Contains(NonFingerBoneExclusions[i])) return false;
            for (var i = 0; i < AmbiguousFingerBoneTokens.Length; i++)
                if (normalizedName.Contains(AmbiguousFingerBoneTokens[i])) return true;
            return false;
        }
    }
}
#endif
