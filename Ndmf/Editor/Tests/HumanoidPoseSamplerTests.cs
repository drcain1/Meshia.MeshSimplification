#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using System.Reflection;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using nadena.dev.modular_avatar.core;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public class HumanoidPoseSamplerTests
    {
        private static (GameObject Root, Avatar Avatar, Dictionary<string, Transform> Bones) CreateSyntheticHumanoidAvatar()
        {
            var root = new GameObject("HumanoidPoseTestAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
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

            var desc = new HumanDescription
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
            };

            var avatar = AvatarBuilder.BuildHumanAvatar(root, desc);
            avatar.name = "SyntheticHumanoidAvatar";
            var animator = root.AddComponent<Animator>();
            animator.avatar = avatar;
            return (root, avatar, bones);
        }

        private static Mesh BuildArmSleeveMesh(Transform meshTransform, Transform upperArm, Transform lowerArm)
        {
            const int rings = 12;
            const int sides = 10;
            var cols = sides + 1;
            var verts = new Vector3[rings * cols];
            var weights = new BoneWeight[verts.Length];
            var tris = new int[(rings - 1) * sides * 6];
            var p0 = upperArm.position;
            var p1 = lowerArm.position;
            var dir = (p1 - p0).normalized;
            var len = Vector3.Distance(p0, p1) * 1.6f;

            for (var r = 0; r < rings; r++)
            {
                var t = (float)r / (rings - 1);
                var center = p0 + dir * (t * len);
                var blend = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - 0.35f) / 0.30f));
                for (var c = 0; c < cols; c++)
                {
                    var angle = c == sides ? 0f : (float)c / sides * Mathf.PI * 2f;
                    var world = center + new Vector3(0f, Mathf.Cos(angle) * 0.045f, Mathf.Sin(angle) * 0.045f);
                    var idx = r * cols + c;
                    verts[idx] = meshTransform.InverseTransformPoint(world);
                    weights[idx] = new BoneWeight
                    {
                        boneIndex0 = 0,
                        weight0 = 1f - blend,
                        boneIndex1 = 1,
                        weight1 = blend,
                    };
                }
            }
            var ti = 0;
            for (var r = 0; r < rings - 1; r++)
            {
                for (var c = 0; c < sides; c++)
                {
                    var a = r * cols + c;
                    var b = a + 1;
                    var d = a + cols;
                    var e = d + 1;
                    tris[ti++] = a; tris[ti++] = b; tris[ti++] = d;
                    tris[ti++] = b; tris[ti++] = e; tris[ti++] = d;
                }
            }

            var mesh = new Mesh { name = "ArmSleeve" };
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.boneWeights = weights;
            mesh.bindposes = new[]
            {
                upperArm.worldToLocalMatrix * meshTransform.localToWorldMatrix,
                lowerArm.worldToLocalMatrix * meshTransform.localToWorldMatrix,
            };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        [Test]
        public void CaptureSamplesTwoBentPosesSkipsRigidSingleBoneAndSuppressesHierarchyGuard()
        {
            var (root, avatar, bones) = CreateSyntheticHumanoidAvatar();
            Mesh? armMesh = null;
            Mesh? headPropMesh = null;
            try
            {
                var armGo = new GameObject("LeftSleeve");
                armGo.transform.SetParent(root.transform, false);
                armMesh = BuildArmSleeveMesh(armGo.transform, bones["LeftUpperArm"], bones["LeftLowerArm"]);
                var armSmr = armGo.AddComponent<SkinnedMeshRenderer>();
                armSmr.sharedMesh = armMesh;
                armSmr.bones = new[] { bones["LeftUpperArm"], bones["LeftLowerArm"] };

                var headGo = new GameObject("HeadAccessory");
                headGo.transform.SetParent(root.transform, false);
                headPropMesh = new Mesh { name = "HeadProp" };
                headPropMesh.vertices = new[] { Vector3.zero, Vector3.right * 0.05f, Vector3.up * 0.05f };
                headPropMesh.triangles = new[] { 0, 1, 2 };
                headPropMesh.boneWeights = new[]
                {
                    new BoneWeight { boneIndex0 = 0, weight0 = 1f },
                    new BoneWeight { boneIndex0 = 0, weight0 = 1f },
                    new BoneWeight { boneIndex0 = 0, weight0 = 1f },
                };
                headPropMesh.bindposes = new[] { bones["Head"].worldToLocalMatrix * headGo.transform.localToWorldMatrix };
                var headSmr = headGo.AddComponent<SkinnedMeshRenderer>();
                headSmr.sharedMesh = headPropMesh;
                headSmr.bones = new[] { bones["Head"] };

                var snapshot = HumanoidPoseSampler.Capture(root);
                Assert.AreEqual(0, MeshiaCascadingAvatarMeshSimplifierEditor.SuppressHierarchyChangeDepth,
                    "Hierarchy change suppression depth must be cleanly restored after sampling.");
                Assert.IsNotNull(snapshot, "Synthetic humanoid avatar should produce a valid RigSnapshot.");
                Assert.AreEqual(2, snapshot!.PoseCount);

                var rigidData = snapshot.BuildForRenderer(headSmr, headPropMesh);
                Assert.IsNull(rigidData, "Single-humanoid-bone rigid accessories must skip pose QEM with null.");

                var armData = snapshot.BuildForRenderer(armSmr, armMesh);
                Assert.IsNotNull(armData, "Multi-joint skinned sleeve must receive SampledPoseData.");
                Assert.AreEqual(2, armData!.PoseCount);
                Assert.AreEqual(2, armData.BoneCount);

                // In Pose 0 (deep elbow bend), upper and lower arm matrices must differ meaningfully.
                var mUpper = armData.GetMatrix(0, 0);
                var mLower = armData.GetMatrix(0, 1);
                var diff = math.length(mUpper.c0 - mLower.c0) + math.length(mUpper.c1 - mLower.c1) + math.length(mUpper.c3 - mLower.c3);
                Assert.That(diff, Is.GreaterThan(0.05f), $"Expected bent elbow pose to diverge UpperArm vs LowerArm matrices (diff={diff}).");
            }
            finally
            {
                if (armMesh != null) Object.DestroyImmediate(armMesh);
                if (headPropMesh != null) Object.DestroyImmediate(headPropMesh);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(avatar);
            }
        }

        [Test]
        public void NdmfBuildPassesSampledPosesWhenPoseAwareEnabledAndMapsMaMergeArmature()
        {
            var (rootOff, avatarOff, bonesOff) = CreateSyntheticHumanoidAvatar();
            var (rootOn, avatarOn, bonesOn) = CreateSyntheticHumanoidAvatar();
            Mesh? meshOff = null;
            Mesh? meshOn = null;
            FaQemInputs? capturedOff = null;
            FaQemInputs? capturedOn = null;
            Action<GameObject, Renderer, Mesh, MeshSimplificationTarget, MeshSimplifierOptions, System.Collections.BitArray?, Mesh, FaQemCountProfile?, ProtectedVertexSelection?, FaQemInputs?> onMeasured =
                (root, _, _, _, _, _, _, _, _, inputs) =>
                {
                    if (root == rootOff) capturedOff = inputs;
                    else if (root == rootOn) capturedOn = inputs;
                };
            try
            {
                Mesh SetupMaClothing(GameObject root, Dictionary<string, Transform> bones, bool poseAware)
                {
                    // Outfit with ModularAvatarMergeArmature merging onto Armature.
                    var outfit = new GameObject("Outfit");
                    outfit.transform.SetParent(root.transform, false);
                    var clothArmature = new GameObject("Armature");
                    clothArmature.transform.SetParent(outfit.transform, false);
                    var merge = clothArmature.AddComponent<ModularAvatarMergeArmature>();
                    merge.mergeTarget.Set(bones["Hips"].parent.gameObject);

                    var cHips = new GameObject("Hips").transform; cHips.SetParent(clothArmature.transform, false); cHips.position = bones["Hips"].position;
                    var cSpine = new GameObject("Spine").transform; cSpine.SetParent(cHips, false); cSpine.position = bones["Spine"].position;
                    var cChest = new GameObject("Chest").transform; cChest.SetParent(cSpine, false); cChest.position = bones["Chest"].position;
                    var cUpper = new GameObject("LeftUpperArm").transform; cUpper.SetParent(cChest, false); cUpper.position = bones["LeftUpperArm"].position;
                    var cLower = new GameObject("LeftLowerArm").transform; cLower.SetParent(cUpper, false); cLower.position = bones["LeftLowerArm"].position;

                    var sleeveGo = new GameObject("Sleeve");
                    sleeveGo.transform.SetParent(outfit.transform, false);
                    var sleeveMesh = BuildArmSleeveMesh(sleeveGo.transform, cUpper, cLower);
                    var smr = sleeveGo.AddComponent<SkinnedMeshRenderer>();
                    smr.sharedMesh = sleeveMesh;
                    smr.bones = new[] { cUpper, cLower };

                    var settings = new GameObject("Settings");
                    settings.transform.SetParent(root.transform, false);
                    var comp = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                    comp.AutoAdjustEnabled = false;
                    comp.PoseAwareJointSimplification = poseAware;
                    comp.RefreshEntries();
                    comp.Entries[0].Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                    comp.Entries[0].TargetTriangleCount = 120;
                    var opts = MeshSimplifierOptions.Default;
                    opts.FaQem.MaxSurfaceDeviation = 0f;
                    comp.Entries[0].Options = opts;
                    return sleeveMesh;
                }

                meshOff = SetupMaClothing(rootOff, bonesOff, poseAware: false);
                meshOn = SetupMaClothing(rootOn, bonesOn, poseAware: true);

                NdmfPlugin.MeshMeasured += onMeasured;
                var simplify = typeof(NdmfPlugin).GetMethod("Simplify", BindingFlags.NonPublic | BindingFlags.Static)!;
                simplify.Invoke(null, new object[] { new nadena.dev.ndmf.BuildContext(rootOff, null, false) });
                simplify.Invoke(null, new object[] { new nadena.dev.ndmf.BuildContext(rootOn, null, false) });

                Assert.IsNull(capturedOff?.SampledPoses);
                Assert.IsNotNull(capturedOn?.SampledPoses,
                    "MA MergeArmature sleeve should receive SampledPoseData mapped from the humanoid rig when PoseAwareJointSimplification is enabled.");
                Assert.AreEqual(2, capturedOn!.SampledPoses!.PoseCount);
                Assert.AreEqual(2, capturedOn.SampledPoses.BoneCount);
            }
            finally
            {
                NdmfPlugin.MeshMeasured -= onMeasured;
                foreach (var root in new[] { rootOff, rootOn })
                {
                    if (root == null) continue;
                    foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        if (smr.sharedMesh != null && smr.sharedMesh != meshOff && smr.sharedMesh != meshOn && !EditorUtility.IsPersistent(smr.sharedMesh))
                            Object.DestroyImmediate(smr.sharedMesh);
                    }
                    Object.DestroyImmediate(root);
                }
                if (meshOff != null) Object.DestroyImmediate(meshOff);
                if (meshOn != null) Object.DestroyImmediate(meshOn);
                Object.DestroyImmediate(avatarOff);
                Object.DestroyImmediate(avatarOn);
            }
        }
    }
}
#endif
