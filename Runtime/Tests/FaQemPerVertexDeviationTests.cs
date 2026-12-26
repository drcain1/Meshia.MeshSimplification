#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Burst;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Tests
{
    public class FaQemPerVertexDeviationTests
    {
        private static Mesh BuildCurvedCylinder(int radial = 32, int rings = 16, float radius = 0.15f, float height = 0.6f)
        {
            var cols = radial + 1;
            var rows = rings + 1;
            var verts = new Vector3[cols * rows];
            var uvs = new Vector2[verts.Length];
            var tris = new int[radial * rings * 6];
            for (var r = 0; r < rows; r++)
            {
                var v = (float)r / rings;
                var y = (v - 0.5f) * height;
                var rad = radius + 0.02f * Mathf.Sin(v * Mathf.PI);
                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / radial;
                    var angle = c == radial ? 0f : u * Mathf.PI * 2f;
                    var idx = r * cols + c;
                    verts[idx] = new Vector3(Mathf.Cos(angle) * rad, y, Mathf.Sin(angle) * rad);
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
            var mesh = new Mesh { name = "CurvedCylinder" };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        [Test]
        public void TightPerVertexLimitConstrainsUpperHalfWhileLowerHalfSimplifiesFreely()
        {
            var source = BuildCurvedCylinder();
            var unconstrainedOut = new Mesh();
            var cappedOut = new Mesh();
            try
            {
                var verts = source.vertices;
                var limits = new float[verts.Length];
                for (var i = 0; i < verts.Length; i++)
                {
                    limits[i] = verts[i].y > 0f ? 0.0002f : float.PositiveInfinity;
                }
                var devLimits = PerVertexDeviationLimits.FromNormalizedLimits(limits);
                Assert.IsNotNull(devLimits);

                var options = MeshSimplifierOptions.Default;
                options.FaQem.MaxSurfaceDeviation = 0.01f;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 160,
                };

                MeshSimplifier.Simplify(source, target, options, null, unconstrainedOut, null, null);
                MeshSimplifier.Simplify(source, target, options, null, cappedOut, null,
                    FaQemInputs.FromPerVertexDeviationLimits(devLimits));

                var cappedUpperVerts = 0;
                var cappedLowerVerts = 0;
                foreach (var v in cappedOut.vertices)
                {
                    if (v.y > 0.02f) cappedUpperVerts++;
                    else if (v.y < -0.02f) cappedLowerVerts++;
                }

                Assert.That(cappedUpperVerts, Is.GreaterThan(cappedLowerVerts * 2),
                    $"Constrained upper half should retain far more vertices than unconstrained lower half ({cappedUpperVerts} vs {cappedLowerVerts}).");
                Assert.That(cappedOut.triangles.Length / 3, Is.GreaterThan(unconstrainedOut.triangles.Length / 3),
                    "Tight per-vertex caps should form a higher geometric floor than loose global tolerance.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(unconstrainedOut);
                Object.DestroyImmediate(cappedOut);
            }
        }

        [Test]
        public void PerVertexLimitEnforcesEnvelopeEvenWhenGlobalMaxSurfaceDeviationIsZero()
        {
            var source = BuildCurvedCylinder(24, 12);
            var freeOut = new Mesh();
            var cappedOut = new Mesh();
            try
            {
                var limits = new float[source.vertexCount];
                for (var i = 0; i < limits.Length; i++) limits[i] = 0.0002f;
                var devLimits = PerVertexDeviationLimits.FromNormalizedLimits(limits);

                var options = MeshSimplifierOptions.Default;
                options.FaQem.MaxSurfaceDeviation = 0f;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 40,
                };

                MeshSimplifier.Simplify(source, target, options, null, freeOut, null, null);
                MeshSimplifier.Simplify(source, target, options, null, cappedOut, null,
                    FaQemInputs.FromPerVertexDeviationLimits(devLimits));

                var freeTris = freeOut.triangles.Length / 3;
                var cappedTris = cappedOut.triangles.Length / 3;
                Assert.That(freeTris, Is.LessThanOrEqualTo(100));
                Assert.That(cappedTris, Is.GreaterThan(freeTris * 2),
                    $"Per-vertex caps must instantiate FaQemSurfaceEnvelope even when global MaxSurfaceDeviation == 0 (free={freeTris}, capped={cappedTris}).");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(freeOut);
                Object.DestroyImmediate(cappedOut);
            }
        }

        [Test]
        public async Task PerVertexLimitsQuantizeStablyAndMatchAcrossSyncAsyncBatchAndReplay()
        {
            var source = BuildCurvedCylinder(20, 10);
            var syncOut = new Mesh();
            var asyncOut = new Mesh();
            var batchOut = new Mesh();
            var analysisOut = new Mesh();
            var replayOut = new Mesh();
            try
            {
                FaQemReplayCache.Clear();
                var baseLimits = new float[source.vertexCount];
                var jitteredLimits = new float[source.vertexCount];
                var tighterLimits = new float[source.vertexCount];
                for (var i = 0; i < source.vertexCount; i++)
                {
                    baseLimits[i] = 0.00050f;
                    jitteredLimits[i] = 0.0005008f; // within 1e-5 quantization bucket
                    tighterLimits[i] = 0.00020f;
                }

                var l1 = PerVertexDeviationLimits.FromNormalizedLimits(baseLimits)!;
                var l2 = PerVertexDeviationLimits.FromNormalizedLimits(jitteredLimits)!;
                var l3 = PerVertexDeviationLimits.FromNormalizedLimits(tighterLimits)!;
                Assert.AreEqual(l1, l2, "Sub-step floating-point jitter must quantize to equal PerVertexDeviationLimits.");
                Assert.AreNotEqual(l1, l3);

                var inputs1 = FaQemInputs.FromPerVertexDeviationLimits(l1);
                var inputs2 = FaQemInputs.FromPerVertexDeviationLimits(l2);
                var inputs3 = FaQemInputs.FromPerVertexDeviationLimits(l3);

                var options = MeshSimplifierOptions.Default;
                options.FaQem.MaxSurfaceDeviation = 0.01f;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 180,
                };

                MeshSimplifier.Simplify(source, target, options, null, syncOut, null, inputs1);
                await MeshSimplifier.SimplifyAsync(source, target, options, null, asyncOut, null, inputs1, default);
                MeshSimplifier.SimplifyBatch(
                    new[] { (source, target, options, (System.Collections.BitArray?)null, batchOut) },
                    countProfiles: null,
                    protections: null,
                    faQemInputs: new[] { inputs1 });

                var profile = MeshSimplifier.MeasureFaQemCounts(source, 0, options, null, null, inputs1);
                Assert.IsTrue(profile.TryGetOutput(180, out var profileTris));
                Assert.AreEqual(syncOut.triangles.Length / 3, profileTris);

                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(source, options, null, null, default, false, inputs1);
                await replay.WriteAsync(180, replayOut);
                Assert.AreEqual(1, FaQemReplayCache.EntryCount);

                // Jittered equivalent limits must hit the warm cache entry.
                await MeshSimplifier.PrepareFaQemReplayAsync(source, options, null, null, default, false, inputs2);
                Assert.AreEqual(1, FaQemReplayCache.EntryCount, "Equivalent quantized limits should reuse FaQemReplayCache.");

                // Tighter limits must miss cache.
                await MeshSimplifier.PrepareFaQemReplayAsync(source, options, null, null, default, false, inputs3);
                Assert.AreEqual(2, FaQemReplayCache.EntryCount, "Tighter per-vertex limits must invalidate FaQemReplayCache.");

                var analysisProfiles = new List<FaQemCountProfile?>();
                MeshSimplifier.SimplifyBatchForAnalysis(
                    new[] { (source, target, options, (System.Collections.BitArray?)null, analysisOut) },
                    analysisProfiles,
                    protections: null,
                    recordFullProfilesForFullDetail: true,
                    faQemInputs: new[] { inputs1 });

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
        public void PerVertexLimitsPreserveProtectedAreasImmutably()
        {
            var source = BuildCurvedCylinder(20, 10);
            var output = new Mesh();
            try
            {
                var verts = source.vertices;
                var mask = new bool[verts.Length];
                var limits = new float[verts.Length];
                var protectedPoints = new List<Vector3>();
                for (var i = 0; i < verts.Length; i++)
                {
                    limits[i] = 0.0005f;
                    if (verts[i].y > 0.2f)
                    {
                        mask[i] = true;
                        protectedPoints.Add(verts[i]);
                    }
                }
                var protection = new ProtectedVertexSelection(mask);
                var inputs = FaQemInputs.FromPerVertexDeviationLimits(PerVertexDeviationLimits.FromNormalizedLimits(limits));
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 120,
                };

                MeshSimplifier.Simplify(source, target, MeshSimplifierOptions.Default, null, output, protection, inputs);

                var outSet = new HashSet<Vector3>(output.vertices);
                foreach (var pt in protectedPoints)
                {
                    Assert.IsTrue(outSet.Contains(pt), $"Protected vertex {pt} was altered or discarded.");
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void ConservativeQuantizationNeverExceedsRequestedLimit()
        {
            // Include float32 ULP boundary value 0.000089999994f (just below 9 * 1e-5f).
            var requested = new[] { 1e-6f, 1.6e-5f, 2.6e-5f, 0.000089999994f, float.PositiveInfinity };
            var limits = PerVertexDeviationLimits.FromNormalizedLimits(requested);
            Assert.IsNotNull(limits);
            Assert.AreEqual(4, limits!.ConstrainedCount);
            Assert.AreEqual(0f, limits[0], "Positive sub-step limit must tighten conservatively to 0f rather than loosening to 1e-5.");
            Assert.That(limits[1], Is.LessThanOrEqualTo(requested[1]).And.EqualTo(1e-5f).Within(1e-7f));
            Assert.That(limits[2], Is.LessThanOrEqualTo(requested[2]).And.EqualTo(2e-5f).Within(1e-7f));
            Assert.That(limits[3], Is.LessThanOrEqualTo(requested[3]),
                "Quantization must never round up past the requested limit at a float32 ULP boundary.");
            Assert.That(limits[3], Is.EqualTo(8e-5f).Within(1e-7f));
            Assert.IsTrue(float.IsPositiveInfinity(limits[4]));
        }

        [Test]
        public void ShouldEnforceDeviationWhenAllFiniteLimitsAreSubStep()
        {
            var source = BuildCurvedCylinder(24, 12);
            var freeOut = new Mesh();
            var burstOut = new Mesh();
            var managedOut = new Mesh();
            var prevBurst = BurstCompiler.Options.EnableBurstCompilation;
            try
            {
                var verts = source.vertices;
                var limits = new float[verts.Length];
                for (var i = 0; i < verts.Length; i++)
                {
                    limits[i] = verts[i].y > 0f ? 1e-6f : float.PositiveInfinity;
                }
                var devLimits = PerVertexDeviationLimits.FromNormalizedLimits(limits);
                Assert.IsNotNull(devLimits);
                for (var i = 0; i < verts.Length; i++)
                {
                    if (verts[i].y > 0f) Assert.AreEqual(0f, devLimits![i]);
                    else Assert.IsTrue(float.IsPositiveInfinity(devLimits![i]));
                }

                var inputs = FaQemInputs.FromPerVertexDeviationLimits(devLimits);
                var options = MeshSimplifierOptions.Default;
                options.FaQem.MaxSurfaceDeviation = 0f;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 80,
                };

                BurstCompiler.Options.EnableBurstCompilation = true;
                MeshSimplifier.Simplify(source, target, options, null, freeOut, null, null);
                MeshSimplifier.Simplify(source, target, options, null, burstOut, null, inputs);

                BurstCompiler.Options.EnableBurstCompilation = false;
                MeshSimplifier.Simplify(source, target, options, null, managedOut, null, inputs);

                var freeTris = freeOut.triangles.Length / 3;
                var burstTris = burstOut.triangles.Length / 3;
                var managedTris = managedOut.triangles.Length / 3;

                Assert.That(freeTris, Is.LessThanOrEqualTo(100));
                Assert.That(burstTris, Is.GreaterThan(freeTris * 2),
                    $"Sub-step (StrictZero) per-vertex limits must enforce the surface envelope in Burst even when MaxSurfaceDeviation == 0 (free={freeTris}, capped={burstTris}).");
                Assert.AreEqual(burstTris, managedTris, "Burst and Managed outputs must match for StrictZero per-vertex limits.");
                CollectionAssert.AreEqual(burstOut.vertices, managedOut.vertices);

                var burstUpper = 0;
                var burstLower = 0;
                foreach (var v in burstOut.vertices)
                {
                    if (v.y > 0.02f) burstUpper++;
                    else if (v.y < -0.02f) burstLower++;
                }
                Assert.That(burstUpper, Is.GreaterThan(burstLower * 2),
                    $"Constrained upper half must retain far more vertices than unconstrained lower half ({burstUpper} vs {burstLower}).");
            }
            finally
            {
                BurstCompiler.Options.EnableBurstCompilation = prevBurst;
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(freeOut);
                Object.DestroyImmediate(burstOut);
                Object.DestroyImmediate(managedOut);
            }
        }

        [Test]
        public void CombineMinTakesStricterCapPerVertexAndHandlesNullAndStrictZero()
        {
            Assert.IsNull(PerVertexDeviationLimits.CombineMin(null, null));

            var a = PerVertexDeviationLimits.FromNormalizedLimits(new[]
            {
                0.0020f,
                float.PositiveInfinity,
                0.0005f,
                1e-6f, // StrictZeroBucket (0f)
                float.PositiveInfinity,
            });
            var b = PerVertexDeviationLimits.FromNormalizedLimits(new[]
            {
                0.0004f,
                0.0010f,
                0.0030f,
                0.0002f,
                float.PositiveInfinity,
            });
            Assert.IsNotNull(a);
            Assert.IsNotNull(b);

            Assert.AreSame(a, PerVertexDeviationLimits.CombineMin(a, null));
            Assert.AreSame(b, PerVertexDeviationLimits.CombineMin(null, b));
            Assert.AreSame(a, PerVertexDeviationLimits.CombineMin(a, a));

            var combined = PerVertexDeviationLimits.CombineMin(a, b);
            Assert.IsNotNull(combined);
            Assert.AreEqual(4, combined!.ConstrainedCount);
            Assert.That(combined[0], Is.EqualTo(b![0]).Within(1e-7f));
            Assert.That(combined[1], Is.EqualTo(b[1]).Within(1e-7f));
            Assert.That(combined[2], Is.EqualTo(a![2]).Within(1e-7f));
            Assert.AreEqual(0f, combined[3], "StrictZeroBucket must beat any positive finite cap.");
            Assert.IsTrue(float.IsPositiveInfinity(combined[4]));

            var shortTable = PerVertexDeviationLimits.FromNormalizedLimits(new[] { 0.001f });
            Assert.Throws<System.ArgumentException>(() => PerVertexDeviationLimits.CombineMin(a, shortTable));
        }
    }
}
