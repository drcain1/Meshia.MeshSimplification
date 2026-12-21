#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Tests
{
    public class FaQemSampledPoseTests
    {
        private static Mesh BuildUniformBendableTube(int rings = 24, int sides = 16, float length = 1.0f, float radius = 0.08f)
        {
            var cols = sides + 1;
            var verts = new Vector3[rings * cols];
            var uvs = new Vector2[verts.Length];
            var weights = new BoneWeight[verts.Length];
            var tris = new int[(rings - 1) * sides * 6];
            for (var r = 0; r < rings; r++)
            {
                var tx = (float)r / (rings - 1);
                var x = (tx - 0.5f) * length;
                var blend = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((tx - 0.35f) / 0.30f));
                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / sides;
                    var angle = c == sides ? 0f : u * Mathf.PI * 2f;
                    var idx = r * cols + c;
                    verts[idx] = new Vector3(x, Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius);
                    uvs[idx] = new Vector2(tx, u);
                    weights[idx] = new BoneWeight
                    {
                        boneIndex0 = 0,
                        weight0 = 1f - blend,
                        boneIndex1 = 1,
                        weight1 = blend,
                    };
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
                    tris[t++] = a; tris[t++] = b; tris[t++] = d;
                    tris[t++] = b; tris[t++] = e; tris[t++] = d;
                }
            }
            var mesh = new Mesh { name = "UniformBendableTube" };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.boneWeights = weights;
            mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Matrix4x4 RotateZAboutOrigin(float degrees)
            => Matrix4x4.Rotate(Quaternion.Euler(0f, 0f, degrees));

        private static Vector3[] SkinPositions(Mesh mesh, Matrix4x4[] boneMatrices)
        {
            var verts = mesh.vertices;
            var bws = mesh.boneWeights;
            var result = new Vector3[verts.Length];
            for (var i = 0; i < verts.Length; i++)
            {
                var bw = bws[i];
                var p = verts[i];
                var acc = Vector3.zero;
                if (bw.weight0 > 0f) acc += boneMatrices[bw.boneIndex0].MultiplyPoint3x4(p) * bw.weight0;
                if (bw.weight1 > 0f) acc += boneMatrices[bw.boneIndex1].MultiplyPoint3x4(p) * bw.weight1;
                if (bw.weight2 > 0f) acc += boneMatrices[bw.boneIndex2].MultiplyPoint3x4(p) * bw.weight2;
                if (bw.weight3 > 0f) acc += boneMatrices[bw.boneIndex3].MultiplyPoint3x4(p) * bw.weight3;
                result[i] = acc;
            }
            return result;
        }

        private static float ComputeBentPoseVertexToSurfaceRms(Mesh reference, Mesh simplified, Matrix4x4[] poseMatrices)
        {
            var refVerts = SkinPositions(reference, poseMatrices);
            var simpVerts = SkinPositions(simplified, poseMatrices);
            var simpTris = simplified.triangles;
            double sqSum = 0d;
            for (var i = 0; i < refVerts.Length; i++)
            {
                var p = refVerts[i];
                var bestSq = float.PositiveInfinity;
                for (var t = 0; t < simpTris.Length; t += 3)
                {
                    var dSq = PointTriDistSq(p, simpVerts[simpTris[t]], simpVerts[simpTris[t + 1]], simpVerts[simpTris[t + 2]]);
                    if (dSq < bestSq) bestSq = dSq;
                }
                sqSum += bestSq;
            }
            return (float)Math.Sqrt(sqSum / Math.Max(1, refVerts.Length));
        }

        private static float PointTriDistSq(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            var ab = b - a; var ac = c - a; var ap = p - a;
            var d1 = Vector3.Dot(ab, ap); var d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return (p - a).sqrMagnitude;
            var bp = p - b; var d3 = Vector3.Dot(ab, bp); var d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return (p - b).sqrMagnitude;
            var vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) return (p - (a + ab * (d1 / (d1 - d3)))).sqrMagnitude;
            var cp = p - c; var d5 = Vector3.Dot(ab, cp); var d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return (p - c).sqrMagnitude;
            var vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) return (p - (a + ac * (d2 / (d2 - d6)))).sqrMagnitude;
            var va = d3 * d6 - d5 * d4;
            if (va <= 0f && d4 >= d3 && d5 >= d6)
                return (p - (b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6))))).sqrMagnitude;
            var sum = va + vb + vc;
            var closest = sum > 1e-20f ? a + ab * (vb / sum) + ac * (vc / sum) : a;
            return (p - closest).sqrMagnitude;
        }

        [Test]
        public void SampledBentPosePreservesJointDensityAndReducesBentPoseError()
        {
            var source = BuildUniformBendableTube();
            var restOnlyOut = new Mesh();
            var poseAwareOut = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.FaQem.MaxSurfaceDeviation = 0f;
                options.FaQem.ExperimentalUvEnabled = false;
                options.SkinningProtection.Enabled = false;
                options.SkinningProtection.PreserveJointTransitions = false;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 190,
                };

                var bentPose = new[] { RotateZAboutOrigin(42.5f), RotateZAboutOrigin(-42.5f) };
                var inputs = FaQemInputs.FromSampledPoses(SampledPoseData.FromSinglePose(bentPose));

                MeshSimplifier.Simplify(source, target, options, null, restOnlyOut, null, null);
                MeshSimplifier.Simplify(source, target, options, null, poseAwareOut, null, inputs);

                Assert.That(restOnlyOut.triangles.Length / 3, Is.LessThanOrEqualTo(192));
                Assert.That(poseAwareOut.triangles.Length / 3, Is.LessThanOrEqualTo(192));

                var restJointVerts = 0;
                foreach (var v in restOnlyOut.vertices) if (Mathf.Abs(v.x) < 0.18f) restJointVerts++;
                var poseJointVerts = 0;
                foreach (var v in poseAwareOut.vertices) if (Mathf.Abs(v.x) < 0.18f) poseJointVerts++;

                var restPoseRms = ComputeBentPoseVertexToSurfaceRms(source, restOnlyOut, bentPose);
                var poseAwareRms = ComputeBentPoseVertexToSurfaceRms(source, poseAwareOut, bentPose);

                Assert.That(poseJointVerts, Is.GreaterThan(restJointVerts),
                    $"Pose-aware QEM should keep more vertices in the bending joint region ({poseJointVerts} vs {restJointVerts}).");
                Assert.That(poseAwareRms, Is.LessThan(restPoseRms * 0.85f),
                    $"Pose-aware QEM should reduce bent-pose RMS error ({poseAwareRms:F5} vs {restPoseRms:F5}).");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(restOnlyOut);
                Object.DestroyImmediate(poseAwareOut);
            }
        }

        [Test]
        public async Task SampledPoseParityAcrossSyncAsyncBatchReplayAndCacheInvalidation()
        {
            var source = BuildUniformBendableTube(16, 12);
            var syncOut = new Mesh();
            var asyncOut = new Mesh();
            var batchOut = new Mesh();
            var analysisOut = new Mesh();
            var replayOut = new Mesh();
            try
            {
                FaQemReplayCache.Clear();
                var options = MeshSimplifierOptions.Default;
                options.FaQem.MaxSurfaceDeviation = 0f;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 140,
                };
                var poseA = new SampledPoseData(new[]
                {
                    new[] { RotateZAboutOrigin(40f), RotateZAboutOrigin(-40f) },
                    new[] { RotateZAboutOrigin(-20f), RotateZAboutOrigin(35f) },
                });
                var poseB = new SampledPoseData(new[]
                {
                    new[] { RotateZAboutOrigin(15f), RotateZAboutOrigin(-15f) },
                    new[] { RotateZAboutOrigin(-10f), RotateZAboutOrigin(10f) },
                });
                var inputsA = FaQemInputs.FromSampledPoses(poseA);
                var inputsB = FaQemInputs.FromSampledPoses(poseB);

                MeshSimplifier.Simplify(source, target, options, null, syncOut, null, inputsA);
                await MeshSimplifier.SimplifyAsync(source, target, options, null, asyncOut, null, inputsA, default);
                MeshSimplifier.SimplifyBatch(
                    new[] { (source, target, options, (System.Collections.BitArray?)null, batchOut) },
                    countProfiles: null,
                    protections: null,
                    faQemInputs: new[] { inputsA });

                var profile = MeshSimplifier.MeasureFaQemCounts(source, 0, options, null, null, inputsA);
                Assert.IsTrue(profile.TryGetOutput(140, out var profileTris));
                Assert.AreEqual(syncOut.triangles.Length / 3, profileTris);

                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(source, options, null, null, default, false, inputsA);
                await replay.WriteAsync(140, replayOut);
                Assert.AreEqual(1, FaQemReplayCache.EntryCount);

                var analysisProfiles = new List<FaQemCountProfile?>();
                MeshSimplifier.SimplifyBatchForAnalysis(
                    new[] { (source, target, options, (System.Collections.BitArray?)null, analysisOut) },
                    analysisProfiles,
                    protections: null,
                    recordFullProfilesForFullDetail: true,
                    faQemInputs: new[] { inputsA });
                Assert.AreEqual(1, FaQemReplayCache.EntryCount);

                await MeshSimplifier.PrepareFaQemReplayAsync(source, options, null, null, default, false, inputsB);
                Assert.AreEqual(2, FaQemReplayCache.EntryCount, "Different sampled poses must miss FaQemReplayCache.");

                CollectionAssert.AreEqual(syncOut.vertices, asyncOut.vertices);
                CollectionAssert.AreEqual(syncOut.vertices, batchOut.vertices);
                CollectionAssert.AreEqual(syncOut.vertices, replayOut.vertices);
                CollectionAssert.AreEqual(syncOut.vertices, analysisOut.vertices);
            }
            finally
            {
                FaQemReplayCache.Clear();
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(syncOut);
                Object.DestroyImmediate(asyncOut);
                Object.DestroyImmediate(batchOut);
                Object.DestroyImmediate(analysisOut);
                Object.DestroyImmediate(replayOut);
            }
        }

        [Test]
        public void SampledPoseComposesWithActiveBlendShapesAndPreservesProtectedAreas()
        {
            var source = BuildUniformBendableTube(16, 12);
            var output = new Mesh();
            try
            {
                var verts = source.vertices;
                var deltas = new Vector3[verts.Length];
                var mask = new bool[verts.Length];
                var protectedCoords = new List<Vector3>();
                for (var i = 0; i < verts.Length; i++)
                {
                    deltas[i] = new Vector3(0f, verts[i].y * 0.25f, verts[i].z * 0.25f);
                    if (verts[i].x > 0.35f)
                    {
                        mask[i] = true;
                        protectedCoords.Add(verts[i]);
                    }
                }
                source.AddBlendShapeFrame("Bulk", 100f, deltas, null, null);

                var protection = new ProtectedVertexSelection(mask);
                var inputs = new FaQemInputs(
                    activeBlendShapes: new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 100f) }),
                    perVertexDeviationLimits: null,
                    sampledPoses: SampledPoseData.FromSinglePose(new[] { RotateZAboutOrigin(35f), RotateZAboutOrigin(-35f) }));
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 160,
                };

                MeshSimplifier.Simplify(source, target, MeshSimplifierOptions.Default, null, output, protection, inputs);

                var outSet = new HashSet<Vector3>(output.vertices);
                foreach (var p in protectedCoords)
                    Assert.IsTrue(outSet.Contains(p), $"Protected vertex {p} was altered.");
                foreach (var v in output.vertices)
                    Assert.IsTrue(float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z));
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }
    }
}
