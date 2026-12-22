#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using System.Reflection;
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

                // 0.5 mm gap cap (~0.125 mm / diag) must be strictly tighter than 2.0 mm gap cap (~0.5 mm / diag).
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
            Action<GameObject, Renderer, Mesh, MeshSimplificationTarget, MeshSimplifierOptions, System.Collections.BitArray?, Mesh, FaQemCountProfile?, ProtectedVertexSelection?, FaQemInputs?> onMeasured =
                (root, renderer, _, _, _, _, _, _, _, inputs) =>
                {
                    if (renderer.name == "Hair_back" && root == avatarHairObs) capturedHairTarget = inputs;
                    if (renderer.name != "OuterCoat") return;
                    if (root == avatarHairObs) capturedHair = inputs;
                    else if (root == avatarDisabledObs) capturedDisabled = inputs;
                    else if (root == avatarProtectedObs) capturedProtected = inputs;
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
    }
}
#endif
