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
                Assert.IsTrue(entry.Options.FaQem.Effective.PreserveFacialBlendShapes);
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

                // Existing non-covering mask (e.g. disabled mask) must never be clobbered AND must fail closed (not auto-enable).
                entry.ProtectedAreas[0].Enabled = false;
                entry.Enabled = true;
                var configuredExposed = AvatarProtectionPreset.ApplyInitialFaceConfiguration(ctx, component, entry);
                Assert.IsFalse(configuredExposed, "Mixed Body with exposed face slots must not report auto-configured.");
                Assert.IsFalse(entry.Enabled, "Mixed Body with exposed face slots must fail closed to disabled.");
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
                        $"Preset {level} must enable PreserveFacialBlendShapes on face meshes with blendshapes.");
                    Assert.IsFalse(component.Entries[1].Options.FaQem.Effective.PreserveFacialBlendShapes,
                        $"Preset {level} must not enable PreserveFacialBlendShapes on non-face meshes.");
                    Assert.AreEqual(level, AvatarProtectionPreset.DetectActiveLevel(component),
                        $"DetectActiveLevel must round-trip {level} with PreserveFacialBlendShapes enabled.");
                }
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

                // Click Protect Face Slots -> adds MaterialSlots mask and hides both prompts, with Undo.
                var protectBtn = row.Q<Button>("ProtectFaceSlotsButton");
                typeof(Clickable).GetMethod("SimulateSingleClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(protectBtn.clickable, new object?[] { null, 0 });
                for (var i = 0; i < 4; i++) yield return null;

                Assert.AreEqual(1, component.Entries[0].ProtectedAreas.Count);
                Assert.AreEqual(DecimationMaskKind.MaterialSlots, component.Entries[0].ProtectedAreas[0].Kind);
                CollectionAssert.AreEqual(new[] { 0 }, component.Entries[0].ProtectedAreas[0].MaterialSlotIndices);
                Assert.AreEqual(DisplayStyle.None, protectRow.style.display.value);
                Assert.AreEqual(DisplayStyle.None, expHelp.style.display.value);

                Undo.PerformUndo();
                for (var i = 0; i < 4; i++) yield return null;
                Assert.AreEqual(0, component.Entries[0].ProtectedAreas.Count);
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
    }
}
#endif
