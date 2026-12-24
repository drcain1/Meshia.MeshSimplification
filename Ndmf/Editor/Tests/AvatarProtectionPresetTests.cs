#if ENABLE_MODULAR_AVATAR
using System.Collections.Generic;
using System.Linq;
using MeshiaKai.MeshSimplification.Editor.Localization;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using nadena.dev.ndmf.preview;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public class AvatarProtectionPresetTests
    {
        private int previousDisablePreviewDepth;

        [SetUp]
        public void SetUp()
        {
            previousDisablePreviewDepth = NDMFPreview.DisablePreviewDepth;
            NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth + 1;
        }

        [TearDown]
        public void TearDown()
        {
            NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth;
        }

        [TestCase("Outfit", "Chest", false)]
        [TestCase("Hair_front", "Chest", true)]
        [TestCase("Outfit", "Hair_root", true)]
        [TestCase("髪", "頭", true)]
        [TestCase("Body_base", "Hand.L", true)]
        [TestCase("Glove", "Thumb Proximal.L", true)]
        [TestCase("Outfit", "Upper_arm.L", false)]
        [TestCase("Body", "Head", true)]
        [TestCase("Face", "Head", true)]
        public void AggressiveDetectionUsesNamesAndPositiveWeights(string rendererName, string usedBoneName, bool expected)
        {
            var root = new GameObject(rendererName);
            var used = new GameObject(usedBoneName); used.transform.SetParent(root.transform);
            var unused = new GameObject("Hand.R"); unused.transform.SetParent(root.transform);
            var mesh = new Mesh { name = "Test mesh", vertices = new[] { Vector3.zero, Vector3.up, Vector3.right },
                triangles = new[] { 0, 1, 2 }, bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity },
                boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 3).ToArray() };
            var skin = root.AddComponent<SkinnedMeshRenderer>(); skin.sharedMesh = mesh;
            skin.bones = new[] { used.transform, unused.transform };
            try
            {
                Assert.AreEqual(expected, AvatarProtectionPreset.NeedsProtection(skin,
                    new HashSet<Transform> { unused.transform }, new HashSet<string> { "handr" }));
                Assert.IsTrue(AvatarProtectionPreset.NeedsProtection(skin,
                    new HashSet<Transform> { used.transform }, new HashSet<string>()), "Actual humanoid mappings work with arbitrary bone names.");
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        [TestCase(false, "ja", "中")]
        [TestCase(false, "en", "Aggressive")]
        [TestCase(true, "ja", "強")]
        [TestCase(true, "en", "Extreme")]
        public void ReductionPresetPreservesAllocationsAndSupportsUndo(bool extreme, string language, string label)
        {
            var locale = LocalizationProvider.CurrentLocale;
            var root = new GameObject("Preset avatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            foreach (var name in new[] { "Hair_front", "Outfit", "Body" })
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = name; cube.transform.SetParent(root.transform);
            }
            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false; component.RefreshEntries();
            UnityEditor.Editor inspector = null;
            try
            {
                foreach (var entry in component.Entries)
                {
                    entry.Algorithm = MeshiaCascadingSimplificationAlgorithm.BlenderDecimate;
                    entry.TargetTriangleCount = 7; entry.Fixed = true;
                    entry.DisableProtections = true;
                    entry.PreserveJointTransitionsBones = 0;
                    Assert.AreEqual(SkinningProtectionPolicy.Off, entry.Options.SkinningProtection.Policy);
                }
                Assert.IsFalse(component.Entries[2].Enabled);
                inspector = UnityEditor.Editor.CreateEditor(component);
                LocalizationProvider.CurrentLocale = language;
                var ui = inspector.CreateInspectorGUI();
                var button = ui.Q<Button>(extreme ? "ExtremeDefaultsButton" : "AggressiveDefaultsButton");
                Assert.AreEqual(label, button.text);
                var before = EditorJsonUtility.ToJson(component);
                Undo.IncrementCurrentGroup();
                typeof(Clickable).GetMethod("SimulateSingleClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(button.clickable, new object[] { null, 0 });
                var protectedOptions = MeshSimplifierOptions.ExtremeAvatar;
                var hairOptions = protectedOptions;
                hairOptions.FaQem.PreserveHairStrands = true;
                if (extreme) hairOptions.FaQem.MaxSurfaceDeviation = .0012f;
                var geometryOptions = protectedOptions;
                geometryOptions.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                geometryOptions.SkinningProtection.Enabled = false;
                geometryOptions.SkinningProtection.PreserveJointTransitions = false;
                if (extreme) geometryOptions.FaQem.MaxSurfaceDeviation = .002f;
                Assert.AreEqual(hairOptions, component.Entries[0].Options);
                Assert.AreEqual(geometryOptions, component.Entries[1].Options);
                Assert.AreEqual(protectedOptions, component.Entries[2].Options);
                Assert.IsFalse(component.Entries[2].Enabled, "A preset must not enable an excluded face.");
                Assert.IsTrue(button.ClassListContains("active-preset"), "Applied preset button must be highlighted.");
                var summaryLabel = ui.Q<Label>("PresetSummaryLabel");
                Assert.IsNotNull(summaryLabel);
                Assert.AreEqual(DisplayStyle.Flex, summaryLabel.style.display.value);
                StringAssert.Contains(label, summaryLabel.text);
                foreach (var entry in component.Entries)
                {
                    Assert.AreEqual(7, entry.TargetTriangleCount);
                    Assert.IsTrue(entry.Fixed);
                    Assert.AreEqual(MeshiaCascadingSimplificationAlgorithm.BlenderDecimate, entry.Algorithm);
                    Assert.IsFalse(entry.DisableProtections);
                    if (entry.Options.SkinningProtection.PreserveJointTransitions)
                    {
                        Assert.AreEqual(MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones, entry.PreserveJointTransitionsBones,
                            "Reduction presets keep finger/palm transitions via DefaultHandBones while elbows, knees, wrists, and ankles use exact automatic pairs.");
                    }
                    else
                    {
                        Assert.AreEqual(MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultJointBones, entry.PreserveJointTransitionsBones);
                    }
                    Assert.IsTrue(entry.Options.PreserveBorderEdges);
                    Assert.IsTrue(entry.Options.FaQem.PreserveAttributeSeams);
                    Assert.IsTrue(entry.Options.FaQem.ExperimentalUvEnabled);
                }
                Undo.FlushUndoRecordObjects(); Undo.PerformUndo();
                Assert.AreEqual(before, EditorJsonUtility.ToJson(component));
            }
            finally
            {
                Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(root); LocalizationProvider.CurrentLocale = locale;
            }
        }

        [Test]
        public void ChangingPresetBackRestoresTighterLimitsWithoutChangingAllocations()
        {
            var root = new GameObject("Preset progression", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            foreach (var name in new[] { "Outfit", "Hair_front" })
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = name;
                cube.transform.SetParent(root.transform);
            }
            var holder = new GameObject("Settings");
            holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            try
            {
                foreach (var entry in component.Entries)
                {
                    entry.TargetTriangleCount = 7;
                    entry.Fixed = true;
                }
                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.AreEqual(.002f, component.Entries[0].Options.FaQem.MaxSurfaceDeviation);
                Assert.AreEqual(.0012f, component.Entries[1].Options.FaQem.MaxSurfaceDeviation);
                Assert.IsTrue(component.Entries[1].Options.SkinningProtection.PreserveJointTransitions);

                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Aggressive);
                Assert.AreEqual(.001f, component.Entries[0].Options.FaQem.MaxSurfaceDeviation);
                Assert.AreEqual(.001f, component.Entries[1].Options.FaQem.MaxSurfaceDeviation);
                Assert.AreEqual(SkinningProtectionPolicy.Off, component.Entries[0].Options.SkinningProtection.Policy);

                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Conservative);
                var expectedOutfitConservative = MeshSimplifierOptions.ConservativeAvatar;
                var expectedHairConservative = MeshSimplifierOptions.ConservativeAvatar;
                expectedHairConservative.FaQem.PreserveHairStrands = true;
                Assert.AreEqual(expectedOutfitConservative, component.Entries[0].Options);
                Assert.AreEqual(expectedHairConservative, component.Entries[1].Options);
                foreach (var entry in component.Entries)
                {
                    Assert.AreEqual(MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultJointBones, entry.PreserveJointTransitionsBones);
                    Assert.AreEqual(7, entry.TargetTriangleCount);
                    Assert.IsTrue(entry.Fixed);
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void ExtremeRelaxesLimitsWithoutDisablingGeometryGuardsOrChangingDefaults()
        {
            var originalDefaults = MeshSimplifierOptions.Default;
            var originalInitial = MeshSimplifierOptions.AvatarInitial;
            var options = MeshSimplifierOptions.ExtremeAvatar;
            Assert.AreEqual(.25f, options.SkinningProtection.Strength);
            Assert.AreEqual(.25f, options.SkinningProtection.MaxWeightDistance);
            Assert.AreEqual(.1f, options.SkinningProtection.MaxDiscardedWeight);
            Assert.IsTrue(options.SkinningProtection.Resolve(true).Enabled);
            Assert.IsTrue(options.SkinningProtection.PreserveJointTransitions);
            Assert.AreEqual(.001f, options.FaQem.MaxSurfaceDeviation);
            Assert.AreEqual(.0005f, MeshSimplifierOptions.ConservativeAvatar.FaQem.MaxSurfaceDeviation);
            Assert.IsFalse(options.AllowUnsafeGeometry);
            Assert.IsTrue(options.PreserveBorderEdges);
            Assert.IsTrue(options.FaQem.PreserveAttributeSeams);
            Assert.AreEqual(.2f, options.FaQem.MinNormalDot);
            Assert.IsTrue(options.FaQem.ExperimentalUvEnabled);
            Assert.IsTrue(options.FaQem.ExperimentalJointUv);
            Assert.AreEqual(5000f, options.FaQem.ExperimentalUvWeight);
            Assert.DoesNotThrow(() => options.SkinningProtection.Validate());
            Assert.DoesNotThrow(() => options.FaQem.Validate());
            Assert.AreEqual(originalDefaults, MeshSimplifierOptions.Default);
            Assert.AreEqual(originalInitial, MeshSimplifierOptions.AvatarInitial);
            Assert.AreEqual(2f, MeshSimplifierOptions.ConservativeAvatar.SkinningProtection.Strength);
        }

        [Test]
        public void ExtremePresetRelaxesMaxDeviationOnExplicitlyMaskedBodyOnly()
        {
            var root = new GameObject("Masked Body preset test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            foreach (var name in new[] { "Body", "Face" })
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = name;
                cube.transform.SetParent(root.transform);
            }
            var holder = new GameObject("Settings");
            holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            try
            {
                var body = component.Entries[0];
                var face = component.Entries[1];
                body.Enabled = true;
                face.Enabled = true;
                body.ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.MaterialSlots,
                    MaterialSlotIndices = new List<int> { 0 },
                });

                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Aggressive);
                Assert.AreEqual(.001f, body.Options.FaQem.MaxSurfaceDeviation);
                Assert.AreEqual(.001f, face.Options.FaQem.MaxSurfaceDeviation);

                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.AreEqual(.002f, body.Options.FaQem.MaxSurfaceDeviation,
                    "Extreme should allow 2 mm deviation on unlocked parts of an explicitly masked Body.");
                Assert.AreEqual(.001f, face.Options.FaQem.MaxSurfaceDeviation,
                    "Unmasked Face must remain at 1 mm under Extreme.");

                body.ProtectedAreas[0].Enabled = false;
                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.AreEqual(.001f, body.Options.FaQem.MaxSurfaceDeviation,
                    "Disabling the mask must restore Body to the conservative 1 mm limit.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void SleeveCuffTouchDoesNotMisclassifyLongSleeveClothingAsHands()
        {
            var root = new GameObject("Sleeve cuff test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var chest = new GameObject("Chest"); chest.transform.SetParent(root.transform);
            var hand = new GameObject("Hand.L"); hand.transform.SetParent(root.transform);
            var earring = new GameObject("Earring_L"); earring.transform.SetParent(root.transform);

            Mesh MakeWeightedMesh(int totalVerts, int bone1Verts)
            {
                var verts = new Vector3[totalVerts];
                var bws = new BoneWeight[totalVerts];
                for (var i = 0; i < totalVerts; i++)
                {
                    verts[i] = new Vector3(i * 0.01f, (i % 3) * 0.01f, 0f);
                    bws[i] = i < bone1Verts
                        ? new BoneWeight { boneIndex0 = 1, weight0 = 1f }
                        : new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                }
                return new Mesh
                {
                    vertices = verts,
                    triangles = new[] { 0, 1, 2 },
                    bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity },
                    boneWeights = bws,
                };
            }

            var jacketGo = new GameObject("A_Jacket"); jacketGo.transform.SetParent(root.transform);
            var jacketSmr = jacketGo.AddComponent<SkinnedMeshRenderer>();
            var jacketMesh = MakeWeightedMesh(100, 8); // 8% hand cuff touch
            jacketSmr.sharedMesh = jacketMesh;
            jacketSmr.bones = new[] { chest.transform, hand.transform };

            var gloveGo = new GameObject("Golve"); gloveGo.transform.SetParent(root.transform);
            var gloveSmr = gloveGo.AddComponent<SkinnedMeshRenderer>();
            var gloveMesh = MakeWeightedMesh(100, 60); // 60% hand dominance
            gloveSmr.sharedMesh = gloveMesh;
            gloveSmr.bones = new[] { chest.transform, hand.transform };

            var accGo = new GameObject("Accessories"); accGo.transform.SetParent(root.transform);
            var accSmr = accGo.AddComponent<SkinnedMeshRenderer>();
            var accMesh = MakeWeightedMesh(20, 20); // 100% weighted to Earring_L (must NOT match "ring"!)
            accSmr.sharedMesh = accMesh;
            accSmr.bones = new[] { chest.transform, earring.transform };

            try
            {
                var context = new AvatarProtectionPreset.PresetContext(root);
                Assert.AreEqual(AvatarMeshRole.Clothing, AvatarProtectionPreset.ClassifyRenderer(context, jacketSmr),
                    "Long-sleeve jacket with 8% hand cuff weights must stay Clothing.");
                Assert.AreEqual(AvatarMeshRole.Hands, AvatarProtectionPreset.ClassifyRenderer(context, gloveSmr),
                    "Glove with 60% hand dominance must be classified as Hands.");
                Assert.AreEqual(AvatarMeshRole.Rigid, AvatarProtectionPreset.ClassifyRenderer(context, accSmr),
                    "Bone named Earring_L must not false-positive as a ring finger.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(jacketMesh);
                Object.DestroyImmediate(gloveMesh);
                Object.DestroyImmediate(accMesh);
            }
        }

        [Test]
        public void HairDetectionUsesAncestorPrefabsMaterialsAndExpandedKeywordsWithoutCatchingAvatarRoot()
        {
            // Avatar root itself contains "Hair" — must NOT pollute non-hair children!
            var root = new GameObject("Luchika_LowTwinHair_Avatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var outfit = GameObject.CreatePrimitive(PrimitiveType.Cube); outfit.name = "AisareRibbonKnit_3.HeadRibbon";
            outfit.transform.SetParent(root.transform);

            var hairPrefab = new GameObject("Shinano_Odangopony"); hairPrefab.transform.SetParent(root.transform);
            var bun = GameObject.CreatePrimitive(PrimitiveType.Cube); bun.name = "Bun"; bun.transform.SetParent(hairPrefab.transform);
            var back = GameObject.CreatePrimitive(PrimitiveType.Cube); back.name = "Back"; back.transform.SetParent(hairPrefab.transform);

            var matHairGo = GameObject.CreatePrimitive(PrimitiveType.Cube); matHairGo.name = "Strands";
            matHairGo.transform.SetParent(root.transform);
            var hairMat = new Material(Shader.Find("Standard")) { name = "Avatar_hair_mat" };
            matHairGo.GetComponent<MeshRenderer>().sharedMaterial = hairMat;

            try
            {
                var context = new AvatarProtectionPreset.PresetContext(root);
                Assert.AreEqual(AvatarMeshRole.Rigid, AvatarProtectionPreset.ClassifyRenderer(context, outfit.GetComponent<Renderer>()),
                    "Avatar root name containing Hair must not classify non-hair children as Hair.");
                Assert.AreEqual(AvatarMeshRole.Hair, AvatarProtectionPreset.ClassifyRenderer(context, bun.GetComponent<Renderer>()));
                Assert.AreEqual(AvatarMeshRole.Hair, AvatarProtectionPreset.ClassifyRenderer(context, back.GetComponent<Renderer>()));
                Assert.AreEqual(AvatarMeshRole.Hair, AvatarProtectionPreset.ClassifyRenderer(context, matHairGo.GetComponent<Renderer>()));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(hairMat);
            }
        }

        [Test]
        public void FaceDetectionRecognizesFacialBlendShapesEvenWhenRenamed()
        {
            var root = new GameObject("Renamed face test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var head = new GameObject("Head"); head.transform.SetParent(root.transform);
            var mesh = new Mesh
            {
                name = "CustomMesh",
                vertices = new[] { Vector3.zero, Vector3.up, Vector3.right },
                triangles = new[] { 0, 1, 2 },
                bindposes = new[] { Matrix4x4.identity },
                boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1f }, 3).ToArray(),
            };
            var delta = new[] { Vector3.zero, Vector3.zero, Vector3.zero };
            mesh.AddBlendShapeFrame("vrc.v_aa", 100f, delta, null, null);
            mesh.AddBlendShapeFrame("vrc.v_oh", 100f, delta, null, null);
            mesh.AddBlendShapeFrame("vrc.blink_left", 100f, delta, null, null);
            mesh.AddBlendShapeFrame("vrc.blink_right", 100f, delta, null, null);

            var faceGo = new GameObject("CustomHead"); faceGo.transform.SetParent(root.transform);
            var smr = faceGo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.bones = new[] { head.transform };

            try
            {
                var context = new AvatarProtectionPreset.PresetContext(root);
                // Even without a humanoid Animator, an unskinned SMR or a mesh with head mapping
                // checks Head bone; assign HeadBone directly via reflection or test unskinned SMR.
                var headField = typeof(AvatarProtectionPreset.PresetContext).GetField("HeadBone",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                headField.SetValue(context, head.transform);
                Assert.AreEqual(AvatarMeshRole.Face, AvatarProtectionPreset.ClassifyRenderer(context, smr));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ExtremeRelaxesAnyExplicitlyMaskedProtectedMeshAndIgnoresUnconfiguredMasks()
        {
            var root = new GameObject("Masked protected test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var hand = new GameObject("Hand.L"); hand.transform.SetParent(root.transform);
            var bodyMesh = new Mesh
            {
                name = "Luchika_Body",
                vertices = new[] { Vector3.zero, new Vector3(0, 1.7f, 0), new Vector3(0.4f, 0, 0) },
                triangles = new[] { 0, 1, 2 },
                bindposes = new[] { Matrix4x4.identity },
                boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1f }, 3).ToArray(),
            };
            var bodyGo = new GameObject("Luchika_Body"); bodyGo.transform.SetParent(root.transform);
            var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = bodyMesh;
            smr.bones = new[] { hand.transform };

            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            try
            {
                var entry = component.Entries[0];
                entry.Enabled = true;

                // Enabled but unconfigured mask (empty MaterialSlotIndices) must NOT trigger Extreme relaxation.
                // This fixture is weighted 100% to Hand.L (AvatarMeshRole.Hands), so unmasked Extreme keeps 0.0008.
                entry.ProtectedAreas.Add(new DecimationMask { Enabled = true, Kind = DecimationMaskKind.MaterialSlots });
                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.AreEqual(.0008f, entry.Options.FaQem.MaxSurfaceDeviation, 1e-6f,
                    "Unconfigured empty mask must not relax Extreme surface deviation.");

                // Configuring a valid material slot unlocks Extreme relaxation even when mesh is not named literally 'Body'.
                entry.ProtectedAreas[0].MaterialSlotIndices.Add(0);
                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.AreEqual(.002f, entry.Options.FaQem.MaxSurfaceDeviation,
                    "Configured mask on Luchika_Body must allow Extreme deviation on unlocked areas.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(bodyMesh);
            }
        }

        [Test]
        public void WorldScaledDeviationNormalizesSmallAndLargeMeshesWithinSafeClamps()
        {
            var root = new GameObject("World scale test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var ribbon = GameObject.CreatePrimitive(PrimitiveType.Cube); ribbon.name = "Me_Ribbon";
            ribbon.transform.SetParent(root.transform);
            ribbon.transform.localScale = Vector3.one * 0.1f; // world diag ~ 0.173 m

            var skirt = GameObject.CreatePrimitive(PrimitiveType.Cube); skirt.name = "Me_Skirt";
            skirt.transform.SetParent(root.transform);
            skirt.transform.localScale = Vector3.one * 0.35f; // world diag ~ 0.606 m

            var large = GameObject.CreatePrimitive(PrimitiveType.Cube); large.name = "Big_Coat";
            large.transform.SetParent(root.transform);
            large.transform.localScale = Vector3.one * 1.2f; // world diag ~ 2.08 m

            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            try
            {
                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Aggressive);
                Assert.AreEqual(0.0025f, component.Entries[0].Options.FaQem.MaxSurfaceDeviation, 1e-6f, "Small ribbon clamps to Aggressive max.");
                Assert.Greater(component.Entries[1].Options.FaQem.MaxSurfaceDeviation, 0.0014f, "Medium skirt scales up from 0.001.");
                Assert.Less(component.Entries[1].Options.FaQem.MaxSurfaceDeviation, 0.0020f);
                Assert.AreEqual(0.0010f, component.Entries[2].Options.FaQem.MaxSurfaceDeviation, 1e-6f, "Large coat clamps to Aggressive min.");

                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.AreEqual(0.0050f, component.Entries[0].Options.FaQem.MaxSurfaceDeviation, 1e-6f, "Small ribbon clamps to Extreme max.");
                Assert.Greater(component.Entries[1].Options.FaQem.MaxSurfaceDeviation, 0.0030f, "Medium skirt scales cleanly under Extreme.");
                Assert.AreEqual(0.0020f, component.Entries[2].Options.FaQem.MaxSurfaceDeviation, 1e-6f, "Large coat clamps to Extreme min.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void DetectActiveLevelTracksPresetAndClearsOnCustomization()
        {
            var root = new GameObject("Active preset test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var outfit = GameObject.CreatePrimitive(PrimitiveType.Cube); outfit.name = "Outfit"; outfit.transform.SetParent(root.transform);
            var hair = GameObject.CreatePrimitive(PrimitiveType.Cube); hair.name = "Hair_back"; hair.transform.SetParent(root.transform);
            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            try
            {
                Assert.IsNull(AvatarProtectionPreset.DetectActiveLevel(component), "Fresh AvatarInitial entries do not match a preset.");

                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Conservative);
                Assert.AreEqual(AvatarProtectionLevel.Conservative, AvatarProtectionPreset.DetectActiveLevel(component));

                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Aggressive);
                Assert.AreEqual(AvatarProtectionLevel.Aggressive, AvatarProtectionPreset.DetectActiveLevel(component));

                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.AreEqual(AvatarProtectionLevel.Extreme, AvatarProtectionPreset.DetectActiveLevel(component));

                var custom = component.Entries[0].Options;
                custom.FaQem.MaxSurfaceDeviation = 0.0033f;
                component.Entries[0].Options = custom;
                Assert.IsNull(AvatarProtectionPreset.DetectActiveLevel(component), "Customizing an entry clears active preset match.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void AddUnmappedRendererInheritsActivePreset()
        {
            var root = new GameObject("Unmapped inherit preset test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var mapped = GameObject.CreatePrimitive(PrimitiveType.Cube); mapped.name = "Outfit"; mapped.transform.SetParent(root.transform);
            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            var unmapped = GameObject.CreatePrimitive(PrimitiveType.Cube); unmapped.name = "ExtraCloth"; unmapped.transform.SetParent(root.transform);
            unmapped.transform.localScale = Vector3.one * 0.2f;
            unmapped.SetActive(false);
            UnityEditor.Editor inspector = null;
            try
            {
                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.AreEqual(AvatarProtectionLevel.Extreme, AvatarProtectionPreset.DetectActiveLevel(component));

                inspector = UnityEditor.Editor.CreateEditor(component);
                var ui = inspector.CreateInspectorGUI();
                var addMethod = inspector.GetType().GetMethod("AddUnmappedRendererToMeshia",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                addMethod.Invoke(inspector, new object[] { ui, unmapped.GetComponent<Renderer>() });

                Assert.AreEqual(2, component.Entries.Count);
                Assert.AreEqual(SkinningProtectionPolicy.Off, component.Entries[1].Options.SkinningProtection.Policy);
                Assert.Greater(component.Entries[1].Options.FaQem.MaxSurfaceDeviation, 0.002f,
                    "Newly added small clothing mesh must inherit Extreme preset with world-scaled deviation.");
                Assert.AreEqual(AvatarProtectionLevel.Extreme, AvatarProtectionPreset.DetectActiveLevel(component));
            }
            finally
            {
                Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AutomaticJointProtectionCoversElbowsKneesWristsAndAnkles()
        {
            var field = typeof(AutomaticJointProtection).GetField("Joints",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(field);
            var joints = ((HumanBodyBones upper, HumanBodyBones lower)[])field.GetValue(null);
            CollectionAssert.Contains(joints, (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm));
            CollectionAssert.Contains(joints, (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm));
            CollectionAssert.Contains(joints, (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand));
            CollectionAssert.Contains(joints, (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand));
            CollectionAssert.Contains(joints, (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg));
            CollectionAssert.Contains(joints, (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg));
            CollectionAssert.Contains(joints, (HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot));
            CollectionAssert.Contains(joints, (HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot));
            Assert.AreEqual(8, joints.Length, "Only exact elbow, knee, wrist, and ankle pairs should be protected automatically.");
        }

        [Test]
        public void ResetRestoresInitialProtectionsClearsPresetHighlightAndSupportsUndo()
        {
            var root = new GameObject("Reset full test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var face = GameObject.CreatePrimitive(PrimitiveType.Cube); face.name = "Body"; face.transform.SetParent(root.transform);
            var outfit = GameObject.CreatePrimitive(PrimitiveType.Cube); outfit.name = "Outfit"; outfit.transform.SetParent(root.transform);
            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.TargetTriangleCount = 18;
            component.RefreshEntries();
            UnityEditor.Editor inspector = null;
            try
            {
                component.Entries[0].ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.MaterialSlots,
                    MaterialSlotIndices = new List<int> { 0 },
                });
                inspector = UnityEditor.Editor.CreateEditor(component);
                var ui = inspector.CreateInspectorGUI();
                var extremeButton = ui.Q<Button>("ExtremeDefaultsButton");
                typeof(Clickable).GetMethod("SimulateSingleClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(extremeButton.clickable, new object[] { null, 0 });
                Assert.IsTrue(extremeButton.ClassListContains("active-preset"));
                Assert.AreEqual(0.002f, component.Entries[1].Options.FaQem.MaxSurfaceDeviation);

                var beforeReset = EditorJsonUtility.ToJson(component);
                var resetButton = ui.Q<Button>("ResetButton");
                Assert.IsFalse(string.IsNullOrEmpty(resetButton.tooltip));
                typeof(Clickable).GetMethod("SimulateSingleClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(resetButton.clickable, new object[] { null, 0 });

                var aggressiveButton = ui.Q<Button>("AggressiveDefaultsButton");
                Assert.IsFalse(extremeButton.ClassListContains("active-preset"), "Reset must clear Extreme preset highlight.");
                Assert.IsTrue(aggressiveButton.ClassListContains("active-preset"), "Reset must restore role-aware Aggressive defaults.");
                Assert.AreEqual(DisplayStyle.None, ui.Q<Label>("PresetSummaryLabel").style.display.value);
                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, component.Entries[0].Options.SkinningProtection.Policy,
                    "Reset must keep protected Face/Body deformation protection under Aggressive defaults.");
                Assert.AreEqual(SkinningProtectionPolicy.Off, component.Entries[1].Options.SkinningProtection.Policy,
                    "Reset must restore Aggressive standard clothing options.");
                Assert.AreEqual(0.001f, component.Entries[1].Options.FaQem.MaxSurfaceDeviation, 1e-6f);
                Assert.IsFalse(component.Entries[0].Enabled);
                Assert.IsTrue(component.Entries[1].Enabled);
                Assert.AreEqual(6, component.Entries[1].TargetTriangleCount);
                Assert.AreEqual(1, component.Entries[0].ProtectedAreas.Count, "Reset must preserve user-authored ProtectedAreas.");

                Undo.PerformUndo();
                Assert.AreEqual(beforeReset, EditorJsonUtility.ToJson(component), "Single-step Undo must restore pre-Reset state.");
            }
            finally
            {
                Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(root);
            }
        }

        private class VRCPhysBone : MonoBehaviour
        {
            public Transform rootTransform;
            public List<Transform> ignoreTransforms = new();
        }

        [Test]
        public void PhysBoneDrivenClothingReceivesAutoDeformingProtectionUnderPresets()
        {
            var root = new GameObject("PhysBone preset test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var hips = new GameObject("Hips"); hips.transform.SetParent(root.transform);
            var skirt1 = new GameObject("Skirt.001"); skirt1.transform.SetParent(hips.transform);
            var skirt2 = new GameObject("Skirt.002"); skirt2.transform.SetParent(skirt1.transform);
            var ignoredChild = new GameObject("IgnoredPin"); ignoredChild.transform.SetParent(skirt1.transform);

            // Use real VRCPhysBone if installed in this project, otherwise fall back to the reflection-compatible test component.
            var vrcPbType = System.AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone", false))
                .FirstOrDefault(t => t != null) ?? typeof(VRCPhysBone);
            var pb = (Behaviour)skirt1.AddComponent(vrcPbType);
            vrcPbType.GetField("rootTransform").SetValue(pb, skirt1.transform);
            var ignoreList = vrcPbType.GetField("ignoreTransforms").GetValue(pb) as System.Collections.IList;
            ignoreList?.Add(ignoredChild.transform);

            Mesh MakeMesh(int totalVerts, int pbVerts, float scale = 0.5f)
            {
                var verts = new Vector3[totalVerts];
                var bws = new BoneWeight[totalVerts];
                for (var i = 0; i < totalVerts; i++)
                {
                    verts[i] = new Vector3((i % 5) * 0.1f * scale, (i / 5) * 0.05f * scale, (i % 2) * 0.05f * scale);
                    bws[i] = i < pbVerts
                        ? new BoneWeight { boneIndex0 = 1, weight0 = 0.8f, boneIndex1 = 0, weight1 = 0.2f }
                        : new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                }
                return new Mesh
                {
                    vertices = verts,
                    triangles = new[] { 0, 1, 2 },
                    bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity },
                    boneWeights = bws,
                };
            }

            var dressGo = new GameObject("Saria_Inner"); dressGo.transform.SetParent(root.transform);
            var dressSmr = dressGo.AddComponent<SkinnedMeshRenderer>();
            var dressMesh = MakeMesh(20, 10); // 50% dominant PhysBone vertices
            dressSmr.sharedMesh = dressMesh;
            dressSmr.bones = new[] { hips.transform, skirt2.transform };

            var tightsGo = new GameObject("Tights"); tightsGo.transform.SetParent(root.transform);
            var tightsSmr = tightsGo.AddComponent<SkinnedMeshRenderer>();
            var tightsMesh = MakeMesh(20, 1); // 5% dominant PhysBone (< 10% threshold)
            tightsSmr.sharedMesh = tightsMesh;
            tightsSmr.bones = new[] { hips.transform, skirt2.transform };

            var ignoredGo = new GameObject("IgnoredPinMesh"); ignoredGo.transform.SetParent(root.transform);
            var ignoredSmr = ignoredGo.AddComponent<SkinnedMeshRenderer>();
            var ignoredMesh = MakeMesh(20, 10); // Weighted to ignoredChild -> excluded from PhysBone
            ignoredSmr.sharedMesh = ignoredMesh;
            ignoredSmr.bones = new[] { hips.transform, ignoredChild.transform };

            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            try
            {
                var summary = AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Aggressive);
                Assert.AreEqual(1, summary.PhysBoneCount);
                Assert.AreEqual(2, summary.StandardCount);

                var dressEntry = component.Entries.First(e => e.RendererObjectReference.Get(component) == dressGo);
                var tightsEntry = component.Entries.First(e => e.RendererObjectReference.Get(component) == tightsGo);
                var ignoredEntry = component.Entries.First(e => e.RendererObjectReference.Get(component) == ignoredGo);

                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, dressEntry.Options.SkinningProtection.Policy,
                    "PhysBone-driven skirt/dress must receive AutoDeforming skinning protection.");
                Assert.AreEqual(SkinningProtectionPolicy.Off, tightsEntry.Options.SkinningProtection.Policy,
                    "Clothing below the dominant PhysBone threshold must remain standard Clothing.");
                Assert.AreEqual(SkinningProtectionPolicy.Off, ignoredEntry.Options.SkinningProtection.Policy,
                    "Bones listed in ignoreTransforms must not trigger PhysBone clothing protection.");

                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, dressEntry.Options.SkinningProtection.Policy);
                Assert.LessOrEqual(dressEntry.Options.FaQem.MaxSurfaceDeviation, 0.0020f,
                    "Extreme preset must cap PhysBone clothing deviation like Hair to avoid crossing thin cloth walls.");
                Assert.AreEqual(AvatarProtectionLevel.Extreme, AvatarProtectionPreset.DetectActiveLevel(component));

                // Disabling the PhysBone restores dress to standard Clothing on next preset apply.
                pb.enabled = false;
                var disabledSummary = AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Aggressive);
                Assert.AreEqual(0, disabledSummary.PhysBoneCount);
                Assert.AreEqual(SkinningProtectionPolicy.Off, dressEntry.Options.SkinningProtection.Policy);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(dressMesh);
                Object.DestroyImmediate(tightsMesh);
                Object.DestroyImmediate(ignoredMesh);
            }
        }

        [Test]
        public void PhysBoneUnassignedOrFakeNullRootFallsBackToComponentTransformAndKeepsMonotonicDeviation()
        {
            var root = new GameObject("PhysBone fake-null test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var hips = new GameObject("Hips"); hips.transform.SetParent(root.transform);
            var tieRoot = new GameObject("Tie_PB"); tieRoot.transform.SetParent(hips.transform);
            var tieTip = new GameObject("Tie_PB.001"); tieTip.transform.SetParent(tieRoot.transform);
            var destroyedRoot = new GameObject("DestroyedRoot");
            var destroyedTransform = destroyedRoot.transform;

            var vrcPbType = System.AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone", false))
                .FirstOrDefault(t => t != null) ?? typeof(VRCPhysBone);
            var pb = (Behaviour)tieRoot.AddComponent(vrcPbType);
            // Assign a destroyed Unity Transform to deterministically produce a Unity fake-null
            // (non-null CLR reference whose Unity '==' null check is true, matching serialized unassigned fields).
            vrcPbType.GetField("rootTransform").SetValue(pb, destroyedTransform);
            Object.DestroyImmediate(destroyedRoot);
            Assert.IsFalse(object.ReferenceEquals(vrcPbType.GetField("rootTransform").GetValue(pb), null),
                "Test fixture must exercise Unity's fake-null Transform wrapper.");
            Assert.IsTrue((vrcPbType.GetField("rootTransform").GetValue(pb) as Transform) == null);

            Mesh MakeSmallMesh(float size)
            {
                var verts = new Vector3[20];
                var bws = new BoneWeight[20];
                for (var i = 0; i < 20; i++)
                {
                    verts[i] = new Vector3((i % 5) * 0.25f * size, (i / 5) * 0.25f * size, (i % 2) * 0.1f * size);
                    bws[i] = i < 12
                        ? new BoneWeight { boneIndex0 = 1, weight0 = 0.9f, boneIndex1 = 0, weight1 = 0.1f }
                        : new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                }
                return new Mesh
                {
                    vertices = verts,
                    triangles = new[] { 0, 1, 2 },
                    bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity },
                    boneWeights = bws,
                };
            }

            var tieGo = new GameObject("C_Tie"); tieGo.transform.SetParent(root.transform);
            var tieSmr = tieGo.AddComponent<SkinnedMeshRenderer>();
            var tieMesh = MakeSmallMesh(0.20f); // small ~0.25m mesh where Aggressive must stay <= Extreme
            tieSmr.sharedMesh = tieMesh;
            tieSmr.bones = new[] { hips.transform, tieTip.transform };

            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();

            // Also verify inactive avatar roots still classify PhysBoneClothing correctly.
            root.SetActive(false);

            try
            {
                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Conservative);
                var conservativeDev = component.Entries[0].Options.FaQem.MaxSurfaceDeviation;

                var aggSummary = AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Aggressive);
                Assert.AreEqual(1, aggSummary.PhysBoneCount,
                    "VRCPhysBone with Unity fake-null rootTransform must fall back to comp.transform.");
                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, component.Entries[0].Options.SkinningProtection.Policy);
                var aggressiveDev = component.Entries[0].Options.FaQem.MaxSurfaceDeviation;

                var extSummary = AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.AreEqual(1, extSummary.PhysBoneCount);
                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, component.Entries[0].Options.SkinningProtection.Policy);
                var extremeDev = component.Entries[0].Options.FaQem.MaxSurfaceDeviation;

                Assert.LessOrEqual(conservativeDev, aggressiveDev,
                    "Conservative deviation must be <= Aggressive deviation.");
                Assert.LessOrEqual(aggressiveDev, extremeDev,
                    "Aggressive deviation on small PhysBoneClothing must never be looser than Extreme.");
                Assert.LessOrEqual(aggressiveDev, 0.0015f);
                Assert.LessOrEqual(extremeDev, 0.0020f);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(tieMesh);
            }
        }

        [Test]
        public void AggressiveHandsRoleUsesTighterWeightAndSurfaceBoundsThanExtreme()
        {
            var root = new GameObject("Hands preset test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var chest = new GameObject("Chest"); chest.transform.SetParent(root.transform);
            var hand = new GameObject("Hand.L"); hand.transform.SetParent(chest.transform);
            var pawBone = new GameObject("MiddleProximal_L.001"); pawBone.transform.SetParent(hand.transform);

            var verts = new Vector3[20];
            var bws = new BoneWeight[20];
            for (var i = 0; i < 20; i++)
            {
                verts[i] = new Vector3(i * 0.02f, (i % 4) * 0.02f, (i % 2) * 0.01f);
                bws[i] = i < 12
                    ? new BoneWeight { boneIndex0 = 1, weight0 = 0.8f, boneIndex1 = 2, weight1 = 0.2f }
                    : new BoneWeight { boneIndex0 = 2, weight0 = 1f };
            }
            var mesh = new Mesh
            {
                vertices = verts,
                triangles = new[] { 0, 1, 2 },
                bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity, Matrix4x4.identity },
                boneWeights = bws,
            };
            var pawGo = new GameObject("Rabbit_Hand"); pawGo.transform.SetParent(root.transform);
            var smr = pawGo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.bones = new[] { chest.transform, hand.transform, pawBone.transform };

            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            try
            {
                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Conservative);
                var conservative = component.Entries[0].Options;

                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Aggressive);
                var aggressive = component.Entries[0].Options;
                Assert.AreEqual(AvatarProtectionLevel.Aggressive, AvatarProtectionPreset.DetectActiveLevel(component));
                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, aggressive.SkinningProtection.Policy);
                Assert.IsTrue(aggressive.SkinningProtection.PreserveJointTransitions);
                Assert.AreEqual(1.0f, aggressive.SkinningProtection.Strength, 1e-6f);
                Assert.AreEqual(0.15f, aggressive.SkinningProtection.MaxWeightDistance, 1e-6f);
                Assert.AreEqual(0.05f, aggressive.SkinningProtection.MaxDiscardedWeight, 1e-6f);
                Assert.AreEqual(0.0006f, aggressive.FaQem.MaxSurfaceDeviation, 1e-6f);

                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                var extreme = component.Entries[0].Options;
                Assert.AreEqual(AvatarProtectionLevel.Extreme, AvatarProtectionPreset.DetectActiveLevel(component));
                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, extreme.SkinningProtection.Policy);
                Assert.IsTrue(extreme.SkinningProtection.PreserveJointTransitions);
                Assert.AreEqual(1.0f, extreme.SkinningProtection.Strength, 1e-6f);
                Assert.AreEqual(0.15f, extreme.SkinningProtection.MaxWeightDistance, 1e-6f);
                Assert.AreEqual(0.05f, extreme.SkinningProtection.MaxDiscardedWeight, 1e-6f);
                Assert.AreEqual(0.0008f, extreme.FaQem.MaxSurfaceDeviation, 1e-6f);

                Assert.GreaterOrEqual(conservative.SkinningProtection.Strength, aggressive.SkinningProtection.Strength);
                Assert.GreaterOrEqual(aggressive.SkinningProtection.Strength, extreme.SkinningProtection.Strength);
                Assert.LessOrEqual(conservative.SkinningProtection.MaxWeightDistance, aggressive.SkinningProtection.MaxWeightDistance);
                Assert.LessOrEqual(aggressive.SkinningProtection.MaxWeightDistance, extreme.SkinningProtection.MaxWeightDistance);
                Assert.LessOrEqual(conservative.FaQem.MaxSurfaceDeviation, aggressive.FaQem.MaxSurfaceDeviation);
                Assert.LessOrEqual(aggressive.FaQem.MaxSurfaceDeviation, extreme.FaQem.MaxSurfaceDeviation);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void RigidPhysBoneAccessoriesFallThroughToClothingWhileBlendedGarmentsStayProtected()
        {
            var root = new GameObject("Rigid PhysBone filter test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var head = new GameObject("Head"); head.transform.SetParent(root.transform);
            var haloRoot = new GameObject("HaloRoot"); haloRoot.transform.SetParent(head.transform);
            var haloTip = new GameObject("HaloTip"); haloTip.transform.SetParent(haloRoot.transform);
            var pb = haloRoot.AddComponent<VRCPhysBone>();
            pb.rootTransform = haloRoot.transform;

            Mesh MakeMesh(string name, bool blended)
            {
                var verts = new Vector3[20];
                var bws = new BoneWeight[20];
                for (var i = 0; i < 20; i++)
                {
                    verts[i] = new Vector3(i * 0.01f, (i % 4) * 0.01f, (i % 2) * 0.01f);
                    if (blended && i < 10)
                        bws[i] = new BoneWeight { boneIndex0 = 0, weight0 = 0.8f, boneIndex1 = 1, weight1 = 0.2f };
                    else
                        bws[i] = new BoneWeight { boneIndex0 = i < 10 ? 0 : 1, weight0 = 1f };
                }
                return new Mesh
                {
                    name = name,
                    vertices = verts,
                    triangles = new[] { 0, 1, 2 },
                    bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity },
                    boneWeights = bws,
                };
            }

            var haloGo = new GameObject("Tonite Halo"); haloGo.transform.SetParent(root.transform);
            var haloSmr = haloGo.AddComponent<SkinnedMeshRenderer>();
            var haloMesh = MakeMesh("Tonite Halo", blended: false);
            haloSmr.sharedMesh = haloMesh;
            haloSmr.bones = new[] { haloRoot.transform, haloTip.transform };

            var ribbonGo = new GameObject("SwayingRibbon"); ribbonGo.transform.SetParent(root.transform);
            var ribbonSmr = ribbonGo.AddComponent<SkinnedMeshRenderer>();
            var ribbonMesh = MakeMesh("SwayingRibbon", blended: true);
            ribbonSmr.sharedMesh = ribbonMesh;
            ribbonSmr.bones = new[] { haloRoot.transform, haloTip.transform };

            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            try
            {
                var context = new AvatarProtectionPreset.PresetContext(root);
                Assert.AreEqual(AvatarMeshRole.Clothing, AvatarProtectionPreset.ClassifyRenderer(context, haloSmr),
                    "100%-rigid PhysBone accessory with 0% blended vertices must fall through to Clothing.");
                Assert.AreEqual(AvatarMeshRole.PhysBoneClothing, AvatarProtectionPreset.ClassifyRenderer(context, ribbonSmr),
                    "Multi-bone blended PhysBone garment must stay PhysBoneClothing.");

                var summary = AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Aggressive);
                Assert.AreEqual(1, summary.PhysBoneCount);
                Assert.AreEqual(1, summary.StandardCount);

                var haloEntry = component.Entries.Single(e => e.RendererObjectReference.Get(component) == haloGo);
                var ribbonEntry = component.Entries.Single(e => e.RendererObjectReference.Get(component) == ribbonGo);
                Assert.AreEqual(SkinningProtectionPolicy.Off, haloEntry.Options.SkinningProtection.Policy);
                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, ribbonEntry.Options.SkinningProtection.Policy);
                Assert.Greater(haloEntry.Options.FaQem.MaxSurfaceDeviation, ribbonEntry.Options.FaQem.MaxSurfaceDeviation);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(haloMesh);
                Object.DestroyImmediate(ribbonMesh);
            }
        }

        [Test]
        public void NonHairAccessoriesInsideHairPrefabDoNotInheritHairRole()
        {
            var root = new GameObject("Hair prefab accessory test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var hairPrefab = new GameObject("finalized_Neko Tied Bob hair"); hairPrefab.transform.SetParent(root.transform);

            Renderer MakeChild(string name)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = name;
                go.transform.SetParent(hairPrefab.transform);
                return go.GetComponent<Renderer>();
            }

            var earring = MakeChild("Earring");
            var pinBack = MakeChild("_Pin.Back");
            var pinLeft = MakeChild("_Pin.L2");
            var halo = MakeChild("_Halo");
            var ribbon = MakeChild("Ribbon");
            var bowTie = MakeChild("BowTie");
            var pinkBack = MakeChild("Pink_Back");
            var rainbowBack = MakeChild("Rainbow_Back");
            var back = MakeChild("Back");

            // Explicit hair material still classifies as Hair even on an accessory-named mesh.
            var hairMatPin = MakeChild("Pin_HairMat");
            var hairMat = new Material(Shader.Find("Standard")) { name = "Neko_Hair_Mat" };
            hairMatPin.sharedMaterial = hairMat;

            try
            {
                var context = new AvatarProtectionPreset.PresetContext(root);
                Assert.AreEqual(AvatarMeshRole.Rigid, AvatarProtectionPreset.ClassifyRenderer(context, earring));
                Assert.AreEqual(AvatarMeshRole.Rigid, AvatarProtectionPreset.ClassifyRenderer(context, pinBack));
                Assert.AreEqual(AvatarMeshRole.Rigid, AvatarProtectionPreset.ClassifyRenderer(context, pinLeft));
                Assert.AreEqual(AvatarMeshRole.Rigid, AvatarProtectionPreset.ClassifyRenderer(context, halo));
                Assert.AreEqual(AvatarMeshRole.Rigid, AvatarProtectionPreset.ClassifyRenderer(context, ribbon));
                Assert.AreEqual(AvatarMeshRole.Rigid, AvatarProtectionPreset.ClassifyRenderer(context, bowTie));

                Assert.AreEqual(AvatarMeshRole.Hair, AvatarProtectionPreset.ClassifyRenderer(context, pinkBack),
                    "'Pink_Back' must not match the 'pin' accessory token.");
                Assert.AreEqual(AvatarMeshRole.Hair, AvatarProtectionPreset.ClassifyRenderer(context, rainbowBack),
                    "'Rainbow_Back' must not match the 'bow' accessory token.");
                Assert.AreEqual(AvatarMeshRole.Hair, AvatarProtectionPreset.ClassifyRenderer(context, back));
                Assert.AreEqual(AvatarMeshRole.Hair, AvatarProtectionPreset.ClassifyRenderer(context, hairMatPin));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(hairMat);
            }
        }

        [Test]
        public void BodyRoleUsesTighterWeightsUnderAggressiveAndCapsMaskedDeviationUnderExtreme()
        {
            var root = new GameObject("Body preset test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.name = "Luchika_Body";
            body.transform.SetParent(root.transform);
            body.transform.localScale = new Vector3(0.4f, 1.4f, 0.25f);
            var renderer = body.GetComponent<Renderer>();

            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            try
            {
                var entry = component.Entries[0];
                entry.Enabled = true;

                AvatarProtectionPreset.ComputeEntryPreset(entry, renderer, AvatarMeshRole.Body, AvatarProtectionLevel.Conservative, out var conservative, out _);
                AvatarProtectionPreset.ComputeEntryPreset(entry, renderer, AvatarMeshRole.Body, AvatarProtectionLevel.Aggressive, out var aggressive, out var aggressiveJoints);
                AvatarProtectionPreset.ComputeEntryPreset(entry, renderer, AvatarMeshRole.Body, AvatarProtectionLevel.Extreme, out var extremeUnmasked, out _);

                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, aggressive.SkinningProtection.Policy);
                Assert.IsTrue(aggressive.SkinningProtection.PreserveJointTransitions);
                Assert.AreEqual(MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones, aggressiveJoints);
                Assert.AreEqual(1.0f, aggressive.SkinningProtection.Strength, 1e-6f);
                Assert.AreEqual(0.15f, aggressive.SkinningProtection.MaxWeightDistance, 1e-6f);
                Assert.AreEqual(0.05f, aggressive.SkinningProtection.MaxDiscardedWeight, 1e-6f);
                Assert.AreEqual(0.001f, aggressive.FaQem.MaxSurfaceDeviation, 1e-6f);

                Assert.AreEqual(0.25f, extremeUnmasked.SkinningProtection.Strength, 1e-6f);
                Assert.AreEqual(0.001f, extremeUnmasked.FaQem.MaxSurfaceDeviation, 1e-6f);

                entry.ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BlendShape,
                    BlendShapeMode = BlendShapeProtectionMode.Selected,
                    BlendShapeNames = new List<string> { "Niso 2" },
                });
                AvatarProtectionPreset.ComputeEntryPreset(entry, renderer, AvatarMeshRole.Body, AvatarProtectionLevel.Extreme, out var extremeMasked, out _);
                Assert.AreEqual(0.0015f, extremeMasked.FaQem.MaxSurfaceDeviation, 1e-6f,
                    "Masked anatomical Body under Extreme must be capped at 0.0015 rather than relaxing to open-clothing limits.");

                Assert.GreaterOrEqual(conservative.SkinningProtection.Strength, aggressive.SkinningProtection.Strength);
                Assert.GreaterOrEqual(aggressive.SkinningProtection.Strength, extremeUnmasked.SkinningProtection.Strength);
                Assert.LessOrEqual(conservative.SkinningProtection.MaxWeightDistance, aggressive.SkinningProtection.MaxWeightDistance);
                Assert.LessOrEqual(aggressive.SkinningProtection.MaxWeightDistance, extremeUnmasked.SkinningProtection.MaxWeightDistance);
                Assert.LessOrEqual(conservative.FaQem.MaxSurfaceDeviation, aggressive.FaQem.MaxSurfaceDeviation);
                Assert.LessOrEqual(aggressive.FaQem.MaxSurfaceDeviation, extremeMasked.FaQem.MaxSurfaceDeviation);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void InspectorRefreshDefaultsNewComponentsToAggressiveAndPreservesExistingEntries()
        {
            var root = new GameObject("Default Aggressive test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var hair = GameObject.CreatePrimitive(PrimitiveType.Cube); hair.name = "Hair_front"; hair.transform.SetParent(root.transform);
            var outfit = GameObject.CreatePrimitive(PrimitiveType.Cube); outfit.name = "Outfit"; outfit.transform.SetParent(root.transform);
            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            UnityEditor.Editor inspector = null;
            try
            {
                // Opening the inspector on a brand-new component populates entries with role-aware Aggressive defaults.
                inspector = UnityEditor.Editor.CreateEditor(component);
                Assert.AreEqual(2, component.Entries.Count);
                Assert.AreEqual(AvatarProtectionLevel.Aggressive, AvatarProtectionPreset.DetectActiveLevel(component));
                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, component.Entries[0].Options.SkinningProtection.Policy);
                Assert.AreEqual(SkinningProtectionPolicy.Off, component.Entries[1].Options.SkinningProtection.Policy);

                // Customizing an existing entry must be preserved when a new mesh is later discovered.
                var custom = component.Entries[1].Options;
                custom.FaQem.MaxSurfaceDeviation = 0.0003f;
                component.Entries[1].Options = custom;
                Object.DestroyImmediate(inspector);
                inspector = null;

                var newHair = GameObject.CreatePrimitive(PrimitiveType.Cube); newHair.name = "Hair_back"; newHair.transform.SetParent(root.transform);
                inspector = UnityEditor.Editor.CreateEditor(component);
                Assert.AreEqual(3, component.Entries.Count);
                Assert.AreEqual(0.0003f, component.Entries[1].Options.FaQem.MaxSurfaceDeviation, 1e-6f,
                    "Existing customized entries must not be overwritten when new meshes are discovered.");
                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, component.Entries[2].Options.SkinningProtection.Policy,
                    "Newly discovered protected meshes must receive role-aware Aggressive defaults.");
            }
            finally
            {
                Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void KneeAndElbowSpanningClothingReceivesJointProtectionUnderPresets()
        {
            var root = new GameObject("Limb clothing preset test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var hips = new GameObject("Hips"); hips.transform.SetParent(root.transform);
            var upperLeg = new GameObject("UpperLeg.L"); upperLeg.transform.SetParent(hips.transform);
            var lowerLeg = new GameObject("LowerLeg.L"); lowerLeg.transform.SetParent(upperLeg.transform);
            var upperArm = new GameObject("UpperArm.L"); upperArm.transform.SetParent(hips.transform);
            var lowerArm = new GameObject("LowerArm.L"); lowerArm.transform.SetParent(upperArm.transform);

            Mesh MakeMesh(string name, int blendedCount)
            {
                var verts = new Vector3[24];
                var bws = new BoneWeight[24];
                for (var i = 0; i < 24; i++)
                {
                    verts[i] = new Vector3((i % 4) * 0.05f, i * 0.03f, (i % 2) * 0.05f);
                    bws[i] = i < blendedCount
                        ? new BoneWeight { boneIndex0 = 0, weight0 = 0.6f, boneIndex1 = 1, weight1 = 0.4f }
                        : new BoneWeight { boneIndex0 = i < 12 ? 0 : 1, weight0 = 1f };
                }
                return new Mesh
                {
                    name = name,
                    vertices = verts,
                    triangles = new[] { 0, 1, 2 },
                    bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity },
                    boneWeights = bws,
                };
            }

            var tightsGo = new GameObject("Tights"); tightsGo.transform.SetParent(root.transform);
            var tightsSmr = tightsGo.AddComponent<SkinnedMeshRenderer>();
            var tightsMesh = MakeMesh("Tights", blendedCount: 8);
            tightsSmr.sharedMesh = tightsMesh;
            tightsSmr.bones = new[] { upperLeg.transform, lowerLeg.transform };

            var sleeveGo = new GameObject("Hoodie"); sleeveGo.transform.SetParent(root.transform);
            var sleeveSmr = sleeveGo.AddComponent<SkinnedMeshRenderer>();
            var sleeveMesh = MakeMesh("Hoodie", blendedCount: 8);
            sleeveSmr.sharedMesh = sleeveMesh;
            sleeveSmr.bones = new[] { upperArm.transform, lowerArm.transform };

            var shortsGo = new GameObject("Shorts"); shortsGo.transform.SetParent(root.transform);
            var shortsSmr = shortsGo.AddComponent<SkinnedMeshRenderer>();
            var shortsMesh = MakeMesh("Shorts", blendedCount: 8);
            shortsSmr.sharedMesh = shortsMesh;
            shortsSmr.bones = new[] { hips.transform, upperLeg.transform };

            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            try
            {
                var context = new AvatarProtectionPreset.PresetContext(root);
                context.HumanoidByTransform[hips.transform] = HumanBodyBones.Hips;
                context.HumanoidByTransform[upperLeg.transform] = HumanBodyBones.LeftUpperLeg;
                context.HumanoidByTransform[lowerLeg.transform] = HumanBodyBones.LeftLowerLeg;
                context.HumanoidByTransform[upperArm.transform] = HumanBodyBones.LeftUpperArm;
                context.HumanoidByTransform[lowerArm.transform] = HumanBodyBones.LeftLowerArm;

                Assert.AreEqual(AvatarMeshRole.LimbClothing, AvatarProtectionPreset.ClassifyRenderer(context, tightsSmr),
                    "Tights spanning UpperLeg <-> LowerLeg must classify as LimbClothing.");
                Assert.AreEqual(AvatarMeshRole.LimbClothing, AvatarProtectionPreset.ClassifyRenderer(context, sleeveSmr),
                    "Long-sleeve top spanning UpperArm <-> LowerArm must classify as LimbClothing.");
                Assert.AreEqual(AvatarMeshRole.Clothing, AvatarProtectionPreset.ClassifyRenderer(context, shortsSmr),
                    "Shorts spanning only Hips <-> UpperLeg must remain standard Clothing.");

                var tightsEntry = component.Entries.Single(e => e.RendererObjectReference.Get(component) == tightsGo);
                AvatarProtectionPreset.ComputeEntryPreset(tightsEntry, tightsSmr, AvatarMeshRole.LimbClothing, AvatarProtectionLevel.Aggressive, out var aggOpts, out var aggJoints);
                AvatarProtectionPreset.ComputeEntryPreset(tightsEntry, tightsSmr, AvatarMeshRole.LimbClothing, AvatarProtectionLevel.Extreme, out var extOpts, out _);

                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, aggOpts.SkinningProtection.Policy);
                Assert.IsTrue(aggOpts.SkinningProtection.PreserveJointTransitions);
                Assert.AreEqual(MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones, aggJoints);
                Assert.LessOrEqual(aggOpts.FaQem.MaxSurfaceDeviation, 0.0015f);

                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, extOpts.SkinningProtection.Policy);
                Assert.LessOrEqual(aggOpts.FaQem.MaxSurfaceDeviation, extOpts.FaQem.MaxSurfaceDeviation);
                Assert.LessOrEqual(extOpts.FaQem.MaxSurfaceDeviation, 0.0020f);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(tightsMesh);
                Object.DestroyImmediate(sleeveMesh);
                Object.DestroyImmediate(shortsMesh);
            }
        }

        [Test]
        public void CombinedRigidPhysBoneAccessoryAndUnrelatedBlendedClothDoesNotQualifyAsPhysBoneClothing()
        {
            var root = new GameObject("Combined rigid PhysBone test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var hips = new GameObject("Hips"); hips.transform.SetParent(root.transform);
            var spine = new GameObject("Spine"); spine.transform.SetParent(hips.transform);
            var upperLeg = new GameObject("UpperLeg.L"); upperLeg.transform.SetParent(hips.transform);
            var lowerLeg = new GameObject("LowerLeg.L"); lowerLeg.transform.SetParent(upperLeg.transform);
            var hand = new GameObject("Hand.L"); hand.transform.SetParent(spine.transform);
            var hairBone = new GameObject("Hair_Back"); hairBone.transform.SetParent(spine.transform);
            var charmBone = new GameObject("Charm_PB"); charmBone.transform.SetParent(hips.transform);
            var pb = charmBone.AddComponent<VRCPhysBone>();
            pb.rootTransform = charmBone.transform;

            Mesh MakeMesh(string name, int vertCount, System.Func<int, BoneWeight> weightForVertex, int boneCount)
            {
                var verts = new Vector3[vertCount];
                var bws = new BoneWeight[vertCount];
                for (var i = 0; i < vertCount; i++)
                {
                    verts[i] = new Vector3((i % 5) * 0.05f, (i / 5) * 0.05f, (i % 2) * 0.02f);
                    bws[i] = weightForVertex(i);
                }
                var bindposes = new Matrix4x4[boneCount];
                for (var b = 0; b < boneCount; b++) bindposes[b] = Matrix4x4.identity;
                return new Mesh
                {
                    name = name,
                    vertices = verts,
                    triangles = new[] { 0, 1, 2 },
                    bindposes = bindposes,
                    boneWeights = bws,
                };
            }

            // 1. Combined mesh: 30% rigid PhysBone charm (0% blended on PhysBone verts) + 70% unrelated Hips/Spine blended cloth.
            var combinedGo = new GameObject("TopWithRigidCharm"); combinedGo.transform.SetParent(root.transform);
            var combinedSmr = combinedGo.AddComponent<SkinnedMeshRenderer>();
            var combinedMesh = MakeMesh("TopWithRigidCharm", 40, i => i < 12
                ? new BoneWeight { boneIndex0 = 2, weight0 = 1f } // 100% rigid PhysBone charm
                : new BoneWeight { boneIndex0 = 0, weight0 = 0.6f, boneIndex1 = 1, weight1 = 0.4f }, 3); // unrelated Hips/Spine cloth
            combinedSmr.sharedMesh = combinedMesh;
            combinedSmr.bones = new[] { hips.transform, spine.transform, charmBone.transform };

            // 2. Genuinely flexing PhysBone garment: 30% vertices blend between Hips and Charm_PB.
            var flexingGo = new GameObject("FlexingRibbon"); flexingGo.transform.SetParent(root.transform);
            var flexingSmr = flexingGo.AddComponent<SkinnedMeshRenderer>();
            var flexingMesh = MakeMesh("FlexingRibbon", 40, i => i < 12
                ? new BoneWeight { boneIndex0 = 2, weight0 = 0.8f, boneIndex1 = 0, weight1 = 0.2f }
                : new BoneWeight { boneIndex0 = 0, weight0 = 1f }, 3);
            flexingSmr.sharedMesh = flexingMesh;
            flexingSmr.bones = new[] { hips.transform, spine.transform, charmBone.transform };

            // 3. Independent protections must remain intact: LimbClothing, Hands, and Hair.
            var limbWithCharmGo = new GameObject("TightsWithCharm"); limbWithCharmGo.transform.SetParent(root.transform);
            var limbWithCharmSmr = limbWithCharmGo.AddComponent<SkinnedMeshRenderer>();
            var limbWithCharmMesh = MakeMesh("TightsWithCharm", 40, i => i < 10
                ? new BoneWeight { boneIndex0 = 2, weight0 = 1f } // rigid charm
                : new BoneWeight { boneIndex0 = 0, weight0 = 0.5f, boneIndex1 = 1, weight1 = 0.5f }, 3); // knee bend
            limbWithCharmSmr.sharedMesh = limbWithCharmMesh;
            limbWithCharmSmr.bones = new[] { upperLeg.transform, lowerLeg.transform, charmBone.transform };

            var gloveGo = new GameObject("Glove"); gloveGo.transform.SetParent(root.transform);
            var gloveSmr = gloveGo.AddComponent<SkinnedMeshRenderer>();
            var gloveMesh = MakeMesh("Glove", 20, _ => new BoneWeight { boneIndex0 = 0, weight0 = 1f }, 1);
            gloveSmr.sharedMesh = gloveMesh;
            gloveSmr.bones = new[] { hand.transform };

            var hairGo = new GameObject("BackLocks"); hairGo.transform.SetParent(root.transform);
            var hairSmr = hairGo.AddComponent<SkinnedMeshRenderer>();
            var hairMesh = MakeMesh("BackLocks", 20, _ => new BoneWeight { boneIndex0 = 0, weight0 = 1f }, 1);
            hairSmr.sharedMesh = hairMesh;
            hairSmr.bones = new[] { hairBone.transform };

            try
            {
                var context = new AvatarProtectionPreset.PresetContext(root);
                context.HumanoidByTransform[hips.transform] = HumanBodyBones.Hips;
                context.HumanoidByTransform[spine.transform] = HumanBodyBones.Spine;
                context.HumanoidByTransform[upperLeg.transform] = HumanBodyBones.LeftUpperLeg;
                context.HumanoidByTransform[lowerLeg.transform] = HumanBodyBones.LeftLowerLeg;
                context.HumanoidByTransform[hand.transform] = HumanBodyBones.LeftHand;

                Assert.AreEqual(AvatarMeshRole.Clothing, AvatarProtectionPreset.ClassifyRenderer(context, combinedSmr),
                    "Rigid PhysBone accessory combined with unrelated blended cloth must not qualify as PhysBoneClothing.");
                Assert.AreEqual(AvatarMeshRole.PhysBoneClothing, AvatarProtectionPreset.ClassifyRenderer(context, flexingSmr),
                    "Genuinely blended PhysBone garment must still qualify as PhysBoneClothing.");
                Assert.AreEqual(AvatarMeshRole.LimbClothing, AvatarProtectionPreset.ClassifyRenderer(context, limbWithCharmSmr),
                    "Knee-spanning clothing must still receive LimbClothing protection.");
                Assert.AreEqual(AvatarMeshRole.Hands, AvatarProtectionPreset.ClassifyRenderer(context, gloveSmr),
                    "Hand meshes must retain Hands protection.");
                Assert.AreEqual(AvatarMeshRole.Hair, AvatarProtectionPreset.ClassifyRenderer(context, hairSmr),
                    "Hair-boned meshes must retain Hair protection.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(combinedMesh);
                Object.DestroyImmediate(flexingMesh);
                Object.DestroyImmediate(limbWithCharmMesh);
                Object.DestroyImmediate(gloveMesh);
                Object.DestroyImmediate(hairMesh);
            }
        }

        [TestCase("Conservative", false)]
        [TestCase("Aggressive", false)]
        [TestCase("Extreme", false)]
        [TestCase("Aggressive", true)]
        public void RefreshEntriesSkipsPresetDetectionWhenUnchangedAndAppliesActivePresetToAddedRenderers(
            string startingPresetName, bool customizeExisting)
        {
            var startingPreset = (AvatarProtectionLevel)System.Enum.Parse(typeof(AvatarProtectionLevel), startingPresetName);
            var root = new GameObject("Skip preset detect test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var hair = GameObject.CreatePrimitive(PrimitiveType.Cube); hair.name = "Hair_front"; hair.transform.SetParent(root.transform);
            var outfit = GameObject.CreatePrimitive(PrimitiveType.Cube); outfit.name = "Outfit"; outfit.transform.SetParent(root.transform);
            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            AvatarProtectionPreset.Apply(component, startingPreset);
            if (customizeExisting)
            {
                var custom = component.Entries[1].Options;
                custom.FaQem.MaxSurfaceDeviation = 0.0003f;
                component.Entries[1].Options = custom;
            }

            UnityEditor.Editor inspector = null;
            try
            {
                // 1. Opening the inspector / refreshing an unchanged entry list must skip preset detection entirely.
                AvatarProtectionPreset.DetectActiveLevelCallCount = 0;
                AvatarProtectionPreset.ClassifyRendererCallCount = 0;
                inspector = UnityEditor.Editor.CreateEditor(component);
                Assert.AreEqual(0, AvatarProtectionPreset.DetectActiveLevelCallCount,
                    "Opening the inspector with no new renderers must not run DetectActiveLevel.");
                Assert.AreEqual(0, AvatarProtectionPreset.ClassifyRendererCallCount,
                    "Opening the inspector with no new renderers must not classify existing renderers.");

                ((MeshiaCascadingAvatarMeshSimplifierEditor)inspector).RefreshEntries();
                Assert.AreEqual(0, AvatarProtectionPreset.DetectActiveLevelCallCount);
                Assert.AreEqual(0, AvatarProtectionPreset.ClassifyRendererCallCount);

                // 2. Adding a new renderer runs detection once, preserves existing entries, and applies expected defaults to the new entry.
                var existing0 = EditorJsonUtility.ToJson(component.Entries[0]);
                var existing1 = EditorJsonUtility.ToJson(component.Entries[1]);

                var addedOutfit = GameObject.CreatePrimitive(PrimitiveType.Cube);
                addedOutfit.name = "Jacket";
                addedOutfit.transform.SetParent(root.transform);

                ((MeshiaCascadingAvatarMeshSimplifierEditor)inspector).RefreshEntries();

                Assert.AreEqual(3, component.Entries.Count);
                Assert.AreEqual(1, AvatarProtectionPreset.DetectActiveLevelCallCount,
                    "Adding new entries should run DetectActiveLevel exactly once inside the pre-modification callback.");
                Assert.AreEqual(existing0, EditorJsonUtility.ToJson(component.Entries[0]),
                    "Existing entry 0 must remain unchanged.");
                Assert.AreEqual(existing1, EditorJsonUtility.ToJson(component.Entries[1]),
                    "Existing entry 1 must remain unchanged.");

                var expectedLevel = customizeExisting ? AvatarProtectionLevel.Aggressive : startingPreset;
                var expectedContext = AvatarProtectionPreset.CreateContext(component);
                var addedRenderer = component.Entries[2].RendererObjectReference.Get(component)?.GetComponent<Renderer>();
                var addedRole = AvatarProtectionPreset.ClassifyRenderer(expectedContext, addedRenderer);
                AvatarProtectionPreset.ComputeEntryPreset(component.Entries[2], addedRenderer, addedRole, expectedLevel,
                    out var expectedOptions, out var expectedJoints);
                Assert.AreEqual(expectedOptions, component.Entries[2].Options,
                    $"Newly added renderer under {(customizeExisting ? "Custom" : startingPreset.ToString())} must receive {expectedLevel} defaults.");
                Assert.AreEqual(expectedJoints, component.Entries[2].PreserveJointTransitionsBones);
            }
            finally
            {
                Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ShouldHighlightAnalyzeBuildButtonWhenUnanalyzedOrStaleAfterPresetClick()
        {
            var root = new GameObject("AnalyzeHighlightAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var cloth = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cloth.name = "Jacket";
            cloth.transform.SetParent(root.transform);
            var settings = new GameObject("Settings");
            settings.transform.SetParent(root.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.RefreshEntries();
            UnityEditor.Editor inspector = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(component);
                var ui = inspector.CreateInspectorGUI();
                var analyzeButton = ui.Q<Button>("AnalyzeNdmfBuildButton");
                Assert.IsNotNull(analyzeButton);
                Assert.IsTrue(analyzeButton.ClassListContains("analyze-recommended"),
                    "Analyze Build button must be highlighted when no build analysis exists.");

                var editorType = typeof(MeshiaCascadingAvatarMeshSimplifierEditor);
                const System.Reflection.BindingFlags nonPublicInstance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                const System.Reflection.BindingFlags nonPublicStatic = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
                var currentRevision = (int)editorType.GetProperty("CurrentAnalysisRevision", nonPublicStatic).GetValue(null);
                var captureAllocations = editorType.GetMethod("CaptureAllocations", nonPublicInstance);
                var snapshot = captureAllocations.Invoke(inspector, null);
                var resultType = editorType.GetNestedType("BuildAnalysisResult", System.Reflection.BindingFlags.NonPublic);
                var currentResult = System.Activator.CreateInstance(
                    resultType,
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
                    null,
                    new[] { (object)12, 12, currentRevision, null, snapshot },
                    null);
                editorType.GetMethod("StoreBuildAnalysisResult", nonPublicStatic).Invoke(null, new[] { (object)component, currentResult });
                editorType.GetMethod("RefreshBudgetGuidance", nonPublicInstance).Invoke(inspector, new object[] { ui });

                Assert.IsFalse(analyzeButton.ClassListContains("analyze-recommended"),
                    "Analyze Build button highlight must clear when the build analysis is up to date.");

                var extremeButton = ui.Q<Button>("ExtremeDefaultsButton");
                typeof(Clickable).GetMethod("SimulateSingleClick", nonPublicInstance)
                    .Invoke(extremeButton.clickable, new object[] { null, 0 });

                Assert.IsTrue(analyzeButton.ClassListContains("analyze-recommended"),
                    "Clicking a preset must re-highlight Analyze Build because the previous analysis is now out of date.");
            }
            finally
            {
                Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(root);
            }
        }
    }
}
#endif
