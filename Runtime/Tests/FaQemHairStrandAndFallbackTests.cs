#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Tests
{
    public class FaQemHairStrandAndFallbackTests
    {
        /// <summary>
        /// Builds a curved V-creased hair ribbon made of two UV/normal-split half-strips meeting
        /// along a sharp 90-degree center ridge, tapering to a pointed tip at y = -length.
        /// Exercises sharp-crease seam welding, open outer borders, curvature, and pointed tip geometry.
        /// </summary>
        private static Mesh BuildCreasedPointedRibbon(
            int segments = 16,
            int colsPerSide = 2,
            float length = 0.40f,
            float halfWidth = 0.03f,
            float ridgeDepth = 0.015f,
            float curveZ = 0.06f,
            Vector3 offset = default)
        {
            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            // Left half: cols 0..colsPerSide (0 = outer left border, colsPerSide = center ridge)
            // Right half: cols 0..colsPerSide (0 = center ridge duplicate with sharp normal & different UV, colsPerSide = outer right border)
            var leftIdx = new int[segments, colsPerSide + 1];
            var rightIdx = new int[segments, colsPerSide + 1];

            Vector3 EvalPoint(float s, float sideSign, float across01)
            {
                // Taper width smoothly toward tip (s = 1)
                var widthScale = Mathf.Pow(1f - s, 0.7f);
                var x = offset.x + sideSign * halfWidth * across01 * widthScale;
                var y = offset.y - s * length;
                var z = offset.z + curveZ * Mathf.Sin(s * Mathf.PI) + ridgeDepth * (1f - across01) * widthScale;
                return new Vector3(x, y, z);
            }

            for (var r = 0; r < segments; r++)
            {
                var s = (float)r / segments;
                for (var c = 0; c <= colsPerSide; c++)
                {
                    var across = 1f - (float)c / colsPerSide; // 1 at outer border, 0 at ridge
                    leftIdx[r, c] = verts.Count;
                    verts.Add(EvalPoint(s, -1f, across));
                    normals.Add(new Vector3(-0.7071f, 0f, 0.7071f));
                    uvs.Add(new Vector2(0.05f + 0.40f * ((float)c / colsPerSide), s));
                }
                for (var c = 0; c <= colsPerSide; c++)
                {
                    var across = (float)c / colsPerSide; // 0 at ridge, 1 at outer border
                    rightIdx[r, c] = verts.Count;
                    verts.Add(EvalPoint(s, 1f, across));
                    normals.Add(new Vector3(0.7071f, 0f, 0.7071f));
                    uvs.Add(new Vector2(0.55f + 0.40f * across, s));
                }
            }

            // Pointed tip (duplicated per side to keep UV/normal crease clean all the way to the apex)
            var tipPos = offset + new Vector3(0f, -length, 0f);
            var tipLeft = verts.Count;
            verts.Add(tipPos);
            normals.Add(new Vector3(-0.7071f, 0f, 0.7071f));
            uvs.Add(new Vector2(0.45f, 1f));
            var tipRight = verts.Count;
            verts.Add(tipPos);
            normals.Add(new Vector3(0.7071f, 0f, 0.7071f));
            uvs.Add(new Vector2(0.55f, 1f));

            for (var r = 0; r < segments - 1; r++)
            {
                for (var c = 0; c < colsPerSide; c++)
                {
                    // Left side (+Z facing normals)
                    int la = leftIdx[r, c], lb = leftIdx[r, c + 1], lc = leftIdx[r + 1, c], ld = leftIdx[r + 1, c + 1];
                    tris.Add(la); tris.Add(lc); tris.Add(lb);
                    tris.Add(lb); tris.Add(lc); tris.Add(ld);
                    // Right side (+Z facing normals)
                    int ra = rightIdx[r, c], rb = rightIdx[r, c + 1], rc = rightIdx[r + 1, c], rd = rightIdx[r + 1, c + 1];
                    tris.Add(ra); tris.Add(rc); tris.Add(rb);
                    tris.Add(rb); tris.Add(rc); tris.Add(rd);
                }
            }

            // Connect final ring to pointed tip
            var last = segments - 1;
            for (var c = 0; c < colsPerSide; c++)
            {
                tris.Add(leftIdx[last, c]); tris.Add(tipLeft); tris.Add(leftIdx[last, c + 1]);
                tris.Add(rightIdx[last, c]); tris.Add(tipRight); tris.Add(rightIdx[last, c + 1]);
            }

            var mesh = new Mesh { name = "CreasedPointedRibbon" };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh BuildThinOpenStrip(int segments = 14, float length = 0.35f, float width = 0.015f, Vector3 offset = default)
        {
            var verts = new Vector3[(segments + 1) * 2];
            var uvs = new Vector2[verts.Length];
            var tris = new int[segments * 6];
            for (var r = 0; r <= segments; r++)
            {
                var t = (float)r / segments;
                var y = offset.y - t * length;
                var z = offset.z + 0.02f * Mathf.Sin(t * Mathf.PI);
                verts[r * 2] = new Vector3(offset.x - width * 0.5f, y, z);
                verts[r * 2 + 1] = new Vector3(offset.x + width * 0.5f, y, z);
                uvs[r * 2] = new Vector2(0.1f, t);
                uvs[r * 2 + 1] = new Vector2(0.9f, t);
            }
            var ti = 0;
            for (var r = 0; r < segments; r++)
            {
                var a = r * 2; var b = a + 1; var c = a + 2; var d = a + 3;
                tris[ti++] = a; tris[ti++] = c; tris[ti++] = b;
                tris[ti++] = b; tris[ti++] = c; tris[ti++] = d;
            }
            var mesh = new Mesh { name = "ThinOpenStrip" };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CombineMeshes(Mesh a, Mesh b)
        {
            var va = a.vertices; var vb = b.vertices;
            var na = a.normals; var nb = b.normals;
            var uva = a.uv; var uvb = b.uv;
            var ta = a.triangles; var tb = b.triangles;
            var verts = new Vector3[va.Length + vb.Length];
            var norms = new Vector3[na.Length + nb.Length];
            var uvs = new Vector2[uva.Length + uvb.Length];
            var tris = new int[ta.Length + tb.Length];
            Array.Copy(va, 0, verts, 0, va.Length);
            Array.Copy(vb, 0, verts, va.Length, vb.Length);
            Array.Copy(na, 0, norms, 0, na.Length);
            Array.Copy(nb, 0, norms, na.Length, nb.Length);
            Array.Copy(uva, 0, uvs, 0, uva.Length);
            Array.Copy(uvb, 0, uvs, uva.Length, uvb.Length);
            Array.Copy(ta, 0, tris, 0, ta.Length);
            for (var i = 0; i < tb.Length; i++) tris[ta.Length + i] = tb[i] + va.Length;
            var mesh = new Mesh { name = "Combined" };
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            return mesh;
        }

        private static (int MaxValence, int GeometricBorderEdges, int NegativeZTriangles) AnalyzeRibbonTopology(Mesh mesh)
        {
            var verts = mesh.vertices;
            var tris = mesh.triangles;
            var neighbors = new HashSet<int>[verts.Length];
            for (var i = 0; i < verts.Length; i++) neighbors[i] = new HashSet<int>();

            var posId = new Dictionary<(int, int, int), int>();
            var v2p = new int[verts.Length];
            for (var i = 0; i < verts.Length; i++)
            {
                var p = verts[i];
                var key = (Mathf.RoundToInt(p.x * 1e4f), Mathf.RoundToInt(p.y * 1e4f), Mathf.RoundToInt(p.z * 1e4f));
                if (!posId.TryGetValue(key, out var id)) posId[key] = id = posId.Count;
                v2p[i] = id;
            }

            var geoEdgeCounts = new Dictionary<long, int>();
            var negZ = 0;
            for (var i = 0; i < tris.Length; i += 3)
            {
                int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                neighbors[a].Add(b); neighbors[a].Add(c);
                neighbors[b].Add(a); neighbors[b].Add(c);
                neighbors[c].Add(a); neighbors[c].Add(b);

                var faceN = Vector3.Cross(verts[b] - verts[a], verts[c] - verts[a]);
                if (faceN.z < -1e-9f) negZ++;

                int[] ps = { v2p[a], v2p[b], v2p[c] };
                for (var e = 0; e < 3; e++)
                {
                    int p0 = Math.Min(ps[e], ps[(e + 1) % 3]);
                    int p1 = Math.Max(ps[e], ps[(e + 1) % 3]);
                    if (p0 == p1) continue;
                    var ek = ((long)p0 << 32) | (uint)p1;
                    geoEdgeCounts[ek] = geoEdgeCounts.TryGetValue(ek, out var cnt) ? cnt + 1 : 1;
                }
            }

            var maxVal = 0;
            for (var i = 0; i < neighbors.Length; i++)
                if (neighbors[i].Count > maxVal) maxVal = neighbors[i].Count;

            var geoBorders = 0;
            foreach (var kv in geoEdgeCounts)
                if (kv.Value == 1) geoBorders++;

            return (maxVal, geoBorders, negZ);
        }

        [Test]
        public async Task BelowFloorFallbackPreventsStarburstHubsSeamCracksAndInvertedFaces()
        {
            var source = BuildCreasedPointedRibbon(segments: 20, colsPerSide: 2);
            var stage1Only = new Mesh();
            var belowFloor = new Mesh();
            var replayed = new Mesh();
            var protectedMesh = new Mesh();
            try
            {
                var srcTopo = AnalyzeRibbonTopology(source);
                Assert.AreEqual(0, srcTopo.NegativeZTriangles, "Source ribbon must face +Z.");

                var optsNoFallback = MeshSimplifierOptions.ExtremeAvatar;
                optsNoFallback.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                optsNoFallback.SkinningProtection.Enabled = false;
                optsNoFallback.SkinningProtection.PreserveJointTransitions = false;
                optsNoFallback.FaQem.PreserveHairStrands = false;
                optsNoFallback.FaQem.MaxSurfaceDeviation = 0.0005f;
                optsNoFallback.FaQem.AllowRelaxedFallback = false;

                var optsFallback = optsNoFallback;
                optsFallback.FaQem.AllowRelaxedFallback = true;

                // Verify Stage 1 floor is identical when target is at/above floor.
                var floorReport = MeshSimplifier.SimplifyWithReport(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 1 },
                    optsNoFallback, null, stage1Only);
                var floorTris = floorReport.OutputTriangleCount;
                Assert.Greater(floorTris, 80, "High-border sharp-crease ribbon with tight deviation should have a high Stage 1 floor.");

                // Now push far below the Stage 1 floor (35% of source triangles).
                var targetBelow = Math.Max(20, (source.triangles.Length / 3) * 35 / 100);
                Assert.Less(targetBelow, floorTris);

                var fbReport = MeshSimplifier.SimplifyWithReport(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = targetBelow },
                    optsFallback, null, belowFloor);

                Assert.IsTrue(fbReport.UsedFaQemRelaxedFallback, "Reducing below Stage 1 floor must report relaxed fallback.");
                Assert.AreEqual(floorTris, fbReport.FaQemProtectedFloorTriangleCount, "Protected floor must remain invariant to AllowRelaxedFallback.");
                Assert.LessOrEqual(fbReport.OutputTriangleCount, targetBelow + 2);

                var outTopo = AnalyzeRibbonTopology(belowFloor);
                Assert.AreEqual(0, outTopo.NegativeZTriangles, "Below-floor fallback must not invert face normals.");
                Assert.LessOrEqual(outTopo.GeometricBorderEdges, srcTopo.GeometricBorderEdges,
                    "Below-floor fallback must keep sharp-crease seam partners welded (zero new seam cracks).");
                Assert.LessOrEqual(outTopo.MaxValence, 16,
                    "Below-floor fallback must cap interior hub valence instead of creating starburst center hubs.");

                // Explicit Protected Areas must still be honored even below the protection floor.
                var protectedBits = new bool[source.vertexCount];
                protectedBits[0] = true;
                protectedBits[1] = true;
                var protection = new ProtectedVertexSelection(protectedBits);
                MeshSimplifier.Simplify(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = targetBelow },
                    optsFallback, null, protectedMesh, protection);
                CollectionAssert.Contains(protectedMesh.vertices, source.vertices[0]);
                CollectionAssert.Contains(protectedMesh.vertices, source.vertices[1]);

                // Bit-exact FaQemReplay & FaQemCountProfile parity across Stage 1, Stage 2a, and Stage 2b.
                var plan = await MeshSimplifier.PrepareFaQemReplayAsync(source, optsFallback);
                foreach (var sampleTarget in new[] { floorTris + 10, targetBelow + 20, targetBelow })
                {
                    var fresh = new Mesh();
                    try
                    {
                        MeshSimplifier.Simplify(
                            source,
                            new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = sampleTarget },
                            optsFallback, fresh);
                        await plan.WriteAsync(sampleTarget, replayed);
                        CollectionAssert.AreEqual(fresh.vertices, replayed.vertices, $"Replay vertex mismatch at target={sampleTarget}");
                        CollectionAssert.AreEqual(fresh.triangles, replayed.triangles, $"Replay triangle mismatch at target={sampleTarget}");
                    }
                    finally { Object.DestroyImmediate(fresh); }
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(stage1Only);
                Object.DestroyImmediate(belowFloor);
                Object.DestroyImmediate(replayed);
                Object.DestroyImmediate(protectedMesh);
            }
        }

        [Test]
        public async Task HairStrandModeAnchorsPointedTipsPreservesThinStripsAndMatchesReplay()
        {
            var ribbon = BuildCreasedPointedRibbon(segments: 16, colsPerSide: 2, offset: new Vector3(0f, 0f, 0f));
            var thinStrip = BuildThinOpenStrip(segments: 14, offset: new Vector3(0.15f, 0f, 0f));
            var source = CombineMeshes(ribbon, thinStrip);
            var outMesh = new Mesh();
            var replayed = new Mesh();
            try
            {
                var tipPos = new Vector3(0f, -0.40f, 0f);
                var rawWeights = new float[source.vertexCount];
                for (var i = 0; i < rawWeights.Length; i++) rawWeights[i] = 4.0f;
                var importance = PerVertexImportanceWeights.FromWeights(rawWeights)!;
                var inputs = FaQemInputs.FromPerVertexImportanceWeights(importance);

                var opts = MeshSimplifierOptions.ExtremeAvatar;
                opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                opts.SkinningProtection.Enabled = false;
                opts.SkinningProtection.PreserveJointTransitions = false;
                opts.FaQem.PreserveHairStrands = true;
                opts.FaQem.AllowRelaxedFallback = false;

                var targetTris = (source.triangles.Length / 3) * 40 / 100;
                var report = MeshSimplifier.SimplifyWithReport(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = targetTris },
                    opts, null, outMesh, null, inputs);

                Assert.IsFalse(report.UsedFaQemRelaxedFallback);
                Assert.LessOrEqual(report.OutputTriangleCount, targetTris + 2);

                // Verify pointed tip remained anchored within 1 mm.
                var minTipDist = float.MaxValue;
                foreach (var v in outMesh.vertices)
                    minTipDist = Mathf.Min(minTipDist, Vector3.Distance(v, tipPos));
                Assert.Less(minTipDist, 0.001f, $"Pointed ribbon tip drifted by {minTipDist * 1000f:F2} mm.");

                // Verify zero inverted faces & zero seam cracks along the sharp crease.
                var srcTopo = AnalyzeRibbonTopology(source);
                var outTopo = AnalyzeRibbonTopology(outMesh);
                Assert.AreEqual(0, outTopo.NegativeZTriangles, "Hair mode must not invert faces.");
                Assert.LessOrEqual(outTopo.GeometricBorderEdges, srcTopo.GeometricBorderEdges,
                    "Hair mode MoveSeams must keep sharp crease partners welded.");

                // Verify the thin open strip at x = +0.15 survived intact without pinching apart.
                var stripTris = 0;
                var ov = outMesh.vertices;
                var ot = outMesh.triangles;
                for (var i = 0; i < ot.Length; i += 3)
                {
                    if (ov[ot[i]].x > 0.08f) stripTris++;
                }
                Assert.GreaterOrEqual(stripTris, 4, "Guarded thin open strip must not break or vanish.");

                // Verify bit-exact FaQemReplay parity with PreserveHairStrands + PerVertexImportanceWeights.
                var plan = await MeshSimplifier.PrepareFaQemReplayAsync(source, opts, faQemInputs: inputs);
                await plan.WriteAsync(targetTris, replayed);
                CollectionAssert.AreEqual(outMesh.vertices, replayed.vertices);
                CollectionAssert.AreEqual(outMesh.triangles, replayed.triangles);
            }
            finally
            {
                Object.DestroyImmediate(ribbon);
                Object.DestroyImmediate(thinStrip);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(outMesh);
                Object.DestroyImmediate(replayed);
            }
        }

        [Test]
        public void PerVertexImportanceWeightsPrioritizesVisibleStrandsAndPartitionsEquality()
        {
            var hiddenStrip = BuildThinOpenStrip(segments: 16, offset: new Vector3(-0.10f, 0f, 0f));
            var visibleStrip = BuildThinOpenStrip(segments: 16, offset: new Vector3(0.10f, 0f, 0f));
            var source = CombineMeshes(hiddenStrip, visibleStrip);
            var outMesh = new Mesh();
            try
            {
                var split = hiddenStrip.vertexCount;
                var rawWeights = new float[source.vertexCount];
                for (var i = 0; i < source.vertexCount; i++)
                    rawWeights[i] = i < split ? 0.005f : 15.0f;

                var w1 = PerVertexImportanceWeights.FromWeights(rawWeights)!;
                // Tiny sub-quantization jitter (< 0.0004) must map to an equal replay-stable key.
                var jittered = (float[])rawWeights.Clone();
                jittered[0] += 0.0001f;
                var w1Jitter = PerVertexImportanceWeights.FromWeights(jittered)!;
                Assert.AreEqual(w1, w1Jitter);
                Assert.AreEqual(w1.GetHashCode(), w1Jitter.GetHashCode());

                var changed = (float[])rawWeights.Clone();
                changed[0] = 2.0f;
                var w2 = PerVertexImportanceWeights.FromWeights(changed)!;
                Assert.AreNotEqual(w1, w2);

                var inputs1 = FaQemInputs.FromPerVertexImportanceWeights(w1)!;
                var inputs2 = inputs1.WithPerVertexImportanceWeights(w2);
                Assert.AreNotEqual(inputs1, inputs2);

                var opts = MeshSimplifierOptions.ExtremeAvatar;
                opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                opts.SkinningProtection.Enabled = false;
                opts.SkinningProtection.PreserveJointTransitions = false;
                opts.FaQem.PreserveHairStrands = true;
                opts.FaQem.AllowRelaxedFallback = false;

                Assert.IsFalse(opts.WithoutProtections().FaQem.PreserveHairStrands,
                    "WithoutProtections must clear PreserveHairStrands.");

                var targetTris = source.triangles.Length / 3 / 2;
                MeshSimplifier.Simplify(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = targetTris },
                    opts, null, outMesh, null, inputs1);

                var hiddenTris = 0;
                var visibleTris = 0;
                var ov = outMesh.vertices;
                var ot = outMesh.triangles;
                for (var i = 0; i < ot.Length; i += 3)
                {
                    if (ov[ot[i]].x < 0f) hiddenTris++; else visibleTris++;
                }
                Assert.Less(hiddenTris, visibleTris,
                    $"Low-weight occluded strand ({hiddenTris} tris) should simplify much more than high-weight visible strand ({visibleTris} tris).");
            }
            finally
            {
                Object.DestroyImmediate(hiddenStrip);
                Object.DestroyImmediate(visibleStrip);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(outMesh);
            }
        }

        [Test]
        public async Task HairStrandModeRespectsVisibleSurfaceAndBorderFloorAcrossPresetsAndReplay()
        {
            var visibleRibbon = BuildCreasedPointedRibbon(segments: 18, colsPerSide: 2, offset: Vector3.zero);
            var hiddenRibbon = BuildCreasedPointedRibbon(segments: 18, colsPerSide: 2, offset: new Vector3(0.20f, 0f, 0f));
            var source = CombineMeshes(visibleRibbon, hiddenRibbon);
            var outCons = new Mesh();
            var outAgg = new Mesh();
            var outExt = new Mesh();
            var outUnbounded = new Mesh();
            var outFallback = new Mesh();
            var replayed = new Mesh();
            try
            {
                var split = visibleRibbon.vertexCount;
                var rawWeights = new float[source.vertexCount];
                for (var i = 0; i < source.vertexCount; i++)
                    rawWeights[i] = i < split ? 5.0f : 0.005f;
                var importance = PerVertexImportanceWeights.FromWeights(rawWeights)!;
                var inputs = FaQemInputs.FromPerVertexImportanceWeights(importance)!;

                MeshSimplifierOptions MakeHairOptions(float maxDev, bool allowFallback = false)
                {
                    var o = MeshSimplifierOptions.ExtremeAvatar;
                    o.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                    o.SkinningProtection.Enabled = false;
                    o.SkinningProtection.PreserveJointTransitions = false;
                    o.FaQem.PreserveHairStrands = true;
                    o.FaQem.MaxSurfaceDeviation = maxDev;
                    o.FaQem.AllowRelaxedFallback = allowFallback;
                    return o;
                }

                var minTarget = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 1 };
                var rCons = MeshSimplifier.SimplifyWithReport(source, minTarget, MakeHairOptions(0.0005f), null, outCons, null, inputs);
                var rAgg = MeshSimplifier.SimplifyWithReport(source, minTarget, MakeHairOptions(0.0015f), null, outAgg, null, inputs);
                var rExt = MeshSimplifier.SimplifyWithReport(source, minTarget, MakeHairOptions(0.0040f), null, outExt, null, inputs);
                var rUnb = MeshSimplifier.SimplifyWithReport(source, minTarget, MakeHairOptions(0f), null, outUnbounded, null, inputs);

                Assert.Greater(rCons.OutputTriangleCount, rAgg.OutputTriangleCount,
                    "Tighter Conservative surface deviation must yield a higher Stage 1 hair protection floor than Aggressive.");
                Assert.Greater(rAgg.OutputTriangleCount, rExt.OutputTriangleCount,
                    "Aggressive surface deviation must yield a higher Stage 1 hair protection floor than Extreme.");
                Assert.Greater(rExt.OutputTriangleCount, rUnb.OutputTriangleCount,
                    "Finite Extreme surface deviation must protect visible hair strands above the unbounded topological floor.");

                // Hidden occluded ribbon (x > 0.1) must simplify much further than the guarded visible ribbon (x < 0.1).
                int CountSideTris(Mesh m, bool hidden)
                {
                    var v = m.vertices; var t = m.triangles; var c = 0;
                    for (var i = 0; i < t.Length; i += 3)
                        if (hidden ? v[t[i]].x > 0.1f : v[t[i]].x < 0.1f) c++;
                    return c;
                }
                Assert.Less(CountSideTris(outAgg, hidden: true), CountSideTris(outAgg, hidden: false),
                    "Occluded inner hair ribbon must remain unconstrained and simplify further than the visible guarded ribbon.");

                // Explicit AllowRelaxedFallback must preserve the exact same Stage 1 protected floor and allow going below it cleanly.
                var optExtFb = MakeHairOptions(0.0015f, allowFallback: true);
                var belowTarget = Math.Max(16, rAgg.OutputTriangleCount / 2);
                var rFb = MeshSimplifier.SimplifyWithReport(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = belowTarget },
                    optExtFb, null, outFallback, null, inputs);
                Assert.IsTrue(rFb.UsedFaQemRelaxedFallback);
                Assert.AreEqual(rAgg.OutputTriangleCount, rFb.FaQemProtectedFloorTriangleCount,
                    "Hair Stage 1 protected floor must be invariant to AllowRelaxedFallback.");
                Assert.LessOrEqual(rFb.OutputTriangleCount, belowTarget + 2);

                // Bit-exact FaQemReplay parity across both Stage 1 (bounded) and Stage 2 (relaxed fallback).
                var plan = await MeshSimplifier.PrepareFaQemReplayAsync(source, optExtFb, faQemInputs: inputs);
                foreach (var sample in new[] { rAgg.OutputTriangleCount + 12, belowTarget })
                {
                    var fresh = new Mesh();
                    try
                    {
                        MeshSimplifier.Simplify(
                            source,
                            new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = sample },
                            optExtFb, null, fresh, null, inputs);
                        await plan.WriteAsync(sample, replayed);
                        CollectionAssert.AreEqual(fresh.vertices, replayed.vertices, $"Hair replay vertex mismatch at {sample}");
                        CollectionAssert.AreEqual(fresh.triangles, replayed.triangles, $"Hair replay triangle mismatch at {sample}");
                    }
                    finally { Object.DestroyImmediate(fresh); }
                }
            }
            finally
            {
                Object.DestroyImmediate(visibleRibbon);
                Object.DestroyImmediate(hiddenRibbon);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(outCons);
                Object.DestroyImmediate(outAgg);
                Object.DestroyImmediate(outExt);
                Object.DestroyImmediate(outUnbounded);
                Object.DestroyImmediate(outFallback);
                Object.DestroyImmediate(replayed);
            }
        }

        private static Mesh BuildDoubleSidedCurvedCard(int segments = 12, float length = 0.30f, float width = 0.025f)
        {
            var front = BuildThinOpenStrip(segments: segments, length: length, width: width);
            try
            {
                var fv = front.vertices;
                var fu = front.uv;
                var ft = front.triangles;
                var vCount = fv.Length;
                var verts = new Vector3[vCount * 2];
                var uvs = new Vector2[vCount * 2];
                var tris = new int[ft.Length * 2];
                Array.Copy(fv, 0, verts, 0, vCount);
                Array.Copy(fv, 0, verts, vCount, vCount);
                Array.Copy(fu, 0, uvs, 0, vCount);
                for (var i = 0; i < vCount; i++) uvs[vCount + i] = new Vector2(fu[i].x, fu[i].y);
                Array.Copy(ft, 0, tris, 0, ft.Length);
                for (var i = 0; i < ft.Length; i += 3)
                {
                    // Exact opposite winding on coincident back sheet.
                    tris[ft.Length + i] = ft[i] + vCount;
                    tris[ft.Length + i + 1] = ft[i + 2] + vCount;
                    tris[ft.Length + i + 2] = ft[i + 1] + vCount;
                }
                var mesh = new Mesh { name = "DoubleSidedCurvedCard" };
                mesh.vertices = verts;
                mesh.uv = uvs;
                mesh.triangles = tris;
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                return mesh;
            }
            finally { Object.DestroyImmediate(front); }
        }

        [Test]
        public async Task BlendShapeDivergingSeamMatchesCountMeasurementAndReplay()
        {
            var source = BuildCreasedPointedRibbon(segments: 12, colsPerSide: 2);
            var outHair = new Mesh();
            var replayedHair = new Mesh();
            var outFallback = new Mesh();
            var replayedFallback = new Mesh();
            try
            {
                // Add a blendshape whose deltas diverge across the center crease seam so FaQemSeamGroups
                // must lock the seam identically across Simplify, MeasureFaQemCounts, and PrepareFaQemReplayAsync.
                var verts = source.vertices;
                var normals = source.normals;
                var deltaV = new Vector3[verts.Length];
                for (var i = 0; i < verts.Length; i++)
                {
                    if (Mathf.Abs(verts[i].x) < 1e-4f)
                        deltaV[i] = normals[i].x < 0f ? new Vector3(-0.04f, 0f, 0f) : new Vector3(0.04f, 0f, 0f);
                }
                source.AddBlendShapeFrame("DivergeSeam", 100f, deltaV, null, null);

                var hairOpts = MeshSimplifierOptions.ExtremeAvatar;
                hairOpts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                hairOpts.SkinningProtection.Enabled = false;
                hairOpts.SkinningProtection.PreserveJointTransitions = false;
                hairOpts.FaQem.PreserveHairStrands = true;
                hairOpts.FaQem.AllowRelaxedFallback = false;

                var targetTris = source.triangles.Length / 3 / 2;
                var hairReport = MeshSimplifier.SimplifyWithReport(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = targetTris },
                    hairOpts, null, outHair);
                var hairFloorMesh = new Mesh();
                FaQemCountProfile hairProfile;
                try
                {
                    var hairFloorReport = MeshSimplifier.SimplifyWithReport(
                        source,
                        new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 1 },
                        hairOpts, null, hairFloorMesh);
                    hairProfile = MeshSimplifier.MeasureFaQemCounts(source, 0, hairOpts);
                    Assert.AreEqual(hairFloorReport.FaQemProtectedFloorTriangleCount, hairProfile.ProtectedFloorCount,
                        "MeasureFaQemCounts must load blendshapes and match Simplify protected floor on diverging seams.");
                }
                finally { Object.DestroyImmediate(hairFloorMesh); }
                Assert.IsTrue(hairProfile.TryGetOutput(targetTris, out var measuredHairOut));
                Assert.AreEqual(hairReport.OutputTriangleCount, measuredHairOut);

                var hairPlan = await MeshSimplifier.PrepareFaQemReplayAsync(source, hairOpts);
                await hairPlan.WriteAsync(targetTris, replayedHair);
                CollectionAssert.AreEqual(outHair.vertices, replayedHair.vertices);
                CollectionAssert.AreEqual(outHair.triangles, replayedHair.triangles);

                var fbOpts = hairOpts;
                fbOpts.FaQem.PreserveHairStrands = false;
                fbOpts.FaQem.MaxSurfaceDeviation = 0.0005f;
                fbOpts.FaQem.AllowRelaxedFallback = true;
                var fbTarget = Math.Max(18, source.triangles.Length / 3 / 3);
                var fbReport = MeshSimplifier.SimplifyWithReport(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = fbTarget },
                    fbOpts, null, outFallback);
                var fbProfile = MeshSimplifier.MeasureFaQemCounts(source, 0, fbOpts);
                Assert.AreEqual(fbReport.FaQemProtectedFloorTriangleCount, fbProfile.ProtectedFloorCount);
                var fbPlan = await MeshSimplifier.PrepareFaQemReplayAsync(source, fbOpts);
                await fbPlan.WriteAsync(fbTarget, replayedFallback);
                CollectionAssert.AreEqual(outFallback.vertices, replayedFallback.vertices);
                CollectionAssert.AreEqual(outFallback.triangles, replayedFallback.triangles);
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(outHair);
                Object.DestroyImmediate(replayedHair);
                Object.DestroyImmediate(outFallback);
                Object.DestroyImmediate(replayedFallback);
            }
        }

        [Test]
        public void DoubleSidedHairCardRetainsOpenBorderProtectionAndStrandGuard()
        {
            var source = BuildDoubleSidedCurvedCard(segments: 14, length: 0.32f, width: 0.025f);
            var outHair = new Mesh();
            var outUnbounded = new Mesh();
            try
            {
                var opts = MeshSimplifierOptions.ExtremeAvatar;
                opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                opts.SkinningProtection.Enabled = false;
                opts.SkinningProtection.PreserveJointTransitions = false;
                opts.FaQem.PreserveHairStrands = true;
                opts.FaQem.MaxSurfaceDeviation = 0.0008f;
                opts.FaQem.AllowRelaxedFallback = false;

                var minTarget = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 1 };
                var report = MeshSimplifier.SimplifyWithReport(source, minTarget, opts, null, outHair);

                var unboundedOpts = opts;
                unboundedOpts.FaQem.MaxSurfaceDeviation = 0f;
                var unboundedReport = MeshSimplifier.SimplifyWithReport(source, minTarget, unboundedOpts, null, outUnbounded);

                // Antiparallel back-to-back perimeter edges must still be recognized as open outer borders
                // (retaining HairBoundaryQuadrics and WouldBreakStrand rule #1 instead of collapsing to 0 width).
                Assert.GreaterOrEqual(report.OutputTriangleCount, 8,
                    "Double-sided hair card must retain its outer silhouette border and not pinch away.");
                Assert.Greater(report.OutputTriangleCount, unboundedReport.OutputTriangleCount,
                    "Double-sided curved hair card must enforce HairBoundaryQuadrics along antiparallel outer rims.");
                Assert.Greater(outHair.bounds.size.x, 0.020f,
                    "Double-sided hair card must preserve its silhouette width.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(outHair);
                Object.DestroyImmediate(outUnbounded);
            }
        }

        [Test]
        public void MultiPairSeamGroupCollapseDoesNotDiscardSharedExplicitlyProtectedVertex()
        {
            // Back-to-back double-sided flap where two coincident seam pairs (q0, p0) and (q1, p1)
            // share a single explicitly protected apex vertex `v` whose ONLY triangles are (q0, p0, v)
            // and (p1, q1, v). Each individual pair leaves one triangle on `v`, so only the multi-pair
            // seam-group check prevents silently discarding `v`.
            var verts = new[]
            {
                // Front sheet (0..3)
                new Vector3(0f, 0f, 0f),       // 0: q0
                new Vector3(0.05f, 0f, 0f),    // 1: p0
                new Vector3(0f, -0.10f, 0f),   // 2: b0
                new Vector3(0.05f, -0.10f, 0f),// 3: c0
                // Back sheet (4..7) coincident with front (0..3)
                new Vector3(0f, 0f, 0f),       // 4: q1
                new Vector3(0.05f, 0f, 0f),    // 5: p1
                new Vector3(0f, -0.10f, 0f),   // 6: b1
                new Vector3(0.05f, -0.10f, 0f),// 7: c1
                // Shared explicitly protected apex vertex (8)
                new Vector3(0.025f, 0.04f, 0f),// 8: v (protected)
            };
            var uvs = new[]
            {
                new Vector2(0f, 0.5f), new Vector2(0.4f, 0.5f), new Vector2(0f, 0f), new Vector2(0.4f, 0f),
                new Vector2(0.6f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.6f, 0f), new Vector2(1f, 0f),
                new Vector2(0.5f, 1f),
            };
            var tris = new[]
            {
                // Front sheet (+Z)
                0, 1, 8,
                0, 2, 1,
                1, 2, 3,
                // Back sheet (-Z, exact opposite winding)
                5, 4, 8,
                4, 5, 6,
                5, 7, 6,
            };
            var source = new Mesh { name = "SharedProtectedApexSeamGroup" };
            var outHair = new Mesh();
            var outFallback = new Mesh();
            try
            {
                source.vertices = verts;
                source.uv = uvs;
                source.triangles = tris;
                source.RecalculateNormals();
                source.RecalculateBounds();

                var protectedMask = new bool[verts.Length];
                protectedMask[8] = true;
                var protection = new ProtectedVertexSelection(protectedMask);

                var opts = MeshSimplifierOptions.ExtremeAvatar;
                opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                opts.SkinningProtection.Enabled = false;
                opts.SkinningProtection.PreserveJointTransitions = false;
                opts.FaQem.PreserveHairStrands = true;
                opts.FaQem.MaxSurfaceDeviation = 0f;
                opts.FaQem.AllowRelaxedFallback = false;

                var minTarget = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 1 };
                MeshSimplifier.Simplify(source, minTarget, opts, null, outHair, protection);
                CollectionAssert.Contains(outHair.vertices, verts[8],
                    "Hair-mode multi-pair seam-group collapse must not discard a shared explicitly protected vertex.");

                opts.FaQem.AllowRelaxedFallback = true;
                MeshSimplifier.Simplify(source, minTarget, opts, null, outFallback, protection);
                CollectionAssert.Contains(outFallback.vertices, verts[8],
                    "Relaxed fallback multi-pair seam-group collapse must not discard a shared explicitly protected vertex.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(outHair);
                Object.DestroyImmediate(outFallback);
            }
        }

        [Test]
        public void GuardThresholdZeroStillEnforcesHairSurfaceDeviationAndFullSeamGroupStrandGuard()
        {
            var ribbon = BuildCreasedPointedRibbon(segments: 14, colsPerSide: 2);
            var outBoundedZeroThresh = new Mesh();
            var outUnboundedZeroThresh = new Mesh();
            var card = BuildDoubleSidedCurvedCard(segments: 10, length: 0.25f, width: 0.02f);
            var outMixedSeamGuard = new Mesh();
            try
            {
                var visibleWeights = new float[ribbon.vertexCount];
                for (var i = 0; i < visibleWeights.Length; i++) visibleWeights[i] = 5.0f;
                var zeroGuardInputs = FaQemInputs.FromPerVertexImportanceWeights(
                    PerVertexImportanceWeights.FromWeights(visibleWeights, guardThreshold: 0f)!)!;

                var boundedOpts = MeshSimplifierOptions.ExtremeAvatar;
                boundedOpts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                boundedOpts.SkinningProtection.Enabled = false;
                boundedOpts.SkinningProtection.PreserveJointTransitions = false;
                boundedOpts.FaQem.PreserveHairStrands = true;
                boundedOpts.FaQem.MaxSurfaceDeviation = 0.0008f;
                boundedOpts.FaQem.AllowRelaxedFallback = false;

                var unboundedOpts = boundedOpts;
                unboundedOpts.FaQem.MaxSurfaceDeviation = 0f;

                var minTarget = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 1 };
                var rBounded = MeshSimplifier.SimplifyWithReport(ribbon, minTarget, boundedOpts, null, outBoundedZeroThresh, null, zeroGuardInputs);
                var rUnbounded = MeshSimplifier.SimplifyWithReport(ribbon, minTarget, unboundedOpts, null, outUnboundedZeroThresh, null, zeroGuardInputs);
                Assert.Greater(rBounded.OutputTriangleCount, rUnbounded.OutputTriangleCount,
                    "Setting guardThreshold=0 must disable only strand-break deferral and keep MaxSurfaceDeviation + HairBoundaryQuadrics active.");

                // On a double-sided card where low-index front sheet is marked occluded (0.005)
                // and high-index coincident back sheet is visible (5.0), the full-group strand guard
                // must still prevent cross-strip pinching.
                var half = card.vertexCount / 2;
                var mixedWeights = new float[card.vertexCount];
                for (var i = 0; i < card.vertexCount; i++)
                    mixedWeights[i] = i < half ? 0.005f : 5.0f;
                var mixedInputs = FaQemInputs.FromPerVertexImportanceWeights(
                    PerVertexImportanceWeights.FromWeights(mixedWeights)!)!;
                MeshSimplifier.Simplify(card, minTarget, unboundedOpts, null, outMixedSeamGuard, null, mixedInputs);
                Assert.Greater(outMixedSeamGuard.bounds.size.x, 0.015f,
                    "Low-index occluded seam partner must not bypass WouldBreakStrand for a higher-index visible partner.");
            }
            finally
            {
                Object.DestroyImmediate(ribbon);
                Object.DestroyImmediate(outBoundedZeroThresh);
                Object.DestroyImmediate(outUnboundedZeroThresh);
                Object.DestroyImmediate(card);
                Object.DestroyImmediate(outMixedSeamGuard);
            }
        }

        [Test]
        public void Stage2bOpenBorderFallbackNeverCreatesNonManifoldBowTieVertex()
        {
            // Open 2-column strip with AllowRelaxedFallback + PreserveHairStrands pushed all the way
            // down to target=1 so Stage 2b drains deferred candidates and Stage 2c runs.
            var strip = BuildOpenStripMesh(segmentsX: 2, segmentsY: 8, width: 0.04f, height: 0.24f);
            var output = new Mesh();
            try
            {
                var weights = new float[strip.vertexCount];
                for (var i = 0; i < weights.Length; i++) weights[i] = 5.0f;
                var inputs = FaQemInputs.FromPerVertexImportanceWeights(
                    PerVertexImportanceWeights.FromWeights(weights)!)!;

                var opts = MeshSimplifierOptions.ExtremeAvatar;
                opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                opts.SkinningProtection.Enabled = false;
                opts.SkinningProtection.PreserveJointTransitions = false;
                opts.PreserveBorderEdges = true;
                opts.FaQem.PreserveHairStrands = true;
                opts.FaQem.AllowRelaxedFallback = true;
                opts.FaQem.MaxSurfaceDeviation = 0.0005f;

                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 1 };
                MeshSimplifier.Simplify(strip, target, opts, null, output, null, inputs);

                AssertEverySurvivingVertexIsManifoldSingleFan(output);
            }
            finally
            {
                Object.DestroyImmediate(strip);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void Stage2cHardFallbackStillEnforcesBoundaryLinkOnProtectedTwoQuadStrip()
        {
            // Two-quad strip (1x2 quads, 6 verts, 4 tris) with all 4 outer corners explicitly protected
            // and target=2: the ONLY unprotected edge is the shared interior rung connecting the two
            // open borders. Stage 2c sets AllowUnsafeGeometry=true internally, yet must still reject
            // this bow-tie chord collapse for a safe caller.
            var strip = BuildOpenStripMesh(segmentsX: 1, segmentsY: 2, width: 0.04f, height: 0.08f);
            var output = new Mesh();
            try
            {
                // Row 0: verts 0, 1 (outer corners); Row 1: verts 2, 3 (middle rung); Row 2: verts 4, 5 (outer corners).
                var protectedVerts = new bool[strip.vertexCount];
                protectedVerts[0] = true;
                protectedVerts[1] = true;
                protectedVerts[4] = true;
                protectedVerts[5] = true;
                var protection = new ProtectedVertexSelection(protectedVerts);

                var opts = MeshSimplifierOptions.ExtremeAvatar;
                opts.AllowUnsafeGeometry = false;
                opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                opts.SkinningProtection.Enabled = false;
                opts.SkinningProtection.PreserveJointTransitions = false;
                opts.PreserveBorderEdges = true;
                opts.FaQem.PreserveHairStrands = false;
                opts.FaQem.AllowRelaxedFallback = true;

                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 2 };
                MeshSimplifier.Simplify(strip, target, opts, null, output, protection);

                Assert.AreEqual(4, output.GetTriangleCount(),
                    "Stage 2c must not collapse the shared interior open-border rung into a non-manifold bow-tie vertex.");
                AssertEverySurvivingVertexIsManifoldSingleFan(output);
            }
            finally
            {
                Object.DestroyImmediate(strip);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void ReplayCacheInvalidatesWhenInactiveBlendShapeDeltaChangesForSeams()
        {
            var meshCompatible = BuildSeamMeshWithInactiveBlendShape(divergingSeam: false);
            var meshDiverging = BuildSeamMeshWithInactiveBlendShape(divergingSeam: true);
            var outA = new Mesh();
            var outB = new Mesh();
            try
            {
                var opts = MeshSimplifierOptions.ExtremeAvatar;
                opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                opts.SkinningProtection.Enabled = false;
                opts.SkinningProtection.PreserveJointTransitions = false;
                opts.FaQem.PreserveAttributeSeams = true;
                opts.FaQem.AllowWeldedSeamCollapse = true;
                opts.FaQem.PreserveHairStrands = true;

                // Both meshes have identical rest geometry/UVs/normals and no active blendshape weights,
                // differing only in an inactive blendshape's vertex delta across the UV seam.
                var hashA = ActiveBlendShapeWeights.ComputeReplayBlendShapeDeltaHash(meshCompatible, in opts, null);
                var hashB = ActiveBlendShapeWeights.ComputeReplayBlendShapeDeltaHash(meshDiverging, in opts, null);
                Assert.AreNotEqual(hashA, hashB,
                    "Replay blendshape delta hash must distinguish meshes whose inactive blendshape deltas differ when seam grouping reads all blendshapes.");

                var fpA = MeshContentFingerprint.Compute(meshCompatible, useMeshUtility: false);
                var fpB = MeshContentFingerprint.Compute(meshDiverging, useMeshUtility: false);
                Assert.AreEqual(fpA, fpB, "Rest geometry fingerprints are intentionally identical.");
                var keyA = new FaQemReplayCache.Key(fpA, in opts, null, null, null, hashA);
                var keyB = new FaQemReplayCache.Key(fpB, in opts, null, null, null, hashB);
                Assert.AreNotEqual(keyA, keyB,
                    "FaQemReplayCache.Key must retain the seam blendshape delta hash even when ActiveBlendShapes is null.");

                // Verify batch replay produces distinct counts rather than reusing meshCompatible's seam collapses for meshDiverging.
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 4 };
                var profiles = new List<FaQemCountProfile?>();
                MeshSimplifier.SimplifyBatchForAnalysis(
                    new List<(Mesh, MeshSimplificationTarget, MeshSimplifierOptions, System.Collections.BitArray?, Mesh)>
                    {
                        (meshCompatible, target, opts, null, outA),
                        (meshDiverging, target, opts, null, outB),
                    },
                    profiles,
                    protections: null,
                    recordFullProfilesForFullDetail: true);
                Assert.Less(outA.GetTriangleCount(), outB.GetTriangleCount(),
                    "Mesh with diverging inactive blendshape across seam must not reuse cached seam collapses from compatible mesh.");
            }
            finally
            {
                Object.DestroyImmediate(meshCompatible);
                Object.DestroyImmediate(meshDiverging);
                Object.DestroyImmediate(outA);
                Object.DestroyImmediate(outB);
            }
        }

        [Test]
        public void SeamMoveOptimalDirectAndReplayRebuildIdenticalTangents()
        {
            var mesh = BuildDoubleSidedCurvedCard(segments: 10, length: 0.25f, width: 0.02f);
            mesh.RecalculateTangents();
            var directOut = new Mesh();
            var replayOut = new Mesh();
            try
            {
                var opts = MeshSimplifierOptions.ExtremeAvatar;
                opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                opts.SkinningProtection.Enabled = false;
                opts.SkinningProtection.PreserveJointTransitions = false;
                opts.FaQem.PreserveHairStrands = true;
                opts.FaQem.AllowWeldedSeamCollapse = true;
                opts.FaQem.MaxSurfaceDeviation = 0.01f;

                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 20 };
                MeshSimplifier.Simplify(mesh, target, opts, null, directOut);

                var profiles = new List<FaQemCountProfile?>();
                MeshSimplifier.SimplifyBatchForAnalysis(
                    new List<(Mesh, MeshSimplificationTarget, MeshSimplifierOptions, System.Collections.BitArray?, Mesh)>
                    {
                        (mesh, target, opts, null, replayOut),
                    },
                    profiles,
                    protections: null,
                    recordFullProfilesForFullDetail: true);

                Assert.AreEqual(directOut.vertexCount, replayOut.vertexCount);
                Assert.AreEqual(directOut.GetTriangleCount(), replayOut.GetTriangleCount());
                var directTangents = directOut.tangents;
                var replayTangents = replayOut.tangents;
                Assert.AreEqual(directTangents.Length, replayTangents.Length);
                Assert.Greater(directTangents.Length, 0);
                for (var i = 0; i < directTangents.Length; i++)
                {
                    Assert.Less(Vector4.Distance(directTangents[i], replayTangents[i]), 1e-4f,
                        $"Direct and Replay tangents diverged at vertex {i} after moving welded seams.");
                }
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(directOut);
                Object.DestroyImmediate(replayOut);
            }
        }

        [Test]
        public void PerVertexImportanceWeightsGuardThresholdAboveMaxDoesNotClampToMaxWeight()
        {
            var weights = new[] { PerVertexImportanceWeights.MaxWeight, 10f, 1f };
            var atMax = PerVertexImportanceWeights.FromWeights(weights, guardThreshold: PerVertexImportanceWeights.MaxWeight);
            var aboveMax = PerVertexImportanceWeights.FromWeights(weights, guardThreshold: 100f);
            Assert.IsNotNull(atMax);
            Assert.IsNotNull(aboveMax);
            Assert.AreNotEqual(atMax, aboveMax,
                "guardThreshold > MaxWeight must not collide in equality/cache keys with guardThreshold == MaxWeight.");
            Assert.Greater(aboveMax!.GuardThreshold, PerVertexImportanceWeights.MaxWeight,
                "guardThreshold > MaxWeight must stay strictly above MaxWeight so MaxWeight vertices are not guarded.");
        }

        private static Mesh BuildOpenStripMesh(int segmentsX, int segmentsY, float width, float height)
        {
            var cols = segmentsX + 1;
            var rows = segmentsY + 1;
            var verts = new Vector3[cols * rows];
            var uvs = new Vector2[verts.Length];
            var tris = new int[segmentsX * segmentsY * 6];
            for (var r = 0; r < rows; r++)
            {
                var v = (float)r / segmentsY;
                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / segmentsX;
                    var idx = r * cols + c;
                    verts[idx] = new Vector3((u - 0.5f) * width, (0.5f - v) * height, 0f);
                    uvs[idx] = new Vector2(u, v);
                }
            }
            var ti = 0;
            for (var r = 0; r < segmentsY; r++)
            {
                for (var c = 0; c < segmentsX; c++)
                {
                    var a = r * cols + c;
                    var b = a + 1;
                    var d = a + cols;
                    var e = d + 1;
                    tris[ti++] = a; tris[ti++] = d; tris[ti++] = b;
                    tris[ti++] = b; tris[ti++] = d; tris[ti++] = e;
                }
            }
            var mesh = new Mesh { name = "OpenStripBowTieTest" };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh BuildSeamMeshWithInactiveBlendShape(bool divergingSeam)
        {
            // 2-panel planar sheet split by a vertical UV seam down x=0 (left side verts 0..rows-1 at x=0, right side verts shifted).
            const int rows = 6;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            // Left panel: x in [-0.1, 0], 2 columns x rows
            for (var r = 0; r < rows; r++)
            {
                var y = r * 0.05f;
                verts.Add(new Vector3(-0.1f, y, 0f)); uvs.Add(new Vector2(0f, r / (float)(rows - 1)));
                verts.Add(new Vector3(0f, y, 0f)); uvs.Add(new Vector2(0.4f, r / (float)(rows - 1)));
            }
            var rightBase = verts.Count;
            // Right panel: x in [0, 0.1], 2 columns x rows (split UV seam at x=0: u=0.6 vs u=0.4)
            for (var r = 0; r < rows; r++)
            {
                var y = r * 0.05f;
                verts.Add(new Vector3(0f, y, 0f)); uvs.Add(new Vector2(0.6f, r / (float)(rows - 1)));
                verts.Add(new Vector3(0.1f, y, 0f)); uvs.Add(new Vector2(1f, r / (float)(rows - 1)));
            }
            for (var r = 0; r < rows - 1; r++)
            {
                int l0 = r * 2, l1 = l0 + 1, l2 = l0 + 2, l3 = l0 + 3;
                tris.Add(l0); tris.Add(l2); tris.Add(l1);
                tris.Add(l1); tris.Add(l2); tris.Add(l3);

                int r0 = rightBase + r * 2, r1 = r0 + 1, r2 = r0 + 2, r3 = r0 + 3;
                tris.Add(r0); tris.Add(r2); tris.Add(r1);
                tris.Add(r1); tris.Add(r2); tris.Add(r3);
            }
            var mesh = new Mesh { name = divergingSeam ? "SeamDivergingBS" : "SeamCompatibleBS" };
            mesh.vertices = verts.ToArray();
            mesh.uv = uvs.ToArray();
            mesh.triangles = tris.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            var delta = new Vector3[verts.Count];
            for (var r = 0; r < rows; r++)
            {
                var leftSeamIdx = r * 2 + 1;
                var rightSeamIdx = rightBase + r * 2;
                delta[leftSeamIdx] = new Vector3(0f, 0f, 0.05f);
                delta[rightSeamIdx] = divergingSeam ? new Vector3(0f, 0f, -0.05f) : new Vector3(0f, 0f, 0.05f);
            }
            mesh.AddBlendShapeFrame("InactiveSeamShape", 100f, delta, null, null);
            return mesh;
        }

        [Test]
        public void OccludedInnerHairLiningDoesNotPokeThroughOuterVisibleShell()
        {
            // Concave double-walled hair sheet: outer visible layer (+Z facing, w=5.0) at z = 0.06 * (x / 0.12)^2,
            // inner occluded lining (-Z facing, w=0.005) offset by -6 mm behind it.
            // If occluded inner vertices are left with infinite surface deviation, collapsing across the
            // concave trough cuts chords in +Z straight through the visible outer hair sheet.
            const int cols = 12;
            const int rows = 8;
            const float halfW = 0.12f;
            const float height = 0.24f;
            const float shellGap = 0.006f;
            const float curveDepth = 0.06f;

            static float OuterSurfaceZ(float x)
            {
                var u = x / halfW;
                return curveDepth * u * u;
            }

            var vertsPerSheet = (cols + 1) * (rows + 1);
            var verts = new Vector3[vertsPerSheet * 2];
            var uvs = new Vector2[vertsPerSheet * 2];
            var rawWeights = new float[vertsPerSheet * 2];
            var tris = new List<int>(cols * rows * 12);

            for (var r = 0; r <= rows; r++)
            {
                var v = (float)r / rows;
                var y = (v - 0.5f) * height;
                for (var c = 0; c <= cols; c++)
                {
                    var u = (float)c / cols;
                    var x = (u - 0.5f) * (2f * halfW);
                    var zOuter = OuterSurfaceZ(x);
                    var idxOuter = r * (cols + 1) + c;
                    var idxInner = vertsPerSheet + idxOuter;
                    verts[idxOuter] = new Vector3(x, y, zOuter);
                    verts[idxInner] = new Vector3(x, y, zOuter - shellGap);
                    uvs[idxOuter] = new Vector2(u * 0.45f, v);
                    uvs[idxInner] = new Vector2(0.55f + u * 0.45f, v);
                    rawWeights[idxOuter] = 5.0f;
                    rawWeights[idxInner] = 0.005f;
                }
            }

            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    var i00 = r * (cols + 1) + c;
                    var i10 = i00 + 1;
                    var i01 = i00 + (cols + 1);
                    var i11 = i01 + 1;
                    // Outer sheet (+Z facing)
                    tris.Add(i00); tris.Add(i01); tris.Add(i10);
                    tris.Add(i10); tris.Add(i01); tris.Add(i11);
                    // Inner sheet (-Z facing)
                    var j00 = vertsPerSheet + i00;
                    var j10 = vertsPerSheet + i10;
                    var j01 = vertsPerSheet + i01;
                    var j11 = vertsPerSheet + i11;
                    tris.Add(j00); tris.Add(j10); tris.Add(j01);
                    tris.Add(j10); tris.Add(j11); tris.Add(j01);
                }
            }

            var source = new Mesh();
            var output = new Mesh();
            try
            {
                source.vertices = verts;
                source.uv = uvs;
                source.triangles = tris.ToArray();
                source.RecalculateNormals();
                source.RecalculateBounds();

                var importance = PerVertexImportanceWeights.FromWeights(rawWeights)!;
                var inputs = FaQemInputs.FromPerVertexImportanceWeights(importance)!;

                var opts = MeshSimplifierOptions.ExtremeAvatar;
                opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                opts.SkinningProtection.Enabled = false;
                opts.SkinningProtection.PreserveJointTransitions = false;
                opts.FaQem.PreserveHairStrands = true;
                opts.FaQem.MaxSurfaceDeviation = 0.002f;
                opts.FaQem.AllowRelaxedFallback = false;

                var minTarget = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 1,
                };
                var history = MeshSimplifier.SimplifyWithHistory(source, minTarget, opts, null, output, null, inputs);

                var outVerts = output.vertices;
                var outTris = output.triangles;
                var outerTriCount = 0;
                var innerTriCount = 0;
                var maxInnerPenetration = float.NegativeInfinity;

                for (var t = 0; t < outTris.Length; t += 3)
                {
                    var a = outTris[t];
                    var b = outTris[t + 1];
                    var c = outTris[t + 2];
                    var isInner = history.OutputVertexToSourceVertex[a] >= vertsPerSheet;
                    if (!isInner)
                    {
                        outerTriCount++;
                        continue;
                    }
                    innerTriCount++;
                    var pa = outVerts[a];
                    var pb = outVerts[b];
                    var pc = outVerts[c];
                    // Sample vertices, edge midpoints, and centroid of every surviving inner triangle
                    // against the exact outer surface height OuterSurfaceZ(x).
                    var samples = new[]
                    {
                        pa, pb, pc,
                        (pa + pb) * 0.5f,
                        (pb + pc) * 0.5f,
                        (pc + pa) * 0.5f,
                        (pa + pb + pc) / 3f,
                    };
                    for (var s = 0; s < samples.Length; s++)
                    {
                        var penetration = samples[s].z - OuterSurfaceZ(samples[s].x);
                        if (penetration > maxInnerPenetration) maxInnerPenetration = penetration;
                    }
                }

                Assert.Less(maxInnerPenetration, 0f,
                    $"Occluded inner hair lining poked {maxInnerPenetration * 1000f:F2} mm through the visible outer hair sheet.");
                Assert.Less(innerTriCount, outerTriCount,
                    $"Occluded inner hair lining ({innerTriCount} tris) should still simplify further than the visible outer sheet ({outerTriCount} tris).");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public async System.Threading.Tasks.Task RelaxedStage2bDrainsOptionalUvAndShapeGuardsBeforeStage2cOpensSeams(bool withActiveBlendShape)
        {
            // Open-ended cylinder with welded vertical UV seams (2 split UV panels sharing exact
            // world positions along two vertical seam lines) plus strongly warped interior UVs (and optionally
            // an active fit blendshape that creases sharply on collapse) so Stage 2b's primary pass exhausts
            // above the requested target. The secondary Stage 2b drain must finish safely without dropping into
            // Stage 2c (AllowUnsafeGeometry = true) and tearing welded seams open into cracks.
            const int segsPerPanel = 8;
            const int rows = 10;
            const int totalSegs = segsPerPanel * 2;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            var bsDeltas = new List<Vector3>();

            for (var panel = 0; panel < 2; panel++)
            {
                var panelBase = verts.Count;
                for (var r = 0; r <= rows; r++)
                {
                    var v = (float)r / rows;
                    var y = v * 0.5f;
                    var radius = 0.14f + 0.04f * v;
                    for (var s = 0; s <= segsPerPanel; s++)
                    {
                        // Exact modulo wrap so seam vertices at seg 0 and totalSegs share bitwise-identical positions.
                        var seg = (panel * segsPerPanel + s) % totalSegs;
                        var angle = (float)seg / totalSegs * Mathf.PI * 2f;
                        var x = Mathf.Cos(angle) * radius;
                        var z = Mathf.Sin(angle) * radius;
                        verts.Add(new Vector3(x, y, z));

                        // Warped interior UVs that constrain interpolated-UV merges tightly in Stage 1 / 2a / primary 2b.
                        var uLocal = (float)s / segsPerPanel;
                        var warp = 0.08f * Mathf.Sin(uLocal * Mathf.PI * 3f) * Mathf.Sin(v * Mathf.PI);
                        var uCoord = (panel == 0 ? 0.05f : 0.55f) + 0.4f * uLocal;
                        var vCoord = 0.1f + 0.8f * v + warp;
                        uvs.Add(new Vector2(uCoord, vCoord));

                        // Optional active blendshape creating a steep radial pleat on alternating rows.
                        var pleat = (r % 2 == 1 && s > 0 && s < segsPerPanel) ? 0.035f : 0f;
                        bsDeltas.Add(new Vector3(Mathf.Cos(angle) * pleat, 0f, Mathf.Sin(angle) * pleat));
                    }
                }
                var stride = segsPerPanel + 1;
                for (var r = 0; r < rows; r++)
                for (var s = 0; s < segsPerPanel; s++)
                {
                    var i = panelBase + r * stride + s;
                    tris.Add(i); tris.Add(i + stride + 1); tris.Add(i + 1);
                    tris.Add(i); tris.Add(i + stride); tris.Add(i + stride + 1);
                }
            }

            var source = new Mesh
            {
                name = withActiveBlendShape ? "WeldedSeamCylinder_BS" : "WeldedSeamCylinder_UV",
                vertices = verts.ToArray(),
                uv = uvs.ToArray(),
                triangles = tris.ToArray(),
            };
            source.RecalculateNormals();
            source.RecalculateTangents();
            source.RecalculateBounds();
            FaQemInputs? faQemInputs = null;
            if (withActiveBlendShape)
            {
                var zero = new Vector3[verts.Count];
                source.AddBlendShapeFrame("Pleat", 100f, bsDeltas.ToArray(), zero, zero);
                var active = new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 100f) });
                faQemInputs = new FaQemInputs(active, null, null, null);
            }

            var syncOut = new Mesh();
            var replayOut = new Mesh();
            try
            {
                FaQemReplayCache.Clear();
                var srcWeldedOpen = CountWeldedOpenBoundaryEdges(source);
                Assert.AreEqual(totalSegs * 2, srcWeldedOpen, "Source cylinder should only have open edges on top and bottom rims.");

                var opts = MeshSimplifierOptions.Default;
                opts.FaQem.ExperimentalUvEnabled = true;
                opts.FaQem.ExperimentalJointUv = false;
                opts.FaQem.MaxSurfaceDeviation = 0.0015f;
                opts.FaQem.AllowRelaxedFallback = true;

                // Push aggressively below Stage 1 floor (320 -> 56 tris) so Stage 2b secondary drain is exercised.
                const int targetTris = 56;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = targetTris,
                };
                var report = MeshSimplifier.SimplifyWithReport(source, target, opts, null, syncOut, null, faQemInputs);
                var outTris = syncOut.triangles.Length / 3;
                Assert.LessOrEqual(outTris, targetTris + 2, "Relaxed Stage 2b drain must reach the requested target.");
                Assert.IsTrue(report.UsedFaQemRelaxedFallback, "Fixture must exercise relaxed fallback.");

                // Welded seam integrity: verify exact open-cylinder boundary topology (exactly 2 simple closed
                // boundary loops with every boundary vertex degree == 2, and no vertical seam tear spanning height).
                var outBoundary = AnalyzeWeldedBoundaryTopology(syncOut);
                Assert.LessOrEqual(outBoundary.OpenEdgeCount, srcWeldedOpen,
                    $"Stage 2b drain opened welded seams (srcOpen={srcWeldedOpen}, outOpen={outBoundary.OpenEdgeCount}).");
                Assert.AreEqual(2, outBoundary.LoopCount,
                    $"Open cylinder must preserve exactly 2 closed rim boundary loops with zero interior seam cracks (found {outBoundary.LoopCount} loops, nonManifoldBoundaryVerts={outBoundary.NonDegreeTwoVertexCount}).");
                Assert.AreEqual(0, outBoundary.NonDegreeTwoVertexCount,
                    "Welded boundary loops must stay simple (no T-junction seam tears).");
                Assert.Less(outBoundary.MaxLoopYSpan, 0.35f,
                    $"A boundary loop spanned {outBoundary.MaxLoopYSpan:F3} m vertically, indicating a vertical seam crack connecting top and bottom rims.");

                // All output vertices, UVs, and blendshape deltas must remain finite.
                var outVerts = syncOut.vertices;
                for (var i = 0; i < outVerts.Length; i++)
                    Assert.IsTrue(float.IsFinite(outVerts[i].x) && float.IsFinite(outVerts[i].y) && float.IsFinite(outVerts[i].z));
                var outUvs = syncOut.uv;
                for (var i = 0; i < outUvs.Length; i++)
                    Assert.IsTrue(float.IsFinite(outUvs[i].x) && float.IsFinite(outUvs[i].y));
                if (withActiveBlendShape)
                {
                    var dv = new Vector3[outVerts.Length];
                    syncOut.GetBlendShapeFrameVertices(0, 0, dv, null, null);
                    for (var i = 0; i < dv.Length; i++)
                        Assert.IsTrue(float.IsFinite(dv[i].x) && float.IsFinite(dv[i].y) && float.IsFinite(dv[i].z));
                }

                // Also verify zero-UV-weight drain preserves finite UVs.
                var zeroWeightOpts = opts;
                zeroWeightOpts.FaQem.ExperimentalUvWeight = 0f;
                var zeroWeightOut = new Mesh();
                try
                {
                    MeshSimplifier.Simplify(source, target, zeroWeightOpts, null, zeroWeightOut, null, faQemInputs);
                    foreach (var uv in zeroWeightOut.uv)
                        Assert.IsTrue(float.IsFinite(uv.x) && float.IsFinite(uv.y));
                }
                finally { Object.DestroyImmediate(zeroWeightOut); }

                // Count-profile and replay parity must match sync output identically (including blendshape deltas).
                var profile = MeshSimplifier.MeasureFaQemCounts(source, 0, opts, null, null, faQemInputs);
                Assert.IsTrue(profile.TryGetOutput(targetTris, out var profileTris));
                Assert.AreEqual(outTris, profileTris, "Count profile must match sync output across Stage 2b drain.");

                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(source, opts, faQemInputs: faQemInputs);
                await replay.WriteAsync(targetTris, replayOut);
                CollectionAssert.AreEqual(syncOut.vertices, replayOut.vertices, "Replay vertices must match sync across Stage 2b drain.");
                CollectionAssert.AreEqual(syncOut.triangles, replayOut.triangles, "Replay triangles must match sync across Stage 2b drain.");
                CollectionAssert.AreEqual(syncOut.uv, replayOut.uv, "Replay UVs must match sync across Stage 2b drain.");
                if (withActiveBlendShape)
                {
                    Assert.AreEqual(syncOut.blendShapeCount, replayOut.blendShapeCount);
                    var syncDelta = new Vector3[syncOut.vertexCount];
                    var replayDelta = new Vector3[replayOut.vertexCount];
                    syncOut.GetBlendShapeFrameVertices(0, 0, syncDelta, null, null);
                    replayOut.GetBlendShapeFrameVertices(0, 0, replayDelta, null, null);
                    CollectionAssert.AreEqual(syncDelta, replayDelta, "Replay blendshape deltas must match sync across Stage 2b drain.");
                }
            }
            finally
            {
                FaQemReplayCache.Clear();
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(syncOut);
                Object.DestroyImmediate(replayOut);
            }
        }

        private static (int OpenEdgeCount, int LoopCount, int NonDegreeTwoVertexCount, float MaxLoopYSpan) AnalyzeWeldedBoundaryTopology(Mesh mesh)
        {
            var verts = mesh.vertices;
            var tris = mesh.triangles;
            var weld = new Dictionary<(long, long, long), int>(verts.Length);
            var map = new int[verts.Length];
            var weldedY = new List<float>();
            for (var i = 0; i < verts.Length; i++)
            {
                var p = verts[i];
                var key = ((long)Math.Round(p.x * 100000.0), (long)Math.Round(p.y * 100000.0), (long)Math.Round(p.z * 100000.0));
                if (!weld.TryGetValue(key, out var id))
                {
                    id = weldedY.Count;
                    weld[key] = id;
                    weldedY.Add(p.y);
                }
                map[i] = id;
            }
            var edgeCounts = new Dictionary<long, int>(tris.Length);
            for (var t = 0; t < tris.Length; t += 3)
            {
                int a = map[tris[t]], b = map[tris[t + 1]], c = map[tris[t + 2]];
                if (a == b || b == c || c == a) continue;
                int[] e0 = { a, b, c }; int[] e1 = { b, c, a };
                for (var k = 0; k < 3; k++)
                {
                    var u = Math.Min(e0[k], e1[k]);
                    var v = Math.Max(e0[k], e1[k]);
                    var ek = ((long)u << 32) | (uint)v;
                    edgeCounts[ek] = edgeCounts.TryGetValue(ek, out var cnt) ? cnt + 1 : 1;
                }
            }
            var adj = new Dictionary<int, List<int>>();
            var openEdges = 0;
            foreach (var kv in edgeCounts)
            {
                if (kv.Value != 1) continue;
                openEdges++;
                var u = (int)(kv.Key >> 32);
                var v = (int)(uint)kv.Key;
                if (!adj.TryGetValue(u, out var lu)) adj[u] = lu = new List<int>(2);
                if (!adj.TryGetValue(v, out var lv)) adj[v] = lv = new List<int>(2);
                lu.Add(v);
                lv.Add(u);
            }
            var nonDeg2 = 0;
            foreach (var kv in adj)
                if (kv.Value.Count != 2) nonDeg2++;
            var visited = new HashSet<int>();
            var loops = 0;
            var maxYSpan = 0f;
            var queue = new Queue<int>();
            foreach (var start in adj.Keys)
            {
                if (!visited.Add(start)) continue;
                loops++;
                var minY = float.PositiveInfinity;
                var maxY = float.NegativeInfinity;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    var y = weldedY[cur];
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    foreach (var nb in adj[cur])
                        if (visited.Add(nb)) queue.Enqueue(nb);
                }
                if (maxY - minY > maxYSpan) maxYSpan = maxY - minY;
            }
            return (openEdges, loops, nonDeg2, maxYSpan);
        }

        [Test]
        public async Task OpenBorderRetractionGuardPreventsFlatClothErosionWhenBorderPreservationIsOff()
        {
            // Build a 2-submesh fixture matching a single-Body avatar with protected material slots:
            // Submesh 0: flat open-border cloth sheet (20x20 quads = 800 tris) spanning x in [-0.20, 0.20], y in [0, 0.40].
            // Submesh 1: separate protected patch (6x6 quads = 72 tris) locked by ProtectedVertexSelection.
            const int clothCols = 20, clothRows = 20;
            const int lockCols = 6, lockRows = 6;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var clothTris = new List<int>();
            var lockTris = new List<int>();

            for (var r = 0; r <= clothRows; r++)
            {
                var v = (float)r / clothRows;
                for (var c = 0; c <= clothCols; c++)
                {
                    var u = (float)c / clothCols;
                    verts.Add(new Vector3(-0.20f + 0.40f * u, 0.40f * v, 0f));
                    uvs.Add(new Vector2(u, v));
                }
            }
            for (var r = 0; r < clothRows; r++)
            {
                for (var c = 0; c < clothCols; c++)
                {
                    var a = r * (clothCols + 1) + c;
                    var b = a + 1;
                    var d = a + (clothCols + 1);
                    var e = d + 1;
                    clothTris.Add(a); clothTris.Add(d); clothTris.Add(b);
                    clothTris.Add(b); clothTris.Add(d); clothTris.Add(e);
                }
            }

            var lockStart = verts.Count;
            for (var r = 0; r <= lockRows; r++)
            {
                var v = (float)r / lockRows;
                for (var c = 0; c <= lockCols; c++)
                {
                    var u = (float)c / lockCols;
                    verts.Add(new Vector3(0.50f + 0.10f * u, 0.10f * v, 0f));
                    uvs.Add(new Vector2(u, v));
                }
            }
            for (var r = 0; r < lockRows; r++)
            {
                for (var c = 0; c < lockCols; c++)
                {
                    var a = lockStart + r * (lockCols + 1) + c;
                    var b = a + 1;
                    var d = a + (lockCols + 1);
                    var e = d + 1;
                    lockTris.Add(a); lockTris.Add(d); lockTris.Add(b);
                    lockTris.Add(b); lockTris.Add(d); lockTris.Add(e);
                }
            }

            var source = new Mesh { name = "OpenBorderClothWithProtectedPatch" };
            source.SetVertices(verts);
            source.SetUVs(0, uvs);
            source.subMeshCount = 2;
            source.SetTriangles(clothTris, 0);
            source.SetTriangles(lockTris, 1);
            source.RecalculateNormals();
            source.RecalculateBounds();

            var lockedBits = new bool[verts.Count];
            for (var i = lockStart; i < verts.Count; i++) lockedBits[i] = true;
            var protection = new ProtectedVertexSelection(lockedBits);

            var guardedOut = new Mesh();
            var unguardedOut = new Mesh();
            var borderPreservedOut = new Mesh();
            var replayedOut = new Mesh();

            static (int Tris, float Area, float MinX, float MaxX, float MinY, float MaxY) MeasureSubmesh0(Mesh mesh)
            {
                var v = mesh.vertices;
                var t = mesh.GetTriangles(0);
                var area = 0f;
                var minX = float.PositiveInfinity;
                var maxX = float.NegativeInfinity;
                var minY = float.PositiveInfinity;
                var maxY = float.NegativeInfinity;
                for (var i = 0; i < t.Length; i += 3)
                {
                    var p0 = v[t[i]];
                    var p1 = v[t[i + 1]];
                    var p2 = v[t[i + 2]];
                    area += 0.5f * Vector3.Cross(p1 - p0, p2 - p0).magnitude;
                    foreach (var p in new[] { p0, p1, p2 })
                    {
                        if (p.x < minX) minX = p.x;
                        if (p.x > maxX) maxX = p.x;
                        if (p.y < minY) minY = p.y;
                        if (p.y > maxY) maxY = p.y;
                    }
                }
                return (t.Length / 3, area, minX, maxX, minY, maxY);
            }

            try
            {
                var baseOpts = MeshSimplifierOptions.ExtremeAvatar;
                baseOpts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                baseOpts.SkinningProtection.Enabled = false;
                baseOpts.SkinningProtection.PreserveJointTransitions = false;
                baseOpts.PreserveBorderEdges = false;
                baseOpts.FaQem.PreserveHairStrands = false;
                baseOpts.FaQem.AllowRelaxedFallback = false;
                baseOpts.FaQem.MaxSurfaceDeviation = 0.002f;

                // Drain Stage 1 completely to its floor (target = 1 < 72 locked tris), matching a floor-hit avatar.
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 1 };
                MeshSimplifier.Simplify(source, target, baseOpts, null, guardedOut, protection);

                var unguardedOpts = baseOpts;
                unguardedOpts.FaQem.MaxSurfaceDeviation = 0f;
                MeshSimplifier.Simplify(source, target, unguardedOpts, null, unguardedOut, protection);

                var borderOnOpts = baseOpts;
                borderOnOpts.PreserveBorderEdges = true;
                MeshSimplifier.Simplify(source, target, borderOnOpts, null, borderPreservedOut, protection);

                var srcStats = MeasureSubmesh0(source);
                var guardedStats = MeasureSubmesh0(guardedOut);
                var unguardedStats = MeasureSubmesh0(unguardedOut);
                var borderOnStats = MeasureSubmesh0(borderPreservedOut);

                // Sanity check: without MaxSurfaceDeviation, open cloth collapses/erodes away almost completely.
                Assert.Less(unguardedStats.Area, srcStats.Area * 0.25f,
                    $"Expected unguarded MaxSurfaceDeviation=0 to erode flat cloth sheet (area={unguardedStats.Area:F4} vs {srcStats.Area:F4}).");

                // Fix 1: with MaxSurfaceDeviation > 0 and PreserveBorderEdges = false, open border retraction is bounded.
                Assert.Greater(guardedStats.Area, srcStats.Area * 0.98f,
                    $"Open-border guard must prevent flat cloth erosion (area={guardedStats.Area:F4} vs source {srcStats.Area:F4}).");
                Assert.That(guardedStats.MinX, Is.EqualTo(-0.20f).Within(0.003f), "Left open hem must not retract inward.");
                Assert.That(guardedStats.MaxX, Is.EqualTo(0.20f).Within(0.003f), "Right open hem must not retract inward.");
                Assert.That(guardedStats.MinY, Is.EqualTo(0.00f).Within(0.003f), "Bottom open hem must not retract inward.");
                Assert.That(guardedStats.MaxY, Is.EqualTo(0.40f).Within(0.003f), "Top open hem must not retract inward.");

                // Straight open borders must still simplify along the hem, beating PreserveBorderEdges=true.
                Assert.Less(guardedStats.Tris, borderOnStats.Tris,
                    $"Unchecked PreserveBorderEdges should still simplify straight open borders ({guardedStats.Tris} vs border-ON {borderOnStats.Tris}).");
                Assert.LessOrEqual(guardedStats.Tris, 20,
                    $"Flat cloth sheet should simplify cleanly to minimal triangles while keeping its silhouette (got {guardedStats.Tris}).");
                AssertEverySurvivingVertexIsManifoldSingleFan(guardedOut);

                // Bit-exact FaQemReplay parity under open-border surface guard.
                var plan = await MeshSimplifier.PrepareFaQemReplayAsync(source, baseOpts, protection: protection);
                await plan.WriteAsync(1, replayedOut);
                CollectionAssert.AreEqual(guardedOut.vertices, replayedOut.vertices);
                CollectionAssert.AreEqual(guardedOut.triangles, replayedOut.triangles);
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(guardedOut);
                Object.DestroyImmediate(unguardedOut);
                Object.DestroyImmediate(borderPreservedOut);
                Object.DestroyImmediate(replayedOut);
            }
        }

        [Test]
        public void OpenBorderGuardProtectsObtuseCornersSimplifiesAnisotropicHemsAndPreservesDualAnchors()
        {
            static float MinOpenBoundaryVertexDistance(Mesh mesh, Vector3 target)
            {
                var verts = mesh.vertices;
                var tris = mesh.triangles;
                var edgeCounts = new Dictionary<(int, int), int>();
                for (var i = 0; i < tris.Length; i += 3)
                {
                    for (var k = 0; k < 3; k++)
                    {
                        var u = tris[i + k];
                        var v = tris[i + (k + 1) % 3];
                        var key = u < v ? (u, v) : (v, u);
                        edgeCounts.TryGetValue(key, out var c);
                        edgeCounts[key] = c + 1;
                    }
                }
                var boundaryVerts = new HashSet<int>();
                foreach (var kv in edgeCounts)
                {
                    if (kv.Value != 1) continue;
                    boundaryVerts.Add(kv.Key.Item1);
                    boundaryVerts.Add(kv.Key.Item2);
                }
                var best = float.PositiveInfinity;
                foreach (var vi in boundaryVerts)
                {
                    var d = Vector3.Distance(verts[vi], target);
                    if (d < best) best = d;
                }
                return best;
            }

            static int CountOpenBoundaryVerticesInBox(Mesh mesh, float maxX, float maxY)
            {
                var verts = mesh.vertices;
                var tris = mesh.triangles;
                var edgeCounts = new Dictionary<(int, int), int>();
                for (var i = 0; i < tris.Length; i += 3)
                {
                    for (var k = 0; k < 3; k++)
                    {
                        var u = tris[i + k];
                        var v = tris[i + (k + 1) % 3];
                        var key = u < v ? (u, v) : (v, u);
                        edgeCounts.TryGetValue(key, out var c);
                        edgeCounts[key] = c + 1;
                    }
                }
                var boundaryVerts = new HashSet<int>();
                foreach (var kv in edgeCounts)
                {
                    if (kv.Value != 1) continue;
                    boundaryVerts.Add(kv.Key.Item1);
                    boundaryVerts.Add(kv.Key.Item2);
                }
                var count = 0;
                foreach (var vi in boundaryVerts)
                {
                    var p = verts[vi];
                    if (p.x <= maxX && p.y <= maxY) count++;
                }
                return count;
            }

            static float TotalArea(Mesh mesh)
            {
                var v = mesh.vertices;
                var t = mesh.triangles;
                var area = 0f;
                for (var i = 0; i < t.Length; i += 3)
                    area += 0.5f * Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]).magnitude;
                return area;
            }

            var opts = MeshSimplifierOptions.ExtremeAvatar;
            opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
            opts.SkinningProtection.Enabled = false;
            opts.SkinningProtection.PreserveJointTransitions = false;
            opts.PreserveBorderEdges = false;
            opts.FaQem.PreserveHairStrands = false;
            opts.FaQem.AllowRelaxedFallback = false;
            opts.FaQem.MaxSurfaceDeviation = 0.002f;
            var drainTarget = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 1 };

            // 1. Flat trapezoid with ~119-degree obtuse top corners and heavily subdivided (30-seg) straight hems.
            var trapVerts = new List<Vector3>();
            var trapUvs = new List<Vector2>();
            var trapTris = new List<int>();
            const int trapCols = 30, trapRows = 6;
            for (var r = 0; r <= trapRows; r++)
            {
                var v = (float)r / trapRows;
                var halfW = Mathf.Lerp(0.30f, 0.16f, v); // slope dx/dy = 0.14 / 0.25 -> top interior angle ~119.2 deg
                var y = 0.25f * v;
                for (var c = 0; c <= trapCols; c++)
                {
                    var u = (float)c / trapCols;
                    var x = Mathf.Lerp(-halfW, halfW, u);
                    trapVerts.Add(new Vector3(x, y, 0f));
                    trapUvs.Add(new Vector2((x + 0.30f) / 0.60f, v));
                }
            }
            for (var r = 0; r < trapRows; r++)
            {
                for (var c = 0; c < trapCols; c++)
                {
                    var a = r * (trapCols + 1) + c;
                    var b = a + 1;
                    var d = a + (trapCols + 1);
                    var e = d + 1;
                    trapTris.Add(a); trapTris.Add(d); trapTris.Add(b);
                    trapTris.Add(b); trapTris.Add(d); trapTris.Add(e);
                }
            }
            var trapSrc = new Mesh { name = "ObtuseTrapezoid" };
            trapSrc.SetVertices(trapVerts);
            trapSrc.SetUVs(0, trapUvs);
            trapSrc.SetTriangles(trapTris, 0);
            trapSrc.RecalculateNormals();
            trapSrc.RecalculateBounds();
            var trapOut = new Mesh();

            // 2. 4:1 anisotropic rectangular cloth grid (dx = 0.01 m, dy = 0.04 m -> diagonal = 4.12x hem edge).
            var anisoVerts = new List<Vector3>();
            var anisoUvs = new List<Vector2>();
            var anisoTris = new List<int>();
            const int anisoCols = 40, anisoRows = 10;
            for (var r = 0; r <= anisoRows; r++)
            {
                var v = (float)r / anisoRows;
                for (var c = 0; c <= anisoCols; c++)
                {
                    var u = (float)c / anisoCols;
                    anisoVerts.Add(new Vector3(-0.20f + 0.40f * u, 0.40f * v, 0f));
                    anisoUvs.Add(new Vector2(u, v));
                }
            }
            for (var r = 0; r < anisoRows; r++)
            {
                for (var c = 0; c < anisoCols; c++)
                {
                    var a = r * (anisoCols + 1) + c;
                    var b = a + 1;
                    var d = a + (anisoCols + 1);
                    var e = d + 1;
                    anisoTris.Add(a); anisoTris.Add(d); anisoTris.Add(b);
                    anisoTris.Add(b); anisoTris.Add(d); anisoTris.Add(e);
                }
            }
            var anisoSrc = new Mesh { name = "AnisotropicClothGrid" };
            anisoSrc.SetVertices(anisoVerts);
            anisoSrc.SetUVs(0, anisoUvs);
            anisoSrc.SetTriangles(anisoTris, 0);
            anisoSrc.RecalculateNormals();
            anisoSrc.RecalculateBounds();
            var anisoOut = new Mesh();
            var anisoBorderOnOut = new Mesh();

            // 3. Stepped open hem with chained closely spaced 90-degree corners (spacing ~0.9x maxDev -> chain could drift without enclosing-ball merge).
            //    Mesh diagonal ~0.50 m -> maxDev = 0.002 * 0.50 = 1.0 mm. Build 5 small 0.8 mm steps at the bottom-left corner.
            var stepVerts = new List<Vector3>();
            var stepUvs = new List<Vector2>();
            var stepTris = new List<int>();
            // Build a 10x10 base sheet [0, 0.40] x [0, 0.30] plus a 5-step staircase extending left in 0.0008 m steps.
            var stairXs = new[] { -0.0040f, -0.0032f, -0.0024f, -0.0016f, -0.0008f, 0.0f, 0.10f, 0.20f, 0.30f, 0.40f };
            var stairYs = new[] { 0.0f, 0.0008f, 0.0016f, 0.0024f, 0.0032f, 0.0040f, 0.08f, 0.16f, 0.24f, 0.30f };
            var sCols = stairXs.Length - 1;
            var sRows = stairYs.Length - 1;
            for (var r = 0; r <= sRows; r++)
            {
                for (var c = 0; c <= sCols; c++)
                {
                    stepVerts.Add(new Vector3(stairXs[c], stairYs[r], 0f));
                    stepUvs.Add(new Vector2((stairXs[c] + 0.004f) / 0.404f, stairYs[r] / 0.30f));
                }
            }
            for (var r = 0; r < sRows; r++)
            {
                for (var c = 0; c < sCols; c++)
                {
                    // Carve out cells where r < 5 && c < 5 - r to form a 5-step 90-degree staircase of 0.8 mm corners!
                    if (r < 5 && c < 4 - r) continue;
                    var a = r * (sCols + 1) + c;
                    var b = a + 1;
                    var d = a + (sCols + 1);
                    var e = d + 1;
                    stepTris.Add(a); stepTris.Add(d); stepTris.Add(b);
                    stepTris.Add(b); stepTris.Add(d); stepTris.Add(e);
                }
            }
            var stepSrc = new Mesh { name = "SteppedDualAnchorHem" };
            stepSrc.SetVertices(stepVerts);
            stepSrc.SetUVs(0, stepUvs);
            stepSrc.SetTriangles(stepTris, 0);
            stepSrc.RecalculateNormals();
            stepSrc.RecalculateBounds();
            var stepOut = new Mesh();

            try
            {
                // Assert 1: Obtuse ~119 deg corners stay strictly within MaxSurfaceDeviation despite 30 collinear hem segments.
                MeshSimplifier.Simplify(trapSrc, drainTarget, opts, trapOut);
                var trapLimit = opts.FaQem.MaxSurfaceDeviation * trapSrc.bounds.size.magnitude + 1e-5f;
                foreach (var corner in new[]
                {
                    new Vector3(-0.30f, 0f, 0f),
                    new Vector3(0.30f, 0f, 0f),
                    new Vector3(-0.16f, 0.25f, 0f),
                    new Vector3(0.16f, 0.25f, 0f),
                })
                {
                    Assert.LessOrEqual(MinOpenBoundaryVertexDistance(trapOut, corner), trapLimit,
                        $"Obtuse trapezoid corner {corner} retracted beyond MaxSurfaceDeviation ({trapLimit:F5} m).");
                }
                Assert.LessOrEqual(trapOut.triangles.Length / 3, 12,
                    $"Flat trapezoid with straight hems should still simplify cleanly (got {trapOut.triangles.Length / 3} tris).");
                Assert.That(TotalArea(trapOut), Is.EqualTo(TotalArea(trapSrc)).Within(TotalArea(trapSrc) * 0.02f));

                // Assert 2: 4:1 anisotropic straight hems must NOT be pinned by interior spoke ratios.
                MeshSimplifier.Simplify(anisoSrc, drainTarget, opts, anisoOut);
                var borderOnOpts = opts;
                borderOnOpts.PreserveBorderEdges = true;
                MeshSimplifier.Simplify(anisoSrc, drainTarget, borderOnOpts, anisoBorderOnOut);
                Assert.LessOrEqual(anisoOut.triangles.Length / 3, 12,
                    $"4:1 anisotropic straight cloth hems must simplify without pinning (got {anisoOut.triangles.Length / 3} tris).");
                Assert.Less(anisoOut.triangles.Length, anisoBorderOnOut.triangles.Length);
                Assert.That(TotalArea(anisoOut), Is.EqualTo(TotalArea(anisoSrc)).Within(TotalArea(anisoSrc) * 0.01f));

                // Assert 3: Chained nearby corners actually merge anchored pairs while every original
                // convex and concave staircase turn stays strictly within MaxSurfaceDeviation (no 1.15x slack).
                const int originalAnchoredTurns = 9; // 5 convex + 4 concave turns in the staircase region
                MeshSimplifier.Simplify(stepSrc, drainTarget, opts, stepOut);
                var survivingStairVerts = CountOpenBoundaryVerticesInBox(stepOut, 0.001f, 0.005f);
                Assert.Less(survivingStairVerts, originalAnchoredTurns,
                    $"Expected at least one pair of anchored staircase turns to merge (anchoredTurns={originalAnchoredTurns}, surviving={survivingStairVerts}).");
                var stepLimit = opts.FaQem.MaxSurfaceDeviation * stepSrc.bounds.size.magnitude + 1e-6f;
                for (var k = 0; k < 5; k++)
                {
                    var convexCorner = new Vector3(stairXs[4 - k], stairYs[k], 0f);
                    Assert.LessOrEqual(MinOpenBoundaryVertexDistance(stepOut, convexCorner), stepLimit,
                        $"Chained convex corner {k} at {convexCorner} drifted past enclosing-ball deviation bound ({stepLimit:F6} m).");
                }
                for (var k = 0; k < 4; k++)
                {
                    var concaveCorner = new Vector3(stairXs[4 - k], stairYs[k + 1], 0f);
                    Assert.LessOrEqual(MinOpenBoundaryVertexDistance(stepOut, concaveCorner), stepLimit,
                        $"Chained concave corner {k} at {concaveCorner} drifted past enclosing-ball deviation bound ({stepLimit:F6} m).");
                }
                AssertEverySurvivingVertexIsManifoldSingleFan(trapOut);
                AssertEverySurvivingVertexIsManifoldSingleFan(anisoOut);
                AssertEverySurvivingVertexIsManifoldSingleFan(stepOut);

                // Assert 4: Three-anchor disappearing-third merge-order parity (A=(0,0), B=(d,0), T=(0.5d,0.5d)
                // on an open-border tab where (A+B)+T yields r=0.5d <= 0.6d, whereas (A+T)+B would overconstrain to 0.758d).
                const float tabD = 0.001f;
                var tabVerts = new[]
                {
                    new Vector3(0.0f, 0.0f, 0f),         // 0: A (anchored open-border corner)
                    new Vector3(tabD, 0.0f, 0f),         // 1: B (anchored open-border corner)
                    new Vector3(0.5f * tabD, -0.5f * tabD, 0f), // 2: T (disappearing open-border tip corner)
                    new Vector3(0.0f, 0.40f, 0f),        // 3: top-left sheet corner
                    new Vector3(0.30f, 0.0f, 0f),        // 4: bottom-right sheet corner (diag = 0.50 m)
                    new Vector3(0.30f, 0.40f, 0f),       // 5: top-right sheet corner
                };
                var tabUvs = new Vector2[tabVerts.Length];
                for (var i = 0; i < tabVerts.Length; i++)
                    tabUvs[i] = new Vector2(tabVerts[i].x / 0.30f, (tabVerts[i].y + 0.5f * tabD) / 0.401f);
                var tabTris = new[]
                {
                    0, 2, 1, // protruding tab (A, T, B) -> collapsing (A, B) discards T
                    0, 1, 3,
                    1, 4, 3,
                    4, 5, 3,
                };
                var tabSrc = new Mesh { name = "ThreeAnchorTab" };
                var tabOut = new Mesh();
                try
                {
                    tabSrc.SetVertices(tabVerts);
                    tabSrc.SetUVs(0, tabUvs);
                    tabSrc.SetTriangles(tabTris, 0);
                    tabSrc.RecalculateNormals();
                    tabSrc.RecalculateBounds();
                    var tabOpts = opts;
                    tabOpts.FaQem.MaxSurfaceDeviation = 0.0012f; // 0.0012 * 0.50 m = 0.60 mm (= 0.6 * tabD)
                    MeshSimplifier.Simplify(tabSrc, drainTarget, tabOpts, tabOut);
                    var tabLimit = tabOpts.FaQem.MaxSurfaceDeviation * tabSrc.bounds.size.magnitude + 1e-6f;
                    Assert.Less(tabOut.triangles.Length / 3, 4,
                        "Protruding 3-anchor tab within 0.6*d tolerance should collapse cleanly.");
                    for (var i = 0; i < 3; i++)
                    {
                        Assert.LessOrEqual(MinOpenBoundaryVertexDistance(tabOut, tabVerts[i]), tabLimit,
                            $"3-anchor tab vertex {i} drifted past {tabLimit:F6} m.");
                    }
                    AssertEverySurvivingVertexIsManifoldSingleFan(tabOut);
                }
                finally
                {
                    Object.DestroyImmediate(tabSrc);
                    Object.DestroyImmediate(tabOut);
                }
            }
            finally
            {
                Object.DestroyImmediate(trapSrc);
                Object.DestroyImmediate(trapOut);
                Object.DestroyImmediate(anisoSrc);
                Object.DestroyImmediate(anisoOut);
                Object.DestroyImmediate(anisoBorderOnOut);
                Object.DestroyImmediate(stepSrc);
                Object.DestroyImmediate(stepOut);
            }
        }

        private static int CountWeldedOpenBoundaryEdges(Mesh mesh)
            => AnalyzeWeldedBoundaryTopology(mesh).OpenEdgeCount;

        private static void AssertEverySurvivingVertexIsManifoldSingleFan(Mesh mesh)
        {
            var tris = mesh.triangles;
            var edgeCounts = new Dictionary<(int, int), int>();
            var incidentTris = new Dictionary<int, List<int>>();
            for (var t = 0; t < tris.Length; t += 3)
            {
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                var triIdx = t / 3;
                foreach (var v in new[] { a, b, c })
                {
                    if (!incidentTris.TryGetValue(v, out var list))
                    {
                        list = new List<int>();
                        incidentTris[v] = list;
                    }
                    list.Add(triIdx);
                }
                foreach (var e in new[] { (a, b), (b, c), (c, a) })
                {
                    var key = e.Item1 < e.Item2 ? (e.Item1, e.Item2) : (e.Item2, e.Item1);
                    edgeCounts[key] = edgeCounts.TryGetValue(key, out var cnt) ? cnt + 1 : 1;
                }
            }
            foreach (var kv in edgeCounts)
            {
                Assert.LessOrEqual(kv.Value, 2, $"Non-manifold edge ({kv.Key.Item1}, {kv.Key.Item2}) shared by {kv.Value} triangles.");
            }
            foreach (var kv in incidentTris)
            {
                var v = kv.Key;
                var list = kv.Value;
                if (list.Count <= 1) continue;
                // Check connectivity of the triangle fan around vertex v (two incident triangles are adjacent if they share another vertex).
                var visited = new HashSet<int> { list[0] };
                var queue = new Queue<int>();
                queue.Enqueue(list[0]);
                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    int ca = tris[cur * 3], cb = tris[cur * 3 + 1], cc = tris[cur * 3 + 2];
                    for (var i = 0; i < list.Count; i++)
                    {
                        var other = list[i];
                        if (visited.Contains(other)) continue;
                        int oa = tris[other * 3], ob = tris[other * 3 + 1], oc = tris[other * 3 + 2];
                        var sharedOther =
                            (ca != v && (ca == oa || ca == ob || ca == oc)) ||
                            (cb != v && (cb == oa || cb == ob || cb == oc)) ||
                            (cc != v && (cc == oa || cc == ob || cc == oc));
                        if (sharedOther)
                        {
                            visited.Add(other);
                            queue.Enqueue(other);
                        }
                    }
                }
                Assert.AreEqual(list.Count, visited.Count,
                    $"Non-manifold bow-tie vertex {v}: incident fan split into multiple disconnected components ({visited.Count}/{list.Count}).");
            }
        }
    }
}
