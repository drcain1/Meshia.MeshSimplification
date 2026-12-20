#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MeshiaKai.MeshSimplification.Editor.Localization;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using MeshiaKai.MeshSimplification.Ndmf.Editor.Preview;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf.preview;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public class MeshiaNdmfAndEditorRegressionTests
    {
        [Test]
        public void EditorOnlyRenderers_AreExcludedFromPreviewTargetGroups()
        {
            var avatar = new GameObject("EditorOnly preview fixture", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            try
            {
                var visibleCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                visibleCube.transform.SetParent(avatar.transform, false);
                var visibleRenderer = visibleCube.GetComponent<MeshRenderer>();

                var editorOnlyCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                editorOnlyCube.tag = "EditorOnly";
                editorOnlyCube.transform.SetParent(avatar.transform, false);
                var editorOnlyRenderer = editorOnlyCube.GetComponent<MeshRenderer>();

                var editorOnlyParent = new GameObject("EditorOnlyGroup") { tag = "EditorOnly" };
                editorOnlyParent.transform.SetParent(avatar.transform, false);
                var nestedCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                nestedCube.transform.SetParent(editorOnlyParent.transform, false);
                var nestedRenderer = nestedCube.GetComponent<MeshRenderer>();

                Assert.IsFalse(RendererUtility.IsEditorOnlyInHierarchy(visibleCube));
                Assert.IsTrue(RendererUtility.IsEditorOnlyInHierarchy(editorOnlyCube));
                Assert.IsTrue(RendererUtility.IsEditorOnlyInHierarchy(nestedCube));

                var standaloneVisible = visibleCube.AddComponent<MeshiaMeshSimplifier>();
                standaloneVisible.target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 6 };
                var standaloneEditorOnly = editorOnlyCube.AddComponent<MeshiaMeshSimplifier>();
                standaloneEditorOnly.target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 6 };
                var standaloneNested = nestedCube.AddComponent<MeshiaMeshSimplifier>();
                standaloneNested.target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 6 };

                var context = new ComputeContext("EditorOnly test");
                var standaloneGroups = new MeshiaMeshSimplifierPreview().GetTargetGroups(context);
                var standaloneRenderers = standaloneGroups.SelectMany(g => g.Renderers).ToArray();
                CollectionAssert.Contains(standaloneRenderers, visibleRenderer);
                CollectionAssert.DoesNotContain(standaloneRenderers, editorOnlyRenderer);
                CollectionAssert.DoesNotContain(standaloneRenderers, nestedRenderer);

                var settings = new GameObject("CascadingSettings");
                settings.transform.SetParent(avatar.transform, false);
                var cascading = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                cascading.RefreshEntries();
                var cascadingGroups = new MeshiaCascadingAvatarMeshSimplifierPreview().GetTargetGroups(context);
                var cascadingRenderers = cascadingGroups.SelectMany(g => g.Renderers).ToArray();
                CollectionAssert.Contains(cascadingRenderers, visibleRenderer);
                CollectionAssert.DoesNotContain(cascadingRenderers, editorOnlyRenderer);
                CollectionAssert.DoesNotContain(cascadingRenderers, nestedRenderer);
            }
            finally
            {
                Object.DestroyImmediate(avatar);
            }
        }

        [Test]
        public void CutOverlapProtection_WorldPositions_AppliesBlendShapesWithoutBindposes()
        {
            var go = new GameObject("BlendshapeOnlySMR");
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.forward };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.AddBlendShapeFrame("Lift", 100f,
                    new[] { new Vector3(0f, 1.5f, 0f), Vector3.zero, Vector3.zero }, null, null);
                var smr = go.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = mesh;
                smr.SetBlendShapeWeight(0, 100f);

                var positions = CutOverlapProtection.WorldPositions(smr, mesh);
                Assert.That(positions[0].y, Is.EqualTo(1.5f).Within(1e-4f));
                Assert.That(positions[1].x, Is.EqualTo(1f).Within(1e-4f));
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ResolveCascadingEntryOptions_MapsModularAvatarClothingRigBones()
        {
            var root = new GameObject("MA clothing avatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            Avatar? avatar = null;
            var mesh = new Mesh();
            try
            {
                var skeleton = new List<Transform> { root.transform };
                Transform Bone(string name, Transform parent, Vector3 position)
                {
                    var t = new GameObject(name).transform;
                    t.SetParent(parent, false);
                    t.localPosition = position;
                    skeleton.Add(t);
                    return t;
                }
                var armature = Bone("Armature", root.transform, Vector3.zero);
                var hips = Bone("Hips", armature, new Vector3(0, 1, 0));
                var spine = Bone("Spine", hips, new Vector3(0, .2f, 0));
                var chest = Bone("Chest", spine, new Vector3(0, .2f, 0));
                var neck = Bone("Neck", chest, new Vector3(0, .15f, 0));
                Bone("Head", neck, new Vector3(0, .15f, 0));
                foreach (var side in new[] { "Left", "Right" })
                {
                    var sign = side == "Left" ? -1f : 1f;
                    var leg = Bone(side + "UpperLeg", hips, new Vector3(sign * .1f, -.05f, 0));
                    var lower = Bone(side + "LowerLeg", leg, new Vector3(0, -.4f, 0));
                    Bone(side + "Foot", lower, new Vector3(0, -.4f, .02f));
                    var arm = Bone(side + "UpperArm", chest, new Vector3(sign * .2f, .1f, 0));
                    var elbow = Bone(side + "LowerArm", arm, new Vector3(sign * .25f, 0, 0));
                    Bone(side + "Hand", elbow, new Vector3(sign * .2f, 0, 0));
                }
                var description = new HumanDescription
                {
                    human = skeleton.Skip(2).Select(t => new HumanBone
                    {
                        boneName = t.name,
                        humanName = t.name,
                        limit = new HumanLimit { useDefaultValues = true },
                    }).ToArray(),
                    skeleton = skeleton.Select(t => new SkeletonBone
                    {
                        name = t.name,
                        position = t.localPosition,
                        rotation = t.localRotation,
                        scale = t.localScale,
                    }).ToArray(),
                    upperArmTwist = .5f,
                    lowerArmTwist = .5f,
                    upperLegTwist = .5f,
                    lowerLegTwist = .5f,
                    armStretch = .05f,
                    legStretch = .05f,
                    feetSpacing = 0,
                };
                avatar = AvatarBuilder.BuildHumanAvatar(root, description);
                Assert.IsTrue(avatar.isValid && avatar.isHuman);
                var animator = root.AddComponent<Animator>();
                animator.avatar = avatar;

                var outfit = new GameObject("Outfit");
                outfit.transform.SetParent(root.transform, false);
                var outfitArmature = new GameObject("Armature").transform;
                outfitArmature.SetParent(outfit.transform, false);
                var mergeArmature = outfitArmature.gameObject.AddComponent<ModularAvatarMergeArmature>();
                mergeArmature.mergeTarget.Set(armature.gameObject);
                var clothHips = new GameObject("Hips").transform; clothHips.SetParent(outfitArmature, false);
                var clothSpine = new GameObject("Spine").transform; clothSpine.SetParent(clothHips, false);
                var clothChest = new GameObject("Chest").transform; clothChest.SetParent(clothSpine, false);
                var clothArm = new GameObject("LeftUpperArm").transform; clothArm.SetParent(clothChest, false);
                var clothElbow = new GameObject("LeftLowerArm").transform; clothElbow.SetParent(clothArm, false);
                var clothHand = new GameObject("LeftHand").transform; clothHand.SetParent(clothElbow, false);

                var gloveGo = new GameObject("Glove");
                gloveGo.transform.SetParent(outfit.transform, false);
                var smr = gloveGo.AddComponent<SkinnedMeshRenderer>();
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
                mesh.boneWeights = new[]
                {
                    new BoneWeight { boneIndex0 = 0, weight0 = 1f },
                    new BoneWeight { boneIndex0 = 1, weight0 = 1f },
                    new BoneWeight { boneIndex0 = 1, weight0 = 1f },
                };
                smr.sharedMesh = mesh;
                smr.bones = new[] { clothElbow, clothHand };

                var settingsGo = new GameObject("Settings");
                settingsGo.transform.SetParent(root.transform, false);
                var component = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                var entry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(smr)
                {
                    Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem,
                    PreserveJointTransitionsBones = 1ul << (int)HumanBodyBones.LeftHand,
                    PreserveBorderEdgesBones = 1ul << (int)HumanBodyBones.LeftHand,
                };
                entry.Options.SkinningProtection.PreserveJointTransitions = true;
                component.Entries.Add(entry);

                var (resolved, borderBones) = NdmfPlugin.ResolveCascadingEntryOptions(root, component, entry);
                Assert.IsTrue(resolved.SkinningProtection.PreserveJointTransitions);
                Assert.AreEqual(1, resolved.SkinningProtection.JointProtectionBoneIndices.Length);
                Assert.AreEqual(1, resolved.SkinningProtection.JointProtectionBoneIndices[0],
                    "Clothing LeftHand bone slot must resolve through MA MergeArmature.");
                Assert.IsNotNull(borderBones);
                Assert.IsFalse(borderBones![0]);
                Assert.IsTrue(borderBones[1], "Border preservation bitmask must resolve through MA MergeArmature.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                if (avatar != null) Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public async Task PreviewBase_DestroyedSourceMeshDuringBuild_CancelsCleanlyWithoutThrowing()
        {
            var root = new GameObject("Destroyed preview fixture", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("Surface");
            meshGo.transform.SetParent(root.transform, false);
            var filter = meshGo.AddComponent<MeshFilter>();
            var renderer = meshGo.AddComponent<MeshRenderer>();
            var source = CutMeshPreparationTests.Grid();
            filter.sharedMesh = source;
            var simplifier = meshGo.AddComponent<MeshiaMeshSimplifier>();
            simplifier.target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 10 };

            var proxyGo = new GameObject("Proxy");
            var proxyFilter = proxyGo.AddComponent<MeshFilter>();
            var proxyRenderer = proxyGo.AddComponent<MeshRenderer>();
            proxyFilter.sharedMesh = source;

            var context = new ComputeContext("Destroyed mesh test");
            IRenderFilterNode? node = null;
            try
            {
                var preview = (IRenderFilter)new MeshiaMeshSimplifierPreview();
                Object.DestroyImmediate(source);
                source = null;
                node = await preview.Instantiate(RenderGroup.For(renderer), new[] { ((Renderer)renderer, (Renderer)proxyRenderer) }, context);
                Assert.IsNotNull(node);
            }
            finally
            {
                context.Invalidate();
                (node as IDisposable)?.Dispose();
                if (source != null) Object.DestroyImmediate(source);
                Object.DestroyImmediate(proxyGo);
                Object.DestroyImmediate(root);
            }
        }

        [UnityTest]
        public IEnumerator TargetTriangleCountField_UndoPreservesBuildTriangleReserve()
        {
            var locale = LocalizationProvider.CurrentLocale;
            var avatar = new GameObject("Reserve undo test", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(avatar.transform, false);
            var settings = new GameObject("Settings");
            settings.transform.SetParent(avatar.transform, false);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.TargetTriangleCount = 1000;
            component.BuildTriangleReserve = 123;
            component.RefreshEntries();
            var inspector = UnityEditor.Editor.CreateEditor(component);
            var window = ScriptableObject.CreateInstance<InspectorLocalizationTests.TestWindow>();
            try
            {
                LocalizationProvider.CurrentLocale = "en";
                var root = inspector.CreateInspectorGUI();
                window.rootVisualElement.Add(root);
                window.Show();
                for (var i = 0; i < 5; i++) yield return null;

                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                var budgetField = root.Q<IntegerField>("TargetTriangleCountField");
                budgetField.value = 800;
                for (var i = 0; i < 5; i++) yield return null;
                Assert.AreEqual(800, component.TargetTriangleCount);
                Assert.AreEqual(0, component.BuildTriangleReserve);

                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                for (var i = 0; i < 5; i++) yield return null;
                Assert.AreEqual(1000, component.TargetTriangleCount);
                Assert.AreEqual(123, component.BuildTriangleReserve,
                    "Undoing a budget edit must restore BuildTriangleReserve without observedBudget re-zeroing it.");
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(component);
                Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                LocalizationProvider.CurrentLocale = locale;
            }
        }
    }
}
#endif
