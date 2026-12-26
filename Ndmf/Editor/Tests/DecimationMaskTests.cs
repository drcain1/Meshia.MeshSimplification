#nullable enable
using System;
using System.Linq;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public class DecimationMaskTests
    {
        [Test]
        public void ShouldKeepSavedPrefabMaskSettingsAndRefreshReimportedPaint()
        {
            var folder = "Assets/MeshiaMaskValidation_" + Guid.NewGuid().ToString("N");
            // Round-trip serialized settings in a private scene without switching
            // the user's working scene or prompting to save it.
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            UnityEditor.AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            var pixels = new Texture2D(16, 16, TextureFormat.RGBA32, false, true);
            try
            {
                var root = new GameObject("Saved mask avatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
                var child = new GameObject("Mesh", typeof(MeshFilter), typeof(MeshRenderer));
                child.transform.SetParent(root.transform);
                var mesh = CutMeshPreparationTests.Grid();
                UnityEditor.AssetDatabase.CreateAsset(mesh, folder + "/mesh.asset");
                child.GetComponent<MeshFilter>().sharedMesh = mesh;
                var path = folder + "/mask.png";
                pixels.SetPixels(Enumerable.Range(0, 256).Select(i => i % 16 < 4 ? Color.white : Color.black).ToArray());
                pixels.Apply();
                System.IO.File.WriteAllBytes(path, pixels.EncodeToPNG());
                UnityEditor.AssetDatabase.ImportAsset(path);
                var importer = (UnityEditor.TextureImporter)UnityEditor.AssetImporter.GetAtPath(path);
                importer.sRGBTexture = false;
                importer.textureCompression = UnityEditor.TextureImporterCompression.Uncompressed;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.SaveAndReimport();
                var texture = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                var settings = new GameObject("Settings"); settings.transform.SetParent(root.transform);
                var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                component.AutoAdjustEnabled = false;
                component.Entries.Add(new MeshiaCascadingAvatarMeshSimplifierRendererEntry(child.GetComponent<Renderer>())
                {
                    Enabled = true, TargetTriangleCount = 180,
                    ProtectedAreas = new System.Collections.Generic.List<DecimationMask>
                    {
                        new DecimationMask { Enabled = true, MaterialSlot = 0, Texture = texture, SourceMesh = mesh }
                    }
                });
                var before = DecimationMasks.Resolve(child.GetComponent<Renderer>(), mesh);
                Assert.Greater(before.Count, 0);
                Assert.Less(before.Count, mesh.vertexCount);
                var prefabPath = folder + "/test.prefab";
                Assert.IsNotNull(UnityEditor.PrefabUtility.SaveAsPrefabAsset(root, prefabPath));
                Object.DestroyImmediate(root);
                UnityEditor.AssetDatabase.ImportAsset(prefabPath, UnityEditor.ImportAssetOptions.ForceUpdate);
                var prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                var reloadedRoot = (GameObject)UnityEditor.PrefabUtility.InstantiatePrefab(prefab, scene);
                var restored = reloadedRoot.GetComponentInChildren<MeshiaCascadingAvatarMeshSimplifier>();
                var entry = restored.Entries.Single();
                Assert.IsFalse(restored.AutoAdjustEnabled);
                Assert.AreEqual(180, entry.TargetTriangleCount);
                var mask = entry.ProtectedAreas.Single();
                Assert.IsTrue(mask.Enabled);
                Assert.AreEqual(0, mask.MaterialSlot);
                Assert.AreEqual(path, UnityEditor.AssetDatabase.GetAssetPath(mask.Texture));
                Assert.AreSame(mesh, mask.SourceMesh);
                var renderer = entry.RendererObjectReference.Get(restored).GetComponent<Renderer>();
                Assert.NotNull(renderer);
                Assert.AreEqual(before, DecimationMasks.Resolve(renderer, mesh));

                pixels.SetPixels(Enumerable.Repeat(Color.black, 256).ToArray()); pixels.Apply();
                System.IO.File.WriteAllBytes(path, pixels.EncodeToPNG());
                UnityEditor.AssetDatabase.ImportAsset(path, UnityEditor.ImportAssetOptions.ForceUpdate);
                Assert.AreEqual(0, DecimationMasks.Resolve(renderer, mesh).Count,
                    "Saving edited paint must invalidate the cached selection.");
            }
            finally
            {
                Object.DestroyImmediate(pixels);
                if (scene.IsValid() && scene.isLoaded) UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
                UnityEditor.AssetDatabase.DeleteAsset(folder);
                DecimationMasks.Clear();
            }
        }

        public class MaskDrawerWindow : UnityEditor.EditorWindow
        {
            internal UnityEditor.SerializedObject Serialized;
            internal Vector2 TogglePosition;
            private readonly DecimationMaskDrawer drawer = new DecimationMaskDrawer();

            private void OnGUI()
            {
                if (Serialized == null || Serialized.targetObject == null)
                {
                    Close();
                    return;
                }
                Serialized.Update();
                UnityEditor.EditorGUIUtility.labelWidth = 180;
                // SendEvent coordinates include the window's title bar.
                TogglePosition = GUIUtility.GUIToScreenPoint(new Vector2(198, 19)) - position.position;
                var listProp = Serialized.FindProperty("ProtectedAreas");
                if (listProp == null || listProp.arraySize == 0) return;
                var property = listProp.GetArrayElementAtIndex(0);
                // Like the UI Toolkit IMGUIContainer, the host does not apply edits.
                drawer.OnGUI(new Rect(10, 10, 440, 160), property, GUIContent.none);
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ShouldPersistMaskCheckboxClicksAndUndo()
        {
            var go = new GameObject("Mask checkbox test", typeof(MeshRenderer), typeof(MeshiaMeshSimplifier));
            var component = go.GetComponent<MeshiaMeshSimplifier>();
            component.enabled = false; // This UI-only fixture has no mesh to preview.
            component.ProtectedAreas.Add(new DecimationMask { Enabled = false });
            var window = ScriptableObject.CreateInstance<MaskDrawerWindow>();
            var serialized = new UnityEditor.SerializedObject(component);
            try
            {
                window.Serialized = serialized;
                window.position = new Rect(50, 50, 460, 200);
                window.Show();
                for (var i = 0; i < 5; i++) yield return null;
                window.SendEvent(new Event { type = EventType.Repaint });
                Assert.AreNotEqual(Vector2.zero, window.TogglePosition, "The test window must draw before sending clicks.");
                foreach (var expected in new[] { true, false })
                {
                    UnityEditor.Undo.IncrementCurrentGroup();
                    window.SendEvent(new Event { type = EventType.MouseDown, button = 0, mousePosition = window.TogglePosition });
                    window.SendEvent(new Event { type = EventType.MouseUp, button = 0, mousePosition = window.TogglePosition });
                    for (var i = 0; i < 3; i++) yield return null;
                    Assert.AreEqual(expected, component.ProtectedAreas[0].Enabled, "Checkbox changes must survive the next serialized refresh.");
                }
                UnityEditor.Undo.FlushUndoRecordObjects();
                UnityEditor.Undo.PerformUndo();
                for (var i = 0; i < 3; i++) yield return null;
                Assert.IsTrue(component.ProtectedAreas[0].Enabled, "Undo must restore enabled protection.");
            }
            finally
            {
                window.Serialized = null;
                window.Close();
                serialized.Dispose();
                UnityEditor.Undo.ClearUndo(component);
                Object.DestroyImmediate(go);
            }
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void ShouldUseTheSameMaskInNdmfBuildAndDirectReduction(bool cascading, bool inactive)
        {
            var root = new GameObject("Masked avatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var child = new GameObject("Masked mesh", typeof(MeshFilter), typeof(MeshRenderer));
            child.transform.SetParent(root.transform);
            var source = CutMeshPreparationTests.Grid();
            child.GetComponent<MeshFilter>().sharedMesh = source;
            var texture = new Texture2D(16, 16, TextureFormat.RGBA32, false, true);
            var expected = new Mesh();
            Mesh output = null;
            try
            {
                texture.wrapMode = TextureWrapMode.Clamp;
                texture.SetPixels(Enumerable.Range(0, 256).Select(i => i % 16 < 4 ? Color.white : Color.black).ToArray());
                texture.Apply();
                var mask = new DecimationMask { Texture = texture, SourceMesh = source };
                var options = MeshSimplifierOptions.Default.WithoutProtections();
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 180 };
                if (cascading)
                {
                    var settings = new GameObject("Settings"); settings.transform.SetParent(root.transform);
                    var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                    component.Entries.Add(new MeshiaCascadingAvatarMeshSimplifierRendererEntry(child.GetComponent<Renderer>())
                    {
                        Enabled = true, TargetTriangleCount = 180, Options = options,
                        ProtectedAreas = new System.Collections.Generic.List<DecimationMask> { mask }
                    });
                }
                else
                {
                    var component = child.AddComponent<MeshiaMeshSimplifier>();
                    component.target = target; component.options = options; component.ProtectedAreas.Add(mask);
                }
                var protection = DecimationMasks.Select(source, new[] { mask });
                root.SetActive(!inactive);
                MeshSimplifier.SimplifyWithReport(source, target, options, null, expected, protection);
                if (expected.triangles.Length / 3 > 181)
                    UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("retained.*triangles"));
                var context = new nadena.dev.ndmf.BuildContext(root, null, false);
                typeof(NdmfPlugin).GetMethod("Simplify", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                    .Invoke(null, new object[] { context });
                output = child.GetComponent<MeshFilter>().sharedMesh;
                CollectionAssert.AreEqual(expected.vertices, output.vertices);
                CollectionAssert.AreEqual(expected.triangles, output.triangles);
                CollectionAssert.AreEqual(expected.uv, output.uv);
                Assert.Less(output.triangles.Length, source.triangles.Length);
                Assert.AreEqual(source.blendShapeCount, output.blendShapeCount);
            }
            finally
            {
                Object.DestroyImmediate(root); Object.DestroyImmediate(texture); Object.DestroyImmediate(expected);
                if (output != null && output != source) Object.DestroyImmediate(output);
                Object.DestroyImmediate(source); DecimationMasks.Clear();
            }
        }

        [TestCase(TextureWrapMode.Clamp, 0f)]
        [TestCase(TextureWrapMode.Repeat, 1f)]
        [TestCase(TextureWrapMode.Mirror, 1f)]
        public void ShouldProtectPaintInsideTriangleWithUnpaintedCorners(TextureWrapMode wrap, float offset)
        {
            var mesh = new Mesh{vertices = new[]{Vector3.zero, Vector3.right, Vector3.up}, triangles = new[]{0, 1, 2}, uv = new[]{new Vector2(.05f + offset, .05f), new Vector2(.95f + offset, .05f), new Vector2(.5f + offset, .95f)}};
            var texture = new Texture2D(16, 16, TextureFormat.RGBA32, false, true);
            texture.wrapMode = wrap;
            try
            {
                texture.SetPixels(Enumerable.Repeat(Color.black, 256).ToArray());
                texture.SetPixel(8, 8, Color.white);
                texture.Apply();
                var selection = DecimationMasks.Select(mesh, new[]{new DecimationMask{Texture = texture}});
                Assert.AreEqual(3, selection.Count);
                texture.SetPixel(8, 8, Color.black);
                texture.Apply();
                Assert.AreEqual(0, DecimationMasks.Select(mesh, new[]{new DecimationMask{Texture = texture}}).Count);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void ShouldResolveSiblingSettingsAndInvalidatePaintedTexture()
        {
            var root = new GameObject("Avatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var rendererObject = new GameObject("Mesh", typeof(MeshRenderer), typeof(MeshFilter));
            rendererObject.transform.SetParent(root.transform);
            var settings = new GameObject("Settings");
            settings.transform.SetParent(root.transform);
            var source = CutMeshPreparationTests.Grid();
            var texture = new Texture2D(1, 1);
            try
            {
                rendererObject.GetComponent<MeshFilter>().sharedMesh = source;
                var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                component.RefreshEntries();
                component.Entries[0].Enabled = true;
                component.Entries[0].ProtectedAreas.Add(new DecimationMask{Texture = texture});
                texture.SetPixel(0, 0, Color.black);
                texture.Apply();
                var renderer = rendererObject.GetComponent<Renderer>();
                Assert.AreEqual(0, DecimationMasks.Resolve(renderer, source)!.Count);
                texture.SetPixel(0, 0, Color.white);
                texture.Apply();
                Assert.AreEqual(source.vertexCount, DecimationMasks.Resolve(renderer, source)!.Count);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(texture);
                DecimationMasks.Clear();
            }
        }

        [Test]
        public void ShouldKeepMeshWhenUpstreamUvLayoutChanged()
        {
            var go = new GameObject("Changed UV test", typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshiaMeshSimplifier));
            var source = CutMeshPreparationTests.Grid();
            var prepared = Object.Instantiate(source);
            var texture = new Texture2D(1, 1);
            try
            {
                go.GetComponent<MeshFilter>().sharedMesh = source;
                texture.SetPixel(0, 0, Color.black); texture.Apply();
                prepared.uv = source.uv.Select(uv => uv * .5f).ToArray();
                go.GetComponent<MeshiaMeshSimplifier>().ProtectedAreas.Add(new DecimationMask { Texture = texture, SourceMesh = source });
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("kept unchanged.*changed this mesh"));
                Assert.AreEqual(prepared.vertexCount, DecimationMasks.Resolve(go.GetComponent<Renderer>(), prepared).Count);
            }
            finally
            {
                Object.DestroyImmediate(go); Object.DestroyImmediate(source); Object.DestroyImmediate(prepared);
                Object.DestroyImmediate(texture); DecimationMasks.Clear();
            }
        }

        [Test]
        public void ShouldMatchReadableAndUnreadableMaskThresholds()
        {
            var source = CutMeshPreparationTests.Grid();
            var readable = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            var unreadable = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            try
            {
                readable.SetPixel(0, 0, new Color(.3f, .3f, .3f, 1));
                readable.Apply();
                unreadable.SetPixel(0, 0, new Color(.3f, .3f, .3f, 1));
                unreadable.Apply(false, true);
                Assert.AreEqual(DecimationMasks.Select(source, new[]{new DecimationMask{Texture = readable}}).Count, DecimationMasks.Select(source, new[]{new DecimationMask{Texture = unreadable}}).Count);
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(readable);
                Object.DestroyImmediate(unreadable);
            }
        }

        [Test]
        public void ShouldRespectMaterialSlotAndKeepSeamDuplicates()
        {
            var mesh = new Mesh{vertices = new[]{Vector3.zero, Vector3.right, Vector3.up, Vector3.zero, Vector3.left, Vector3.down}, uv = new[]{Vector2.zero, Vector2.right, Vector2.up, Vector2.zero, Vector2.right, Vector2.up}, subMeshCount = 2};
            mesh.SetTriangles(new[]{0, 1, 2}, 0);
            mesh.SetTriangles(new[]{3, 4, 5}, 1);
            var texture = new Texture2D(1, 1);
            texture.SetPixel(0, 0, Color.white);
            texture.Apply();
            try
            {
                var selected = DecimationMasks.Select(mesh, new[]{new DecimationMask{Texture = texture, MaterialSlot = 0}});
                Assert.AreEqual(4, selected.Count);
                Assert.IsTrue(selected[3]);
                Assert.IsFalse(selected[4]);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void ShouldFailClosedForMissingMaskAndChangedSourceLayout()
        {
            var go = new GameObject("Mask test", typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshiaMeshSimplifier));
            var source = CutMeshPreparationTests.Grid();
            var texture = new Texture2D(1, 1);
            try
            {
                go.GetComponent<MeshFilter>().sharedMesh = source;
                var component = go.GetComponent<MeshiaMeshSimplifier>();
                component.ProtectedAreas.Add(new DecimationMask());
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("kept unchanged.*Assign a mask"));
                Assert.AreEqual(source.vertexCount, DecimationMasks.Resolve(go.GetComponent<Renderer>(), source)!.Count);
                texture.SetPixel(0, 0, Color.black);
                texture.Apply();
                component.ProtectedAreas[0].Texture = texture;
                Assert.AreEqual(0, DecimationMasks.Resolve(go.GetComponent<Renderer>(), source)!.Count);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(texture);
                DecimationMasks.Clear();
            }
        }

        [Test]
        public void ClampMaskAtU1OrV1_DoesNotWrapToOppositeBorder()
        {
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 },
                uv = new[] { new Vector2(0.5f, 0.5f), new Vector2(1.0f, 0.5f), new Vector2(1.0f, 1.0f) },
            };
            var texture = new Texture2D(16, 16, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp };
            try
            {
                var pixels = Enumerable.Repeat(Color.black, 256).ToArray();
                for (var y = 0; y < 16; y++) pixels[y * 16] = Color.white; // left border x=0
                for (var x = 0; x < 16; x++) pixels[x] = Color.white;      // bottom border y=0
                texture.SetPixels(pixels);
                texture.Apply();
                var selection = DecimationMasks.Select(mesh, new[] { new DecimationMask { Texture = texture } });
                Assert.AreEqual(0, selection.Count, "Clamp UV at u=1/v=1 must not wrap onto u=0/v=0.");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void NaNUvInFirstVertex_FailsClosedAndProtectsTriangle()
        {
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 },
                uv = new[] { new Vector2(float.NaN, 0.5f), new Vector2(0.75f, 0.75f), new Vector2(0.8f, 0.8f) },
            };
            var texture = new Texture2D(16, 16, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp };
            try
            {
                var pixels = Enumerable.Repeat(Color.black, 256).ToArray();
                pixels[0] = Color.white;
                texture.SetPixels(pixels);
                texture.Apply();
                var selection = DecimationMasks.Select(mesh, new[] { new DecimationMask { Texture = texture } });
                Assert.AreEqual(3, selection.Count, "A triangle with NaN UV in vertex A must fail closed.");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void Resolve_WithExplicitMasksAndNonTriangleSubMesh_Succeeds()
        {
            var go = new GameObject("NonTriMaskTest", typeof(MeshFilter), typeof(MeshRenderer));
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                uv = new[] { new Vector2(float.NaN, 0f), new Vector2(0.5f, 0.5f), new Vector2(0.6f, 0.6f) },
                subMeshCount = 2,
            };
            mesh.SetIndices(new[] { 0, 1, 2 }, MeshTopology.Triangles, 0);
            mesh.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 1);
            var texture = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp };
            try
            {
                texture.SetPixels(Enumerable.Repeat(Color.black, 16).ToArray());
                texture.Apply();
                go.GetComponent<MeshFilter>().sharedMesh = mesh;
                var mask = new DecimationMask { Enabled = true, MaterialSlot = 0, Texture = texture, SourceMesh = mesh };
                var selection = DecimationMasks.Resolve(go.GetComponent<Renderer>(), mesh, new[] { mask });
                Assert.IsNotNull(selection);
                Assert.AreEqual(0, selection!.Count);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(texture);
                DecimationMasks.Clear();
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator StandaloneInspector_TranslatesProtectedAreasLabelInJapanese()
        {
            var locale = MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider.CurrentLocale;
            var go = new GameObject("StandaloneMaskLocale", typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshiaMeshSimplifier));
            var inspector = UnityEditor.Editor.CreateEditor(go.GetComponent<MeshiaMeshSimplifier>());
            var window = ScriptableObject.CreateInstance<InspectorLocalizationTests.TestWindow>();
            try
            {
                MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider.CurrentLocale = "ja";
                var root = inspector.CreateInspectorGUI();
                window.rootVisualElement.Add(root);
                window.Show();
                for (var i = 0; i < 5; i++) yield return null;
                var field = root.Query<UnityEditor.UIElements.PropertyField>().Where(f => f.bindingPath == "ProtectedAreas").First();
                Assert.AreEqual("保護する領域", field.label);
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(go);
                MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider.CurrentLocale = locale;
            }
        }

        [Test]
        public void BlendShapeProtection_AllSelectedAndNameFilterModes_SelectMovedVerticesAndSeamTwins()
        {
            var mesh = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(0, 0, 0), // 0: moved by vrc.v_aa
                    new Vector3(1, 0, 0), // 1: static
                    new Vector3(0, 1, 0), // 2: moved by EyeBlink_L frame 1
                    new Vector3(0, 0, 0), // 3: coincident seam twin of vertex 0
                    new Vector3(2, 0, 0), // 4: tiny noise (1e-6)
                    new Vector3(2, 1, 0), // 5: static
                },
                triangles = new[] { 0, 1, 2, 3, 4, 5 },
            };
            var dAa = new Vector3[6]; dAa[0] = new Vector3(0, 0, 0.01f);
            mesh.AddBlendShapeFrame("vrc.v_aa", 100f, dAa, null, null);
            var dBlink0 = new Vector3[6];
            var dBlink1 = new Vector3[6]; dBlink1[2] = new Vector3(0, -0.02f, 0);
            mesh.AddBlendShapeFrame("EyeBlink_L", 50f, dBlink0, null, null);
            mesh.AddBlendShapeFrame("EyeBlink_L", 100f, dBlink1, null, null);
            var dNoise = new Vector3[6]; dNoise[4] = new Vector3(5e-4f, 0, 0);
            mesh.AddBlendShapeFrame("SubtleMove", 100f, dNoise, null, null);

            try
            {
                var allHigherThreshold = DecimationMasks.Select(mesh, new[]
                {
                    new DecimationMask
                    {
                        Kind = DecimationMaskKind.BlendShape,
                        BlendShapeMode = BlendShapeProtectionMode.All,
                        BlendShapeDeltaThreshold = 1e-3f,
                    }
                });
                Assert.AreEqual(3, allHigherThreshold.Count, "All mode at 1e-3 threshold should protect vrc.v_aa (0 + seam twin 3) and EyeBlink_L frame 1 (2), ignoring 5e-4 SubtleMove.");
                Assert.IsTrue(allHigherThreshold[0] && allHigherThreshold[2] && allHigherThreshold[3]);
                Assert.IsFalse(allHigherThreshold[1] || allHigherThreshold[4] || allHigherThreshold[5]);

                var allDefaultThreshold = DecimationMasks.Select(mesh, new[]
                {
                    new DecimationMask
                    {
                        Kind = DecimationMaskKind.BlendShape,
                        BlendShapeMode = BlendShapeProtectionMode.All,
                    }
                });
                Assert.AreEqual(4, allDefaultThreshold.Count);
                Assert.IsTrue(allDefaultThreshold[4], "Default threshold (1e-5) should include 5e-4 vertex movement.");

                var selected = DecimationMasks.Select(mesh, new[]
                {
                    new DecimationMask
                    {
                        Kind = DecimationMaskKind.BlendShape,
                        BlendShapeMode = BlendShapeProtectionMode.Selected,
                        BlendShapeNames = new System.Collections.Generic.List<string> { "vrc.v_aa" },
                    }
                });
                Assert.AreEqual(2, selected.Count);
                Assert.IsTrue(selected[0] && selected[3]);
                Assert.IsFalse(selected[2]);

                var wildcard = DecimationMasks.Select(mesh, new[]
                {
                    new DecimationMask
                    {
                        Kind = DecimationMaskKind.BlendShape,
                        BlendShapeMode = BlendShapeProtectionMode.NameFilter,
                        BlendShapeFilter = "vrc.v_*, *blink_?",
                    }
                });
                Assert.AreEqual(3, wildcard.Count);
                Assert.IsTrue(wildcard[0] && wildcard[2] && wildcard[3]);

                var substring = DecimationMasks.Select(mesh, new[]
                {
                    new DecimationMask
                    {
                        Kind = DecimationMaskKind.BlendShape,
                        BlendShapeMode = BlendShapeProtectionMode.NameFilter,
                        BlendShapeFilter = "blink",
                    }
                });
                Assert.AreEqual(1, substring.Count);
                Assert.IsTrue(substring[2]);

                var countsDefault = DecimationMasks.GetBlendShapeMovedVertexCounts(mesh, DecimationMask.DefaultBlendShapeDeltaThreshold);
                CollectionAssert.AreEqual(new[] { 1, 1, 1 }, countsDefault);
                var countsHigher = DecimationMasks.GetBlendShapeMovedVertexCounts(mesh, 1e-3f);
                CollectionAssert.AreEqual(new[] { 1, 1, 0 }, countsHigher);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }

        [Test]
        public void BlendShapeProtection_WorksWithoutUv0OrAfterUvChange_AndUnionsWithPaintedMask()
        {
            var go = new GameObject("BlendShape UV test", typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshiaMeshSimplifier));
            var noUvMesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 },
            };
            noUvMesh.AddBlendShapeFrame("Move0", 100f, new[] { Vector3.forward * 0.01f, Vector3.zero, Vector3.zero }, null, null);

            var uvMesh = CutMeshPreparationTests.Grid();
            var preparedChangedUv = Object.Instantiate(uvMesh);
            preparedChangedUv.uv = uvMesh.uv.Select(u => u * 0.5f).ToArray();
            var shapeDelta = new Vector3[uvMesh.vertexCount];
            shapeDelta[uvMesh.vertexCount - 1] = Vector3.up * 0.02f;
            uvMesh.AddBlendShapeFrame("CornerMove", 100f, shapeDelta, null, null);
            preparedChangedUv.AddBlendShapeFrame("CornerMove", 100f, shapeDelta, null, null);

            var texture = new Texture2D(16, 16, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp };
            try
            {
                var noUvSelection = DecimationMasks.Select(noUvMesh, new[]
                {
                    new DecimationMask
                    {
                        Kind = DecimationMaskKind.BlendShape,
                        BlendShapeMode = BlendShapeProtectionMode.Selected,
                        BlendShapeNames = new System.Collections.Generic.List<string> { "Move0" },
                    }
                });
                Assert.AreEqual(1, noUvSelection.Count);
                Assert.IsTrue(noUvSelection[0]);

                go.GetComponent<MeshFilter>().sharedMesh = uvMesh;
                var component = go.GetComponent<MeshiaMeshSimplifier>();
                var blendMask = new DecimationMask
                {
                    Kind = DecimationMaskKind.BlendShape,
                    BlendShapeMode = BlendShapeProtectionMode.Selected,
                    BlendShapeNames = new System.Collections.Generic.List<string> { "CornerMove" },
                };
                component.ProtectedAreas.Add(blendMask);
                var afterUvChange = DecimationMasks.Resolve(go.GetComponent<Renderer>(), preparedChangedUv);
                Assert.AreEqual(1, afterUvChange!.Count, "BlendShape-only protection must not fail when an upstream step changes UVs.");
                Assert.IsTrue(afterUvChange[uvMesh.vertexCount - 1]);

                var pixels = Enumerable.Repeat(Color.black, 256).ToArray();
                pixels[0] = Color.white;
                texture.SetPixels(pixels);
                texture.Apply();
                var paintedOnly = DecimationMasks.Select(uvMesh, new[] { new DecimationMask { Texture = texture } });
                Assert.IsFalse(paintedOnly[uvMesh.vertexCount - 1]);
                var combined = DecimationMasks.Select(uvMesh, new[] { new DecimationMask { Texture = texture }, blendMask });
                Assert.AreEqual(paintedOnly.Count + 1, combined.Count);
                Assert.IsTrue(combined[uvMesh.vertexCount - 1]);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(noUvMesh);
                Object.DestroyImmediate(uvMesh);
                Object.DestroyImmediate(preparedChangedUv);
                Object.DestroyImmediate(texture);
                DecimationMasks.Clear();
            }
        }

        [Test]
        public void BlendShapeProtection_FailsClosedForEmptySelectionMissingShapeOrUnmatchedFilter()
        {
            var go = new GameObject("BlendShape fail-closed", typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshiaMeshSimplifier));
            var mesh = CutMeshPreparationTests.Grid();
            var d = new Vector3[mesh.vertexCount]; d[0] = Vector3.up * 0.01f;
            mesh.AddBlendShapeFrame("Smile", 100f, d, null, null);
            try
            {
                go.GetComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.GetComponent<Renderer>();

                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Select at least one blendshape"));
                var emptySelected = DecimationMasks.Resolve(renderer, mesh, new[]
                {
                    new DecimationMask { Kind = DecimationMaskKind.BlendShape, BlendShapeMode = BlendShapeProtectionMode.Selected }
                });
                Assert.AreEqual(mesh.vertexCount, emptySelected!.Count);

                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("not found on this mesh"));
                var missingShape = DecimationMasks.Resolve(renderer, mesh, new[]
                {
                    new DecimationMask
                    {
                        Kind = DecimationMaskKind.BlendShape,
                        BlendShapeMode = BlendShapeProtectionMode.Selected,
                        BlendShapeNames = new System.Collections.Generic.List<string> { "Smile", "DeletedShape" },
                    }
                });
                Assert.AreEqual(mesh.vertexCount, missingShape!.Count);

                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Enter a blendshape filter"));
                var emptyFilter = DecimationMasks.Resolve(renderer, mesh, new[]
                {
                    new DecimationMask { Kind = DecimationMaskKind.BlendShape, BlendShapeMode = BlendShapeProtectionMode.NameFilter, BlendShapeFilter = "   " }
                });
                Assert.AreEqual(mesh.vertexCount, emptyFilter!.Count);

                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("No blendshapes matched filter"));
                var unmatchedFilter = DecimationMasks.Resolve(renderer, mesh, new[]
                {
                    new DecimationMask { Kind = DecimationMaskKind.BlendShape, BlendShapeMode = BlendShapeProtectionMode.NameFilter, BlendShapeFilter = "Frown*" }
                });
                Assert.AreEqual(mesh.vertexCount, unmatchedFilter!.Count);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BlendShapeProtection_NdmfBuildMatchesDirectReductionAndPreservesMovedVertices(bool cascading)
        {
            var root = new GameObject("BlendShape NDMF avatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var child = new GameObject("BlendShape mesh", typeof(MeshFilter), typeof(MeshRenderer));
            child.transform.SetParent(root.transform);
            var source = CutMeshPreparationTests.Grid();
            var verts = source.vertices;
            var minX = verts.Min(v => v.x);
            var maxX = verts.Max(v => v.x);
            var cutoffX = Mathf.Lerp(minX, maxX, 0.25f);
            var delta = new Vector3[verts.Length];
            var protectedPositions = new System.Collections.Generic.List<Vector3>();
            for (var i = 0; i < verts.Length; i++)
            {
                if (verts[i].x <= cutoffX + 1e-4f)
                {
                    delta[i] = new Vector3(0, 0, 0.02f);
                    protectedPositions.Add(verts[i]);
                }
            }
            source.AddBlendShapeFrame("vrc.v_aa", 100f, delta, null, null);
            child.GetComponent<MeshFilter>().sharedMesh = source;

            var expected = new Mesh();
            Mesh? output = null;
            try
            {
                var mask = new DecimationMask
                {
                    Kind = DecimationMaskKind.BlendShape,
                    BlendShapeMode = BlendShapeProtectionMode.NameFilter,
                    BlendShapeFilter = "vrc.v_*",
                };
                var options = MeshSimplifierOptions.Default.WithoutProtections();
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 120 };
                if (cascading)
                {
                    var settings = new GameObject("Settings"); settings.transform.SetParent(root.transform);
                    var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                    component.Entries.Add(new MeshiaCascadingAvatarMeshSimplifierRendererEntry(child.GetComponent<Renderer>())
                    {
                        Enabled = true, TargetTriangleCount = 120, Options = options,
                        ProtectedAreas = new System.Collections.Generic.List<DecimationMask> { mask }
                    });
                }
                else
                {
                    var component = child.AddComponent<MeshiaMeshSimplifier>();
                    component.target = target; component.options = options; component.ProtectedAreas.Add(mask);
                }

                var protection = DecimationMasks.Select(source, new[] { mask });
                Assert.AreEqual(protectedPositions.Count, protection.Count);
                MeshSimplifier.SimplifyWithReport(source, target, options, null, expected, protection);
                if (expected.triangles.Length / 3 > 121)
                    UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("retained.*triangles"));

                var context = new nadena.dev.ndmf.BuildContext(root, null, false);
                typeof(NdmfPlugin).GetMethod("Simplify", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                    .Invoke(null, new object[] { context });
                output = child.GetComponent<MeshFilter>().sharedMesh;

                CollectionAssert.AreEqual(expected.vertices, output.vertices);
                CollectionAssert.AreEqual(expected.triangles, output.triangles);
                Assert.Less(output.triangles.Length, source.triangles.Length);
                Assert.AreEqual(source.blendShapeCount, output.blendShapeCount);
                foreach (var pos in protectedPositions)
                {
                    Assert.IsTrue(output.vertices.Any(v => (v - pos).sqrMagnitude < 1e-8f),
                        $"Protected blendshape vertex {pos} was lost or moved.");
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(expected);
                if (output != null && output != source) Object.DestroyImmediate(output);
                Object.DestroyImmediate(source);
                DecimationMasks.Clear();
            }
        }

        [Test]
        public void BlendShapeProtection_UpdatesConfigurationSignatureAndCacheOnChanges()
        {
            var go = new GameObject("BlendShape cache test", typeof(MeshFilter), typeof(MeshRenderer));
            var mesh = CutMeshPreparationTests.Grid();
            var dA = new Vector3[mesh.vertexCount]; dA[0] = Vector3.up * 0.01f;
            var dB = new Vector3[mesh.vertexCount]; dB[1] = Vector3.up * 0.02f; dB[2] = Vector3.up * 0.0005f;
            mesh.AddBlendShapeFrame("ShapeA", 100f, dA, null, null);
            mesh.AddBlendShapeFrame("ShapeB", 100f, dB, null, null);
            try
            {
                go.GetComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.GetComponent<Renderer>();
                var mask = new DecimationMask
                {
                    Kind = DecimationMaskKind.BlendShape,
                    BlendShapeMode = BlendShapeProtectionMode.Selected,
                    BlendShapeNames = new System.Collections.Generic.List<string> { "ShapeA" },
                };
                var masks = new[] { mask };

                var cfg1 = DecimationMasks.Configuration(masks);
                var sig1 = DecimationMasks.ContentSignature(masks);
                var sel1 = DecimationMasks.Resolve(renderer, mesh, masks)!;
                Assert.AreEqual(1, sel1.Count);

                mask.BlendShapeNames.Add("ShapeB");
                Assert.AreNotEqual(cfg1, DecimationMasks.Configuration(masks));
                Assert.AreNotEqual(sig1, DecimationMasks.ContentSignature(masks));
                var sel2 = DecimationMasks.Resolve(renderer, mesh, masks)!;
                Assert.AreEqual(3, sel2.Count);

                mask.BlendShapeDeltaThreshold = 0.001f;
                var sel3 = DecimationMasks.Resolve(renderer, mesh, masks)!;
                Assert.AreEqual(2, sel3.Count, "Raising threshold above 0.0005 must invalidate cache and exclude vertex 2.");
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }

        [Test]
        public void BlendShapeProtection_ExpandRadiusGrowsAlongSurfaceAcrossSeamsWithoutJumpingAirGaps()
        {
            // Strip along X in 10 mm (0.01 m) steps:
            //   x=0 (verts 0, 1) -- x=10mm (verts 2, 3) [UV seam split: verts 4, 5 at same pos] -- x=20mm (verts 6, 7) -- x=30mm (verts 8, 9)
            // Plus a disconnected island (verts 10, 11, 12) sitting only 2 mm away across air in Z!
            var mesh = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(0.00f, 0.00f, 0f), // 0 (seed)
                    new Vector3(0.00f, 0.01f, 0f), // 1 (seed)
                    new Vector3(0.01f, 0.00f, 0f), // 2 (10 mm from seed)
                    new Vector3(0.01f, 0.01f, 0f), // 3 (10 mm from seed)
                    new Vector3(0.01f, 0.00f, 0f), // 4 (seam twin of 2)
                    new Vector3(0.01f, 0.01f, 0f), // 5 (seam twin of 3)
                    new Vector3(0.02f, 0.00f, 0f), // 6 (20 mm from seed, across UV seam)
                    new Vector3(0.02f, 0.01f, 0f), // 7 (20 mm from seed, across UV seam)
                    new Vector3(0.03f, 0.00f, 0f), // 8 (30 mm from seed)
                    new Vector3(0.03f, 0.01f, 0f), // 9 (30 mm from seed)
                    new Vector3(0.00f, 0.00f, 0.002f), // 10 (disconnected island, 2 mm in air)
                    new Vector3(0.00f, 0.01f, 0.002f), // 11 (disconnected island)
                    new Vector3(0.01f, 0.00f, 0.002f), // 12 (disconnected island)
                },
                triangles = new[]
                {
                    0, 1, 2,  1, 3, 2, // quad 0..10mm
                    4, 5, 6,  5, 7, 6, // quad 10..20mm (after UV seam split)
                    6, 7, 8,  7, 9, 8, // quad 20..30mm
                    10, 11, 12,        // disconnected air-gap triangle
                },
            };
            var delta = new Vector3[13];
            delta[0] = new Vector3(0, 0, 0.005f);
            delta[1] = new Vector3(0, 0, 0.005f);
            mesh.AddBlendShapeFrame("Lip", 100f, delta, null, null);

            var go = new GameObject("BlendShape expand test", typeof(MeshFilter), typeof(MeshRenderer));
            try
            {
                go.GetComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.GetComponent<Renderer>();
                var mask = new DecimationMask
                {
                    Kind = DecimationMaskKind.BlendShape,
                    BlendShapeMode = BlendShapeProtectionMode.Selected,
                    BlendShapeNames = new System.Collections.Generic.List<string> { "Lip" },
                    BlendShapeExpandRadius = 0f,
                };
                var masks = new[] { mask };

                var sel0 = DecimationMasks.Resolve(renderer, mesh, masks)!;
                Assert.AreEqual(2, sel0.Count);
                Assert.IsTrue(sel0[0] && sel0[1]);
                Assert.IsFalse(sel0[2]);

                var cfg0 = DecimationMasks.Configuration(masks);
                var sig0 = DecimationMasks.ContentSignature(masks);

                mask.BlendShapeExpandRadius = 0.02f; // 20 mm along surface
                Assert.AreNotEqual(cfg0, DecimationMasks.Configuration(masks));
                Assert.AreNotEqual(sig0, DecimationMasks.ContentSignature(masks));

                var sel20 = DecimationMasks.Resolve(renderer, mesh, masks)!;
                Assert.AreEqual(8, sel20.Count, "20 mm surface expand must protect 0..20mm across the UV seam without jumping to 30mm or the air-gap island.");
                for (var i = 0; i <= 7; i++) Assert.IsTrue(sel20[i], $"Vertex {i} should be protected.");
                for (var i = 8; i <= 12; i++) Assert.IsFalse(sel20[i], $"Vertex {i} must not be protected.");
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }

        private Action? pendingCleanup;

        [TearDown]
        public void CleanupPendingTestResources()
        {
            var cleanup = pendingCleanup;
            pendingCleanup = null;
            cleanup?.Invoke();
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ShouldInitializeDefaultsWhenAddingProtectedAreasInInspectors()
        {
            var singleGo = new GameObject("Single mask defaults test", typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshiaMeshSimplifier));
            var single = singleGo.GetComponent<MeshiaMeshSimplifier>();
            single.enabled = false;
            var singleEditor = UnityEditor.Editor.CreateEditor(single);
            var window = ScriptableObject.CreateInstance<UnityEditor.EditorWindow>();
            var avatarRoot = new GameObject("Cascading mask defaults test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo0 = new GameObject("PartA", typeof(MeshFilter), typeof(MeshRenderer));
            meshGo0.transform.SetParent(avatarRoot.transform);
            var meshGo1 = new GameObject("PartB", typeof(MeshFilter), typeof(MeshRenderer));
            meshGo1.transform.SetParent(avatarRoot.transform);
            var mesh = CutMeshPreparationTests.Grid();
            meshGo0.GetComponent<MeshFilter>().sharedMesh = mesh;
            meshGo1.GetComponent<MeshFilter>().sharedMesh = mesh;
            var settingsGo = new GameObject("Settings");
            settingsGo.transform.SetParent(avatarRoot.transform);
            var cascade = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            cascade.enabled = false;
            cascade.RefreshEntries();
            var cascadeEditor = UnityEditor.Editor.CreateEditor(cascade);

            void Cleanup()
            {
                if (window != null)
                {
                    try { window.Close(); } catch { Object.DestroyImmediate(window); }
                }
                if (singleEditor != null) Object.DestroyImmediate(singleEditor);
                if (cascadeEditor != null) Object.DestroyImmediate(cascadeEditor);
                if (single != null) UnityEditor.Undo.ClearUndo(single);
                if (cascade != null) UnityEditor.Undo.ClearUndo(cascade);
                if (singleGo != null) Object.DestroyImmediate(singleGo);
                if (avatarRoot != null) Object.DestroyImmediate(avatarRoot);
                if (mesh != null) Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
            pendingCleanup = Cleanup;

            try
            {
                window.position = new Rect(-2000, -2000, 480, 700);
                window.Show();

                // 1. Single-mesh inspector: adding first item via '+' (AddItems) sets C# defaults.
                var singleGui = singleEditor.CreateInspectorGUI();
                window.rootVisualElement.Add(singleGui);
                for (var i = 0; i < 3; i++) yield return null;

                var singleList = singleGui.Q<ListView>();
                Assert.IsNotNull(singleList, "MeshiaMeshSimplifierEditor must render a ListView for ProtectedAreas.");

                singleList.viewController.AddItems(1);
                for (var i = 0; i < 2; i++) yield return null;

                Assert.AreEqual(1, single.ProtectedAreas.Count);
                Assert.IsTrue(single.ProtectedAreas[0].Enabled);
                Assert.AreEqual(DecimationMaskKind.PaintedTexture, single.ProtectedAreas[0].Kind);
                Assert.AreEqual(BlendShapeProtectionMode.Selected, single.ProtectedAreas[0].BlendShapeMode);
                Assert.AreEqual(DecimationMask.DefaultBlendShapeDeltaThreshold, single.ProtectedAreas[0].BlendShapeDeltaThreshold, 1e-7f);
                Assert.AreEqual(0f, single.ProtectedAreas[0].BlendShapeExpandRadius, 1e-7f);

                // 2. Customizing item 0 and growing via the ListView size field preserves item 0 and initializes items 1..2 with defaults.
                single.ProtectedAreas[0].Enabled = false;
                single.ProtectedAreas[0].MaterialSlot = 2;
                single.ProtectedAreas[0].BlendShapeDeltaThreshold = 0.005f;
                single.ProtectedAreas[0].BlendShapeExpandRadius = 0.01f;
                singleEditor.serializedObject.Update();
                for (var i = 0; i < 2; i++) yield return null;

                var sizeField = singleList.Q<TextField>(className: "unity-list-view__size-field");
                Assert.IsNotNull(sizeField, "Bound ListView should expose the array size TextField.");
                var syncDeadline = UnityEditor.EditorApplication.timeSinceStartup + 2.0;
                while (sizeField.value != "1" && UnityEditor.EditorApplication.timeSinceStartup < syncDeadline)
                    yield return null;
                sizeField.value = "3";
                for (var i = 0; i < 2; i++) yield return null;

                Assert.AreEqual(3, single.ProtectedAreas.Count);
                Assert.IsFalse(single.ProtectedAreas[0].Enabled);
                Assert.AreEqual(2, single.ProtectedAreas[0].MaterialSlot);
                Assert.AreEqual(0.005f, single.ProtectedAreas[0].BlendShapeDeltaThreshold, 1e-7f);
                Assert.AreEqual(0.01f, single.ProtectedAreas[0].BlendShapeExpandRadius, 1e-7f);
                for (var idx = 1; idx <= 2; idx++)
                {
                    Assert.IsTrue(single.ProtectedAreas[idx].Enabled);
                    Assert.AreEqual(0, single.ProtectedAreas[idx].MaterialSlot);
                    Assert.AreEqual(BlendShapeProtectionMode.Selected, single.ProtectedAreas[idx].BlendShapeMode);
                    Assert.AreEqual(DecimationMask.DefaultBlendShapeDeltaThreshold, single.ProtectedAreas[idx].BlendShapeDeltaThreshold, 1e-7f);
                    Assert.AreEqual(0f, single.ProtectedAreas[idx].BlendShapeExpandRadius, 1e-7f);
                }

                // 3. Adding another item via '+' must not overwrite custom settings on the previous last item or duplicate them onto the new item.
                single.ProtectedAreas[2].Enabled = false;
                single.ProtectedAreas[2].MaterialSlot = 1;
                single.ProtectedAreas[2].BlendShapeDeltaThreshold = 0f;
                singleEditor.serializedObject.Update();
                for (var i = 0; i < 2; i++) yield return null;

                singleList.viewController.AddItems(1);
                for (var i = 0; i < 2; i++) yield return null;

                Assert.AreEqual(4, single.ProtectedAreas.Count);
                Assert.IsFalse(single.ProtectedAreas[2].Enabled);
                Assert.AreEqual(1, single.ProtectedAreas[2].MaterialSlot);
                Assert.AreEqual(0f, single.ProtectedAreas[2].BlendShapeDeltaThreshold, 1e-7f);
                Assert.IsTrue(single.ProtectedAreas[3].Enabled);
                Assert.AreEqual(0, single.ProtectedAreas[3].MaterialSlot);
                Assert.AreEqual(BlendShapeProtectionMode.Selected, single.ProtectedAreas[3].BlendShapeMode);
                Assert.AreEqual(DecimationMask.DefaultBlendShapeDeltaThreshold, single.ProtectedAreas[3].BlendShapeDeltaThreshold, 1e-7f);
                Assert.AreEqual(0f, single.ProtectedAreas[3].BlendShapeExpandRadius, 1e-7f);

                // 4. Cascading avatar inspector: expanding a non-zero entry and adding masks initializes only that entry.
                window.rootVisualElement.Clear();
                var cascadeGui = cascadeEditor.CreateInspectorGUI();
                window.rootVisualElement.Add(cascadeGui);
                for (var i = 0; i < 4; i++) yield return null;

                var optionsToggles = cascadeGui.Query<Toggle>("OptionsToggle").ToList();
                Assert.GreaterOrEqual(optionsToggles.Count, 2);
                optionsToggles[1].value = true;
                for (var i = 0; i < 4; i++) yield return null;

                var protectedAreasFields = cascadeGui.Query<UnityEditor.UIElements.PropertyField>("ProtectedAreasField").ToList();
                Assert.GreaterOrEqual(protectedAreasFields.Count, 2);
                var cascadeMaskList = protectedAreasFields[1].Q<ListView>();
                Assert.IsNotNull(cascadeMaskList, "Expanded cascading entry must render a ListView for ProtectedAreas.");

                cascadeMaskList.viewController.AddItems(1);
                for (var i = 0; i < 2; i++) yield return null;

                Assert.AreEqual(0, cascade.Entries[0].ProtectedAreas.Count);
                Assert.AreEqual(1, cascade.Entries[1].ProtectedAreas.Count);
                Assert.IsTrue(cascade.Entries[1].ProtectedAreas[0].Enabled);
                Assert.AreEqual(BlendShapeProtectionMode.Selected, cascade.Entries[1].ProtectedAreas[0].BlendShapeMode);
                Assert.AreEqual(DecimationMask.DefaultBlendShapeDeltaThreshold, cascade.Entries[1].ProtectedAreas[0].BlendShapeDeltaThreshold, 1e-7f);
                Assert.AreEqual(0f, cascade.Entries[1].ProtectedAreas[0].BlendShapeExpandRadius, 1e-7f);
            }
            finally
            {
                pendingCleanup = null;
                Cleanup();
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ShouldUndoNewlyAddedProtectedAreaInSingleStep()
        {
            var singleGo = new GameObject("Single mask undo test", typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshiaMeshSimplifier));
            var single = singleGo.GetComponent<MeshiaMeshSimplifier>();
            single.enabled = false;
            var singleEditor = UnityEditor.Editor.CreateEditor(single);
            var window = ScriptableObject.CreateInstance<UnityEditor.EditorWindow>();

            void Cleanup()
            {
                if (window != null)
                {
                    try { window.Close(); } catch { Object.DestroyImmediate(window); }
                }
                if (singleEditor != null) Object.DestroyImmediate(singleEditor);
                if (single != null) UnityEditor.Undo.ClearUndo(single);
                if (singleGo != null) Object.DestroyImmediate(singleGo);
                DecimationMasks.Clear();
            }
            pendingCleanup = Cleanup;

            try
            {
                window.position = new Rect(-2000, -2000, 480, 500);
                window.Show();
                var singleGui = singleEditor.CreateInspectorGUI();
                window.rootVisualElement.Add(singleGui);
                for (var i = 0; i < 3; i++) yield return null;

                var singleList = singleGui.Q<ListView>();
                Assert.IsNotNull(singleList);

                UnityEditor.Undo.IncrementCurrentGroup();
                singleList.viewController.AddItems(1);
                for (var i = 0; i < 2; i++) yield return null;
                Assert.AreEqual(1, single.ProtectedAreas.Count);
                Assert.IsTrue(single.ProtectedAreas[0].Enabled);

                UnityEditor.Undo.FlushUndoRecordObjects();
                UnityEditor.Undo.PerformUndo();
                for (var i = 0; i < 2; i++) yield return null;
                Assert.AreEqual(0, single.ProtectedAreas.Count, "Undo must remove the newly added mask in one step.");
            }
            finally
            {
                pendingCleanup = null;
                Cleanup();
            }
        }

        [Test]
        public void ShouldProtectSelectedMaterialSlotsAndKeepUnselectedSubmeshesReducible()
        {
            var left = CutMeshPreparationTests.Grid();
            var right = CutMeshPreparationTests.Grid();
            var combined = new Mesh { name = "TwoSubmeshGrid" };
            var simplified = new Mesh();
            var go = new GameObject("Material slot mask test", typeof(MeshFilter), typeof(MeshRenderer));
            try
            {
                var leftVerts = left.vertices;
                var rightVerts = right.vertices.Select(v => v + new Vector3(2f, 0f, 0f)).ToArray();
                var verts = new Vector3[leftVerts.Length + rightVerts.Length];
                Array.Copy(leftVerts, 0, verts, 0, leftVerts.Length);
                Array.Copy(rightVerts, 0, verts, leftVerts.Length, rightVerts.Length);
                var leftTris = left.triangles;
                var rightTris = right.triangles.Select(t => t + leftVerts.Length).ToArray();
                combined.vertices = verts;
                combined.subMeshCount = 2;
                combined.SetTriangles(leftTris, 0);
                combined.SetTriangles(rightTris, 1);
                combined.RecalculateNormals();
                go.GetComponent<MeshFilter>().sharedMesh = combined;
                var renderer = go.GetComponent<MeshRenderer>();

                var mask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.MaterialSlots,
                    MaterialSlotIndices = new System.Collections.Generic.List<int> { 0 },
                };
                var masks = new[] { mask };

                var selection = DecimationMasks.Resolve(renderer, combined, masks)!;
                Assert.AreEqual(leftVerts.Length, selection.Count);
                for (var i = 0; i < leftVerts.Length; i++) Assert.IsTrue(selection[i]);
                for (var i = leftVerts.Length; i < verts.Length; i++) Assert.IsFalse(selection[i]);

                Assert.IsTrue(DecimationMasks.TryMeasureMaskStats(combined, mask, out var lockedVerts, out var lockedTris));
                Assert.AreEqual(leftVerts.Length, lockedVerts);
                Assert.AreEqual(leftTris.Length / 3, lockedTris);

                var cfg0 = DecimationMasks.Configuration(masks);
                var sig0 = DecimationMasks.ContentSignature(masks);

                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = false;
                MeshSimplifier.SimplifyWithReport(
                    combined,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = leftTris.Length / 3 + 6 },
                    options,
                    null,
                    simplified,
                    selection);

                Assert.AreEqual(leftTris.Length / 3, simplified.GetTriangles(0).Length / 3,
                    "Protected material slot 0 must retain 100% of its triangles.");
                Assert.Less(simplified.GetTriangles(1).Length / 3, rightTris.Length / 3,
                    "Unprotected material slot 1 must still simplify.");

                mask.MaterialSlotIndices.Add(1);
                Assert.AreNotEqual(cfg0, DecimationMasks.Configuration(masks));
                Assert.AreNotEqual(sig0, DecimationMasks.ContentSignature(masks));

                // Fail-safe on missing or empty material slots
                var invalidMask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.MaterialSlots,
                    MaterialSlotIndices = new System.Collections.Generic.List<int> { 99 },
                };
                Assert.IsFalse(DecimationMasks.TryMeasureMaskStats(combined, invalidMask, out _, out _));
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Selected material slot 99"));
                var failSafe = DecimationMasks.Resolve(renderer, combined, new[] { invalidMask })!;
                Assert.AreEqual(verts.Length, failSafe.Count, "Missing material slot must fail safe by keeping all vertices protected.");
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(left);
                Object.DestroyImmediate(right);
                Object.DestroyImmediate(combined);
                Object.DestroyImmediate(simplified);
                DecimationMasks.Clear();
            }
        }

        [Test]
        public void ShouldProtectSelectedBoneWeightsWithCombinedThresholdChildrenFilterExpandAndFailSafe()
        {
            var mesh = CutMeshPreparationTests.Grid();
            var simplified = new Mesh();
            var root = new GameObject("BoneMaskRig");
            var branchA = new GameObject("BranchA");
            var leafA = new GameObject("LeafA");
            var branchB = new GameObject("BranchB");
            var meshGo = new GameObject("SkinnedGrid", typeof(SkinnedMeshRenderer));
            var staticGo = new GameObject("StaticGrid", typeof(MeshFilter), typeof(MeshRenderer));
            var unskinnedGo = new GameObject("Unskinned", typeof(SkinnedMeshRenderer));
            var unskinnedMesh = CutMeshPreparationTests.Grid();
            try
            {
                branchA.transform.SetParent(root.transform, false);
                leafA.transform.SetParent(branchA.transform, false);
                branchB.transform.SetParent(root.transform, false);
                meshGo.transform.SetParent(root.transform, false);

                var verts = mesh.vertices;
                var weights = new BoneWeight[verts.Length];
                var leftCount = 0;
                var midCount = 0;
                var rightCount = 0;
                for (var i = 0; i < verts.Length; i++)
                {
                    var x = verts[i].x;
                    if (x < 0.045f)
                    {
                        // Columns 0..4: 100% BranchA (index 0)
                        weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                        leftCount++;
                    }
                    else if (x < 0.065f)
                    {
                        // Columns 5..6: 0.40 BranchA + 0.35 LeafA + 0.25 BranchB (combined A+LeafA = 0.75)
                        weights[i] = new BoneWeight
                        {
                            boneIndex0 = 0, weight0 = 0.40f,
                            boneIndex1 = 1, weight1 = 0.35f,
                            boneIndex2 = 2, weight2 = 0.25f,
                        };
                        midCount++;
                    }
                    else
                    {
                        // Columns 7..13: 100% BranchB (index 2)
                        weights[i] = new BoneWeight { boneIndex0 = 2, weight0 = 1f };
                        rightCount++;
                    }
                }
                mesh.boneWeights = weights;
                mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity, Matrix4x4.identity };

                var skin = meshGo.GetComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                skin.bones = new[] { branchA.transform, leafA.transform, branchB.transform };
                skin.rootBone = root.transform;

                staticGo.GetComponent<MeshFilter>().sharedMesh = mesh;
                var staticRenderer = staticGo.GetComponent<MeshRenderer>();
                var unskinnedSkin = unskinnedGo.GetComponent<SkinnedMeshRenderer>();
                unskinnedSkin.sharedMesh = unskinnedMesh;
                unskinnedSkin.bones = new[] { branchA.transform };

                // 1. Selected single bone with threshold 0.5: only leftCount (weight 1.0), not midCount (0.40 < 0.5)
                var mask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.Selected,
                    BoneNames = new System.Collections.Generic.List<string> { "BranchA" },
                    IncludeChildBones = false,
                    BoneWeightThreshold = 0.5f,
                };
                var masks = new[] { mask };
                var selSingle = DecimationMasks.Resolve(skin, mesh, masks)!;
                Assert.AreEqual(leftCount, selSingle.Count);

                // 2. IncludeChildBones = true: LeafA joins BranchA -> mid strip combined weight is 0.40 + 0.35 = 0.75 >= 0.5!
                var cfgBefore = DecimationMasks.Configuration(masks);
                var sigBefore = DecimationMasks.ContentSignature(masks);
                mask.IncludeChildBones = true;
                Assert.AreNotEqual(cfgBefore, DecimationMasks.Configuration(masks));
                Assert.AreNotEqual(sigBefore, DecimationMasks.ContentSignature(masks));

                var selWithChildren = DecimationMasks.Resolve(skin, mesh, masks)!;
                Assert.AreEqual(leftCount + midCount, selWithChildren.Count,
                    "Combined weight across BranchA (0.40) + child LeafA (0.35) must satisfy threshold 0.5.");

                Assert.IsTrue(DecimationMasks.TryMeasureMaskStats(skin, mesh, mask, out var lockedVerts, out var lockedTris));
                Assert.AreEqual(leftCount + midCount, lockedVerts);
                Assert.Greater(lockedTris, 0);

                // 3. Threshold 0 protects any weight > 0 (BranchA alone hits leftCount + midCount)
                mask.IncludeChildBones = false;
                mask.BoneWeightThreshold = 0f;
                var selZero = DecimationMasks.Resolve(skin, mesh, masks)!;
                Assert.AreEqual(leftCount + midCount, selZero.Count);

                // 4. Threshold 1.0 still protects vertices with weight 1.0f
                mask.BoneWeightThreshold = 1f;
                var selOne = DecimationMasks.Resolve(skin, mesh, masks)!;
                Assert.AreEqual(leftCount, selOne.Count, "Threshold 1.0 must protect vertices with full 1.0 weight.");

                // 5. Geodesic surface expansion grows protected area outward along the grid
                mask.BoneWeightExpandRadius = 0.015f;
                var selExpanded = DecimationMasks.Resolve(skin, mesh, masks)!;
                Assert.Greater(selExpanded.Count, selOne.Count, "Expand radius must protect neighboring vertices.");
                Assert.Less(selExpanded.Count, verts.Length);

                // 6. FA-QEM simplification preserves every protected vertex while reducing unprotected BranchB area
                mask.BoneWeightExpandRadius = 0f;
                mask.BoneWeightThreshold = 0.5f;
                mask.IncludeChildBones = true;
                var faSelection = DecimationMasks.Resolve(skin, mesh, masks)!;
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = false;
                MeshSimplifier.SimplifyWithReport(
                    mesh,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = lockedTris + 10 },
                    options,
                    null,
                    simplified,
                    faSelection);
                Assert.Less(simplified.triangles.Length / 3, mesh.triangles.Length / 3, "Unprotected BranchB region must simplify.");
                var simplifiedPositions = new System.Collections.Generic.HashSet<Vector3>(simplified.vertices);
                for (var i = 0; i < verts.Length; i++)
                {
                    if (faSelection[i])
                        Assert.IsTrue(simplifiedPositions.Contains(verts[i]), $"Protected vertex {i} must remain untouched.");
                }

                // 7. Name filter mode with wildcard
                var filterMask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.NameFilter,
                    BoneNameFilter = "Leaf*",
                    IncludeChildBones = false,
                    BoneWeightThreshold = 0.1f,
                };
                var selFilter = DecimationMasks.Resolve(skin, mesh, new[] { filterMask })!;
                Assert.AreEqual(midCount, selFilter.Count);

                // 8. Renaming a bone invalidates cache and triggers fail-safe for the old name
                branchA.name = "BranchA_Renamed";
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Selected bone 'BranchA'"));
                var renamedFailSafe = DecimationMasks.Resolve(skin, mesh, masks)!;
                Assert.AreEqual(verts.Length, renamedFailSafe.Count, "Renaming a selected bone must invalidate cache and fail safe.");
                branchA.name = "BranchA";

                // 9. Fail-safe on non-SkinnedMeshRenderer, unskinned mesh, and unmatched filter
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("SkinnedMeshRenderer"));
                Assert.AreEqual(verts.Length, DecimationMasks.Resolve(staticRenderer, mesh, masks)!.Count);

                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("no bone weights"));
                Assert.AreEqual(unskinnedMesh.vertexCount, DecimationMasks.Resolve(unskinnedSkin, unskinnedMesh, masks)!.Count);

                var badFilter = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.NameFilter,
                    BoneNameFilter = "DoesNotExist*",
                };
                Assert.IsFalse(DecimationMasks.TryMeasureMaskStats(skin, mesh, badFilter, out _, out _));
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("No bones matched filter"));
                Assert.AreEqual(verts.Length, DecimationMasks.Resolve(skin, mesh, new[] { badFilter })!.Count);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(staticGo);
                Object.DestroyImmediate(unskinnedGo);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(unskinnedMesh);
                Object.DestroyImmediate(simplified);
                DecimationMasks.Clear();
            }
        }

#if ENABLE_MODULAR_AVATAR
        [Test]
        public void ShouldResolveBoneWeightsAcrossModularAvatarMergeArmatureAndDroppedBones()
        {
            var avatar = new GameObject("AvatarRoot", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var armature = new GameObject("Armature");
            var hips = new GameObject("Hips");
            var outfit = new GameObject("Outfit");
            var outfitArmature = new GameObject("Armature");
            var outfitHips = new GameObject("Outfit_Hips");
            var skirtRoot = new GameObject("Skirt_Root");
            var skirt01 = new GameObject("Skirt_01");
            var unrelated = new GameObject("UnrelatedObject");
            var dressGo = new GameObject("DressMesh", typeof(SkinnedMeshRenderer));
            var mesh = CutMeshPreparationTests.Grid();
            try
            {
                armature.transform.SetParent(avatar.transform, false);
                hips.transform.SetParent(armature.transform, false);
                outfit.transform.SetParent(avatar.transform, false);
                outfitArmature.transform.SetParent(outfit.transform, false);
                outfitHips.transform.SetParent(outfitArmature.transform, false);
                skirtRoot.transform.SetParent(outfitHips.transform, false);
                skirt01.transform.SetParent(skirtRoot.transform, false);
                dressGo.transform.SetParent(outfit.transform, false);

                var merge = outfitArmature.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                merge.mergeTarget.Set(armature);
                merge.prefix = "Outfit_";

                var verts = mesh.vertices;
                var weights = new BoneWeight[verts.Length];
                var hipsVerts = 0;
                var skirtVerts = 0;
                for (var i = 0; i < verts.Length; i++)
                {
                    if (verts[i].y < 0.065f)
                    {
                        weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                        hipsVerts++;
                    }
                    else
                    {
                        weights[i] = new BoneWeight { boneIndex0 = 1, weight0 = 1f };
                        skirtVerts++;
                    }
                }
                mesh.boneWeights = weights;
                mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };

                var skin = dressGo.GetComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                skin.bones = new[] { outfitHips.transform, skirt01.transform };
                skin.rootBone = outfitHips.transform;

                // Picker shows canonical "Hips" with "Skirt_Root" -> "Skirt_01" underneath
                var items = DecimationMasks.GetBonePickerItems(skin, mesh, DecimationMask.DefaultBoneWeightThreshold);
                var hipsItem = items.FirstOrDefault(i => i.CanonicalName == "Hips");
                var skirtRootItem = items.FirstOrDefault(i => i.CanonicalName == "Skirt_Root");
                var skirt01Item = items.FirstOrDefault(i => i.CanonicalName == "Skirt_01");
                Assert.IsNotNull(hipsItem, "Merged Outfit_Hips must appear under canonical name 'Hips'.");
                Assert.IsNotNull(skirtRootItem, "Unweighted ancestor container Skirt_Root must appear in bone tree.");
                Assert.IsNotNull(skirt01Item);
                Assert.AreEqual(hipsVerts, hipsItem!.VertexCount);
                Assert.AreEqual(0, skirtRootItem!.AnyWeightVertexCount);
                Assert.AreEqual(skirtVerts, skirt01Item!.VertexCount);

                // Drag-and-drop resolves Outfit_Hips -> canonical "Hips" (no children needed), Skirt_Root -> requires children, Unrelated -> rejected
                Assert.IsTrue(DecimationMasks.TryResolveDroppedBone(skin, outfitHips.transform, out var droppedHips, out var hipsNeedsChildren));
                Assert.AreEqual("Hips", droppedHips);
                Assert.IsFalse(hipsNeedsChildren);

                Assert.IsTrue(DecimationMasks.TryResolveDroppedBone(skin, skirtRoot.transform, out var droppedRoot, out var rootNeedsChildren));
                Assert.AreEqual("Skirt_Root", droppedRoot);
                Assert.IsTrue(rootNeedsChildren);

                Assert.IsFalse(DecimationMasks.TryResolveDroppedBone(skin, unrelated.transform, out _, out _));

                // Selecting canonical "Hips" with IncludeChildBones = true protects both Outfit_Hips and Skirt_01 across MergeArmature
                var mask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.Selected,
                    BoneNames = new System.Collections.Generic.List<string> { "Hips" },
                    IncludeChildBones = true,
                    BoneWeightThreshold = 0.05f,
                };
                var selAll = DecimationMasks.Resolve(skin, mesh, new[] { mask })!;
                Assert.AreEqual(hipsVerts + skirtVerts, selAll.Count);

                // Selecting unweighted container "Skirt_Root" with IncludeChildBones = true protects Skirt_01 only
                mask.BoneNames = new System.Collections.Generic.List<string> { "Skirt_Root" };
                var selSkirt = DecimationMasks.Resolve(skin, mesh, new[] { mask })!;
                Assert.AreEqual(skirtVerts, selSkirt.Count);
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(unrelated);
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }
#endif

        [Test]
        public void ShouldPickDominantBoneAtRayInScenePicker()
        {
            var root = new GameObject("ScenePickerRig");
            var boneLeft = new GameObject("BoneLeft");
            var boneRight = new GameObject("BoneRight");
            var meshGo = new GameObject("SkinnedMesh", typeof(SkinnedMeshRenderer));
            var mesh = CutMeshPreparationTests.Grid();
            try
            {
                root.transform.position = new Vector3(1f, 2f, 3f);
                root.transform.rotation = Quaternion.Euler(0f, 25f, 0f);
                root.transform.localScale = new Vector3(2f, 1.5f, 1f);
                boneLeft.transform.SetParent(root.transform, false);
                boneRight.transform.SetParent(root.transform, false);
                meshGo.transform.SetParent(root.transform, false);

                var verts = mesh.vertices;
                var weights = new BoneWeight[verts.Length];
                for (var i = 0; i < verts.Length; i++)
                {
                    weights[i] = verts[i].x < 0.065f
                        ? new BoneWeight { boneIndex0 = 0, weight0 = 1f }
                        : new BoneWeight { boneIndex0 = 1, weight0 = 1f };
                }
                mesh.boneWeights = weights;
                mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };

                var skin = meshGo.GetComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                skin.bones = new[] { boneLeft.transform, boneRight.transform };
                skin.rootBone = boneLeft.transform;

                var l2w = meshGo.transform.localToWorldMatrix;
                var worldNormal = l2w.MultiplyVector(Vector3.forward).normalized;

                var leftWorldTarget = l2w.MultiplyPoint3x4(new Vector3(0.025f, 0.065f, 0f));
                var leftRay = new Ray(leftWorldTarget - worldNormal, worldNormal);
                Assert.IsTrue(BoneWeightScenePicker.TryPickBoneAtRay(skin, mesh, leftRay, out var leftPicked, out var leftHit));
                Assert.AreEqual("BoneLeft", leftPicked);
                Assert.Less(Vector3.Distance(leftWorldTarget, leftHit), 0.01f);

                var rightWorldTarget = l2w.MultiplyPoint3x4(new Vector3(0.105f, 0.065f, 0f));
                var rightRay = new Ray(rightWorldTarget - worldNormal, worldNormal);
                Assert.IsTrue(BoneWeightScenePicker.TryPickBoneAtRay(skin, mesh, rightRay, out var rightPicked, out var rightHit));
                Assert.AreEqual("BoneRight", rightPicked);
                Assert.Less(Vector3.Distance(rightWorldTarget, rightHit), 0.01f);

                var missRay = new Ray(l2w.MultiplyPoint3x4(new Vector3(5f, 5f, -1f)), worldNormal);
                Assert.IsFalse(BoneWeightScenePicker.TryPickBoneAtRay(skin, mesh, missRay, out _, out _));
            }
            finally
            {
                BoneWeightScenePicker.Stop();
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }

#if ENABLE_MODULAR_AVATAR
        [Test]
        public void ShouldRecognizeBoneWeightsInAvatarProtectionPresetAndInitializeDefaults()
        {
            var go = new GameObject("BonePresetTest", typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshiaMeshSimplifier));
            var mesh = CutMeshPreparationTests.Grid();
            try
            {
                go.GetComponent<MeshFilter>().sharedMesh = mesh;
                var entry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(go.GetComponent<Renderer>()) { Enabled = true };
                entry.ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.Selected,
                });
                Assert.IsFalse(AvatarProtectionPreset.HasConfiguredProtectedArea(entry), "Empty bone selection must not count as configured.");

                entry.ProtectedAreas[0].BoneNames.Add("Head");
                Assert.IsTrue(AvatarProtectionPreset.HasConfiguredProtectedArea(entry));

                entry.ProtectedAreas[0].BoneWeightMode = BoneWeightProtectionMode.NameFilter;
                entry.ProtectedAreas[0].BoneNameFilter = "";
                Assert.IsFalse(AvatarProtectionPreset.HasConfiguredProtectedArea(entry));

                entry.ProtectedAreas[0].BoneNameFilter = "Hair_*";
                Assert.IsTrue(AvatarProtectionPreset.HasConfiguredProtectedArea(entry));

                var single = go.GetComponent<MeshiaMeshSimplifier>();
                single.ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = false,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.NameFilter,
                    BoneNames = new System.Collections.Generic.List<string> { "Head" },
                    BoneNameFilter = "Hair_*",
                    IncludeChildBones = true,
                    BoneWeightThreshold = 0.75f,
                    BoneWeightExpandRadius = 0.02f,
                });
                using var serialized = new UnityEditor.SerializedObject(single);
                var prop = serialized.FindProperty("ProtectedAreas").GetArrayElementAtIndex(0);
                DecimationMaskDrawer.InitializeMaskDefaults(prop);
                serialized.ApplyModifiedPropertiesWithoutUndo();
                var reset = single.ProtectedAreas[0];
                Assert.AreEqual(BoneWeightProtectionMode.Selected, reset.BoneWeightMode);
                Assert.AreEqual(0, reset.BoneNames.Count);
                Assert.AreEqual(string.Empty, reset.BoneNameFilter);
                Assert.IsFalse(reset.IncludeChildBones);
                Assert.AreEqual(DecimationMask.DefaultBoneWeightThreshold, reset.BoneWeightThreshold, 1e-6f);
                Assert.AreEqual(0f, reset.BoneWeightExpandRadius);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }

        [TestCase(BoneWeightProtectionMode.Selected, "Skirt_Root", "", true, "Skirt")]
        [TestCase(BoneWeightProtectionMode.NameFilter, "", "*_Root", true, "Skirt")]
        [TestCase(BoneWeightProtectionMode.Selected, "Ribbon_01", "", false, "Ribbon")]
        [TestCase(BoneWeightProtectionMode.Selected, "Outfit_Hips", "", false, "Hips")]
        public void ShouldPreserveBoneWeightsAcrossNdmfBuildWhenModularAvatarManglesBoneNames(
            BoneWeightProtectionMode mode,
            string selectedBone,
            string filter,
            bool includeChildren,
            string expectedRegion)
        {
            var avatar = new GameObject("MaBuildParityAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var armature = new GameObject("Armature");
            var hips = new GameObject("Hips");
            var bodyGo = new GameObject("BodyMesh", typeof(SkinnedMeshRenderer));
            var outfit = new GameObject("Outfit");
            var outfitArmature = new GameObject("Armature");
            var outfitHips = new GameObject("Outfit_Hips");
            var skirtRoot = new GameObject("Skirt_Root");
            var skirt01 = new GameObject("Skirt_01");
            var ribbon01 = new GameObject("Ribbon_01");
            var dressGo = new GameObject("DressMesh", typeof(SkinnedMeshRenderer));
            var dressMesh = CutMeshPreparationTests.Grid();
            var bodyMesh = CutMeshPreparationTests.Grid();
            GameObject? built = null;
            Mesh? builtDressSource = null;
            Mesh? builtBodySource = null;
            try
            {
                armature.transform.SetParent(avatar.transform, false);
                hips.transform.SetParent(armature.transform, false);
                bodyGo.transform.SetParent(avatar.transform, false);
                outfit.transform.SetParent(avatar.transform, false);
                outfitArmature.transform.SetParent(outfit.transform, false);
                outfitHips.transform.SetParent(outfitArmature.transform, false);
                skirtRoot.transform.SetParent(outfitHips.transform, false);
                skirt01.transform.SetParent(skirtRoot.transform, false);
                ribbon01.transform.SetParent(outfitHips.transform, false);
                dressGo.transform.SetParent(outfit.transform, false);

                var merge = outfitArmature.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                merge.mergeTarget.Set(armature);
                merge.prefix = "Outfit_";
                merge.mangleNames = true;

                var verts = dressMesh.vertices;
                var dressWeights = new BoneWeight[verts.Length];
                var bodyWeights = new BoneWeight[verts.Length];
                var hipsVerts = 0;
                var skirtVerts = 0;
                var ribbonVerts = 0;
                for (var i = 0; i < verts.Length; i++)
                {
                    bodyWeights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                    if (verts[i].y < 0.045f)
                    {
                        dressWeights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                        hipsVerts++;
                    }
                    else if (verts[i].y < 0.095f)
                    {
                        dressWeights[i] = new BoneWeight { boneIndex0 = 1, weight0 = 1f };
                        skirtVerts++;
                    }
                    else
                    {
                        dressWeights[i] = new BoneWeight { boneIndex0 = 2, weight0 = 1f };
                        ribbonVerts++;
                    }
                }
                dressMesh.boneWeights = dressWeights;
                dressMesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity, Matrix4x4.identity };
                bodyMesh.boneWeights = bodyWeights;
                bodyMesh.bindposes = new[] { Matrix4x4.identity };

                var dressSkin = dressGo.GetComponent<SkinnedMeshRenderer>();
                dressSkin.sharedMesh = dressMesh;
                dressSkin.bones = new[] { outfitHips.transform, skirt01.transform, ribbon01.transform };
                dressSkin.rootBone = outfitHips.transform;

                var bodySkin = bodyGo.GetComponent<SkinnedMeshRenderer>();
                bodySkin.sharedMesh = bodyMesh;
                bodySkin.bones = new[] { hips.transform };
                bodySkin.rootBone = hips.transform;

                var mask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = mode,
                    BoneNames = string.IsNullOrEmpty(selectedBone)
                        ? new System.Collections.Generic.List<string>()
                        : new System.Collections.Generic.List<string> { selectedBone },
                    BoneNameFilter = filter,
                    IncludeChildBones = includeChildren,
                    BoneWeightThreshold = 0.05f,
                };

                var previewSelection = DecimationMasks.Resolve(dressSkin, dressMesh, new[] { mask })!;
                var expectedCount = expectedRegion == "Skirt"
                    ? skirtVerts
                    : expectedRegion == "Ribbon" ? ribbonVerts : hipsVerts;
                Assert.AreEqual(expectedCount, previewSelection.Count, "Preview selection count mismatch.");

                var simplifier = dressGo.AddComponent<MeshiaMeshSimplifier>();
                simplifier.options = MeshSimplifierOptions.Default.WithoutProtections();
                simplifier.target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = dressMesh.triangles.Length / 3 / 2,
                };
                simplifier.ProtectedAreas.Add(mask);

                built = Object.Instantiate(avatar);
                var preBuiltDressSkin = built.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(s => s.name == "DressMesh");
                var preBuiltBodySkin = built.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(s => s.name == "BodyMesh");
                builtDressSource = Object.Instantiate(dressMesh);
                builtBodySource = Object.Instantiate(bodyMesh);
                preBuiltDressSkin.sharedMesh = builtDressSource;
                preBuiltBodySkin.sharedMesh = builtBodySource;

                ProtectedVertexSelection? buildSelection = null;
                Mesh? buildMeasuredMesh = null;
                void OnMeasured(
                    GameObject rootObj,
                    Renderer r,
                    Mesh source,
                    MeshSimplificationTarget target,
                    MeshSimplifierOptions options,
                    System.Collections.BitArray? preserveBones,
                    Mesh simplifiedMesh,
                    FaQemCountProfile? profile,
                    ProtectedVertexSelection? protection,
                    FaQemInputs? _)
                {
                    if (rootObj == built && r.name == "DressMesh")
                    {
                        buildSelection = protection;
                        buildMeasuredMesh = simplifiedMesh;
                    }
                }

                NdmfPlugin.MeshMeasured += OnMeasured;
                try
                {
#if ENABLE_NDMF_PLATFORM
                    nadena.dev.ndmf.AvatarProcessor.ProcessAvatar(built, nadena.dev.ndmf.platform.GenericPlatform.Instance);
#else
                    nadena.dev.ndmf.AvatarProcessor.ProcessAvatar(built);
#endif
                }
                finally
                {
                    NdmfPlugin.MeshMeasured -= OnMeasured;
                }

                var builtDressSkin = built.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(s => s.name == "DressMesh");
                var builtBodySkin = built.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(s => s.name == "BodyMesh");

                // Verify Modular Avatar actually mangled the top-level unmerged clothing bones in the build!
                var builtSkirtBone = builtDressSkin.bones[1];
                var builtRibbonBone = builtDressSkin.bones[2];
                Assert.IsNotNull(builtSkirtBone);
                Assert.IsNotNull(builtRibbonBone);
                Assert.IsTrue(builtSkirtBone.parent != null && builtSkirtBone.parent.name.StartsWith("Skirt_Root$", StringComparison.Ordinal),
                    $"Expected Modular Avatar to mangle Skirt_Root, got '{builtSkirtBone.parent?.name}'.");
                Assert.IsTrue(builtRibbonBone.name.StartsWith("Ribbon_01$", StringComparison.Ordinal),
                    $"Expected Modular Avatar to mangle Ribbon_01, got '{builtRibbonBone.name}'.");

                Assert.IsNotNull(buildSelection, "Build must resolve bone-weight protection for DressMesh.");
                Assert.AreEqual(previewSelection.Count, buildSelection!.Count, "Build protected vertex count must match Preview.");
                for (var i = 0; i < verts.Length; i++)
                    Assert.AreEqual(previewSelection[i], buildSelection[i], $"Build vs Preview mismatch at vertex {i}.");

                Assert.IsNotNull(buildMeasuredMesh);
                Assert.Less(builtDressSkin.sharedMesh.triangles.Length / 3, dressMesh.triangles.Length / 3,
                    "Unprotected region of DressMesh must still simplify in Build.");

                // Per-renderer merged aliases must not leak from DressMesh onto BodyMesh.
                if (selectedBone == "Outfit_Hips")
                {
                    var bodyLeakMask = new DecimationMask
                    {
                        Enabled = true,
                        Kind = DecimationMaskKind.BoneWeights,
                        BoneWeightMode = BoneWeightProtectionMode.Selected,
                        BoneNames = new System.Collections.Generic.List<string> { "Outfit_Hips" },
                    };
                    Assert.IsFalse(DecimationMasks.TryMeasureMaskStats(builtBodySkin, bodyMesh, bodyLeakMask, out _, out _),
                        "DressMesh merged alias 'Outfit_Hips' must not match BodyMesh.");
                }
            }
            finally
            {
                if (built != null) Object.DestroyImmediate(built);
                Object.DestroyImmediate(avatar);
                if (builtDressSource != null && !UnityEditor.EditorUtility.IsPersistent(builtDressSource)) Object.DestroyImmediate(builtDressSource);
                if (builtBodySource != null && !UnityEditor.EditorUtility.IsPersistent(builtBodySource)) Object.DestroyImmediate(builtBodySource);
                if (!UnityEditor.EditorUtility.IsPersistent(dressMesh)) Object.DestroyImmediate(dressMesh);
                if (!UnityEditor.EditorUtility.IsPersistent(bodyMesh)) Object.DestroyImmediate(bodyMesh);
                DecimationMasks.Clear();
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ShouldInvalidateClothingBoneMapOnBoneReparentAndClear()
        {
            var avatar = new GameObject("ReparentMapAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var armature = new GameObject("Armature");
            var branchA = new GameObject("BranchA");
            var targetXInA = new GameObject("BoneX");
            var branchB = new GameObject("BranchB");
            var targetXInB = new GameObject("BoneX");
            var outfit = new GameObject("Outfit");
            var outfitArmature = new GameObject("Armature");
            var outfitBranchA = new GameObject("BranchA");
            var outfitBranchB = new GameObject("BranchB");
            var clothBoneX = new GameObject("BoneX");
            var ctx1 = new nadena.dev.ndmf.preview.ComputeContext("ReparentMapTest1");
            var ctx2 = new nadena.dev.ndmf.preview.ComputeContext("ReparentMapTest2");
            try
            {
                armature.transform.SetParent(avatar.transform, false);
                branchA.transform.SetParent(armature.transform, false);
                targetXInA.transform.SetParent(branchA.transform, false);
                branchB.transform.SetParent(armature.transform, false);
                targetXInB.transform.SetParent(branchB.transform, false);

                outfit.transform.SetParent(avatar.transform, false);
                outfitArmature.transform.SetParent(outfit.transform, false);
                outfitBranchA.transform.SetParent(outfitArmature.transform, false);
                outfitBranchB.transform.SetParent(outfitArmature.transform, false);
                clothBoneX.transform.SetParent(outfitBranchA.transform, false);

                var merge = outfitArmature.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                merge.mergeTarget.Set(armature);

                var map1 = AutomaticJointProtection.GetClothingBoneMap(avatar, ctx1);
                Assert.AreSame(targetXInA.transform, map1[clothBoneX.transform]);

                // Reparent clothBoneX (same name!) from BranchA to BranchB via Editor Undo API (as in Hierarchy drag).
                UnityEditor.Undo.SetTransformParent(clothBoneX.transform, outfitBranchB.transform, false, "Reparent bone");
                var deadline = UnityEditor.EditorApplication.timeSinceStartup + 1.0;
                while (!ctx1.IsInvalidated && UnityEditor.EditorApplication.timeSinceStartup < deadline)
                {
                    nadena.dev.ndmf.preview.ComputeContext.FlushInvalidates();
                    yield return null;
                }
                Assert.IsTrue(ctx1.IsInvalidated, "Reparenting a bone under ModularAvatarMergeArmature must invalidate GetClothingBoneMap.");

                var map2 = AutomaticJointProtection.GetClothingBoneMap(avatar, ctx2);
                Assert.AreSame(targetXInB.transform, map2[clothBoneX.transform],
                    "Fresh mapping after reparent must match BuildClothingBoneMap.");

                // Explicit DecimationMasks.Clear() must also invalidate cached clothing mappings.
                DecimationMasks.Clear();
                nadena.dev.ndmf.preview.ComputeContext.FlushInvalidates();
                Assert.IsTrue(ctx2.IsInvalidated, "DecimationMasks.Clear() must invalidate AutomaticJointProtection mappings.");
            }
            finally
            {
                ctx1.Invalidate();
                ctx2.Invalidate();
                UnityEditor.Undo.ClearUndo(clothBoneX.transform);
                Object.DestroyImmediate(avatar);
                DecimationMasks.Clear();
            }
        }
#endif

        [Test]
        public void ShouldInvalidateBoneWeightCacheImmediatelyOnInPlaceSetBoneWeights()
        {
            var mesh = CutMeshPreparationTests.Grid();
            var root = new GameObject("InPlaceWeightsRig");
            var boneA = new GameObject("BoneA");
            var boneB = new GameObject("BoneB");
            var meshGo = new GameObject("Skinned", typeof(SkinnedMeshRenderer));
            try
            {
                boneA.transform.SetParent(root.transform, false);
                boneB.transform.SetParent(root.transform, false);
                meshGo.transform.SetParent(root.transform, false);

                var n = mesh.vertexCount;
                var half = n / 2;
                var bpv = new Unity.Collections.NativeArray<byte>(n, Unity.Collections.Allocator.Temp);
                var bw = new Unity.Collections.NativeArray<BoneWeight1>(n, Unity.Collections.Allocator.Temp);
                try
                {
                    for (var i = 0; i < n; i++)
                    {
                        bpv[i] = 1;
                        bw[i] = new BoneWeight1 { boneIndex = i < half ? 0 : 1, weight = 1f };
                    }
                    mesh.SetBoneWeights(bpv, bw);
                    mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };

                    var skin = meshGo.GetComponent<SkinnedMeshRenderer>();
                    skin.sharedMesh = mesh;
                    skin.bones = new[] { boneA.transform, boneB.transform };

                    var mask = new DecimationMask
                    {
                        Enabled = true,
                        Kind = DecimationMaskKind.BoneWeights,
                        BoneWeightMode = BoneWeightProtectionMode.Selected,
                        BoneNames = new System.Collections.Generic.List<string> { "BoneA" },
                        BoneWeightThreshold = 0.05f,
                    };

                    var selBefore = DecimationMasks.Resolve(skin, mesh, new[] { mask })!;
                    Assert.AreEqual(half, selBefore.Count);
                    Assert.IsTrue(DecimationMasks.TryMeasureMaskStats(skin, mesh, mask, out var vertsBefore, out _));
                    Assert.AreEqual(half, vertsBefore);

                    // Mutate bone weights in-place on the exact same Mesh instance without clearing caches or yielding a frame.
                    var quarter = n / 4;
                    for (var i = 0; i < n; i++)
                        bw[i] = new BoneWeight1 { boneIndex = i < quarter ? 0 : 1, weight = 1f };
                    mesh.SetBoneWeights(bpv, bw);

                    var selAfter = DecimationMasks.Resolve(skin, mesh, new[] { mask })!;
                    Assert.AreEqual(quarter, selAfter.Count, "Resolve cache must immediately reflect in-place SetBoneWeights changes.");
                    Assert.IsTrue(DecimationMasks.TryMeasureMaskStats(skin, mesh, mask, out var vertsAfter, out _));
                    Assert.AreEqual(quarter, vertsAfter, "TryMeasureMaskStats cache must immediately reflect in-place SetBoneWeights changes.");
                }
                finally
                {
                    if (bpv.IsCreated) bpv.Dispose();
                    if (bw.IsCreated) bw.Dispose();
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }

        [TestCase(0f)]
        [TestCase(1e-7f)]
        [TestCase(1e-6f)]
        [TestCase(0.05f)]
        public void ShouldNeverProtectZeroWeightVerticesForTinyPositiveThresholds(float threshold)
        {
            var mesh = CutMeshPreparationTests.Grid();
            var root = new GameObject("TinyThresholdRig");
            var boneA = new GameObject("BoneA");
            var boneB = new GameObject("BoneB");
            var meshGo = new GameObject("Skinned", typeof(SkinnedMeshRenderer));
            try
            {
                boneA.transform.SetParent(root.transform, false);
                boneB.transform.SetParent(root.transform, false);
                meshGo.transform.SetParent(root.transform, false);

                var verts = mesh.vertices;
                var weights = new BoneWeight[verts.Length];
                var aCount = 0;
                for (var i = 0; i < verts.Length; i++)
                {
                    if (verts[i].x < 0.05f)
                    {
                        weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                        aCount++;
                    }
                    else
                    {
                        weights[i] = new BoneWeight { boneIndex0 = 1, weight0 = 1f };
                    }
                }
                mesh.boneWeights = weights;
                mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };

                var skin = meshGo.GetComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                skin.bones = new[] { boneA.transform, boneB.transform };

                var mask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.Selected,
                    BoneNames = new System.Collections.Generic.List<string> { "BoneA" },
                    BoneWeightThreshold = threshold,
                };
                var sel = DecimationMasks.Resolve(skin, mesh, new[] { mask })!;
                Assert.AreEqual(aCount, sel.Count,
                    $"Threshold {threshold:R} must never protect zero-weight vertices.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }

        [Test]
        public void ShouldAvoidDelimiterCollisionsInBoneAndBlendShapeSignatures()
        {
            var boneNamespaced = new DecimationMask
            {
                Enabled = true,
                Kind = DecimationMaskKind.BoneWeights,
                BoneWeightMode = BoneWeightProtectionMode.Selected,
                BoneNames = new System.Collections.Generic.List<string> { "Rig:Hips" },
                BoneNameFilter = "",
            };
            var boneSplit = new DecimationMask
            {
                Enabled = true,
                Kind = DecimationMaskKind.BoneWeights,
                BoneWeightMode = BoneWeightProtectionMode.Selected,
                BoneNames = new System.Collections.Generic.List<string> { "Rig" },
                BoneNameFilter = "Hips",
            };
            Assert.AreNotEqual(DecimationMasks.Configuration(new[] { boneNamespaced }), DecimationMasks.Configuration(new[] { boneSplit }));
            Assert.AreNotEqual(DecimationMasks.ContentSignature(new[] { boneNamespaced }), DecimationMasks.ContentSignature(new[] { boneSplit }));

            var boneUnitSep = new DecimationMask
            {
                Enabled = true,
                Kind = DecimationMaskKind.BoneWeights,
                BoneWeightMode = BoneWeightProtectionMode.Selected,
                BoneNames = new System.Collections.Generic.List<string> { "a\u001fb" },
            };
            var boneTwoNames = new DecimationMask
            {
                Enabled = true,
                Kind = DecimationMaskKind.BoneWeights,
                BoneWeightMode = BoneWeightProtectionMode.Selected,
                BoneNames = new System.Collections.Generic.List<string> { "a", "b" },
            };
            Assert.AreNotEqual(DecimationMasks.Configuration(new[] { boneUnitSep }), DecimationMasks.Configuration(new[] { boneTwoNames }));
            Assert.AreNotEqual(DecimationMasks.ContentSignature(new[] { boneUnitSep }), DecimationMasks.ContentSignature(new[] { boneTwoNames }));

            var shapeSemicolon = new DecimationMask
            {
                Enabled = true,
                Kind = DecimationMaskKind.BlendShape,
                BlendShapeMode = BlendShapeProtectionMode.Selected,
                BlendShapeNames = new System.Collections.Generic.List<string> { "Eye:Blink" },
                BlendShapeFilter = "",
            };
            var shapeSplit = new DecimationMask
            {
                Enabled = true,
                Kind = DecimationMaskKind.BlendShape,
                BlendShapeMode = BlendShapeProtectionMode.Selected,
                BlendShapeNames = new System.Collections.Generic.List<string> { "Eye" },
                BlendShapeFilter = "Blink",
            };
            Assert.AreNotEqual(DecimationMasks.Configuration(new[] { shapeSemicolon }), DecimationMasks.Configuration(new[] { shapeSplit }));
            Assert.AreNotEqual(DecimationMasks.ContentSignature(new[] { shapeSemicolon }), DecimationMasks.ContentSignature(new[] { shapeSplit }));

#if ENABLE_MODULAR_AVATAR
            var go = new GameObject("DelimiterFilterPreset", typeof(MeshFilter), typeof(MeshRenderer));
            try
            {
                var entry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(go.GetComponent<Renderer>()) { Enabled = true };
                entry.ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.NameFilter,
                    BoneNameFilter = " , ; ",
                });
                Assert.IsFalse(AvatarProtectionPreset.HasConfiguredProtectedArea(entry),
                    "Delimiter-only bone filter must not count as configured.");

                entry.ProtectedAreas[0] = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BlendShape,
                    BlendShapeMode = BlendShapeProtectionMode.NameFilter,
                    BlendShapeFilter = " , ; ",
                };
                Assert.IsFalse(AvatarProtectionPreset.HasConfiguredProtectedArea(entry),
                    "Delimiter-only blendshape filter must not count as configured.");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
#endif
        }

        [Test]
        public void ShouldPreserveDuplicateCanonicalBoneNamesAndHierarchyInPickerItems()
        {
            var root = new GameObject("DuplicateBoneNamesRig");
            var armature = new GameObject("Armature");
            var hairLeft = new GameObject("Hair_Left");
            var jointLeft = new GameObject("Joint");
            var tipLeft = new GameObject("Tip_Left");
            var hairRight = new GameObject("Hair_Right");
            var jointRight = new GameObject("Joint");
            var tipRight = new GameObject("Tip_Right");
            var meshGo = new GameObject("HairMesh", typeof(SkinnedMeshRenderer));
            var mesh = CutMeshPreparationTests.Grid();
            try
            {
                armature.transform.SetParent(root.transform, false);
                hairLeft.transform.SetParent(armature.transform, false);
                jointLeft.transform.SetParent(hairLeft.transform, false);
                tipLeft.transform.SetParent(jointLeft.transform, false);
                hairRight.transform.SetParent(armature.transform, false);
                jointRight.transform.SetParent(hairRight.transform, false);
                tipRight.transform.SetParent(jointRight.transform, false);
                meshGo.transform.SetParent(root.transform, false);

                var n = mesh.vertexCount;
                var weights = new BoneWeight[n];
                var c0 = 0; var c1 = 0; var c2 = 0; var c3 = 0;
                for (var i = 0; i < n; i++)
                {
                    if (i < 10) { weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f }; c0++; }
                    else if (i < 25) { weights[i] = new BoneWeight { boneIndex0 = 1, weight0 = 1f }; c1++; }
                    else if (i < 50) { weights[i] = new BoneWeight { boneIndex0 = 2, weight0 = 1f }; c2++; }
                    else { weights[i] = new BoneWeight { boneIndex0 = 3, weight0 = 1f }; c3++; }
                }
                mesh.boneWeights = weights;
                mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity, Matrix4x4.identity, Matrix4x4.identity };

                var skin = meshGo.GetComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                skin.bones = new[] { jointLeft.transform, tipLeft.transform, jointRight.transform, tipRight.transform };

                var items = DecimationMasks.GetBonePickerItems(skin, mesh, DecimationMask.DefaultBoneWeightThreshold);
                var jointItems = items.Where(i => i.CanonicalName == "Joint").ToArray();
                Assert.AreEqual(2, jointItems.Length, "Both duplicate-named 'Joint' transforms must be emitted.");
                Assert.AreEqual(2, jointItems[0].DuplicateNameCount);
                Assert.AreEqual(2, jointItems[1].DuplicateNameCount);

                var leftJointIdx = Array.FindIndex(items, i => i.Transform == jointLeft.transform);
                var leftTipIdx = Array.FindIndex(items, i => i.Transform == tipLeft.transform);
                var rightJointIdx = Array.FindIndex(items, i => i.Transform == jointRight.transform);
                var rightTipIdx = Array.FindIndex(items, i => i.Transform == tipRight.transform);

                Assert.GreaterOrEqual(leftJointIdx, 0);
                Assert.GreaterOrEqual(rightJointIdx, 0);
                Assert.AreEqual(leftJointIdx, items[leftTipIdx].ParentIndex, "Tip_Left must remain a child of Hair_Left/Joint.");
                Assert.AreEqual(rightJointIdx, items[rightTipIdx].ParentIndex, "Tip_Right must remain a child of Hair_Right/Joint.");
                Assert.AreEqual(c0, items[leftJointIdx].VertexCount);
                Assert.AreEqual(c1, items[leftTipIdx].VertexCount);
                Assert.AreEqual(c2, items[rightJointIdx].VertexCount);
                Assert.AreEqual(c3, items[rightTipIdx].VertexCount);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }

        [Test]
        public void ShouldFailSafeOnWeightedNullBoneOutOfRangeIndexAndCyclicMapping()
        {
            var mesh = CutMeshPreparationTests.Grid();
            var root = new GameObject("FailSafeBoneRig", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var boneA = new GameObject("BoneA");
            var boneB = new GameObject("BoneB");
            var meshGo = new GameObject("Skinned", typeof(SkinnedMeshRenderer));
            try
            {
                boneA.transform.SetParent(root.transform, false);
                boneB.transform.SetParent(root.transform, false);
                meshGo.transform.SetParent(root.transform, false);

                var n = mesh.vertexCount;
                var half = n / 2;
                var bpv = new Unity.Collections.NativeArray<byte>(n, Unity.Collections.Allocator.Temp);
                var bw = new Unity.Collections.NativeArray<BoneWeight1>(n, Unity.Collections.Allocator.Temp);
                try
                {
                    for (var i = 0; i < n; i++)
                    {
                        bpv[i] = 1;
                        bw[i] = new BoneWeight1 { boneIndex = i < half ? 0 : 2, weight = 1f };
                    }
                    mesh.SetBoneWeights(bpv, bw);
                }
                finally
                {
                    if (bpv.IsCreated) bpv.Dispose();
                    if (bw.IsCreated) bw.Dispose();
                }
                mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity, Matrix4x4.identity };

                var skin = meshGo.GetComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                var mask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.Selected,
                    BoneNames = new System.Collections.Generic.List<string> { "BoneA" },
                    BoneWeightThreshold = 0.05f,
                };

                // 1. Unweighted null bone slot (slot 1) is allowed and succeeds cleanly.
                skin.bones = new Transform[] { boneA.transform, null!, boneB.transform };
                var selUnweightedNull = DecimationMasks.Resolve(skin, mesh, new[] { mask })!;
                Assert.AreEqual(half, selUnweightedNull.Count, "Unweighted null bone slot must not fail safe.");
                Assert.IsTrue(DecimationMasks.TryMeasureMaskStats(skin, mesh, mask, out var okVerts, out _));
                Assert.AreEqual(half, okVerts);

                // 2. Weighted null bone slot (slot 2 has positive weights) must fail safe.
                skin.bones = new Transform[] { boneA.transform, boneB.transform, null! };
                Assert.IsFalse(DecimationMasks.TryMeasureMaskStats(skin, mesh, mask, out _, out _));
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("missing bone slot 2"));
                var selWeightedNull = DecimationMasks.Resolve(skin, mesh, new[] { mask })!;
                Assert.AreEqual(n, selWeightedNull.Count, "Weighted null bone slot must fail safe by protecting all vertices.");

                // 3. Out-of-range weighted bone index (slot 2 when bones.Length == 1) must fail safe.
                skin.bones = new[] { boneA.transform };
                Assert.IsFalse(DecimationMasks.TryMeasureMaskStats(skin, mesh, mask, out _, out _));
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("out-of-range bone index 2"));
                var selOutOfRange = DecimationMasks.Resolve(skin, mesh, new[] { mask })!;
                Assert.AreEqual(n, selOutOfRange.Count, "Out-of-range bone weight index must fail safe by protecting all vertices.");

#if ENABLE_MODULAR_AVATAR
                // 4. Cyclic Modular Avatar bone mapping must fail safe instead of falling back silently.
                skin.bones = new[] { boneA.transform, boneB.transform, boneB.transform };
                var mergeAB = boneA.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                mergeAB.mergeTarget.Set(boneB);
                var mergeBA = boneB.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                mergeBA.mergeTarget.Set(boneA);
                DecimationMasks.Clear();

                Assert.IsFalse(DecimationMasks.TryMeasureMaskStats(skin, mesh, mask, out _, out _));
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Cyclic Modular Avatar bone mapping"));
                var selCyclic = DecimationMasks.Resolve(skin, mesh, new[] { mask })!;
                Assert.AreEqual(n, selCyclic.Count, "Cyclic Modular Avatar bone mapping must fail safe by protecting all vertices.");
#endif
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }

#if ENABLE_MODULAR_AVATAR
        [Test]
        public void ShouldFailSafeWhenBuildBoneSnapshotCaptureThrowsOnMalformedMergeArmature()
        {
            var avatar = new GameObject("SnapshotFailSafeAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var armature = new GameObject("Armature");
            var hips = new GameObject("Hips");

            var goodOutfit = new GameObject("GoodOutfit");
            var goodArm = new GameObject("Armature");
            var goodHips = new GameObject("Good_Hips");
            var goodExtra = new GameObject("Good_Extra");
            var goodGo = new GameObject("GoodDress", typeof(SkinnedMeshRenderer), typeof(MeshiaMeshSimplifier));

            var brokenOutfit = new GameObject("BrokenOutfit");
            var brokenArm = new GameObject("Armature");
            var overlappingBone = new GameObject("ABC");
            var brokenGo = new GameObject("BrokenDress", typeof(SkinnedMeshRenderer), typeof(MeshiaMeshSimplifier));

            var goodMesh = CutMeshPreparationTests.Grid();
            var brokenMesh = CutMeshPreparationTests.Grid();
            try
            {
                armature.transform.SetParent(avatar.transform, false);
                hips.transform.SetParent(armature.transform, false);

                goodOutfit.transform.SetParent(avatar.transform, false);
                goodArm.transform.SetParent(goodOutfit.transform, false);
                goodHips.transform.SetParent(goodArm.transform, false);
                goodExtra.transform.SetParent(goodHips.transform, false);
                goodGo.transform.SetParent(goodOutfit.transform, false);

                brokenOutfit.transform.SetParent(avatar.transform, false);
                brokenArm.transform.SetParent(brokenOutfit.transform, false);
                overlappingBone.transform.SetParent(brokenArm.transform, false);
                brokenGo.transform.SetParent(brokenOutfit.transform, false);

                var goodMerge = goodArm.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                goodMerge.mergeTarget.Set(armature);
                goodMerge.prefix = "Good_";

                // Overlapping prefix ("AB") + suffix ("BC") on child "ABC" triggers ArgumentOutOfRangeException in MA GetBonesMapping().
                var brokenMerge = brokenArm.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                brokenMerge.mergeTarget.Set(armature);
                brokenMerge.prefix = "AB";
                brokenMerge.suffix = "BC";

                var n = goodMesh.vertexCount;
                var half = n / 2;
                var goodWeights = new BoneWeight[n];
                var brokenWeights = new BoneWeight[n];
                for (var i = 0; i < n; i++)
                {
                    goodWeights[i] = new BoneWeight { boneIndex0 = i < half ? 0 : 1, weight0 = 1f };
                    brokenWeights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                }
                goodMesh.boneWeights = goodWeights;
                goodMesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
                brokenMesh.boneWeights = brokenWeights;
                brokenMesh.bindposes = new[] { Matrix4x4.identity };

                var goodSkin = goodGo.GetComponent<SkinnedMeshRenderer>();
                goodSkin.sharedMesh = goodMesh;
                goodSkin.bones = new[] { goodHips.transform, goodExtra.transform };
                var goodMask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.Selected,
                    BoneNames = new System.Collections.Generic.List<string> { "Hips" },
                };
                goodGo.GetComponent<MeshiaMeshSimplifier>().ProtectedAreas.Add(goodMask);

                var brokenSkin = brokenGo.GetComponent<SkinnedMeshRenderer>();
                brokenSkin.sharedMesh = brokenMesh;
                brokenSkin.bones = new[] { overlappingBone.transform };
                var brokenMask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.Selected,
                    BoneNames = new System.Collections.Generic.List<string> { "ABC" },
                };
                brokenGo.GetComponent<MeshiaMeshSimplifier>().ProtectedAreas.Add(brokenMask);

                // Must not throw out of BuildPhase.Resolving!
                Assert.DoesNotThrow(() => DecimationMasks.CaptureBuildBoneSnapshot(avatar));

                // Unrelated healthy outfit still resolves its exact selection.
                var goodSel = DecimationMasks.Resolve(goodSkin, goodMesh, new[] { goodMask })!;
                Assert.AreEqual(half, goodSel.Count, "Healthy outfit must not be blocked by another outfit's MA mapping failure.");

                // Affected outfit fails safe cleanly inside Resolve().
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Failed to resolve Modular Avatar bone mapping"));
                var brokenSel = DecimationMasks.Resolve(brokenSkin, brokenMesh, new[] { brokenMask })!;
                Assert.AreEqual(n, brokenSel.Count, "Renderer under failing MergeArmature must fail safe by protecting all vertices.");
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(goodMesh);
                Object.DestroyImmediate(brokenMesh);
                DecimationMasks.Clear();
            }
        }

        [Test]
        public void ShouldFailSafeWhenChainedMergeTargetsFailedMergeArmature()
        {
            var avatar = new GameObject("ChainedFailedMergeAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var armature = new GameObject("Armature");
            var hips = new GameObject("Hips");

            // Outfit B has a malformed overlapping prefix+suffix MergeArmature targeting Avatar Armature.
            var outfitB = new GameObject("OutfitB");
            var armB = new GameObject("ArmatureB");
            var boneB = new GameObject("ABC");

            // Outfit A has a valid MergeArmature targeting Outfit B's ArmatureB (chained dependency!).
            var outfitA = new GameObject("OutfitA");
            var armA = new GameObject("ArmatureA");
            var boneA = new GameObject("A_ABC");
            var dressA = new GameObject("DressA", typeof(SkinnedMeshRenderer), typeof(MeshiaMeshSimplifier));
            var meshA = CutMeshPreparationTests.Grid();
            try
            {
                armature.transform.SetParent(avatar.transform, false);
                hips.transform.SetParent(armature.transform, false);

                outfitB.transform.SetParent(avatar.transform, false);
                armB.transform.SetParent(outfitB.transform, false);
                boneB.transform.SetParent(armB.transform, false);

                outfitA.transform.SetParent(avatar.transform, false);
                armA.transform.SetParent(outfitA.transform, false);
                boneA.transform.SetParent(armA.transform, false);
                dressA.transform.SetParent(outfitA.transform, false);

                var mergeB = armB.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                mergeB.mergeTarget.Set(armature);
                mergeB.prefix = "AB";
                mergeB.suffix = "BC";

                var mergeA = armA.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                mergeA.mergeTarget.Set(armB);
                mergeA.prefix = "A_";

                var n = meshA.vertexCount;
                var weights = new BoneWeight[n];
                for (var i = 0; i < n; i++)
                    weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                meshA.boneWeights = weights;
                meshA.bindposes = new[] { Matrix4x4.identity };

                var skinA = dressA.GetComponent<SkinnedMeshRenderer>();
                skinA.sharedMesh = meshA;
                skinA.bones = new[] { boneA.transform };

                var maskA = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.Selected,
                    BoneNames = new System.Collections.Generic.List<string> { "ABC" },
                };
                dressA.GetComponent<MeshiaMeshSimplifier>().ProtectedAreas.Add(maskA);

                // Preview (without snapshot) must fail safe on chained dependency into failed MergeArmature.
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Failed to resolve Modular Avatar bone mapping"));
                var previewSel = DecimationMasks.Resolve(skinA, meshA, new[] { maskA })!;
                Assert.AreEqual(n, previewSel.Count, "Preview must fail safe when a valid merge chains into a failed MergeArmature.");

                // Build snapshot capture must not throw, and Build Resolve must also fail safe.
                DecimationMasks.Clear();
                Assert.DoesNotThrow(() => DecimationMasks.CaptureBuildBoneSnapshot(avatar));
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Failed to resolve Modular Avatar bone mapping"));
                var buildSel = DecimationMasks.Resolve(skinA, meshA, new[] { maskA })!;
                Assert.AreEqual(n, buildSel.Count, "Build snapshot must fail safe when a valid merge chains into a failed MergeArmature.");
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(meshA);
                DecimationMasks.Clear();
            }
        }

        [Test]
        public void ShouldIsolateCyclicMappingToAffectedRendererInBuildSnapshot()
        {
            var avatar = new GameObject("IsolatedCycleAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var goodBoneA = new GameObject("GoodA");
            var goodBoneB = new GameObject("GoodB");
            var goodGo = new GameObject("GoodMesh", typeof(SkinnedMeshRenderer), typeof(MeshiaMeshSimplifier));

            var cyclicA = new GameObject("CyclicA");
            var cyclicB = new GameObject("CyclicB");
            var cyclicGo = new GameObject("CyclicMesh", typeof(SkinnedMeshRenderer), typeof(MeshiaMeshSimplifier));

            var goodMesh = CutMeshPreparationTests.Grid();
            var cyclicMesh = CutMeshPreparationTests.Grid();
            try
            {
                goodBoneA.transform.SetParent(avatar.transform, false);
                goodBoneB.transform.SetParent(avatar.transform, false);
                goodGo.transform.SetParent(avatar.transform, false);
                cyclicA.transform.SetParent(avatar.transform, false);
                cyclicB.transform.SetParent(avatar.transform, false);
                cyclicGo.transform.SetParent(avatar.transform, false);

                var mergeAB = cyclicA.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                mergeAB.mergeTarget.Set(cyclicB);
                var mergeBA = cyclicB.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                mergeBA.mergeTarget.Set(cyclicA);

                var n = goodMesh.vertexCount;
                var half = n / 2;
                var weights = new BoneWeight[n];
                for (var i = 0; i < n; i++)
                    weights[i] = new BoneWeight { boneIndex0 = i < half ? 0 : 1, weight0 = 1f };
                goodMesh.boneWeights = weights;
                goodMesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
                cyclicMesh.boneWeights = weights;
                cyclicMesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };

                var goodSkin = goodGo.GetComponent<SkinnedMeshRenderer>();
                goodSkin.sharedMesh = goodMesh;
                goodSkin.bones = new[] { goodBoneA.transform, goodBoneB.transform };
                var goodMask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.Selected,
                    BoneNames = new System.Collections.Generic.List<string> { "GoodA" },
                };
                goodGo.GetComponent<MeshiaMeshSimplifier>().ProtectedAreas.Add(goodMask);

                var cyclicSkin = cyclicGo.GetComponent<SkinnedMeshRenderer>();
                cyclicSkin.sharedMesh = cyclicMesh;
                cyclicSkin.bones = new[] { cyclicA.transform, cyclicB.transform };
                var cyclicMask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.Selected,
                    BoneNames = new System.Collections.Generic.List<string> { "CyclicA" },
                };
                cyclicGo.GetComponent<MeshiaMeshSimplifier>().ProtectedAreas.Add(cyclicMask);

                DecimationMasks.CaptureBuildBoneSnapshot(avatar);

                var goodSel = DecimationMasks.Resolve(goodSkin, goodMesh, new[] { goodMask })!;
                Assert.AreEqual(half, goodSel.Count, "Cyclic mapping on another outfit must not invalidate healthy renderers.");

                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Cyclic Modular Avatar bone mapping"));
                var cyclicSel = DecimationMasks.Resolve(cyclicSkin, cyclicMesh, new[] { cyclicMask })!;
                Assert.AreEqual(n, cyclicSel.Count, "Renderer referencing cyclic mapping must fail safe by protecting all vertices.");
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(goodMesh);
                Object.DestroyImmediate(cyclicMesh);
                DecimationMasks.Clear();
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ShouldExcludeDisabledCascadingSimplifierFromPreview()
        {
            var avatar = new GameObject("DisabledCascadePreviewAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("Surface", typeof(MeshFilter), typeof(MeshRenderer));
            var settingsGo = new GameObject("Settings");
            var mesh = CutMeshPreparationTests.Grid();
            var ctxEnabled = new nadena.dev.ndmf.preview.ComputeContext("EnabledCascadePreview");
            var ctxDisabled = new nadena.dev.ndmf.preview.ComputeContext("DisabledCascadePreview");
            try
            {
                UnityEditor.Undo.RegisterCreatedObjectUndo(avatar, "Create preview avatar");
                meshGo.transform.SetParent(avatar.transform, false);
                settingsGo.transform.SetParent(avatar.transform, false);
                meshGo.GetComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = meshGo.GetComponent<MeshRenderer>();

                var cascade = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                cascade.RefreshEntries();
                cascade.Entries[0].Enabled = true;
                cascade.enabled = true;

                // Wait for NDMF's scene-root cache (AVATAR_ROOTS) to register the newly created avatar root.
                var preview = new MeshiaKai.MeshSimplification.Ndmf.Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview();
                var deadline = UnityEditor.EditorApplication.timeSinceStartup + 1.5;
                var foundEnabled = false;
                while (UnityEditor.EditorApplication.timeSinceStartup < deadline)
                {
                    yield return null;
                    nadena.dev.ndmf.preview.ComputeContext.FlushInvalidates();
                    ctxEnabled.Invalidate();
                    ctxEnabled = new nadena.dev.ndmf.preview.ComputeContext("EnabledCascadePreview");
                    var groups = preview.GetTargetGroups(ctxEnabled);
                    if (groups.Any(g => g.Renderers.Contains(renderer)))
                    {
                        foundEnabled = true;
                        break;
                    }
                }
                Assert.IsTrue(foundEnabled, "Enabled cascading simplifier must include the renderer in preview render groups.");

                cascade.enabled = false;
                var disabledGroups = preview.GetTargetGroups(ctxDisabled);
                Assert.IsFalse(disabledGroups.Any(g => g.Renderers.Contains(renderer)),
                    "Disabled cascading simplifier must not produce preview render groups.");
            }
            finally
            {
                ctxDisabled.Invalidate();
                ctxEnabled.Invalidate();
                UnityEditor.Undo.ClearUndo(avatar);
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ShouldNotInvalidateClothingBoneMappingOnUnrelatedHierarchyChanges()
        {
            var avatar = new GameObject("HierarchyStableAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var armature = new GameObject("Armature");
            var hips = new GameObject("Hips");
            var outfit = new GameObject("Outfit");
            var outfitArm = new GameObject("Armature");
            var outfitHips = new GameObject("Hips");
            var previewCtx = new nadena.dev.ndmf.preview.ComputeContext("PreviewStabilityCheck");
            var unrelatedScene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            try
            {
                armature.transform.SetParent(avatar.transform, false);
                hips.transform.SetParent(armature.transform, false);
                outfit.transform.SetParent(avatar.transform, false);
                outfitArm.transform.SetParent(outfit.transform, false);
                outfitHips.transform.SetParent(outfitArm.transform, false);

                var merge = outfitArm.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                merge.mergeTarget.Set(armature);

                var map = AutomaticJointProtection.GetClothingBoneMap(avatar, previewCtx);
                Assert.IsTrue(map.TryGetValue(outfitHips.transform, out var mapped) && mapped == hips.transform);
                Assert.IsFalse(previewCtx.IsInvalidated);

                // Simulate NDMF preview proxy creation/destruction firing EditorApplication.hierarchyChanged.
                var proxy = new GameObject("NDMFPreviewProxy");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(proxy, unrelatedScene);
                DecimationMasks.OnHierarchyChanged();
                Object.DestroyImmediate(proxy);
                DecimationMasks.OnHierarchyChanged();
                nadena.dev.ndmf.preview.ComputeContext.FlushInvalidates();

                Assert.IsFalse(previewCtx.IsInvalidated,
                    "EditorApplication.hierarchyChanged from preview proxy churn must not invalidate cached clothing bone mappings or cause an infinite preview rebuild loop.");

                // Explicit DecimationMasks.Clear() (e.g. Undo/Redo or project change) still invalidates mappings.
                DecimationMasks.Clear();
                nadena.dev.ndmf.preview.ComputeContext.FlushInvalidates();
                Assert.IsTrue(previewCtx.IsInvalidated);
            }
            finally
            {
                previewCtx.Invalidate();
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(unrelatedScene);
                Object.DestroyImmediate(avatar);
                DecimationMasks.Clear();
            }
        }
#endif

        [Test]
        public void ShouldInvalidateBonePickersOnProtectedAreasReorderAndRefreshScenePickerWeights()
        {
            var root = new GameObject("PickerBindingRig");
            var boneA = new GameObject("BoneA");
            var boneB = new GameObject("BoneB");
            var meshGo = new GameObject("Skinned", typeof(SkinnedMeshRenderer), typeof(MeshiaMeshSimplifier));
            var mesh = CutMeshPreparationTests.Grid();
            try
            {
                boneA.transform.SetParent(root.transform, false);
                boneB.transform.SetParent(root.transform, false);
                meshGo.transform.SetParent(root.transform, false);

                var n = mesh.vertexCount;
                var bpv = new Unity.Collections.NativeArray<byte>(n, Unity.Collections.Allocator.Temp);
                var bw = new Unity.Collections.NativeArray<BoneWeight1>(n, Unity.Collections.Allocator.Temp);
                try
                {
                    for (var i = 0; i < n; i++)
                    {
                        bpv[i] = 1;
                        bw[i] = new BoneWeight1 { boneIndex = 0, weight = 1f };
                    }
                    mesh.SetBoneWeights(bpv, bw);
                    mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };

                    var skin = meshGo.GetComponent<SkinnedMeshRenderer>();
                    skin.sharedMesh = mesh;
                    skin.bones = new[] { boneA.transform, boneB.transform };
                    skin.rootBone = boneA.transform;

                    var simplifier = meshGo.GetComponent<MeshiaMeshSimplifier>();
                    simplifier.ProtectedAreas.Add(new DecimationMask
                    {
                        Enabled = true,
                        Kind = DecimationMaskKind.BoneWeights,
                        BoneWeightMode = BoneWeightProtectionMode.Selected,
                        BoneNames = new System.Collections.Generic.List<string> { "BoneA" },
                    });
                    simplifier.ProtectedAreas.Add(new DecimationMask
                    {
                        Enabled = true,
                        Kind = DecimationMaskKind.BoneWeights,
                        BoneWeightMode = BoneWeightProtectionMode.Selected,
                        BoneNames = new System.Collections.Generic.List<string> { "BoneB" },
                    });

                    const string path0 = "ProtectedAreas.Array.data[0]";
                    using var so = new UnityEditor.SerializedObject(simplifier);
                    so.Update();
                    var mask0Prop = so.FindProperty(path0);
                    var fingerprint0 = DecimationMaskDrawer.ComputeMaskIdentityFingerprint(mask0Prop);

                    BoneWeightScenePicker.Toggle(simplifier, path0, skin);
                    Assert.IsTrue(BoneWeightScenePicker.ValidateActiveBinding(so, out _),
                        "Scene picker binding must be valid before reordering.");
                    Assert.IsTrue(BoneWeightMaskPickerWindow.ValidateBoundMask(so, path0, "ProtectedAreas", 2, fingerprint0, skin, mesh, out _),
                        "Dropdown picker binding must be valid before reordering.");

                    // Reorder two identical-kind BoneWeights masks on the SAME renderer!
                    so.FindProperty("ProtectedAreas").MoveArrayElement(0, 1);
                    so.ApplyModifiedPropertiesWithoutUndo();
                    so.Update();

                    Assert.IsFalse(BoneWeightScenePicker.ValidateActiveBinding(so, out _),
                        "Reordering masks on the same renderer must invalidate BoneWeightScenePicker.");
                    Assert.IsFalse(BoneWeightMaskPickerWindow.ValidateBoundMask(so, path0, "ProtectedAreas", 2, fingerprint0, skin, mesh, out _),
                        "Reordering masks on the same renderer must invalidate BoneWeightMaskPickerWindow.");

                    // Verify ScenePicker picks BoneA, then immediately picks BoneB after in-place SetBoneWeights, and guards zero scale.
                    var l2w = meshGo.transform.localToWorldMatrix;
                    var worldNormal = l2w.MultiplyVector(Vector3.forward).normalized;
                    var worldTarget = l2w.MultiplyPoint3x4(new Vector3(0.065f, 0.065f, 0f));
                    var ray = new Ray(worldTarget - worldNormal, worldNormal);

                    Assert.IsTrue(BoneWeightScenePicker.TryPickBoneAtRay(skin, mesh, ray, out var pickedBefore, out _));
                    Assert.AreEqual("BoneA", pickedBefore);

                    for (var i = 0; i < n; i++)
                        bw[i] = new BoneWeight1 { boneIndex = 1, weight = 1f };
                    mesh.SetBoneWeights(bpv, bw);

                    Assert.IsTrue(BoneWeightScenePicker.TryPickBoneAtRay(skin, mesh, ray, out var pickedAfter, out _));
                    Assert.AreEqual("BoneB", pickedAfter, "Scene picker must immediately reflect in-place SetBoneWeights changes.");

                    meshGo.transform.localScale = Vector3.zero;
                    Assert.IsFalse(BoneWeightScenePicker.TryPickBoneAtRay(skin, mesh, ray, out _, out _),
                        "Zero-scale renderer must cleanly fail ray picking without NaN/singular inversion.");
                }
                finally
                {
                    if (bpv.IsCreated) bpv.Dispose();
                    if (bw.IsCreated) bw.Dispose();
                }
            }
            finally
            {
                BoneWeightScenePicker.Stop();
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                DecimationMasks.Clear();
            }
        }
    }
}
