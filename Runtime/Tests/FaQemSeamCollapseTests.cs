#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Tests
{
    public sealed class FaQemSeamCollapseTests
    {
        [Test]
        public void SplitCylinderSeamShouldCollapseWithoutCracksWhilePreservingTrueOpenRims()
        {
            var source = CreateSplitSeamCylinder(radialSegments: 24, heightSegments: 16);
            var lockedOut = new Mesh();
            var weldedOut = new Mesh();
            try
            {
                var lockedOptions = MeshSimplifierOptions.Default;
                lockedOptions.PreserveBorderEdges = true;
                lockedOptions.FaQem.PreserveAttributeSeams = true;
                lockedOptions.FaQem.AllowWeldedSeamCollapse = false;
                lockedOptions.FaQem.MaxSurfaceDeviation = 0.006f;

                var weldedOptions = lockedOptions;
                weldedOptions.FaQem.AllowWeldedSeamCollapse = true;

                // Option identity & hash must distinguish AllowWeldedSeamCollapse.
                Assert.That(weldedOptions, Is.Not.EqualTo(lockedOptions));
                Assert.That(weldedOptions.FaQem.GetHashCode(), Is.Not.EqualTo(lockedOptions.FaQem.GetHashCode()));

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 160,
                };

                MeshSimplifier.Simplify(source, target, lockedOptions, lockedOut);
                MeshSimplifier.Simplify(source, target, weldedOptions, weldedOut);

                var lockedSeamVerts = CountSeamVerticesOnPlane(lockedOut);
                var weldedSeamVerts = CountSeamVerticesOnPlane(weldedOut);
                Assert.That(weldedSeamVerts, Is.LessThan(lockedSeamVerts),
                    $"Welded seam collapse should reduce interior seam vertices ({weldedSeamVerts} vs locked {lockedSeamVerts}).");

                // Every surviving seam vertex on x > 0, |z| < 1e-4 must still have an exact coincident partner (zero seam cracks!).
                AssertNoSeamCracks(weldedOut);

                // True physical open rims (top y=+0.5 and bottom y=-0.5) must stay completely intact.
                var srcRimCount = CountRimVertices(source);
                var outRimCount = CountRimVertices(weldedOut);
                Assert.That(outRimCount, Is.EqualTo(srcRimCount),
                    "True physical open cylinder rims must stay preserved when PreserveBorderEdges is enabled.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(lockedOut);
                Object.DestroyImmediate(weldedOut);
            }
        }

        [Test]
        public void MirroredTiledUvSeamShouldCollapseWithoutCrossIslandUvBleed()
        {
            var source = CreateMirroredUvPatch(halfCols: 10, rows: 14);
            var lockedOut = new Mesh();
            var weldedOut = new Mesh();
            try
            {
                var lockedOptions = MeshSimplifierOptions.Default;
                lockedOptions.PreserveBorderEdges = true;
                lockedOptions.FaQem.PreserveAttributeSeams = true;
                lockedOptions.FaQem.AllowWeldedSeamCollapse = false;
                lockedOptions.FaQem.MaxSurfaceDeviation = 0.008f;

                var weldedOptions = lockedOptions;
                weldedOptions.FaQem.AllowWeldedSeamCollapse = true;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 70,
                };

                MeshSimplifier.Simplify(source, target, lockedOptions, lockedOut);
                MeshSimplifier.Simplify(source, target, weldedOptions, weldedOut);

                var lockedSeamVerts = lockedOut.vertices.Count(v => Mathf.Abs(v.x) < 1e-4f && Mathf.Abs(v.y) < 0.49f);
                var weldedSeamVerts = weldedOut.vertices.Count(v => Mathf.Abs(v.x) < 1e-4f && Mathf.Abs(v.y) < 0.49f);
                Assert.That(weldedSeamVerts, Is.LessThan(lockedSeamVerts),
                    $"Welded mirrored seam should reduce seam vertices ({weldedSeamVerts} vs locked {lockedSeamVerts}).");

                // Verify zero UV tile bleed: every triangle must lie strictly within tile [0, 1] OR tile [1, 2].
                var uvs = weldedOut.uv;
                var tris = weldedOut.triangles;
                for (var i = 0; i < tris.Length; i += 3)
                {
                    var u0 = uvs[tris[i]].x;
                    var u1 = uvs[tris[i + 1]].x;
                    var u2 = uvs[tris[i + 2]].x;
                    var allLeft = u0 <= 1.0001f && u1 <= 1.0001f && u2 <= 1.0001f;
                    var allRight = u0 >= 0.9999f && u1 >= 0.9999f && u2 >= 0.9999f;
                    Assert.That(allLeft || allRight, Is.True,
                        $"Triangle {i / 3} bled UVs across mirrored islands: ({u0}, {u1}, {u2})");
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(lockedOut);
                Object.DestroyImmediate(weldedOut);
            }
        }

        [Test]
        public void ThreeIslandUvCornerShouldCollapseCleanlyWithoutCracks()
        {
            var source = CreateThreeIslandCornerGrid();
            var output = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.01f;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 36,
                };

                MeshSimplifier.Simplify(source, target, options, output);
                Assert.That(output.triangles.Length / 3, Is.LessThan(source.triangles.Length / 3));

                // All surviving coincident vertices at the central T-junction (0,0,0) must remain coincident.
                var verts = output.vertices;
                var centerVerts = verts.Where(v => v.magnitude < 1e-4f).ToArray();
                Assert.That(centerVerts.Length, Is.EqualTo(3), "3-island corner junction must keep all 3 island vertices coincident.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void TouchingDisconnectedSheetsMustNotWeldTogether()
        {
            var source = CreateTouchingDisconnectedSheets();
            var output = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = false;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.01f;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 8,
                };

                MeshSimplifier.Simplify(source, target, options, output);

                // Count vertices touching the overlap contact line (x == 0) — both coplanar overlapping sheets
                // have same-direction boundary edges, so they must NOT be welded into seam groups and must stay locked.
                var contactVerts = output.vertices.Count(v => Mathf.Abs(v.x) < 1e-4f);
                var sourceContactVerts = source.vertices.Count(v => Mathf.Abs(v.x) < 1e-4f);
                Assert.That(contactVerts, Is.EqualTo(sourceContactVerts),
                    "Touching disconnected same-facing sheets must remain locked and never weld together.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void SeamAdjacentToProtectedAreasMustKeepProtectedVerticesCompletelyUntouched()
        {
            var source = CreateSplitSeamCylinder(radialSegments: 20, heightSegments: 12);
            var output = new Mesh();
            try
            {
                var srcVerts = source.vertices;
                var srcUvs = source.uv;
                var protectedFlags = new bool[srcVerts.Length];
                var protectedCoords = new List<(Vector3 pos, Vector2 uv)>();
                for (var i = 0; i < srcVerts.Length; i++)
                {
                    // Protect the upper half of the seam and adjacent ring
                    if (srcVerts[i].y >= 0.15f && srcVerts[i].x > 0.15f)
                    {
                        protectedFlags[i] = true;
                        protectedCoords.Add((srcVerts[i], srcUvs[i]));
                    }
                }

                var selection = new ProtectedVertexSelection(protectedFlags);
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.008f;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 120,
                };

                var history = MeshSimplifier.SimplifyWithHistory(source, target, options, null, output, selection);
                var outVerts = output.vertices;
                var outUvs = output.uv;
                for (var srcIdx = 0; srcIdx < protectedFlags.Length; srcIdx++)
                {
                    if (!protectedFlags[srcIdx]) continue;
                    var outIdx = Array.IndexOf(history.OutputVertexToSourceVertex, srcIdx);
                    Assert.That(outIdx, Is.GreaterThanOrEqualTo(0), $"Protected vertex {srcIdx} was discarded.");
                    Assert.That(Vector3.Distance(outVerts[outIdx], srcVerts[srcIdx]), Is.LessThan(1e-6f));
                    Assert.That(Vector2.Distance(outUvs[outIdx], srcUvs[srcIdx]), Is.LessThan(1e-6f));
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public async Task WeldedSeamCollapseShouldMatchSyncAsyncBatchAndReplayAtomicallyAtIntermediateTargets()
        {
            var source = CreateSplitSeamCylinder(radialSegments: 20, heightSegments: 12);
            var sync = new Mesh();
            var asyncMesh = new Mesh();
            var batch = new Mesh();
            var replayOut = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.008f;

                // Pick an odd intermediate target count so replay tests atomic PairedWithNext completion!
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 211,
                };

                MeshSimplifier.Simplify(source, target, options, sync);
                await MeshSimplifier.SimplifyAsync(source, target, options, asyncMesh);
                MeshSimplifier.SimplifyBatch(new[] { (source, target, options, batch) });

                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(source, options);
                await replay.WriteAsync(211, replayOut);

                Assert.That(asyncMesh.triangles, Is.EqualTo(sync.triangles));
                Assert.That(asyncMesh.vertices, Is.EqualTo(sync.vertices));
                Assert.That(batch.triangles, Is.EqualTo(sync.triangles));
                Assert.That(batch.vertices, Is.EqualTo(sync.vertices));
                Assert.That(replayOut.triangles, Is.EqualTo(sync.triangles));
                Assert.That(replayOut.vertices, Is.EqualTo(sync.vertices));
                AssertNoSeamCracks(replayOut);
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(sync);
                Object.DestroyImmediate(asyncMesh);
                Object.DestroyImmediate(batch);
                Object.DestroyImmediate(replayOut);
            }
        }

        private static int CountSeamVerticesOnPlane(Mesh mesh)
        {
            return mesh.vertices.Count(v => v.x > 0.1f && Mathf.Abs(v.z) < 1e-4f && Mathf.Abs(v.y) < 0.49f);
        }

        private static int CountRimVertices(Mesh mesh)
        {
            return mesh.vertices.Count(v => Mathf.Abs(Mathf.Abs(v.y) - 0.5f) < 1e-4f);
        }

        private static void AssertNoSeamCracks(Mesh mesh)
        {
            var verts = mesh.vertices;
            var seamIndices = new List<int>();
            for (var i = 0; i < verts.Length; i++)
            {
                if (verts[i].x > 0.1f && Mathf.Abs(verts[i].z) < 1e-4f)
                {
                    seamIndices.Add(i);
                }
            }

            foreach (var i in seamIndices)
            {
                var p = verts[i];
                var hasPartner = seamIndices.Any(j => j != i && Vector3.Distance(verts[j], p) < 1e-5f);
                Assert.That(hasPartner, Is.True, $"Seam crack detected: vertex {i} at {p} has no coincident partner.");
            }
        }

        private static Mesh CreateSplitSeamCylinder(int radialSegments, int heightSegments)
        {
            var cols = radialSegments + 1;
            var rows = heightSegments + 1;
            var verts = new Vector3[cols * rows];
            var uvs = new Vector2[verts.Length];
            var tris = new int[radialSegments * heightSegments * 6];
            for (var r = 0; r < rows; r++)
            {
                var v = (float)r / heightSegments;
                var y = v - 0.5f;
                var radius = 0.25f + 0.025f * Mathf.Sin(v * Mathf.PI * 2f);
                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / radialSegments;
                    var angle = c == radialSegments ? 0f : u * Mathf.PI * 2f;
                    var idx = r * cols + c;
                    verts[idx] = new Vector3(Mathf.Cos(angle) * radius, y, Mathf.Sin(angle) * radius);
                    uvs[idx] = new Vector2(u, v);
                }
            }

            var t = 0;
            for (var r = 0; r < heightSegments; r++)
            for (var c = 0; c < radialSegments; c++)
            {
                var a = r * cols + c;
                var b = a + 1;
                var d = a + cols;
                var e = d + 1;
                tris[t++] = a; tris[t++] = d; tris[t++] = b;
                tris[t++] = b; tris[t++] = d; tris[t++] = e;
            }

            var mesh = new Mesh { name = "SplitSeamCylinder", vertices = verts, uv = uvs, triangles = tris };
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateMirroredUvPatch(int halfCols, int rows)
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            void BuildHalf(bool right)
            {
                var baseV = verts.Count;
                for (var r = 0; r <= rows; r++)
                {
                    var v = (float)r / rows;
                    var y = v - 0.5f;
                    for (var c = 0; c <= halfCols; c++)
                    {
                        var lx = (float)c / halfCols;
                        var x = right ? lx * 0.5f : (lx - 1f) * 0.5f;
                        var z = 0.04f * Mathf.Sin(x * Mathf.PI * 2f) * Mathf.Cos(y * Mathf.PI);
                        verts.Add(new Vector3(x, y, z));
                        uvs.Add(new Vector2(right ? 1f + (1f - lx) : lx, v));
                    }
                }

                var stride = halfCols + 1;
                for (var r = 0; r < rows; r++)
                for (var c = 0; c < halfCols; c++)
                {
                    var a = baseV + r * stride + c;
                    var b = a + 1;
                    var d = a + stride;
                    var e = d + 1;
                    tris.Add(a); tris.Add(b); tris.Add(e);
                    tris.Add(a); tris.Add(e); tris.Add(d);
                }
            }

            BuildHalf(false);
            BuildHalf(true);
            var mesh = new Mesh { name = "MirroredPatch", vertices = verts.ToArray(), uv = uvs.ToArray(), triangles = tris.ToArray() };
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateThreeIslandCornerGrid()
        {
            // Three rectangular UV islands meeting at (0,0,0): top half (y >= 0), bottom-left (x <= 0, y <= 0), bottom-right (x >= 0, y <= 0).
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            void AddPatch(float x0, float x1, float y0, float y1, int nx, int ny, Vector2 uvOffset)
            {
                var baseV = verts.Count;
                for (var r = 0; r <= ny; r++)
                for (var c = 0; c <= nx; c++)
                {
                    var tx = (float)c / nx;
                    var ty = (float)r / ny;
                    var x = Mathf.Lerp(x0, x1, tx);
                    var y = Mathf.Lerp(y0, y1, ty);
                    verts.Add(new Vector3(x, y, 0f));
                    uvs.Add(uvOffset + new Vector2(tx * 0.4f, ty * 0.4f));
                }

                var stride = nx + 1;
                for (var r = 0; r < ny; r++)
                for (var c = 0; c < nx; c++)
                {
                    var a = baseV + r * stride + c;
                    var b = a + 1;
                    var d = a + stride;
                    var e = d + 1;
                    tris.Add(a); tris.Add(b); tris.Add(e);
                    tris.Add(a); tris.Add(e); tris.Add(d);
                }
            }

            AddPatch(-1f, 1f, 0f, 1f, 8, 4, new Vector2(0f, 0.55f));
            AddPatch(-1f, 0f, -1f, 0f, 4, 4, new Vector2(0f, 0f));
            AddPatch(0f, 1f, -1f, 0f, 4, 4, new Vector2(0.55f, 0f));

            var mesh = new Mesh { name = "ThreeIslandCorner", vertices = verts.ToArray(), uv = uvs.ToArray(), triangles = tris.ToArray() };
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateTouchingDisconnectedSheets()
        {
            // Two separate overlapping coplanar sheets lying on the SAME side (x in [0, 1]), facing +Z,
            // sharing coincident vertices along x == 0 with SAME half-edge direction (NOT opposite-direction seam twins!).
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            void AddSheet(float zOffset, Vector2 uvOffset)
            {
                const int n = 4;
                var baseV = verts.Count;
                for (var r = 0; r <= n; r++)
                for (var c = 0; c <= n; c++)
                {
                    var tx = (float)c / n;
                    var ty = (float)r / n;
                    // Touching along x == 0 (z == 0), separating slightly for x > 0
                    var z = tx * zOffset;
                    verts.Add(new Vector3(tx, ty, z));
                    uvs.Add(uvOffset + new Vector2(tx * 0.4f, ty * 0.4f));
                }

                var stride = n + 1;
                for (var r = 0; r < n; r++)
                for (var c = 0; c < n; c++)
                {
                    var a = baseV + r * stride + c;
                    var b = a + 1;
                    var d = a + stride;
                    var e = d + 1;
                    tris.Add(a); tris.Add(b); tris.Add(e);
                    tris.Add(a); tris.Add(e); tris.Add(d);
                }
            }

            AddSheet(0f, Vector2.zero);
            AddSheet(0.05f, new Vector2(0.5f, 0f));

            var mesh = new Mesh { name = "TouchingDisconnectedSheets", vertices = verts.ToArray(), uv = uvs.ToArray(), triangles = tris.ToArray() };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
