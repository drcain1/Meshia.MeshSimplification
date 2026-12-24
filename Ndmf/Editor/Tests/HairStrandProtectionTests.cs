#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MeshiaKai.MeshSimplification.Editor.Localization;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using nadena.dev.ndmf.preview;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public class HairStrandProtectionTests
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

        private class VRCPhysBone : MonoBehaviour
        {
            public Transform? rootTransform;
            public List<Transform> ignoreTransforms = new();
            public Vector3 endpointPosition;
        }

        private class DynamicBone : MonoBehaviour
        {
            public Transform? m_Root;
            public List<Transform> m_Roots = new();
            public List<Transform> m_Exclusions = new();
        }

        private static Mesh BuildGridMesh(string name, float width, float height, int segX, int segY, Vector3 center)
        {
            var cols = segX + 1;
            var rows = segY + 1;
            var verts = new Vector3[cols * rows];
            var uvs = new Vector2[verts.Length];
            var tris = new int[segX * segY * 6];
            for (var r = 0; r < rows; r++)
            {
                var v = (float)r / segY;
                var y = center.y + (0.5f - v) * height;
                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / segX;
                    var x = center.x + (u - 0.5f) * width;
                    var idx = r * cols + c;
                    verts[idx] = new Vector3(x, y, center.z);
                    uvs[idx] = new Vector2(u, v);
                }
            }
            var ti = 0;
            for (var r = 0; r < segY; r++)
            {
                for (var c = 0; c < segX; c++)
                {
                    var a = r * cols + c;
                    var b = a + 1;
                    var d = a + cols;
                    var e = d + 1;
                    tris[ti++] = a; tris[ti++] = d; tris[ti++] = b;
                    tris[ti++] = b; tris[ti++] = d; tris[ti++] = e;
                }
            }
            var mesh = new Mesh { name = name };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh BuildStripMesh(string name, float width, float height, int segY, Vector3 center)
            => BuildGridMesh(name, width, height, 1, segY, center);

        private static Mesh BuildClosedBoxOccluder(string name, Vector3 center, Vector3 size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                var src = go.GetComponent<MeshFilter>().sharedMesh;
                var verts = src.vertices;
                for (var i = 0; i < verts.Length; i++)
                    verts[i] = Vector3.Scale(verts[i], size) + center;
                var mesh = new Mesh { name = name };
                mesh.vertices = verts;
                mesh.triangles = src.triangles;
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                return mesh;
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void HairStrandProtectionScoresVisibleThinStrandsHigherThanOccludedOrWideMeshes()
        {
            var root = new GameObject("HairProtectionScoreTest");
            var innerMesh = BuildStripMesh("InnerOccluded", width: 0.008f, height: 0.06f, segY: 6, center: Vector3.zero);
            var outerThinMesh = BuildStripMesh("OuterThin", width: 0.002f, height: 0.16f, segY: 32, center: new Vector3(0.25f, 0f, 0f));
            var outerWideMesh = BuildGridMesh("OuterWide", width: 0.12f, height: 0.16f, segX: 16, segY: 16, center: new Vector3(-0.25f, 0f, 0f));
            var coarseWideMesh = BuildStripMesh("CoarseWide", width: 0.12f, height: 0.16f, segY: 16, center: new Vector3(0f, 0.28f, 0f));
            var boxMesh = BuildClosedBoxOccluder("OccluderBox", center: Vector3.zero, size: new Vector3(0.14f, 0.14f, 0.14f));
            try
            {
                MeshRenderer MakeRenderer(string name, Mesh m, bool active = true, string tag = "Untagged")
                {
                    var go = new GameObject(name);
                    go.transform.SetParent(root.transform, false);
                    go.tag = tag;
                    go.SetActive(active);
                    go.AddComponent<MeshFilter>().sharedMesh = m;
                    return go.AddComponent<MeshRenderer>();
                }

                var rInner = MakeRenderer("Hair_inner", innerMesh);
                var rThin = MakeRenderer("Hair_thin", outerThinMesh);
                var rWide = MakeRenderer("Hair_wide", outerWideMesh);
                var rCoarseWide = MakeRenderer("Hair_coarse_wide", coarseWideMesh);
                var rBox = MakeRenderer("Occluder", boxMesh);

                var renderers = new Renderer[] { rInner, rThin, rWide, rCoarseWide, rBox };
                var meshes = new[] { innerMesh, outerThinMesh, outerWideMesh, coarseWideMesh, boxMesh };
                var compute = new[] { true, true, true, true, false };

                var weights = HairStrandProtection.Calculate(renderers, meshes, compute);
                Assert.IsNotNull(weights[0]);
                Assert.IsNotNull(weights[1]);
                Assert.IsNotNull(weights[2]);
                Assert.IsNotNull(weights[3]);
                Assert.IsNull(weights[4]);

                float MeanWeight(PerVertexImportanceWeights w)
                {
                    var sum = 0f;
                    for (var i = 0; i < w.Length; i++) sum += w[i];
                    return sum / w.Length;
                }

                var innerMean = MeanWeight(weights[0]!);
                var thinMean = MeanWeight(weights[1]!);
                var wideMean = MeanWeight(weights[2]!);
                var coarseWideMean = MeanWeight(weights[3]!);

                Assert.Less(innerMean, HairStrandProtection.GuardThreshold,
                    $"Fully enclosed inner strand should fall below strand-guard threshold (got {innerMean:F4}).");
                Assert.Greater(thinMean, wideMean * 1.5f,
                    $"Thin visible strand ({thinMean:F3}) should receive higher weight than wide sheet ({wideMean:F3}).");
                Assert.Less(coarseWideMean, thinMean,
                    $"Coarse large-quad wide sheet ({coarseWideMean:F3}) must not be misclassified as thin ({thinMean:F3}).");
                Assert.Greater(wideMean, innerMean * 5f,
                    $"Visible wide sheet ({wideMean:F3}) should receive much higher weight than occluded inner strand ({innerMean:F4}).");

                // EditorOnly occluder must NOT occlude the inner strand.
                rBox.gameObject.tag = "EditorOnly";
                var unoccludedWeights = HairStrandProtection.Calculate(renderers, meshes, new[] { true, false, false, false, false });
                Assert.Greater(MeanWeight(unoccludedWeights[0]!), HairStrandProtection.GuardThreshold,
                    "EditorOnly occluders must be ignored during visibility scoring.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(innerMesh);
                Object.DestroyImmediate(outerThinMesh);
                Object.DestroyImmediate(outerWideMesh);
                Object.DestroyImmediate(coarseWideMesh);
                Object.DestroyImmediate(boxMesh);
            }
        }

        [Test]
        public void SwingingPoseSamplerCurlsPhysBoneAndDynamicBoneChainsWithoutHumanoidAnimator()
        {
            var root = new GameObject("SwingingOnlyAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var head = new GameObject("Head"); head.transform.SetParent(root.transform, false);
            head.transform.localPosition = new Vector3(0f, 1.4f, 0f);

            // Multi-branch container root (has 2 child chains -> root itself should stay stationary while children curl)
            var hairContainer = new GameObject("Hair_Container"); hairContainer.transform.SetParent(head.transform, false);
            hairContainer.transform.localPosition = new Vector3(0f, 0.05f, -0.05f);

            var strandA1 = new GameObject("StrandA_1"); strandA1.transform.SetParent(hairContainer.transform, false);
            strandA1.transform.localPosition = new Vector3(-0.04f, -0.08f, 0f);
            var strandA2 = new GameObject("StrandA_2"); strandA2.transform.SetParent(strandA1.transform, false);
            strandA2.transform.localPosition = new Vector3(0f, -0.08f, 0f);
            var strandA3 = new GameObject("StrandA_3"); strandA3.transform.SetParent(strandA2.transform, false);
            strandA3.transform.localPosition = new Vector3(0f, -0.08f, 0f);

            var ignoredUnderRoot = new GameObject("IgnoredRootPin"); ignoredUnderRoot.transform.SetParent(hairContainer.transform, false);
            ignoredUnderRoot.transform.localPosition = new Vector3(0f, -0.04f, 0f);
            var ignoredUnderStrand = new GameObject("IgnoredStrandPin"); ignoredUnderStrand.transform.SetParent(strandA1.transform, false);
            ignoredUnderStrand.transform.localPosition = new Vector3(-0.02f, -0.04f, 0f);

            var strandB1 = new GameObject("StrandB_1"); strandB1.transform.SetParent(hairContainer.transform, false);
            strandB1.transform.localPosition = new Vector3(0.04f, -0.08f, 0f);
            var strandB2 = new GameObject("StrandB_2"); strandB2.transform.SetParent(strandB1.transform, false);
            strandB2.transform.localPosition = new Vector3(0f, -0.08f, 0f);

            var pbType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone", false))
                .FirstOrDefault(t => t != null) ?? typeof(VRCPhysBone);
            var pb = hairContainer.AddComponent(pbType);
            pbType.GetField("rootTransform").SetValue(pb, hairContainer.transform);
            var ignoreList = pbType.GetField("ignoreTransforms").GetValue(pb) as System.Collections.IList;
            ignoreList?.Add(ignoredUnderRoot.transform);
            ignoreList?.Add(ignoredUnderStrand.transform);

            // Also attach a DynamicBone chain on a second branch
            var dynRoot = new GameObject("DynTail_1"); dynRoot.transform.SetParent(head.transform, false);
            dynRoot.transform.localPosition = new Vector3(0f, -0.05f, -0.10f);
            var dynChild = new GameObject("DynTail_2"); dynChild.transform.SetParent(dynRoot.transform, false);
            dynChild.transform.localPosition = new Vector3(0f, -0.10f, 0f);
            var dyn = dynRoot.AddComponent<DynamicBone>();
            dyn.m_Root = dynRoot.transform;

            var hairGo = new GameObject("Hair_back"); hairGo.transform.SetParent(root.transform, false);
            var hairSmr = hairGo.AddComponent<SkinnedMeshRenderer>();
            var hairMesh = BuildStripMesh("HairMesh", 0.04f, 0.24f, 4, new Vector3(-0.04f, 1.32f, -0.05f));
            var bones = new[] { head.transform, hairContainer.transform, strandA1.transform, strandA2.transform, ignoredUnderRoot.transform, ignoredUnderStrand.transform, dynRoot.transform, dynChild.transform };
            var bindposes = bones.Select(b => b.worldToLocalMatrix * hairGo.transform.localToWorldMatrix).ToArray();
            var bws = new BoneWeight[hairMesh.vertexCount];
            for (var i = 0; i < bws.Length; i++)
                bws[i] = new BoneWeight { boneIndex0 = i < bws.Length / 2 ? 2 : 3, weight0 = 1f };
            hairMesh.bindposes = bindposes;
            hairMesh.boneWeights = bws;
            hairSmr.bones = bones;
            hairSmr.sharedMesh = hairMesh;

            var rigidGo = new GameObject("RigidPin"); rigidGo.transform.SetParent(root.transform, false);
            var rigidSmr = rigidGo.AddComponent<SkinnedMeshRenderer>();
            var rigidMesh = BuildStripMesh("RigidMesh", 0.02f, 0.02f, 1, Vector3.zero);
            rigidMesh.bindposes = new[] { head.transform.worldToLocalMatrix * rigidGo.transform.localToWorldMatrix };
            rigidMesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1f }, rigidMesh.vertexCount).ToArray();
            rigidSmr.bones = new[] { head.transform };
            rigidSmr.sharedMesh = rigidMesh;

            try
            {
                // Must work even with NO Animator on root!
                Assert.IsNull(root.GetComponent<Animator>());
                var snapshot = HumanoidPoseSampler.Capture(root, context: null, includeHumanoid: false, includeSwinging: true);
                Assert.IsNotNull(snapshot, "Swinging capture should succeed without a humanoid Animator.");
                Assert.IsTrue(snapshot!.HasSwingingBones);
                Assert.AreEqual(2, snapshot.PoseCount);

                var pose1 = snapshot.BuildForRenderer(hairSmr, hairMesh, maxPoses: 1, swingingOnly: true);
                var pose2 = snapshot.BuildForRenderer(hairSmr, hairMesh, maxPoses: 2, swingingOnly: true);
                Assert.IsNotNull(pose1);
                Assert.IsNotNull(pose2);
                Assert.AreEqual(1, pose1!.PoseCount);
                Assert.AreEqual(2, pose2!.PoseCount);
                Assert.AreEqual(bones.Length, pose2.BoneCount);

                // Multi-branch container root (slot 1) and ignored child under stationary root (slot 4)
                // stay stationary; ignored child under curling strandA1 (slot 5) inherits strandA1's
                // transform without adding its own curl; PhysBone/DynamicBone chains curl in orthogonal directions.
                bool MatricesClose(float4x4 a, float4x4 b) =>
                    math.lengthsq(a.c0 - b.c0) + math.lengthsq(a.c1 - b.c1) +
                    math.lengthsq(a.c2 - b.c2) + math.lengthsq(a.c3 - b.c3) < 1e-4f;

                Assert.IsTrue(MatricesClose(pose2.GetMatrix(0, 1), float4x4.identity), "Multi-branch container root should remain stationary.");
                Assert.IsTrue(MatricesClose(pose2.GetMatrix(0, 4), float4x4.identity), "Ignored bone under stationary root should remain stationary.");
                Assert.IsTrue(MatricesClose(pose2.GetMatrix(0, 5), pose2.GetMatrix(0, 2)), "Ignored bone under curling parent must follow parent rigidly without extra curl.");
                Assert.IsFalse(MatricesClose(pose2.GetMatrix(0, 2), float4x4.identity), "PhysBone child StrandA_1 must curl.");
                Assert.IsFalse(MatricesClose(pose2.GetMatrix(0, 3), float4x4.identity), "PhysBone child StrandA_2 must curl.");
                Assert.IsFalse(MatricesClose(pose2.GetMatrix(0, 6), float4x4.identity), "DynamicBone root must curl.");

                var tipLocal = new float4(0f, 1.15f, -0.05f, 1f);
                var disp0 = math.mul(pose2.GetMatrix(0, 3), tipLocal).xyz - tipLocal.xyz;
                var disp1 = math.mul(pose2.GetMatrix(1, 3), tipLocal).xyz - tipLocal.xyz;
                Assert.Greater(math.length(disp0), 0.005f, "Pose 0 should move hair tip visibly.");
                Assert.Greater(math.length(disp1), 0.005f, "Pose 1 should move hair tip visibly.");
                Assert.Less(math.abs(math.dot(math.normalize(disp0), math.normalize(disp1))), 0.35f,
                    "Pose 0 and Pose 1 should curl hair in nearly orthogonal directions.");

                Assert.IsNull(snapshot.BuildForRenderer(rigidSmr, rigidMesh, maxPoses: 1, swingingOnly: true),
                    "Single-bone rigid non-swinging mesh must return null.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(hairMesh);
                Object.DestroyImmediate(rigidMesh);
            }
        }

        [Test]
        public void InspectorAndPresetsExposePreserveHairStrandsWithLocalization()
        {
            var prevLocale = LocalizationProvider.CurrentLocale;
            var root = new GameObject("HairPresetUiTest", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var hair = GameObject.CreatePrimitive(PrimitiveType.Cube); hair.name = "Hair_back"; hair.transform.SetParent(root.transform);
            var outfit = GameObject.CreatePrimitive(PrimitiveType.Cube); outfit.name = "Outfit"; outfit.transform.SetParent(root.transform);
            var holder = new GameObject("Settings"); holder.transform.SetParent(root.transform);
            var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();

            var single = hair.AddComponent<MeshiaMeshSimplifier>();
            try
            {
                foreach (var level in new[] { AvatarProtectionLevel.Conservative, AvatarProtectionLevel.Aggressive, AvatarProtectionLevel.Extreme })
                {
                    AvatarProtectionPreset.Apply(component, level);
                    Assert.IsTrue(component.Entries[0].Options.FaQem.PreserveHairStrands,
                        $"Hair role should enable PreserveHairStrands under {level}.");
                    Assert.IsFalse(component.Entries[1].Options.FaQem.PreserveHairStrands,
                        $"Non-hair Outfit must not enable PreserveHairStrands under {level}.");
                }

                using var serialized = new SerializedObject(single);
                var optionsProp = serialized.FindProperty("options");
                Assert.IsNotNull(optionsProp);

                LocalizationProvider.CurrentLocale = "en";
                var uiEn = new MeshiaKai.MeshSimplification.Editor.MeshSimplifierOptionsDrawer().CreatePropertyGUI(optionsProp);
                var toggleEn = uiEn.Q<Toggle>("PreserveHairStrandsToggle");
                Assert.IsNotNull(toggleEn);
                Assert.AreEqual("Preserve Hair Strands", toggleEn.label);
                Assert.IsFalse(string.IsNullOrEmpty(toggleEn.tooltip));

                LocalizationProvider.CurrentLocale = "ja";
                var uiJa = new MeshiaKai.MeshSimplification.Editor.MeshSimplifierOptionsDrawer().CreatePropertyGUI(optionsProp);
                var toggleJa = uiJa.Q<Toggle>("PreserveHairStrandsToggle");
                Assert.IsNotNull(toggleJa);
                Assert.AreEqual("髪の毛束を保護", toggleJa.label);
                Assert.IsFalse(string.IsNullOrEmpty(toggleJa.tooltip));
            }
            finally
            {
                Object.DestroyImmediate(root);
                LocalizationProvider.CurrentLocale = prevLocale;
            }
        }

        [Test]
        public void TransparentAndFrontCulledMeshesDoNotOccludeHairAndNonFiniteGeometryIsSafe()
        {
            var root = new GameObject("HairOccluderFilterTest");
            var innerMesh = BuildStripMesh("InnerStrand", width: 0.008f, height: 0.06f, segY: 6, center: Vector3.zero);
            var boxMesh = BuildClosedBoxOccluder("OccluderBox", center: Vector3.zero, size: new Vector3(0.14f, 0.14f, 0.14f));
            var nanMesh = BuildStripMesh("NanStrand", width: 0.01f, height: 0.10f, segY: 4, center: new Vector3(0.5f, 0f, 0f));
            var shader = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
            Material? opaqueMat = null;
            Material? transparentMat = null;
            Material? frontCullMat = null;
            try
            {
                var nanVerts = nanMesh.vertices;
                nanVerts[0] = new Vector3(float.NaN, 0f, 0f);
                nanVerts[1] = new Vector3(1e12f, -1e12f, 0f);
                nanMesh.vertices = nanVerts;

                var innerGo = new GameObject("Hair_inner");
                innerGo.transform.SetParent(root.transform, false);
                innerGo.AddComponent<MeshFilter>().sharedMesh = innerMesh;
                var rInner = innerGo.AddComponent<MeshRenderer>();

                var boxGo = new GameObject("Occluder");
                boxGo.transform.SetParent(root.transform, false);
                boxGo.AddComponent<MeshFilter>().sharedMesh = boxMesh;
                var rBox = boxGo.AddComponent<MeshRenderer>();

                var nanGo = new GameObject("Hair_nan");
                nanGo.transform.SetParent(root.transform, false);
                nanGo.AddComponent<MeshFilter>().sharedMesh = nanMesh;
                var rNan = nanGo.AddComponent<MeshRenderer>();

                float MeanWeight(PerVertexImportanceWeights w)
                {
                    var sum = 0f;
                    for (var i = 0; i < w.Length; i++) sum += w[i];
                    return sum / w.Length;
                }

                opaqueMat = new Material(shader) { renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry };
                transparentMat = new Material(shader) { renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent };
                transparentMat.SetOverrideTag("RenderType", "Transparent");

                var cullShader = Shader.Find("Hidden/Internal-Colored") ?? shader;
                frontCullMat = new Material(cullShader) { renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry };
                if (frontCullMat.HasProperty("_Cull"))
                    frontCullMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Front);

                var renderers = new Renderer[] { rInner, rBox };
                var meshes = new[] { innerMesh, boxMesh };
                var compute = new[] { true, false };

                // Opaque box occludes inner strand.
                rBox.sharedMaterial = opaqueMat;
                var wOpaque = HairStrandProtection.Calculate(renderers, meshes, compute);
                Assert.IsNotNull(wOpaque[0]);
                Assert.Less(MeanWeight(wOpaque[0]!), HairStrandProtection.GuardThreshold);

                // Transparent box must NOT occlude inner strand.
                rBox.sharedMaterial = transparentMat;
                var wTrans = HairStrandProtection.Calculate(renderers, meshes, compute);
                Assert.IsNotNull(wTrans[0]);
                Assert.Greater(MeanWeight(wTrans[0]!), HairStrandProtection.GuardThreshold,
                    "Transparent sibling mesh must not occlude hair visibility.");

                // Cull-Front inverted-hull outline box must NOT occlude inner strand.
                if (frontCullMat.HasProperty("_Cull"))
                {
                    rBox.sharedMaterial = frontCullMat;
                    var wCullFront = HairStrandProtection.Calculate(renderers, meshes, compute);
                    Assert.IsNotNull(wCullFront[0]);
                    Assert.Greater(MeanWeight(wCullFront[0]!), HairStrandProtection.GuardThreshold,
                        "Front-face culled inverted-hull outline mesh must not occlude hair visibility.");
                }

                // NaN & extreme out-of-bounds vertices must not crash Burst or produce NaN weights.
                var wNan = HairStrandProtection.Calculate(new Renderer[] { rNan }, new[] { nanMesh }, new[] { true });
                Assert.IsNotNull(wNan[0]);
                for (var i = 0; i < wNan[0]!.Length; i++)
                    Assert.IsTrue(float.IsFinite(wNan[0]![i]) && wNan[0]![i] > 0f);
            }
            finally
            {
                if (opaqueMat != null) Object.DestroyImmediate(opaqueMat);
                if (transparentMat != null) Object.DestroyImmediate(transparentMat);
                if (frontCullMat != null) Object.DestroyImmediate(frontCullMat);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(innerMesh);
                Object.DestroyImmediate(boxMesh);
                Object.DestroyImmediate(nanMesh);
            }
        }

        private static (GameObject Root, Avatar Avatar, Dictionary<string, Transform> Bones) CreateMinimalHumanoidAvatar()
        {
            var root = new GameObject("HairHumanoidAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var bones = new Dictionary<string, Transform>(StringComparer.Ordinal);
            var skeleton = new List<SkeletonBone>();

            Transform MakeBone(string name, Transform parent, Vector3 localPos)
            {
                var go = new GameObject(name);
                var t = go.transform;
                t.SetParent(parent, false);
                t.localPosition = localPos;
                bones[name] = t;
                return t;
            }

            var armature = MakeBone("Armature", root.transform, Vector3.zero);
            var hips = MakeBone("Hips", armature, new Vector3(0f, 0.95f, 0f));
            var spine = MakeBone("Spine", hips, new Vector3(0f, 0.12f, 0f));
            var chest = MakeBone("Chest", spine, new Vector3(0f, 0.16f, 0f));
            var neck = MakeBone("Neck", chest, new Vector3(0f, 0.18f, 0f));
            MakeBone("Head", neck, new Vector3(0f, 0.10f, 0f));

            var lUpperArm = MakeBone("LeftUpperArm", chest, new Vector3(-0.16f, 0.12f, 0f));
            var lLowerArm = MakeBone("LeftLowerArm", lUpperArm, new Vector3(-0.26f, 0f, 0f));
            MakeBone("LeftHand", lLowerArm, new Vector3(-0.24f, 0f, 0f));

            var rUpperArm = MakeBone("RightUpperArm", chest, new Vector3(0.16f, 0.12f, 0f));
            var rLowerArm = MakeBone("RightLowerArm", rUpperArm, new Vector3(0.26f, 0f, 0f));
            MakeBone("RightHand", rLowerArm, new Vector3(0.24f, 0f, 0f));

            var lUpperLeg = MakeBone("LeftUpperLeg", hips, new Vector3(-0.09f, -0.04f, 0f));
            var lLowerLeg = MakeBone("LeftLowerLeg", lUpperLeg, new Vector3(0f, -0.42f, 0f));
            MakeBone("LeftFoot", lLowerLeg, new Vector3(0f, -0.42f, 0f));

            var rUpperLeg = MakeBone("RightUpperLeg", hips, new Vector3(0.09f, -0.04f, 0f));
            var rLowerLeg = MakeBone("RightLowerLeg", rUpperLeg, new Vector3(0f, -0.42f, 0f));
            MakeBone("RightFoot", rLowerLeg, new Vector3(0f, -0.42f, 0f));

            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                skeleton.Add(new SkeletonBone
                {
                    name = t.name,
                    position = t.localPosition,
                    rotation = t.localRotation,
                    scale = t.localScale,
                });
            }

            var humanBones = new List<HumanBone>();
            foreach (var name in new[]
            {
                "Hips", "Spine", "Chest", "Neck", "Head",
                "LeftUpperArm", "LeftLowerArm", "LeftHand",
                "RightUpperArm", "RightLowerArm", "RightHand",
                "LeftUpperLeg", "LeftLowerLeg", "LeftFoot",
                "RightUpperLeg", "RightLowerLeg", "RightFoot",
            })
            {
                humanBones.Add(new HumanBone
                {
                    boneName = name,
                    humanName = name,
                    limit = new HumanLimit { useDefaultValues = true },
                });
            }

            var avatar = AvatarBuilder.BuildHumanAvatar(root, new HumanDescription
            {
                skeleton = skeleton.ToArray(),
                human = humanBones.ToArray(),
                armStretch = 0.05f,
                legStretch = 0.05f,
                upperArmTwist = 0.5f,
                lowerArmTwist = 0.5f,
                upperLegTwist = 0.5f,
                lowerLegTwist = 0.5f,
                feetSpacing = 0f,
                hasTranslationDoF = false,
            });
            root.AddComponent<Animator>().avatar = avatar;
            return (root, avatar, bones);
        }

        [Test]
        public void HumanoidPoseSamplerHonorsMaMergeArmatureIsolatedSwingingAndEdgeCases()
        {
            var (root, avatar, bones) = CreateMinimalHumanoidAvatar();
            Mesh? directHairMesh = null;
            Mesh? maHairMesh = null;
            Mesh? edgeCaseMesh = null;
            try
            {
                // 1. Direct PhysBone strand under avatar Head (tests swingingOnly isolation on shared capture).
                var directStrand1 = new GameObject("DirectStrand_1").transform;
                directStrand1.SetParent(bones["Head"], false);
                directStrand1.localPosition = new Vector3(0f, 0.02f, -0.08f);
                var directStrand2 = new GameObject("DirectStrand_2").transform;
                directStrand2.SetParent(directStrand1, false);
                directStrand2.localPosition = new Vector3(0f, -0.10f, 0f);
                var pbDirect = directStrand1.gameObject.AddComponent<VRCPhysBone>();
                pbDirect.rootTransform = directStrand1;

                var directHairGo = new GameObject("DirectHair");
                directHairGo.transform.SetParent(root.transform, false);
                var directSmr = directHairGo.AddComponent<SkinnedMeshRenderer>();
                directHairMesh = BuildStripMesh("DirectHairMesh", 0.03f, 0.12f, 4, directStrand1.position);
                var directBones = new[] { bones["Head"], directStrand1, directStrand2 };
                directHairMesh.bindposes = directBones.Select(b => b.worldToLocalMatrix * directHairGo.transform.localToWorldMatrix).ToArray();
                directHairMesh.boneWeights = Enumerable.Range(0, directHairMesh.vertexCount)
                    .Select(i => new BoneWeight { boneIndex0 = i < directHairMesh.vertexCount / 2 ? 0 : 1, weight0 = 1f }).ToArray();
                directSmr.bones = directBones;
                directSmr.sharedMesh = directHairMesh;

                // 2. MA MergeArmature hair prefab (unmerged in Preview!) with PhysBone on Head->MaStrand_1->MaStrand_2.
                var hairPrefab = new GameObject("HairPrefab");
                hairPrefab.transform.SetParent(root.transform, false);
                var hairArm = new GameObject("Armature");
                hairArm.transform.SetParent(hairPrefab.transform, false);
                var merge = hairArm.AddComponent<nadena.dev.modular_avatar.core.ModularAvatarMergeArmature>();
                merge.mergeTarget.Set(bones["Armature"].gameObject);

                var mHips = new GameObject("Hips").transform; mHips.SetParent(hairArm.transform, false); mHips.position = bones["Hips"].position;
                var mSpine = new GameObject("Spine").transform; mSpine.SetParent(mHips, false); mSpine.position = bones["Spine"].position;
                var mChest = new GameObject("Chest").transform; mChest.SetParent(mSpine, false); mChest.position = bones["Chest"].position;
                var mNeck = new GameObject("Neck").transform; mNeck.SetParent(mChest, false); mNeck.position = bones["Neck"].position;
                var mHead = new GameObject("Head").transform; mHead.SetParent(mNeck, false); mHead.position = bones["Head"].position;
                var maStrand1 = new GameObject("MaStrand_1").transform; maStrand1.SetParent(mHead, false); maStrand1.localPosition = new Vector3(0.04f, 0.02f, -0.06f);
                var maStrand2 = new GameObject("MaStrand_2").transform; maStrand2.SetParent(maStrand1, false); maStrand2.localPosition = new Vector3(0f, -0.10f, 0f);
                var pbMa = maStrand1.gameObject.AddComponent<VRCPhysBone>();
                pbMa.rootTransform = maStrand1;

                var maHairGo = new GameObject("MaHair");
                maHairGo.transform.SetParent(hairPrefab.transform, false);
                var maSmr = maHairGo.AddComponent<SkinnedMeshRenderer>();
                maHairMesh = BuildStripMesh("MaHairMesh", 0.03f, 0.12f, 4, maStrand1.position);
                var maBones = new[] { mHead, maStrand1, maStrand2 };
                maHairMesh.bindposes = maBones.Select(b => b.worldToLocalMatrix * maHairGo.transform.localToWorldMatrix).ToArray();
                maHairMesh.boneWeights = Enumerable.Range(0, maHairMesh.vertexCount)
                    .Select(i => new BoneWeight { boneIndex0 = i < maHairMesh.vertexCount / 2 ? 0 : 1, weight0 = 1f }).ToArray();
                maSmr.bones = maBones;
                maSmr.sharedMesh = maHairMesh;

                // 3. Edge cases: ignored/inactive sibling under single-strand root, single-bone endpointPosition,
                // DynamicBone.m_Roots, and zero-scale bone.
                var singleRoot = new GameObject("SingleWithIgnoredAndInactive").transform;
                singleRoot.SetParent(bones["Head"], false);
                singleRoot.localPosition = new Vector3(-0.05f, 0.02f, -0.05f);
                var singleChild = new GameObject("SingleChild").transform;
                singleChild.SetParent(singleRoot, false);
                singleChild.localPosition = new Vector3(0f, -0.09f, 0f);
                var ignoredSibling = new GameObject("IgnoredSibling").transform;
                ignoredSibling.SetParent(singleRoot, false);
                ignoredSibling.localPosition = new Vector3(-0.03f, 0f, 0f);
                var inactiveSibling = new GameObject("InactiveSibling").transform;
                inactiveSibling.SetParent(singleRoot, false);
                inactiveSibling.localPosition = new Vector3(0.03f, 0f, 0f);
                inactiveSibling.gameObject.SetActive(false);
                var pbSingle = singleRoot.gameObject.AddComponent<VRCPhysBone>();
                pbSingle.rootTransform = singleRoot;
                pbSingle.ignoreTransforms.Add(ignoredSibling);

                var endpointBone = new GameObject("EndpointAhoge").transform;
                endpointBone.SetParent(bones["Head"], false);
                endpointBone.localPosition = new Vector3(0f, 0.12f, 0f);
                var pbEndpoint = endpointBone.gameObject.AddComponent<VRCPhysBone>();
                pbEndpoint.rootTransform = endpointBone;
                pbEndpoint.endpointPosition = new Vector3(0f, 0.08f, 0f);

                var multiRootA = new GameObject("DynMultiA").transform;
                multiRootA.SetParent(bones["Head"], false);
                multiRootA.localPosition = new Vector3(-0.06f, 0f, -0.06f);
                var multiRootAChild = new GameObject("DynMultiA_Child").transform;
                multiRootAChild.SetParent(multiRootA, false);
                multiRootAChild.localPosition = new Vector3(0f, -0.08f, 0f);
                var multiRootB = new GameObject("DynMultiB").transform;
                multiRootB.SetParent(bones["Head"], false);
                multiRootB.localPosition = new Vector3(0.06f, 0f, -0.06f);
                var multiRootBChild = new GameObject("DynMultiB_Child").transform;
                multiRootBChild.SetParent(multiRootB, false);
                multiRootBChild.localPosition = new Vector3(0f, -0.08f, 0f);
                var dynMulti = bones["Head"].gameObject.AddComponent<DynamicBone>();
                dynMulti.m_Root = null;
                dynMulti.m_Roots.Add(multiRootA);
                dynMulti.m_Roots.Add(multiRootB);

                var zeroScaleBone = new GameObject("ZeroScaleBone").transform;
                zeroScaleBone.SetParent(bones["Head"], false);
                zeroScaleBone.localPosition = new Vector3(0f, 0.05f, 0f);
                zeroScaleBone.localScale = Vector3.zero;
                var zeroChild = new GameObject("ZeroChild").transform;
                zeroChild.SetParent(zeroScaleBone, false);
                zeroChild.localPosition = new Vector3(0f, -0.05f, 0f);
                var pbZero = zeroScaleBone.gameObject.AddComponent<VRCPhysBone>();
                pbZero.rootTransform = zeroScaleBone;

                var edgeGo = new GameObject("EdgeCaseHair");
                edgeGo.transform.SetParent(root.transform, false);
                var edgeSmr = edgeGo.AddComponent<SkinnedMeshRenderer>();
                edgeCaseMesh = BuildStripMesh("EdgeCaseMesh", 0.04f, 0.10f, 4, bones["Head"].position);
                var edgeBones = new[] { bones["Head"], singleRoot, endpointBone, multiRootA, multiRootB, zeroScaleBone };
                edgeCaseMesh.bindposes = edgeBones.Select(b => b.worldToLocalMatrix * edgeGo.transform.localToWorldMatrix).ToArray();
                edgeCaseMesh.boneWeights = Enumerable.Range(0, edgeCaseMesh.vertexCount)
                    .Select(i => new BoneWeight { boneIndex0 = i % edgeBones.Length, weight0 = 1f }).ToArray();
                edgeSmr.bones = edgeBones;
                edgeSmr.sharedMesh = edgeCaseMesh;

                // Capture shared (humanoid + swinging) and isolated (swinging only).
                var sharedSnap = HumanoidPoseSampler.Capture(root, includeHumanoid: true, includeSwinging: true);
                var swingSnap = HumanoidPoseSampler.Capture(root, includeHumanoid: false, includeSwinging: true);
                Assert.IsNotNull(sharedSnap);
                Assert.IsNotNull(swingSnap);

                // P0 #3: swingingOnly on shared snapshot must match standalone swinging capture (zero Head-nod tear at scalp).
                var fromShared = sharedSnap!.BuildForRenderer(directSmr, directHairMesh, maxPoses: 1, swingingOnly: true);
                var fromSwing = swingSnap!.BuildForRenderer(directSmr, directHairMesh, maxPoses: 1, swingingOnly: true);
                Assert.IsNotNull(fromShared);
                Assert.IsNotNull(fromSwing);
                Assert.AreEqual(fromSwing, fromShared,
                    "swingingOnly=true on a shared humanoid+swinging RigSnapshot must not inherit humanoid Head translation/rotation.");

                // P0 #2: MA MergeArmature hair PhysBone must hinge continuously at its scalp pivot under Head nod.
                var maCombined = sharedSnap.BuildForRenderer(maSmr, maHairMesh, maxPoses: 1, swingingOnly: false);
                Assert.IsNotNull(maCombined);
                var pivotLocal = maHairGo.transform.InverseTransformPoint(maStrand1.position);
                var pHead = math.mul(maCombined!.GetMatrix(0, 0), new float4(pivotLocal, 1f)).xyz;
                var pStrand = math.mul(maCombined.GetMatrix(0, 1), new float4(pivotLocal, 1f)).xyz;
                Assert.Less(math.distance(pHead, pStrand), 0.002f,
                    $"MA MergeArmature hair PhysBone tore away from mapped Head by {math.distance(pHead, pStrand):F4} m.");

                // P1 #11 & P2 #18d: edge cases curl cleanly without NaN or zero-scale collapse.
                bool IsIdentity(float4x4 m) =>
                    math.lengthsq(m.c0 - float4x4.identity.c0) + math.lengthsq(m.c1 - float4x4.identity.c1) +
                    math.lengthsq(m.c2 - float4x4.identity.c2) + math.lengthsq(m.c3 - float4x4.identity.c3) < 1e-4f;

                var edgeData = swingSnap.BuildForRenderer(edgeSmr, edgeCaseMesh, maxPoses: 1, swingingOnly: true);
                Assert.IsNotNull(edgeData);
                Assert.IsTrue(IsIdentity(edgeData!.GetMatrix(0, 0)), "Head slot must stay stationary in swingingOnly mode.");
                Assert.IsFalse(IsIdentity(edgeData.GetMatrix(0, 1)), "Single-strand root with ignored + inactive siblings must still curl.");
                Assert.IsFalse(IsIdentity(edgeData.GetMatrix(0, 2)), "Single-bone PhysBone with endpointPosition must curl.");
                Assert.IsFalse(IsIdentity(edgeData.GetMatrix(0, 3)), "DynamicBone.m_Roots[0] must curl.");
                Assert.IsFalse(IsIdentity(edgeData.GetMatrix(0, 4)), "DynamicBone.m_Roots[1] must curl.");
                var mZero = edgeData.GetMatrix(0, 5);
                Assert.IsTrue(math.all(math.isfinite(mZero.c0)) && math.all(math.isfinite(mZero.c1)) &&
                    math.all(math.isfinite(mZero.c2)) && math.all(math.isfinite(mZero.c3)),
                    "Zero-scale bone must produce finite matrices.");
            }
            finally
            {
                if (directHairMesh != null) Object.DestroyImmediate(directHairMesh);
                if (maHairMesh != null) Object.DestroyImmediate(maHairMesh);
                if (edgeCaseMesh != null) Object.DestroyImmediate(edgeCaseMesh);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(avatar);
            }
        }
    }
}
#endif
