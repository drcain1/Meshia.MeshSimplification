#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public class LayerProximityProtectionTests
    {
        private static Mesh BuildCurvedShell(string name, int radial, int rings, float radialOffset, float angleOffset = 0f)
        {
            var cols = radial + 1;
            var rows = rings + 1;
            var verts = new Vector3[cols * rows];
            var uvs = new Vector2[verts.Length];
            var tris = new int[radial * rings * 6];
            for (var r = 0; r < rows; r++)
            {
                var v = (float)r / rings;
                var y = (v - 0.5f) * 0.60f;
                var bulge = 0.025f * Mathf.Sin(v * Mathf.PI);
                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / radial;
                    var angle = (c == radial ? 0f : u * Mathf.PI * 2f) + angleOffset;
                    var rx = 0.16f + bulge + radialOffset;
                    var rz = 0.12f + bulge * 0.8f + radialOffset;
                    var idx = r * cols + c;
                    verts[idx] = new Vector3(Mathf.Cos(angle) * rx, y, Mathf.Sin(angle) * rz);
                    uvs[idx] = new Vector2(u, v);
                }
            }
            var t = 0;
            for (var r = 0; r < rings; r++)
            {
                for (var c = 0; c < radial; c++)
                {
                    var a = r * cols + c;
                    var b = a + 1;
                    var d = a + cols;
                    var e = d + 1;
                    tris[t++] = a; tris[t++] = d; tris[t++] = b;
                    tris[t++] = b; tris[t++] = d; tris[t++] = e;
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

        [Test]
        public void ComputeWorldPositionsMatchesBakeMeshWithoutTriggeringHierarchyChanged()
        {
            var root = new GameObject("SkinRoot");
            var bone0 = new GameObject("Bone0").transform;
            var bone1 = new GameObject("Bone1").transform;
            var meshGo = new GameObject("Skinned");
            var mesh = new Mesh { name = "SkinnedQuad" };
            var hierarchyChangedCount = 0;
            void OnHierarchyChanged() => hierarchyChangedCount++;
            try
            {
                root.transform.position = new Vector3(0.25f, 0.5f, -0.1f);
                bone0.SetParent(root.transform, false);
                bone1.SetParent(bone0, false);
                bone1.localPosition = new Vector3(0f, 0.5f, 0f);
                meshGo.transform.SetParent(root.transform, false);

                var verts = new[]
                {
                    new Vector3(-0.1f, 0f, 0f),
                    new Vector3(0.1f, 0f, 0f),
                    new Vector3(-0.1f, 0.6f, 0f),
                    new Vector3(0.1f, 0.6f, 0f),
                };
                mesh.vertices = verts;
                mesh.triangles = new[] { 0, 2, 1, 1, 2, 3 };
                mesh.boneWeights = new[]
                {
                    new BoneWeight { boneIndex0 = 0, weight0 = 1f },
                    new BoneWeight { boneIndex0 = 0, weight0 = 1f },
                    new BoneWeight { boneIndex0 = 0, weight0 = 0.35f, boneIndex1 = 1, weight1 = 0.65f },
                    new BoneWeight { boneIndex0 = 0, weight0 = 0.35f, boneIndex1 = 1, weight1 = 0.65f },
                };
                mesh.bindposes = new[]
                {
                    bone0.worldToLocalMatrix * meshGo.transform.localToWorldMatrix,
                    bone1.worldToLocalMatrix * meshGo.transform.localToWorldMatrix,
                };
                mesh.AddBlendShapeFrame("Push", 100f, new[]
                {
                    new Vector3(0f, 0f, 0.02f),
                    new Vector3(0f, 0f, -0.02f),
                    new Vector3(0f, 0.04f, 0.03f),
                    new Vector3(0f, 0.04f, -0.03f),
                }, null, null);
                mesh.RecalculateBounds();

                // Pose bone1 after bindpose capture.
                bone1.localRotation = Quaternion.Euler(0f, 0f, 35f);

                var smr = meshGo.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = mesh;
                smr.bones = new[] { bone0, bone1 };
                smr.rootBone = bone0;
                smr.SetBlendShapeWeight(0, 75f);

                var expected = CutOverlapProtection.WorldPositions(smr, mesh);

                EditorApplication.hierarchyChanged += OnHierarchyChanged;
                var actual = LayerProximityProtection.ComputeWorldPositions(smr, mesh);
                EditorApplication.hierarchyChanged -= OnHierarchyChanged;

                Assert.AreEqual(0, hierarchyChangedCount, "ComputeWorldPositions must not create GameObjects or fire hierarchyChanged.");
                Assert.AreEqual(expected.Length, actual.Length);
                for (var i = 0; i < expected.Length; i++)
                {
                    Assert.That(Vector3.Distance(expected[i], actual[i]), Is.LessThan(1e-4f),
                        $"Vertex {i} mismatch: expected {expected[i]}, actual {actual[i]}.");
                }
            }
            finally
            {
                EditorApplication.hierarchyChanged -= OnHierarchyChanged;
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void NestedShellsAtHalfMmTwoMmAndFiveMmProduceExpectedCaps()
        {
            var root = new GameObject("NestedLayersRoot");
            var innerMesh = BuildCurvedShell("Inner", 40, 20, 0f, 0.06f);
            var outerHalfMm = BuildCurvedShell("Outer0_5mm", 32, 16, 0.0005f);
            var outerTwoMm = BuildCurvedShell("Outer2_0mm", 32, 16, 0.0020f);
            var outerFiveMm = BuildCurvedShell("Outer5_0mm", 32, 16, 0.0050f);
            try
            {
                MeshRenderer MakeRenderer(string name, Mesh m)
                {
                    var go = new GameObject(name);
                    go.transform.SetParent(root.transform, false);
                    go.AddComponent<MeshFilter>().sharedMesh = m;
                    return go.AddComponent<MeshRenderer>();
                }

                var innerR = MakeRenderer("Inner", innerMesh);
                var halfR = MakeRenderer("Outer0_5mm", outerHalfMm);
                var twoR = MakeRenderer("Outer2_0mm", outerTwoMm);
                var fiveR = MakeRenderer("Outer5_0mm", outerFiveMm);

                var resHalf = LayerProximityProtection.Calculate(
                    new Renderer[] { innerR, halfR },
                    new[] { innerMesh, outerHalfMm },
                    new[] { false, true });
                var resTwo = LayerProximityProtection.Calculate(
                    new Renderer[] { innerR, twoR },
                    new[] { innerMesh, outerTwoMm },
                    new[] { false, true });
                var resFive = LayerProximityProtection.Calculate(
                    new Renderer[] { innerR, fiveR },
                    new[] { innerMesh, outerFiveMm },
                    new[] { false, true });

                Assert.IsNotNull(resHalf[1], "0.5 mm gap should produce per-vertex proximity caps.");
                Assert.IsNotNull(resTwo[1], "2.0 mm gap should produce per-vertex proximity caps.");
                Assert.IsNull(resFive[1], "5.0 mm gap (> 3 mm search radius) must stay unconstrained.");

                Assert.That(resHalf[1]!.ConstrainedCount, Is.EqualTo(outerHalfMm.vertexCount));
                Assert.That(resTwo[1]!.ConstrainedCount, Is.EqualTo(outerTwoMm.vertexCount));

                // 0.5 mm gap cap (~0.15 mm / diag) must be strictly tighter than 2.0 mm gap cap (~0.60 mm / diag).
                var midIdx = outerHalfMm.vertexCount / 2;
                Assert.That(resHalf[1]![midIdx], Is.LessThan(resTwo[1]![midIdx] * 0.5f));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(innerMesh);
                Object.DestroyImmediate(outerHalfMm);
                Object.DestroyImmediate(outerTwoMm);
                Object.DestroyImmediate(outerFiveMm);
            }
        }

        [Test]
        public void DefaultThresholdsDistinguishSearchRadiusGapRatioAndMinimumFloor()
        {
            Mesh BuildUnitPlane(string name, float z)
            {
                var m = new Mesh { name = name };
                // Unit diagonal = sqrt(0.6^2 + 0.8^2) = 1.0 m so normalized deviation == world meters!
                m.vertices = new[]
                {
                    new Vector3(0f, 0f, z),
                    new Vector3(0.6f, 0f, z),
                    new Vector3(0.6f, 0.8f, z),
                    new Vector3(0f, 0.8f, z),
                };
                m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                m.RecalculateNormals();
                m.RecalculateBounds();
                return m;
            }

            var root = new GameObject("DefaultThresholdsRoot");
            var baseMesh = BuildUnitPlane("Base", 0f);
            var nearZeroMesh = BuildUnitPlane("NearZero0_1mm", 0.0001f);
            var oneMmMesh = BuildUnitPlane("OneMm", 0.0010f);
            var threePointFiveMmMesh = BuildUnitPlane("ThreePointFiveMm", 0.0035f);
            try
            {
                MeshRenderer MakeRenderer(string name, Mesh m)
                {
                    var go = new GameObject(name);
                    go.transform.SetParent(root.transform, false);
                    go.AddComponent<MeshFilter>().sharedMesh = m;
                    return go.AddComponent<MeshRenderer>();
                }

                var baseR = MakeRenderer("Base", baseMesh);
                var nearZeroR = MakeRenderer("NearZero0_1mm", nearZeroMesh);
                var oneMmR = MakeRenderer("OneMm", oneMmMesh);
                var farR = MakeRenderer("ThreePointFiveMm", threePointFiveMmMesh);

                var resNearZero = LayerProximityProtection.Calculate(
                    new Renderer[] { baseR, nearZeroR }, new[] { baseMesh, nearZeroMesh }, new[] { false, true })[1];
                var resOneMm = LayerProximityProtection.Calculate(
                    new Renderer[] { baseR, oneMmR }, new[] { baseMesh, oneMmMesh }, new[] { false, true })[1];
                var resFar = LayerProximityProtection.Calculate(
                    new Renderer[] { baseR, farR }, new[] { baseMesh, threePointFiveMmMesh }, new[] { false, true })[1];

                Assert.IsNull(resFar, "3.5 mm gap exceeds DefaultSearchDistance (3 mm) and must stay unconstrained.");
                Assert.IsNotNull(resOneMm);
                Assert.IsNotNull(resNearZero);
                // Diagonal is exactly 1.0 m, so normalized cap equals meters: 1.0 mm * 0.30 = 0.00030, 0.1 mm -> floor 0.00015.
                Assert.That(resOneMm![0], Is.EqualTo(0.00030f).Within(0.00002f),
                    "1.0 mm gap must apply DefaultGapRatio (0.30 -> 0.30 mm).");
                Assert.That(resNearZero![0], Is.EqualTo(0.00015f).Within(0.00002f),
                    "Near-zero 0.1 mm gap must clamp to DefaultMinDeviationMeters (0.15 mm).");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(baseMesh);
                Object.DestroyImmediate(nearZeroMesh);
                Object.DestroyImmediate(oneMmMesh);
                Object.DestroyImmediate(threePointFiveMmMesh);
            }
        }

        [Test]
        public void InactiveEditorOnlyAndHugeBackdropObstaclesAreIgnored()
        {
            var root = new GameObject("IgnoreObstaclesRoot");
            var targetMesh = BuildCurvedShell("Target", 20, 10, 0.001f);
            var inactiveMesh = BuildCurvedShell("Inactive", 20, 10, 0f);
            var editorOnlyMesh = BuildCurvedShell("EditorOnly", 20, 10, 0f);
            var backdropMesh = new Mesh { name = "HugeFloor" };
            try
            {
                backdropMesh.vertices = new[]
                {
                    new Vector3(-10f, 0f, -10f),
                    new Vector3(10f, 0f, -10f),
                    new Vector3(0f, 0f, 10f),
                };
                backdropMesh.triangles = new[] { 0, 1, 2 };
                backdropMesh.RecalculateBounds();

                MeshRenderer MakeRenderer(string name, Mesh m, bool active = true, string tag = "Untagged")
                {
                    var go = new GameObject(name) { tag = tag };
                    go.transform.SetParent(root.transform, false);
                    go.AddComponent<MeshFilter>().sharedMesh = m;
                    var r = go.AddComponent<MeshRenderer>();
                    go.SetActive(active);
                    return r;
                }

                var targetR = MakeRenderer("Target", targetMesh);
                var inactiveR = MakeRenderer("Inactive", inactiveMesh, active: false);
                var editorOnlyR = MakeRenderer("EditorOnly", editorOnlyMesh, active: true, tag: "EditorOnly");
                var backdropR = MakeRenderer("HugeFloor", backdropMesh, active: true);

                var limits = LayerProximityProtection.Calculate(
                    new Renderer[] { targetR, inactiveR, editorOnlyR, backdropR },
                    new[] { targetMesh, inactiveMesh, editorOnlyMesh, backdropMesh },
                    new[] { true, false, false, false });

                Assert.IsNull(limits[0], "Inactive, EditorOnly, and huge (>2 m) backdrop triangles must not constrain the target mesh.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(targetMesh);
                Object.DestroyImmediate(inactiveMesh);
                Object.DestroyImmediate(editorOnlyMesh);
                Object.DestroyImmediate(backdropMesh);
            }
        }

        [Test]
        public void NdmfBuildAppliesLayerProximityWhenAvoidLayerClippingIsEnabled()
        {
            var bodyMesh = BuildCurvedShell("Body", 40, 20, 0f, 0.06f);
            var topMesh = BuildCurvedShell("TightTop", 32, 16, 0.0005f);
            var avatarOff = new GameObject("AvatarClippingOff", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var avatarOn = new GameObject("AvatarClippingOn", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            FaQemInputs? capturedOff = null;
            FaQemInputs? capturedOn = null;
            Action<GameObject, Renderer, Mesh, MeshSimplificationTarget, MeshSimplifierOptions, System.Collections.BitArray?, Mesh, FaQemCountProfile?, ProtectedVertexSelection?, FaQemInputs?> onMeasured =
                (root, renderer, _, _, _, _, _, _, _, inputs) =>
                {
                    if (renderer.name != "TightTop") return;
                    if (root == avatarOff) capturedOff = inputs;
                    else if (root == avatarOn) capturedOn = inputs;
                };
            try
            {
                MeshFilter Setup(GameObject avatar, bool avoidLayerClipping)
                {
                    var bodyGo = new GameObject("Body");
                    bodyGo.transform.SetParent(avatar.transform, false);
                    bodyGo.AddComponent<MeshFilter>().sharedMesh = bodyMesh;
                    bodyGo.AddComponent<MeshRenderer>();

                    var topGo = new GameObject("TightTop");
                    topGo.transform.SetParent(avatar.transform, false);
                    var topFilter = topGo.AddComponent<MeshFilter>();
                    topFilter.sharedMesh = topMesh;
                    topGo.AddComponent<MeshRenderer>();

                    var settingsGo = new GameObject("Settings");
                    settingsGo.transform.SetParent(avatar.transform, false);
                    var comp = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                    comp.AutoAdjustEnabled = false;
                    comp.AvoidLayerClipping = avoidLayerClipping;
                    comp.RefreshEntries();
                    foreach (var entry in comp.Entries)
                    {
                        entry.Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                        var opts = MeshSimplifierOptions.Default;
                        opts.FaQem.MaxSurfaceDeviation = 0.004f;
                        entry.Options = opts;
                        entry.TargetTriangleCount = entry.RendererObjectReference.Get(comp)!.name == "TightTop" ? 260 : bodyMesh.triangles.Length / 3;
                    }
                    return topFilter;
                }

                var topOff = Setup(avatarOff, avoidLayerClipping: false);
                var topOn = Setup(avatarOn, avoidLayerClipping: true);

                NdmfPlugin.MeshMeasured += onMeasured;
                var simplify = typeof(NdmfPlugin).GetMethod("Simplify", BindingFlags.NonPublic | BindingFlags.Static)!;
                simplify.Invoke(null, new object[] { new nadena.dev.ndmf.BuildContext(avatarOff, null, false) });
                simplify.Invoke(null, new object[] { new nadena.dev.ndmf.BuildContext(avatarOn, null, false) });

                Assert.IsNull(capturedOff?.PerVertexDeviationLimits);
                Assert.IsNotNull(capturedOn?.PerVertexDeviationLimits);
                Assert.That(capturedOn!.PerVertexDeviationLimits!.ConstrainedCount, Is.EqualTo(topMesh.vertexCount));
                Assert.That(topOn.sharedMesh!.triangles.Length / 3, Is.GreaterThan(topOff.sharedMesh!.triangles.Length / 3),
                    "TightTop at 0.5 mm gap should hold a stricter anti-clipping floor when AvoidLayerClipping is enabled.");
            }
            finally
            {
                NdmfPlugin.MeshMeasured -= onMeasured;
                foreach (var root in new[] { avatarOff, avatarOn })
                {
                    if (root == null) continue;
                    foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (mf.sharedMesh != null && mf.sharedMesh != bodyMesh && mf.sharedMesh != topMesh && !EditorUtility.IsPersistent(mf.sharedMesh))
                            Object.DestroyImmediate(mf.sharedMesh);
                    }
                    Object.DestroyImmediate(root);
                }
                Object.DestroyImmediate(bodyMesh);
                Object.DestroyImmediate(topMesh);
            }
        }

        [Test]
        public void ProximityLimitsAreInvariantUnderRigidWorldRotation()
        {
            var bodyMesh = BuildCurvedShell("RotBody", 24, 12, 0f);
            var topMesh = BuildCurvedShell("RotTop", 20, 10, 0.001f);
            var root = new GameObject("RotationInvarianceAvatar");
            try
            {
                var bodyGo = new GameObject("Body");
                bodyGo.transform.SetParent(root.transform, false);
                bodyGo.AddComponent<MeshFilter>().sharedMesh = bodyMesh;
                var bodyR = bodyGo.AddComponent<MeshRenderer>();

                var topGo = new GameObject("Top");
                topGo.transform.SetParent(root.transform, false);
                topGo.AddComponent<MeshFilter>().sharedMesh = topMesh;
                var topR = topGo.AddComponent<MeshRenderer>();

                var atZero = LayerProximityProtection.Calculate(
                    new Renderer[] { bodyR, topR },
                    new[] { bodyMesh, topMesh },
                    new[] { false, true })[1];

                root.transform.rotation = Quaternion.Euler(27f, 45f, -18f);
                var atRotated = LayerProximityProtection.Calculate(
                    new Renderer[] { bodyR, topR },
                    new[] { bodyMesh, topMesh },
                    new[] { false, true })[1];

                Assert.IsNotNull(atZero);
                Assert.IsNotNull(atRotated);
                Assert.AreEqual(atZero, atRotated, "Rigid world rotation must not alter normalized per-vertex proximity caps.");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(bodyMesh);
                Object.DestroyImmediate(topMesh);
            }
        }

        [Test]
        public void HairAndDisableProtectionsRenderersAreExcludedFromLayerProximityObstacles()
        {
            var innerMesh = BuildCurvedShell("Inner", 32, 16, 0f, 0.06f);
            var outerMesh = BuildCurvedShell("Outer", 28, 14, 0.0008f);
            var avatarHairObs = new GameObject("AvatarHairObs", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var avatarDisabledObs = new GameObject("AvatarDisabledObs", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var avatarProtectedObs = new GameObject("AvatarProtectedObs", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            FaQemInputs? capturedHair = null;
            FaQemInputs? capturedDisabled = null;
            FaQemInputs? capturedProtected = null;
            FaQemInputs? capturedHairTarget = null;
            var sawHairTarget = false;
            var sawOuterNearHair = false;
            var sawOuterNearDisabled = false;
            var sawOuterNearProtected = false;
            Action<GameObject, Renderer, Mesh, MeshSimplificationTarget, MeshSimplifierOptions, System.Collections.BitArray?, Mesh, FaQemCountProfile?, ProtectedVertexSelection?, FaQemInputs?> onMeasured =
                (root, renderer, _, _, _, _, _, _, _, inputs) =>
                {
                    if (renderer.name == "Hair_back" && root == avatarHairObs)
                    {
                        sawHairTarget = true;
                        capturedHairTarget = inputs;
                    }
                    if (renderer.name != "OuterCoat") return;
                    if (root == avatarHairObs) { sawOuterNearHair = true; capturedHair = inputs; }
                    else if (root == avatarDisabledObs) { sawOuterNearDisabled = true; capturedDisabled = inputs; }
                    else if (root == avatarProtectedObs) { sawOuterNearProtected = true; capturedProtected = inputs; }
                };
            try
            {
                void Setup(GameObject avatar, string innerName, bool disableInnerProtections)
                {
                    var innerGo = new GameObject(innerName);
                    innerGo.transform.SetParent(avatar.transform, false);
                    innerGo.AddComponent<MeshFilter>().sharedMesh = innerMesh;
                    innerGo.AddComponent<MeshRenderer>();

                    var outerGo = new GameObject("OuterCoat");
                    outerGo.transform.SetParent(avatar.transform, false);
                    outerGo.AddComponent<MeshFilter>().sharedMesh = outerMesh;
                    outerGo.AddComponent<MeshRenderer>();

                    var settingsGo = new GameObject("Settings");
                    settingsGo.transform.SetParent(avatar.transform, false);
                    var comp = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                    comp.AutoAdjustEnabled = false;
                    comp.AvoidLayerClipping = true;
                    comp.RefreshEntries();
                    foreach (var entry in comp.Entries)
                    {
                        var targetGo = entry.RendererObjectReference.Get(comp)!;
                        entry.Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                        var opts = MeshSimplifierOptions.Default;
                        opts.FaQem.MaxSurfaceDeviation = 0.004f;
                        entry.Options = opts;
                        if (targetGo.name == innerName)
                        {
                            entry.DisableProtections = disableInnerProtections;
                            entry.TargetTriangleCount = 260;
                        }
                        else
                        {
                            entry.TargetTriangleCount = 260;
                        }
                    }
                }

                Setup(avatarHairObs, "Hair_back", disableInnerProtections: false);
                Setup(avatarDisabledObs, "UnderBody", disableInnerProtections: true);
                Setup(avatarProtectedObs, "InnerBlouse", disableInnerProtections: false);

                NdmfPlugin.MeshMeasured += onMeasured;
                var simplify = typeof(NdmfPlugin).GetMethod("Simplify", BindingFlags.NonPublic | BindingFlags.Static)!;
                simplify.Invoke(null, new object[] { new nadena.dev.ndmf.BuildContext(avatarHairObs, null, false) });
                simplify.Invoke(null, new object[] { new nadena.dev.ndmf.BuildContext(avatarDisabledObs, null, false) });
                simplify.Invoke(null, new object[] { new nadena.dev.ndmf.BuildContext(avatarProtectedObs, null, false) });

                Assert.IsTrue(sawHairTarget, "Hair_back must actually be processed by NDMF build.");
                Assert.IsTrue(sawOuterNearHair, "OuterCoat near Hair_back must actually be processed by NDMF build.");
                Assert.IsTrue(sawOuterNearDisabled, "OuterCoat near UnderBody must actually be processed by NDMF build.");
                Assert.IsTrue(sawOuterNearProtected, "OuterCoat near InnerBlouse must actually be processed by NDMF build.");

                Assert.IsNull(capturedHair?.PerVertexDeviationLimits,
                    "Hair-role renderers must not act as tight proximity obstacles against outer coats.");
                Assert.IsNull(capturedHairTarget?.PerVertexDeviationLimits,
                    "Hair-role renderers must not receive tight garment proximity caps.");
                Assert.IsNull(capturedDisabled?.PerVertexDeviationLimits,
                    "Renderers with DisableProtections=true must not act as tight proximity obstacles.");
                Assert.IsNotNull(capturedProtected?.PerVertexDeviationLimits,
                    "Protected inner garments must continue to constrain neighboring outer garments.");
                Assert.That(capturedProtected!.PerVertexDeviationLimits!.ConstrainedCount, Is.EqualTo(outerMesh.vertexCount));
            }
            finally
            {
                NdmfPlugin.MeshMeasured -= onMeasured;
                foreach (var root in new[] { avatarHairObs, avatarDisabledObs, avatarProtectedObs })
                {
                    if (root == null) continue;
                    foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (mf.sharedMesh != null && mf.sharedMesh != innerMesh && mf.sharedMesh != outerMesh && !EditorUtility.IsPersistent(mf.sharedMesh))
                            Object.DestroyImmediate(mf.sharedMesh);
                    }
                    Object.DestroyImmediate(root);
                }
                Object.DestroyImmediate(innerMesh);
                Object.DestroyImmediate(outerMesh);
            }
        }

        [Test]
        public void CollectUnsafeObstacleRenderersMatchesBuildOwnershipPrecedence()
        {
            var mesh = BuildCurvedShell("SharedShell", 12, 6, 0f);
            var avatar = new GameObject("OwnershipAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            try
            {
                Renderer MakeMeshObj(string name)
                {
                    var go = new GameObject(name);
                    go.transform.SetParent(avatar.transform, false);
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    return go.AddComponent<MeshRenderer>();
                }

                // 1. Standalone unsafe simplifier (no cascading entry) -> excluded.
                var standaloneUnsafeR = MakeMeshObj("StandaloneUnsafe");
                var standaloneUnsafeComp = standaloneUnsafeR.gameObject.AddComponent<MeshiaMeshSimplifier>();
                standaloneUnsafeComp.options = MeshSimplifierOptions.Default;
                standaloneUnsafeComp.options.AllowUnsafeGeometry = true;

                // 2. Safe standalone + unsafe cascading entry on same renderer -> standalone wins -> NOT excluded.
                var standaloneSafeWinsR = MakeMeshObj("StandaloneSafeWins");
                var standaloneSafeComp = standaloneSafeWinsR.gameObject.AddComponent<MeshiaMeshSimplifier>();
                standaloneSafeComp.options = MeshSimplifierOptions.Default;
                standaloneSafeComp.options.AllowUnsafeGeometry = false;

                // 3. Secondary cascading component in a nested child scope with raw AllowUnsafeGeometry = true -> excluded.
                var subScopeGo = new GameObject("SubScope");
                subScopeGo.transform.SetParent(avatar.transform, false);
                var secondaryCascadingUnsafeGo = new GameObject("SecondaryCascadingUnsafe");
                secondaryCascadingUnsafeGo.transform.SetParent(subScopeGo.transform, false);
                secondaryCascadingUnsafeGo.AddComponent<MeshFilter>().sharedMesh = mesh;
                var secondaryCascadingUnsafeR = secondaryCascadingUnsafeGo.AddComponent<MeshRenderer>();

                // 4. Disabled cascading entry with DisableProtections = true -> NOT excluded.
                var disabledEntryR = MakeMeshObj("DisabledEntry");

                var cascading1Go = new GameObject("Cascading1");
                cascading1Go.transform.SetParent(avatar.transform, false);
                var cascading1 = cascading1Go.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                cascading1.RefreshEntries();
                foreach (var e in cascading1.Entries)
                {
                    var name = e.RendererObjectReference.Get(cascading1)!.name;
                    if (name == "StandaloneSafeWins")
                    {
                        e.Enabled = true;
                        e.DisableProtections = true;
                    }
                    else if (name == "DisabledEntry")
                    {
                        e.Enabled = false;
                        e.DisableProtections = true;
                    }
                    else
                    {
                        e.Enabled = false;
                    }
                }

                var cascading2Go = new GameObject("Cascading2");
                cascading2Go.transform.SetParent(subScopeGo.transform, false);
                var cascading2 = cascading2Go.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                cascading2.RefreshEntries();
                foreach (var e in cascading2.Entries)
                {
                    var name = e.RendererObjectReference.Get(cascading2)!.name;
                    if (name == "SecondaryCascadingUnsafe")
                    {
                        e.Enabled = true;
                        var opts = e.Options;
                        opts.AllowUnsafeGeometry = true;
                        e.Options = opts;
                    }
                    else
                    {
                        e.Enabled = false;
                    }
                }

                var unsafeSet = LayerProximityProtection.CollectUnsafeObstacleRenderers(avatar);
                Assert.IsTrue(unsafeSet.Contains(standaloneUnsafeR),
                    "Enabled standalone MeshiaMeshSimplifier with AllowUnsafeGeometry=true must be excluded as an obstacle.");
                Assert.IsFalse(unsafeSet.Contains(standaloneSafeWinsR),
                    "Safe standalone MeshiaMeshSimplifier takes precedence over an unsafe cascading entry on the same renderer.");
                Assert.IsTrue(unsafeSet.Contains(secondaryCascadingUnsafeR),
                    "Enabled entry with raw AllowUnsafeGeometry=true on another cascading component must be excluded.");
                Assert.IsFalse(unsafeSet.Contains(disabledEntryR),
                    "Disabled cascading entry must stay an ordinary protected obstacle.");
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void OnDemandAnalysisInvalidatesMeasurementWhenSiblingDisableProtectionsChanges()
        {
            // Two distinct inner obstacles (InnerA tight at 0.4 mm, InnerB slightly looser at 1.2 mm) behind OuterCoat:
            // Step 1 (build seed): both InnerA + InnerB active -> strictest floor (0.4 mm).
            // Step 2 (disable InnerA): invalidates build cache -> computes on-demand cache #1 constrained by InnerB (1.2 mm).
            // Step 3 (also disable InnerB): invalidates on-demand cache #1 itself -> computes on-demand cache #2 (unconstrained!).
            var innerAMesh = BuildCurvedShell("OnDemandInnerA", 32, 16, 0.0001f, 0.06f);
            var innerBMesh = BuildCurvedShell("OnDemandInnerB", 32, 16, -0.0007f, 0.03f);
            var outerMesh = BuildCurvedShell("OnDemandOuter", 28, 14, 0.0005f);
            var previewScene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            var avatar = new GameObject("OnDemandProxAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, previewScene);
            UnityEditor.Editor? inspector = null;
            var previewToggle = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var oldPreviewEnabled = previewToggle.Value;
            try
            {
                previewToggle.SetWithoutNotify(false);
                var innerAGo = new GameObject("InnerGarmentA");
                innerAGo.transform.SetParent(avatar.transform, false);
                innerAGo.AddComponent<MeshFilter>().sharedMesh = innerAMesh;
                innerAGo.AddComponent<MeshRenderer>();

                var innerBGo = new GameObject("InnerGarmentB");
                innerBGo.transform.SetParent(avatar.transform, false);
                innerBGo.AddComponent<MeshFilter>().sharedMesh = innerBMesh;
                innerBGo.AddComponent<MeshRenderer>();

                var outerGo = new GameObject("OuterCoat");
                outerGo.transform.SetParent(avatar.transform, false);
                outerGo.AddComponent<MeshFilter>().sharedMesh = outerMesh;
                outerGo.AddComponent<MeshRenderer>();

                var settingsGo = new GameObject("Settings");
                settingsGo.transform.SetParent(avatar.transform, false);
                var comp = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                comp.AutoAdjustEnabled = false;
                comp.AvoidLayerClipping = true;
                comp.RefreshEntries();
                var innerAIdx = -1;
                var innerBIdx = -1;
                var outerIdx = -1;
                for (var i = 0; i < comp.Entries.Count; i++)
                {
                    var e = comp.Entries[i];
                    var name = e.RendererObjectReference.Get(comp)!.name;
                    e.Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                    var opts = MeshSimplifierOptions.Default;
                    opts.FaQem.MaxSurfaceDeviation = 0.006f;
                    e.Options = opts;
                    e.TargetTriangleCount = 260;
                    if (name == "InnerGarmentA") innerAIdx = i;
                    else if (name == "InnerGarmentB") innerBIdx = i;
                    else if (name == "OuterCoat") outerIdx = i;
                }
                Assert.That(innerAIdx, Is.GreaterThanOrEqualTo(0));
                Assert.That(innerBIdx, Is.GreaterThanOrEqualTo(0));
                Assert.That(outerIdx, Is.GreaterThanOrEqualTo(0));

                inspector = UnityEditor.Editor.CreateEditor(comp);
                var edType = inspector.GetType();
                const BindingFlags inst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                const BindingFlags stat = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

                var outerR = outerGo.GetComponent<Renderer>();
                var innerAR = innerAGo.GetComponent<Renderer>();
                var innerBR = innerBGo.GetComponent<Renderer>();
                var initialLimits = LayerProximityProtection.Calculate(
                    new[] { innerAR, innerBR, outerR }, new[] { innerAMesh, innerBMesh, outerMesh }, new[] { false, false, true })[2];
                Assert.IsNotNull(initialLimits);
                var initialFaQemInputs = FaQemInputs.Normalize(new FaQemInputs(null, initialLimits, null));

                var captureMethod = edType.GetMethod("CaptureAllocations", inst)!;
                var unchangedMethod = edType.GetMethod("IsBuildEntryUnchanged", inst)!;
                var getEditableMethod = edType.GetMethod("TryGetOrCreateEditableMesh", inst)!;

                var snapBefore = captureMethod.Invoke(inspector, null)!;
                var initialSet = new MeasuredMeshSet
                {
                    Settings = (string)snapBefore.GetType().GetField("Settings")!.GetValue(snapBefore)!,
                    InputRevision = (int)edType.GetField("meshInputRevision", stat)!.GetValue(null)!,
                    ExternalInputRevision = (int)edType.GetField("externalInputRevision", stat)!.GetValue(null)!,
                    EntrySettings = (string[])snapBefore.GetType().GetField("EntrySettings")!.GetValue(snapBefore)!,
                };
                var outerSourceCopy = Object.Instantiate(outerMesh);
                outerSourceCopy.hideFlags = HideFlags.HideAndDontSave;
                var outerOpts = comp.Entries[outerIdx].Options;
                initialSet.Meshes[outerIdx] = new MeasuredMeshResponse(
                    outerIdx, outerMesh.triangles.Length / 3, 260, 260,
                    count =>
                    {
                        var dest = new Mesh();
                        try
                        {
                            var tgt = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = count };
                            MeshSimplifier.SimplifyWithReportInternal(outerSourceCopy, tgt, outerOpts, null, dest, null, true, initialFaQemInputs);
                            return dest.triangles.Length / 3;
                        }
                        finally { Object.DestroyImmediate(dest); }
                    },
                    outerSourceCopy,
                    null,
                    null,
                    () => MeshSimplifier.MeasureFaQemCounts(outerSourceCopy, 0, outerOpts, null, null, true, initialFaQemInputs),
                    null,
                    cutPrepared: false,
                    rendererInstanceId: outerR.GetInstanceID(),
                    sourceMeshInstanceId: outerMesh.GetInstanceID(),
                    rendererReferencePath: comp.Entries[outerIdx].RendererObjectReference.referencePath ?? string.Empty,
                    sourceMeshRevision: SourceMeshRevision.Capture(outerMesh),
                    sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(outerMesh));
                edType.GetField("measuredMeshes", inst)!.SetValue(inspector, initialSet);

                Assert.IsTrue((bool)unchangedMethod.Invoke(inspector, new object?[] { outerIdx, snapBefore, false, null })!,
                    "OuterCoat should match its fresh build analysis before sibling edits.");

                var argsBefore = new object?[] { outerIdx, snapBefore, null };
                Assert.IsTrue((bool)getEditableMethod.Invoke(inspector, argsBefore)!);
                var measuredBefore = (MeasuredMeshResponse)argsBefore[2]!;
                var floorBoth = measuredBefore.Measure(80);

                // Step 2: Disable InnerA -> invalidates build entry, creates cached on-demand response #1 (constrained by InnerB at 1.2 mm).
                comp.Entries[innerAIdx].DisableProtections = true;
                var snapOnlyB = captureMethod.Invoke(inspector, null)!;
                Assert.IsFalse((bool)unchangedMethod.Invoke(inspector, new object?[] { outerIdx, snapOnlyB, false, null })!,
                    "Changing InnerA DisableProtections must invalidate OuterCoat's build entry.");
                var argsOnlyB = new object?[] { outerIdx, snapOnlyB, null };
                Assert.IsTrue((bool)getEditableMethod.Invoke(inspector, argsOnlyB)!);
                var measuredOnlyB = (MeasuredMeshResponse)argsOnlyB[2]!;
                var floorOnlyB = measuredOnlyB.Measure(80);
                Assert.That(floorOnlyB, Is.LessThan(floorBoth),
                    "Disabling tighter InnerA must drop OuterCoat's floor from 0.4 mm to 1.2 mm constraint.");

                // Step 3: Also disable InnerB -> must invalidate the CACHED ON-DEMAND response #1 and create response #2 (unconstrained)!
                comp.Entries[innerBIdx].DisableProtections = true;
                var snapNone = captureMethod.Invoke(inspector, null)!;
                var argsNone = new object?[] { outerIdx, snapNone, null };
                Assert.IsTrue((bool)getEditableMethod.Invoke(inspector, argsNone)!);
                var measuredNone = (MeasuredMeshResponse)argsNone[2]!;
                Assert.AreNotSame(measuredOnlyB, measuredNone,
                    "Disabling a second sibling obstacle must invalidate and replace the cached on-demand MeasuredMeshResponse.");
                var floorNone = measuredNone.Measure(80);
                Assert.That(floorNone, Is.LessThan(floorOnlyB),
                    "Once both inner obstacles disable protections, OuterCoat's recomputed on-demand floor must drop further.");
            }
            finally
            {
                previewToggle.SetWithoutNotify(oldPreviewEnabled);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(previewScene);
                Object.DestroyImmediate(innerAMesh);
                Object.DestroyImmediate(innerBMesh);
                Object.DestroyImmediate(outerMesh);
            }
        }

        [Test]
        public async Task PreviewRefreshInvalidatesAndDropsLimitsWhenRendererMaterialRenamedToHair()
        {
            var innerMesh = BuildCurvedShell("PrevInner", 32, 16, 0f, 0.06f);
            var outerMesh = BuildCurvedShell("PrevOuter", 28, 14, 0.0005f);
            var mat = new Material(Shader.Find("Standard")) { name = "ClothMat" };
            var previewScene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            var avatar = new GameObject("PreviewHairRenameAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, previewScene);
            var previewToggle = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var oldPreviewEnabled = previewToggle.Value;
            var nodes = new List<nadena.dev.ndmf.preview.IRenderFilterNode>();
            Renderer? innerR = null;
            Renderer? outerR = null;
            try
            {
                previewToggle.SetWithoutNotify(true);

                var innerGo = new GameObject("InnerLayer");
                innerGo.transform.SetParent(avatar.transform, false);
                innerGo.AddComponent<MeshFilter>().sharedMesh = innerMesh;
                innerR = innerGo.AddComponent<MeshRenderer>();

                var outerGo = new GameObject("OuterLayer");
                outerGo.transform.SetParent(avatar.transform, false);
                outerGo.AddComponent<MeshFilter>().sharedMesh = outerMesh;
                outerR = outerGo.AddComponent<MeshRenderer>();
                outerR.sharedMaterial = mat;
                // Keep OuterLayer already excluded from activeObstacles (enabled=false) so activeObstacles stays identical
                // across the Cloth->Hair transition, specifically exercising the CoversRequiredMask / needLayerMask reuse gate.
                outerR.enabled = false;

                var settingsGo = new GameObject("Settings");
                settingsGo.transform.SetParent(avatar.transform, false);
                var comp = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                comp.AutoAdjustEnabled = false;
                comp.AvoidLayerClipping = true;
                comp.RefreshEntries();
                var outerIdx = -1;
                for (var i = 0; i < comp.Entries.Count; i++)
                {
                    var e = comp.Entries[i];
                    e.Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                    var opts = MeshSimplifierOptions.Default;
                    opts.FaQem.MaxSurfaceDeviation = 0.004f;
                    e.Options = opts;
                    e.TargetTriangleCount = 120;
                    if (e.RendererObjectReference.Get(comp) == outerGo) outerIdx = i;
                }
                Assert.That(outerIdx, Is.GreaterThanOrEqualTo(0));

                var filter = new Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview();
                var pairs = new[] { (innerR, innerR), (outerR, outerR) };
                var group = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.CreateRenderGroup(outerR, comp, outerIdx);

                var ctx1 = new nadena.dev.ndmf.preview.ComputeContext("Initial cloth preview");
                var node1 = await ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(group, pairs, ctx1);
                nodes.Add(node1);
                node1.OnFrameGroup();
                Assert.IsFalse(ctx1.IsInvalidated);
                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(comp, outerIdx, out var respBefore));
                var floorBefore = respBefore.Measure(80);

                // Rename the shared material in-place (same reference!) and pump NDMF's PropertyMonitor.
                mat.name = "Hair_Mat";
                var ndmfAsm = typeof(nadena.dev.ndmf.preview.ComputeContext).Assembly;
                var owType = ndmfAsm.GetType("nadena.dev.ndmf.cs.ObjectWatcher")!;
                var pmType = ndmfAsm.GetType("nadena.dev.ndmf.cs.PropertyMonitor")!;
                var owInst = owType.GetProperty("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                FieldInfo? pmField = null;
                foreach (var f in owType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (f.FieldType == pmType) { pmField = f; break; }
                }
                Assert.IsNotNull(pmField);
                var pm = pmField!.GetValue(owInst)!;
                var isEnabledProp = pmType.GetProperty("IsEnabled", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                var prevPmEnabled = isEnabledProp != null && (bool)isEnabledProp.GetValue(pm)!;
                try
                {
                    if (isEnabledProp != null && !prevPmEnabled) isEnabledProp.SetValue(pm, true);
                    var checkResult = pmType.GetMethod("CheckAllObjects", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(pm, null);
                    if (checkResult is Task checkTask) await checkTask;
                }
                finally
                {
                    if (isEnabledProp != null && !prevPmEnabled) isEnabledProp.SetValue(pm, false);
                }
                nadena.dev.ndmf.preview.ComputeContext.FlushInvalidates();
                Assert.IsTrue(ctx1.IsInvalidated,
                    "Renaming the renderer's shared material to a Hair name must invalidate the preview ComputeContext.");

                var ctx2 = new nadena.dev.ndmf.preview.ComputeContext("Renamed to hair material preview");
                var node2 = await node1.Refresh(pairs, ctx2, 0);
                nodes.Add(node2);
                node2.OnFrameGroup();
                node1.Dispose();

                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(comp, outerIdx, out var respAfter));
                var floorAfter = respAfter.Measure(80);
                Assert.That(floorAfter, Is.LessThan(floorBefore),
                    "Renaming OuterLayer's material to Hair must drop its cached proximity limits even when activeObstacles is unchanged.");
            }
            finally
            {
                foreach (var n in nodes) n?.Dispose();
                if (innerR != null) Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache.Remove(innerR);
                if (outerR != null) Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache.Remove(outerR);
                previewToggle.SetWithoutNotify(oldPreviewEnabled);
                Object.DestroyImmediate(avatar);
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(previewScene);
                Object.DestroyImmediate(mat);
                Object.DestroyImmediate(innerMesh);
                Object.DestroyImmediate(outerMesh);
            }
        }
    }
}
#endif
