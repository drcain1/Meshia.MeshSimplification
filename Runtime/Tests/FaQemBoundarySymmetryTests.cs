#nullable enable
using System;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Tests
{
    public class FaQemBoundarySymmetryTests
    {
        private static Mesh BuildEllipticalBoundaryFan(int[]? oldToNew = null)
        {
            const int n = 12;
            var baseVerts = new Vector3[n];
            for (var i = 0; i < n; i++)
            {
                var phi = 2f * Mathf.PI * i / n;
                var theta = phi + 0.12f * Mathf.Sin(3f * phi);
                baseVerts[i] = new Vector3(Mathf.Cos(theta), 0.65f * Mathf.Sin(theta), 0f);
            }

            var verts = new Vector3[n];
            var tris = new int[10 * 3];
            for (var i = 0; i < n; i++)
            {
                var dst = oldToNew != null ? oldToNew[i] : i;
                verts[dst] = baseVerts[i];
            }
            for (var j = 1; j <= 10; j++)
            {
                var o = (j - 1) * 3;
                tris[o] = oldToNew != null ? oldToNew[0] : 0;
                tris[o + 1] = oldToNew != null ? oldToNew[j] : j;
                tris[o + 2] = oldToNew != null ? oldToNew[j + 1] : j + 1;
            }

            var mesh = new Mesh { name = "EllipticalBoundaryFan" };
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static double ComputeSignedAreaXY(Mesh mesh)
        {
            var v = mesh.vertices;
            var t = mesh.triangles;
            var sum = 0d;
            for (var i = 0; i < t.Length; i += 3)
            {
                var a = v[t[i]];
                var b = v[t[i + 1]];
                var c = v[t[i + 2]];
                sum += ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
            }
            return 0.5d * sum;
        }

        private static double ComputeMaxRimDisplacement(Mesh source, Mesh output)
        {
            var srcV = source.vertices;
            var outV = output.vertices;
            var outT = output.triangles;
            var maxDisp = 0d;
            for (var i = 0; i < srcV.Length; i++)
            {
                var p = srcV[i];
                var bestSq = double.PositiveInfinity;
                for (var ti = 0; ti < outT.Length; ti += 3)
                {
                    var a = outV[outT[ti]];
                    var b = outV[outT[ti + 1]];
                    var c = outV[outT[ti + 2]];
                    var dSq = FaQemSurfaceEnvelope.PointTriangleDistanceSquared(
                        new Unity.Mathematics.double3(p.x, p.y, p.z),
                        new Unity.Mathematics.double3(a.x, a.y, a.z),
                        new Unity.Mathematics.double3(b.x, b.y, b.z),
                        new Unity.Mathematics.double3(c.x, c.y, c.z));
                    if (dSq < bestSq) bestSq = dSq;
                }
                if (bestSq > maxDisp) maxDisp = bestSq;
            }
            return Math.Sqrt(maxDisp);
        }

        [TestCase(10)]
        [TestCase(9)]
        [TestCase(6)]
        public void ShouldPreserveOpenBoundaryAreaSymmetricallyUnderReversedNumbering(int targetTriangles)
        {
            var reversedMap = new int[12];
            for (var i = 0; i < 12; i++) reversedMap[i] = 11 - i;

            var orig = BuildEllipticalBoundaryFan(null);
            var rev = BuildEllipticalBoundaryFan(reversedMap);
            var origOut = new Mesh();
            var revOut = new Mesh();
            var origZeroOut = new Mesh();
            var revZeroOut = new Mesh();
            try
            {
                var srcArea = ComputeSignedAreaXY(orig);
                Assert.That(ComputeSignedAreaXY(rev), Is.EqualTo(srcArea).Within(1e-6d));

                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = false;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = targetTriangles,
                };

                MeshSimplifier.Simplify(orig, target, options, origOut);
                MeshSimplifier.Simplify(rev, target, options, revOut);

                var origArea = ComputeSignedAreaXY(origOut);
                var revArea = ComputeSignedAreaXY(revOut);
                var origDisp = ComputeMaxRimDisplacement(orig, origOut);
                var revDisp = ComputeMaxRimDisplacement(rev, revOut);

                var zeroOpts = options;
                zeroOpts.FaQem.BoundaryWeight = 0f;
                MeshSimplifier.Simplify(orig, target, zeroOpts, origZeroOut);
                MeshSimplifier.Simplify(rev, target, zeroOpts, revZeroOut);
                var origZeroArea = ComputeSignedAreaXY(origZeroOut);
                var revZeroArea = ComputeSignedAreaXY(revZeroOut);

                TestContext.WriteLine(
                    $"EllipticalFan target={targetTriangles}: inputArea={srcArea:F6} | " +
                    $"default origArea={origArea:F6} (loss={(1d - origArea / srcArea) * 100d:F2}%, rimDisp={origDisp:F5}) vs " +
                    $"revArea={revArea:F6} (loss={(1d - revArea / srcArea) * 100d:F2}%, rimDisp={revDisp:F5}) | " +
                    $"w=0 orig={origZeroArea:F6} vs rev={revZeroArea:F6}");

                Assert.AreEqual(origOut.triangles.Length / 3, revOut.triangles.Length / 3, "Achieved triangle count must match.");
                Assert.That(revArea, Is.EqualTo(origArea).Within(1e-4d),
                    $"Reversed vertex numbering must not bias open-boundary area (orig={origArea:F6}, rev={revArea:F6}).");
                Assert.That(revDisp, Is.EqualTo(origDisp).Within(1e-4d),
                    $"Reversed vertex numbering must not bias open-boundary rim displacement (orig={origDisp:F5}, rev={revDisp:F5}).");
            }
            finally
            {
                Object.DestroyImmediate(orig);
                Object.DestroyImmediate(rev);
                Object.DestroyImmediate(origOut);
                Object.DestroyImmediate(revOut);
                Object.DestroyImmediate(origZeroOut);
                Object.DestroyImmediate(revZeroOut);
            }
        }

        [TestCase(9)]
        [TestCase(6)]
        public void ShouldMaintainConsistentOpenBoundarySilhouetteAcrossVertexPermutations(int targetTriangles)
        {
            var permutations = new[]
            {
                new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 },
                new[] { 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0 },
                new[] { 5, 0, 11, 2, 8, 1, 9, 4, 10, 3, 7, 6 },
                new[] { 3, 7, 1, 10, 4, 0, 8, 2, 11, 6, 9, 5 },
                new[] { 6, 9, 11, 2, 0, 5, 8, 3, 1, 10, 4, 7 },
            };

            var options = MeshSimplifierOptions.Default;
            options.PreserveBorderEdges = false;
            var target = new MeshSimplificationTarget
            {
                Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                Value = targetTriangles,
            };

            var minArea = double.PositiveInfinity;
            var maxArea = double.NegativeInfinity;
            var minDisp = double.PositiveInfinity;
            var maxDisp = double.NegativeInfinity;
            var areas = new double[permutations.Length];

            for (var p = 0; p < permutations.Length; p++)
            {
                var src = BuildEllipticalBoundaryFan(permutations[p]);
                var dst = new Mesh();
                try
                {
                    MeshSimplifier.Simplify(src, target, options, dst);
                    var area = ComputeSignedAreaXY(dst);
                    var disp = ComputeMaxRimDisplacement(src, dst);
                    areas[p] = area;
                    minArea = Math.Min(minArea, area);
                    maxArea = Math.Max(maxArea, area);
                    minDisp = Math.Min(minDisp, disp);
                    maxDisp = Math.Max(maxDisp, disp);
                }
                finally
                {
                    Object.DestroyImmediate(src);
                    Object.DestroyImmediate(dst);
                }
            }

            TestContext.WriteLine(
                $"Permutations target={targetTriangles}: area range [{minArea:F6}, {maxArea:F6}] (spread={maxArea - minArea:F6}), " +
                $"rimDisp range [{minDisp:F5}, {maxDisp:F5}], areas=[{string.Join(", ", Array.ConvertAll(areas, a => a.ToString("F6")))}]");

            Assert.That(maxArea - minArea, Is.LessThan(1e-4d),
                $"Boundary area must not drift across vertex permutations (min={minArea:F6}, max={maxArea:F6}).");
            Assert.That(maxDisp - minDisp, Is.LessThan(1e-4d),
                $"Max rim displacement must not drift across vertex permutations (min={minDisp:F5}, max={maxDisp:F5}).");
        }

        private static Mesh BuildOpenCurvedGrid(int nx, int ny, bool flat = false)
        {
            var verts = new Vector3[(nx + 1) * (ny + 1)];
            var uvs = new Vector2[verts.Length];
            var tris = new int[nx * ny * 6];
            for (var y = 0; y <= ny; y++)
            {
                for (var x = 0; x <= nx; x++)
                {
                    var u = (float)x / nx;
                    var v = (float)y / ny;
                    var i = y * (nx + 1) + x;
                    var z = flat ? 0f : 0.08f * Mathf.Sin(u * Mathf.PI * 2f) * Mathf.Cos(v * Mathf.PI);
                    verts[i] = new Vector3(u, v, z);
                    uvs[i] = new Vector2(u, v);
                }
            }
            var ti = 0;
            for (var y = 0; y < ny; y++)
            {
                for (var x = 0; x < nx; x++)
                {
                    var i00 = y * (nx + 1) + x;
                    var i10 = i00 + 1;
                    var i01 = i00 + (nx + 1);
                    var i11 = i01 + 1;
                    tris[ti++] = i00; tris[ti++] = i01; tris[ti++] = i10;
                    tris[ti++] = i10; tris[ti++] = i01; tris[ti++] = i11;
                }
            }
            var mesh = new Mesh { name = flat ? "OpenStraightGrid" : "OpenCurvedGrid" };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh BuildSplitSeamOpenCylinder(int segs, int rings)
        {
            var cols = segs + 1;
            var verts = new Vector3[cols * (rings + 1)];
            var uvs = new Vector2[verts.Length];
            var tris = new int[segs * rings * 6];
            for (var r = 0; r <= rings; r++)
            {
                var v = (float)r / rings;
                var radius = 0.45f + 0.08f * Mathf.Sin(v * Mathf.PI);
                for (var s = 0; s <= segs; s++)
                {
                    var u = (float)s / segs;
                    var angle = (s == segs ? 0f : u) * Mathf.PI * 2f;
                    var idx = r * cols + s;
                    verts[idx] = new Vector3(radius * Mathf.Cos(angle), v, radius * Mathf.Sin(angle));
                    uvs[idx] = new Vector2(u, v);
                }
            }
            var ti = 0;
            for (var r = 0; r < rings; r++)
            {
                for (var s = 0; s < segs; s++)
                {
                    var i00 = r * cols + s;
                    var i10 = i00 + 1;
                    var i01 = i00 + cols;
                    var i11 = i01 + 1;
                    tris[ti++] = i00; tris[ti++] = i01; tris[ti++] = i10;
                    tris[ti++] = i10; tris[ti++] = i01; tris[ti++] = i11;
                }
            }
            var mesh = new Mesh { name = "SplitSeamOpenCylinder" };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh BuildOpenDoubleSidedSheet(int nx, int ny, float thickness)
        {
            var sideVerts = (nx + 1) * (ny + 1);
            var verts = new Vector3[sideVerts * 2];
            var uvs = new Vector2[verts.Length];
            var tris = new int[nx * ny * 12];
            for (var y = 0; y <= ny; y++)
            {
                for (var x = 0; x <= nx; x++)
                {
                    var u = (float)x / nx;
                    var v = (float)y / ny;
                    var z = 0.05f * Mathf.Sin(u * Mathf.PI) * Mathf.Sin(v * Mathf.PI);
                    var i = y * (nx + 1) + x;
                    verts[i] = new Vector3(u, v, z + 0.5f * thickness);
                    verts[sideVerts + i] = new Vector3(u, v, z - 0.5f * thickness);
                    uvs[i] = new Vector2(u, v);
                    uvs[sideVerts + i] = new Vector2(u, v);
                }
            }
            var ti = 0;
            for (var y = 0; y < ny; y++)
            {
                for (var x = 0; x < nx; x++)
                {
                    var i00 = y * (nx + 1) + x;
                    var i10 = i00 + 1;
                    var i01 = i00 + (nx + 1);
                    var i11 = i01 + 1;
                    tris[ti++] = i00; tris[ti++] = i01; tris[ti++] = i10;
                    tris[ti++] = i10; tris[ti++] = i01; tris[ti++] = i11;

                    var b00 = sideVerts + i00;
                    var b10 = sideVerts + i10;
                    var b01 = sideVerts + i01;
                    var b11 = sideVerts + i11;
                    tris[ti++] = b00; tris[ti++] = b10; tris[ti++] = b01;
                    tris[ti++] = b10; tris[ti++] = b11; tris[ti++] = b01;
                }
            }
            var mesh = new Mesh { name = "OpenDoubleSidedSheet" };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        [TestCase("straight_grid")]
        [TestCase("curved_grid")]
        [TestCase("seam_cylinder")]
        [TestCase("thin_shell")]
        public async System.Threading.Tasks.Task ShouldMatchDirectBoundaryAreaCostAndMaintainParityAcrossCollapsePaths(string fixture)
        {
            var src = fixture == "straight_grid"
                ? BuildOpenCurvedGrid(12, 12, flat: true)
                : fixture == "curved_grid"
                    ? BuildOpenCurvedGrid(14, 14, flat: false)
                    : fixture == "seam_cylinder"
                        ? BuildSplitSeamOpenCylinder(18, 10)
                        : BuildOpenDoubleSidedSheet(12, 12, 0.004f);
            var directOut = new Mesh();
            var syncOut = new Mesh();
            var asyncOut = new Mesh();
            var batchOut = new Mesh();
            var replayOut = new Mesh();
            try
            {
                FaQemReplayCache.Clear();
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = false;
                options.FaQem.MaxSurfaceDeviation = 0f;
                options.FaQem.AllowWeldedSeamCollapse = fixture == "seam_cylinder";

                var srcTris = src.triangles.Length / 3;
                var targetCount = Math.Max(20, srcTris / 3);
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = targetCount,
                };

                // Differential check against uncached ComputeFaQemStarAreaCost across the full collapse sequence.
                MeshSimplifier.ForceDirectBoundaryAreaCostForTests = true;
                try
                {
                    MeshSimplifier.Simplify(src, target, options, directOut);
                }
                finally
                {
                    MeshSimplifier.ForceDirectBoundaryAreaCostForTests = false;
                }

                MeshSimplifier.Simplify(src, target, options, syncOut);
                var outTris = syncOut.triangles.Length / 3;
                Assert.That(outTris, Is.LessThan((int)(srcTris * 0.6)), $"{fixture}: fixture must perform substantial open-border simplification.");

                CollectionAssert.AreEqual(directOut.triangles, syncOut.triangles, $"{fixture}: cached boundary area cost diverged in collapse topology from direct star cost.");
                Assert.AreEqual(directOut.vertexCount, syncOut.vertexCount, $"{fixture}: cached boundary area cost changed vertex count.");
                var dVerts = directOut.vertices;
                var sVerts = syncOut.vertices;
                var maxDiff = 0f;
                for (var i = 0; i < dVerts.Length; i++)
                    maxDiff = Math.Max(maxDiff, Vector3.Distance(dVerts[i], sVerts[i]));
                Assert.That(maxDiff, Is.LessThan(1e-6f), $"{fixture}: cached boundary area cost diverged in vertex positions (maxDiff={maxDiff:E3}).");

                var profile = MeshSimplifier.MeasureFaQemCounts(src, 0, options);
                Assert.IsTrue(profile.TryGetOutput(targetCount, out var profileTris), $"{fixture}: count profile failed.");
                Assert.AreEqual(outTris, profileTris, $"{fixture}: count profile mismatch.");

                await MeshSimplifier.SimplifyAsync(src, target, options, null, asyncOut);
                MeshSimplifier.SimplifyBatch(new[] { (src, target, options, batchOut) });
                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(src, options);
                await replay.WriteAsync(targetCount, replayOut);

                foreach (var other in new[] { asyncOut, batchOut, replayOut })
                {
                    CollectionAssert.AreEqual(syncOut.vertices, other.vertices, $"{fixture}: vertex parity mismatch.");
                    CollectionAssert.AreEqual(syncOut.triangles, other.triangles, $"{fixture}: triangle parity mismatch.");
                    CollectionAssert.AreEqual(syncOut.uv, other.uv, $"{fixture}: UV parity mismatch.");
                }
            }
            finally
            {
                MeshSimplifier.ForceDirectBoundaryAreaCostForTests = false;
                FaQemReplayCache.Clear();
                Object.DestroyImmediate(src);
                Object.DestroyImmediate(directOut);
                Object.DestroyImmediate(syncOut);
                Object.DestroyImmediate(asyncOut);
                Object.DestroyImmediate(batchOut);
                Object.DestroyImmediate(replayOut);
            }
        }
    }
}
