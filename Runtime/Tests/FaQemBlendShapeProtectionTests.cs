#nullable enable
using System;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Tests
{
    public class FaQemBlendShapeProtectionTests
    {
        private static Mesh BuildGridWithAnimatedCrease(int cols = 16, int rows = 12, float width = 0.25f, float height = 0.20f)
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
                var y = (v - 0.5f) * height;
                for (var c = 0; c < vertCols; c++)
                {
                    var u = (float)c / cols;
                    var x = (u - 0.5f) * width;
                    var idx = r * vertCols + c;
                    vertices[idx] = new Vector3(x, y, 0f);
                    uvs[idx] = new Vector2(u, v);

                    // Left half is static; right half has a curved eyelid-like crease across y = 0.
                    if (x > 0.01f)
                    {
                        var upper = y >= 0f ? 1f : -1f;
                        var horizArc = Mathf.Sin(Mathf.Clamp01((x - 0.01f) / (width * 0.5f - 0.01f)) * Mathf.PI);
                        var falloff = Mathf.Clamp01(1f - Mathf.Abs(y) / (height * 0.45f)) * (0.25f + 0.75f * horizArc);
                        deltas[idx] = new Vector3(0f, -upper * 0.018f * falloff, 0.008f * falloff);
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

            var mesh = new Mesh { name = "AnimatedCreaseGrid" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.AddBlendShapeFrame("vrc.blink", 100f, deltas, null, null);
            return mesh;
        }

        private static Mesh BuildSmoothGradientGrid(int cols = 20, int rows = 8, float width = 0.25f, float height = 0.12f)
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
                var y = (v - 0.5f) * height;
                for (var c = 0; c < vertCols; c++)
                {
                    var u = (float)c / cols;
                    var x = (u - 0.5f) * width;
                    var idx = r * vertCols + c;
                    vertices[idx] = new Vector3(x, y, 0f);
                    uvs[idx] = new Vector2(u, v);
                    // Small per-edge step (~0.00075 m), large total span (~0.015 m) across 20 columns.
                    deltas[idx] = new Vector3(0f, 0f, u * 0.015f);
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

            var mesh = new Mesh { name = "SmoothGradientGrid" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.AddBlendShapeFrame("GradZ", 100f, deltas, null, null);
            return mesh;
        }

        private static Mesh BuildRestShrunkOverlayMesh()
        {
            // Two disconnected patches: a large static cheek backdrop (0.25 m) and a rest-shrunk
            // curved overlay patch (0.004 m at rest) that expands 20x (to 0.08 m) under a blendshape.
            var cols = 8;
            var rows = 6;
            var vc = cols + 1;
            var vr = rows + 1;
            var patchVerts = vc * vr;
            var vertices = new Vector3[patchVerts * 2];
            var uvs = new Vector2[vertices.Length];
            var deltas = new Vector3[vertices.Length];
            var tris = new int[cols * rows * 6 * 2];

            // Patch 0: static backdrop.
            for (var r = 0; r < vr; r++)
            {
                var v = (float)r / rows;
                for (var c = 0; c < vc; c++)
                {
                    var u = (float)c / cols;
                    var idx = r * vc + c;
                    vertices[idx] = new Vector3((u - 0.5f) * 0.25f, (v - 0.5f) * 0.20f, 0f);
                    uvs[idx] = new Vector2(u * 0.5f, v);
                }
            }

            // Patch 1: rest-shrunk curved blush/eye highlight overlay expanding 20x.
            for (var r = 0; r < vr; r++)
            {
                var v = (float)r / rows;
                for (var c = 0; c < vc; c++)
                {
                    var u = (float)c / cols;
                    var idx = patchVerts + r * vc + c;
                    var expanded = new Vector3(
                        (u - 0.5f) * 0.08f,
                        (v - 0.5f) * 0.06f,
                        0.015f * Mathf.Sin(u * Mathf.PI) * Mathf.Sin(v * Mathf.PI) + 0.02f);
                    var shrunkCenter = new Vector3(0f, 0f, -0.02f);
                    var rest = Vector3.Lerp(shrunkCenter, expanded, 0.05f);
                    vertices[idx] = rest;
                    uvs[idx] = new Vector2(0.5f + u * 0.5f, v);
                    deltas[idx] = expanded - rest;
                }
            }

            var t = 0;
            for (var p = 0; p < 2; p++)
            {
                var vOff = p * patchVerts;
                for (var r = 0; r < rows; r++)
                {
                    for (var c = 0; c < cols; c++)
                    {
                        var a = vOff + r * vc + c;
                        var b = a + 1;
                        var d = a + vc;
                        var e = d + 1;
                        tris[t++] = a; tris[t++] = d; tris[t++] = b;
                        tris[t++] = b; tris[t++] = d; tris[t++] = e;
                    }
                }
            }

            var mesh = new Mesh { name = "RestShrunkOverlayMesh" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.AddBlendShapeFrame("ShowBlush", 100f, deltas, null, null);
            return mesh;
        }

        private static Mesh BuildDeformedFlipHazardMesh(int cols = 10, int rows = 8)
        {
            var vc = cols + 1;
            var vr = rows + 1;
            var vertices = new Vector3[vc * vr];
            var uvs = new Vector2[vertices.Length];
            var deltas = new Vector3[vertices.Length];
            var tris = new int[cols * rows * 6];

            for (var r = 0; r < vr; r++)
            {
                var v = (float)r / rows;
                var y = (v - 0.5f) * 0.16f;
                for (var c = 0; c < vc; c++)
                {
                    var u = (float)c / cols;
                    var x = (u - 0.5f) * 0.20f;
                    var idx = r * vc + c;
                    vertices[idx] = new Vector3(x, y, 0f);
                    uvs[idx] = new Vector2(u, v);

                    // Create a tight S-curve shear in deformed space where rest triangles are coplanar
                    // but an aggressive horizontal collapse flips orientation when activated.
                    var dy = 0.012f * Mathf.Sin(u * Mathf.PI * 2f) * Mathf.Sin(v * Mathf.PI);
                    var dx = -0.008f * Mathf.Sin(v * Mathf.PI * 2f) * Mathf.Sin(u * Mathf.PI);
                    var dz = 0.010f * Mathf.Cos(u * Mathf.PI * 2f) * Mathf.Sin(v * Mathf.PI);
                    deltas[idx] = new Vector3(dx, dy, dz);
                }
            }

            var t = 0;
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    var a = r * vc + c;
                    var b = a + 1;
                    var d = a + vc;
                    var e = d + 1;
                    tris[t++] = a; tris[t++] = d; tris[t++] = b;
                    tris[t++] = b; tris[t++] = d; tris[t++] = e;
                }
            }

            var mesh = new Mesh { name = "DeformedFlipHazardMesh" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.AddBlendShapeFrame("ShearExpression", 100f, deltas, null, null);
            return mesh;
        }

        private static int CountDeformedInversions(Mesh mesh, int shapeIndex)
        {
            var verts = mesh.vertices;
            var tris = mesh.triangles;
            var deltas = new Vector3[verts.Length];
            mesh.GetBlendShapeFrameVertices(shapeIndex, 0, deltas, null, null);
            var inversions = 0;
            for (var i = 0; i < tris.Length; i += 3)
            {
                var i0 = tris[i];
                var i1 = tris[i + 1];
                var i2 = tris[i + 2];
                var p0 = verts[i0] + deltas[i0];
                var p1 = verts[i1] + deltas[i1];
                var p2 = verts[i2] + deltas[i2];
                var n = Vector3.Cross(p1 - p0, p2 - p0);
                // Original winding faces -Z (cross((0, +dy, 0), (+dx, 0, 0)) = (0, 0, -dx*dy)).
                if (n.z > 1e-10f) inversions++;
            }
            return inversions;
        }

        [Test]
        public void BlendShapeCreaseGuardPreservesMovingCreaseWhileSimplifyingStaticRegion()
        {
            var source = BuildGridWithAnimatedCrease();
            var unprotectedOut = new Mesh();
            var protectedOut = new Mesh();
            try
            {
                var baseOptions = MeshSimplifierOptions.Default;
                baseOptions.PreserveBorderEdges = true;
                baseOptions.FaQem.MaxSurfaceDeviation = 0.001f;
                baseOptions.FaQem.ExperimentalUvEnabled = false;

                var protectedOptions = baseOptions;
                protectedOptions.FaQem.PreserveFacialBlendShapes = true;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 80,
                };

                MeshSimplifier.Simplify(source, target, baseOptions, null, unprotectedOut);
                MeshSimplifier.Simplify(source, target, protectedOptions, null, protectedOut);

                int CountVertsInRegion(Mesh m, Func<Vector3, bool> pred)
                {
                    var count = 0;
                    foreach (var v in m.vertices)
                        if (pred(v)) count++;
                    return count;
                }

                var sourceStaticVerts = CountVertsInRegion(source, v => v.x < -0.02f);
                var protectedStaticVerts = CountVertsInRegion(protectedOut, v => v.x < -0.02f);
                var unprotectedCreaseVerts = CountVertsInRegion(unprotectedOut, v => v.x > 0.02f && Mathf.Abs(v.y) < 0.04f);
                var protectedCreaseVerts = CountVertsInRegion(protectedOut, v => v.x > 0.02f && Mathf.Abs(v.y) < 0.04f);

                Assert.That(protectedStaticVerts, Is.LessThan(sourceStaticVerts),
                    "Static region should still simplify cleanly under the O(1) bloom fast path.");
                Assert.That(protectedCreaseVerts, Is.GreaterThan(unprotectedCreaseVerts),
                    $"Blendshape crease guard should retain more vertices across the moving crease ({protectedCreaseVerts} vs {unprotectedCreaseVerts}).");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(unprotectedOut);
                Object.DestroyImmediate(protectedOut);
            }
        }

        [Test]
        public void CumulativeDriftBoundPreventsChainCreepAcrossLinearGradient()
        {
            var source = BuildSmoothGradientGrid();
            var unprotectedOut = new Mesh();
            var protectedOut = new Mesh();
            try
            {
                var baseOptions = MeshSimplifierOptions.Default;
                baseOptions.PreserveBorderEdges = true;
                baseOptions.FaQem.MaxSurfaceDeviation = 0.001f;
                baseOptions.FaQem.ExperimentalUvEnabled = false;

                var protectedOptions = baseOptions;
                protectedOptions.FaQem.PreserveFacialBlendShapes = true;

                // Use a tight MaxDeltaDeviation so single-step neighbors (~0.00075 m) can merge once,
                // but chaining across multiple columns must halt instead of collapsing the whole strip.
                var deformation = BlendShapeDeformationData.FromMesh(
                    source,
                    normalizedMaxDeltaDeviation: 0.003f, // ~0.00083 m on ~0.277 m diagonal
                    penaltyStrength: 1.0f);
                Assert.IsNotNull(deformation);

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 0,
                };

                MeshSimplifier.Simplify(source, target, baseOptions, null, unprotectedOut);
                MeshSimplifier.Simplify(source, target, protectedOptions, null, protectedOut, null,
                    FaQemInputs.FromBlendShapeDeformation(deformation));

                Assert.That(protectedOut.GetTriangleCount(), Is.GreaterThan(unprotectedOut.GetTriangleCount()),
                    "Cumulative drift bound must stop chained collapses across a smooth blendshape gradient.");
                Assert.That(protectedOut.GetTriangleCount(), Is.LessThan(source.GetTriangleCount()),
                    "Safe collapses within cumulative tolerance should still occur.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(unprotectedOut);
                Object.DestroyImmediate(protectedOut);
            }
        }

        [Test]
        public void RestShrunkOverlayTightensRestSurfaceDeviationProportionally()
        {
            var source = BuildRestShrunkOverlayMesh();
            try
            {
                var deformation = BlendShapeDeformationData.FromMesh(source);
                Assert.IsNotNull(deformation);
                Assert.IsFalse(deformation!.IsEmpty);

                var limits = deformation.BuildExpansionDeviationLimits(0.001f);
                Assert.IsNotNull(limits);
                Assert.IsTrue(limits!.HasAnyLimit);

                var patchVerts = 9 * 7;
                for (var v = 0; v < patchVerts; v++)
                {
                    Assert.IsTrue(float.IsPositiveInfinity(limits[v]),
                        $"Static backdrop vertex {v} should remain unconstrained.");
                }

                var tightenedCount = 0;
                for (var v = patchVerts; v < source.vertexCount; v++)
                {
                    if (limits[v] < 0.0002f) tightenedCount++;
                }
                Assert.That(tightenedCount, Is.GreaterThan(patchVerts / 2),
                    "Rest-shrunk 20x expanding overlay vertices must receive proportionally tightened rest deviation limits.");
            }
            finally
            {
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void DeformedSurfaceFlipGuardPreventsInvertedTrianglesInKeyShapes()
        {
            var source = BuildDeformedFlipHazardMesh();
            var protectedOut = new Mesh();
            try
            {
                Assert.AreEqual(0, CountDeformedInversions(source, 0), "Source fixture must start inversion-free.");

                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.MaxSurfaceDeviation = 0f;
                options.FaQem.ExperimentalUvEnabled = false;
                options.FaQem.PreserveFacialBlendShapes = true;

                // Use a loose delta threshold so only the deformed-surface flip guard acts on orientation.
                var deformation = BlendShapeDeformationData.FromMesh(
                    source,
                    normalizedMaxDeltaDeviation: 0.25f,
                    penaltyStrength: 0f);
                Assert.IsNotNull(deformation);
                Assert.That(deformation!.GuardShapeCount, Is.GreaterThanOrEqualTo(1));

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 40,
                };

                MeshSimplifier.Simplify(source, target, options, null, protectedOut, null,
                    FaQemInputs.FromBlendShapeDeformation(deformation));

                Assert.That(protectedOut.GetTriangleCount(), Is.LessThan(source.GetTriangleCount()));
                Assert.AreEqual(0, CountDeformedInversions(protectedOut, 0),
                    "Deformed-surface flip guard must prevent inverted triangles in guarded blendshapes.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(protectedOut);
            }
        }

        [Test]
        public void RelaxedFallbackReachesLowerTargetWhileAllowUnsafeGeometryBypassesGuard()
        {
            var source = BuildGridWithAnimatedCrease();
            var stage1Out = new Mesh();
            var relaxedOut = new Mesh();
            var unsafeOut = new Mesh();
            try
            {
                var stage1Opts = MeshSimplifierOptions.Default;
                stage1Opts.PreserveBorderEdges = true;
                stage1Opts.FaQem.MaxSurfaceDeviation = 0.001f;
                stage1Opts.FaQem.ExperimentalUvEnabled = false;
                stage1Opts.FaQem.PreserveFacialBlendShapes = true;

                var relaxedOpts = stage1Opts;
                relaxedOpts.FaQem.AllowRelaxedFallback = true;

                var unsafeOpts = stage1Opts;
                unsafeOpts.AllowUnsafeGeometry = true;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 40,
                };

                MeshSimplifier.Simplify(source, target, stage1Opts, null, stage1Out);
                MeshSimplifier.Simplify(source, target, relaxedOpts, null, relaxedOut);
                MeshSimplifier.Simplify(source, target, unsafeOpts, null, unsafeOut);

                Assert.That(stage1Out.GetTriangleCount(), Is.GreaterThan(40),
                    "Stage 1 blendshape guard should stop above target 40 on the animated crease mesh.");
                Assert.That(relaxedOut.GetTriangleCount(), Is.LessThan(stage1Out.GetTriangleCount()),
                    "AllowRelaxedFallback must allow Stage 2 to reduce below the Stage 1 blendshape floor.");
                Assert.That(unsafeOut.GetTriangleCount(), Is.LessThanOrEqualTo(42),
                    "AllowUnsafeGeometry must bypass the blendshape guard completely.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(stage1Out);
                Object.DestroyImmediate(relaxedOut);
                Object.DestroyImmediate(unsafeOut);
            }
        }

        [Test]
        public async Task ReplayAsyncAndCountProfileMatchDirectSimplifyWithBlendShapeProtection()
        {
            var source = BuildGridWithAnimatedCrease();
            var directOut = new Mesh();
            var asyncOut = new Mesh();
            var replayOut = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.MaxSurfaceDeviation = 0.001f;
                options.FaQem.ExperimentalUvEnabled = false;
                options.FaQem.PreserveFacialBlendShapes = true;

                var targetValue = 180;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = targetValue,
                };

                MeshSimplifier.Simplify(source, target, options, null, directOut);
                await MeshSimplifier.SimplifyAsync(source, target, options, null, asyncOut);
                var profile = MeshSimplifier.MeasureFaQemCounts(source, 0, options);
                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(source, options);
                await replay.WriteAsync(targetValue, replayOut);

                var directCount = directOut.GetTriangleCount();
                Assert.AreEqual(directCount, asyncOut.GetTriangleCount(), "SimplifyAsync must match direct Simplify.");
                Assert.AreEqual(directCount, replayOut.GetTriangleCount(), "PrepareFaQemReplayAsync must match direct Simplify.");
                Assert.IsTrue(profile.TryGetOutput(targetValue, out var profiledCount));
                Assert.AreEqual(directCount, profiledCount, "MeasureFaQemCounts must match direct Simplify.");
                Assert.AreEqual(directOut.vertexCount, replayOut.vertexCount);

                // Verify FaQemReplayCache.Key strips heavy BlendShapeDeformationData buffers.
                var fullDeformation = BlendShapeDeformationData.FromMesh(source);
                Assert.IsNotNull(fullDeformation);
                var fullInputs = FaQemInputs.FromBlendShapeDeformation(fullDeformation);
                var stripped = fullInputs.WithoutBlendShapeDeformationForCacheKey();
                Assert.IsNull(stripped, "Single-field BlendShapeDeformation FaQemInputs should normalize to null when stripped for cache storage.");

                var fp = MeshContentFingerprint.Compute(source);
                var keyWith = new FaQemReplayCache.Key(fp, in options, null, null, fullInputs, 0UL);
                var keyWithout = new FaQemReplayCache.Key(fp, in options, null, null, null, 0UL);
                Assert.AreNotEqual(keyWith, keyWithout, "Cache keys must distinguish guarded vs unguarded deformation envelopes.");
                Assert.That(keyWith.EstimatedBytes, Is.LessThan(fullDeformation!.EstimatedBytes),
                    "Replay cache key must not retain the full CSR delta buffer.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(directOut);
                Object.DestroyImmediate(asyncOut);
                Object.DestroyImmediate(replayOut);
            }
        }

        [Test]
        public void NonReadableMeshWorksWithBlendShapeDeformationProtection()
        {
            var source = BuildGridWithAnimatedCrease(cols: 8, rows: 6);
            var dest = new Mesh();
            try
            {
                source.UploadMeshData(markNoLongerReadable: true);
                Assert.IsFalse(source.isReadable);

                var deformation = BlendShapeDeformationData.FromMesh(source, useMeshUtility: true);
                Assert.IsNotNull(deformation);
                Assert.IsFalse(deformation!.IsEmpty);

                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.MaxSurfaceDeviation = 0.001f;
                options.FaQem.PreserveFacialBlendShapes = true;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 40,
                };

                MeshSimplifier.SimplifyWithReportInternal(source, target, options, null, dest, null, useMeshUtility: true);
                Assert.That(dest.GetTriangleCount(), Is.GreaterThan(0));
                Assert.That(dest.GetTriangleCount(), Is.LessThanOrEqualTo(source.GetTriangleCount()));
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(dest);
            }
        }

        [Test]
        public void GuardShapeDeltasResolveDynamicallyForActiveRestBlendShapesAndKeepFullPrecision()
        {
            var source = BuildGridWithAnimatedCrease(cols: 6, rows: 6);
            try
            {
                // Add a small displacement on vertex 0 that survives Unity's internal 1e-5 blendshape
                // cutoff while remaining below BlendShapeDeformationData's sparse CSR noise filter
                // (meshDiagonal ~0.32 -> deltaNoise ~1.6e-5), verifying guard rows keep full precision.
                var rawDeltas = new Vector3[source.vertexCount];
                source.GetBlendShapeFrameVertices(0, 0, rawDeltas, null, null);
                var tinyDelta = new Vector3(0f, 1.2e-5f, 0f);
                rawDeltas[0] = tinyDelta;
                var patched = Object.Instantiate(source);
                patched.ClearBlendShapes();
                patched.AddBlendShapeFrame("EyelidClose", 100f, rawDeltas, null, null);
                try
                {
                    var verifyDeltas = new Vector3[patched.vertexCount];
                    patched.GetBlendShapeFrameVertices(0, 0, verifyDeltas, null, null);
                    Assert.AreEqual(tinyDelta.y, verifyDeltas[0].y, 1e-7f, "Unity Mesh must store 1.2e-5f blendshape delta.");

                    var def = BlendShapeDeformationData.FromMesh(patched);
                    Assert.IsNotNull(def);
                    Assert.AreEqual(1, def!.GuardShapeCount);
                    Assert.AreEqual(0, def.GuardShapeIndices[0]);
                    Assert.AreEqual(def.VertexOffsets[0], def.VertexOffsets[1],
                        "Sparse CSR table should filter sub-noise vertex 0 delta.");
                    Assert.AreEqual(tinyDelta.y, def.GuardShapeDeltas[0].y, 1e-7f,
                        "Guard rows must preserve unfiltered full-precision source deltas.");

                    // 1. Active at 50%: FillEffectiveGuardDeltas yields (100% - 50%) = +0.5 * rawDelta,
                    // even when applied dynamically via FaQemInputs.WithActiveBlendShapes on an existing snapshot.
                    var halfActive = new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 50f) });
                    using var effHalf = new NativeList<float3>(Allocator.Temp);
                    def.FillEffectiveGuardDeltas(patched, halfActive, effHalf);
                    Assert.AreEqual(patched.vertexCount, effHalf.Length);
                    for (var v = 0; v < patched.vertexCount; v++)
                    {
                        var expected = rawDeltas[v] * 0.5f;
                        Assert.AreEqual(expected.x, effHalf[v].x, 1e-5f);
                        Assert.AreEqual(expected.y, effHalf[v].y, 1e-5f);
                        Assert.AreEqual(expected.z, effHalf[v].z, 1e-5f);
                    }

                    // 2. Active at 100%: displayed pose already tests 100%, so effective guard delta tests 0% (-rawDelta).
                    var fullActive = new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 100f) });
                    using var effFull = new NativeList<float3>(Allocator.Temp);
                    def.FillEffectiveGuardDeltas(patched, fullActive, effFull);
                    for (var v = 0; v < patched.vertexCount; v++)
                    {
                        var expected = -rawDeltas[v];
                        Assert.AreEqual(expected.x, effFull[v].x, 1e-5f);
                        Assert.AreEqual(expected.y, effFull[v].y, 1e-5f);
                        Assert.AreEqual(expected.z, effFull[v].z, 1e-5f);
                    }

                    // 3. FaQemReplayCache.Key differs when attaching ActiveBlendShapes to the same deformation snapshot.
                    var opts = MeshSimplifierOptions.Default;
                    opts.FaQem.PreserveFacialBlendShapes = true;
                    var fp = MeshContentFingerprint.Compute(patched);
                    var inputsHalf = FaQemInputs.FromBlendShapeDeformation(def)!.WithActiveBlendShapes(halfActive);
                    var inputsFull = FaQemInputs.FromBlendShapeDeformation(def)!.WithActiveBlendShapes(fullActive);
                    var keyHalf = new FaQemReplayCache.Key(fp, in opts, null, null, inputsHalf,
                        ActiveBlendShapeWeights.ComputeReplayBlendShapeDeltaHash(patched, in opts, halfActive));
                    var keyFull = new FaQemReplayCache.Key(fp, in opts, null, null, inputsFull,
                        ActiveBlendShapeWeights.ComputeReplayBlendShapeDeltaHash(patched, in opts, fullActive));
                    Assert.AreNotEqual(keyHalf, keyFull);

                    // 4. WithoutProtections clears PreserveFacialBlendShapes.
                    Assert.IsFalse(opts.WithoutProtections().FaQem.PreserveFacialBlendShapes);
                }
                finally
                {
                    Object.DestroyImmediate(patched);
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void ReplayKeyDistinguishesMirroredYGuardShapesAndExactDeduplicationPromotesCorrectPriority()
        {
            var mesh = BuildGridWithAnimatedCrease(cols: 4, rows: 4);
            try
            {
                mesh.ClearBlendShapes();
                var vCount = mesh.vertexCount;

                // Two shapes with identical support at 2 vertices and opposite Y signs (bit-63 sign flip test).
                var posY = new Vector3[vCount];
                var negY = new Vector3[vCount];
                posY[6] = new Vector3(0f, 0.02f, 0f);
                posY[12] = new Vector3(0f, 0.02f, 0f);
                negY[6] = new Vector3(0f, -0.02f, 0f);
                negY[12] = new Vector3(0f, -0.02f, 0f);

                // Shape 2 is an exact duplicate of Shape 1 (negY), sharing the same vertex support as Shape 0 (posY).
                mesh.AddBlendShapeFrame("MirroredPos", 100f, posY, null, null);
                mesh.AddBlendShapeFrame("MirroredNeg", 100f, negY, null, null);
                mesh.AddBlendShapeFrame("MirroredNegDup", 100f, negY, null, null);

                // Restrict to 2 shapes and swap priority between MirroredPos (0) and MirroredNeg (1).
                var defPos = BlendShapeDeformationData.FromMesh(mesh, guardedShapeIndices: new[] { 0, 1 }, priorityGuardShapeIndices: new[] { 0 });
                var defNeg = BlendShapeDeformationData.FromMesh(mesh, guardedShapeIndices: new[] { 0, 1 }, priorityGuardShapeIndices: new[] { 1 });
                Assert.IsNotNull(defPos);
                Assert.IsNotNull(defNeg);
                Assert.AreEqual(0, defPos!.GuardShapeIndices[0]);
                Assert.AreEqual(1, defNeg!.GuardShapeIndices[0]);
                Assert.AreNotEqual(defPos.CacheKey, defNeg.CacheKey,
                    "Swapping priority between mirrored-Y guard shapes must never collide in BlendShapeDeformationKey.");

                // Priority on Shape 2 (exact duplicate of Shape 1) must promote Shape 1 (with Shape 2's channel id),
                // NOT Shape 0 even though Shape 0 shares the exact same non-zero vertex support.
                var defDupPriority = BlendShapeDeformationData.FromMesh(mesh, priorityGuardShapeIndices: new[] { 2 });
                Assert.IsNotNull(defDupPriority);
                Assert.AreEqual(2, defDupPriority!.ShapeCount, "Exact duplicate frame should deduplicate in CSR.");
                Assert.AreEqual(2, defDupPriority.GuardShapeIndices[0],
                    "Priority duplicate must promote the exact matching frame and adopt its ShapeIndex.");
                Assert.AreEqual(-0.02f, defDupPriority.GuardShapeDeltas[6].y, 1e-5f,
                    "Promoted priority guard must contain the matching negY delta, not unrelated posY.");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ExtremeRestShrunkOverlayQuantizesConservativelyToZeroCap()
        {
            // 100x expansion on a 0.0005 base surface deviation requires 5e-6 (< 1e-5 QuantizationStep),
            // which must quantize conservatively down to StrictZeroBucket (0f), not round up to 1e-5.
            var mesh = new Mesh();
            try
            {
                // Reference quad gives meshDiagonal ~1.0 while tiny overlay quad has edge length 0.0005 -> expands to 0.05 (100x).
                var verts = new[]
                {
                    new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f),
                    new Vector3(0.5f, 0.5f, 0f), new Vector3(0.5005f, 0.5f, 0f), new Vector3(0.5f, 0.5005f, 0f),
                };
                mesh.vertices = verts;
                mesh.triangles = new[] { 0, 1, 2, 3, 4, 5 };
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();

                var deltas = new Vector3[6];
                deltas[4] = new Vector3(0.0495f, 0f, 0f);
                deltas[5] = new Vector3(0f, 0.0495f, 0f);
                mesh.AddBlendShapeFrame("Overlay100x", 100f, deltas, null, null);

                var def = BlendShapeDeformationData.FromMesh(mesh);
                Assert.IsNotNull(def);
                var limits = def!.BuildExpansionDeviationLimits(0.0005f);
                Assert.IsNotNull(limits);
                Assert.AreEqual(0f, limits![3], "100x expanded rest-shrunk vertex must quantize conservatively to 0f rather than rounding up to 1e-5.");
                Assert.AreEqual(0f, limits[4]);
                Assert.AreEqual(0f, limits[5]);
                Assert.IsTrue(float.IsPositiveInfinity(limits[0]), "Static reference vertices must remain unconstrained.");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
