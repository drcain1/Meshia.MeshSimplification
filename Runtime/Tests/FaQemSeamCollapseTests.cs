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
            source.RecalculateTangents();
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
                options.FaQem.ExperimentalJointUv = false;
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
                Assert.That(asyncMesh.uv, Is.EqualTo(sync.uv));
                Assert.That(asyncMesh.normals, Is.EqualTo(sync.normals));
                Assert.That(asyncMesh.tangents, Is.EqualTo(sync.tangents));
                Assert.That(batch.triangles, Is.EqualTo(sync.triangles));
                Assert.That(batch.vertices, Is.EqualTo(sync.vertices));
                Assert.That(batch.uv, Is.EqualTo(sync.uv));
                Assert.That(batch.normals, Is.EqualTo(sync.normals));
                Assert.That(batch.tangents, Is.EqualTo(sync.tangents));
                Assert.That(replayOut.triangles, Is.EqualTo(sync.triangles));
                Assert.That(replayOut.vertices, Is.EqualTo(sync.vertices));
                Assert.That(replayOut.uv, Is.EqualTo(sync.uv));
                Assert.That(replayOut.normals, Is.EqualTo(sync.normals));
                Assert.That(replayOut.tangents, Is.EqualTo(sync.tangents));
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

        [Test]
        public void WeldedSeamCollapseShouldMatchBetweenBurstEnabledAndDisabled()
        {
            var source = CreateSplitSeamCylinder(radialSegments: 16, heightSegments: 10);
            var burstMesh = new Mesh();
            var managedMesh = new Mesh();
            var originalBurst = Unity.Burst.BurstCompiler.Options.EnableBurstCompilation;
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.008f;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 160,
                };

                Unity.Burst.BurstCompiler.Options.EnableBurstCompilation = true;
                MeshSimplifier.Simplify(source, target, options, burstMesh);

                Unity.Burst.BurstCompiler.Options.EnableBurstCompilation = false;
                MeshSimplifier.Simplify(source, target, options, managedMesh);

                Assert.That(managedMesh.triangles, Is.EqualTo(burstMesh.triangles));
                Assert.That(managedMesh.vertices, Is.EqualTo(burstMesh.vertices));
                Assert.That(managedMesh.uv, Is.EqualTo(burstMesh.uv));
                Assert.That(managedMesh.normals.Length, Is.EqualTo(burstMesh.normals.Length));
                for (var i = 0; i < managedMesh.normals.Length; i++)
                {
                    Assert.That(Vector3.Distance(managedMesh.normals[i], burstMesh.normals[i]), Is.LessThanOrEqualTo(1e-6f),
                        $"Normal at vertex {i} diverged beyond float32 SIMD tolerance between Burst and Managed.");
                }
            }
            finally
            {
                Unity.Burst.BurstCompiler.Options.EnableBurstCompilation = originalBurst;
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(burstMesh);
                Object.DestroyImmediate(managedMesh);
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
                Assert.That(output.triangles.Length, Is.LessThan(source.triangles.Length),
                    "Non-rim cylinder interior must still simplify so the test does not pass vacuously via over-locking.");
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
                var hemSourceVertices = 0;
                var hemSurvivingVertices = 0;
                for (var i = 0; i < srcVerts.Length; i++)
                {
                    if (Mathf.Abs(srcVerts[i].y) < 1e-4f)
                    {
                        hemSourceVertices++;
                        if (srcToOut[i] >= 0) hemSurvivingVertices++;
                    }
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
                Assert.That(hemSurvivingVertices, Is.EqualTo(hemSourceVertices),
                    "Every coincident copy along the 3-way partial cluster hem must remain locked and alive (not discarded together).");
                Assert.That(output.triangles.Length, Is.LessThan(source.triangles.Length),
                    "Interior triangles away from the 3-way hem must still simplify.");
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
            // Interleave vertex indices across submesh 0 and submesh 1 so firstVertex..vertexCount overlaps 100%.
            var source = CreateTwoSubMeshSmoothGrid(halfCols: 6, rows: 10, interleaveVertexIndices: true);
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
                    "Smooth seams that straddle distinct submesh/material boundaries must stay locked even with interleaved vertex indices.");
                Assert.That(output.triangles.Length, Is.LessThan(source.triangles.Length),
                    "Interior faces on each submesh must still simplify.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void SubMeshMaterialBoundaryBeyondSubMesh31MustRemainLockedAndIntact()
        {
            var source = CreateHighIndexSubMeshSmoothGrid(leadingDummySubMeshes: 32, halfCols: 5, rows: 8);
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
                    Value = 60,
                };

                MeshSimplifier.Simplify(source, target, options, output);

                var srcBorderCount = source.vertices.Count(v => v.y > -1f && Mathf.Abs(v.x) < 1e-4f);
                var outBorderCount = output.vertices.Count(v => v.y > -1f && Mathf.Abs(v.x) < 1e-4f);
                Assert.That(outBorderCount, Is.EqualTo(srcBorderCount),
                    "Material boundary between submeshes 32 and 33 (beyond 32-bit vertex mask) must stay locked.");
                Assert.That(output.triangles.Length, Is.LessThan(source.triangles.Length),
                    "Interior triangles on submeshes 32 and 33 must still simplify.");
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

                // Zero surviving triangles may flip UV orientation or collapse non-degenerate UVs to zero area.
                var srcTris = source.triangles;
                var srcUvs = source.uv;
                var outTris = output.triangles;
                var outUvs = output.uv;
                var uvFlipsOrCollapses = 0;
                for (var oti = 0; oti < outTris.Length / 3; oti++)
                {
                    var sti = history.OutputTriangleToSourceTriangle[oti];
                    if (sti < 0 || sti * 3 + 2 >= srcTris.Length) continue;
                    Vector2 su0 = srcUvs[srcTris[sti * 3]], su1 = srcUvs[srcTris[sti * 3 + 1]], su2 = srcUvs[srcTris[sti * 3 + 2]];
                    var sArea = (su1.x - su0.x) * (double)(su2.y - su0.y) - (su1.y - su0.y) * (double)(su2.x - su0.x);
                    Vector2 ou0 = outUvs[outTris[oti * 3]], ou1 = outUvs[outTris[oti * 3 + 1]], ou2 = outUvs[outTris[oti * 3 + 2]];
                    var oArea = (ou1.x - ou0.x) * (double)(ou2.y - ou0.y) - (ou1.y - ou0.y) * (double)(ou2.x - ou0.x);
                    if (sArea * oArea < 0d || (System.Math.Abs(sArea) > 1e-14d && System.Math.Abs(oArea) < System.Math.Abs(sArea) * 0.05d))
                        uvFlipsOrCollapses++;
                }

                Assert.That(uvFlipsOrCollapses, Is.EqualTo(0),
                    "Welded seam collapse must never flip triangle UV winding or collapse non-degenerate UV triangles.");

                // Eligible straight seam vertices between the 4 corners must actually collapse (proving no over-locking).
                bool IsOnMedallionEdge(Vector3 v) =>
                    (Mathf.Abs(Mathf.Abs(v.x) - 0.3f) < 1e-4f && Mathf.Abs(v.y) <= 0.3001f) ||
                    (Mathf.Abs(Mathf.Abs(v.y) - 0.3f) < 1e-4f && Mathf.Abs(v.x) <= 0.3001f);
                var srcSeamVerts = source.vertices.Count(IsOnMedallionEdge);
                var outSeamVerts = outVerts.Count(IsOnMedallionEdge);
                Assert.That(outSeamVerts, Is.LessThan(srcSeamVerts),
                    "Straight UV seam segments between corners should still collapse synchronously.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void UvOnlySeamCornerOnStraight3dSeamMustStayPinned()
        {
            // Flat 2D plane where the 3D seam lies on the straight line x == 0,
            // while the right-side UV island turns 90 degrees at y == 0 (pure UV corner, collinear in 3D).
            var source = CreateStraight3dSeamWith90DegreeUvCorner(rowsPerHalf: 6, colsPerSide: 4);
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
                    Value = 30,
                };

                MeshSimplifier.Simplify(source, target, options, output);

                var cornerMatches = output.vertices.Count(v => Vector3.Distance(v, Vector3.zero) < 1e-4f);
                Assert.That(cornerMatches, Is.EqualTo(2),
                    "Pure UV-space 90-degree corner on a straight 3D seam must stay pinned.");

                var srcSeamVerts = source.vertices.Count(v => Mathf.Abs(v.x) < 1e-4f);
                var outSeamVerts = output.vertices.Count(v => Mathf.Abs(v.x) < 1e-4f);
                Assert.That(outSeamVerts, Is.LessThan(srcSeamVerts),
                    "Straight seam segments away from the UV corner must still collapse.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public async Task SubMillimeterSeamCollapseMustPreserveSurvivorUvAndNormalExactly()
        {
            // Edge spacing = 0.2 mm (lengthSq = 4e-8 < 1.192e-7) so default ComputeLerpFactor would return 0.5f
            // unless endpoint-pinned seam merges preserve survivor attributes explicitly in both direct & replay paths.
            var source = CreateMicroScaleSplitSeamStrip(segments: 12, stepMeters: 0.0002f);
            var directOut = new Mesh();
            var replayOut = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.ExtremeAvatar;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.01f;

                // Push aggressively past interior budget so synchronized seam collapses along x == 0 are required.
                var targetCount = 24;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = targetCount,
                };

                var history = MeshSimplifier.SimplifyWithHistory(source, target, options, null, directOut);
                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(source, options);
                await replay.WriteAsync(targetCount, replayOut);

                var srcSeamVerts = source.vertices.Count(v => Mathf.Abs(v.x) < 1e-6f);
                var outSeamVerts = directOut.vertices.Count(v => Mathf.Abs(v.x) < 1e-6f);
                Assert.That(outSeamVerts, Is.LessThan(srcSeamVerts),
                    "Sub-millimeter smooth seam strip must perform synchronized seam collapses along x == 0.");
                Assert.That(replayOut.triangles, Is.EqualTo(directOut.triangles));
                Assert.That(replayOut.vertices, Is.EqualTo(directOut.vertices));
                Assert.That(replayOut.uv, Is.EqualTo(directOut.uv));
                Assert.That(replayOut.normals, Is.EqualTo(directOut.normals));

                // Every surviving seam vertex must match its exact original source survivor's UV and normal (no 0.5-blended attributes).
                var srcVerts = source.vertices;
                var srcUvs = source.uv;
                var srcNorms = source.normals;
                var outVerts = directOut.vertices;
                var outUvs = directOut.uv;
                var outNorms = directOut.normals;
                for (var oi = 0; oi < outVerts.Length; oi++)
                {
                    if (Mathf.Abs(outVerts[oi].x) > 1e-6f) continue;
                    var si = history.OutputVertexToSourceVertex[oi];
                    Assert.That(si, Is.GreaterThanOrEqualTo(0));
                    Assert.That(outVerts[oi], Is.EqualTo(srcVerts[si]),
                        $"Surviving seam vertex {oi} drifted from its exact source survivor {si}.");
                    Assert.That(outUvs[oi], Is.EqualTo(srcUvs[si]),
                        $"Surviving sub-millimeter seam vertex {oi} had interpolated UV instead of exact survivor {si} UV.");
                    Assert.That(outNorms[oi], Is.EqualTo(srcNorms[si]),
                        $"Surviving sub-millimeter seam vertex {oi} had interpolated normal instead of exact survivor {si} normal.");
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(directOut);
                Object.DestroyImmediate(replayOut);
            }
        }

        [Test]
        public void WeldedSeamCollapseWithNormalsAndTangentsWithoutUv0MustSucceedSafely()
        {
            var source = CreateSplitSeamCylinder(radialSegments: 16, heightSegments: 10);
            source.RecalculateTangents();
            // Strip UV0 while preserving normals and tangents so RebuildFaQemUvTangents must guard VertexTexCoord0Buffer.
            source.uv = null;
            var output = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.008f;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 160,
                };

                Assert.DoesNotThrow(() => MeshSimplifier.Simplify(source, target, options, output));
                Assert.That(CountSeamVerticesOnPlane(output), Is.LessThan(CountSeamVerticesOnPlane(source)),
                    "Normals+tangents mesh without UV0 must complete welded seam collapses safely.");
                Assert.That(output.tangents.Length, Is.EqualTo(output.vertexCount));
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void SubMillimeterSkinnedSeamCollapseMustMatchPreservedSurvivorPoseValidation()
        {
            // Sub-millimeter (0.2 mm) split-seam bent strip where Bone 0 stays straight (0 deg), Bone 1 bends
            // 110 deg around +X, and an active blendshape (100% weight) shifts Rows 3..5. Preserved-survivor
            // pose validation must evaluate exact surviving bone weights and active deltas (not a 0.5f lerp)
            // while allowing valid synchronized seam collapses and preventing any posed triangle inversion.
            const float step = 0.0002f;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var weights = new List<BoneWeight>();
            var tris = new List<int>();
            const int rows = 6; // y = 0 .. 1.0 mm

            void AddSide(bool right, float uvBaseX)
            {
                var baseV = verts.Count;
                for (var r = 0; r < rows; r++)
                {
                    var y = r * step;
                    BoneWeight bw;
                    if (r <= 2) bw = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                    else if (r == 3) bw = new BoneWeight { boneIndex0 = 0, weight0 = 0.5f, boneIndex1 = 1, weight1 = 0.5f };
                    else bw = new BoneWeight { boneIndex0 = 1, weight0 = 1f };
                    for (var c = 0; c <= 1; c++)
                    {
                        var x = (right ? c : c - 1) * step;
                        verts.Add(new Vector3(x, y, 0f));
                        uvs.Add(new Vector2(uvBaseX + c * 0.3f, 0.1f + (float)r / (rows - 1) * 0.8f));
                        weights.Add(bw);
                    }
                }
                for (var r = 0; r < rows - 1; r++)
                {
                    var a = baseV + r * 2;
                    var b = a + 1;
                    var d = a + 2;
                    var e = d + 1;
                    tris.Add(a); tris.Add(b); tris.Add(e);
                    tris.Add(a); tris.Add(e); tris.Add(d);
                }
            }

            AddSide(false, 0.05f);
            AddSide(true, 0.55f);

            var source = new Mesh
            {
                name = "SubMmSkinnedSeam",
                vertices = verts.ToArray(),
                uv = uvs.ToArray(),
                boneWeights = weights.ToArray(),
                bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity },
                triangles = tris.ToArray(),
            };
            source.RecalculateNormals();
            source.RecalculateBounds();

            var pivot = new Vector3(0f, step * 2.5f, 0f);
            var bend = Matrix4x4.Translate(pivot) * Matrix4x4.Rotate(Quaternion.Euler(110f, 0f, 0f)) * Matrix4x4.Translate(-pivot);
            var poseMatrices = new[]
            {
                Matrix4x4.identity,
                bend,
            };

            var deltaVerts = new Vector3[verts.Count];
            for (var i = 0; i < verts.Count; i++)
            {
                if (verts[i].y >= 3 * step - 1e-6f) deltaVerts[i] = new Vector3(0f, 0.00010f, 0f);
            }
            source.AddBlendShapeFrame("Shift", 100f, deltaVerts, null, null);

            var poseData = SampledPoseData.FromSinglePose(poseMatrices);
            // ActiveBlendShapeWeight uses Unity's 0..100 scale, matching frameWeight = 100f (coefficient = 1.0).
            var activeShapes = new ActiveBlendShapeWeights(new[] { new ActiveBlendShapeWeight(0, 100f) });
            var faQemInputs = FaQemInputs.Normalize(new FaQemInputs(activeShapes, null, poseData));

            var output = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.ExtremeAvatar;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0.05f;
                options.SkinningProtection.Enabled = false;
                options.SkinningProtection.PreserveJointTransitions = false;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 8,
                };

                MeshSimplifier.SimplifyWithReportInternal(source, target, options, null, output, null, false, faQemInputs);

                var srcSeamVerts = source.vertices.Count(v => Mathf.Abs(v.x) < 1e-6f);
                var outSeamVerts = output.vertices.Count(v => Mathf.Abs(v.x) < 1e-6f);
                Assert.That(outSeamVerts, Is.LessThan(srcSeamVerts),
                    "Sub-millimeter skinned strip must perform synchronized seam collapses so pose validation is exercised.");

                // Evaluate every surviving triangle in double precision under the ACTUAL surviving bone weights and
                // active blendshape deltas, verifying its posed face normal aligns with its skinned outward normal.
                var outVerts = output.vertices;
                var outWeights = output.boneWeights;
                var outTris = output.triangles;
                var outDelta = new Vector3[outVerts.Length];
                if (output.blendShapeCount > 0)
                    output.GetBlendShapeFrameVertices(0, 0, outDelta, null, null);

                Unity.Mathematics.double3 PoseVertex(int vi)
                {
                    var p = outVerts[vi] + outDelta[vi];
                    var bw = outWeights[vi];
                    var res = Unity.Mathematics.double3.zero;
                    if (bw.weight0 > 0f) res += (Unity.Mathematics.double3)(Unity.Mathematics.float3)poseMatrices[bw.boneIndex0].MultiplyPoint3x4(p) * bw.weight0;
                    if (bw.weight1 > 0f) res += (Unity.Mathematics.double3)(Unity.Mathematics.float3)poseMatrices[bw.boneIndex1].MultiplyPoint3x4(p) * bw.weight1;
                    if (bw.weight2 > 0f) res += (Unity.Mathematics.double3)(Unity.Mathematics.float3)poseMatrices[bw.boneIndex2].MultiplyPoint3x4(p) * bw.weight2;
                    if (bw.weight3 > 0f) res += (Unity.Mathematics.double3)(Unity.Mathematics.float3)poseMatrices[bw.boneIndex3].MultiplyPoint3x4(p) * bw.weight3;
                    return res;
                }

                Unity.Mathematics.double3 ExpectedOutwardNormal(int vi)
                {
                    var bw = outWeights[vi];
                    var res = Unity.Mathematics.double3.zero;
                    // Original unbent strip winding faces -Z (cross((+x,0,0), (+x,+y,0)) => +Z in Unity LH? Wait: (b-a)=(+x,0,0), (e-a)=(+x,+y,0), cross = +Z!).
                    var restN = new Vector3(0f, 0f, 1f);
                    if (bw.weight0 > 0f) res += (Unity.Mathematics.double3)(Unity.Mathematics.float3)poseMatrices[bw.boneIndex0].MultiplyVector(restN) * bw.weight0;
                    if (bw.weight1 > 0f) res += (Unity.Mathematics.double3)(Unity.Mathematics.float3)poseMatrices[bw.boneIndex1].MultiplyVector(restN) * bw.weight1;
                    if (bw.weight2 > 0f) res += (Unity.Mathematics.double3)(Unity.Mathematics.float3)poseMatrices[bw.boneIndex2].MultiplyVector(restN) * bw.weight2;
                    if (bw.weight3 > 0f) res += (Unity.Mathematics.double3)(Unity.Mathematics.float3)poseMatrices[bw.boneIndex3].MultiplyVector(restN) * bw.weight3;
                    return res;
                }

                for (var ti = 0; ti < outTris.Length; ti += 3)
                {
                    int i0 = outTris[ti], i1 = outTris[ti + 1], i2 = outTris[ti + 2];
                    var p0 = PoseVertex(i0);
                    var p1 = PoseVertex(i1);
                    var p2 = PoseVertex(i2);
                    var cross = Unity.Mathematics.math.cross(p1 - p0, p2 - p0);
                    var lenSq = Unity.Mathematics.math.lengthsq(cross);
                    Assert.That(lenSq, Is.GreaterThan(1e-24d),
                        $"Surviving triangle {ti / 3} collapsed to degenerate area in sampled pose.");
                    var posedNormal = cross / System.Math.Sqrt(lenSq);
                    var expectedDir = Unity.Mathematics.math.normalize(ExpectedOutwardNormal(i0) + ExpectedOutwardNormal(i1) + ExpectedOutwardNormal(i2));
                    Assert.That(Unity.Mathematics.math.dot(posedNormal, expectedDir), Is.GreaterThan(0.05d),
                        $"Surviving triangle {ti / 3} inverted in sampled pose under preserved survivor skinning/blendshape attributes.");
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void SingleConstrainedNeighborVertexMustStillProtectCentroidEnvelope()
        {
            // Folded doubly-curved dome with MaxSurfaceDeviation = 0 (global envelope off) and a single tight per-vertex
            // proximity limit on the center peak vertex; centroid envelope must keep every surviving triangle incident
            // to that constrained peak within the configured normalized tolerance of the original triangulated surface.
            var source = CreateFoldedRidgePatch(cols: 6, rows: 6, ridgeHeight: 0.08f);
            var constrainedOut = new Mesh();
            var unconstrainedOut = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.MaxSurfaceDeviation = 0f;

                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 8,
                };

                var verts = source.vertices;
                var srcTris = source.triangles;
                var centerIdx = -1;
                var bestDist = float.MaxValue;
                for (var i = 0; i < verts.Length; i++)
                {
                    var d = new Vector2(verts[i].x, verts[i].y).magnitude;
                    if (d < bestDist) { bestDist = d; centerIdx = i; }
                }
                var peakPos = verts[centerIdx];
                const float normalizedCap = 0.0002f;
                var limits = new float[verts.Length];
                for (var i = 0; i < limits.Length; i++) limits[i] = float.PositiveInfinity;
                limits[centerIdx] = normalizedCap;
                var inputs = FaQemInputs.Empty.WithPerVertexDeviationLimits(PerVertexDeviationLimits.FromNormalizedLimits(limits));

                MeshSimplifier.Simplify(source, target, options, unconstrainedOut);
                MeshSimplifier.SimplifyWithReportInternal(source, target, options, null, constrainedOut, null, false, inputs);

                Assert.That(constrainedOut.triangles.Length, Is.GreaterThan(unconstrainedOut.triangles.Length),
                    "Tightly constraining a single dome peak vertex must protect its incident faces' centroids.");

                // Measure each incident triangle centroid's exact distance to the original triangulated source surface
                // and enforce the actual configured normalized deviation limit (converted using source bounds diagonal).
                var outVerts = constrainedOut.vertices;
                var outTris = constrainedOut.triangles;
                var diag = (double)source.bounds.size.magnitude;
                var maxAllowedMeters = normalizedCap * diag * 1.05d + 1e-6d;
                var incidentChecked = 0;
                for (var ti = 0; ti < outTris.Length; ti += 3)
                {
                    var p0 = outVerts[outTris[ti]];
                    var p1 = outVerts[outTris[ti + 1]];
                    var p2 = outVerts[outTris[ti + 2]];
                    if (Vector3.Distance(p0, peakPos) > 1e-4f &&
                        Vector3.Distance(p1, peakPos) > 1e-4f &&
                        Vector3.Distance(p2, peakPos) > 1e-4f)
                        continue;
                    incidentChecked++;
                    var cen = ((Unity.Mathematics.double3)(Unity.Mathematics.float3)p0 +
                               (Unity.Mathematics.double3)(Unity.Mathematics.float3)p1 +
                               (Unity.Mathematics.double3)(Unity.Mathematics.float3)p2) / 3d;
                    var minDistSq = double.PositiveInfinity;
                    for (var sj = 0; sj < srcTris.Length; sj += 3)
                    {
                        var dSq = FaQemSurfaceEnvelope.PointTriangleDistanceSquared(
                            cen,
                            (Unity.Mathematics.double3)(Unity.Mathematics.float3)verts[srcTris[sj]],
                            (Unity.Mathematics.double3)(Unity.Mathematics.float3)verts[srcTris[sj + 1]],
                            (Unity.Mathematics.double3)(Unity.Mathematics.float3)verts[srcTris[sj + 2]]);
                        if (dSq < minDistSq) minDistSq = dSq;
                    }
                    var dist = System.Math.Sqrt(minDistSq);
                    Assert.That(dist, Is.LessThanOrEqualTo(maxAllowedMeters),
                        $"Incident triangle centroid deviated {dist:E3} m from source surface, exceeding configured cap {maxAllowedMeters:E3} m.");
                }
                Assert.That(incidentChecked, Is.GreaterThan(0), "Constrained peak vertex must remain present in surviving triangles.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(constrainedOut);
                Object.DestroyImmediate(unconstrainedOut);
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

        private static Mesh CreateTwoSubMeshSmoothGrid(int halfCols, int rows, bool interleaveVertexIndices = false)
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var sub0 = new List<int>();
            var sub1 = new List<int>();
            var stride = halfCols + 1;
            var leftGrid = new int[rows + 1, stride];
            var rightGrid = new int[rows + 1, stride];

            if (interleaveVertexIndices)
            {
                for (var r = 0; r <= rows; r++)
                {
                    var v = (float)r / rows;
                    var y = v - 0.5f;
                    var z = 0.03f * Mathf.Cos(y * Mathf.PI);
                    for (var c = 0; c <= halfCols; c++)
                    {
                        var lx = (float)c / halfCols;
                        leftGrid[r, c] = verts.Count;
                        verts.Add(new Vector3((lx - 1f) * 0.5f, y, z));
                        uvs.Add(new Vector2(0.05f + lx * 0.4f, 0.1f + v * 0.8f));

                        rightGrid[r, c] = verts.Count;
                        verts.Add(new Vector3(lx * 0.5f, y, z));
                        uvs.Add(new Vector2(0.55f + lx * 0.4f, 0.1f + v * 0.8f));
                    }
                }
            }
            else
            {
                void FillHalf(bool right, int[,] grid, Vector2 uvOff)
                {
                    for (var r = 0; r <= rows; r++)
                    {
                        var v = (float)r / rows;
                        var y = v - 0.5f;
                        var z = 0.03f * Mathf.Cos(y * Mathf.PI);
                        for (var c = 0; c <= halfCols; c++)
                        {
                            var lx = (float)c / halfCols;
                            grid[r, c] = verts.Count;
                            verts.Add(new Vector3(right ? lx * 0.5f : (lx - 1f) * 0.5f, y, z));
                            uvs.Add(uvOff + new Vector2(lx * 0.4f, v * 0.8f));
                        }
                    }
                }
                FillHalf(false, leftGrid, new Vector2(0.05f, 0.1f));
                FillHalf(true, rightGrid, new Vector2(0.55f, 0.1f));
            }

            void EmitGrid(int[,] grid, List<int> targetTris)
            {
                for (var r = 0; r < rows; r++)
                for (var c = 0; c < halfCols; c++)
                {
                    var a = grid[r, c];
                    var b = grid[r, c + 1];
                    var d = grid[r + 1, c];
                    var e = grid[r + 1, c + 1];
                    targetTris.Add(a); targetTris.Add(b); targetTris.Add(e);
                    targetTris.Add(a); targetTris.Add(e); targetTris.Add(d);
                }
            }

            EmitGrid(leftGrid, sub0);
            EmitGrid(rightGrid, sub1);

            var mesh = new Mesh { name = "TwoSubMeshSmoothGrid", vertices = verts.ToArray(), uv = uvs.ToArray(), subMeshCount = 2 };
            mesh.SetTriangles(sub0, 0);
            mesh.SetTriangles(sub1, 1);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateHighIndexSubMeshSmoothGrid(int leadingDummySubMeshes, int halfCols, int rows)
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var subMeshTris = new List<int[]>();

            for (var s = 0; s < leadingDummySubMeshes; s++)
            {
                var baseV = verts.Count;
                var ox = -10f - s * 0.2f;
                verts.Add(new Vector3(ox, -5f, 0f));
                verts.Add(new Vector3(ox + 0.05f, -5f, 0f));
                verts.Add(new Vector3(ox, -4.95f, 0f));
                uvs.Add(new Vector2(0.01f, 0.01f));
                uvs.Add(new Vector2(0.02f, 0.01f));
                uvs.Add(new Vector2(0.01f, 0.02f));
                subMeshTris.Add(new[] { baseV, baseV + 1, baseV + 2 });
            }

            var leftGrid = new int[rows + 1, halfCols + 1];
            var rightGrid = new int[rows + 1, halfCols + 1];
            for (var r = 0; r <= rows; r++)
            {
                var v = (float)r / rows;
                var y = v - 0.5f;
                var z = 0.03f * Mathf.Cos(y * Mathf.PI);
                for (var c = 0; c <= halfCols; c++)
                {
                    var lx = (float)c / halfCols;
                    leftGrid[r, c] = verts.Count;
                    verts.Add(new Vector3((lx - 1f) * 0.5f, y, z));
                    uvs.Add(new Vector2(0.05f + lx * 0.4f, 0.1f + v * 0.8f));

                    rightGrid[r, c] = verts.Count;
                    verts.Add(new Vector3(lx * 0.5f, y, z));
                    uvs.Add(new Vector2(0.55f + lx * 0.4f, 0.1f + v * 0.8f));
                }
            }

            List<int> EmitGrid(int[,] grid)
            {
                var list = new List<int>();
                for (var r = 0; r < rows; r++)
                for (var c = 0; c < halfCols; c++)
                {
                    var a = grid[r, c];
                    var b = grid[r, c + 1];
                    var d = grid[r + 1, c];
                    var e = grid[r + 1, c + 1];
                    list.Add(a); list.Add(b); list.Add(e);
                    list.Add(a); list.Add(e); list.Add(d);
                }
                return list;
            }

            subMeshTris.Add(EmitGrid(leftGrid).ToArray());
            subMeshTris.Add(EmitGrid(rightGrid).ToArray());

            var mesh = new Mesh
            {
                name = "HighIndexSubMeshSmoothGrid",
                vertices = verts.ToArray(),
                uv = uvs.ToArray(),
                subMeshCount = subMeshTris.Count,
            };
            for (var s = 0; s < subMeshTris.Count; s++) mesh.SetTriangles(subMeshTris[s], s);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateStraight3dSeamWith90DegreeUvCorner(int rowsPerHalf, int colsPerSide)
        {
            var rows = rowsPerHalf * 2;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            // Left half: flat rectangle x in [-0.4, 0], y in [-0.5, 0.5] with standard straight UV.
            var leftBase = verts.Count;
            for (var r = 0; r <= rows; r++)
            {
                var ty = (float)r / rows;
                var y = ty - 0.5f;
                for (var c = 0; c <= colsPerSide; c++)
                {
                    var tx = (float)c / colsPerSide;
                    verts.Add(new Vector3((tx - 1f) * 0.4f, y, 0f));
                    uvs.Add(new Vector2(0.05f + tx * 0.35f, 0.1f + ty * 0.8f));
                }
            }
            var stride = colsPerSide + 1;
            for (var r = 0; r < rows; r++)
            for (var c = 0; c < colsPerSide; c++)
            {
                var a = leftBase + r * stride + c;
                var b = a + 1;
                var d = a + stride;
                var e = d + 1;
                tris.Add(a); tris.Add(b); tris.Add(e);
                tris.Add(a); tris.Add(e); tris.Add(d);
            }

            // Right half: identical straight 3D seam along x == 0, but its UV seam bends 90 degrees at r == rowsPerHalf (y == 0).
            var rightBase = verts.Count;
            for (var r = 0; r <= rows; r++)
            {
                var y = (float)r / rows - 0.5f;
                for (var c = 0; c <= colsPerSide; c++)
                {
                    var tx = (float)c / colsPerSide;
                    verts.Add(new Vector3(tx * 0.4f, y, 0f));
                    Vector2 uv;
                    if (r <= rowsPerHalf)
                    {
                        var t = (float)r / rowsPerHalf; // 0..1 along +V
                        uv = new Vector2(0.55f + tx * 0.15f, 0.15f + t * 0.30f);
                    }
                    else
                    {
                        var t = (float)(r - rowsPerHalf) / rowsPerHalf; // 0..1 turns 90 deg along +U
                        uv = new Vector2(0.55f + t * 0.30f, 0.45f + tx * 0.15f);
                    }
                    uvs.Add(uv);
                }
            }
            for (var r = 0; r < rows; r++)
            for (var c = 0; c < colsPerSide; c++)
            {
                var a = rightBase + r * stride + c;
                var b = a + 1;
                var d = a + stride;
                var e = d + 1;
                tris.Add(a); tris.Add(b); tris.Add(e);
                tris.Add(a); tris.Add(e); tris.Add(d);
            }

            var mesh = new Mesh { name = "Straight3dSeamUvCorner", vertices = verts.ToArray(), uv = uvs.ToArray(), triangles = tris.ToArray() };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateMicroScaleSplitSeamStrip(int segments, float stepMeters)
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var norms = new List<Vector3>();
            var tris = new List<int>();
            const int colsPerSide = 3;
            var stride = colsPerSide + 1;

            void AddSide(bool right, float uvBaseX)
            {
                var baseV = verts.Count;
                for (var r = 0; r <= segments; r++)
                {
                    var y = r * stepMeters;
                    for (var c = 0; c <= colsPerSide; c++)
                    {
                        var x = (right ? c : c - colsPerSide) * stepMeters;
                        verts.Add(new Vector3(x, y, 0f));
                        // Distinct non-linear UVs and tilted normals so any 0.5f lerp averaging is immediately detectable.
                        var u = uvBaseX + (float)c / colsPerSide * 0.3f;
                        var v = 0.05f + Mathf.Pow((float)r / segments, 1.35f) * 0.85f;
                        uvs.Add(new Vector2(u, v));
                        var tilt = 0.15f * Mathf.Sin((float)r / segments * Mathf.PI);
                        norms.Add(new Vector3(tilt, 0f, 1f).normalized);
                    }
                }
                for (var r = 0; r < segments; r++)
                for (var c = 0; c < colsPerSide; c++)
                {
                    var a = baseV + r * stride + c;
                    var b = a + 1;
                    var d = a + stride;
                    var e = d + 1;
                    tris.Add(a); tris.Add(b); tris.Add(e);
                    tris.Add(a); tris.Add(e); tris.Add(d);
                }
            }

            AddSide(false, 0.05f);
            AddSide(true, 0.55f);

            var mesh = new Mesh { name = "MicroScaleSplitSeamStrip", vertices = verts.ToArray(), normals = norms.ToArray(), uv = uvs.ToArray(), triangles = tris.ToArray() };
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateFoldedRidgePatch(int cols, int rows, float ridgeHeight)
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            var stride = cols + 1;
            for (var r = 0; r <= rows; r++)
            {
                var ty = (float)r / rows;
                var y = ty - 0.5f;
                for (var c = 0; c <= cols; c++)
                {
                    var tx = (float)c / cols;
                    var x = tx - 0.5f;
                    // Smooth doubly-curved dome so collapsing unconstrained neighbors around a single
                    // constrained peak pulls the replacement triangle centroid off the original surface.
                    var z = ridgeHeight * Mathf.Cos(x * Mathf.PI) * Mathf.Cos(y * Mathf.PI);
                    verts.Add(new Vector3(x, y, z));
                    uvs.Add(new Vector2(tx, ty));
                }
            }
            for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
            {
                var a = r * stride + c;
                var b = a + 1;
                var d = a + stride;
                var e = d + 1;
                tris.Add(a); tris.Add(b); tris.Add(e);
                tris.Add(a); tris.Add(e); tris.Add(d);
            }
            var mesh = new Mesh { name = "FoldedRidgePatch", vertices = verts.ToArray(), uv = uvs.ToArray(), triangles = tris.ToArray() };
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
