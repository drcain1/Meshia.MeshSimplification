using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Tests
{
    public class FaQemJointUvTests
    {
        static Mesh Fixture(bool flat = false, bool mirrored = false)
        {
            const int size = 10;
            var p = new Vector3[121]; var uv = new List<Vector4>(); var extra = new List<Vector2>();
            var triangles = new List<int>();
            for (var y = 0; y <= size; y++) for (var x = 0; x <= size; x++)
            {
                float u = x / (float)size, v = y / (float)size;
                var i = y * 11 + x;
                p[i] = new Vector3(u, v, flat ? 0 : .12f * Mathf.Sin(u * 4) * Mathf.Cos(v * 3));
                float mapped = flat ? u : u + .06f * Mathf.Sin(v * 5) * Mathf.Sin(u * Mathf.PI);
                uv.Add(new Vector4(.05f + .9f * (mirrored ? 1 - mapped : mapped), .05f + .9f * v, 3, 4));
                extra.Add(new Vector2(7, 8));
                if (x < size && y < size) triangles.AddRange(new[] { i, i + 1, i + 12, i, i + 12, i + 11 });
            }
            var mesh = new Mesh { vertices = p, triangles = triangles.ToArray() };
            mesh.SetUVs(0, uv); mesh.SetUVs(1, extra); mesh.RecalculateNormals(); mesh.RecalculateTangents();
            var delta = new Vector3[p.Length]; var zero = new Vector3[p.Length];
            var weights = new BoneWeight[p.Length];
            for (var i = 0; i < p.Length; i++) { delta[i] = new Vector3(.01f, .02f, .03f); weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1 }; }
            mesh.boneWeights = weights; mesh.bindposes = new[] { Matrix4x4.identity };
            mesh.AddBlendShapeFrame("Translation", 100, delta, zero, zero);
            return mesh;
        }

        static MeshSimplifierOptions Options()
        {
            var options = MeshSimplifierOptions.Default;
            options.FaQem.ExperimentalUvEnabled = true;
            options.FaQem.ExperimentalJointUv = true;
            options.FaQem.ExperimentalUvWeight = 1000;
            options.FaQem.MaxSurfaceDeviation = .01f;
            options.SkinningProtection.Enabled = true;
            return options;
        }

        [TestCase(1d)]
        [TestCase(100000d)]
        public void ShouldSolveCombinedPositionAndUvWithoutLosingGeometricAnchor(double weight)
        {
            var uv = FaQemUvQuadric.FromTriangle(double3.zero, new double3(1, 0, 0), new double3(0, 1, 0),
                double2.zero, new double2(1, 0), new double2(0, 1));
            var anchor = new double3(.26, .31, 0);
            var geometry = FaQemQuadric.Plane(new double3(1, 0, 0), anchor) +
                           FaQemQuadric.Plane(new double3(0, 1, 0), anchor) +
                           FaQemQuadric.Plane(new double3(0, 0, 1), anchor);
            Assert.IsTrue(uv.WithGeometry(geometry, weight).TrySolveOptimal(out var p, out var u));
            Assert.Less(math.distance(p, anchor), 1e-8);
            Assert.Less(math.distance(u, anchor.xy), 1e-8);
        }

        [Test]
        public void ShouldFallBackOnSingularJointSolve()
        {
            var source = Fixture(true); var a = new Mesh(); var b = new Mesh();
            try
            {
                var options = Options();
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 90 };
                MeshSimplifier.Simplify(source, target, options, a);
                options.FaQem.ExperimentalJointUv = false;
                MeshSimplifier.Simplify(source, target, options, b);
                CollectionAssert.AreEqual(b.vertices, a.vertices);
                CollectionAssert.AreEqual(b.uv, a.uv);
                CollectionAssert.AreEqual(b.triangles, a.triangles);
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(a); Object.DestroyImmediate(b); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ShouldKeepUvWindingExtraChannelsAndDeformationDeltas(bool mirrored)
        {
            var source = Fixture(false, mirrored); var output = new Mesh(); var baseline = new Mesh();
            try
            {
                var options = Options();
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 90 };
                var original = source.vertices; var sourceUv = source.uv;
                MeshSimplifier.Simplify(source, target, options, output);
                options.FaQem.ExperimentalJointUv = false;
                MeshSimplifier.Simplify(source, target, options, baseline);
                Assert.IsFalse(System.Linq.Enumerable.SequenceEqual(baseline.uv, output.uv), "Fixture must exercise the joint UV write.");
                Assert.Less(output.triangles.Length, source.triangles.Length);
                var uv = new List<Vector4>(); output.GetUVs(0, uv);
                var extra = output.uv2; var normals = output.normals; var tangents = output.tangents;
                var delta = new Vector3[output.vertexCount]; var dn = new Vector3[delta.Length]; var dt = new Vector3[delta.Length];
                output.GetBlendShapeFrameVertices(0, 0, delta, dn, dt);
                for (var i = 0; i < uv.Count; i++)
                {
                    Assert.That(uv[i].x, Is.InRange(.04999f, .95001f)); Assert.That(uv[i].y, Is.InRange(.04999f, .95001f));
                    Assert.That(uv[i].z, Is.EqualTo(3).Within(1e-5)); Assert.That(uv[i].w, Is.EqualTo(4).Within(1e-5));
                    Assert.Less((extra[i] - new Vector2(7, 8)).magnitude, 1e-5);
                    var tangent = (Vector3)tangents[i];
                    Assert.That(tangent.magnitude, Is.EqualTo(1).Within(1e-5));
                    Assert.That(Vector3.Dot(normals[i].normalized, tangent), Is.EqualTo(0).Within(1e-5));
                    Assert.AreEqual(mirrored ? -1f : 1f, tangents[i].w);
                    Assert.Less((delta[i] - new Vector3(.01f, .02f, .03f)).magnitude, 1e-6);
                    Assert.Less(dn[i].magnitude, 1e-6); Assert.Less(dt[i].magnitude, 1e-5, "Translation must not rotate tangent deltas.");
                    Assert.AreEqual(1, output.boneWeights[i].weight0);
                }
                var indices = output.triangles;
                for (var i = 0; i < indices.Length; i += 3)
                {
                    Vector2 a = uv[indices[i]], b = uv[indices[i+1]], c = uv[indices[i+2]];
                    var area = (b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);
                    Assert.Greater(area * (mirrored ? -1 : 1), 0);
                }
                CollectionAssert.AreEqual(original, source.vertices); CollectionAssert.AreEqual(sourceUv, source.uv);
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(output); Object.DestroyImmediate(baseline); }
        }

        [UnityTest]
        public IEnumerator ShouldMatchSyncAsyncAndBatchJointOutput()
        {
            var source = Fixture(); var a = new Mesh(); var b = new Mesh(); var c = new Mesh();
            try
            {
                var options = Options();
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 90 };
                MeshSimplifier.Simplify(source, target, options, a);
                var task = MeshSimplifier.SimplifyAsync(source, target, options, null, b);
                while (!task.IsCompleted) yield return null;
                task.GetAwaiter().GetResult();
                MeshSimplifier.SimplifyBatch(new[] { (source, target, options, c) });
                foreach (var mesh in new[] { b, c })
                {
                    CollectionAssert.AreEqual(a.vertices, mesh.vertices); CollectionAssert.AreEqual(a.triangles, mesh.triangles);
                    CollectionAssert.AreEqual(a.uv, mesh.uv); CollectionAssert.AreEqual(a.tangents, mesh.tangents);
                }
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(a); Object.DestroyImmediate(b); Object.DestroyImmediate(c); }
        }

        [Test]
        public void ShouldKeepDeformedTangentFramesValid()
        {
            var source = Fixture();
            var posed = Object.Instantiate(source);
            var output = new Mesh();
            try
            {
                var vertices = source.vertices;
                var normals = source.normals;
                var tangents = source.tangents;
                var bent = posed.vertices;
                var weights = source.boneWeights;
                for (var i = 0; i < bent.Length; i++)
                {
                    bent[i].z += .07f * bent[i].y * bent[i].y;
                    weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1 - vertices[i].y,
                        boneIndex1 = 1, weight1 = vertices[i].y };
                }
                posed.vertices = bent;
                posed.RecalculateNormals();
                posed.RecalculateTangents();
                var bentNormals = posed.normals;
                var bentTangents = posed.tangents;
                var dp = new Vector3[bent.Length];
                var dn = new Vector3[bent.Length];
                var dt = new Vector3[bent.Length];
                for (var i = 0; i < bent.Length; i++)
                {
                    dp[i] = bent[i] - vertices[i];
                    dn[i] = bentNormals[i] - normals[i];
                    dt[i] = (Vector3)bentTangents[i] - (Vector3)tangents[i];
                }
                source.ClearBlendShapes();
                source.AddBlendShapeFrame("Bend", 100, dp, dn, dt);
                source.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
                source.boneWeights = weights;
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 90 };
                MeshSimplifier.Simplify(source, target, Options(), output);
                Assert.Less(output.triangles.Length, source.triangles.Length);
                dp = new Vector3[output.vertexCount];
                dn = new Vector3[output.vertexCount];
                dt = new Vector3[output.vertexCount];
                output.GetBlendShapeFrameVertices(0, 0, dp, dn, dt);
                normals = output.normals;
                tangents = output.tangents;
                weights = output.boneWeights;
                for (var i = 0; i < output.vertexCount; i++)
                {
                    var normal = (normals[i] + dn[i]).normalized;
                    var tangent = (Vector3)tangents[i] + dt[i];
                    Assert.That(tangent.magnitude, Is.EqualTo(1).Within(1e-4));
                    Assert.That(Vector3.Dot(normal, tangent), Is.EqualTo(0).Within(1e-4));
                    Assert.That(weights[i].weight0 + weights[i].weight1, Is.EqualTo(1).Within(1e-5));
                    Assert.That(weights[i].weight0, Is.InRange(0, 1));
                    Assert.That(weights[i].weight1, Is.InRange(0, 1));
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(posed);
                Object.DestroyImmediate(output);
            }
        }

        static Mesh BuildWarpedUvGrid(bool mirrored)
        {
            const int cells = 12;
            const int stride = cells + 1;
            var vertices = new Vector3[stride * stride];
            var uvs = new Vector2[vertices.Length];
            var tris = new int[cells * cells * 6];

            for (var y = 0; y <= cells; y++)
            {
                var v = (float)y / cells;
                for (var x = 0; x <= cells; x++)
                {
                    var u = (float)x / cells;
                    var i = stride * y + x;
                    vertices[i] = new Vector3(u, v, 0f);
                    var uu = 0.1f + 0.8f * u;
                    var vv = 0.2f + 0.6f * v + 0.12f * Mathf.Sin(10f * u);
                    uvs[i] = new Vector2(mirrored ? 1f - uu : uu, vv);
                }
            }

            var cursor = 0;
            for (var y = 0; y < cells; y++)
            {
                for (var x = 0; x < cells; x++)
                {
                    var i = stride * y + x;
                    tris[cursor++] = i;
                    tris[cursor++] = i + 1;
                    tris[cursor++] = i + 14;
                    tris[cursor++] = i;
                    tris[cursor++] = i + 14;
                    tris[cursor++] = i + 13;
                }
            }

            var mesh = new Mesh { name = mirrored ? "WarpedUvGridMirrored" : "WarpedUvGrid" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        static (int Flipped, int ZeroArea) CountUvWinding(Mesh mesh, int expectedSign)
        {
            var uvs = mesh.uv;
            var tris = mesh.triangles;
            var flipped = 0;
            var zero = 0;
            for (var i = 0; i < tris.Length; i += 3)
            {
                var a = uvs[tris[i]];
                var b = uvs[tris[i + 1]];
                var c = uvs[tris[i + 2]];
                var det = ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
                if (!double.IsFinite(det) || Math.Abs(det) <= 1e-14d) zero++;
                else if (det * expectedSign < 0d) flipped++;
            }
            return (flipped, zero);
        }

        static (int Negative, int Zero) CountGeoXYWinding(Mesh mesh)
        {
            var verts = mesh.vertices;
            var tris = mesh.triangles;
            var neg = 0;
            var zero = 0;
            for (var i = 0; i < tris.Length; i += 3)
            {
                var a = verts[tris[i]];
                var b = verts[tris[i + 1]];
                var c = verts[tris[i + 2]];
                var z = ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
                if (!double.IsFinite(z) || Math.Abs(z) <= 1e-14d) zero++;
                else if (z < 0d) neg++;
            }
            return (neg, zero);
        }

        [TestCase(false, true, 5000f)]
        [TestCase(false, false, 5000f)]
        [TestCase(false, true, 50000f)]
        [TestCase(true, true, 5000f)]
        [TestCase(true, false, 5000f)]
        public async System.Threading.Tasks.Task ShouldNotFoldInterpolatedOrJointUvsOnWarpedGrid(bool mirrored, bool jointUv, float uvWeight)
        {
            var source = BuildWarpedUvGrid(mirrored);
            var syncOut = new Mesh();
            var asyncOut = new Mesh();
            var batchOut = new Mesh();
            var replayOut = new Mesh();
            try
            {
                FaQemReplayCache.Clear();
                var expectedSign = mirrored ? -1 : 1;
                var srcUv = CountUvWinding(source, expectedSign);
                Assert.AreEqual(0, srcUv.Flipped, "Source fixture must start with zero flipped UVs.");
                Assert.AreEqual(0, srcUv.ZeroArea, "Source fixture must start with zero degenerate UV faces.");

                var options = MeshSimplifierOptions.Default;
                options.FaQem.ExperimentalUvEnabled = true;
                options.FaQem.ExperimentalJointUv = jointUv;
                options.FaQem.ExperimentalUvWeight = uvWeight;

                var profile = MeshSimplifier.MeasureFaQemCounts(source, 0, options);
                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(source, options);

                foreach (var targetCount in new[] { 72, 64, 60, 54, 48 })
                {
                    var target = new MeshSimplificationTarget
                    {
                        Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                        Value = targetCount,
                    };
                    var report = MeshSimplifier.SimplifyWithReport(source, target, options, syncOut);
                    var outTris = syncOut.triangles.Length / 3;
                    var uvWinding = CountUvWinding(syncOut, expectedSign);
                    var geoWinding = CountGeoXYWinding(syncOut);

                    TestContext.WriteLine(
                        $"WarpedUvGrid (mirrored={mirrored}, joint={jointUv}, w={uvWeight}, req={targetCount}): " +
                        $"out={outTris}, floor={report.FaQemProtectedFloorTriangleCount}, stop={report.FaQemTermination}, " +
                        $"uvFlip/Zero={uvWinding.Flipped}/{uvWinding.ZeroArea}, geoNeg/Zero={geoWinding.Negative}/{geoWinding.Zero}");

                    Assert.That(outTris, Is.LessThan(288), "Warped UV grid must simplify.");
                    Assert.AreEqual(0, geoWinding.Negative, $"Geometric inversions at target {targetCount}");
                    Assert.AreEqual(0, uvWinding.Flipped, $"UV foldovers at target {targetCount} (mirrored={mirrored}, joint={jointUv}, w={uvWeight})");
                    Assert.AreEqual(0, uvWinding.ZeroArea, $"Zero-area UV faces at target {targetCount}");

                    Assert.IsTrue(profile.TryGetOutput(targetCount, out var profileTris));
                    Assert.AreEqual(outTris, profileTris, $"Count profile mismatch at target {targetCount}");

                    if (targetCount == 54 || targetCount == 48)
                    {
                        await MeshSimplifier.SimplifyAsync(source, target, options, null, asyncOut);
                        MeshSimplifier.SimplifyBatch(new[] { (source, target, options, batchOut) });
                        await replay.WriteAsync(targetCount, replayOut);
                        foreach (var other in new[] { asyncOut, batchOut, replayOut })
                        {
                            CollectionAssert.AreEqual(syncOut.vertices, other.vertices, $"Vertex parity at target {targetCount}");
                            CollectionAssert.AreEqual(syncOut.triangles, other.triangles, $"Triangle parity at target {targetCount}");
                            CollectionAssert.AreEqual(syncOut.uv, other.uv, $"UV parity at target {targetCount}");
                            CollectionAssert.AreEqual(syncOut.tangents, other.tangents, $"Tangent parity at target {targetCount}");
                        }
                    }
                }
            }
            finally
            {
                FaQemReplayCache.Clear();
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(syncOut);
                Object.DestroyImmediate(asyncOut);
                Object.DestroyImmediate(batchOut);
                Object.DestroyImmediate(replayOut);
            }
        }

        [Test]
        public void ShouldSimplifyContinuousMultiTileInteriorWithoutFalseTileLocks()
        {
            const int cells = 8;
            const int stride = cells + 1;
            var verts = new Vector3[stride * stride];
            var uvs = new Vector2[verts.Length];
            var tris = new int[cells * cells * 6];
            for (var y = 0; y <= cells; y++)
            {
                for (var x = 0; x <= cells; x++)
                {
                    var i = y * stride + x;
                    var u = (float)x / cells;
                    var v = (float)y / cells;
                    verts[i] = new Vector3(u, v, 0f);
                    uvs[i] = new Vector2(u * 3f, v * 3f); // spans tiles 0..3 continuously with no seam
                }
            }
            var c = 0;
            for (var y = 0; y < cells; y++)
            for (var x = 0; x < cells; x++)
            {
                var i = y * stride + x;
                tris[c++] = i; tris[c++] = i + 1; tris[c++] = i + stride + 1;
                tris[c++] = i; tris[c++] = i + stride + 1; tris[c++] = i + stride;
            }
            var source = new Mesh { name = "MultiTileInterior", vertices = verts, uv = uvs, triangles = tris };
            source.RecalculateNormals();
            source.RecalculateTangents();
            var output = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 40 };
                MeshSimplifier.Simplify(source, target, options, output);
                var outTris = output.triangles.Length / 3;
                var uvWinding = CountUvWinding(output, expectedSign: 1);
                Assert.LessOrEqual(outTris, 44, "Continuous tiled UVs crossing integer boundaries must still simplify.");
                Assert.AreEqual(0, uvWinding.Flipped);
                Assert.AreEqual(0, uvWinding.ZeroArea);
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ShouldRejectNearDegenerateUvInversionsBelowThreshold(bool mirrored)
        {
            // Tiny-scale UV island (~5e-8 per edge -> signed area ~2.5e-15 < 1e-14) with a warped interior
            // so collapsing without strict nonzero sign preservation would invert or zero out near-degenerate UV faces.
            var source = BuildWarpedUvGrid(mirrored);
            var uvs = source.uv;
            const float uvScale = 2e-7f;
            for (var i = 0; i < uvs.Length; i++)
                uvs[i] *= uvScale;
            source.uv = uvs;

            var output = new Mesh();
            try
            {
                var expectedSign = mirrored ? -1 : 1;
                var srcUvs = source.uv;
                var srcTris = source.triangles;
                var tinyNonZeroCount = 0;
                for (var i = 0; i < srcTris.Length; i += 3)
                {
                    var a = srcUvs[srcTris[i]];
                    var b = srcUvs[srcTris[i + 1]];
                    var c = srcUvs[srcTris[i + 2]];
                    var s = ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
                    if (Math.Abs(s) > 0d && Math.Abs(s) < 1e-14d) tinyNonZeroCount++;
                    Assert.That(expectedSign > 0 ? s > 0d : s < 0d, Is.True, "Source tiny UV face must match expected winding.");
                }
                Assert.That(tinyNonZeroCount, Is.GreaterThan(0), "Fixture must contain nonzero UV triangles below 1e-14 area.");

                var options = MeshSimplifierOptions.Default;
                options.FaQem.ExperimentalJointUv = false;
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 48 };
                MeshSimplifier.Simplify(source, target, options, output);

                var outUvs = output.uv;
                var outTris = output.triangles;
                var flipped = 0;
                var zero = 0;
                for (var i = 0; i < outTris.Length; i += 3)
                {
                    var a = outUvs[outTris[i]];
                    var b = outUvs[outTris[i + 1]];
                    var c = outUvs[outTris[i + 2]];
                    var s = ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
                    if (s == 0d) zero++;
                    else if (expectedSign > 0 ? s < 0d : s > 0d) flipped++;
                }
                Assert.AreEqual(0, flipped, $"Near-degenerate UV island (mirrored={mirrored}) must not invert.");
                Assert.AreEqual(0, zero, $"Near-degenerate UV island (mirrored={mirrored}) must not collapse to zero area.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void ShouldSimplifyPlanarProjectedMatcapUvWithoutStarvingCleanTexturedSubmesh()
        {
            // Submesh 0: clean textured cloth strip (curved slightly so collapses have positive cost).
            // Submesh 1: planar-projected 3D cylinder (front=+UV, back=-UV, edge-on side walls=0 UV area)
            // matching real matcap clasp/ring hardware that previously froze under PreserveDegenerateMapping.
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var sub0 = new List<int>();
            var sub1 = new List<int>();

            const int stripX = 16;
            const int stripY = 3;
            for (var y = 0; y <= stripY; y++)
            {
                for (var x = 0; x <= stripX; x++)
                {
                    var u = (float)x / stripX;
                    var v = (float)y / stripY;
                    verts.Add(new Vector3(u * 0.2f, v * 0.04f, 0.004f * Mathf.Sin(u * Mathf.PI * 3f)));
                    uvs.Add(new Vector2(0.05f + 0.4f * u, 0.05f + 0.4f * v));
                }
            }
            var s0Stride = stripX + 1;
            for (var y = 0; y < stripY; y++)
            for (var x = 0; x < stripX; x++)
            {
                var i = y * s0Stride + x;
                sub0.Add(i); sub0.Add(i + 1); sub0.Add(i + s0Stride + 1);
                sub0.Add(i); sub0.Add(i + s0Stride + 1); sub0.Add(i + s0Stride);
            }

            // Submesh 1: closed planar-projected rectangular tube (4 flat sides -> 2 sides are exact edge-on
            // zero-area UV faces when projected along X/Y, 1 side is +UV, 1 side is -UV).
            var baseVert = verts.Count;
            const int ringSegs = 20;
            const int ringRows = 10;
            for (var r = 0; r <= ringRows; r++)
            {
                var y = 0.08f + 0.06f * ((float)r / ringRows);
                for (var s = 0; s < ringSegs; s++)
                {
                    // Square-ish cross section so side segments align strictly on constant X -> exact zero UV area!
                    var t = (float)s / ringSegs * 4f;
                    float x, z;
                    if (t < 1f) { x = -0.02f + 0.04f * t; z = 0.02f; }
                    else if (t < 2f) { x = 0.02f; z = 0.02f - 0.04f * (t - 1f); }
                    else if (t < 3f) { x = 0.02f - 0.04f * (t - 2f); z = -0.02f; }
                    else { x = -0.02f; z = -0.02f + 0.04f * (t - 3f); }
                    verts.Add(new Vector3(0.1f + x, y, z));
                    // Planar projection along Z onto UV (x, y): the two constant-X walls have exact zero UV area.
                    uvs.Add(new Vector2(0.75f + x * 4f, 0.55f + (y - 0.08f) * 4f));
                }
            }
            for (var r = 0; r < ringRows; r++)
            for (var s = 0; s < ringSegs; s++)
            {
                var sn = (s + 1) % ringSegs;
                var i00 = baseVert + r * ringSegs + s;
                var i10 = baseVert + r * ringSegs + sn;
                var i01 = baseVert + (r + 1) * ringSegs + s;
                var i11 = baseVert + (r + 1) * ringSegs + sn;
                sub1.Add(i00); sub1.Add(i10); sub1.Add(i11);
                sub1.Add(i00); sub1.Add(i11); sub1.Add(i01);
            }

            var source = new Mesh { name = "PlanarMatcapAndCloth" };
            source.vertices = verts.ToArray();
            source.uv = uvs.ToArray();
            source.subMeshCount = 2;
            source.SetTriangles(sub0, 0);
            source.SetTriangles(sub1, 1);
            source.RecalculateNormals();
            source.RecalculateTangents();
            source.RecalculateBounds();

            var output = new Mesh();
            try
            {
                var srcSub1Tris = sub1.Count / 3;
                var zeroUvCount = 0;
                for (var i = 0; i < sub1.Count; i += 3)
                {
                    var a = uvs[sub1[i]]; var b = uvs[sub1[i + 1]]; var c = uvs[sub1[i + 2]];
                    if (((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x) == 0d)
                        zeroUvCount++;
                }
                Assert.Greater(zeroUvCount, 50, "Fixture must contain edge-on zero-area UV faces in planar matcap submesh.");

                var options = MeshSimplifierOptions.Default;
                options.FaQem.ExperimentalUvEnabled = true;
                options.FaQem.ExperimentalJointUv = false;
                options.FaQem.MaxSurfaceDeviation = 0.002f;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = (sub0.Count + sub1.Count) / 3 / 3,
                };
                MeshSimplifier.Simplify(source, target, options, output);

                var outSub0Tris = output.GetTriangles(0);
                var outSub1Tris = output.GetTriangles(1);
                Assert.Less(outSub1Tris.Length / 3, srcSub1Tris / 2,
                    $"Planar-projected matcap submesh should simplify below 50% ({outSub1Tris.Length / 3}/{srcSub1Tris}) instead of freezing on zero-area UV faces.");
                Assert.GreaterOrEqual(outSub0Tris.Length / 3, 24,
                    $"Matcap simplification must leave adequate triangle budget on the curved textured cloth submesh (retained {outSub0Tris.Length / 3}).");

                // Submesh 0 (clean textured fabric strip) must retain zero UV inversions.
                var outUv = output.uv;
                var sub0Flips = 0;
                for (var i = 0; i < outSub0Tris.Length; i += 3)
                {
                    var a = outUv[outSub0Tris[i]]; var b = outUv[outSub0Tris[i + 1]]; var c = outUv[outSub0Tris[i + 2]];
                    var det = ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
                    if (det <= 0d) sub0Flips++;
                }
                Assert.AreEqual(0, sub0Flips, "Clean textured fabric submesh must keep zero UV foldovers.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ShouldNotUnfoldZeroAreaRimSliverOppositeToCleanUvStar(bool mirrored)
        {
            // Clean textured cloth panel with an extruded 1D zero-area UV rim along u = 1 (like Me_Skirt hem).
            // Degenerate rim triangles may unfold ONLY consistently with the neighboring clean UV star,
            // never backwards to create a UV foldover edge.
            const int cols = 12;
            const int rows = 5; // rows 0..3 = textured cloth, rows 3..5 = 1D UV rim clamped at u=0.9f
            const float rimU = 0.9f;
            var stride = cols + 1;
            var verts = new Vector3[stride * (rows + 1)];
            var uvs = new Vector2[verts.Length];
            var tris = new List<int>();
            for (var r = 0; r <= rows; r++)
            {
                for (var c = 0; c <= cols; c++)
                {
                    var idx = r * stride + c;
                    var x = (float)c / cols;
                    var y = r <= 3 ? (float)r / 3f : 1f;
                    var baseZ = 0.03f * Mathf.Sin(x * Mathf.PI * 2f);
                    var z = baseZ + Mathf.Max(0, r - 3) * 0.02f;
                    verts[idx] = new Vector3(x, y, z);
                    // Use the exact same literal rimU for r == 3, 4, 5 (avoiding 1-ULP float drift from 0.1f + 0.8f * 1f).
                    var u = r >= 3 ? rimU : 0.1f + 0.8f * ((float)r / 3f);
                    var v = 0.1f + 0.8f * x;
                    uvs[idx] = new Vector2(mirrored ? 1f - u : u, v);
                }
            }
            for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
            {
                var i = r * stride + c;
                tris.Add(i); tris.Add(i + 1); tris.Add(i + stride + 1);
                tris.Add(i); tris.Add(i + stride + 1); tris.Add(i + stride);
            }

            var source = new Mesh { name = mirrored ? "ZeroRimMirrored" : "ZeroRim", vertices = verts, uv = uvs, triangles = tris.ToArray() };
            source.RecalculateNormals();
            source.RecalculateTangents();
            var output = new Mesh();
            try
            {
                // Verify fixture preconditions: exactly 72 consistently-oriented textured tris and 48 exact zero-area rim tris.
                var expectedSign = mirrored ? 1 : -1;
                var srcTextured = 0;
                var srcExactZero = 0;
                for (var t = 0; t < tris.Count; t += 3)
                {
                    var a = uvs[tris[t]]; var b = uvs[tris[t + 1]]; var c = uvs[tris[t + 2]];
                    var area = ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
                    if (area == 0d) srcExactZero++;
                    else
                    {
                        Assert.IsTrue(expectedSign > 0 ? area > 0d : area < 0d,
                            $"Source textured face must match expected sign (mirrored={mirrored}, area={area:E3}).");
                        srcTextured++;
                    }
                }
                Assert.AreEqual(72, srcTextured);
                Assert.AreEqual(48, srcExactZero);

                var options = MeshSimplifierOptions.Default;
                options.FaQem.ExperimentalUvEnabled = true;
                options.FaQem.ExperimentalJointUv = false;
                options.FaQem.MaxSurfaceDeviation = 0.02f;
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 40 };
                MeshSimplifier.Simplify(source, target, options, output);

                var outUv = output.uv;
                var outTris = output.triangles;
                Assert.Less(outTris.Length / 3, source.triangles.Length / 3);

                // Verify every surviving nonzero UV triangle keeps the exact expected winding (catching both
                // foldover edges AND isolated backwards-unfolded rim triangles) and that textured faces survive.
                var survivingTextured = 0;
                var wrongSign = 0;
                for (var t = 0; t < outTris.Length; t += 3)
                {
                    var a = outUv[outTris[t]]; var b = outUv[outTris[t + 1]]; var c = outUv[outTris[t + 2]];
                    var area = ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
                    if (area == 0d) continue;
                    if (expectedSign > 0 ? area > 0d : area < 0d) survivingTextured++;
                    else wrongSign++;
                }
                Assert.Greater(survivingTextured, 0, "Textured panel triangles must survive simplification.");
                Assert.AreEqual(0, wrongSign, $"Zero-area UV rim (mirrored={mirrored}) must not unfold opposite to the clean UV star.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void UvSignedAreaPreservesExactSignUnderSevereCancellation()
        {
            var a = new Unity.Mathematics.float2(1f, 1f);
            var b = new Unity.Mathematics.float2(0f, 0f);
            var baseCoord = MathF.Pow(2f, -34f);
            var step = MathF.Pow(2f, -57f);
            var cNeg = new Unity.Mathematics.float2(baseCoord, baseCoord + step);
            var cPos = new Unity.Mathematics.float2(baseCoord + step, baseCoord);
            var cZero = new Unity.Mathematics.float2(baseCoord, baseCoord);

            Assert.AreNotEqual(cNeg.x, cNeg.y, "Test coordinates must be distinct float values.");
            Assert.Less(SimplifyJob.UvSignedArea(a, b, cNeg), 0d,
                "Exact orientation predicate must return negative area instead of canceling to zero.");
            Assert.Greater(SimplifyJob.UvSignedArea(a, b, cPos), 0d,
                "Swapping C coordinates must return positive area instead of canceling to zero.");
            Assert.AreEqual(0d, SimplifyJob.UvSignedArea(a, b, cZero),
                "Exactly collinear UV coordinates must still return zero.");
        }
    }
}
