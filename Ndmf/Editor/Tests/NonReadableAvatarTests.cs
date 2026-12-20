#nullable enable
#if ENABLE_MODULAR_AVATAR
using System.Collections.Generic;
using System.Reflection;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using nadena.dev.ndmf;
using nadena.dev.ndmf.runtime.components;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public sealed class NonReadableAvatarTests
    {
        [Test]
        public void AvatarProtectionPresetShouldClassifyNonReadableMeshesAccurately()
        {
            var avatar = new GameObject("NonReadableAvatar", typeof(NDMFAvatarRoot), typeof(Animator));
            var hairGo = new GameObject("Hair");
            hairGo.transform.SetParent(avatar.transform, false);
            var haloGo = new GameObject("Halo");
            haloGo.transform.SetParent(avatar.transform, false);
            var holder = new GameObject("Simplifier");
            holder.transform.SetParent(avatar.transform, false);

            var hairMesh = CreateNonReadableMesh("HairMesh", withBlendShape: false);
            var haloMesh = CreateNonReadableMesh("HaloMesh", withBlendShape: false);

            try
            {
                Assert.That(hairMesh.isReadable, Is.False);
                Assert.That(haloMesh.isReadable, Is.False);

                hairGo.AddComponent<MeshFilter>().sharedMesh = hairMesh;
                var hairMr = hairGo.AddComponent<MeshRenderer>();

                haloGo.AddComponent<MeshFilter>().sharedMesh = haloMesh;
                var haloMr = haloGo.AddComponent<MeshRenderer>();

                var comp = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                comp.RefreshEntries();

                var ctx = AvatarProtectionPreset.CreateContext(comp);
                Assert.That(AvatarProtectionPreset.ClassifyRenderer(ctx, hairMr), Is.EqualTo(AvatarMeshRole.Hair),
                    "Non-readable Hair mesh must not fall back to FallbackProtected.");
                Assert.That(AvatarProtectionPreset.ClassifyRenderer(ctx, haloMr), Is.EqualTo(AvatarMeshRole.Rigid),
                    "Non-readable Halo accessory must classify as Rigid, not FallbackProtected.");
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(hairMesh);
                Object.DestroyImmediate(haloMesh);
            }
        }

        [Test]
        public void DecimationMasksAndNdmfBuildShouldWorkOnNonReadableSkinnedBlendShapeMesh()
        {
            var avatar = new GameObject("NonReadableBuildAvatar", typeof(NDMFAvatarRoot));
            var bone0 = new GameObject("Bone0");
            bone0.transform.SetParent(avatar.transform, false);
            var bone1 = new GameObject("Bone1");
            bone1.transform.SetParent(bone0.transform, false);

            var meshGo = new GameObject("Jacket");
            meshGo.transform.SetParent(avatar.transform, false);
            var smr = meshGo.AddComponent<SkinnedMeshRenderer>();
            var sourceMesh = CreateNonReadableMesh("JacketMesh", withBlendShape: true);
            smr.sharedMesh = sourceMesh;
            smr.bones = new[] { bone0.transform, bone1.transform };
            smr.rootBone = bone0.transform;

            var simplifier = meshGo.AddComponent<MeshiaMeshSimplifier>();
            simplifier.target = new MeshSimplificationTarget
            {
                Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                Value = 40,
            };
            simplifier.options = MeshSimplifierOptions.ConservativeAvatar;
            simplifier.ProtectedAreas.Add(new DecimationMask
            {
                Enabled = true,
                Kind = DecimationMaskKind.MaterialSlots,
                MaterialSlotIndices = new List<int> { 0 },
            });

            var holder = new GameObject("CascadeHolder");
            holder.transform.SetParent(avatar.transform, false);
            var cascade = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            cascade.enabled = false;

            try
            {
                Assert.That(sourceMesh.isReadable, Is.False);

                // Verify DecimationMasks works on non-readable mesh (BlendShape, BoneWeights, MaterialSlots).
                var bsMask = new DecimationMask { Enabled = true, Kind = DecimationMaskKind.BlendShape, BlendShapeMode = BlendShapeProtectionMode.All };
                var bsSel = DecimationMasks.Select(smr, sourceMesh, new[] { bsMask });
                Assert.That(bsSel.Count, Is.GreaterThan(0));

                var bwMask = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.Selected,
                    BoneNames = new List<string> { "Bone1" },
                };
                var bwSel = DecimationMasks.Select(smr, sourceMesh, new[] { bwMask });
                Assert.That(bwSel.Count, Is.GreaterThan(0));

                // Verify SourceMeshRevision fingerprint works on non-readable mesh.
                var fp = SourceMeshRevision.ComputeContentFingerprint(sourceMesh);
                Assert.That(fp.HasValue, Is.True);

                // Clear MaterialSlots mask so NDMF build actually simplifies the non-readable mesh!
                simplifier.ProtectedAreas.Clear();
                var originalTris = sourceMesh.GetTriangleCount();
                var context = new BuildContext(avatar, null, false);
                var simplifyMethod = typeof(NdmfPlugin).GetMethod("Simplify", BindingFlags.Static | BindingFlags.NonPublic)!;
                simplifyMethod.Invoke(null, new object[] { context });

                var builtMesh = smr.sharedMesh;
                Assert.That(builtMesh, Is.Not.Null);
                Assert.That(builtMesh, Is.Not.SameAs(sourceMesh));
                Assert.That(builtMesh.GetTriangleCount(), Is.LessThan(originalTris));
                Assert.That(builtMesh.blendShapeCount, Is.EqualTo(1));
                Assert.That(builtMesh.boneWeights.Length, Is.EqualTo(builtMesh.vertexCount));
            }
            finally
            {
                var built = smr != null ? smr.sharedMesh : null;
                if (built != null && built != sourceMesh)
                {
                    Object.DestroyImmediate(built);
                }

                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(sourceMesh);
            }
        }

        private static Mesh CreateNonReadableMesh(string name, bool withBlendShape)
        {
            const int rings = 10;
            const int sides = 10;
            var cols = sides + 1;
            var vertices = new Vector3[rings * cols];
            var uvs = new Vector2[vertices.Length];
            var weights = new BoneWeight[vertices.Length];
            var deltas = new Vector3[vertices.Length];
            var triangles = new int[(rings - 1) * sides * 6];

            for (var r = 0; r < rings; r++)
            {
                var tx = (float)r / (rings - 1);
                var x = (tx - 0.5f) * 0.8f;
                var blend = Mathf.Clamp01((tx - 0.4f) / 0.25f);
                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / sides;
                    var angle = c == sides ? 0f : u * Mathf.PI * 2f;
                    var idx = r * cols + c;
                    var radial = new Vector3(0f, Mathf.Cos(angle), Mathf.Sin(angle));
                    vertices[idx] = new Vector3(x, radial.y * 0.1f, radial.z * 0.1f);
                    uvs[idx] = new Vector2(tx, u);
                    weights[idx] = new BoneWeight { boneIndex0 = 0, weight0 = 1f - blend, boneIndex1 = 1, weight1 = blend };
                    deltas[idx] = radial * (0.015f * Mathf.Sin(tx * Mathf.PI));
                }
            }

            var t = 0;
            for (var r = 0; r < rings - 1; r++)
            {
                for (var c = 0; c < sides; c++)
                {
                    var a = r * cols + c;
                    var b = a + 1;
                    var d = a + cols;
                    var e = d + 1;
                    triangles[t++] = a;
                    triangles[t++] = b;
                    triangles[t++] = d;
                    triangles[t++] = b;
                    triangles[t++] = e;
                    triangles[t++] = d;
                }
            }

            var mesh = new Mesh
            {
                name = name,
                vertices = vertices,
                uv = uvs,
                triangles = triangles,
                boneWeights = weights,
                bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity },
            };
            if (withBlendShape)
            {
                mesh.AddBlendShapeFrame("Fit", 100f, deltas, null, null);
            }

            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(markNoLongerReadable: true);
            return mesh;
        }
    }
}
#endif
