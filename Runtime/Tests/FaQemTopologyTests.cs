using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Meshia.MeshSimplification.Tests
{
    public class FaQemTopologyTests
    {
        [Test]
        public void ShouldCountOpenAndInteriorEdgesWithoutDependingOnWinding()
        {
            using var triangles = new NativeArray<int3>(new[] { new int3(0, 1, 2), new int3(3, 2, 1) }, Allocator.Temp);
            using var discarded = new NativeBitArray(2, Allocator.Temp);
            Assert.That(FaQemTopology.CountIncidentFaces(new int2(0, 1), triangles, discarded), Is.EqualTo(1));
            Assert.That(FaQemTopology.CountIncidentFaces(new int2(1, 2), triangles, discarded), Is.EqualTo(2));
            triangles.ElementAt(1) = new int3(1, 2, 3);
            Assert.That(FaQemTopology.CountIncidentFaces(new int2(1, 2), triangles, discarded), Is.EqualTo(2));
        }

        [Test]
        public void ShouldRejectEdgeWithThreeIncidentFaces()
        {
            using var triangles = new NativeArray<int3>(new[]
            {
                new int3(0, 1, 2), new int3(1, 0, 3), new int3(0, 1, 4),
            }, Allocator.Temp);
            using var discarded = new NativeBitArray(3, Allocator.Temp);
            Assert.That(FaQemTopology.LinkCondition(new int2(0, 1), triangles, discarded), Is.False);
            Assert.That(FaQemTopology.HasNonManifoldIncidentEdge(0, triangles, discarded), Is.True);
        }

        [Test]
        public void ShouldRejectCollapseThatJoinsBowTieNeighborhoods()
        {
            using var triangles = new NativeArray<int3>(new[]
            {
                new int3(0, 1, 2), new int3(1, 0, 3), new int3(0, 4, 5), new int3(1, 4, 6),
            }, Allocator.Temp);
            using var discarded = new NativeBitArray(4, Allocator.Temp);
            Assert.That(FaQemTopology.LinkCondition(new int2(0, 1), triangles, discarded), Is.False);
        }

        [Test]
        public void ShouldFilterRepeatedAndZeroAreaFaces()
        {
            using var positions = new NativeArray<float3>(new[]
            {
                new float3(0, 0, 0), new float3(1, 0, 0), new float3(2, 0, 0), new float3(0, 1, 0),
            }, Allocator.Temp);
            Assert.That(FaQemTopology.IsGeometricallyValid(new int3(0, 0, 3), positions), Is.False);
            Assert.That(FaQemTopology.IsGeometricallyValid(new int3(0, 1, 2), positions), Is.False);
            Assert.That(FaQemTopology.IsGeometricallyValid(new int3(0, 1, 3), positions), Is.True);
        }

        [Test]
        public void GeometricValidityShouldWidenBeforeCrossProduct()
        {
            using var positions = new NativeArray<float3>(new[]
            {
                new float3(-1e20f, 0, 0), new float3(1e20f, 0, 0), new float3(0, 1e20f, 0),
            }, Allocator.Temp);
            Assert.That(FaQemTopology.IsGeometricallyValid(new int3(0, 1, 2), positions), Is.True);
        }

        [Test]
        public void CanonicalEdgeShouldIgnoreEndpointOrder()
        {
            Assert.That(FaQemTopology.CanonicalEdge(8, 2), Is.EqualTo(new int2(2, 8)));
            Assert.That(FaQemTopology.CanonicalEdge(2, 8), Is.EqualTo(new int2(2, 8)));
        }

        [Test]
        public void LocalLinkConditionShouldAgreeWithFullConditionOnOneRing()
        {
            using var triangles = new NativeArray<int3>(new[]
            {
                new int3(0, 1, 2), new int3(0, 2, 3), new int3(0, 3, 4),
            }, Allocator.Temp);
            using var discarded = new NativeBitArray(triangles.Length, Allocator.Temp);
            using var containing = new NativeParallelMultiHashMap<int, int>(triangles.Length * 3, Allocator.Temp);
            for (var i = 0; i < triangles.Length; i++)
            {
                containing.Add(triangles[i].x, i);
                containing.Add(triangles[i].y, i);
                containing.Add(triangles[i].z, i);
            }

            var edge = new int2(0, 2);
            Assert.That(FaQemTopology.LinkConditionLocal(edge, triangles, discarded, containing),
                Is.EqualTo(FaQemTopology.LinkCondition(edge, triangles, discarded)));
            discarded.Set(1, true);
            Assert.That(FaQemTopology.CountIncidentFacesLocal(edge, triangles, discarded, containing), Is.EqualTo(1));
        }

        [Test]
        public void LocalLinkConditionShouldRejectExtraCommonNeighborInEitherOrientation()
        {
            using var triangles = new NativeArray<int3>(new[]
            {
                new int3(0, 1, 2), new int3(0, 2, 3), new int3(0, 3, 4), new int3(2, 4, 5),
            }, Allocator.Temp);
            using var discarded = new NativeBitArray(triangles.Length, Allocator.Temp);
            using var containing = new NativeParallelMultiHashMap<int, int>(triangles.Length * 3, Allocator.Temp);
            for (var i = 0; i < triangles.Length; i++)
            {
                containing.Add(triangles[i].x, i);
                containing.Add(triangles[i].y, i);
                containing.Add(triangles[i].z, i);
            }

            var edge = new int2(0, 2);
            Assert.That(FaQemTopology.LinkConditionLocal(edge, triangles, discarded, containing), Is.False);
            Assert.That(FaQemTopology.LinkConditionLocal(new int2(2, 0), triangles, discarded, containing), Is.False);
            Assert.That(FaQemTopology.LinkConditionLocal(edge, triangles, discarded, containing),
                Is.EqualTo(FaQemTopology.LinkCondition(edge, triangles, discarded)));
        }

        [Test]
        public void LinkConditionShouldRejectCollapseThatCreatesDuplicateFace()
        {
            using var triangles = new NativeArray<int3>(new[]
            {
                new int3(0, 2, 1), new int3(0, 1, 3), new int3(0, 3, 2), new int3(1, 2, 3),
            }, Allocator.Temp);
            using var discarded = new NativeBitArray(triangles.Length, Allocator.Temp);
            using var containing = new NativeParallelMultiHashMap<int, int>(triangles.Length * 3, Allocator.Temp);
            for (var i = 0; i < triangles.Length; i++)
            {
                containing.Add(triangles[i].x, i);
                containing.Add(triangles[i].y, i);
                containing.Add(triangles[i].z, i);
            }

            var edge = new int2(0, 1);
            Assert.That(FaQemTopology.LinkCondition(edge, triangles, discarded), Is.False);
            Assert.That(FaQemTopology.LinkConditionLocal(edge, triangles, discarded, containing), Is.False);
        }

        [Test]
        public void LocalLinkConditionShouldRejectNonManifoldEndpointNeighborhood()
        {
            using var triangles = new NativeArray<int3>(new[]
            {
                new int3(0, 1, 2), new int3(1, 0, 3), new int3(0, 1, 4),
            }, Allocator.Temp);
            using var discarded = new NativeBitArray(triangles.Length, Allocator.Temp);
            using var containing = new NativeParallelMultiHashMap<int, int>(triangles.Length * 3, Allocator.Temp);
            for (var i = 0; i < triangles.Length; i++)
            {
                containing.Add(triangles[i].x, i);
                containing.Add(triangles[i].y, i);
                containing.Add(triangles[i].z, i);
            }

            Assert.That(FaQemTopology.LinkConditionLocal(new int2(0, 1), triangles, discarded, containing), Is.False);
        }

        [Test]
        public void ContainsFacingShouldRejectOppositeWallEvenAtZeroDistance()
        {
            using var positions = new NativeArray<float3>(new[]
            {
                new float3(0f, 0f, 0.0004f), new float3(1f, 0f, 0.0004f), new float3(0f, 1f, 0.0004f), // Front wall (+Z)
                new float3(0f, 0f, 0f),      new float3(0f, 1f, 0f),      new float3(1f, 0f, 0f),      // Back wall (-Z)
            }, Allocator.Temp);
            using var triangles = new NativeArray<int3>(new[]
            {
                new int3(0, 1, 2),
                new int3(3, 4, 5),
            }, Allocator.Temp);
            using var discarded = new NativeBitArray(triangles.Length, Allocator.Temp);
            using var envelope = new FaQemSurfaceEnvelope(positions, triangles, discarded, double3.zero, 1d, 0.0002d);

            var pointOnBackWall = new double3(0.25d, 0.25d, 0d);
            Assert.That(envelope.Contains(pointOnBackWall), Is.True, "Unoriented query matches back wall.");
            Assert.That(envelope.ContainsFacing(pointOnBackWall, new double3(0d, 0d, 1d)), Is.False,
                "Front-facing triangle sample must not satisfy envelope using opposite-facing back wall.");
            Assert.That(envelope.ContainsFacing(pointOnBackWall, new double3(0d, 0d, -1d)), Is.True,
                "Back-facing triangle sample must match back wall.");
        }

        [Test]
        public void ThinShellPairingShouldSynchronizeCurvedDoubleWalledShellWithoutPokeThrough()
        {
            var source = CreateCurvedThinShellMesh(gridX: 8, gridY: 8, thickness: 0.0004f, facingInwardAirGap: false);
            var destination = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.MaxSurfaceDeviation = 0.0035f; // ~9x shell thickness
                options.FaQem.ExperimentalUvEnabled = false;

                var report = MeshSimplifier.SimplifyWithReport(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 100 },
                    options,
                    null,
                    destination);

                Assert.Less(report.OutputTriangleCount, 180, "Paired thin shell must still simplify cleanly.");
                var tris = destination.triangles;
                var verts = destination.vertices;
                var normals = destination.normals;
                var frontTris = 0;
                var backTris = 0;
                for (var i = 0; i < tris.Length; i += 3)
                {
                    var a = verts[tris[i]];
                    var b = verts[tris[i + 1]];
                    var c = verts[tris[i + 2]];
                    var faceNormal = Vector3.Cross(b - a, c - a);
                    var radial = new Vector3((a.x + b.x + c.x) / 3f, 0f, (a.z + b.z + c.z) / 3f).normalized;
                    if (Vector3.Dot(faceNormal, radial) > 0f) frontTris++;
                    else backTris++;
                }
                Assert.AreEqual(frontTris, backTris, "Synchronized thin-shell collapse must keep front and back walls balanced.");

                // Verify every surviving front vertex has a matching back vertex strictly behind it (no crossing).
                for (var i = 0; i < verts.Length; i++)
                {
                    var radial = new Vector3(verts[i].x, 0f, verts[i].z).normalized;
                    if (Vector3.Dot(normals[i], radial) <= 0.5f) continue;
                    var bestBackDist = float.MaxValue;
                    var signedSep = 0f;
                    for (var j = 0; j < verts.Length; j++)
                    {
                        if (Vector3.Dot(normals[j], radial) >= -0.5f) continue;
                        var d = (verts[i] - verts[j]).magnitude;
                        if (d < bestBackDist)
                        {
                            bestBackDist = d;
                            signedSep = Vector3.Dot(verts[i] - verts[j], radial);
                        }
                    }
                    Assert.Greater(signedSep, 0.0002f, "Front wall must stay outside back wall with no interpenetration.");
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(destination);
            }
        }

        [Test]
        public void ThinShellPairingShouldIgnoreFacingSheetsSeparatedByAirGap()
        {
            var mesh = CreateCurvedThinShellMesh(gridX: 6, gridY: 6, thickness: 0.0008f, facingInwardAirGap: true);
            try
            {
                var verts = mesh.vertices;
                var norms = mesh.normals;
                var tris = mesh.triangles;
                using var positions = new NativeArray<float3>(verts.Length, Allocator.Temp);
                using var vertexNormals = new NativeArray<float4>(verts.Length, Allocator.Temp);
                for (var i = 0; i < verts.Length; i++)
                {
                    positions.ElementAt(i) = verts[i];
                    vertexNormals.ElementAt(i) = new float4(norms[i], 0f);
                }
                using var nativeTris = new NativeArray<int3>(tris.Length / 3, Allocator.Temp);
                using var discardedV = new NativeBitArray(verts.Length, Allocator.Temp);
                using var discardedT = new NativeBitArray(nativeTris.Length, Allocator.Temp);
                using var containing = new NativeParallelMultiHashMap<int, int>(tris.Length, Allocator.Temp);
                for (var ti = 0; ti < nativeTris.Length; ti++)
                {
                    var t = new int3(tris[ti * 3], tris[ti * 3 + 1], tris[ti * 3 + 2]);
                    nativeTris.ElementAt(ti) = t;
                    containing.Add(t.x, ti);
                    containing.Add(t.y, ti);
                    containing.Add(t.z, ti);
                }
                var bounds = mesh.bounds;
                using var pairs = new FaQemThinShellPairs(
                    positions, vertexNormals, nativeTris, discardedV, discardedT, containing,
                    (double3)(float3)bounds.center, math.length((double3)(float3)bounds.size), enabled: true);

                Assert.That(pairs.HasPairs, Is.False, "Facing sheets across an air gap must not pair as a solid shell.");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ThinShellPairingShouldSymmetricallyProtectMaskedRegionAcrossBothWalls()
        {
            var source = CreateCurvedThinShellMesh(gridX: 8, gridY: 8, thickness: 0.0004f, facingInwardAirGap: false);
            var destination = new Mesh();
            try
            {
                var frontVertCount = 9 * 9;
                var mask = new bool[source.vertexCount];
                // Protect an interior front-wall vertex (4, 4) only; its back-wall twin must also stay untouched.
                var maskedFront = 4 * 9 + 4;
                var backTwin = frontVertCount + maskedFront;
                mask[maskedFront] = true;
                var protection = new ProtectedVertexSelection(mask);

                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = true;
                options.FaQem.MaxSurfaceDeviation = 0.0035f;
                options.FaQem.ExperimentalUvEnabled = false;

                MeshSimplifier.SimplifyWithReport(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 80 },
                    options,
                    null,
                    destination,
                    protection);

                var outVerts = destination.vertices;
                var expectedFront = source.vertices[maskedFront];
                var expectedBack = source.vertices[backTwin];
                var foundFront = false;
                var foundBack = false;
                for (var i = 0; i < outVerts.Length; i++)
                {
                    if ((outVerts[i] - expectedFront).magnitude < 1e-6f) foundFront = true;
                    if ((outVerts[i] - expectedBack).magnitude < 1e-6f) foundBack = true;
                }
                Assert.IsTrue(foundFront, "Protected front-wall vertex must remain intact.");
                Assert.IsTrue(foundBack, "Back-wall twin of protected front-wall vertex must also remain intact.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(destination);
            }
        }

        internal static Mesh CreateCurvedThinShellMesh(int gridX, int gridY, float thickness, bool facingInwardAirGap)
        {
            var cols = gridX + 1;
            var rows = gridY + 1;
            var sideVerts = cols * rows;
            var verts = new Vector3[sideVerts * 2];
            var norms = new Vector3[sideVerts * 2];
            var uvs = new Vector2[sideVerts * 2];
            const float radius = 0.25f;
            const float height = 0.35f;
            for (var y = 0; y < rows; y++)
            {
                var v = y / (float)gridY;
                for (var x = 0; x < cols; x++)
                {
                    var u = x / (float)gridX;
                    var angle = (u - 0.5f) * 1.6f;
                    var r = radius + 0.015f * Mathf.Sin(u * Mathf.PI * 3f);
                    var dir = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle));
                    var frontPos = new Vector3(dir.x * r, v * height, dir.z * r);
                    var backPos = frontPos - dir * thickness;
                    var idx = y * cols + x;
                    verts[idx] = frontPos;
                    verts[sideVerts + idx] = backPos;
                    norms[idx] = facingInwardAirGap ? -dir : dir;
                    norms[sideVerts + idx] = facingInwardAirGap ? dir : -dir;
                    uvs[idx] = new Vector2(u, v);
                    uvs[sideVerts + idx] = new Vector2(u, v);
                }
            }
            var tris = new List<int>(gridX * gridY * 12);
            for (var y = 0; y < gridY; y++)
            for (var x = 0; x < gridX; x++)
            {
                var i00 = y * cols + x;
                var i10 = i00 + 1;
                var i01 = i00 + cols;
                var i11 = i01 + 1;
                // Front wall (+radial normal when !facingInwardAirGap)
                if (!facingInwardAirGap)
                {
                    tris.Add(i00); tris.Add(i01); tris.Add(i10);
                    tris.Add(i10); tris.Add(i01); tris.Add(i11);
                    tris.Add(sideVerts + i00); tris.Add(sideVerts + i10); tris.Add(sideVerts + i01);
                    tris.Add(sideVerts + i10); tris.Add(sideVerts + i11); tris.Add(sideVerts + i01);
                }
                else
                {
                    tris.Add(i00); tris.Add(i10); tris.Add(i01);
                    tris.Add(i10); tris.Add(i11); tris.Add(i01);
                    tris.Add(sideVerts + i00); tris.Add(sideVerts + i01); tris.Add(sideVerts + i10);
                    tris.Add(sideVerts + i10); tris.Add(sideVerts + i01); tris.Add(sideVerts + i11);
                }
            }
            var mesh = new Mesh { name = "CurvedThinShell" };
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.triangles = tris.ToArray();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
