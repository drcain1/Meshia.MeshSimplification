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

        [Test]
        public void SolidifiedClothHem90DegreeFoldMustNotCollapseAcrossRimOrInvertVertexNormals()
        {
            var source = CreateSolidifiedCuffCylinder(radialSegments: 24, lengthSegments: 6, outerRadius: 0.04f, innerRadius: 0.039f, length: 0.12f);
            var output = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.ExtremeAvatar;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.004f;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 80,
                };

                MeshSimplifier.Simplify(source, target, options, output);

                var outVerts = output.vertices;
                var outNorms = output.normals;
                var outTris = output.triangles;
                var invertedNormals = 0;
                for (var ti = 0; ti < outTris.Length; ti += 3)
                {
                    int a = outTris[ti], b = outTris[ti + 1], c = outTris[ti + 2];
                    var fn = Vector3.Cross(outVerts[b] - outVerts[a], outVerts[c] - outVerts[a]);
                    if (fn.sqrMagnitude <= 1e-24f) continue;
                    fn.Normalize();
                    var minDot = Mathf.Min(Vector3.Dot(fn, outNorms[a]), Mathf.Min(Vector3.Dot(fn, outNorms[b]), Vector3.Dot(fn, outNorms[c])));
                    if (minDot < -0.1f) invertedNormals++;
                }

                Assert.That(invertedNormals, Is.EqualTo(0),
                    "Collapsing with AllowWeldedSeamCollapse must never squash a 90-degree solidified cloth rim or produce inverted vertex normals.");

                // Outer lip seam ring at x == 0.12 must keep all its vertices intact (90-degree fold stays protected).
                var srcLipVerts = source.vertices.Count(v => Mathf.Abs(v.x - 0.12f) < 1e-4f && new Vector2(v.y, v.z).magnitude > 0.0395f);
                var outLipVerts = outVerts.Count(v => Mathf.Abs(v.x - 0.12f) < 1e-4f && new Vector2(v.y, v.z).magnitude > 0.0395f);
                Assert.That(outLipVerts, Is.EqualTo(srcLipVerts),
                    "90-degree solidified cuff rim seam vertices must stay locked and never collapse across the fold.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void PartialCoincidentClusterWithThirdBackfaceSheetMustStayLockedWithZeroCracks()
        {
            var source = CreateThreeSheetCoincidentHem(cols: 12, rows: 4);
            var output = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.ExtremeAvatar;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.006f;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 40,
                };

                var history = MeshSimplifier.SimplifyWithHistory(source, target, options, null, output);
                var srcVerts = source.vertices;
                var outVerts = output.vertices;
                var srcToOut = new int[srcVerts.Length];
                for (var i = 0; i < srcToOut.Length; i++) srcToOut[i] = -1;
                for (var oi = 0; oi < history.OutputVertexToSourceVertex.Length; oi++)
                    srcToOut[history.OutputVertexToSourceVertex[oi]] = oi;

                var cracks = 0;
                for (var i = 0; i < srcVerts.Length; i++)
                {
                    for (var j = i + 1; j < srcVerts.Length; j++)
                    {
                        if ((srcVerts[i] - srcVerts[j]).sqrMagnitude > 1e-10f) continue;
                        var aliveI = srcToOut[i] >= 0;
                        var aliveJ = srcToOut[j] >= 0;
                        if (aliveI != aliveJ || (aliveI && aliveJ && Vector3.Distance(outVerts[srcToOut[i]], outVerts[srcToOut[j]]) > 1e-4f))
                        {
                            cracks++;
                        }
                    }
                }

                Assert.That(cracks, Is.EqualTo(0),
                    "Partial coincident clusters (e.g. front+rim+backface 3-way hem) must stay locked and never open physical seam cracks.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void SubMeshMaterialBoundarySeamMustRemainLockedAndIntact()
        {
            var source = CreateTwoSubMeshSmoothGrid(halfCols: 6, rows: 10);
            var output = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.ExtremeAvatar;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.01f;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 40,
                };

                MeshSimplifier.Simplify(source, target, options, output);

                var srcBorderCount = source.vertices.Count(v => Mathf.Abs(v.x) < 1e-4f);
                var outBorderCount = output.vertices.Count(v => Mathf.Abs(v.x) < 1e-4f);
                Assert.That(outBorderCount, Is.EqualTo(srcBorderCount),
                    "Smooth seams that straddle distinct submesh/material boundaries must stay locked.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void UvSeamCornerMustStayPinnedAndNeverFlipUvOrientation()
        {
            var source = CreateEmbeddedRectangularUvPatchGrid();
            var output = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.ExtremeAvatar;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.01f;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 40,
                };

                var history = MeshSimplifier.SimplifyWithHistory(source, target, options, null, output);
                var outVerts = output.vertices;

                // All 4 sharp 90-degree corners of the embedded medallion UV island at (±0.3, ±0.3, 0) must stay pinned.
                var corners = new[]
                {
                    new Vector3(-0.3f, -0.3f, 0f),
                    new Vector3(0.3f, -0.3f, 0f),
                    new Vector3(0.3f, 0.3f, 0f),
                    new Vector3(-0.3f, 0.3f, 0f),
                };
                foreach (var corner in corners)
                {
                    var matching = outVerts.Count(v => Vector3.Distance(v, corner) < 1e-4f);
                    Assert.That(matching, Is.EqualTo(2),
                        $"Both UV island copies at 90-degree medallion corner {corner} must stay pinned and coincident.");
                }

                // Zero surviving triangles may flip UV orientation relative to source.
                var srcTris = source.triangles;
                var srcUvs = source.uv;
                var outTris = output.triangles;
                var outUvs = output.uv;
                var uvFlips = 0;
                for (var oti = 0; oti < outTris.Length / 3; oti++)
                {
                    var sti = history.OutputTriangleToSourceTriangle[oti];
                    if (sti < 0 || sti * 3 + 2 >= srcTris.Length) continue;
                    Vector2 su0 = srcUvs[srcTris[sti * 3]], su1 = srcUvs[srcTris[sti * 3 + 1]], su2 = srcUvs[srcTris[sti * 3 + 2]];
                    var sArea = (su1.x - su0.x) * (double)(su2.y - su0.y) - (su1.y - su0.y) * (double)(su2.x - su0.x);
                    Vector2 ou0 = outUvs[outTris[oti * 3]], ou1 = outUvs[outTris[oti * 3 + 1]], ou2 = outUvs[outTris[oti * 3 + 2]];
                    var oArea = (ou1.x - ou0.x) * (double)(ou2.y - ou0.y) - (ou1.y - ou0.y) * (double)(ou2.x - ou0.x);
                    if (sArea * oArea < -1e-14d) uvFlips++;
                }

                Assert.That(uvFlips, Is.EqualTo(0), "Welded seam collapse must never flip triangle UV winding.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        private static Mesh CreateSolidifiedCuffCylinder(int radialSegments, int lengthSegments, float outerRadius, float innerRadius, float length)
        {
            // Mirrors Blender Solidify on a cloth sleeve cuff:
            // 1. Outer white cylinder facing radially outward (UV island [0.1..0.4, 0.1..0.4])
            // 2. 90-degree 1mm end-cap rim strip + inner lining facing radially inward (UV island [0.6..0.9, 0.1..0.4]),
            //    meeting the outer cylinder along a coincident UV seam at x == length with smooth-shaded vertex normals.
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var norms = new List<Vector3>();
            var tris = new List<int>();

            var outerBase = verts.Count;
            for (var r = 0; r <= lengthSegments; r++)
            {
                var x = (float)r / lengthSegments * length;
                for (var c = 0; c <= radialSegments; c++)
                {
                    var u = (float)c / radialSegments;
                    var ang = c == radialSegments ? 0f : u * Mathf.PI * 2f;
                    var dir = new Vector3(0f, Mathf.Cos(ang), Mathf.Sin(ang));
                    verts.Add(new Vector3(x, dir.y * outerRadius, dir.z * outerRadius));
                    uvs.Add(new Vector2(0.1f + u * 0.3f, 0.1f + (float)r / lengthSegments * 0.3f));
                    norms.Add(r == lengthSegments ? (dir + Vector3.right).normalized : dir);
                }
            }
            var stride = radialSegments + 1;
            for (var r = 0; r < lengthSegments; r++)
            for (var c = 0; c < radialSegments; c++)
            {
                var a = outerBase + r * stride + c;
                var b = a + 1;
                var d = a + stride;
                var e = d + 1;
                tris.Add(a); tris.Add(b); tris.Add(d);
                tris.Add(b); tris.Add(e); tris.Add(d);
            }

            // Rim + inner wall (coincident with outer lip at r == 0, turning 90 deg inward at r == 1, then running back along -X)
            var innerBase = verts.Count;
            var innerRings = lengthSegments + 2; // ring 0 = outer lip (x=length, R=outer), ring 1 = inner lip (x=length, R=inner), rings 2.. = inner wall
            for (var r = 0; r < innerRings; r++)
            {
                var rad = r == 0 ? outerRadius : innerRadius;
                var x = r <= 1 ? length : length * (1f - (float)(r - 1) / lengthSegments);
                for (var c = 0; c <= radialSegments; c++)
                {
                    var u = (float)c / radialSegments;
                    var ang = c == radialSegments ? 0f : u * Mathf.PI * 2f;
                    var dir = new Vector3(0f, Mathf.Cos(ang), Mathf.Sin(ang));
                    verts.Add(new Vector3(x, dir.y * rad, dir.z * rad));
                    uvs.Add(new Vector2(0.6f + u * 0.3f, 0.1f + (float)r / (innerRings - 1) * 0.3f));
                    // Outer lip carries outward-tilted smooth normal; inner wall carries inward normal (matching Blender Solidify!).
                    norms.Add(r == 0 ? (dir + Vector3.right).normalized : (r == 1 ? (-dir + Vector3.right).normalized : -dir));
                }
            }
            for (var r = 0; r < innerRings - 1; r++)
            for (var c = 0; c < radialSegments; c++)
            {
                var a = innerBase + r * stride + c;
                var b = a + 1;
                var d = a + stride;
                var e = d + 1;
                tris.Add(a); tris.Add(b); tris.Add(d);
                tris.Add(b); tris.Add(e); tris.Add(d);
            }

            var mesh = new Mesh { name = "SolidifiedCuff", vertices = verts.ToArray(), normals = norms.ToArray(), uv = uvs.ToArray(), triangles = tris.ToArray() };
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateThreeSheetCoincidentHem(int cols, int rows)
        {
            // Mirrors Me_Skirt's 3-way coincident hem:
            // Sheet 1 (submesh 0, front face +Z) & Sheet 2 (submesh 0, smooth continuation +Z) meet along y == 0 with opposing boundary half-edges,
            // AND Sheet 3 (submesh 1, backface -Z) ALSO shares the exact same 3D vertices along y == 0!
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var sub0 = new List<int>();
            var sub1 = new List<int>();

            void AddSheet(float y0, float y1, bool flipWinding, Vector2 uvOff, List<int> targetTris)
            {
                var baseV = verts.Count;
                for (var r = 0; r <= rows; r++)
                {
                    var ty = (float)r / rows;
                    var y = Mathf.Lerp(y0, y1, ty);
                    for (var c = 0; c <= cols; c++)
                    {
                        var tx = (float)c / cols;
                        var x = (tx - 0.5f) * 0.6f;
                        var z = 0.04f * Mathf.Cos(x * Mathf.PI);
                        verts.Add(new Vector3(x, y, z));
                        uvs.Add(uvOff + new Vector2(tx * 0.4f, ty * 0.4f));
                    }
                }
                var stride = cols + 1;
                for (var r = 0; r < rows; r++)
                for (var c = 0; c < cols; c++)
                {
                    var a = baseV + r * stride + c;
                    var b = a + 1;
                    var d = a + stride;
                    var e = d + 1;
                    if (!flipWinding)
                    {
                        targetTris.Add(a); targetTris.Add(b); targetTris.Add(e);
                        targetTris.Add(a); targetTris.Add(e); targetTris.Add(d);
                    }
                    else
                    {
                        targetTris.Add(a); targetTris.Add(e); targetTris.Add(b);
                        targetTris.Add(a); targetTris.Add(d); targetTris.Add(e);
                    }
                }
            }

            AddSheet(0f, 0.3f, false, new Vector2(0.05f, 0.55f), sub0);
            AddSheet(-0.3f, 0f, false, new Vector2(0.55f, 0.55f), sub0);
            AddSheet(0f, 0.3f, true, new Vector2(0.05f, 0.05f), sub1);

            var mesh = new Mesh { name = "ThreeSheetHem", vertices = verts.ToArray(), uv = uvs.ToArray(), subMeshCount = 2 };
            mesh.SetTriangles(sub0, 0);
            mesh.SetTriangles(sub1, 1);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateTwoSubMeshSmoothGrid(int halfCols, int rows)
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var sub0 = new List<int>();
            var sub1 = new List<int>();

            void AddHalf(bool right, List<int> targetTris, Vector2 uvOff)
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
                        var z = 0.03f * Mathf.Cos(y * Mathf.PI);
                        verts.Add(new Vector3(x, y, z));
                        uvs.Add(uvOff + new Vector2(lx * 0.4f, v * 0.8f));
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
                    targetTris.Add(a); targetTris.Add(b); targetTris.Add(e);
                    targetTris.Add(a); targetTris.Add(e); targetTris.Add(d);
                }
            }

            AddHalf(false, sub0, new Vector2(0.05f, 0.1f));
            AddHalf(true, sub1, new Vector2(0.55f, 0.1f));

            var mesh = new Mesh { name = "TwoSubMeshSmoothGrid", vertices = verts.ToArray(), uv = uvs.ToArray(), subMeshCount = 2 };
            mesh.SetTriangles(sub0, 0);
            mesh.SetTriangles(sub1, 1);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateEmbeddedRectangularUvPatchGrid()
        {
            // Flat 10x10 grid on [-0.5, 0.5]^2 where the inner 6x6 cells ([-0.3, 0.3]^2) use UV island B [0.55..0.95]
            // and the surrounding frame uses UV island A [0.05..0.45], creating a closed rectangular UV seam with 4 sharp 90 deg corners.
            const int n = 10;
            const int iMin = 2;
            const int iMax = 8;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            var outerMap = new Dictionary<(int, int), int>();
            var innerMap = new Dictionary<(int, int), int>();

            int GetVert(bool inner, int gx, int gy)
            {
                var map = inner ? innerMap : outerMap;
                if (map.TryGetValue((gx, gy), out var idx)) return idx;
                var tx = (float)gx / n;
                var ty = (float)gy / n;
                idx = verts.Count;
                verts.Add(new Vector3(tx - 0.5f, ty - 0.5f, 0f));
                uvs.Add(inner
                    ? new Vector2(0.55f + (float)(gx - iMin) / (iMax - iMin) * 0.4f, 0.55f + (float)(gy - iMin) / (iMax - iMin) * 0.4f)
                    : new Vector2(0.05f + tx * 0.4f, 0.05f + ty * 0.4f));
                map[(gx, gy)] = idx;
                return idx;
            }

            for (var gy = 0; gy < n; gy++)
            for (var gx = 0; gx < n; gx++)
            {
                var inner = gx >= iMin && gx < iMax && gy >= iMin && gy < iMax;
                var a = GetVert(inner, gx, gy);
                var b = GetVert(inner, gx + 1, gy);
                var d = GetVert(inner, gx, gy + 1);
                var e = GetVert(inner, gx + 1, gy + 1);
                tris.Add(a); tris.Add(b); tris.Add(e);
                tris.Add(a); tris.Add(e); tris.Add(d);
            }

            var mesh = new Mesh { name = "EmbeddedUvPatchGrid", vertices = verts.ToArray(), uv = uvs.ToArray(), triangles = tris.ToArray() };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
