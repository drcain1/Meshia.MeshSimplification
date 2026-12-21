#if ENABLE_MODULAR_AVATAR

using NUnit.Framework;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using UnityEngine;
using UnityEngine.UIElements;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public class MeshiaCascadingAvatarMeshSimplifierTests
    {
        [TestCase("Body", false)]
        [TestCase("body", false)]
        [TestCase("BODY", false)]
        [TestCase("Body_base", true)]
        [TestCase("Hair", true)]
        public void ShouldExcludeBodyByDefaultWithoutOverwritingUserChoices(string name, bool enabled)
        {
            var avatar = new GameObject("Default test");
            var meshObject = GameObject.CreatePrimitive(PrimitiveType.Cube);
            meshObject.name = name;
            meshObject.transform.SetParent(avatar.transform);
            var settings = new GameObject("Settings");
            settings.transform.SetParent(avatar.transform);
            try
            {
                var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                component.RefreshEntries();
                Assert.AreEqual(enabled, component.Entries[0].Enabled);
                component.Entries[0].Enabled = !enabled;
                component.RefreshEntries();
                Assert.AreEqual(!enabled, component.Entries[0].Enabled, "Refresh must keep a manual override.");
            }
            finally { Object.DestroyImmediate(avatar); }
        }

        [Test]
        public void ShouldPreserveAlgorithmValuesAndMapUvTarget()
        {
            Assert.AreEqual(0, (int)MeshiaCascadingSimplificationAlgorithm.BlenderDecimate);
            Assert.AreEqual(1, (int)MeshiaCascadingSimplificationAlgorithm.Meshia);
            Assert.AreEqual(2, (int)MeshiaCascadingSimplificationAlgorithm.UvLoopDissolve);
            Assert.AreEqual(3, (int)MeshiaCascadingSimplificationAlgorithm.FaQem);

            var gameObject = new GameObject("Meshia NDMF target test");
            try
            {
                var entry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(
                    gameObject.AddComponent<MeshRenderer>())
                {
                    Algorithm = MeshiaCascadingSimplificationAlgorithm.UvLoopDissolve,
                    TargetTriangleCount = 123,
                };

                var target = entry.CreateTarget(1000);
                Assert.AreEqual(MeshSimplificationTargetKind.UvLoopDissolveTriangleCount, target.Kind);
                Assert.AreEqual(123, target.Value);
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void ShouldDefaultNewEntriesToFaQemTarget()
        {
            var gameObject = new GameObject("Meshia FA-QEM target test");
            try
            {
                var entry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(
                    gameObject.AddComponent<MeshRenderer>())
                {
                    TargetTriangleCount = 123,
                };

                var target = entry.CreateTarget(1000);
                Assert.AreEqual(MeshiaCascadingSimplificationAlgorithm.FaQem, entry.Algorithm);
                Assert.AreEqual(MeshSimplificationTargetKind.FaQemTriangleCount, target.Kind);
                Assert.AreEqual(123, target.Value);
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void ShouldKeepSerializedAlgorithmSelection(int savedAlgorithm)
        {
            var entry = JsonUtility.FromJson<MeshiaCascadingAvatarMeshSimplifierRendererEntry>(
                "{\"Algorithm\":" + savedAlgorithm + ",\"TargetTriangleCount\":123,\"Enabled\":false}");

            Assert.AreEqual((MeshiaCascadingSimplificationAlgorithm)savedAlgorithm, entry.Algorithm);
            Assert.AreEqual(123, entry.TargetTriangleCount);
            Assert.IsFalse(entry.Enabled);
        }

        [Test]
        public void ShouldKeepLegacyAlgorithmWhenSerializedSelectionIsMissing()
        {
            var entry = JsonUtility.FromJson<MeshiaCascadingAvatarMeshSimplifierRendererEntry>(
                "{\"TargetTriangleCount\":123}");

            Assert.AreEqual(MeshiaCascadingSimplificationAlgorithm.BlenderDecimate, entry.Algorithm);
        }

        [TestCase(80000, 100000, 75000, 60000)]
        [TestCase(1, 3, 1, 1)]
        [TestCase(70000, 0, 0, 70000)]
        [TestCase(70000, 100000, 0, 0)]
        public void ShouldConservativelyEstimatePostAaoTriangleCount(
            int currentTriangleCount,
            int sourceTriangleCount,
            int survivingSourceTriangleCount,
            int expected)
        {
            Assert.AreEqual(
                expected,
                DownstreamTriangleEstimator.ScaleTriangleCount(
                    currentTriangleCount,
                    sourceTriangleCount,
                    survivingSourceTriangleCount));
        }

        [Test]
        public void ShouldApplyAnalyzedDownstreamDeltaToEstimateAndTarget()
        {
            const int analyzedEstimate = 81644;
            const int analyzedFinal = 70000;

            Assert.AreEqual(
                70000,
                DownstreamTriangleEstimator.ApplyAnalyzedDelta(
                    81644,
                    analyzedEstimate,
                    analyzedFinal));
            Assert.AreEqual(
                81644,
                DownstreamTriangleEstimator.GetPreDownstreamTarget(
                    70000,
                    analyzedEstimate,
                    analyzedFinal));
            Assert.AreEqual(
                65000,
                DownstreamTriangleEstimator.ApplyAnalyzedDelta(
                    76644,
                    analyzedEstimate,
                    analyzedFinal));
        }

        [Test]
        public void ShouldDescribeFloorLimitersAndStricterDefaultsInBudgetBreakdown()
        {
            var previousLocale = MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider.CurrentLocale;
            var go = new GameObject("Floor hint test", typeof(MeshRenderer));
            try
            {
                MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider.CurrentLocale = "en";
                var entry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(go.GetComponent<MeshRenderer>())
                {
                    Enabled = true,
                    Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem,
                    TargetTriangleCount = 1000,
                };
                entry.ProtectedAreas.Add(new DecimationMask { Enabled = true, Kind = DecimationMaskKind.MaterialSlots });

                var floorHint = MeshiaCascadingAvatarMeshSimplifierEditor.DescribeBudgetFloorHints(entry, 1450, hasLooserPeerDeviation: true);
                StringAssert.Contains("+450 above target", floorHint);
                StringAssert.Contains("Protected areas", floorHint);
                StringAssert.Contains("Max Surface Deviation (0.0005)", floorHint);
                StringAssert.Contains("Preserve Border Edges", floorHint);

                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                try
                {
                    var scaledFloorHint = MeshiaCascadingAvatarMeshSimplifierEditor.DescribeBudgetFloorHints(
                        entry, 1450, hasLooserPeerDeviation: true, cube.GetComponent<Renderer>());
                    StringAssert.Contains("Max Surface Deviation (0.0005, ~0.87 mm)", scaledFloorHint);
                }
                finally { Object.DestroyImmediate(cube); }

                var stricterHint = MeshiaCascadingAvatarMeshSimplifierEditor.DescribeBudgetFloorHints(entry, 1000, hasLooserPeerDeviation: true);
                StringAssert.Contains("stricter default surface deviation (0.0005)", stricterHint);

                entry.Options.FaQem.MaxSurfaceDeviation = 0.002f;
                Assert.AreEqual(string.Empty,
                    MeshiaCascadingAvatarMeshSimplifierEditor.DescribeBudgetFloorHints(entry, 1000, hasLooserPeerDeviation: true));
            }
            finally
            {
                Object.DestroyImmediate(go);
                MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider.CurrentLocale = previousLocale;
            }
        }

        [Test]
        public void ShouldSurfaceUnmappedSurvivingBuildRenderersAndAddThemToMeshia()
        {
            var previousLocale = MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider.CurrentLocale;
            var previousPreviewDepth = nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth;
            nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousPreviewDepth + 1;
            var avatar = new GameObject("Unmapped build renderer test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var mapped = GameObject.CreatePrimitive(PrimitiveType.Cube);
            mapped.name = "MappedCube";
            mapped.transform.SetParent(avatar.transform);
            var settings = new GameObject("Settings");
            settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            // Inactive toggleable clothing is skipped by RefreshEntries.
            var unmapped = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            unmapped.name = "UnmappedSphere";
            unmapped.transform.SetParent(avatar.transform);
            unmapped.SetActive(false);
            var inspector = UnityEditor.Editor.CreateEditor(component);
            // Simulate build-only generated meshes added after RefreshEntries (during NDMF build).
            var generated = GameObject.CreatePrimitive(PrimitiveType.Quad);
            generated.name = "GeneratedBlocker";
            generated.transform.SetParent(avatar.transform);
            var aaoMerged = GameObject.CreatePrimitive(PrimitiveType.Quad);
            aaoMerged.name = "$$AAO_AUTO_MERGE_SKINNED_MESH_0";
            aaoMerged.transform.SetParent(avatar.transform);
            const System.Reflection.BindingFlags inst = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            const System.Reflection.BindingFlags stat = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var type = inspector.GetType();
            var key = (string)type.GetMethod("GetBuildAnalysisResultKey", stat)!.Invoke(null, new object[] { component })!;
            try
            {
                MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider.CurrentLocale = "en";
                var root = inspector.CreateInspectorGUI();
                var mappedSet = new System.Collections.Generic.HashSet<Renderer> { mapped.GetComponent<Renderer>() };
                var preBuildPaths = new System.Collections.Generic.Dictionary<Renderer, string>
                {
                    [mapped.GetComponent<Renderer>()] = "MappedCube",
                    [unmapped.GetComponent<Renderer>()] = "UnmappedSphere",
                };
                var collected = MeshiaCascadingAvatarMeshSimplifierEditor.CollectUnmappedBuildRenderers(
                    avatar, mappedSet, preBuildPaths, out var totalTris);
                Assert.Greater(totalTris, 0);
                Assert.AreEqual(2, collected.Length, "Must capture scene-backed UnmappedSphere + GeneratedBlocker and ignore MappedCube & $$AAO_.");
                Assert.AreEqual("UnmappedSphere", collected[0].Name);
                Assert.IsFalse(collected[0].GeneratedInBuild);
                Assert.AreEqual("GeneratedBlocker", collected[1].Name);
                Assert.IsTrue(collected[1].GeneratedInBuild);

                var allocations = type.GetMethod("CaptureAllocations", inst)!.Invoke(inspector, null)!;
                allocations.GetType().GetField("Outputs")!.SetValue(allocations, new[] { 12 });
                allocations.GetType().GetField("UnmappedRenderers")!.SetValue(allocations, collected);
                var analysisType = type.GetNestedType("BuildAnalysisResult", System.Reflection.BindingFlags.NonPublic)!;
                var rev = (int)type.GetProperty("CurrentAnalysisRevision", stat)!.GetValue(null)!;
                var analysis = System.Activator.CreateInstance(
                    analysisType,
                    inst | System.Reflection.BindingFlags.Public,
                    null,
                    new[] { (object)totalTris, totalTris, rev, null, allocations },
                    null)!;
                type.GetMethod("StoreBuildAnalysisResult", stat)!.Invoke(null, new object[] { component, analysis });

                root.Q<UnityEngine.UIElements.Foldout>("BudgetBreakdown").value = true;
                type.GetMethod("RefreshBudgetGuidance", inst)!.Invoke(inspector, new object[] { root });

                var unmappedRows = root.Query<UnityEngine.UIElements.VisualElement>("UnmappedBudgetMeshRow").ToList();
                Assert.AreEqual(2, unmappedRows.Count);
                StringAssert.Contains("UnmappedSphere", unmappedRows[0].Q<UnityEngine.UIElements.Label>().text);
                var addButton = unmappedRows[0].Q<UnityEngine.UIElements.Button>();
                Assert.IsNotNull(addButton);
                Assert.AreEqual("Add to Meshia", addButton.text);
                StringAssert.Contains("GeneratedBlocker", unmappedRows[1].Q<UnityEngine.UIElements.Label>().text);
                Assert.IsNull(unmappedRows[1].Q<UnityEngine.UIElements.Button>(), "Build-generated meshes must not show an Add button.");

                typeof(UnityEngine.UIElements.Clickable)
                    .GetMethod("SimulateSingleClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(addButton.clickable, new object?[] { null, 0 });

                Assert.AreEqual(2, component.Entries.Count);
                Assert.AreSame(unmapped, component.Entries[1].RendererObjectReference.Get(component));
                var remainingUnmapped = root.Query<UnityEngine.UIElements.VisualElement>("UnmappedBudgetMeshRow").ToList();
                Assert.AreEqual(1, remainingUnmapped.Count, "Once added, UnmappedSphere must disappear while GeneratedBlocker remains.");
                StringAssert.Contains("GeneratedBlocker", remainingUnmapped[0].Q<UnityEngine.UIElements.Label>().text);
            }
            finally
            {
                ((System.Collections.IDictionary)type.GetField("BuildAnalysisCache", stat)!.GetValue(null)!).Remove(key);
                UnityEditor.SessionState.EraseString(key);
                UnityEditor.Undo.ClearUndo(component);
                Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider.CurrentLocale = previousLocale;
                nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousPreviewDepth;
            }
        }

        [Test]
        public void ShouldDiscoverInactiveMaToggleableRenderersWithoutMutatingComponentOrIncludingBackups()
        {
            var avatar = new GameObject("InactiveToggleDiscoveryTest", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            try
            {
                var activeShirt = GameObject.CreatePrimitive(PrimitiveType.Cube);
                activeShirt.name = "ActiveShirt";
                activeShirt.transform.SetParent(avatar.transform, false);

                var toggleOutfitRoot = new GameObject("ToggleJacketRoot");
                toggleOutfitRoot.transform.SetParent(avatar.transform, false);
                var toggleJacket = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                toggleJacket.name = "ToggleJacket";
                toggleJacket.transform.SetParent(toggleOutfitRoot.transform, false);
                var independentlyDisabledChild = GameObject.CreatePrimitive(PrimitiveType.Quad);
                independentlyDisabledChild.name = "DisabledSubProp";
                independentlyDisabledChild.transform.SetParent(toggleOutfitRoot.transform, false);
                independentlyDisabledChild.SetActive(false);
                toggleOutfitRoot.SetActive(false);

                var editorOnlyToggled = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                editorOnlyToggled.name = "EditorOnlyToggled";
                editorOnlyToggled.tag = "EditorOnly";
                editorOnlyToggled.transform.SetParent(avatar.transform, false);
                editorOnlyToggled.SetActive(false);

                var unusedBackup = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                unusedBackup.name = "UnusedBackup";
                unusedBackup.transform.SetParent(avatar.transform, false);
                unusedBackup.SetActive(false);

                var toggleHost = new GameObject("ToggleHost");
                toggleHost.transform.SetParent(avatar.transform, false);
                var maToggle = toggleHost.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarObjectToggle>();
                var jacketRef = new nadena.dev.modular_avatar.core.AvatarObjectReference();
                jacketRef.Set(toggleOutfitRoot);
                var editorOnlyRef = new nadena.dev.modular_avatar.core.AvatarObjectReference();
                editorOnlyRef.Set(editorOnlyToggled);
                maToggle.Objects = new System.Collections.Generic.List<nadena.dev.modular_avatar.core.ToggledObject>
                {
                    new() { Object = jacketRef, Active = true },
                    new() { Object = editorOnlyRef, Active = true },
                };

                var settings = new GameObject("Settings");
                settings.transform.SetParent(avatar.transform, false);
                var comp = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                comp.RefreshEntries();
                Assert.AreEqual(1, comp.Entries.Count, "RefreshEntries must only auto-register active renderers.");

                var exclude = new System.Collections.Generic.HashSet<Renderer> { activeShirt.GetComponent<Renderer>() };
                var discovered = MeshiaCascadingAvatarMeshSimplifierEditor.DiscoverInactiveToggleableRenderers(comp, exclude);

                Assert.AreEqual(1, discovered.Count,
                    "Discovery hint must surface only the inactive MA ObjectToggle mesh, skipping active, EditorOnly, and unreferenced backup meshes.");
                Assert.AreSame(toggleJacket.GetComponent<Renderer>(), discovered[0].Renderer);
                Assert.Greater(discovered[0].TriangleCount, 0);
                Assert.AreEqual(1, comp.Entries.Count, "Discovery hint must remain strictly non-destructive.");
            }
            finally
            {
                Object.DestroyImmediate(avatar);
            }
        }
    }
}

#endif
