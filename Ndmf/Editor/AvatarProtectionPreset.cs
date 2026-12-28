#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf.runtime;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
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
        LimbClothing,
        Clothing,
        Rigid,
    }

    internal readonly struct AvatarPresetRoleSummary
    {
        internal readonly int FaceCount;
        internal readonly int BodyAndHandsCount;
        internal readonly int HairCount;
        internal readonly int PhysBoneCount;
        internal readonly int LimbClothingCount;
        internal readonly int FallbackCount;
        internal readonly int StandardCount;

        internal int ProtectedCount => FaceCount + BodyAndHandsCount + HairCount + PhysBoneCount + LimbClothingCount + FallbackCount;

        internal AvatarPresetRoleSummary(int face, int bodyAndHands, int hair, int fallback, int standard, int physBone = 0, int limbClothing = 0)
        {
            FaceCount = face;
            BodyAndHandsCount = bodyAndHands;
            HairCount = hair;
            PhysBoneCount = physBone;
            LimbClothingCount = limbClothing;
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
        // Minimum ratio of multi-bone blended vertices with meaningful PhysBone influence (>= 0.05)
        // required for PhysBoneClothing so rigid dangling props (e.g. halos, rigid earrings) — even
        // when combined with unrelated blended cloth — fall through to standard Clothing/Rigid rather
        // than burning triangles under AutoDeforming.
        private const float BlendedSecondaryWeightThreshold = 0.05f;
        private const double MinBlendedPhysBoneRatio = 0.01d;
        // Minimum blended vertices spanning a humanoid knee (UpperLeg <-> LowerLeg) or elbow
        // (UpperArm <-> LowerArm) required to classify tight limb garments (tights, stockings,
        // pants, long sleeves) as LimbClothing so AutomaticJointProtection preserves bend loops.
        private const int MinLimbJointBlendedVertices = 20;
        private const int MinSmallMeshLimbJointVertices = 4;
        private const double MinSmallMeshLimbJointRatio = 0.05d;

        // World-space surface deviation targets (meters) and safe relative fraction clamps.
        private const float AggressiveOpenTargetMeters = 0.0010f;
        private const float AggressiveOpenMinFrac = 0.0010f;
        private const float AggressiveOpenMaxFrac = 0.0025f;
        private const float AggressivePhysBoneMaxFrac = 0.0015f;

        // Tighter bone-weight bounds for Aggressive Body and Aggressive/Extreme Hands so torso/limb
        // bends and curled gloves/paws keep smooth weight transitions without collapsing.
        private const float TightDeformationStrength = 1.0f;
        private const float TightDeformationMaxWeightDistance = 0.15f;
        private const float TightDeformationMaxDiscardedWeight = 0.05f;
        private const float AggressiveHandsMaxSurfaceDeviation = 0.0006f;
        private const float ExtremeHandsMaxSurfaceDeviation = 0.0008f;

        private const float ExtremeOpenTargetMeters = 0.0030f;
        private const float ExtremeOpenMinFrac = 0.0020f;
        private const float ExtremeOpenMaxFrac = 0.0050f;

        private const float ExtremeHairTargetMeters = 0.0015f;
        private const float ExtremeHairMinFrac = 0.0012f;
        private const float ExtremeHairMaxFrac = 0.0020f;

        private const float ExtremeMaskedBodyCap = 0.0015f;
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

        // Explicit non-hair accessories that often live inside hair prefabs and should not inherit
        // AvatarMeshRole.Hair solely from an ancestor container name.
        private static readonly string[] NonHairAccessorySubstrings =
        {
            "earring", "pierce", "ribbon", "halo", "crown", "glasses", "choker", "necklace",
            "イヤリング", "ピアス", "ピン", "リボン", "ヘイロー",
        };

        private static readonly string[] PrimaryFootwearOrGarmentTokens =
        {
            "shoe", "shoes", "boot", "boots", "sneaker", "heel", "heels", "sandal", "sandals",
            "slipper", "slippers", "footwear", "collar", "loafers", "loafer",
            "靴", "ブーツ", "スニーカー", "シューズ", "ヒール", "サンダル",
        };

        private static readonly HashSet<string> NonHairAccessoryWordTokens = new(StringComparer.Ordinal)
        {
            "pin", "pins", "clip", "clips", "bow", "bows", "hat", "hats",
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
            int face = 0, bodyHands = 0, hair = 0, physBone = 0, limbClothing = 0, fallback = 0, standard = 0;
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
                    case AvatarMeshRole.LimbClothing: limbClothing++; break;
                    case AvatarMeshRole.FallbackProtected: fallback++; break;
                    default: standard++; break;
                }
            }
            return new AvatarPresetRoleSummary(face, bodyHands, hair, fallback, standard, physBone, limbClothing);
        }

        internal static AvatarMeshRole ApplyToEntry(
            PresetContext context,
            MeshiaCascadingAvatarMeshSimplifier component,
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            AvatarProtectionLevel level)
        {
            var renderer = entry.GetTargetRenderer(component);
            var role = ClassifyRenderer(context, renderer);
            var isAnatomicalBody = role == AvatarMeshRole.Face && IsAnatomicalBodyRenderer(context, renderer);
            var allFaceProtected = AreAllFaceSubmeshesProtected(context, renderer, role, entry);
            if (level == AvatarProtectionLevel.Extreme &&
                role == AvatarMeshRole.Face &&
                !entry.Enabled &&
                !entry.Fixed &&
                entry.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem &&
                entry.IsValid(component) &&
                RendererUtility.GetMesh(renderer)?.blendShapeCount > 0)
            {
                entry.Enabled = true;
            }
            ComputeEntryPreset(entry, renderer, role, level, isAnatomicalBody, allFaceProtected, out var options, out var jointBones);
            entry.DisableProtections = false;
            entry.AllowBelowProtectionFloor = false;
            entry.ProtectionCycleBackup = default;
            entry.Options = options;
            entry.PreserveJointTransitionsBones = jointBones;
            return role;
        }

        private static bool AreAllFaceSubmeshesProtected(
            PresetContext context,
            Renderer? renderer,
            AvatarMeshRole role,
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry)
        {
            if (role != AvatarMeshRole.Face || renderer == null) return false;
            var analysis = FaceSubmeshDetector.Analyze(context, renderer);
            return FaceSubmeshDetector.AreAllFaceSubmeshesProtected(entry, in analysis);
        }

        internal static int DetectActiveLevelCallCount;
        internal static int ClassifyRendererCallCount;

        internal static AvatarProtectionLevel? DetectActiveLevel(
            MeshiaCascadingAvatarMeshSimplifier component,
            AvatarProtectionLevel? preferredOnTie = null)
        {
            if (component == null || component.Entries == null || component.Entries.Count == 0) return null;
            return DetectActiveLevel(component, CreateContext(component), preferredOnTie);
        }

        internal static AvatarProtectionLevel? DetectActiveLevel(
            MeshiaCascadingAvatarMeshSimplifier component,
            PresetContext context,
            AvatarProtectionLevel? preferredOnTie = null)
        {
            if (component == null || component.Entries == null || component.Entries.Count == 0) return null;
            DetectActiveLevelCallCount++;
            var validEntries = new List<(MeshiaCascadingAvatarMeshSimplifierRendererEntry Entry, Renderer? Renderer, AvatarMeshRole Role, bool IsAnatomicalBody, bool AllFaceProtected)>();
            foreach (var entry in component.Entries)
            {
                if (!entry.IsValid(component)) continue;
                if (entry.DisableProtections || entry.AllowBelowProtectionFloor) return null;
                var renderer = entry.GetTargetRenderer(component);
                var role = ClassifyRenderer(context, renderer);
                validEntries.Add((
                    entry,
                    renderer,
                    role,
                    role == AvatarMeshRole.Face && IsAnatomicalBodyRenderer(context, renderer),
                    AreAllFaceSubmeshesProtected(context, renderer, role, entry)));
            }
            if (validEntries.Count == 0) return null;

            bool Matches(AvatarProtectionLevel level)
            {
                for (var i = 0; i < validEntries.Count; i++)
                {
                    var item = validEntries[i];
                    ComputeEntryPreset(item.Entry, item.Renderer, item.Role, level, item.IsAnatomicalBody, item.AllFaceProtected, out var expectedOptions, out var expectedJoints);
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
            => role is AvatarMeshRole.FallbackProtected or AvatarMeshRole.Face or AvatarMeshRole.Body or AvatarMeshRole.Hands or AvatarMeshRole.Hair or AvatarMeshRole.PhysBoneClothing or AvatarMeshRole.LimbClothing;

        internal static void ComputeEntryPreset(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            Renderer? renderer,
            AvatarMeshRole role,
            AvatarProtectionLevel level,
            out MeshSimplifierOptions options,
            out ulong jointBones)
            => ComputeEntryPreset(entry, renderer, role, level, isAnatomicalBody: false, allFaceSubmeshesProtected: false, out options, out jointBones);

        internal static void ComputeEntryPreset(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            Renderer? renderer,
            AvatarMeshRole role,
            AvatarProtectionLevel level,
            bool isAnatomicalBody,
            bool allFaceSubmeshesProtected,
            out MeshSimplifierOptions options,
            out ulong jointBones)
        {
            var enableFacialBlendShapeProtection = role == AvatarMeshRole.Face &&
                !allFaceSubmeshesProtected &&
                RendererUtility.GetMesh(renderer)?.blendShapeCount > 0;

            if (level == AvatarProtectionLevel.Conservative)
            {
                options = MeshSimplifierOptions.ConservativeAvatar;
                if (role == AvatarMeshRole.Hair)
                    options.FaQem.PreserveHairStrands = true;
                if (enableFacialBlendShapeProtection)
                    options.FaQem.PreserveFacialBlendShapes = true;
                jointBones = MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultJointBones;
                return;
            }

            options = MeshSimplifierOptions.ExtremeAvatar;
            if (role == AvatarMeshRole.Hair)
                options.FaQem.PreserveHairStrands = true;
            if (enableFacialBlendShapeProtection)
                options.FaQem.PreserveFacialBlendShapes = true;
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

            var isBodyDeformation = role == AvatarMeshRole.Body || (role == AvatarMeshRole.Face && isAnatomicalBody);
            if (isBodyDeformation && level == AvatarProtectionLevel.Aggressive)
            {
                options.SkinningProtection.Strength = TightDeformationStrength;
                options.SkinningProtection.MaxWeightDistance = TightDeformationMaxWeightDistance;
                options.SkinningProtection.MaxDiscardedWeight = TightDeformationMaxDiscardedWeight;
                return;
            }

            if (role == AvatarMeshRole.Hands)
            {
                options.SkinningProtection.Strength = TightDeformationStrength;
                options.SkinningProtection.MaxWeightDistance = TightDeformationMaxWeightDistance;
                options.SkinningProtection.MaxDiscardedWeight = TightDeformationMaxDiscardedWeight;
                options.FaQem.MaxSurfaceDeviation = level == AvatarProtectionLevel.Aggressive
                    ? AggressiveHandsMaxSurfaceDeviation
                    : ExtremeHandsMaxSurfaceDeviation;
                if (level == AvatarProtectionLevel.Aggressive) return;
            }

            if (role is AvatarMeshRole.PhysBoneClothing or AvatarMeshRole.LimbClothing && level == AvatarProtectionLevel.Aggressive)
            {
                // Keep world-scaled ~1 mm surface deviation on swaying PhysBone and limb-bending
                // (knee/elbow) clothing under Aggressive (capped below Extreme's ceiling so Aggressive
                // is never looser than Extreme on small meshes) while retaining AutoDeforming weight
                // and automatic knee/elbow/wrist/ankle joint-transition protection.
                options.FaQem.MaxSurfaceDeviation = ComputeWorldScaledDeviation(
                    renderer, AggressiveOpenTargetMeters, AggressiveOpenMinFrac, AggressivePhysBoneMaxFrac);
                return;
            }

            if (level != AvatarProtectionLevel.Extreme) return;

            if (HasConfiguredProtectedArea(entry))
            {
                // When the user explicitly enabled a protected mesh and locked its sensitive area with
                // a configured mask, allow Extreme's looser deviation on the unlocked portion while
                // capping Body (including all-in-one single-Body face+body meshes) at 0.0015 (keeping
                // torso/thigh contours intact under masks) and Face/Hair/Hands/PhysBone/LimbClothing/Fallback at 0.0020.
                options.FaQem.MaxSurfaceDeviation = isBodyDeformation
                    ? ExtremeMaskedBodyCap
                    : ExtremeMaskedProtectedCap;
            }
            else if (role is AvatarMeshRole.Hair or AvatarMeshRole.PhysBoneClothing or AvatarMeshRole.LimbClothing)
            {
                // Modestly relax unmasked Hair, PhysBone, and limb-bending clothing under Extreme while
                // keeping AutoDeforming weight, border, and knee/elbow joint guards active.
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
                             mask.BlendShapeNames != null && mask.BlendShapeNames.Any(n => !string.IsNullOrWhiteSpace(n))) ||
                            (mask.BlendShapeMode == BlendShapeProtectionMode.NameFilter &&
                             DecimationMasks.HasFilterTokens(mask.BlendShapeFilter)))
                            return true;
                        break;
                    case DecimationMaskKind.MaterialSlots:
                        if (mask.MaterialSlotIndices != null && mask.MaterialSlotIndices.Count > 0) return true;
                        break;
                    case DecimationMaskKind.BoneWeights:
                        if ((mask.BoneWeightMode == BoneWeightProtectionMode.Selected &&
                             mask.BoneNames != null && mask.BoneNames.Any(n => !string.IsNullOrWhiteSpace(n))) ||
                            (mask.BoneWeightMode == BoneWeightProtectionMode.NameFilter &&
                             DecimationMasks.HasFilterTokens(mask.BoneNameFilter)))
                            return true;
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
            ClassifyRendererCallCount++;
            if (renderer == null) return AvatarMeshRole.FallbackProtected;
            var mesh = RendererUtility.GetMesh(renderer);
            if (mesh == null) return AvatarMeshRole.FallbackProtected;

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
            var humanMapping = boneCount > 0 ? new int[boneCount] : Array.Empty<int>();
            var isHandBone = boneCount > 0 ? new bool[boneCount] : Array.Empty<bool>();
            var isFingerBone = boneCount > 0 ? new bool[boneCount] : Array.Empty<bool>();
            var isUnderHead = boneCount > 0 ? new bool[boneCount] : Array.Empty<bool>();
            var isPhysBone = boneCount > 0 ? new bool[boneCount] : Array.Empty<bool>();
            var limbMask = boneCount > 0 ? new byte[boneCount] : Array.Empty<byte>();

            for (var i = 0; i < boneCount; i++)
            {
                var raw = bones![i];
                var mapped = AutomaticJointProtection.ResolveMappedBone(raw, context.ClothingBoneMap);
                if (mapped != null && context.HumanoidByTransform.TryGetValue(mapped, out var hb))
                {
                    humanMapping[i] = (int)hb;
                    if ((MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones & (1ul << (int)hb)) != 0)
                    {
                        isHandBone[i] = true;
                        if (hb != HumanBodyBones.LeftHand && hb != HumanBodyBones.RightHand)
                            isFingerBone[i] = true;
                    }
                    limbMask[i] = hb switch
                    {
                        HumanBodyBones.LeftUpperLeg => 0x01,
                        HumanBodyBones.LeftLowerLeg => 0x02,
                        HumanBodyBones.RightUpperLeg => 0x04,
                        HumanBodyBones.RightLowerLeg => 0x08,
                        HumanBodyBones.LeftUpperArm => 0x10,
                        HumanBodyBones.LeftLowerArm => 0x20,
                        HumanBodyBones.RightUpperArm => 0x40,
                        HumanBodyBones.RightLowerArm => 0x80,
                        _ => 0,
                    };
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
            var blendedPhysBoneVertices = 0;
            var limbJointBlendedVertices = 0;
            var offset = 0;

            for (var v = 0; v < vertexCount; v++)
            {
                var count = bonesPerVertex[v];
                if (offset + count > weights.Length) return AvatarMeshRole.FallbackProtected;
                var dominantIndex = -1;
                var dominantWeight = -1f;
                var secondWeight = 0f;
                var vertexHasHand = false;
                var headWeight = 0f;
                var physBoneWeight = 0f;
                byte vertexLimbMask = 0;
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
                        if (dominantWeight > secondWeight) secondWeight = dominantWeight;
                        dominantWeight = bw.weight;
                        dominantIndex = bw.boneIndex;
                    }
                    else if (bw.weight > secondWeight)
                    {
                        secondWeight = bw.weight;
                    }
                    if (isHandBone[bw.boneIndex]) vertexHasHand = true;
                    if (isUnderHead[bw.boneIndex]) headWeight += bw.weight;
                    if (isPhysBone[bw.boneIndex]) physBoneWeight += bw.weight;
                    if (bw.weight >= BlendedSecondaryWeightThreshold) vertexLimbMask |= limbMask[bw.boneIndex];
                }
                if (vertexHasHand) anyHandVertices++;
                if (headWeight >= 0.5f) headVertices++;
                if (physBoneWeight >= BlendedSecondaryWeightThreshold && secondWeight >= BlendedSecondaryWeightThreshold)
                    blendedPhysBoneVertices++;
                if ((vertexLimbMask & 0x03) == 0x03 || (vertexLimbMask & 0x0C) == 0x0C ||
                    (vertexLimbMask & 0x30) == 0x30 || (vertexLimbMask & 0xC0) == 0xC0)
                    limbJointBlendedVertices++;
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
                (double)domPhysBoneVertices / vertexCount >= DominantPhysBoneThreshold &&
                (double)blendedPhysBoneVertices / vertexCount >= MinBlendedPhysBoneRatio)
                return AvatarMeshRole.PhysBoneClothing;

            if (usedBones.Count >= 2 && vertexCount > 0 &&
                (limbJointBlendedVertices >= MinLimbJointBlendedVertices ||
                 (limbJointBlendedVertices >= MinSmallMeshLimbJointVertices &&
                  (double)limbJointBlendedVertices / vertexCount >= MinSmallMeshLimbJointRatio)))
                return AvatarMeshRole.LimbClothing;

            return usedBones.Count >= 2 ? AvatarMeshRole.Clothing : AvatarMeshRole.Rigid;
        }

        /// <summary>
        /// Applies initial face-mesh configuration on a newly added or reset entry:
        /// enables <see cref="FaQemOptions.PreserveFacialBlendShapes"/> when the face mesh has blendshapes,
        /// and on mixed face+attachment meshes (e.g. face + ears/halo) auto-enables simplification while
        /// adding a <see cref="DecimationMaskKind.MaterialSlots"/> mask for detected face slots if no
        /// protected areas are configured yet. Never overwrites existing user-authored masks.
        /// </summary>
        internal static bool ApplyInitialFaceConfiguration(
            PresetContext context,
            MeshiaCascadingAvatarMeshSimplifier component,
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry)
        {
            if (entry == null) return false;
            var renderer = entry.GetTargetRenderer(component);
            if (renderer == null) return false;
            var mesh = RendererUtility.GetMesh(renderer);
            if (mesh == null) return false;

            var role = ClassifyRenderer(context, renderer);
            if (role != AvatarMeshRole.Face) return false;

            var analysis = FaceSubmeshDetector.Analyze(context, renderer);
            if (analysis.IsMixedMesh)
            {
                entry.ProtectedAreas ??= new List<DecimationMask>();
                if (entry.ProtectedAreas.Count == 0)
                {
                    entry.ProtectedAreas.Add(new DecimationMask
                    {
                        Enabled = true,
                        Kind = DecimationMaskKind.MaterialSlots,
                        MaterialSlotIndices = new List<int>(analysis.FaceSubmeshIndices),
                    });
                }
                if (FaceSubmeshDetector.AreAllFaceSubmeshesProtected(entry, in analysis))
                {
                    entry.Enabled = true;
                    return true;
                }
            }

            // Enable experimental facial blendshape protection only when detected face submeshes
            // are not already fully locked by MaterialSlots ProtectedAreas.
            if (mesh.blendShapeCount > 0 && !FaceSubmeshDetector.AreAllFaceSubmeshesProtected(entry, in analysis))
            {
                var faQem = entry.Options.FaQem.Effective;
                if (!faQem.PreserveFacialBlendShapes)
                {
                    faQem.PreserveFacialBlendShapes = true;
                    entry.Options.FaQem = faQem;
                }
            }

            if (analysis.IsMixedMesh)
            {
                // Fail closed: never leave a mixed face mesh auto-enabled on initial setup/Reset
                // while existing user ProtectedAreas leave detected face slots exposed.
                entry.Enabled = false;
            }
            return false;
        }

        /// <summary>
        /// Returns true when a skinned renderer spans an anatomical humanoid body (torso + limbs),
        /// including all-in-one single-Body avatars classified as <see cref="AvatarMeshRole.Face"/>.
        /// </summary>
        internal static bool IsAnatomicalBodyRenderer(PresetContext context, Renderer? renderer)
        {
            if (context == null || renderer is not SkinnedMeshRenderer skin) return false;
            var mesh = RendererUtility.GetMesh(skin);
            if (mesh == null) return false;
            var bones = skin.bones;
            if (bones == null || bones.Length == 0) return false;
            using var bonesPerVertex = mesh.GetBonesPerVertex();
            using var weights = mesh.GetAllBoneWeights();
            if (bonesPerVertex.Length != mesh.vertexCount) return false;

            var humanMapping = new int[bones.Length];
            for (var i = 0; i < bones.Length; i++)
            {
                var mapped = AutomaticJointProtection.ResolveMappedBone(bones[i], context.ClothingBoneMap);
                humanMapping[i] = mapped != null && context.HumanoidByTransform.TryGetValue(mapped, out var hb)
                    ? (int)hb
                    : (int)HumanBodyBones.LastBone;
            }
            return HumanoidSkinningCoverage.Evaluate(humanMapping, bonesPerVertex, weights).IsAnatomicalBody;
        }

        /// <summary>
        /// Classifies a renderer's role for Auto Adjust budget weighting, promoting primary single-bone
        /// garments such as shoes/boots out of low-priority decorative Rigid props, and treating mixed
        /// face meshes whose detected face slots are all masked as <see cref="AvatarMeshRole.Body"/>
        /// (when anatomical full-body) or <see cref="AvatarMeshRole.Hair"/> so unprotected attachments
        /// share reduction weight fairly.
        /// </summary>
        internal static AvatarMeshRole ClassifyBudgetRole(
            PresetContext context,
            Renderer? renderer,
            MeshiaCascadingAvatarMeshSimplifierRendererEntry? entry)
        {
            var role = ClassifyBudgetRole(context, renderer);
            if (role == AvatarMeshRole.Face && renderer != null && entry != null)
            {
                var analysis = FaceSubmeshDetector.Analyze(context, renderer);
                if (analysis.IsMixedMesh && FaceSubmeshDetector.AreAllFaceSubmeshesProtected(entry, in analysis))
                    return IsAnatomicalBodyRenderer(context, renderer) ? AvatarMeshRole.Body : AvatarMeshRole.Hair;
            }
            return role;
        }

        /// <summary>
        /// Classifies a renderer's role for Auto Adjust budget weighting, promoting primary single-bone
        /// garments such as shoes/boots out of low-priority decorative Rigid props.
        /// </summary>
        internal static AvatarMeshRole ClassifyBudgetRole(PresetContext context, Renderer? renderer)
        {
            var role = ClassifyRenderer(context, renderer);
            if (role != AvatarMeshRole.Rigid || renderer == null)
            {
                return role;
            }

            var mesh = RendererUtility.GetMesh(renderer);
            var meshName = mesh != null ? mesh.name : string.Empty;
            if (HasNonHairAccessoryName(renderer.name) || HasNonHairAccessoryName(meshName))
            {
                return AvatarMeshRole.Rigid;
            }

            if (HasPrimaryFootwearOrGarmentName(renderer.name) || HasPrimaryFootwearOrGarmentName(meshName))
            {
                return AvatarMeshRole.Clothing;
            }

            return AvatarMeshRole.Rigid;
        }

        /// <summary>Higher weight receives a larger share when spending spare triangles below budget.</summary>
        internal static double GetIncreaseBudgetMultiplier(AvatarMeshRole role) => role switch
        {
            AvatarMeshRole.Face or AvatarMeshRole.Body or AvatarMeshRole.Hands => 4.0d,
            AvatarMeshRole.Hair or AvatarMeshRole.PhysBoneClothing or AvatarMeshRole.LimbClothing => 2.5d,
            AvatarMeshRole.Clothing or AvatarMeshRole.FallbackProtected => 1.5d,
            AvatarMeshRole.Rigid => 0.2d,
            _ => 1.0d,
        };

        /// <summary>Higher weight yields triangles earlier when reducing to fit within budget.</summary>
        internal static double GetReductionBudgetMultiplier(AvatarMeshRole role) => role switch
        {
            AvatarMeshRole.Rigid => 3.0d,
            AvatarMeshRole.Clothing or AvatarMeshRole.FallbackProtected => 1.5d,
            AvatarMeshRole.Hair or AvatarMeshRole.PhysBoneClothing or AvatarMeshRole.LimbClothing => 0.9d,
            AvatarMeshRole.Face or AvatarMeshRole.Body or AvatarMeshRole.Hands => 0.5d,
            _ => 1.0d,
        };

        internal static string GetBudgetPriorityTierKey(AvatarMeshRole role) => role switch
        {
            AvatarMeshRole.Face or AvatarMeshRole.Body or AvatarMeshRole.Hands => "Highest priority",
            AvatarMeshRole.Hair or AvatarMeshRole.PhysBoneClothing or AvatarMeshRole.LimbClothing => "High priority",
            AvatarMeshRole.Clothing or AvatarMeshRole.FallbackProtected => "Standard priority",
            AvatarMeshRole.Rigid => "Low priority",
            _ => "Standard priority",
        };

        internal static string GetRoleDisplayKey(AvatarMeshRole role) => role switch
        {
            AvatarMeshRole.Face => "Face",
            AvatarMeshRole.Body => "Body",
            AvatarMeshRole.Hands => "Hands",
            AvatarMeshRole.Hair => "Hair",
            AvatarMeshRole.PhysBoneClothing => "PhysBone clothing",
            AvatarMeshRole.LimbClothing => "Limb clothing",
            AvatarMeshRole.Clothing => "Clothing",
            AvatarMeshRole.Rigid => "Rigid accessory",
            _ => "Protected",
        };

        private static bool HasPrimaryFootwearOrGarmentName(string? name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            var lower = name!.ToLowerInvariant();
            for (var i = 0; i < PrimaryFootwearOrGarmentTokens.Length; i++)
            {
                if (lower.Contains(PrimaryFootwearOrGarmentTokens[i])) return true;
            }
            return false;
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

            // Inspect ancestor prefab/container names strictly below the avatar root, except when
            // the renderer or mesh explicitly names a non-hair accessory (e.g. earrings, pins,
            // halos, ribbons packaged inside a hair prefab).
            if (!HasNonHairAccessoryName(renderer.name) && !HasNonHairAccessoryName(mesh.name))
            {
                var parent = renderer.transform.parent;
                while (parent != null && parent != context.Root.transform)
                {
                    if (IsHair(parent.name)) return true;
                    parent = parent.parent;
                }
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

        internal static string Normalize(string name)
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

        private static bool HasNonHairAccessoryName(string name)
        {
            var norm = Normalize(name);
            if (norm.Length == 0) return false;
            for (var i = 0; i < NonHairAccessorySubstrings.Length; i++)
                if (norm.Contains(NonHairAccessorySubstrings[i])) return true;

            // Match short English accessory tokens on identifier/camelCase boundaries so words like
            // "pink", "rainbow", "shatter", or "eclipse" never block legitimate hair inheritance.
            var start = -1;
            for (var i = 0; i <= name.Length; i++)
            {
                var isLetter = i < name.Length && char.IsLetter(name[i]);
                if (!isLetter)
                {
                    if (start >= 0 && IsNonHairAccessoryWord(name, start, i - start))
                        return true;
                    start = -1;
                    continue;
                }

                if (start < 0)
                {
                    start = i;
                    continue;
                }

                var prev = name[i - 1];
                var curr = name[i];
                var camelBoundary = (char.IsLower(prev) && char.IsUpper(curr)) ||
                    (char.IsUpper(prev) && char.IsUpper(curr) && i + 1 < name.Length && char.IsLower(name[i + 1]));
                if (camelBoundary)
                {
                    if (IsNonHairAccessoryWord(name, start, i - start))
                        return true;
                    start = i;
                }
            }
            return false;
        }

        private static bool IsNonHairAccessoryWord(string source, int start, int length)
        {
            if (length < 3 || length > 5) return false;
            return NonHairAccessoryWordTokens.Contains(source.Substring(start, length).ToLowerInvariant());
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
