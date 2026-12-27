#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Tests
{
    public class FaQemActiveBlendShapeTests
    {
        private static Mesh BuildHalfCurvedBlendShapeGrid(int cols = 20, int rows = 12)
        {
            var vertCols = cols + 1;
            var vertRows = rows + 1;
            var vertices = new Vector3[vertCols * vertRows];
            var uvs = new Vector2[vertices.Length];
            var deltas = new Vector3[vertices.Length];
            var tris = new int[cols * rows * 6];

            for (var r = 0; r < vertRows; r++)
            {
                var v = (float)r / rows;
                var y = v - 0.5f;
                for (var c = 0; c < vertCols; c++)
                {
                    var u = (float)c / cols;
                    var x = (u - 0.5f) * 2f; // [-1, 1]
                    var idx = r * vertCols + c;
                    vertices[idx] = new Vector3(x, y, 0f);
                    uvs[idx] = new Vector2(u, v);
                    if (x > 0f)
                    {
                        var ridge = Mathf.Sin(x * Mathf.PI * 2f) * Mathf.Cos(y * Mathf.PI);
                        deltas[idx] = new Vector3(0f, 0f, 0.22f * ridge);
                    }
                }
            }

            var t = 0;
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    var a = r * vertCols + c;
                    var b = a + 1;
                    var d = a + vertCols;
                    var e = d + 1;
                    tris[t++] = a; tris[t++] = d; tris[t++] = b;
                    tris[t++] = b; tris[t++] = d; tris[t++] = e;
                }
            }

            var mesh = new Mesh { name = "HalfCurvedBlendShapeGrid" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.AddBlendShapeFrame("CurvedRight", 100f, deltas, null, null);
            return mesh;
        }

        private static float EvaluateAnalyticalDisplayedZ(float x, float y)
        {
            if (x <= 0f) return 0f;
            return 0.22f * Mathf.Sin(x * Mathf.PI * 2f) * Mathf.Cos(y * Mathf.PI);
        }

        private static float ComputeDisplayedSurfaceRmsOnRightHalf(Mesh mesh)
        {
            var verts = mesh.vertices;
            var tris = mesh.triangles;
            var deltas = new Vector3[verts.Length];
            mesh.GetBlendShapeFrameVertices(0, 0, deltas, null, null);

            double sqSum = 0d;
            double areaSum = 0d;
            for (var i = 0; i < tris.Length; i += 3)
            {
                var i0 = tris[i];
                var i1 = tris[i + 1];
                var i2 = tris[i + 2];
                var p0 = verts[i0] + deltas[i0];
                var p1 = verts[i1] + deltas[i1];
                var p2 = verts[i2] + deltas[i2];
                var area = Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5f;
                if (area <= 1e-8f) continue;

                // Sample triangle centroid in displayed space against exact analytical surface.
                var c = (p0 + p1 + p2) / 3f;
                if (c.x <= 0.05f) continue;
                var expectedZ = EvaluateAnalyticalDisplayedZ(c.x, c.y);
                var err = c.z - expectedZ;
                sqSum += (double)err * err * area;
                areaSum += area;
            }
            return areaSum > 0d ? (float)Math.Sqrt(sqSum / areaSum) : 0f;
        }

        [Test]
        public void ActiveBlendShapeCurvaturePreservesDisplayedSilhouetteBetterThanRestOnly()
        {
            var source = BuildHalfCurvedBlendShapeGrid();
            var restOnlyOut = new Mesh();
            var activeOut = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.MaxSurfaceDeviation = 0f;
                options.FaQem.ExperimentalUvEnabled = false;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 160,
                };
                var inputs = FaQemInputs.FromActiveBlendShapes(
                    new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 100f) }));

                MeshSimplifier.Simplify(source, target, options, null, restOnlyOut, null, null);
                MeshSimplifier.Simplify(source, target, options, null, activeOut, null, inputs);

                Assert.That(restOnlyOut.triangles.Length / 3, Is.LessThanOrEqualTo(162));
                Assert.That(activeOut.triangles.Length / 3, Is.LessThanOrEqualTo(162));

                var restOnlyRms = ComputeDisplayedSurfaceRmsOnRightHalf(restOnlyOut);
                var activeRms = ComputeDisplayedSurfaceRmsOnRightHalf(activeOut);

                var restRightVerts = 0;
                foreach (var v in restOnlyOut.vertices) if (v.x > 0.05f) restRightVerts++;
                var activeRightVerts = 0;
                foreach (var v in activeOut.vertices) if (v.x > 0.05f) activeRightVerts++;

                Assert.That(activeRightVerts, Is.GreaterThan(restRightVerts),
                    $"Expected active blendshape QEM to allocate more vertices to the curved right half ({activeRightVerts} vs {restRightVerts}).");
                Assert.That(activeRms, Is.LessThan(restOnlyRms * 0.65f),
                    $"Expected active blendshape QEM to substantially reduce displayed-shape RMS ({activeRms:F5} vs {restOnlyRms:F5}).");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(restOnlyOut);
                Object.DestroyImmediate(activeOut);
            }
        }

        [Test]
        public void MultiFrameBlendShapeInterpolationMatchesUnityPiecewiseLinearWeights()
        {
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.AddBlendShapeFrame("Multi", 50f, new[] { new Vector3(0, 0, 1f), Vector3.zero, Vector3.zero }, null, null);
                mesh.AddBlendShapeFrame("Multi", 100f, new[] { new Vector3(0, 0, 4f), Vector3.zero, Vector3.zero }, null, null);

                float EvalZ(float weight)
                {
                    var active = new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, weight) });
                    using var deltas = new NativeList<float3>(Allocator.Temp);
                    active.FillCombinedDeltas(mesh, deltas);
                    return deltas.Length > 0 ? deltas[0].z : 0f;
                }

                Assert.That(EvalZ(25f), Is.EqualTo(0.5f).Within(1e-5f));
                Assert.That(EvalZ(50f), Is.EqualTo(1.0f).Within(1e-5f));
                Assert.That(EvalZ(75f), Is.EqualTo(2.5f).Within(1e-5f));
                Assert.That(EvalZ(100f), Is.EqualTo(4.0f).Within(1e-5f));
                Assert.That(EvalZ(125f), Is.EqualTo(5.5f).Within(1e-5f));
                Assert.That(EvalZ(-25f), Is.EqualTo(-0.5f).Within(1e-5f));
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public async Task ActiveBlendShapeParityAcrossSyncAsyncBatchReplayAndCacheInvalidation()
        {
            var source = BuildHalfCurvedBlendShapeGrid(14, 10);
            var syncOut = new Mesh();
            var asyncOut = new Mesh();
            var batchOut = new Mesh();
            var analysisOut = new Mesh();
            var replayOut = new Mesh();
            var differentWeightOut = new Mesh();
            try
            {
                FaQemReplayCache.Clear();
                var options = MeshSimplifierOptions.Default;
                options.FaQem.MaxSurfaceDeviation = 0f;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 110,
                };
                var inputs100 = FaQemInputs.FromActiveBlendShapes(
                    new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 100f) }));
                var inputs25 = FaQemInputs.FromActiveBlendShapes(
                    new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 25f) }));

                MeshSimplifier.Simplify(source, target, options, null, syncOut, null, inputs100);
                await MeshSimplifier.SimplifyAsync(source, target, options, null, asyncOut, null, inputs100, default);
                MeshSimplifier.SimplifyBatch(
                    new[] { (source, target, options, (System.Collections.BitArray?)null, batchOut) },
                    countProfiles: null,
                    protections: null,
                    faQemInputs: new[] { inputs100 });

                var profile = MeshSimplifier.MeasureFaQemCounts(source, 0, options, null, null, inputs100);
                Assert.IsTrue(profile.TryGetOutput(110, out var profileTris));
                Assert.AreEqual(syncOut.triangles.Length / 3, profileTris);

                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(source, options, null, null, default, false, inputs100);
                await replay.WriteAsync(110, replayOut);
                Assert.AreEqual(1, FaQemReplayCache.EntryCount);

                var analysisProfiles = new List<FaQemCountProfile?>();
                MeshSimplifier.SimplifyBatchForAnalysis(
                    new[] { (source, target, options, (System.Collections.BitArray?)null, analysisOut) },
                    analysisProfiles,
                    protections: null,
                    recordFullProfilesForFullDetail: true,
                    faQemInputs: new[] { inputs100 });
                Assert.AreEqual(1, FaQemReplayCache.EntryCount, "SimplifyBatchForAnalysis should hit the warm replay entry.");

                CollectionAssert.AreEqual(syncOut.vertices, asyncOut.vertices);
                CollectionAssert.AreEqual(syncOut.vertices, batchOut.vertices);
                CollectionAssert.AreEqual(syncOut.vertices, replayOut.vertices);
                CollectionAssert.AreEqual(syncOut.vertices, analysisOut.vertices);
                CollectionAssert.AreEqual(syncOut.triangles, replayOut.triangles);

                // Changing weight must miss the cache and produce a separate cache entry.
                var replay25 = await MeshSimplifier.PrepareFaQemReplayAsync(source, options, null, null, default, false, inputs25);
                await replay25.WriteAsync(110, differentWeightOut);
                Assert.AreEqual(2, FaQemReplayCache.EntryCount);

                // Mutating the active blendshape's vertex deltas in place must also miss the cache.
                var invertedDeltas = new Vector3[source.vertexCount];
                source.GetBlendShapeFrameVertices(0, 0, invertedDeltas, null, null);
                for (var i = 0; i < invertedDeltas.Length; i++) invertedDeltas[i] = -invertedDeltas[i] * 2f;
                source.ClearBlendShapes();
                source.AddBlendShapeFrame("CurvedRight", 100f, invertedDeltas, null, null);
                await MeshSimplifier.PrepareFaQemReplayAsync(source, options, null, null, default, false, inputs100);
                Assert.AreEqual(3, FaQemReplayCache.EntryCount, "Mutating active blendshape deltas must invalidate FaQemReplayCache.");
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
                Object.DestroyImmediate(differentWeightOut);
            }
        }

        [Test]
        public void ActiveBlendShapePreservesProtectedAreasImmutably()
        {
            var source = BuildHalfCurvedBlendShapeGrid(12, 8);
            var output = new Mesh();
            try
            {
                var srcVerts = source.vertices;
                var srcDeltas = new Vector3[srcVerts.Length];
                source.GetBlendShapeFrameVertices(0, 0, srcDeltas, null, null);
                var mask = new bool[srcVerts.Length];
                var protectedCoords = new List<(Vector3 Pos, Vector3 Delta)>();
                for (var i = 0; i < srcVerts.Length; i++)
                {
                    if (srcVerts[i].x > 0.4f && srcVerts[i].y > 0f)
                    {
                        mask[i] = true;
                        protectedCoords.Add((srcVerts[i], srcDeltas[i]));
                    }
                }
                var protection = new ProtectedVertexSelection(mask);
                var inputs = FaQemInputs.FromActiveBlendShapes(
                    new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 100f) }));
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 70,
                };

                MeshSimplifier.Simplify(source, target, MeshSimplifierOptions.Default, null, output, protection, inputs);

                var outVerts = output.vertices;
                var outDeltas = new Vector3[outVerts.Length];
                output.GetBlendShapeFrameVertices(0, 0, outDeltas, null, null);
                foreach (var (pos, delta) in protectedCoords)
                {
                    var found = false;
                    for (var j = 0; j < outVerts.Length; j++)
                    {
                        if (outVerts[j] == pos && outDeltas[j] == delta)
                        {
                            found = true;
                            break;
                        }
                    }
                    Assert.IsTrue(found, $"Protected vertex {pos} with delta {delta} was altered or removed.");
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void FromRendererMapsActiveBlendShapesByNameAcrossCutMesh()
        {
            var go = new GameObject("ActiveBlendShapeSMR");
            var originalMesh = new Mesh();
            var cutMesh = new Mesh();
            try
            {
                var verts = new[] { Vector3.zero, Vector3.right, Vector3.up };
                var tris = new[] { 0, 1, 2 };
                originalMesh.vertices = verts;
                originalMesh.triangles = tris;
                originalMesh.AddBlendShapeFrame("Unused", 100f, new[] { Vector3.forward, Vector3.zero, Vector3.zero }, null, null);
                originalMesh.AddBlendShapeFrame("SlimFit", 100f, new[] { Vector3.up * 0.1f, Vector3.zero, Vector3.zero }, null, null);

                cutMesh.vertices = verts;
                cutMesh.triangles = tris;
                cutMesh.AddBlendShapeFrame("SlimFit", 100f, new[] { Vector3.up * 0.1f, Vector3.zero, Vector3.zero }, null, null);

                var smr = go.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = originalMesh;
                smr.SetBlendShapeWeight(0, 0f);
                smr.SetBlendShapeWeight(1, 85f);

                var direct = ActiveBlendShapeWeights.FromRenderer(smr);
                Assert.IsNotNull(direct);
                Assert.AreEqual(1, direct!.Count);
                Assert.AreEqual(1, direct[0].ShapeIndex);
                Assert.AreEqual(85f, direct[0].Weight, 1e-5f);

                var mapped = ActiveBlendShapeWeights.FromRenderer(smr, cutMesh);
                Assert.IsNotNull(mapped);
                Assert.AreEqual(1, mapped!.Count);
                Assert.AreEqual(0, mapped[0].ShapeIndex);
                Assert.AreEqual(85f, mapped[0].Weight, 1e-5f);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(originalMesh);
                Object.DestroyImmediate(cutMesh);
            }
        }

        [Test]
        public void ShrinkToZeroActiveBlendShapeSimplifiesCleanlyWithoutNaN()
        {
            var source = BuildHalfCurvedBlendShapeGrid(10, 8);
            var output = new Mesh();
            try
            {
                var verts = source.vertices;
                var shrinkDeltas = new Vector3[verts.Length];
                for (var i = 0; i < verts.Length; i++) shrinkDeltas[i] = -verts[i]; // collapses entire mesh to origin
                source.ClearBlendShapes();
                source.AddBlendShapeFrame("HideShrink", 100f, shrinkDeltas, null, null);

                var inputs = FaQemInputs.FromActiveBlendShapes(
                    new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 100f) }));
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 60,
                };

                MeshSimplifier.Simplify(source, target, MeshSimplifierOptions.Default, null, output, null, inputs);

                Assert.That(output.triangles.Length / 3, Is.LessThan(source.triangles.Length / 3));
                foreach (var v in output.vertices)
                {
                    Assert.IsTrue(float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z));
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        private static Mesh BuildInPlaneWaveGrid(bool skinned, bool shrinkLeftHalf = false)
        {
            const int cells = 12;
            const int stride = cells + 1;
            var vertices = new Vector3[stride * stride];
            var uvs = new Vector2[vertices.Length];
            var deltas = new Vector3[vertices.Length];
            var tris = new int[cells * cells * 6];

            for (var y = 0; y <= cells; y++)
            {
                var v = (float)y / cells;
                for (var x = 0; x <= cells; x++)
                {
                    var u = (float)x / cells;
                    var i = stride * y + x;
                    vertices[i] = new Vector3(u, v, 0f);
                    uvs[i] = new Vector2(0.1f + 0.8f * u, 0.2f + 0.6f * v);
                    deltas[i] = shrinkLeftHalf && u <= 0.45f
                        ? -vertices[i]
                        : new Vector3(0f, 0.12f * Mathf.Sin(10f * u), 0f);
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

            var mesh = new Mesh { name = skinned ? "InPlaneWaveGridSkinned" : "InPlaneWaveGridUnskinned" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = tris;
            if (skinned)
            {
                var weights = new BoneWeight[vertices.Length];
                for (var i = 0; i < weights.Length; i++)
                {
                    weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                }
                mesh.boneWeights = weights;
                mesh.bindposes = new[] { Matrix4x4.identity };
            }
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            mesh.AddBlendShapeFrame("InPlaneWave", 100f, deltas, null, null);
            return mesh;
        }

        private static (int Negative, int Zero) CountXYWinding(Vector3[] positions, int[] triangles, float minXFilter = float.NegativeInfinity)
        {
            var negative = 0;
            var zero = 0;
            for (var i = 0; i < triangles.Length; i += 3)
            {
                var a = positions[triangles[i]];
                var b = positions[triangles[i + 1]];
                var c = positions[triangles[i + 2]];
                if (minXFilter > float.NegativeInfinity && (a.x < minXFilter || b.x < minXFilter || c.x < minXFilter))
                {
                    continue;
                }
                var z = ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
                if (!double.IsFinite(z) || Math.Abs(z) <= 1e-14d) zero++;
                else if (z < 0d) negative++;
            }
            return (negative, zero);
        }

        private static (int Negative, int Zero) CountDisplayedXYWinding(Mesh mesh, float minXFilter = float.NegativeInfinity)
        {
            var verts = mesh.vertices;
            var deltas = new Vector3[verts.Length];
            mesh.GetBlendShapeFrameVertices(0, 0, deltas, null, null);
            var displayed = new Vector3[verts.Length];
            for (var i = 0; i < verts.Length; i++) displayed[i] = verts[i] + deltas[i];
            return CountXYWinding(displayed, mesh.triangles, minXFilter);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task ShouldNotInvertFacesUnderInPlaneActiveBlendShapeWithoutPoses(bool skinned)
        {
            var source = BuildInPlaneWaveGrid(skinned);
            var syncOut = new Mesh();
            var asyncOut = new Mesh();
            var batchOut = new Mesh();
            var replayOut = new Mesh();
            try
            {
                FaQemReplayCache.Clear();
                var srcDisp = CountDisplayedXYWinding(source);
                Assert.AreEqual(0, srcDisp.Negative, "Source fixture must start with zero inverted displayed faces.");
                Assert.AreEqual(0, srcDisp.Zero, "Source fixture must start with zero degenerate displayed faces.");

                var options = MeshSimplifierOptions.Default;
                var inputs = FaQemInputs.FromActiveBlendShapes(
                    new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 100f) }));
                var profile = MeshSimplifier.MeasureFaQemCounts(source, 0, options, null, null, inputs);
                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(source, options, null, null, default, false, inputs);

                foreach (var targetCount in new[] { 260, 144 })
                {
                    var target = new MeshSimplificationTarget
                    {
                        Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                        Value = targetCount,
                    };
                    var report = MeshSimplifier.SimplifyWithReport(source, target, options, null, syncOut, null, inputs);
                    await MeshSimplifier.SimplifyAsync(source, target, options, null, asyncOut, null, inputs, default);
                    MeshSimplifier.SimplifyBatch(
                        new[] { (source, target, options, (System.Collections.BitArray?)null, batchOut) },
                        countProfiles: null,
                        protections: null,
                        faQemInputs: new[] { inputs });
                    await replay.WriteAsync(targetCount, replayOut);

                    var outTris = syncOut.triangles.Length / 3;
                    var restWinding = CountXYWinding(syncOut.vertices, syncOut.triangles);
                    var dispWinding = CountDisplayedXYWinding(syncOut);

                    TestContext.WriteLine(
                        $"InPlaneWave (skinned={skinned}, req={targetCount}): out={outTris}, floor={report.FaQemProtectedFloorTriangleCount}, " +
                        $"stop={report.FaQemTermination}, restNeg/Zero={restWinding.Negative}/{restWinding.Zero}, " +
                        $"dispNeg/Zero={dispWinding.Negative}/{dispWinding.Zero}");

                    Assert.That(outTris, Is.LessThan(288), "Mesh must actually simplify.");
                    Assert.AreEqual(0, restWinding.Negative, $"Rest inversions at target {targetCount}");
                    Assert.AreEqual(0, restWinding.Zero, $"Rest zero-area faces at target {targetCount}");
                    Assert.AreEqual(0, dispWinding.Negative, $"Displayed active-shape inversions at target {targetCount} (skinned={skinned})");
                    Assert.AreEqual(0, dispWinding.Zero, $"Displayed active-shape degenerate faces at target {targetCount} (skinned={skinned})");

                    Assert.IsTrue(profile.TryGetOutput(targetCount, out var profileTris));
                    Assert.AreEqual(outTris, profileTris, $"Count profile mismatch at target {targetCount}");

                    foreach (var other in new[] { asyncOut, batchOut, replayOut })
                    {
                        CollectionAssert.AreEqual(syncOut.vertices, other.vertices, $"Vertex parity at target {targetCount}");
                        CollectionAssert.AreEqual(syncOut.triangles, other.triangles, $"Triangle parity at target {targetCount}");
                        var syncDeltas = new Vector3[syncOut.vertexCount];
                        var otherDeltas = new Vector3[other.vertexCount];
                        syncOut.GetBlendShapeFrameVertices(0, 0, syncDeltas, null, null);
                        other.GetBlendShapeFrameVertices(0, 0, otherDeltas, null, null);
                        CollectionAssert.AreEqual(syncDeltas, otherDeltas, $"BlendShape delta parity at target {targetCount}");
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
        public void PartialShrinkToZeroSimplifiesHiddenRegionWhileGuardingActiveWaveRegion()
        {
            var source = BuildInPlaneWaveGrid(skinned: false, shrinkLeftHalf: true);
            var output = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                var inputs = FaQemInputs.FromActiveBlendShapes(
                    new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 100f) }));
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 144,
                };

                MeshSimplifier.Simplify(source, target, options, null, output, null, inputs);

                Assert.That(output.triangles.Length / 3, Is.LessThan(288));
                foreach (var v in output.vertices)
                {
                    Assert.IsTrue(float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z));
                }
                // Check active right-half triangles (x >= 0.55) have zero displayed inversions.
                var rightDisp = CountDisplayedXYWinding(output, minXFilter: 0.55f);
                Assert.AreEqual(0, rightDisp.Negative, "Active non-shrunk region must have zero displayed inversions.");
                Assert.AreEqual(0, rightDisp.Zero, "Active non-shrunk region must have zero degenerate displayed faces.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void ShouldNotInvertDisplayedShapeDuringSafeRelaxedFallback()
        {
            // Force Stage 1 protected pass to exhaust early via an elevated center dome + strict
            // MaxSurfaceDeviation so Stage 2a/2b safe relaxed fallback must simplify the active-wave region.
            var source = BuildInPlaneWaveGrid(skinned: false);
            var verts = source.vertices;
            for (var i = 0; i < verts.Length; i++)
            {
                var dx = verts[i].x - 0.5f;
                var dy = verts[i].y - 0.5f;
                verts[i].z = 0.08f * Mathf.Exp(-10f * (dx * dx + dy * dy));
            }
            source.vertices = verts;
            source.RecalculateNormals();
            source.RecalculateBounds();

            var output = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.FaQem.MaxSurfaceDeviation = 0.0001f;
                options.FaQem.AllowRelaxedFallback = true;

                var inputs = FaQemInputs.FromActiveBlendShapes(
                    new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 100f) }));
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 180,
                };

                var report = MeshSimplifier.SimplifyWithReport(source, target, options, null, output, null, inputs);
                var outTris = output.triangles.Length / 3;
                var dispWinding = CountDisplayedXYWinding(output);

                TestContext.WriteLine(
                    $"SafeRelaxedFallback active-wave: out={outTris}, floor={report.FaQemProtectedFloorTriangleCount}, " +
                    $"usedRelaxed={report.UsedFaQemRelaxedFallback}, dispNeg/Zero={dispWinding.Negative}/{dispWinding.Zero}");

                Assert.IsTrue(report.UsedFaQemRelaxedFallback, "Test fixture must exercise relaxed fallback.");
                Assert.That(outTris, Is.LessThan(report.FaQemProtectedFloorTriangleCount), "Relaxed fallback must reduce past Stage 1 floor.");
                Assert.AreEqual(0, dispWinding.Negative, "Safe relaxed stages (2a/2b) must not invert active blendshape faces.");
                Assert.AreEqual(0, dispWinding.Zero, "Safe relaxed stages (2a/2b) must not collapse active blendshape faces.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }
    }
}
