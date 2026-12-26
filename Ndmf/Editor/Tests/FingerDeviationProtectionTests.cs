#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public class FingerDeviationProtectionTests
    {
        private static (GameObject Root, Avatar Avatar, Dictionary<string, Transform> Bones) CreateSyntheticHumanoidWithFingers()
        {
            var root = new GameObject("FingerDeviationTestAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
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
            var lHand = MakeBone("LeftHand", lLowerArm, new Vector3(-0.24f, 0f, 0f));
            var lIdxProx = MakeBone("Left Index Proximal", lHand, new Vector3(-0.06f, 0f, 0f));
            var lIdxInt = MakeBone("Left Index Intermediate", lIdxProx, new Vector3(-0.022f, 0f, 0f));
            MakeBone("Left Index Distal", lIdxInt, new Vector3(-0.018f, 0f, 0f));

            var rUpperArm = MakeBone("RightUpperArm", chest, new Vector3(0.16f, 0.12f, 0f));
            var rLowerArm = MakeBone("RightLowerArm", rUpperArm, new Vector3(0.26f, 0f, 0f));
            var rHand = MakeBone("RightHand", rLowerArm, new Vector3(0.24f, 0f, 0f));
            var rIdxProx = MakeBone("Right Index Proximal", rHand, new Vector3(0.06f, 0f, 0f));
            var rIdxInt = MakeBone("Right Index Intermediate", rIdxProx, new Vector3(0.022f, 0f, 0f));
            MakeBone("Right Index Distal", rIdxInt, new Vector3(0.018f, 0f, 0f));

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

            var humanNames = new[]
            {
                "Hips", "Spine", "Chest", "Neck", "Head",
                "LeftUpperArm", "LeftLowerArm", "LeftHand",
                "Left Index Proximal", "Left Index Intermediate", "Left Index Distal",
                "RightUpperArm", "RightLowerArm", "RightHand",
                "Right Index Proximal", "Right Index Intermediate", "Right Index Distal",
                "LeftUpperLeg", "LeftLowerLeg", "LeftFoot",
                "RightUpperLeg", "RightLowerLeg", "RightFoot",
            };
            var humanBones = new HumanBone[humanNames.Length];
            for (var i = 0; i < humanNames.Length; i++)
            {
                humanBones[i] = new HumanBone
                {
                    boneName = humanNames[i],
                    humanName = humanNames[i],
                    limit = new HumanLimit { useDefaultValues = true },
                };
            }

            var desc = new HumanDescription
            {
                skeleton = skeleton.ToArray(),
                human = humanBones,
                armStretch = 0.05f,
                legStretch = 0.05f,
                upperArmTwist = 0.5f,
                lowerArmTwist = 0.5f,
                upperLegTwist = 0.5f,
                lowerLegTwist = 0.5f,
                feetSpacing = 0f,
                hasTranslationDoF = false,
            };

            var avatar = AvatarBuilder.BuildHumanAvatar(root, desc);
            avatar.name = "FingerTestHumanoidAvatar";
            var animator = root.AddComponent<Animator>();
            animator.avatar = avatar;
            return (root, avatar, bones);
        }

        /// <summary>
        /// Builds a full-body-scale (~1.5 m diagonal) skinned mesh containing a torso cylinder
        /// (weighted to Chest, bone 0) and a slender fingertip capsule/cylinder (weighted to Left Index Distal, bone 1).
        /// </summary>
        private static (Mesh Mesh, int TorsoVertexCount, int FingerVertexCount) BuildBodyWithSlenderFingerMesh(
            Transform meshTransform,
            Transform chest,
            Transform fingerTip,
            bool makeNonReadable = false)
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var weights = new List<BoneWeight>();
            var tris = new List<int>();

            void AddCylinder(Vector3 centerWorld, Vector3 axisWorld, Vector3 radialA, Vector3 radialB,
                float length, float radius, int rings, int sides, int boneIndex, bool capEnd)
            {
                var baseVertex = verts.Count;
                for (var r = 0; r < rings; r++)
                {
                    var t = (float)r / (rings - 1);
                    // Taper the last 2 rings slightly like a rounded fingertip
                    var rad = capEnd && r == rings - 1 ? radius * 0.25f : (capEnd && r == rings - 2 ? radius * 0.72f : radius);
                    var posOnAxis = centerWorld + axisWorld * ((t - 0.5f) * length);
                    for (var s = 0; s < sides; s++)
                    {
                        var ang = (float)s / sides * Mathf.PI * 2f;
                        var world = posOnAxis + (radialA * Mathf.Cos(ang) + radialB * Mathf.Sin(ang)) * rad;
                        verts.Add(meshTransform.InverseTransformPoint(world));
                        uvs.Add(new Vector2((float)s / sides, t));
                        weights.Add(new BoneWeight { boneIndex0 = boneIndex, weight0 = 1f });
                    }
                }
                for (var r = 0; r < rings - 1; r++)
                {
                    for (var s = 0; s < sides; s++)
                    {
                        var sn = (s + 1) % sides;
                        var a = baseVertex + r * sides + s;
                        var b = baseVertex + r * sides + sn;
                        var c = baseVertex + (r + 1) * sides + s;
                        var d = baseVertex + (r + 1) * sides + sn;
                        tris.Add(a); tris.Add(c); tris.Add(b);
                        tris.Add(b); tris.Add(c); tris.Add(d);
                    }
                }
            }

            // Full-body-scale torso (1.4 m tall, 0.16 m radius) -> bone 0 (Chest)
            AddCylinder(chest.position + new Vector3(0f, -0.35f, 0f), Vector3.up, Vector3.right, Vector3.forward,
                length: 1.40f, radius: 0.16f, rings: 12, sides: 16, boneIndex: 0, capEnd: false);
            var torsoCount = verts.Count;

            // Slender fingertip cylinder (5 cm long, 4.5 mm radius) -> bone 1 (Left Index Distal)
            AddCylinder(fingerTip.position, Vector3.left, Vector3.up, Vector3.forward,
                length: 0.05f, radius: 0.0045f, rings: 10, sides: 14, boneIndex: 1, capEnd: true);
            var fingerCount = verts.Count - torsoCount;

            var mesh = new Mesh { name = "BodyWithFinger" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.boneWeights = weights.ToArray();
            mesh.bindposes = new[]
            {
                chest.worldToLocalMatrix * meshTransform.localToWorldMatrix,
                fingerTip.worldToLocalMatrix * meshTransform.localToWorldMatrix,
            };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            if (makeNonReadable) mesh.UploadMeshData(true);
            return (mesh, torsoCount, fingerCount);
        }

        private static MeshSimplifierOptions MakeResolvedBodyOptions(float maxSurfaceDeviation = 0.002f)
        {
            var opts = MeshSimplifierOptions.ExtremeAvatar;
            opts.SkinningProtection.Enabled = true;
            opts.SkinningProtection.Policy = SkinningProtectionPolicy.AutoDeforming;
            opts.FaQem.MaxSurfaceDeviation = maxSurfaceDeviation;
            return opts;
        }

        [Test]
        public void CalculateConstrainsOnlyFingerVerticesAndRespectsOptionGuards()
        {
            var (root, avatar, bones) = CreateSyntheticHumanoidWithFingers();
            Mesh? mesh = null;
            try
            {
                var bodyGo = new GameObject("BodyMesh");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                var built = BuildBodyWithSlenderFingerMesh(
                    bodyGo.transform, bones["Chest"], bones["Left Index Distal"]);
                mesh = built.Mesh;
                var torsoCount = built.TorsoVertexCount;
                var fingerCount = built.FingerVertexCount;
                smr.sharedMesh = mesh;
                smr.bones = new[] { bones["Chest"], bones["Left Index Distal"] };

                var opts = MakeResolvedBodyOptions(0.002f);
                var limits = FingerDeviationProtection.Calculate(root, smr, mesh, opts);
                Assert.IsNotNull(limits, "Full-body mesh with finger vertices must receive per-vertex finger deviation limits.");
                Assert.AreEqual(fingerCount, limits!.ConstrainedCount);
                for (var v = 0; v < torsoCount; v++)
                    Assert.IsTrue(float.IsPositiveInfinity(limits[v]), $"Torso vertex {v} must remain unconstrained.");
                for (var v = torsoCount; v < torsoCount + fingerCount; v++)
                {
                    Assert.That(limits[v], Is.GreaterThan(0f).And.LessThan(opts.FaQem.Effective.MaxSurfaceDeviation),
                        $"Finger vertex {v} cap must be strictly tighter than body MaxSurfaceDeviation.");
                }

                // Respects AllowUnsafeGeometry (DisableProtections)
                var unsafeOpts = opts;
                unsafeOpts.AllowUnsafeGeometry = true;
                Assert.IsNull(FingerDeviationProtection.Calculate(root, smr, mesh, unsafeOpts));

                // Respects SkinningProtection disabled
                var noSkinOpts = opts;
                noSkinOpts.SkinningProtection.Enabled = false;
                Assert.IsNull(FingerDeviationProtection.Calculate(root, smr, mesh, noSkinOpts));

                // Respects MaxSurfaceDeviation == 0
                var noDevOpts = opts;
                noDevOpts.FaQem.MaxSurfaceDeviation = 0f;
                Assert.IsNull(FingerDeviationProtection.Calculate(root, smr, mesh, noDevOpts));

                // Respects PreserveHairStrands
                var hairOpts = opts;
                hairOpts.FaQem.PreserveHairStrands = true;
                Assert.IsNull(FingerDeviationProtection.Calculate(root, smr, mesh, hairOpts));

                // Returns null when global MaxSurfaceDeviation is already tighter than finger cap
                var alreadyTightOpts = opts;
                alreadyTightOpts.FaQem.MaxSurfaceDeviation = 0.00005f;
                Assert.IsNull(FingerDeviationProtection.Calculate(root, smr, mesh, alreadyTightOpts));
            }
            finally
            {
                if (mesh != null) Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(avatar);
            }
        }

        [Test]
        public void CalculateIsRotationAndTranslationInvariantAndSupportsNonReadableMeshes()
        {
            var (root, avatar, bones) = CreateSyntheticHumanoidWithFingers();
            Mesh? readableMesh = null;
            Mesh? nonReadableMesh = null;
            try
            {
                var bodyGo = new GameObject("BodyMesh");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                (readableMesh, _, _) = BuildBodyWithSlenderFingerMesh(
                    bodyGo.transform, bones["Chest"], bones["Left Index Distal"], makeNonReadable: false);
                (nonReadableMesh, _, _) = BuildBodyWithSlenderFingerMesh(
                    bodyGo.transform, bones["Chest"], bones["Left Index Distal"], makeNonReadable: true);
                Assert.IsFalse(nonReadableMesh.isReadable);

                smr.sharedMesh = readableMesh;
                smr.bones = new[] { bones["Chest"], bones["Left Index Distal"] };
                var opts = MakeResolvedBodyOptions(0.002f);

                var baseline = FingerDeviationProtection.Calculate(root, smr, readableMesh, opts);
                Assert.IsNotNull(baseline);

                // Move and rotate the avatar arbitrarily in world space -> limits must remain bit-for-bit equal.
                root.transform.position = new Vector3(12.34f, -5.67f, 8.9f);
                root.transform.rotation = Quaternion.Euler(27f, 133f, -41f);
                var moved = FingerDeviationProtection.Calculate(root, smr, readableMesh, opts);
                Assert.AreEqual(baseline, moved, "Per-vertex finger deviation caps must be invariant to world translation/rotation.");

                // Non-Read/Write mesh must produce identical limits.
                smr.sharedMesh = nonReadableMesh;
                var nonReadableLimits = FingerDeviationProtection.Calculate(root, smr, nonReadableMesh, opts);
                Assert.AreEqual(baseline, nonReadableLimits, "Non-Read/Write mesh must produce identical finger deviation caps.");
            }
            finally
            {
                if (readableMesh != null) Object.DestroyImmediate(readableMesh);
                if (nonReadableMesh != null) Object.DestroyImmediate(nonReadableMesh);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(avatar);
            }
        }

        [Test]
        public void CalculateMapsModularAvatarMergedClothingFingerBones()
        {
            var (root, avatar, bones) = CreateSyntheticHumanoidWithFingers();
            Mesh? mesh = null;
            try
            {
                var outfitRoot = new GameObject("GloveOutfit");
                outfitRoot.transform.SetParent(root.transform, false);
                var outfitArm = new GameObject("Armature");
                outfitArm.transform.SetParent(outfitRoot.transform, false);
                var merge = outfitArm.AddComponent<ModularAvatarMergeArmature>();
                merge.mergeTarget.Set(bones["Armature"].gameObject);

                var oHips = new GameObject("Hips"); oHips.transform.SetParent(outfitArm.transform, false);
                var oSpine = new GameObject("Spine"); oSpine.transform.SetParent(oHips.transform, false);
                var oChest = new GameObject("Chest"); oChest.transform.SetParent(oSpine.transform, false);
                oChest.transform.position = bones["Chest"].position;
                var oLArm = new GameObject("LeftUpperArm"); oLArm.transform.SetParent(oChest.transform, false);
                var oLFore = new GameObject("LeftLowerArm"); oLFore.transform.SetParent(oLArm.transform, false);
                var oLHand = new GameObject("LeftHand"); oLHand.transform.SetParent(oLFore.transform, false);
                var oLIdxP = new GameObject("Left Index Proximal"); oLIdxP.transform.SetParent(oLHand.transform, false);
                var oLIdxI = new GameObject("Left Index Intermediate"); oLIdxI.transform.SetParent(oLIdxP.transform, false);
                var oLIdxD = new GameObject("Left Index Distal"); oLIdxD.transform.SetParent(oLIdxI.transform, false);
                oLIdxD.transform.position = bones["Left Index Distal"].position;

                var gloveGo = new GameObject("GloveMesh");
                gloveGo.transform.SetParent(outfitRoot.transform, false);
                var smr = gloveGo.AddComponent<SkinnedMeshRenderer>();
                var built = BuildBodyWithSlenderFingerMesh(
                    gloveGo.transform, oChest.transform, oLIdxD.transform);
                mesh = built.Mesh;
                var fingerCount = built.FingerVertexCount;
                smr.sharedMesh = mesh;
                smr.bones = new[] { oChest.transform, oLIdxD.transform };

                var limits = FingerDeviationProtection.Calculate(root, smr, mesh, MakeResolvedBodyOptions(0.002f));
                Assert.IsNotNull(limits, "MA MergeArmature finger bones must resolve to humanoid finger bones.");
                Assert.AreEqual(fingerCount, limits!.ConstrainedCount);
            }
            finally
            {
                if (mesh != null) Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(avatar);
            }
        }

        [Test]
        public void CalculateSkipsLongSleeveSweaterWithSmallProximalCuffOverlap()
        {
            var (root, avatar, bones) = CreateSyntheticHumanoidWithFingers();
            Mesh? sweaterMesh = null;
            try
            {
                var sweaterGo = new GameObject("OversizedKnitSweater");
                sweaterGo.transform.SetParent(root.transform, false);
                var smr = sweaterGo.AddComponent<SkinnedMeshRenderer>();

                // Large sweater (~1000 verts on Chest/Arms) + tiny 30-vert cuff touching Left Index Proximal (3% < 12%, no Distal, not anatomical body).
                var verts = new List<Vector3>();
                var weights = new List<BoneWeight>();
                var tris = new List<int>();
                for (var i = 0; i < 970; i++)
                {
                    var angle = (float)i / 970f * Mathf.PI * 2f;
                    verts.Add(new Vector3(Mathf.Cos(angle) * 0.25f, 0.7f + (i % 20) * 0.03f, Mathf.Sin(angle) * 0.25f));
                    weights.Add(new BoneWeight { boneIndex0 = 0, weight0 = 1f });
                }
                for (var i = 0; i < 30; i++)
                {
                    var angle = (float)i / 30f * Mathf.PI * 2f;
                    verts.Add(bones["Left Index Proximal"].position + new Vector3(0f, Mathf.Cos(angle) * 0.02f, Mathf.Sin(angle) * 0.02f));
                    weights.Add(new BoneWeight { boneIndex0 = 1, weight0 = 1f });
                }
                for (var i = 0; i < verts.Count - 2; i += 3)
                {
                    tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
                }

                sweaterMesh = new Mesh { name = "Sweater" };
                sweaterMesh.SetVertices(verts);
                sweaterMesh.SetTriangles(tris, 0);
                sweaterMesh.boneWeights = weights.ToArray();
                sweaterMesh.bindposes = new[]
                {
                    bones["Chest"].worldToLocalMatrix * sweaterGo.transform.localToWorldMatrix,
                    bones["Left Index Proximal"].worldToLocalMatrix * sweaterGo.transform.localToWorldMatrix,
                };
                sweaterMesh.RecalculateBounds();
                smr.sharedMesh = sweaterMesh;
                smr.bones = new[] { bones["Chest"], bones["Left Index Proximal"] };

                var limits = FingerDeviationProtection.Calculate(root, smr, sweaterMesh, MakeResolvedBodyOptions(0.002f));
                Assert.IsNull(limits, "Long-sleeve sweater with small proximal cuff overlap must not receive tight finger caps.");
            }
            finally
            {
                if (sweaterMesh != null) Object.DestroyImmediate(sweaterMesh);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(avatar);
            }
        }

        [Test]
        public void NdmfBuildPreservesSlenderFingersInsideFullBodyMeshAtLooseBodyDeviation()
        {
            var (root, avatar, bones) = CreateSyntheticHumanoidWithFingers();
            Mesh? srcMesh = null;
            GameObject? built = null;
            try
            {
                var bodyGo = new GameObject("Luchika_Body");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                (srcMesh, _, _) = BuildBodyWithSlenderFingerMesh(
                    bodyGo.transform, bones["Chest"], bones["Left Index Distal"]);
                smr.sharedMesh = srcMesh;
                smr.bones = new[] { bones["Chest"], bones["Left Index Distal"] };

                // Baseline without finger deviation protection (simulating pre-fix behavior at body msd=0.002)
                var rawOptions = MakeResolvedBodyOptions(0.002f);
                var unguardedOut = new Mesh();
                try
                {
                    var target = new MeshSimplificationTarget
                    {
                        Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                        Value = 60,
                    };
                    MeshSimplifier.Simplify(srcMesh, target, rawOptions, null, unguardedOut);

                    // Real NDMF build via MeshiaCascadingAvatarMeshSimplifier
                    var simplifierGo = new GameObject("Meshia Kai Avatar Mesh Simplifier");
                    simplifierGo.transform.SetParent(root.transform, false);
                    var cascading = simplifierGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                    var entry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(smr)
                    {
                        Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem,
                        TargetTriangleCount = 60,
                        Enabled = true,
                        Options = rawOptions,
                    };
                    cascading.Entries.Add(entry);

                    built = Object.Instantiate(root);
                    built.name = "FingerBuildTestClone";
                    built.SetActive(true);
#if ENABLE_NDMF_PLATFORM
                    AvatarProcessor.ProcessAvatar(built, nadena.dev.ndmf.platform.GenericPlatform.Instance);
#else
                    AvatarProcessor.ProcessAvatar(built);
#endif

                    var builtSmr = built.transform.Find("Luchika_Body")!.GetComponent<SkinnedMeshRenderer>();
                    var builtMesh = builtSmr.sharedMesh;
                    Assert.IsNotNull(builtMesh);

                    int CountFingerTris(Mesh m)
                    {
                        var tris = m.triangles;
                        var bws = m.boneWeights;
                        var count = 0;
                        for (var t = 0; t < tris.Length; t += 3)
                        {
                            if ((bws[tris[t]].boneIndex0 == 1 && bws[tris[t]].weight0 > 0.5f) ||
                                (bws[tris[t + 1]].boneIndex0 == 1 && bws[tris[t + 1]].weight0 > 0.5f) ||
                                (bws[tris[t + 2]].boneIndex0 == 1 && bws[tris[t + 2]].weight0 > 0.5f))
                                count++;
                        }
                        return count;
                    }

                    int CountTorsoTris(Mesh m) => (m.triangles.Length / 3) - CountFingerTris(m);

                    var srcFingerTris = CountFingerTris(srcMesh);
                    var srcTorsoTris = CountTorsoTris(srcMesh);
                    var unguardedFingerTris = CountFingerTris(unguardedOut);
                    var builtFingerTris = CountFingerTris(builtMesh);
                    var builtTorsoTris = CountTorsoTris(builtMesh);

                    Assert.That(builtFingerTris, Is.GreaterThan(unguardedFingerTris),
                        $"NDMF build finger cap must retain more finger geometry than unguarded body simplification (src={srcFingerTris}, unguarded={unguardedFingerTris}, built={builtFingerTris}).");
                    Assert.That(builtTorsoTris, Is.LessThan(srcTorsoTris / 2),
                        $"Torso must still simplify freely while fingers stay protected (srcTorso={srcTorsoTris}, builtTorso={builtTorsoTris}).");
                }
                finally
                {
                    Object.DestroyImmediate(unguardedOut);
                }
            }
            finally
            {
                if (built != null) Object.DestroyImmediate(built);
                if (srcMesh != null && !UnityEditor.AssetDatabase.Contains(srcMesh)) Object.DestroyImmediate(srcMesh);
                Object.DestroyImmediate(root);
                if (avatar != null && !UnityEditor.AssetDatabase.Contains(avatar)) Object.DestroyImmediate(avatar);
            }
        }

        [Test]
        public void ResolveFingerMaxDeviationMetersIsTranslationInvariantAt20mmBoundary()
        {
            var (root, avatar, bones) = CreateSyntheticHumanoidWithFingers();
            Mesh? mesh = null;
            try
            {
                // Set exact 20 mm finger segments (where float32 world subtraction previously fell from 0.25mm to 0.24mm at x=1m/100m).
                var idxProx = bones["Left Index Proximal"];
                var idxInter = bones["Left Index Intermediate"];
                var idxDist = bones["Left Index Distal"];
                idxInter.localPosition = new Vector3(0.020f, 0f, 0f);
                idxDist.localPosition = new Vector3(0.020f, 0f, 0f);

                var bodyGo = new GameObject("Body20mm");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                (mesh, _, _) = BuildBodyWithSlenderFingerMesh(bodyGo.transform, bones["Chest"], idxDist, makeNonReadable: false);
                smr.sharedMesh = mesh;
                smr.bones = new[] { bones["Chest"], idxDist };
                var opts = MakeResolvedBodyOptions(0.002f);

                var animator = root.GetComponent<Animator>();
                var baseCap = FingerDeviationProtection.ResolveFingerMaxDeviationMeters(animator);
                var baseLimits = FingerDeviationProtection.Calculate(root, smr, mesh, opts);
                Assert.AreEqual(0.00025f, baseCap, 1e-7f);
                Assert.IsNotNull(baseLimits);

                foreach (var tx in new[] { 1f, 100f, 1000f })
                {
                    root.transform.position = new Vector3(tx, -tx * 0.5f, tx * 0.25f);
                    var movedCap = FingerDeviationProtection.ResolveFingerMaxDeviationMeters(animator);
                    var movedLimits = FingerDeviationProtection.Calculate(root, smr, mesh, opts);
                    Assert.AreEqual(baseCap, movedCap, 1e-7f, $"Finger world cap drifted at world X={tx}m.");
                    Assert.AreEqual(baseLimits, movedLimits, $"PerVertexDeviationLimits drifted at world X={tx}m.");
                }
            }
            finally
            {
                if (mesh != null) Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(avatar);
            }
        }

        [Test]
        public void MixedHandAndFingerWeightsHonorCompensatingHandScaleAndInvalidateSignatures()
        {
            var (root, avatar, bones) = CreateSyntheticHumanoidWithFingers();
            Mesh? mesh = null;
            try
            {
                var hand = bones["LeftHand"];
                var idxProx = bones["Left Index Proximal"];
                var idxDist = bones["Left Index Distal"];

                var bodyGo = new GameObject("KnuckleMixBody");
                bodyGo.transform.SetParent(root.transform, false);
                var smr = bodyGo.AddComponent<SkinnedMeshRenderer>();
                (mesh, _, _) = BuildBodyWithSlenderFingerMesh(bodyGo.transform, bones["Chest"], idxDist, makeNonReadable: false);

                // Retarget bindposes and assign vertex 0 (torso) to Chest, finger vertices to a mixed 75% Hand / 25% Finger blend.
                var smrBones = new[] { bones["Chest"], hand, idxProx, idxDist };
                var bindposes = new Matrix4x4[smrBones.Length];
                for (var b = 0; b < smrBones.Length; b++)
                    bindposes[b] = smrBones[b].worldToLocalMatrix * bodyGo.transform.localToWorldMatrix;
                mesh.bindposes = bindposes;
                var weights = mesh.boneWeights;
                var knuckleVert = -1;
                for (var i = 0; i < weights.Length; i++)
                {
                    if (weights[i].boneIndex0 == 1)
                    {
                        if (knuckleVert < 0)
                        {
                            knuckleVert = i;
                            weights[i] = new BoneWeight { boneIndex0 = 1, weight0 = 0.75f, boneIndex1 = 2, weight1 = 0.25f };
                        }
                        else
                        {
                            weights[i] = new BoneWeight { boneIndex0 = 3, weight0 = 1f };
                        }
                    }
                }
                mesh.boneWeights = weights;
                smr.bones = smrBones;
                smr.sharedMesh = mesh;
                Assert.GreaterOrEqual(knuckleVert, 0);

                var opts = MakeResolvedBodyOptions(0.002f);
                var unitLimits = FingerDeviationProtection.Calculate(root, smr, mesh, opts);
                Assert.IsNotNull(unitLimits);
                var unitKnuckleCap = unitLimits![knuckleVert];

                // Scale Hand by 2x while compensating Index Proximal by 0.5x so finger bone has scale 1.0
                // but the 75% Hand / 25% Finger vertex has effective blended scale 1.75x!
                var sigAvatarBefore = FingerDeviationProtection.ComputeAvatarDependencySignature(root);
                var sigRendererBefore = FingerDeviationProtection.ComputeRendererDependencySignature(smr);
                hand.localScale = Vector3.one * 2f;
                idxProx.localScale = Vector3.one * 0.5f;
                var scaledLimits = FingerDeviationProtection.Calculate(root, smr, mesh, opts);
                Assert.IsNotNull(scaledLimits);
                var scaledKnuckleCap = scaledLimits![knuckleVert];
                Assert.Less(scaledKnuckleCap, unitKnuckleCap * 0.75f,
                    $"Mixed 75% Hand (2x) / 25% Finger (1x) knuckle vertex must tighten normalized cap (unit={unitKnuckleCap:F6}, scaled={scaledKnuckleCap:F6}).");

                var sigRendererAfter = FingerDeviationProtection.ComputeRendererDependencySignature(smr);
                Assert.AreNotEqual(sigRendererBefore, sigRendererAfter,
                    "Renderer finger dependency signature must detect bone hierarchy scale changes.");

                // Changing finger segment length without changing root scale must invalidate avatar finger signature.
                bones["Left Index Intermediate"].localPosition *= 1.5f;
                var sigAvatarAfter = FingerDeviationProtection.ComputeAvatarDependencySignature(root);
                Assert.AreNotEqual(sigAvatarBefore, sigAvatarAfter,
                    "Avatar finger dependency signature must detect finger segment length changes.");

                // Unresolved ConservativeAvatar preset has Enabled=false + Policy=AutoDeforming -> MayApply must still return true.
                var conservative = MeshSimplifierOptions.ConservativeAvatar;
                Assert.IsFalse(conservative.SkinningProtection.Enabled);
                Assert.IsTrue(FingerDeviationProtection.MayApply(conservative),
                    "MayApply must treat unresolved AutoDeforming/Auto/On presets as finger-protection eligible.");

                // Sub-0.0001 bone scale changes that straddle a deviation quantization boundary must change renderer signature.
                hand.localScale = Vector3.one;
                idxProx.localScale = Vector3.one;
                idxDist.localScale = Vector3.one * 0.99996f;
                var sigSubLo = FingerDeviationProtection.ComputeRendererDependencySignature(smr);
                idxDist.localScale = Vector3.one * 1.00004f;
                var sigSubHi = FingerDeviationProtection.ComputeRendererDependencySignature(smr);
                Assert.AreNotEqual(sigSubLo, sigSubHi,
                    "Renderer finger dependency signature must hash full spectral-norm bits without 4-decimal rounding loss.");
            }
            finally
            {
                if (mesh != null) Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(avatar);
            }
        }
    }
}
#endif
