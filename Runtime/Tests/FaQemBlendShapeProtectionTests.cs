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

        [Test]
        public async Task GeometryFingerprintAndActiveBlendShapeHashDoNotCancelOnBit63SignFlips()
        {
            FaQemReplayCache.Clear();
            // Position-only meshes so vertex stream is tightly packed float3 (12 bytes/vertex):
            // 64-bit word 0 = (v0.x, v0.y) [bit 63 = sign(v0.y)], word 1 = (v0.z, v1.x) [bit 63 = sign(v1.x)].
            var posMeshA = new Mesh();
            var posMeshB = new Mesh();
            var meshA = BuildGridWithAnimatedCrease(cols: 4, rows: 4);
            var outA = new Mesh();
            var outB = new Mesh();
            try
            {
                var baseVerts = new[]
                {
                    new Vector3(0.25f, 0.50f, 0.125f),
                    new Vector3(0.75f, 0.25f, 0.50f),
                    new Vector3(0.125f, 0.75f, 0.25f),
                };
                var flippedVerts = new[]
                {
                    new Vector3(0.25f, -0.50f, 0.125f),
                    new Vector3(-0.75f, 0.25f, 0.50f),
                    new Vector3(0.125f, 0.75f, 0.25f),
                };
                posMeshA.vertices = baseVerts;
                posMeshA.triangles = new[] { 0, 1, 2 };
                posMeshB.vertices = flippedVerts;
                posMeshB.triangles = new[] { 0, 1, 2 };

                var fpA = MeshContentFingerprint.Compute(posMeshA);
                var fpB = MeshContentFingerprint.Compute(posMeshB);
                Assert.AreNotEqual(fpA, fpB,
                    "MeshContentFingerprint must not cancel when bit 63 is flipped across two 64-bit words.");

                // Mirrored-Y active excluded customization shape alongside unchanged guarded facial shape 0.
                var vCount = meshA.vertexCount;
                var customPos = new Vector3[vCount];
                var customNeg = new Vector3[vCount];
                customPos[6] = new Vector3(0f, 0.015f, 0f);
                customPos[12] = new Vector3(0f, 0.015f, 0f);
                customNeg[6] = new Vector3(0f, -0.015f, 0f);
                customNeg[12] = new Vector3(0f, -0.015f, 0f);

                meshA.AddBlendShapeFrame("CustomShape", 100f, customPos, null, null);
                var active = new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(1, 100f) });
                var facialOnly = BlendShapeDeformationData.FromMesh(meshA, guardedShapeIndices: new[] { 0 });
                Assert.IsNotNull(facialOnly);

                var hashPos = ActiveBlendShapeWeights.ComputeDeltaContentHash(meshA, active);

                var options = MeshSimplifierOptions.Default;
                options.FaQem.PreserveFacialBlendShapes = true;
                options.FaQem.ExperimentalUvEnabled = false;
                var inputs = new FaQemInputs(activeBlendShapes: active, blendShapeDeformation: facialOnly);

                var replayPos = await MeshSimplifier.PrepareFaQemReplayAsync(meshA, options, null, null, default, false, inputs);
                await replayPos.WriteAsync(20, outA);
                Assert.AreEqual(1, FaQemReplayCache.EntryCount);

                // Replace shape 1 with mirrored-Y deltas while keeping shape 0 (guarded facial envelope) untouched.
                var faceDeltas = new Vector3[vCount];
                meshA.GetBlendShapeFrameVertices(0, 0, faceDeltas, null, null);
                meshA.ClearBlendShapes();
                meshA.AddBlendShapeFrame("FaceSmile", 100f, faceDeltas, null, null);
                meshA.AddBlendShapeFrame("CustomShape", 100f, customNeg, null, null);

                var hashNeg = ActiveBlendShapeWeights.ComputeDeltaContentHash(meshA, active);
                Assert.AreNotEqual(hashPos, hashNeg,
                    "ActiveBlendShapeWeights.ComputeDeltaContentHash must not cancel when Y delta sign bits are negated on two vertices.");

                var replayNeg = await MeshSimplifier.PrepareFaQemReplayAsync(meshA, options, null, null, default, false, inputs);
                await replayNeg.WriteAsync(20, outB);
                Assert.AreEqual(2, FaQemReplayCache.EntryCount,
                    "Mutating an active excluded customization shape with mirrored-Y deltas must invalidate FaQemReplayCache.");
            }
            finally
            {
                FaQemReplayCache.Clear();
                Object.DestroyImmediate(posMeshA);
                Object.DestroyImmediate(posMeshB);
                Object.DestroyImmediate(meshA);
                Object.DestroyImmediate(outA);
                Object.DestroyImmediate(outB);
            }
        }

        [Test]
        public void QuantizedEqualAndSubNoiseFramesStillPreserveRestShrunkOverlayExpansion()
        {
            // Reference triangle (0,0,0), (0.8,0,0), (0,0.6,0) gives exact unit bounds diagonal = 1.0.
            // Case 1: Frame 0 rigidly translates all 3 overlay vertices by 0.01 (1x expansion);
            //         Frame 1 has deltas 0.00996 / 0.01004 / 0.01000 (all quantize to 100 at 1e-4)
            //         and expands edge 3-4 (len 1e-5) by 9x -> expected quantized cap 5e-5 (0.00005).
            var meshQuant = new Mesh();
            // Case 2: Single frame with sub-noise delta 4e-5 (< 5e-5 mesh-wide noise) expanding a 2e-6 edge by 21x.
            var meshSubNoise = new Mesh();
            // Case 3: Short edge (2e-7) expanding to 2.02e-5 (101x) -> must quantize to 0f (not 2e-5 from restLenFloor).
            var meshUltraShort = new Mesh();
            try
            {
                meshQuant.vertices = new[]
                {
                    new Vector3(0f, 0f, 0f), new Vector3(0.8f, 0f, 0f), new Vector3(0f, 0.6f, 0f),
                    new Vector3(0.4f, 0.3f, 0f), new Vector3(0.40001f, 0.3f, 0f), new Vector3(0.4f, 0.30001f, 0f),
                };
                meshQuant.triangles = new[] { 0, 1, 2, 3, 4, 5 };
                meshQuant.RecalculateNormals();
                meshQuant.RecalculateBounds();

                var frame0 = new Vector3[6];
                frame0[3] = new Vector3(0.01000f, 0f, 0f);
                frame0[4] = new Vector3(0.01000f, 0f, 0f);
                frame0[5] = new Vector3(0.01000f, 0f, 0f);
                meshQuant.AddBlendShapeFrame("Translate1x", 100f, frame0, null, null);

                var defTranslateOnly = BlendShapeDeformationData.FromMesh(meshQuant);
                Assert.IsNotNull(defTranslateOnly);
                Assert.IsNull(defTranslateOnly!.BuildExpansionDeviationLimits(0.0005f),
                    "Pure rigid translation frame alone must not create expansion caps.");

                var frame1 = new Vector3[6];
                frame1[3] = new Vector3(0.00996f, 0f, 0f);
                frame1[4] = new Vector3(0.01004f, 0f, 0f);
                frame1[5] = new Vector3(0.01000f, 0f, 0f);
                meshQuant.AddBlendShapeFrame("Expand9x", 100f, frame1, null, null);

                var defQuant = BlendShapeDeformationData.FromMesh(meshQuant);
                Assert.IsNotNull(defQuant);
                Assert.AreEqual(2, defQuant!.ShapeCount,
                    "Frames with different full-precision deltas must not be collapsed by quantized deduplication.");
                var limitsQuant = defQuant.BuildExpansionDeviationLimits(0.0005f);
                Assert.IsNotNull(limitsQuant);
                Assert.AreEqual(0.00005f, limitsQuant![3], 1e-7f,
                    "9x rest-shrunk expansion on frame 1 must tighten vertex 3's quantized cap to 0.00005.");
                Assert.AreEqual(0.00005f, limitsQuant[4], 1e-7f,
                    "9x rest-shrunk expansion on frame 1 must tighten vertex 4's quantized cap to 0.00005.");

                // Sub-noise difference on vertex 1 must prevent deduplicating two distinct guard frames.
                var frameSubDiff = (Vector3[])frame0.Clone();
                frameSubDiff[1] = new Vector3(0.00004f, 0f, 0f);
                meshQuant.AddBlendShapeFrame("TranslatePlusSubNoise", 100f, frameSubDiff, null, null);
                var defWithSubDiff = BlendShapeDeformationData.FromMesh(meshQuant);
                Assert.IsNotNull(defWithSubDiff);
                Assert.AreEqual(3, defWithSubDiff!.ShapeCount,
                    "Frames differing on sub-noise full-precision deltas must not be deduplicated into one guard frame.");

                meshSubNoise.vertices = new[]
                {
                    new Vector3(0f, 0f, 0f), new Vector3(0.8f, 0f, 0f), new Vector3(0f, 0.6f, 0f),
                    new Vector3(0.4f, 0.3f, 0f), new Vector3(0.400002f, 0.3f, 0f), new Vector3(0.4f, 0.300002f, 0f),
                };
                meshSubNoise.triangles = new[] { 0, 1, 2, 3, 4, 5 };
                meshSubNoise.RecalculateNormals();
                meshSubNoise.RecalculateBounds();

                var subNoise = new Vector3[6];
                subNoise[4] = new Vector3(0.00004f, 0f, 0f);
                meshSubNoise.AddBlendShapeFrame("SubNoiseExpand21x", 100f, subNoise, null, null);

                var defSub = BlendShapeDeformationData.FromMesh(meshSubNoise);
                Assert.IsNotNull(defSub, "Sub-noise rest-shrunk 21x expansion must still produce an expansion deformation payload.");
                Assert.IsFalse(defSub!.IsEmpty);
                var limitsSub = defSub.BuildExpansionDeviationLimits(0.0005f);
                Assert.IsNotNull(limitsSub);
                Assert.AreEqual(0.00002f, limitsSub![3], 1e-7f,
                    "21x expansion on a 2e-6 rest edge must tighten vertex 3's quantized cap to 0.00002.");
                Assert.AreEqual(0.00002f, limitsSub[4], 1e-7f,
                    "21x expansion on a 2e-6 rest edge must tighten vertex 4's quantized cap to 0.00002.");

                meshUltraShort.vertices = new[]
                {
                    new Vector3(0f, 0f, 0f), new Vector3(0.8f, 0f, 0f), new Vector3(0f, 0.6f, 0f),
                    new Vector3(0.4f, 0.3f, 0f), new Vector3(0.4f + 2e-7f, 0.3f, 0f), new Vector3(0.4f, 0.3f + 2e-7f, 0f),
                };
                meshUltraShort.triangles = new[] { 0, 1, 2, 3, 4, 5 };
                meshUltraShort.RecalculateNormals();
                meshUltraShort.RecalculateBounds();

                var ultraDelta = new Vector3[6];
                ultraDelta[4] = new Vector3(0.00002f, 0f, 0f);
                meshUltraShort.AddBlendShapeFrame("UltraShortExpand101x", 100f, ultraDelta, null, null);

                var defUltra = BlendShapeDeformationData.FromMesh(meshUltraShort);
                Assert.IsNotNull(defUltra);
                var limitsUltra = defUltra!.BuildExpansionDeviationLimits(0.0005f);
                Assert.IsNotNull(limitsUltra);
                Assert.AreEqual(0f, limitsUltra![3],
                    "101x expansion on a 2e-7 rest edge must quantize conservatively to 0f rather than dividing by restLenFloor.");
                Assert.AreEqual(0f, limitsUltra[4]);
            }
            finally
            {
                Object.DestroyImmediate(meshQuant);
                Object.DestroyImmediate(meshSubNoise);
                Object.DestroyImmediate(meshUltraShort);
            }
        }

        [Test]
        public void LowLevelScheduleSimplifyRejectsPreserveFacialBlendShapesWithoutResolvedInputs()
        {
            var source = BuildGridWithAnimatedCrease(cols: 4, rows: 4);
            var blendShapes = BlendShapeData.GetMeshBlendShapes(source, Allocator.TempJob);
            var simplifier = new MeshSimplifier(Allocator.TempJob);
            using var meshDataArray = Mesh.AcquireReadOnlyMeshData(source);
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.FaQem.PreserveFacialBlendShapes = true;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 16,
                };

                var load = simplifier.ScheduleLoadMeshData(meshDataArray[0], options);
                load.Complete();

                Assert.Throws<NotSupportedException>(() =>
                    simplifier.ScheduleSimplify(meshDataArray[0], blendShapes, target, default));
            }
            finally
            {
                simplifier.Dispose();
                for (var i = 0; i < blendShapes.Length; i++) blendShapes[i].Dispose();
                blendShapes.Dispose();
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void RelaxedStage2aRetainsDeformedSurfaceFlipGuardInKeyShapes()
        {
            var source = BuildDeformedFlipHazardMesh();
            var stage1Out = new Mesh();
            var relaxedOut = new Mesh();
            try
            {
                Assert.AreEqual(0, CountDeformedInversions(source, 0));

                var stage1Opts = MeshSimplifierOptions.Default;
                stage1Opts.PreserveBorderEdges = true;
                stage1Opts.FaQem.MaxSurfaceDeviation = 0.0005f;
                stage1Opts.FaQem.ExperimentalUvEnabled = false;
                stage1Opts.FaQem.PreserveFacialBlendShapes = true;

                // Tight delta limit so Stage 1 stops early, forcing Stage 2a to run below the Stage 1 floor.
                var deformation = BlendShapeDeformationData.FromMesh(
                    source,
                    normalizedMaxDeltaDeviation: 0.001f,
                    penaltyStrength: 1.0f);
                Assert.IsNotNull(deformation);
                Assert.That(deformation!.GuardShapeCount, Is.GreaterThanOrEqualTo(1));

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 80,
                };

                var inputs = FaQemInputs.FromBlendShapeDeformation(deformation);
                MeshSimplifier.Simplify(source, target, stage1Opts, null, stage1Out, null, inputs);

                var relaxedOpts = stage1Opts;
                relaxedOpts.FaQem.AllowRelaxedFallback = true;
                MeshSimplifier.Simplify(source, target, relaxedOpts, null, relaxedOut, null, inputs);

                Assert.That(relaxedOut.GetTriangleCount(), Is.LessThan(stage1Out.GetTriangleCount()),
                    "Stage 2a should reduce below the tight Stage 1 delta-deviation floor.");
                Assert.AreEqual(0, CountDeformedInversions(relaxedOut, 0),
                    "Stage 2a relaxed fallback must still prevent deformed-surface triangle flips in guarded facial shapes.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(stage1Out);
                Object.DestroyImmediate(relaxedOut);
            }
        }
    }
}
