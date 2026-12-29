#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using MeshiaKai.MeshSimplification.Editor.Localization;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using nadena.dev.ndmf;
using nadena.dev.ndmf.platform;
using nadena.dev.ndmf.preview;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public class FaceBodyDecimationTests
    {
        public class TestWindow : EditorWindow { }

        private sealed class TraceAndOptimize : MonoBehaviour
        {
            public bool mmdWorldCompatibility = true;
        }

        private sealed class VRCAvatarDescriptor : MonoBehaviour
        {
            public SkinnedMeshRenderer? VisemeSkinnedMesh;
            public string[] VisemeBlendShapes = Array.Empty<string>();
        }

        private int previousDisablePreviewDepth;

        [SetUp]
        public void SetUp()
        {
            previousDisablePreviewDepth = NDMFPreview.DisablePreviewDepth;
            NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth + 1;
            FaceSubmeshDetector.ClearCache();
            FaceBlendShapeProtection.ClearCache();
        }

        [TearDown]
        public void TearDown()
        {
            NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth;
            FaceSubmeshDetector.ClearCache();
            FaceBlendShapeProtection.ClearCache();
        }

        private static Mesh BuildMultiSubmeshGrid(
            (int Cols, int Rows, int BoneIndex, Vector3 Offset)[] patches,
            out int[] patchVertStarts,
            out int[] patchVertCounts)
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var weights = new List<BoneWeight>();
            var subTris = new List<int>[patches.Length];
            patchVertStarts = new int[patches.Length];
            patchVertCounts = new int[patches.Length];

            for (var p = 0; p < patches.Length; p++)
            {
                var (cols, rows, boneIdx, offset) = patches[p];
                var vc = cols + 1;
                var vr = rows + 1;
                var start = verts.Count;
                patchVertStarts[p] = start;
                patchVertCounts[p] = vc * vr;
                for (var r = 0; r < vr; r++)
                {
                    var v = (float)r / rows;
                    for (var c = 0; c < vc; c++)
                    {
                        var u = (float)c / cols;
                        verts.Add(offset + new Vector3((u - 0.5f) * 0.20f, (v - 0.5f) * 0.16f, 0f));
                        uvs.Add(new Vector2(u, v));
                        weights.Add(new BoneWeight { boneIndex0 = boneIdx, weight0 = 1f });
                    }
                }
                var tris = new List<int>(cols * rows * 6);
                for (var r = 0; r < rows; r++)
                {
                    for (var c = 0; c < cols; c++)
                    {
                        var a = start + r * vc + c;
                        var b = a + 1;
                        var d = a + vc;
                        var e = d + 1;
                        tris.Add(a); tris.Add(d); tris.Add(b);
                        tris.Add(b); tris.Add(d); tris.Add(e);
                    }
                }
                subTris[p] = tris;
            }

            var mesh = new Mesh { name = "MultiSubmeshFaceFixture" };
            mesh.vertices = verts.ToArray();
            mesh.uv = uvs.ToArray();
            mesh.boneWeights = weights.ToArray();
            mesh.subMeshCount = patches.Length;
            for (var p = 0; p < patches.Length; p++)
                mesh.SetTriangles(subTris[p], p);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AddPatchBlendShape(Mesh mesh, string name, int startVert, int vertCount, Vector3 delta)
        {
            var deltas = new Vector3[mesh.vertexCount];
            for (var i = 0; i < vertCount; i++) deltas[startVert + i] = delta;
            mesh.AddBlendShapeFrame(name, 100f, deltas, null, null);
        }

        private static void AssignContextHeadBone(AvatarProtectionPreset.PresetContext context, Transform head)
        {
            typeof(AvatarProtectionPreset.PresetContext)
                .GetField("HeadBone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(context, head);
            context.HumanoidByTransform[head] = HumanBodyBones.Head;
        }

        [Test]
        public void FaceSubmeshDetectorDistinguishesMixedBodyFromPureFaceAndFailsClosed()
        {
            var root = new GameObject("FaceDetectorAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var head = new GameObject("Head"); head.transform.SetParent(root.transform);
            var earBone = new GameObject("ear.L"); earBone.transform.SetParent(head.transform);

            var faceMat = new Material(Shader.Find("Standard")) { name = "Luchika_Face" };
            var faceAlphaMat = new Material(Shader.Find("Standard")) { name = "Luchika_Face_alpha" };
            var hairMat = new Material(Shader.Find("Standard")) { name = "TwoMix_AshGray" };
            var tearMat = new Material(Shader.Find("Standard")) { name = "TearOverlay" };

            // Mixed Body: Sub[0]=Face (Head), Sub[1]=FaceAlpha (Head), Sub[2]=Ears (ear.L, 400 tris, non-facial shape).
            var mixedMesh = BuildMultiSubmeshGrid(new[]
            {
                (10, 10, 0, Vector3.zero),
                (6, 6, 0, new Vector3(0f, 0f, 0.01f)),
                (20, 10, 1, new Vector3(0f, 0.15f, 0f)),
            }, out var mStarts, out var mCounts);
            mixedMesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
            AddPatchBlendShape(mixedMesh, "vrc.v_aa", mStarts[0], mCounts[0], new Vector3(0f, -0.01f, 0f));
            AddPatchBlendShape(mixedMesh, "vrc.blink", mStarts[0], mCounts[0], new Vector3(0f, -0.008f, 0f));
            AddPatchBlendShape(mixedMesh, "eye_close", mStarts[1], mCounts[1], new Vector3(0f, -0.006f, 0f));
            AddPatchBlendShape(mixedMesh, "eye_joy", mStarts[1], mCounts[1], new Vector3(0f, 0.005f, 0f));
            AddPatchBlendShape(mixedMesh, "smile", mStarts[1], mCounts[1], new Vector3(0.004f, 0f, 0f));
            AddPatchBlendShape(mixedMesh, "Style 1", mStarts[2], mCounts[2], new Vector3(0.005f, 0f, 0f));

            var mixedGo = new GameObject("Body"); mixedGo.transform.SetParent(root.transform);
            var mixedSmr = mixedGo.AddComponent<SkinnedMeshRenderer>();
            mixedSmr.sharedMesh = mixedMesh;
            mixedSmr.bones = new[] { head.transform, earBone.transform };
            mixedSmr.sharedMaterials = new[] { faceMat, faceAlphaMat, hairMat };

            // Pure-face Body (rurune-style): Sub[0]=body (Head), Sub[1]=body_option (Head, blink/smile shapes).
            var pureMesh = BuildMultiSubmeshGrid(new[]
            {
                (10, 10, 0, Vector3.zero),
                (12, 10, 0, new Vector3(0f, 0f, 0.01f)),
            }, out var pStarts, out var pCounts);
            pureMesh.bindposes = new[] { Matrix4x4.identity };
            AddPatchBlendShape(pureMesh, "vrc.v_aa", pStarts[0], pCounts[0], new Vector3(0f, -0.01f, 0f));
            AddPatchBlendShape(pureMesh, "blink", pStarts[1], pCounts[1], new Vector3(0f, -0.005f, 0f));
            AddPatchBlendShape(pureMesh, "smile", pStarts[1], pCounts[1], new Vector3(0f, 0.005f, 0f));
            AddPatchBlendShape(pureMesh, "joy", pStarts[1], pCounts[1], new Vector3(0.005f, 0f, 0f));

            var pureGo = new GameObject("Face"); pureGo.transform.SetParent(root.transform);
            var pureSmr = pureGo.AddComponent<SkinnedMeshRenderer>();
            pureSmr.sharedMesh = pureMesh;
            pureSmr.bones = new[] { head.transform };
            pureSmr.sharedMaterials = new[] { faceMat, tearMat };

            // Fail-closed test: Sub[1] named "TearOverlay" weighted to Head with 0 blendshapes must NOT match "ear".
            var failClosedMesh = BuildMultiSubmeshGrid(new[]
            {
                (10, 10, 0, Vector3.zero),
                (15, 10, 0, new Vector3(0f, 0f, 0.01f)),
            }, out var fStarts, out var fCounts);
            failClosedMesh.bindposes = new[] { Matrix4x4.identity };
            AddPatchBlendShape(failClosedMesh, "vrc.v_aa", fStarts[0], fCounts[0], new Vector3(0f, -0.01f, 0f));

            var failClosedGo = new GameObject("顔"); failClosedGo.transform.SetParent(root.transform);
            var failClosedSmr = failClosedGo.AddComponent<SkinnedMeshRenderer>();
            failClosedSmr.sharedMesh = failClosedMesh;
            failClosedSmr.bones = new[] { head.transform };
            failClosedSmr.sharedMaterials = new[] { faceMat, tearMat };

            try
            {
                var ctx = new AvatarProtectionPreset.PresetContext(root);
                AssignContextHeadBone(ctx, head.transform);

                var mixedAnalysis = FaceSubmeshDetector.Analyze(ctx, mixedSmr);
                Assert.IsTrue(mixedAnalysis.IsFaceRenderer);
                Assert.IsTrue(mixedAnalysis.IsMixedMesh, "Mixed Body with ear.L submesh must be detected as mixed.");
                CollectionAssert.AreEqual(new[] { 0, 1 }, mixedAnalysis.FaceSubmeshIndices);
                CollectionAssert.AreEqual(new[] { 2 }, mixedAnalysis.NonFaceSubmeshIndices);
                Assert.AreEqual(400, mixedAnalysis.NonFaceTriangleCount);

                var pureAnalysis = FaceSubmeshDetector.Analyze(ctx, pureSmr);
                Assert.IsTrue(pureAnalysis.IsFaceRenderer);
                Assert.IsFalse(pureAnalysis.IsMixedMesh, "Pure-face mesh with Head-weighted option submesh must stay pure-face.");

                var failClosedAnalysis = FaceSubmeshDetector.Analyze(ctx, failClosedSmr);
                Assert.IsTrue(failClosedAnalysis.IsFaceRenderer);
                Assert.IsFalse(failClosedAnalysis.IsMixedMesh, "'TearOverlay' weighted to Head must fail closed as face.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mixedMesh);
                Object.DestroyImmediate(pureMesh);
                Object.DestroyImmediate(failClosedMesh);
                Object.DestroyImmediate(faceMat);
                Object.DestroyImmediate(faceAlphaMat);
                Object.DestroyImmediate(hairMat);
                Object.DestroyImmediate(tearMat);
            }
        }

        [Test]
        public void InitialFaceConfigurationAutoMasksMixedBodySetsBudgetRoleAndPreservesUserMasks()
        {
            var root = new GameObject("InitialFaceConfigAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var head = new GameObject("Head"); head.transform.SetParent(root.transform);
            var earBone = new GameObject("ear.L"); earBone.transform.SetParent(head.transform);
            var faceMat = new Material(Shader.Find("Standard")) { name = "Face_Main" };
            var earMat = new Material(Shader.Find("Standard")) { name = "Hair_Ears" };

            var mixedMesh = BuildMultiSubmeshGrid(new[]
            {
                (10, 10, 0, Vector3.zero),
                (20, 10, 1, new Vector3(0f, 0.15f, 0f)),
            }, out var starts, out var counts);
            mixedMesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
            AddPatchBlendShape(mixedMesh, "vrc.v_aa", starts[0], counts[0], new Vector3(0f, -0.01f, 0f));

            var bodyGo = new GameObject("Body"); bodyGo.transform.SetParent(root.transform);
            var bodySmr = bodyGo.AddComponent<SkinnedMeshRenderer>();
            bodySmr.sharedMesh = mixedMesh;
            bodySmr.bones = new[] { head.transform, earBone.transform };
            bodySmr.sharedMaterials = new[] { faceMat, earMat };

            var settingsGo = new GameObject("Settings"); settingsGo.transform.SetParent(root.transform);
            var component = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();

            try
            {
                var ctx = AvatarProtectionPreset.CreateContext(component);
                AssignContextHeadBone(ctx, head.transform);
                var entry = component.Entries[0];
                Assert.IsFalse(entry.Enabled, "Raw constructor keeps Body disabled before initial face configuration.");
                Assert.AreEqual(AvatarMeshRole.Face, AvatarProtectionPreset.ClassifyBudgetRole(ctx, bodySmr, entry));

                var configuredMixed = AvatarProtectionPreset.ApplyInitialFaceConfiguration(ctx, component, entry);
                Assert.IsTrue(configuredMixed);
                Assert.IsTrue(entry.Enabled, "Mixed Body should auto-enable after face slot masking.");
                Assert.IsFalse(entry.Options.FaQem.Effective.PreserveFacialBlendShapes,
                    "Mixed Body with all face slots locked by MaterialSlots does not need experimental PreserveFacialBlendShapes.");
                Assert.AreEqual(1, entry.ProtectedAreas.Count);
                Assert.AreEqual(DecimationMaskKind.MaterialSlots, entry.ProtectedAreas[0].Kind);
                CollectionAssert.AreEqual(new[] { 0 }, entry.ProtectedAreas[0].MaterialSlotIndices);
                Assert.AreEqual(AvatarMeshRole.Hair, AvatarProtectionPreset.ClassifyBudgetRole(ctx, bodySmr, entry),
                    "Mixed Body with all face slots masked should receive Hair budget role weight.");

                // Re-running with user-authored mask must never clobber or duplicate ProtectedAreas.
                entry.ProtectedAreas[0].MaterialSlotIndices.Add(1);
                AvatarProtectionPreset.ApplyInitialFaceConfiguration(ctx, component, entry);
                Assert.AreEqual(1, entry.ProtectedAreas.Count);
                CollectionAssert.AreEqual(new[] { 0, 1 }, entry.ProtectedAreas[0].MaterialSlotIndices);
                Assert.IsTrue(entry.Enabled, "Mixed Body with all face slots still covered remains enabled.");
                Assert.IsFalse(entry.Options.FaQem.Effective.PreserveFacialBlendShapes);

                // Existing non-covering mask (e.g. disabled mask) must never be clobbered AND must fail closed (not auto-enable),
                // enabling PreserveFacialBlendShapes because face slots are now exposed.
                entry.ProtectedAreas[0].Enabled = false;
                entry.Enabled = true;
                var configuredExposed = AvatarProtectionPreset.ApplyInitialFaceConfiguration(ctx, component, entry);
                Assert.IsFalse(configuredExposed, "Mixed Body with exposed face slots must not report auto-configured.");
                Assert.IsFalse(entry.Enabled, "Mixed Body with exposed face slots must fail closed to disabled.");
                Assert.IsTrue(entry.Options.FaQem.Effective.PreserveFacialBlendShapes,
                    "Mixed Body with exposed face slots should enable PreserveFacialBlendShapes.");
                Assert.AreEqual(1, entry.ProtectedAreas.Count, "Disabled user mask must not be clobbered.");

                // AdjustQuality must respect MaterialSlots masked floor on a face-masked mixed Body.
                entry.ProtectedAreas[0].Enabled = true;
                entry.ProtectedAreas[0].MaterialSlotIndices.Clear();
                entry.ProtectedAreas[0].MaterialSlotIndices.Add(0); // 200 face tris locked, 400 ear tris reducible
                entry.Enabled = true;
                entry.TargetTriangleCount = 600;
                component.TargetTriangleCount = 100; // Smaller than the 200 masked face triangles
                var inspector = UnityEditor.Editor.CreateEditor(component);
                try
                {
                    inspector.GetType().GetMethod("AdjustQuality", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(inspector, new object[] { -1 });
                    Assert.GreaterOrEqual(entry.TargetTriangleCount, 200,
                        "AdjustQuality must never allocate fewer triangles than a MaterialSlots mask locks.");
                }
                finally
                {
                    Object.DestroyImmediate(inspector);
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mixedMesh);
                Object.DestroyImmediate(faceMat);
                Object.DestroyImmediate(earMat);
            }
        }

        [Test]
        public void PresetsSetPreserveFacialBlendShapesOnFaceWithBlendShapesAndRoundTripDetection()
        {
            var root = new GameObject("FacePresetAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var faceMesh = BuildMultiSubmeshGrid(new[] { (6, 6, 0, Vector3.zero) }, out var starts, out var counts);
            faceMesh.bindposes = new[] { Matrix4x4.identity };
            AddPatchBlendShape(faceMesh, "vrc.v_aa", starts[0], counts[0], new Vector3(0f, -0.01f, 0f));

            var head = new GameObject("Head"); head.transform.SetParent(root.transform);
            var bodyGo = new GameObject("Body"); bodyGo.transform.SetParent(root.transform);
            var bodySmr = bodyGo.AddComponent<SkinnedMeshRenderer>();
            bodySmr.sharedMesh = faceMesh;
            bodySmr.bones = new[] { head.transform };

            var outfit = GameObject.CreatePrimitive(PrimitiveType.Cube);
            outfit.name = "Outfit";
            outfit.transform.SetParent(root.transform);

            var settings = new GameObject("Settings"); settings.transform.SetParent(root.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();

            try
            {
                foreach (var level in new[] { AvatarProtectionLevel.Conservative, AvatarProtectionLevel.Aggressive, AvatarProtectionLevel.Extreme })
                {
                    AvatarProtectionPreset.Apply(component, level);
                    Assert.IsTrue(component.Entries[0].Options.FaQem.Effective.PreserveFacialBlendShapes,
                        $"Preset {level} must enable PreserveFacialBlendShapes on unmasked face meshes with blendshapes.");
                    Assert.IsFalse(component.Entries[1].Options.FaQem.Effective.PreserveFacialBlendShapes,
                        $"Preset {level} must not enable PreserveFacialBlendShapes on non-face meshes.");
                    Assert.AreEqual(level, AvatarProtectionPreset.DetectActiveLevel(component),
                        $"DetectActiveLevel must round-trip {level} with PreserveFacialBlendShapes enabled.");
                }

                // When all detected face slots are already protected by MaterialSlots, presets must keep
                // PreserveFacialBlendShapes OFF (clearing it if previously enabled) and still round-trip DetectActiveLevel.
                component.Entries[0].ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.MaterialSlots,
                    MaterialSlotIndices = new List<int> { 0 },
                });
                foreach (var level in new[] { AvatarProtectionLevel.Conservative, AvatarProtectionLevel.Aggressive, AvatarProtectionLevel.Extreme })
                {
                    component.Entries[0].Options.FaQem.PreserveFacialBlendShapes = true;
                    AvatarProtectionPreset.Apply(component, level);
                    Assert.IsFalse(component.Entries[0].Options.FaQem.Effective.PreserveFacialBlendShapes,
                        $"Preset {level} must not re-enable PreserveFacialBlendShapes when all face slots are already protected.");
                    Assert.AreEqual(level, AvatarProtectionPreset.DetectActiveLevel(component),
                        $"DetectActiveLevel must round-trip {level} on face-masked meshes without PreserveFacialBlendShapes.");
                }

                // Disabling the face MaterialSlots mask exposes the face again, so presets re-enable PreserveFacialBlendShapes.
                component.Entries[0].ProtectedAreas[0].Enabled = false;
                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.IsTrue(component.Entries[0].Options.FaQem.Effective.PreserveFacialBlendShapes,
                    "Extreme preset must re-enable PreserveFacialBlendShapes once face MaterialSlots mask is disabled.");
                Assert.AreEqual(AvatarProtectionLevel.Extreme, AvatarProtectionPreset.DetectActiveLevel(component));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(faceMesh);
            }
        }

        [UnityTest]
        public IEnumerator ToggleOnRebalanceGivesBodyFairShareRelievesPeersAndSupportsSingleStepUndo()
        {
            var root = new GameObject("ToggleRebalanceAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var head = new GameObject("Head"); head.transform.SetParent(root.transform);

            // Body: 1000 tris (25x20x2), initially disabled.
            var bodyMesh = BuildMultiSubmeshGrid(new[] { (25, 20, 0, Vector3.zero) }, out var bStarts, out var bCounts);
            bodyMesh.bindposes = new[] { Matrix4x4.identity };
            AddPatchBlendShape(bodyMesh, "vrc.v_aa", bStarts[0], bCounts[0], new Vector3(0f, -0.01f, 0f));
            var bodyGo = new GameObject("Body"); bodyGo.transform.SetParent(root.transform);
            var bodySmr = bodyGo.AddComponent<SkinnedMeshRenderer>();
            bodySmr.sharedMesh = bodyMesh;
            bodySmr.bones = new[] { head.transform };

            // Outfit: 2000 tris (40x25x2), initially enabled and reduced to 1000 to fit budget=2000.
            var outfitMesh = BuildMultiSubmeshGrid(new[] { (40, 25, 0, new Vector3(0f, -0.3f, 0f)) }, out _, out _);
            var outfitGo = new GameObject("Outfit"); outfitGo.transform.SetParent(root.transform);
            outfitGo.AddComponent<MeshFilter>().sharedMesh = outfitMesh;
            outfitGo.AddComponent<MeshRenderer>();

            var settingsGo = new GameObject("Settings"); settingsGo.transform.SetParent(root.transform);
            var component = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = true;
            component.TargetTriangleCount = 2000;
            component.RefreshEntries();
            component.Entries[0].Enabled = false;
            component.Entries[0].TargetTriangleCount = 1000;
            component.Entries[1].Enabled = true;
            component.Entries[1].TargetTriangleCount = 1000;

            var inspector = UnityEditor.Editor.CreateEditor(component);
            var window = ScriptableObject.CreateInstance<TestWindow>();
            try
            {
                var ui = inspector.CreateInspectorGUI();
                window.rootVisualElement.Add(ui);
                window.Show();
                for (var i = 0; i < 6; i++) yield return null;

                var rows = ui.Query<TemplateContainer>().ToList().Where(r => r.userData is int).OrderBy(r => (int)r.userData).ToArray();
                Assert.AreEqual(2, rows.Length);

                var beforeJson = EditorJsonUtility.ToJson(component);
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();

                rows[0].Q<Toggle>("EnabledToggle").value = true;
                for (var i = 0; i < 4; i++) yield return null;

                Assert.IsTrue(component.Entries[0].Enabled, "Body must be enabled.");
                Assert.That(component.Entries[0].TargetTriangleCount, Is.LessThan(1000),
                    "Toggling Body ON with AutoAdjust must give Body a reduced allocation instead of leaving it at 100%.");
                Assert.That(component.Entries[1].TargetTriangleCount, Is.GreaterThan(1000),
                    "Triangles freed by Body must be returned to unlocked peers.");
                Assert.AreEqual(2000, component.Entries[0].TargetTriangleCount + component.Entries[1].TargetTriangleCount,
                    "Total allocated triangles must remain equal to the requested budget.");

                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                for (var i = 0; i < 4; i++) yield return null;

                Assert.AreEqual(beforeJson, EditorJsonUtility.ToJson(component),
                    "Single-step Undo must revert both enabling Body and rebalancing allocations.");
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(component);
                Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(bodyMesh);
                Object.DestroyImmediate(outfitMesh);
            }
        }

        [Test]
        public void FaceBlendShapeProtectionCollectsClipsMmdAndRunsInNdmfBuild()
        {
            var root = new GameObject("FaceNdmfBuildAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var head = new GameObject("Head"); head.transform.SetParent(root.transform);

            var mesh = BuildMultiSubmeshGrid(new[] { (12, 10, 0, Vector3.zero) }, out var starts, out var counts);
            mesh.bindposes = new[] { Matrix4x4.identity };
            // Shape 0: animated via clip (crease).
            var animDeltas = new Vector3[mesh.vertexCount];
            var verts = mesh.vertices;
            for (var i = 0; i < verts.Length; i++)
                animDeltas[i] = verts[i].y >= 0f ? new Vector3(0f, -0.015f, 0.005f) : new Vector3(0f, 0.015f, 0.005f);
            mesh.AddBlendShapeFrame("AnimSmile", 100f, animDeltas, null, null);
            // Shape 1: MMD shape.
            AddPatchBlendShape(mesh, "あ", starts[0], counts[0], new Vector3(0f, -0.01f, 0f));
            // Shape 2: static rest-active customization shape (not animated, not MMD).
            AddPatchBlendShape(mesh, "StaticNoseTweak", starts[0], counts[0], new Vector3(0f, 0f, 0.005f));

            var bodyGo = new GameObject("Body"); bodyGo.transform.SetParent(root.transform);
            var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.bones = new[] { head.transform };
            smr.SetBlendShapeWeight(2, 100f); // rest-active static shape

            var clip = new AnimationClip { name = "SmileClip" };
            clip.SetCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.AnimSmile", AnimationCurve.Linear(0f, 0f, 1f, 100f));
            var controller = new AnimatorController { name = "FaceTestCtrl" };
            controller.AddLayer("Base");
            var state = controller.layers[0].stateMachine.AddState("Smile");
            state.motion = clip;
            var animator = root.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;

            var settingsGo = new GameObject("Settings"); settingsGo.transform.SetParent(root.transform);
            var component = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            component.Entries[0].Enabled = true;
            component.Entries[0].TargetTriangleCount = 60;
            component.Entries[0].Options = MeshSimplifierOptions.ExtremeAvatar;
            component.Entries[0].Options.FaQem.PreserveFacialBlendShapes = true;

            GameObject? clone = null;
            try
            {
                var activeWeights = ActiveBlendShapeWeights.FromRenderer(smr, mesh);
                var result = FaceBlendShapeProtection.Calculate(root, smr, mesh, component.Entries[0].Options, activeWeights);
                Assert.IsFalse(result.IsEmpty);
                Assert.IsNotNull(result.Deformation);
                // Guarded shapes should include AnimSmile + あ (2 shapes), excluding StaticNoseTweak.
                Assert.AreEqual(2, result.Deformation!.ShapeCount,
                    "FaceBlendShapeProtection should collect animated clip + MMD shapes and exclude static rest-active shapes.");

                var sigBefore = FaceBlendShapeProtection.ComputeAvatarDependencySignature(root);
                clip.SetCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.StaticNoseTweak", AnimationCurve.Linear(0f, 0f, 1f, 100f));
                EditorUtility.SetDirty(clip);
                var sigAfter = FaceBlendShapeProtection.ComputeAvatarDependencySignature(root);
                Assert.AreNotEqual(sigBefore, sigAfter, "Editing an animation clip must invalidate the avatar facial dependency signature.");

                // Verify NDMF build wires BlendShapeDeformation into FaQemInputs.
                FaQemInputs? measuredInputs = null;
                void OnMeasured(GameObject r, Renderer rend, Mesh src, MeshSimplificationTarget tgt,
                    MeshSimplifierOptions opts, BitArray? bones, Mesh dst, FaQemCountProfile? prof,
                    ProtectedVertexSelection? prot, FaQemInputs? inputs)
                {
                    if (r == clone && rend.name == "Body") measuredInputs = inputs;
                }

                clone = Object.Instantiate(root);
                NdmfPlugin.MeshMeasured += OnMeasured;
                try
                {
                    var buildCtx = AvatarProcessor.ProcessAvatar(clone, GenericPlatform.Instance);
                    Assert.IsTrue(buildCtx.Successful);
                }
                finally
                {
                    NdmfPlugin.MeshMeasured -= OnMeasured;
                }

                Assert.IsNotNull(measuredInputs?.BlendShapeDeformation,
                    "NDMF build must populate FaQemInputs.BlendShapeDeformation when PreserveFacialBlendShapes is enabled.");
            }
            finally
            {
                if (clone != null) Object.DestroyImmediate(clone);
                AvatarProcessor.CleanTemporaryAssets();
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(clip);
                Object.DestroyImmediate(controller);
            }
        }

        [UnityTest]
        public IEnumerator InspectorLocalizationAndProtectFaceSlotsButtonWorkInEnAndJa()
        {
            var prevLocale = LocalizationProvider.CurrentLocale;
            var root = new GameObject("FaceUiAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var head = new GameObject("Head"); head.transform.SetParent(root.transform);
            var earBone = new GameObject("ear.L"); earBone.transform.SetParent(head.transform);
            var faceMat = new Material(Shader.Find("Standard")) { name = "Face_Main" };
            var earMat = new Material(Shader.Find("Standard")) { name = "Hair_Ears" };

            var mixedMesh = BuildMultiSubmeshGrid(new[]
            {
                (10, 10, 0, Vector3.zero),
                (20, 10, 1, new Vector3(0f, 0.15f, 0f)),
            }, out var starts, out var counts);
            mixedMesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
            AddPatchBlendShape(mixedMesh, "vrc.v_aa", starts[0], counts[0], new Vector3(0f, -0.01f, 0f));

            var bodyGo = new GameObject("Body"); bodyGo.transform.SetParent(root.transform);
            var bodySmr = bodyGo.AddComponent<SkinnedMeshRenderer>();
            bodySmr.sharedMesh = mixedMesh;
            bodySmr.bones = new[] { head.transform, earBone.transform };
            bodySmr.sharedMaterials = new[] { faceMat, earMat };

            // Build a minimal Humanoid Avatar so PresetContext resolves HeadBone automatically.
            var armature = new GameObject("Armature"); armature.transform.SetParent(root.transform);
            var hips = new GameObject("Hips"); hips.transform.SetParent(armature.transform);
            var spine = new GameObject("Spine"); spine.transform.SetParent(hips.transform);
            var chest = new GameObject("Chest"); chest.transform.SetParent(spine.transform);
            var neck = new GameObject("Neck"); neck.transform.SetParent(chest.transform);
            head.transform.SetParent(neck.transform);

            var settingsGo = new GameObject("Settings"); settingsGo.transform.SetParent(root.transform);
            var component = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            component.Entries[0].Enabled = true;

            var inspector = UnityEditor.Editor.CreateEditor(component);
            var window = ScriptableObject.CreateInstance<TestWindow>();
            try
            {
                LocalizationProvider.CurrentLocale = "en";
                var ui = inspector.CreateInspectorGUI();
                window.rootVisualElement.Add(ui);
                window.Show();
                for (var i = 0; i < 6; i++) yield return null;

                var row = ui.Query<TemplateContainer>().ToList().First(r => r.userData is int idx && idx == 0);
                row.Q<Toggle>("OptionsToggle").value = true;
                for (var i = 0; i < 6; i++) yield return null;

                var bsToggle = row.Q<Toggle>("PreserveFacialBlendShapesToggle");
                Assert.IsNotNull(bsToggle);
                Assert.AreEqual("Preserve Facial BlendShapes (Experimental)", bsToggle.label);

                var expHelp = row.Q<HelpBox>("PureFaceExperimentalHelpBox");
                Assert.IsNotNull(expHelp);
                Assert.AreEqual(DisplayStyle.Flex, expHelp.style.display.value,
                    "Expanded enabled face entry without face-slot masks should show the experimental HelpBox.");

                var protectRow = row.Q<VisualElement>("ProtectFaceSlotsRow");
                Assert.IsNotNull(protectRow);
                Assert.AreEqual(DisplayStyle.Flex, protectRow.style.display.value,
                    "Expanded unmasked mixed Body entry should show the Protect Face Slots button.");

                var beforeJson = EditorJsonUtility.ToJson(component);
                LocalizationProvider.CurrentLocale = "ja";
                for (var i = 0; i < 4; i++) yield return null;
                Assert.AreEqual("顔のブレンドシェイプを保護（実験的）", bsToggle.label);
                Assert.AreEqual(beforeJson, EditorJsonUtility.ToJson(component),
                    "Switching locale must never mutate serialized component settings.");

                // Click Protect Face Slots -> adds MaterialSlots mask, clears redundant PreserveFacialBlendShapes,
                // and hides both prompts, with single-step Undo.
                var initialFq = component.Entries[0].Options.FaQem.Effective;
                initialFq.PreserveFacialBlendShapes = true;
                component.Entries[0].Options.FaQem = initialFq;
                EditorUtility.SetDirty(component);
                inspector.serializedObject.Update();
                var protectBtn = row.Q<Button>("ProtectFaceSlotsButton");
                typeof(Clickable).GetMethod("SimulateSingleClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(protectBtn.clickable, new object?[] { null, 0 });
                for (var i = 0; i < 4; i++) yield return null;

                Assert.AreEqual(1, component.Entries[0].ProtectedAreas.Count);
                Assert.AreEqual(DecimationMaskKind.MaterialSlots, component.Entries[0].ProtectedAreas[0].Kind);
                CollectionAssert.AreEqual(new[] { 0 }, component.Entries[0].ProtectedAreas[0].MaterialSlotIndices);
                Assert.IsFalse(component.Entries[0].Options.FaQem.Effective.PreserveFacialBlendShapes,
                    "Protect Face Slots must clear redundant PreserveFacialBlendShapes once all face slots are masked.");
                Assert.AreEqual(DisplayStyle.None, protectRow.style.display.value);
                Assert.AreEqual(DisplayStyle.None, expHelp.style.display.value);

                Undo.PerformUndo();
                for (var i = 0; i < 4; i++) yield return null;
                Assert.AreEqual(0, component.Entries[0].ProtectedAreas.Count);
                Assert.IsTrue(component.Entries[0].Options.FaQem.Effective.PreserveFacialBlendShapes,
                    "Single-step Undo of Protect Face Slots must restore prior PreserveFacialBlendShapes state.");

                // Re-apply, disable the existing MaterialSlots entry, then click Protect Face Slots again:
                // it must re-enable the existing entry in place instead of appending a duplicate, with single-step Undo.
                component.Entries[0].ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = false,
                    Kind = DecimationMaskKind.MaterialSlots,
                    MaterialSlotIndices = new List<int> { 0 },
                });
                EditorUtility.SetDirty(component);
                inspector.serializedObject.Update();
                typeof(MeshiaCascadingAvatarMeshSimplifierEditor)
                    .GetMethod("UpdateAlgorithmOptionAvailability", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(inspector, new object[] { row });
                for (var i = 0; i < 4; i++) yield return null;
                Assert.AreEqual(DisplayStyle.Flex, protectRow.style.display.value,
                    "Disabled MaterialSlots mask leaves face slots unprotected and should show Protect Face Slots.");

                typeof(Clickable).GetMethod("SimulateSingleClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(protectBtn.clickable, new object?[] { null, 0 });
                for (var i = 0; i < 4; i++) yield return null;

                Assert.AreEqual(1, component.Entries[0].ProtectedAreas.Count,
                    "Clicking Protect Face Slots with a disabled face MaterialSlots mask must not append a duplicate.");
                Assert.IsTrue(component.Entries[0].ProtectedAreas[0].Enabled);
                CollectionAssert.AreEqual(new[] { 0 }, component.Entries[0].ProtectedAreas[0].MaterialSlotIndices);
                Assert.AreEqual(DisplayStyle.None, protectRow.style.display.value);

                Undo.PerformUndo();
                for (var i = 0; i < 4; i++) yield return null;
                Assert.AreEqual(1, component.Entries[0].ProtectedAreas.Count);
                Assert.IsFalse(component.Entries[0].ProtectedAreas[0].Enabled);
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(component);
                Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mixedMesh);
                Object.DestroyImmediate(faceMat);
                Object.DestroyImmediate(earMat);
                LocalizationProvider.CurrentLocale = prevLocale;
            }
        }

        [UnityTest]
        public IEnumerator ExtremePresetEnablesPureFaceBodyRebalancesAndSupportsSingleStepUndo()
        {
            var root = new GameObject("ExtremeFacePresetAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var head = new GameObject("Head"); head.transform.SetParent(root.transform);

            // Pure-face Body: 1000 tris with facial blendshape, initially disabled.
            var bodyMesh = BuildMultiSubmeshGrid(new[] { (25, 20, 0, Vector3.zero) }, out var bStarts, out var bCounts);
            bodyMesh.bindposes = new[] { Matrix4x4.identity };
            AddPatchBlendShape(bodyMesh, "vrc.v_aa", bStarts[0], bCounts[0], new Vector3(0f, -0.01f, 0f));
            var bodyGo = new GameObject("Body"); bodyGo.transform.SetParent(root.transform);
            var bodySmr = bodyGo.AddComponent<SkinnedMeshRenderer>();
            bodySmr.sharedMesh = bodyMesh;
            bodySmr.bones = new[] { head.transform };

            // Outfit: 2000 tris, initially enabled at 1000 to fit budget=2000.
            var outfitMesh = BuildMultiSubmeshGrid(new[] { (40, 25, 0, new Vector3(0f, -0.3f, 0f)) }, out _, out _);
            var outfitGo = new GameObject("Outfit"); outfitGo.transform.SetParent(root.transform);
            outfitGo.AddComponent<MeshFilter>().sharedMesh = outfitMesh;
            outfitGo.AddComponent<MeshRenderer>();

            var settingsGo = new GameObject("Settings"); settingsGo.transform.SetParent(root.transform);
            var component = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = true;
            component.TargetTriangleCount = 2000;
            component.RefreshEntries();
            component.Entries[0].Enabled = false;
            component.Entries[0].TargetTriangleCount = 1000;
            component.Entries[1].Enabled = true;
            component.Entries[1].TargetTriangleCount = 1000;

            var inspector = UnityEditor.Editor.CreateEditor(component);
            var window = ScriptableObject.CreateInstance<TestWindow>();
            try
            {
                var ui = inspector.CreateInspectorGUI();
                window.rootVisualElement.Add(ui);
                window.Show();
                for (var i = 0; i < 4; i++) yield return null;

                var click = typeof(Clickable).GetMethod("SimulateSingleClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

                // 1. Aggressive leaves pure-face Body disabled and preserves allocations.
                click.Invoke(ui.Q<Button>("AggressiveDefaultsButton").clickable, new object?[] { null, 0 });
                for (var i = 0; i < 4; i++) yield return null;
                Assert.IsFalse(component.Entries[0].Enabled, "Aggressive preset must leave pure-face Body disabled.");
                Assert.IsTrue(component.Entries[0].Options.FaQem.Effective.PreserveFacialBlendShapes);
                Assert.AreEqual(1000, component.Entries[0].TargetTriangleCount);
                Assert.AreEqual(1000, component.Entries[1].TargetTriangleCount);

                // 2. Extreme enables FA-QEM Body with PreserveFacialBlendShapes, rebalances, and reverts in one Undo.
                var beforeExtreme = EditorJsonUtility.ToJson(component);
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();

                var extremeBtn = ui.Q<Button>("ExtremeDefaultsButton");
                click.Invoke(extremeBtn.clickable, new object?[] { null, 0 });
                for (var i = 0; i < 4; i++) yield return null;

                Assert.IsTrue(component.Entries[0].Enabled, "Extreme preset must enable eligible FA-QEM pure-face Body.");
                Assert.IsTrue(component.Entries[0].Options.FaQem.Effective.PreserveFacialBlendShapes);
                Assert.That(component.Entries[0].TargetTriangleCount, Is.LessThan(1000),
                    "Extreme preset with Auto Adjust must rebalance newly enabled Body below 100%.");
                Assert.That(component.Entries[1].TargetTriangleCount, Is.GreaterThan(1000),
                    "Freed triangles from newly enabled Body must be returned to unlocked peers.");
                Assert.AreEqual(2000, component.Entries[0].TargetTriangleCount + component.Entries[1].TargetTriangleCount);
                Assert.IsTrue(extremeBtn.ClassListContains("active-preset"));

                // Switching from Extreme back to Aggressive leaves Enabled untouched.
                click.Invoke(ui.Q<Button>("AggressiveDefaultsButton").clickable, new object?[] { null, 0 });
                for (var i = 0; i < 4; i++) yield return null;
                Assert.IsTrue(component.Entries[0].Enabled, "Switching to Aggressive must not unexpectedly disable an enabled Body.");

                // Two single-step Undos: back to Extreme, then back to pre-Extreme (Body disabled + 1000/1000).
                Undo.PerformUndo();
                for (var i = 0; i < 4; i++) yield return null;
                Assert.IsTrue(component.Entries[0].Enabled);

                Undo.PerformUndo();
                for (var i = 0; i < 4; i++) yield return null;
                Assert.AreEqual(beforeExtreme, EditorJsonUtility.ToJson(component),
                    "Single-step Undo after Extreme must revert preset options, Body enablement, and rebalanced allocations.");

                // 3. Extreme must not enable a non-FA-QEM or Fixed disabled face entry.
                component.Entries[0].Algorithm = MeshiaCascadingSimplificationAlgorithm.BlenderDecimate;
                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.IsFalse(component.Entries[0].Enabled, "Extreme must not enable non-FA-QEM face meshes.");

                component.Entries[0].Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                component.Entries[0].Fixed = true;
                AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Extreme);
                Assert.IsFalse(component.Entries[0].Enabled, "Extreme must not enable Fixed disabled face meshes.");
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(component);
                Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(bodyMesh);
                Object.DestroyImmediate(outfitMesh);
            }
        }

        private static (GameObject Root, SkinnedMeshRenderer Smr, Mesh Mesh, Transform[] Bones, HumanBodyBones[] HumanBones, int[] Starts, int[] Counts)
            BuildAnatomicalSingleBodyAvatar(string avatarName, bool includeMmdViseme = true)
        {
            var root = new GameObject(avatarName, typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var boneSpecs = new (string Name, HumanBodyBones Human)[]
            {
                ("Hips", HumanBodyBones.Hips),
                ("Spine", HumanBodyBones.Spine),
                ("Chest", HumanBodyBones.Chest),
                ("Neck", HumanBodyBones.Neck),
                ("Head", HumanBodyBones.Head),
                ("LeftUpperArm", HumanBodyBones.LeftUpperArm),
                ("LeftLowerArm", HumanBodyBones.LeftLowerArm),
                ("RightUpperArm", HumanBodyBones.RightUpperArm),
                ("RightLowerArm", HumanBodyBones.RightLowerArm),
                ("LeftUpperLeg", HumanBodyBones.LeftUpperLeg),
                ("LeftLowerLeg", HumanBodyBones.LeftLowerLeg),
                ("RightUpperLeg", HumanBodyBones.RightUpperLeg),
                ("RightLowerLeg", HumanBodyBones.RightLowerLeg),
            };
            var bones = new Transform[boneSpecs.Length];
            var humanBones = new HumanBodyBones[boneSpecs.Length];
            for (var i = 0; i < boneSpecs.Length; i++)
            {
                var b = new GameObject(boneSpecs[i].Name);
                b.transform.SetParent(i == 0 ? root.transform : bones[Math.Min(i - 1, 3)]);
                bones[i] = b.transform;
                humanBones[i] = boneSpecs[i].Human;
            }
            bones[4].SetParent(bones[3]); // Head under Neck

            // Sub[0] = Face (Head, bone 4)
            // Sub[1..10] = Torso + Arms + Legs + Skirt (non-face bones so HumanoidSkinningCoverage.IsAnatomicalBody is true)
            var patches = new (int Cols, int Rows, int BoneIndex, Vector3 Offset)[]
            {
                (8, 8, 4, new Vector3(0f, 1.50f, 0f)),    // 0: Face (Head)
                (6, 6, 0, new Vector3(0f, 0.90f, 0f)),    // 1: Hips / Skirt
                (6, 6, 1, new Vector3(0f, 1.05f, 0f)),    // 2: Spine
                (6, 6, 2, new Vector3(0f, 1.25f, 0f)),    // 3: Chest
                (5, 5, 5, new Vector3(-0.25f, 1.25f, 0f)), // 4: LeftUpperArm
                (5, 5, 6, new Vector3(-0.45f, 1.25f, 0f)), // 5: LeftLowerArm
                (5, 5, 7, new Vector3(0.25f, 1.25f, 0f)),  // 6: RightUpperArm
                (5, 5, 8, new Vector3(0.45f, 1.25f, 0f)),  // 7: RightLowerArm
                (5, 5, 9, new Vector3(-0.12f, 0.65f, 0f)), // 8: LeftUpperLeg
                (5, 5, 10, new Vector3(-0.12f, 0.30f, 0f)),// 9: LeftLowerLeg
                (5, 5, 11, new Vector3(0.12f, 0.65f, 0f)), // 10: RightUpperLeg
                (5, 5, 12, new Vector3(0.12f, 0.30f, 0f)), // 11: RightLowerLeg
            };

            var mesh = BuildMultiSubmeshGrid(patches, out var starts, out var counts);
            mesh.bindposes = Enumerable.Repeat(Matrix4x4.identity, bones.Length).ToArray();
            if (includeMmdViseme)
            {
                AddPatchBlendShape(mesh, "vrc.v_aa", starts[0], counts[0], new Vector3(0f, -0.01f, 0f));
                AddPatchBlendShape(mesh, "blink", starts[0], counts[0], new Vector3(0f, -0.008f, 0f));
            }
            else
            {
                AddPatchBlendShape(mesh, "EyeSmile", starts[0], counts[0], new Vector3(0f, -0.01f, 0f));
                AddPatchBlendShape(mesh, "MouthOpen", starts[0], counts[0], new Vector3(0f, -0.008f, 0f));
            }
            AddPatchBlendShape(mesh, "ChestSize", starts[3], counts[3], new Vector3(0f, 0f, 0.02f));
            AddPatchBlendShape(mesh, "SkirtHide", starts[1], counts[1], new Vector3(0f, -0.05f, 0f));

            var bodyGo = new GameObject("Body");
            bodyGo.transform.SetParent(root.transform);
            var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.bones = bones;

            return (root, smr, mesh, bones, humanBones, starts, counts);
        }

        [Test]
        public void SingleBodyFaceBlendShapeProtectionSkipsProtectedFaceShapesAndFiltersNonFacialShapes()
        {
            var (root, smr, mesh, _, _, starts, counts) = BuildAnatomicalSingleBodyAvatar("SingleBodyBlendShapeAvatar", includeMmdViseme: false);
            var faceMat = new Material(Shader.Find("Standard")) { name = "Face" };
            var clothMat = new Material(Shader.Find("Standard")) { name = "Cloth" };
            var mats = new Material[mesh.subMeshCount];
            mats[0] = faceMat;
            for (var i = 1; i < mats.Length; i++) mats[i] = clothMat;
            smr.sharedMaterials = mats;

            var settingsGo = new GameObject("Settings"); settingsGo.transform.SetParent(root.transform);
            var component = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            var entry = component.Entries[0];
            entry.Enabled = true;
            entry.TargetTriangleCount = 400;
            entry.Options = MeshSimplifierOptions.ExtremeAvatar;
            entry.Options.FaQem.PreserveFacialBlendShapes = true;

            AnimationClip? clip = null;
            AnimatorController? controller = null;
            GameObject? clone = null;
            try
            {
                var activeWeights = ActiveBlendShapeWeights.FromRenderer(smr, mesh);

                // 1. Bare full-body prefab (no clips/descriptor/MMD): must guard only facial shapes, not ChestSize/SkirtHide.
                var bareUnprotected = FaceBlendShapeProtection.Calculate(root, smr, mesh, entry.Options, activeWeights);
                Assert.IsFalse(bareUnprotected.IsEmpty);
                Assert.IsNotNull(bareUnprotected.Deformation);
                Assert.AreEqual(2, bareUnprotected.Deformation!.ShapeCount,
                    "Full-body bare fallback must only guard facial shapes (EyeSmile, MouthOpen), not ChestSize or SkirtHide.");

                // 2. When face material slot is locked via ProtectedVertexSelection, face shapes are 100% protected -> Empty,
                //    and ApplyResolved must clear transient PreserveFacialBlendShapes so runtime does not synthesize all-shapes fallback.
                var lockedBits = new bool[mesh.vertexCount];
                for (var i = 0; i < counts[0]; i++) lockedBits[starts[0] + i] = true;
                var faceProtected = new ProtectedVertexSelection(lockedBits);

                var bareProtected = FaceBlendShapeProtection.Calculate(root, smr, mesh, entry.Options, activeWeights, protectedVertices: faceProtected);
                Assert.IsTrue(bareProtected.IsEmpty,
                    "Facial blendshapes whose moved vertices are 100% locked by MaterialSlots must be skipped.");

                var resolvedOptions = entry.Options;
                FaQemInputs? faQemInputs = null;
                FaceBlendShapeProtection.ApplyResolved(ref resolvedOptions, ref faQemInputs, bareProtected);
                Assert.IsFalse(resolvedOptions.FaQem.PreserveFacialBlendShapes,
                    "ApplyResolved must clear transient PreserveFacialBlendShapes when no unprotected facial shapes remain.");
                Assert.IsTrue(entry.Options.FaQem.Effective.PreserveFacialBlendShapes,
                    "ApplyResolved must never mutate serialized entry options.");
                Assert.IsNull(faQemInputs?.BlendShapeDeformation);

                // 3. With FX/Animator clips animating both a facial shape (EyeSmile) and a clothing shape (SkirtHide),
                //    only the facial shape should be guarded on a combined full-body mesh.
                clip = new AnimationClip { name = "ToggleAndBlinkClip" };
                clip.SetCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.EyeSmile", AnimationCurve.Linear(0f, 0f, 1f, 100f));
                clip.SetCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.SkirtHide", AnimationCurve.Linear(0f, 0f, 1f, 100f));
                controller = new AnimatorController { name = "SingleBodyCtrl" };
                controller.AddLayer("Base");
                var state = controller.layers[0].stateMachine.AddState("Default");
                state.motion = clip;
                var animator = root.AddComponent<Animator>();
                animator.runtimeAnimatorController = controller;
                FaceBlendShapeProtection.ClearCache();

                var animatedUnprotected = FaceBlendShapeProtection.Calculate(root, smr, mesh, entry.Options, activeWeights);
                Assert.IsFalse(animatedUnprotected.IsEmpty);
                Assert.AreEqual(1, animatedUnprotected.Deformation!.ShapeCount,
                    "Animated non-facial clothing blendshape on combined Body must be excluded while animated blink stays guarded.");

                var animatedProtected = FaceBlendShapeProtection.Calculate(root, smr, mesh, entry.Options, activeWeights, protectedVertices: faceProtected);
                Assert.IsTrue(animatedProtected.IsEmpty,
                    "When animated facial shape vertices are 100% protected, calculation must return Empty.");

                // 4. End-to-end NDMF build with face MaterialSlots mask must NOT synthesize a blanket BlendShapeDeformation.
                entry.ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.MaterialSlots,
                    MaterialSlotIndices = new List<int> { 0 },
                });

                MeshSimplifierOptions? measuredOptions = null;
                FaQemInputs? measuredInputs = null;
                void OnMeasured(GameObject r, Renderer rend, Mesh src, MeshSimplificationTarget tgt,
                    MeshSimplifierOptions opts, BitArray? bones, Mesh dst, FaQemCountProfile? prof,
                    ProtectedVertexSelection? prot, FaQemInputs? inputs)
                {
                    if (r == clone && rend.name == "Body")
                    {
                        measuredOptions = opts;
                        measuredInputs = inputs;
                    }
                }

                clone = Object.Instantiate(root);
                NdmfPlugin.MeshMeasured += OnMeasured;
                try
                {
                    var buildCtx = AvatarProcessor.ProcessAvatar(clone, GenericPlatform.Instance);
                    Assert.IsTrue(buildCtx.Successful);
                }
                finally
                {
                    NdmfPlugin.MeshMeasured -= OnMeasured;
                }

                Assert.IsTrue(measuredOptions.HasValue);
                Assert.IsFalse(measuredOptions!.Value.FaQem.PreserveFacialBlendShapes,
                    "NDMF build must clear transient PreserveFacialBlendShapes when all facial blendshapes are covered by ProtectedAreas.");
                Assert.IsNull(measuredInputs?.BlendShapeDeformation,
                    "NDMF build must not attach BlendShapeDeformation when all facial blendshapes are already locked.");
            }
            finally
            {
                if (clone != null) Object.DestroyImmediate(clone);
                AvatarProcessor.CleanTemporaryAssets();
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(faceMat);
                Object.DestroyImmediate(clothMat);
                if (clip != null) Object.DestroyImmediate(clip);
                if (controller != null) Object.DestroyImmediate(controller);
            }
        }

        [Test]
        public void AnatomicalSingleBodyFaceRendererKeepsBodySkinningTolerancesExtremeCapAndBodyBudgetRole()
        {
            var (root, smr, mesh, bones, humanBones, _, _) = BuildAnatomicalSingleBodyAvatar("AnatomicalSingleBodyPresetAvatar");
            var faceMat = new Material(Shader.Find("Standard")) { name = "Face_Main" };
            var bodyMat = new Material(Shader.Find("Standard")) { name = "Body_Cloth" };
            var mats = new Material[mesh.subMeshCount];
            mats[0] = faceMat;
            for (var i = 1; i < mats.Length; i++) mats[i] = bodyMat;
            smr.sharedMaterials = mats;

            var settingsGo = new GameObject("Settings"); settingsGo.transform.SetParent(root.transform);
            var component = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            var entry = component.Entries[0];

            try
            {
                var ctx = AvatarProtectionPreset.CreateContext(component);
                AssignContextHeadBone(ctx, bones[4]);
                for (var i = 0; i < bones.Length; i++)
                    ctx.HumanoidByTransform[bones[i]] = humanBones[i];

                Assert.AreEqual(AvatarMeshRole.Face, AvatarProtectionPreset.ClassifyRenderer(ctx, smr));
                Assert.IsTrue(AvatarProtectionPreset.IsAnatomicalBodyRenderer(ctx, smr),
                    "Single-Body full-avatar mesh with torso/arm/leg skinning must be recognized as an anatomical body.");

                // Apply Aggressive via context -> must preserve tight Body skinning tolerances (1.0 / 0.15 / 0.05) and round-trip DetectActiveLevel.
                AvatarProtectionPreset.ApplyToEntry(ctx, component, entry, AvatarProtectionLevel.Aggressive);
                Assert.AreEqual(1.0f, entry.Options.SkinningProtection.Strength, 1e-5f);
                Assert.AreEqual(0.15f, entry.Options.SkinningProtection.MaxWeightDistance, 1e-5f);
                Assert.AreEqual(0.05f, entry.Options.SkinningProtection.MaxDiscardedWeight, 1e-5f);
                Assert.AreEqual(AvatarProtectionLevel.Aggressive, AvatarProtectionPreset.DetectActiveLevel(component, ctx));

                // Configure face MaterialSlots mask -> ClassifyBudgetRole must return Body (not Hair),
                // and Extreme must cap MaxSurfaceDeviation at 0.0015 (ExtremeMaskedBodyCap) instead of 0.0020.
                entry.Enabled = true;
                entry.ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.MaterialSlots,
                    MaterialSlotIndices = new List<int> { 0 },
                });

                Assert.AreEqual(AvatarMeshRole.Body, AvatarProtectionPreset.ClassifyBudgetRole(ctx, smr, entry),
                    "Face-masked anatomical single-Body renderer should receive Body budget role weight rather than Hair.");

                AvatarProtectionPreset.ApplyToEntry(ctx, component, entry, AvatarProtectionLevel.Extreme);
                Assert.AreEqual(0.0015f, entry.Options.FaQem.MaxSurfaceDeviation, 1e-6f,
                    "Masked anatomical single-Body renderer under Extreme must use ExtremeMaskedBodyCap (0.0015).");
                Assert.AreEqual(AvatarProtectionLevel.Extreme, AvatarProtectionPreset.DetectActiveLevel(component, ctx));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(faceMat);
                Object.DestroyImmediate(bodyMat);
            }
        }

        [Test]
        public void FaceBlendShapeProtectionCacheInvalidatesWhenMeshRevisionOrVertexCountChanges()
        {
            var root = new GameObject("FaceCacheRevisionAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var head = new GameObject("Head"); head.transform.SetParent(root.transform);

            // Build a small mesh with a rest-shrunk overlay blendshape so ExpansionLimits is populated.
            var mesh = BuildMultiSubmeshGrid(new[] { (4, 4, 0, Vector3.zero) }, out var startsA, out var countsA);
            mesh.bindposes = new[] { Matrix4x4.identity };
            var expandA = new Vector3[mesh.vertexCount];
            var vertsA = mesh.vertices;
            for (var i = 0; i < countsA[0]; i++)
                expandA[startsA[0] + i] = vertsA[startsA[0] + i] * 4f;
            mesh.AddBlendShapeFrame("vrc.v_aa", 100f, expandA, null, null);

            var bodyGo = new GameObject("Body"); bodyGo.transform.SetParent(root.transform);
            var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.bones = new[] { head.transform };

            var opts = MeshSimplifierOptions.ExtremeAvatar;
            opts.FaQem.PreserveFacialBlendShapes = true;
            opts.FaQem.MaxSurfaceDeviation = 0.002f;

            try
            {
                var first = FaceBlendShapeProtection.Calculate(root, smr, mesh, opts);
                Assert.IsNotNull(first.Deformation);
                Assert.IsNotNull(first.ExpansionLimits);
                Assert.AreEqual(mesh.vertexCount, first.ExpansionLimits!.Length);
                var sigBefore = FaceBlendShapeProtection.ComputeRendererDependencySignature(root, smr);

                // Rebuild the same Mesh instance with a different vertex count (simulating reimport / upstream cut change).
                var larger = BuildMultiSubmeshGrid(new[] { (7, 6, 0, Vector3.zero) }, out var startsB, out var countsB);
                try
                {
                    mesh.Clear();
                    mesh.vertices = larger.vertices;
                    mesh.uv = larger.uv;
                    mesh.boneWeights = larger.boneWeights;
                    mesh.triangles = larger.triangles;
                    mesh.bindposes = new[] { Matrix4x4.identity };
                    mesh.RecalculateNormals();
                    mesh.RecalculateBounds();
                    var expandB = new Vector3[mesh.vertexCount];
                    var vertsB = mesh.vertices;
                    for (var i = 0; i < countsB[0]; i++)
                        expandB[startsB[0] + i] = vertsB[startsB[0] + i] * 4f;
                    mesh.AddBlendShapeFrame("vrc.v_aa", 100f, expandB, null, null);
                }
                finally
                {
                    Object.DestroyImmediate(larger);
                }

                // Also verify a stale cache entry sharing (InstanceId, DirtyCount) with a different VertexCount cannot collide.
                var cacheField = typeof(FaceBlendShapeProtection).GetField("Cache",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                var cacheList = (System.Collections.IList)cacheField.GetValue(null)!;
                Assert.AreEqual(1, cacheList.Count);
                var currentRev = SourceMeshRevision.Capture(mesh);
                var staleRevCtor = typeof(SourceMeshRevision).GetConstructors(
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)[0];
                var sameIdDirtyDifferentVerts = staleRevCtor.Invoke(new object[]
                {
                    currentRev.InstanceId,
                    currentRev.DirtyCount,
                    first.ExpansionLimits!.Length,
                    currentRev.TriangleCount,
                    currentRev.SubMeshCount,
                    currentRev.BlendShapeCount,
                    currentRev.BoundsHash,
                });
                cacheList[0]!.GetType().GetField("MeshRevision",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .SetValue(cacheList[0], sameIdDirtyDifferentVerts);

                var second = FaceBlendShapeProtection.Calculate(root, smr, mesh, opts);
                Assert.IsNotNull(second.Deformation);
                Assert.IsNotNull(second.ExpansionLimits);
                Assert.AreEqual(mesh.vertexCount, second.Deformation!.VertexCount);
                Assert.AreEqual(mesh.vertexCount, second.ExpansionLimits!.Length);

                var freshLimits = PerVertexDeviationLimits.FromNormalizedLimits(
                    Enumerable.Repeat(0.001f, mesh.vertexCount).ToArray());
                Assert.DoesNotThrow(() => PerVertexDeviationLimits.CombineMin(freshLimits, second.ExpansionLimits));

                var sigAfter = FaceBlendShapeProtection.ComputeRendererDependencySignature(root, smr);
                Assert.AreNotEqual(sigBefore, sigAfter,
                    "Renderer dependency signature must reflect changed vertex/triangle counts.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void FaceBlendShapeProtectionKeepsGuardForBoundaryMaskedMovingVerticesAndDistinguishesMmdCacheKey()
        {
            // 1. Connected single grid where a mask locks EVERY moving vertex of "vrc.v_aa"
            //    but leaves adjacent static triangles unlocked (e.g. PaintedTexture / BlendShape mask):
            //    must keep the shape guarded so unlocked neighbor collapses cannot flip shared animated triangles.
            var root = new GameObject("BoundaryMaskFaceAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var head = new GameObject("Head"); head.transform.SetParent(root.transform);
            var grid = BuildMultiSubmeshGrid(new[] { (6, 6, 0, Vector3.zero) }, out _, out _);
            grid.bindposes = new[] { Matrix4x4.identity };
            var deltas = new Vector3[grid.vertexCount];
            var lockedBits = new bool[grid.vertexCount];
            // Move & lock only the inner 2x2 vertices; their 1-ring border triangles still have unlocked vertices.
            for (var r = 2; r <= 3; r++)
            {
                for (var c = 2; c <= 3; c++)
                {
                    var idx = r * 7 + c;
                    deltas[idx] = new Vector3(0f, -0.02f, 0.01f);
                    lockedBits[idx] = true;
                }
            }
            grid.AddBlendShapeFrame("vrc.v_aa", 100f, deltas, null, null);
            var faceGo = new GameObject("Body"); faceGo.transform.SetParent(root.transform);
            var faceSmr = faceGo.AddComponent<SkinnedMeshRenderer>();
            faceSmr.sharedMesh = grid;
            faceSmr.bones = new[] { head.transform };

            // 2. Combined full-body mesh with an Animator clip animating an MMD-only shape name ("星目")
            //    located on non-face bones: toggling mmdWorldCompatibility must not collide in the cache.
            var (mmdRoot, mmdSmr, mmdMesh, _, _, mmdStarts, mmdCounts) =
                BuildAnatomicalSingleBodyAvatar("MmdCacheKeyAvatar", includeMmdViseme: false);
            AddPatchBlendShape(mmdMesh, "星目", mmdStarts[1], mmdCounts[1], new Vector3(0f, -0.01f, 0f));
            var mmdToggle = mmdRoot.AddComponent<TraceAndOptimize>();
            mmdToggle.mmdWorldCompatibility = true;
            var clip = new AnimationClip { name = "StarEyeClip" };
            clip.SetCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.星目", AnimationCurve.Linear(0f, 0f, 1f, 100f));
            var controller = new AnimatorController { name = "MmdCacheKeyCtrl" };
            controller.AddLayer("Base");
            var state = controller.layers[0].stateMachine.AddState("Star");
            state.motion = clip;
            var animator = mmdRoot.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;

            var opts = MeshSimplifierOptions.ExtremeAvatar;
            opts.FaQem.PreserveFacialBlendShapes = true;
            try
            {
                var boundaryProtected = new ProtectedVertexSelection(lockedBits);
                var boundaryResult = FaceBlendShapeProtection.Calculate(root, faceSmr, grid, opts, protectedVertices: boundaryProtected);
                Assert.IsFalse(boundaryResult.IsEmpty,
                    "Locking moving vertices without locking their incident triangles must keep blendshape flip guards active.");
                Assert.AreEqual(1, boundaryResult.Deformation!.ShapeCount);

                // Locking the full 1-ring of triangles around the moving vertices makes the shape truly immune.
                var fullStarLocked = new bool[grid.vertexCount];
                for (var r = 1; r <= 4; r++)
                    for (var c = 1; c <= 4; c++)
                        fullStarLocked[r * 7 + c] = true;
                var fullStarResult = FaceBlendShapeProtection.Calculate(
                    root, faceSmr, grid, opts, protectedVertices: new ProtectedVertexSelection(fullStarLocked));
                Assert.IsTrue(fullStarResult.IsEmpty,
                    "Once every triangle incident to every moving vertex is locked, the shape can be skipped safely.");

                // MMD cache key test (no ClearCache() between calls!).
                var withMmd = FaceBlendShapeProtection.Calculate(mmdRoot, mmdSmr, mmdMesh, opts);
                Assert.IsFalse(withMmd.IsEmpty, "With MMD enabled, animated MMD shape '星目' must be kept.");
                mmdToggle.mmdWorldCompatibility = false;
                var withoutMmd = FaceBlendShapeProtection.Calculate(mmdRoot, mmdSmr, mmdMesh, opts);
                Assert.IsTrue(withoutMmd.IsEmpty,
                    "Disabling mmdWorldCompatibility must not hit a stale cache entry keyed without MMD membership.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(grid);
                Object.DestroyImmediate(mmdRoot);
                Object.DestroyImmediate(mmdMesh);
                Object.DestroyImmediate(clip);
                Object.DestroyImmediate(controller);
            }
        }

        [Test]
        public void FaceBlendShapeProtectionFailsClosedOnOpaqueBonesFiltersSubstringTrapsHandlesPermutedProxyBonesAndInPlaceEdits()
        {
            var opts = MeshSimplifierOptions.ExtremeAvatar;
            opts.FaQem.PreserveFacialBlendShapes = true;

            // 1. Generic face-only rig with opaque bone names ("Bone.001", "Joint_03") and nonstandard shape ("Fcl_ALL_A"):
            //    must fail closed and retain both bare and clip-animated facial deformation protection.
            var genericRoot = new GameObject("OpaqueBoneFaceAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var b0 = new GameObject("Bone.001"); b0.transform.SetParent(genericRoot.transform);
            var b1 = new GameObject("Joint_03"); b1.transform.SetParent(b0.transform);
            var genericMesh = BuildMultiSubmeshGrid(new[] { (6, 6, 1, Vector3.zero) }, out var gStarts, out var gCounts);
            genericMesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
            AddPatchBlendShape(genericMesh, "Fcl_ALL_A", gStarts[0], gCounts[0], new Vector3(0f, -0.01f, 0f));
            var genericGo = new GameObject("Body"); genericGo.transform.SetParent(genericRoot.transform);
            var genericSmr = genericGo.AddComponent<SkinnedMeshRenderer>();
            genericSmr.sharedMesh = genericMesh;
            genericSmr.bones = new[] { b0.transform, b1.transform };
            var genericClip = new AnimationClip { name = "GenericExprClip" };
            genericClip.SetCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.Fcl_ALL_A", AnimationCurve.Linear(0f, 0f, 1f, 100f));
            var genericCtrl = new AnimatorController { name = "GenericExprCtrl" };
            genericCtrl.AddLayer("Base");
            genericCtrl.layers[0].stateMachine.AddState("Expr").motion = genericClip;

            // 2. Substring traps ("SkirtFlip", "HairClip", "SlipDress") vs true word token ("LipPucker") on full-body mesh.
            var (bodyRoot, bodySmr, bodyMesh, bodyBones, _, bodyStarts, bodyCounts) =
                BuildAnatomicalSingleBodyAvatar("SubstringTrapAvatar", includeMmdViseme: false);
            // Clear and build exact shapes: SkirtFlip, HairClip, SlipDress (on Hips/Sub[1]) + LipPucker (on Head/Sub[0]).
            bodyMesh.ClearBlendShapes();
            AddPatchBlendShape(bodyMesh, "SkirtFlip", bodyStarts[1], bodyCounts[1], new Vector3(0f, 0.02f, 0f));
            AddPatchBlendShape(bodyMesh, "HairClip", bodyStarts[1], bodyCounts[1], new Vector3(0f, -0.02f, 0f));
            AddPatchBlendShape(bodyMesh, "SlipDress", bodyStarts[1], bodyCounts[1], new Vector3(0f, -0.03f, 0f));
            AddPatchBlendShape(bodyMesh, "LipPucker", bodyStarts[0], bodyCounts[0], new Vector3(0f, 0f, 0.01f));

            // 3. Permuted proxy bone array: original has [Head, Hips, Chest], proxy has [Hips, Head, Chest].
            //    Include a large Chest-weighted submesh (index 2, unchanged in both arrays) so BOTH
            //    layouts exceed the 50% confirmed non-face threshold and trigger mixed-mesh filtering:
            //    - Using original bones: Sub[0] (index 1) is misclassified as Hips -> CustomHeadExpr rejected!
            //    - Using proxy bones: Sub[0] (index 1) resolves to Head -> CustomHeadExpr retained!
            var proxyGo = new GameObject("Body_Proxy"); proxyGo.transform.SetParent(bodyRoot.transform);
            var proxySmr = proxyGo.AddComponent<SkinnedMeshRenderer>();
            var origBonesForPerm = new[] { bodyBones[4], bodyBones[0], bodyBones[2] }; // [Head, Hips, Chest]
            var proxyBonesForPerm = new[] { bodyBones[0], bodyBones[4], bodyBones[2] }; // [Hips, Head, Chest]
            var origPermGo = new GameObject("PermBody"); origPermGo.transform.SetParent(bodyRoot.transform);
            var origPermSmr = origPermGo.AddComponent<SkinnedMeshRenderer>();
            origPermSmr.bones = origBonesForPerm;
            proxySmr.bones = proxyBonesForPerm;
            // Sub[0] (36 verts) -> bone 1 (Head in proxy, Hips in orig), Sub[1] (36 verts) -> bone 0, Sub[2] (169 verts) -> bone 2 (Chest).
            var proxyMesh = BuildMultiSubmeshGrid(new[]
            {
                (5, 5, 1, new Vector3(0f, 1.5f, 0f)),
                (5, 5, 0, new Vector3(0f, 0.9f, 0f)),
                (12, 12, 2, new Vector3(0f, 1.2f, 0f)),
            }, out var pStarts, out var pCounts);
            proxyMesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity, Matrix4x4.identity };
            AddPatchBlendShape(proxyMesh, "CustomHeadExpr", pStarts[0], pCounts[0], new Vector3(0f, -0.01f, 0f));
            origPermSmr.sharedMesh = proxyMesh;
            proxySmr.sharedMesh = proxyMesh;

            // 4. Same-size in-place triangle connectivity mutation without incrementing dirty count or ClearCache.
            var mutRoot = new GameObject("InPlaceConnectivityAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var mutHead = new GameObject("Head"); mutHead.transform.SetParent(mutRoot.transform);
            var mutMesh = BuildMultiSubmeshGrid(new[]
            {
                (3, 3, 0, Vector3.zero),
                (3, 3, 0, new Vector3(0.4f, 0f, 0f)),
            }, out var mutStarts, out var mutCounts);
            mutMesh.bindposes = new[] { Matrix4x4.identity };
            AddPatchBlendShape(mutMesh, "vrc.v_aa", mutStarts[0], mutCounts[0], new Vector3(0f, -0.01f, 0f));
            var mutGo = new GameObject("Body"); mutGo.transform.SetParent(mutRoot.transform);
            var mutSmr = mutGo.AddComponent<SkinnedMeshRenderer>();
            mutSmr.sharedMesh = mutMesh;
            mutSmr.bones = new[] { mutHead.transform };

            // 5. FaceSubmeshDetector: descriptor index collision [0, 33] vs [1, 2] + clothing substring trap ("SkirtFlip").
            var detRoot = new GameObject("DetectorRegressionAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var detHead = new GameObject("Head"); detHead.transform.SetParent(detRoot.transform);
            var detHips = new GameObject("Hips"); detHips.transform.SetParent(detRoot.transform);
            var detFaceMat = new Material(Shader.Find("Standard")) { name = "FaceMat" };
            var detSkirtMat = new Material(Shader.Find("Standard")) { name = "SkirtMat" };
            var detCoatMat = new Material(Shader.Find("Standard")) { name = "CoatMat" };
            var detMesh = BuildMultiSubmeshGrid(new[]
            {
                (10, 10, 0, new Vector3(0f, 1.5f, 0f)), // Sub[0]: Face (Head, 200 tris)
                (12, 10, 1, new Vector3(0f, 0.7f, 0f)), // Sub[1]: Skirt (Hips, 240 tris)
                (12, 10, 1, new Vector3(0f, 1.0f, 0f)), // Sub[2]: Coat (Hips, 240 tris)
            }, out var dStarts, out var dCounts);
            detMesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
            for (var si = 0; si < 34; si++)
            {
                var targetSub = (si == 0 || si == 33) ? 1 : (si == 1 || si == 2) ? 2 : 0;
                AddPatchBlendShape(detMesh, $"Shape_{si:D2}", dStarts[targetSub], dCounts[targetSub], new Vector3(0f, 0.01f, 0f));
            }
            AddPatchBlendShape(detMesh, "SkirtFlip", dStarts[1], dCounts[1], new Vector3(0f, 0.02f, 0f));
            var detGo = new GameObject("Body"); detGo.transform.SetParent(detRoot.transform);
            var detSmr = detGo.AddComponent<SkinnedMeshRenderer>();
            detSmr.sharedMesh = detMesh;
            detSmr.bones = new[] { detHead.transform, detHips.transform };
            detSmr.sharedMaterials = new[] { detFaceMat, detSkirtMat, detCoatMat };
            var detDesc = detRoot.AddComponent<VRCAvatarDescriptor>();
            detDesc.VisemeSkinnedMesh = detSmr;
            detDesc.VisemeBlendShapes = Array.Empty<string>();

            try
            {
                // Assert 1: Opaque generic rig retains facial protection in bare AND clip-animated modes.
                var genericBare = FaceBlendShapeProtection.Calculate(genericRoot, genericSmr, genericMesh, opts);
                Assert.IsFalse(genericBare.IsEmpty, "Bare generic face rig with opaque bone names must retain facial protection.");
                Assert.AreEqual(1, genericBare.Deformation!.ShapeCount);

                var genericAnim = genericRoot.AddComponent<Animator>();
                genericAnim.runtimeAnimatorController = genericCtrl;
                FaceBlendShapeProtection.ClearCache();
                var genericAnimated = FaceBlendShapeProtection.Calculate(genericRoot, genericSmr, genericMesh, opts);
                Assert.IsFalse(genericAnimated.IsEmpty, "Animated generic face rig with opaque bone names must retain facial protection.");
                Assert.AreEqual(1, genericAnimated.Deformation!.ShapeCount);

                // Assert 2: "lip" must not false-match SkirtFlip/HairClip/SlipDress, while LipPucker is kept.
                var trapResult = FaceBlendShapeProtection.Calculate(bodyRoot, bodySmr, bodyMesh, opts);
                Assert.IsFalse(trapResult.IsEmpty);
                Assert.AreEqual(1, trapResult.Deformation!.ShapeCount,
                    "Only LipPucker should be kept; SkirtFlip, HairClip, and SlipDress must not match facial token 'lip'.");

                // Assert 3: Negative control proves wrong bone layout rejects CustomHeadExpr, while
                // passing boneSourceRenderer: proxySmr resolves Head on proxy index 1 without clearing cache.
                var wrongLayout = FaceBlendShapeProtection.Calculate(bodyRoot, origPermSmr, proxyMesh, opts);
                Assert.IsTrue(wrongLayout.IsEmpty,
                    "Negative control: original bone layout must misclassify proxy bone 1 as Hips and reject CustomHeadExpr.");
                var permResult = FaceBlendShapeProtection.Calculate(
                    bodyRoot, origPermSmr, proxyMesh, opts, boneSourceRenderer: proxySmr);
                Assert.IsFalse(permResult.IsEmpty,
                    "Permuted proxy bone array must classify proxy Head-weighted shape as facial.");
                Assert.AreEqual(1, permResult.Deformation!.ShapeCount);

                // Assert 4: Same-size in-place triangle connectivity rewrite invalidates cache strictly via
                // ContentFingerprint even when MeshRevision is forced equal to the post-mutation revision.
                FaceBlendShapeProtection.ClearCache();
                var mutLocked = new bool[mutMesh.vertexCount];
                for (var i = 0; i < mutCounts[0]; i++) mutLocked[mutStarts[0] + i] = true; // Sub[0] fully locked, Sub[1] unlocked
                var mutProtection = new ProtectedVertexSelection(mutLocked);

                var beforeMut = FaceBlendShapeProtection.Calculate(mutRoot, mutSmr, mutMesh, opts, protectedVertices: mutProtection);
                Assert.IsTrue(beforeMut.IsEmpty, "Disjoint fully locked Sub[0] should initially return Empty.");

                // Rewrite one triangle in Sub[1] in place to reference a moving vertex in Sub[0] (same vertex/tri/submesh/bounds counts).
                var sub1Tris = mutMesh.GetTriangles(1);
                sub1Tris[0] = mutStarts[0];
                mutMesh.SetTriangles(sub1Tris, 1, calculateBounds: false);

                // Force the cached entry's MeshRevision to match the post-mutation revision while retaining
                // its pre-mutation ContentFingerprint, proving ContentFingerprint alone drives invalidation.
                var cacheField = typeof(FaceBlendShapeProtection).GetField("Cache",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                var cacheList = (System.Collections.IList)cacheField.GetValue(null)!;
                Assert.AreEqual(1, cacheList.Count);
                cacheList[0]!.GetType().GetField("MeshRevision",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .SetValue(cacheList[0], SourceMeshRevision.Capture(mutMesh));

                var afterMut = FaceBlendShapeProtection.Calculate(mutRoot, mutSmr, mutMesh, opts, protectedVertices: mutProtection);
                Assert.IsFalse(afterMut.IsEmpty,
                    "In-place triangle connectivity mutation connecting an unlocked triangle to a locked moving vertex must invalidate cache via ContentFingerprint.");

                // Assert 5: FaceSubmeshDetector excludes clothing substring trap "SkirtFlip" AND separates
                // colliding polynomial-hash descriptor index sets [0, 33] vs [1, 2] without ClearCache().
                var detCtx = new AvatarProtectionPreset.PresetContext(detRoot);
                AssignContextHeadBone(detCtx, detHead.transform);

                var noDescAnalysis = FaceSubmeshDetector.Analyze(detCtx, detSmr);
                Assert.IsTrue(noDescAnalysis.IsMixedMesh);
                CollectionAssert.AreEqual(new[] { 0 }, noDescAnalysis.FaceSubmeshIndices,
                    "SkirtFlip must not trigger FaceSubmeshDetector's facial shape veto via 'lip'.");
                CollectionAssert.AreEqual(new[] { 1, 2 }, noDescAnalysis.NonFaceSubmeshIndices);

                detDesc.VisemeBlendShapes = new[] { "Shape_00", "Shape_33" }; // indices [0, 33]
                var desc033 = FaceSubmeshDetector.Analyze(detCtx, detSmr);
                Assert.IsTrue(desc033.IsMixedMesh);
                CollectionAssert.AreEqual(new[] { 0, 1 }, desc033.FaceSubmeshIndices,
                    "Descriptor indices [0, 33] must protect Sub[1].");
                CollectionAssert.AreEqual(new[] { 2 }, desc033.NonFaceSubmeshIndices);

                detDesc.VisemeBlendShapes = new[] { "Shape_01", "Shape_02" }; // indices [1, 2] (0*31+33 == 1*31+2)
                var desc12 = FaceSubmeshDetector.Analyze(detCtx, detSmr);
                Assert.IsTrue(desc12.IsMixedMesh);
                CollectionAssert.AreEqual(new[] { 0, 2 }, desc12.FaceSubmeshIndices,
                    "Descriptor indices [1, 2] must invalidate [0, 33] cache entry and protect Sub[2].");
                CollectionAssert.AreEqual(new[] { 1 }, desc12.NonFaceSubmeshIndices);

                // Assert 6: In-place blendshape delta mutation on a generated mesh invalidates FaceSubmeshDetector
                // strictly via ContentFingerprint even when MeshRevision is forced equal to the post-mutation revision.
                detMesh.ClearBlendShapes();
                for (var si = 0; si < 34; si++)
                {
                    // Now Shape_01 moves Sub[1] as well while Shape_02 still moves Sub[2]; counts and names stay identical.
                    var targetSub = (si == 0 || si == 1 || si == 33) ? 1 : si == 2 ? 2 : 0;
                    AddPatchBlendShape(detMesh, $"Shape_{si:D2}", dStarts[targetSub], dCounts[targetSub], new Vector3(0f, 0.01f, 0f));
                }
                AddPatchBlendShape(detMesh, "SkirtFlip", dStarts[1], dCounts[1], new Vector3(0f, 0.02f, 0f));

                var detCacheField = typeof(FaceSubmeshDetector).GetField("Cache",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                var detCacheList = (System.Collections.IList)detCacheField.GetValue(null)!;
                Assert.Greater(detCacheList.Count, 0,
                    "The detector cache must retain its pre-mutation analysis before rewriting MeshRevision.");
                var postMutDetRev = SourceMeshRevision.Capture(detMesh);
                for (var ci = 0; ci < detCacheList.Count; ci++)
                {
                    detCacheList[ci]!.GetType().GetField("MeshRevision",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                        .SetValue(detCacheList[ci], postMutDetRev);
                }

                var afterDetMut = FaceSubmeshDetector.Analyze(detCtx, detSmr);
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, afterDetMut.FaceSubmeshIndices,
                    "In-place blendshape delta rewrite on a generated mesh must invalidate FaceSubmeshDetector via ContentFingerprint.");

                // Assert 7: Single-submesh generated face mesh uses fast path (no cache churn / no full blendshape
                // fingerprinting) and immediately reflects triangle count and blendshape rewrites.
                var singleRoot = new GameObject("SingleSubmeshFaceFastPath", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
                var singleHead = new GameObject("Head"); singleHead.transform.SetParent(singleRoot.transform);
                var singleMesh = BuildMultiSubmeshGrid(new[]
                {
                    (6, 6, 0, new Vector3(0f, 1.5f, 0f)), // 72 tris
                }, out var sStarts, out var sCounts);
                singleMesh.bindposes = new[] { Matrix4x4.identity };
                AddPatchBlendShape(singleMesh, "Blink", sStarts[0], sCounts[0], new Vector3(0f, -0.01f, 0f));
                var singleGo = new GameObject("Body"); singleGo.transform.SetParent(singleRoot.transform);
                var singleSmr = singleGo.AddComponent<SkinnedMeshRenderer>();
                singleSmr.sharedMesh = singleMesh;
                singleSmr.bones = new[] { singleHead.transform };
                var singleDesc = singleRoot.AddComponent<VRCAvatarDescriptor>();
                singleDesc.VisemeSkinnedMesh = singleSmr;
                try
                {
                    var singleCtx = new AvatarProtectionPreset.PresetContext(singleRoot);
                    AssignContextHeadBone(singleCtx, singleHead.transform);
                    var cacheCountBefore = detCacheList.Count;
                    var singleBefore = FaceSubmeshDetector.Analyze(singleCtx, singleSmr);
                    Assert.IsTrue(singleBefore.IsFaceRenderer);
                    Assert.IsFalse(singleBefore.IsMixedMesh);
                    CollectionAssert.AreEqual(new[] { 0 }, singleBefore.FaceSubmeshIndices);
                    Assert.AreEqual(72, singleBefore.FaceTriangleCount);
                    Assert.AreEqual(cacheCountBefore, detCacheList.Count,
                        "Single-submesh face fast path must not allocate cache entries or run full content fingerprinting.");

                    singleMesh.ClearBlendShapes();
                    AddPatchBlendShape(singleMesh, "Blink", sStarts[0], sCounts[0], new Vector3(0f, -0.02f, 0f));
                    singleMesh.SetTriangles(singleMesh.GetTriangles(0).Take(30 * 3).ToArray(), 0);
                    var singleAfter = FaceSubmeshDetector.Analyze(singleCtx, singleSmr);
                    Assert.IsTrue(singleAfter.IsFaceRenderer);
                    Assert.IsFalse(singleAfter.IsMixedMesh);
                    Assert.AreEqual(30, singleAfter.FaceTriangleCount);
                }
                finally
                {
                    Object.DestroyImmediate(singleRoot);
                    Object.DestroyImmediate(singleMesh);
                }
            }
            finally
            {
                Object.DestroyImmediate(genericRoot);
                Object.DestroyImmediate(genericMesh);
                Object.DestroyImmediate(genericClip);
                Object.DestroyImmediate(genericCtrl);
                Object.DestroyImmediate(bodyRoot);
                Object.DestroyImmediate(bodyMesh);
                Object.DestroyImmediate(proxyMesh);
                Object.DestroyImmediate(mutRoot);
                Object.DestroyImmediate(mutMesh);
                Object.DestroyImmediate(detRoot);
                Object.DestroyImmediate(detMesh);
                Object.DestroyImmediate(detFaceMat);
                Object.DestroyImmediate(detSkirtMat);
                Object.DestroyImmediate(detCoatMat);
            }
        }

        [Test]
        public void ApplyFaceMaterialSlotProtectionReEnablesOrMergesWithoutDuplicates()
        {
            var faceSlots = new[] { 1, 4, 5, 6, 10 };
            var go = new GameObject("DummyRenderer");
            var dummyRenderer = go.AddComponent<MeshRenderer>();
            try
            {
                // 1. Disabled face-only MaterialSlots mask is re-enabled in place (no duplicate).
                var disabledFaceEntry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(dummyRenderer)
                {
                    ProtectedAreas = new List<DecimationMask>
                    {
                        new()
                        {
                            Enabled = false,
                            Kind = DecimationMaskKind.MaterialSlots,
                            MaterialSlotIndices = new List<int> { 1, 4, 5, 6, 10 },
                        },
                    },
                };
                Assert.IsTrue(FaceSubmeshDetector.ApplyFaceMaterialSlotProtection(disabledFaceEntry, faceSlots));
                Assert.AreEqual(1, disabledFaceEntry.ProtectedAreas.Count);
                Assert.IsTrue(disabledFaceEntry.ProtectedAreas[0].Enabled);
                CollectionAssert.AreEqual(faceSlots, disabledFaceEntry.ProtectedAreas[0].MaterialSlotIndices);

                // 2. Enabled partial MaterialSlots mask merges missing slots in place (sorted, deduped).
                var partialEnabledEntry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(dummyRenderer)
                {
                    ProtectedAreas = new List<DecimationMask>
                    {
                        new()
                        {
                            Enabled = true,
                            Kind = DecimationMaskKind.MaterialSlots,
                            MaterialSlotIndices = new List<int> { 7, 4, 5, 6, 10 },
                        },
                    },
                };
                Assert.IsTrue(FaceSubmeshDetector.ApplyFaceMaterialSlotProtection(partialEnabledEntry, faceSlots));
                Assert.AreEqual(1, partialEnabledEntry.ProtectedAreas.Count);
                CollectionAssert.AreEqual(new[] { 1, 4, 5, 6, 7, 10 }, partialEnabledEntry.ProtectedAreas[0].MaterialSlotIndices);

                // 3. Enabled non-face mask (Hair) + disabled face-only mask re-enables the face mask without polluting Hair.
                var separateHairAndDisabledFace = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(dummyRenderer)
                {
                    ProtectedAreas = new List<DecimationMask>
                    {
                        new()
                        {
                            Enabled = true,
                            Kind = DecimationMaskKind.MaterialSlots,
                            MaterialSlotIndices = new List<int> { 7 },
                        },
                        new()
                        {
                            Enabled = false,
                            Kind = DecimationMaskKind.MaterialSlots,
                            MaterialSlotIndices = new List<int> { 1, 4, 5, 6, 10 },
                        },
                    },
                };
                Assert.IsTrue(FaceSubmeshDetector.ApplyFaceMaterialSlotProtection(separateHairAndDisabledFace, faceSlots));
                Assert.AreEqual(2, separateHairAndDisabledFace.ProtectedAreas.Count);
                CollectionAssert.AreEqual(new[] { 7 }, separateHairAndDisabledFace.ProtectedAreas[0].MaterialSlotIndices);
                Assert.IsTrue(separateHairAndDisabledFace.ProtectedAreas[1].Enabled);
                CollectionAssert.AreEqual(faceSlots, separateHairAndDisabledFace.ProtectedAreas[1].MaterialSlotIndices);

                // 4. Enabled partial face mask + disabled overlapping face mask merges into the enabled one (no redundant enabled mask).
                var partialPlusDisabled = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(dummyRenderer)
                {
                    ProtectedAreas = new List<DecimationMask>
                    {
                        new()
                        {
                            Enabled = true,
                            Kind = DecimationMaskKind.MaterialSlots,
                            MaterialSlotIndices = new List<int> { 1, 4, 5, 6 },
                        },
                        new()
                        {
                            Enabled = false,
                            Kind = DecimationMaskKind.MaterialSlots,
                            MaterialSlotIndices = new List<int> { 1, 4, 5, 6, 10 },
                        },
                    },
                };
                Assert.IsTrue(FaceSubmeshDetector.ApplyFaceMaterialSlotProtection(partialPlusDisabled, faceSlots));
                Assert.AreEqual(2, partialPlusDisabled.ProtectedAreas.Count);
                CollectionAssert.AreEqual(faceSlots, partialPlusDisabled.ProtectedAreas[0].MaterialSlotIndices);
                Assert.IsFalse(partialPlusDisabled.ProtectedAreas[1].Enabled);

                // 5. Disabled mask containing non-face/clothing slots is NOT re-enabled; a clean face-only mask is appended instead.
                var disabledClothEntry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(dummyRenderer)
                {
                    ProtectedAreas = new List<DecimationMask>
                    {
                        new()
                        {
                            Enabled = false,
                            Kind = DecimationMaskKind.MaterialSlots,
                            MaterialSlotIndices = new List<int> { 0, 1, 2, 4, 5, 6, 10 },
                        },
                    },
                };
                Assert.IsTrue(FaceSubmeshDetector.ApplyFaceMaterialSlotProtection(disabledClothEntry, faceSlots));
                Assert.AreEqual(2, disabledClothEntry.ProtectedAreas.Count);
                Assert.IsFalse(disabledClothEntry.ProtectedAreas[0].Enabled,
                    "Disabled mask with non-face clothing slots (0, 2) must not be silently re-enabled.");
                Assert.IsTrue(disabledClothEntry.ProtectedAreas[1].Enabled);
                CollectionAssert.AreEqual(faceSlots, disabledClothEntry.ProtectedAreas[1].MaterialSlotIndices);

                // 6. Empty disabled MaterialSlots mask is reused and populated.
                var emptyDisabledEntry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(dummyRenderer)
                {
                    ProtectedAreas = new List<DecimationMask>
                    {
                        new()
                        {
                            Enabled = false,
                            Kind = DecimationMaskKind.MaterialSlots,
                            MaterialSlotIndices = new List<int>(),
                        },
                    },
                };
                Assert.IsTrue(FaceSubmeshDetector.ApplyFaceMaterialSlotProtection(emptyDisabledEntry, faceSlots));
                Assert.AreEqual(1, emptyDisabledEntry.ProtectedAreas.Count);
                Assert.IsTrue(emptyDisabledEntry.ProtectedAreas[0].Enabled);
                CollectionAssert.AreEqual(faceSlots, emptyDisabledEntry.ProtectedAreas[0].MaterialSlotIndices);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
#endif
