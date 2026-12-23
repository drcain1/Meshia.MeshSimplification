using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Tests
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

        [Test]
        public void ThinShellPairingShouldSynchronizeTaperedSkirtShellAndPreventSwayPokeThrough()
        {
            // Model a curved double-walled skirt (~0.70 m diag) whose wall thickness is 2.8 mm at the hem
            // (above the old 0.0032 * diag = 2.2 mm ceiling) and tapers smoothly to 9.5 mm near the waist,
            // skinned across a 3-bone PhysBone skirt chain.
            const int gridX = 8;
            const int gridY = 8;
            var cols = gridX + 1;
            var rows = gridY + 1;
            var sideVerts = cols * rows;
            var verts = new Vector3[sideVerts * 2];
            var norms = new Vector3[sideVerts * 2];
            var uvs = new Vector2[sideVerts * 2];
            var weights = new BoneWeight[sideVerts * 2];
            const float radius = 0.25f;
            const float height = 0.40f;
            for (var y = 0; y < rows; y++)
            {
                var v = y / (float)gridY;
                var thickness = Mathf.Lerp(0.0028f, 0.0095f, v * v);
                // Smooth 3-bone chain: bone 0 (top), bone 1 (mid), bone 2 (hem)
                BoneWeight bw;
                if (v >= 0.5f)
                {
                    var t = (v - 0.5f) * 2f;
                    bw = new BoneWeight { boneIndex0 = 0, weight0 = t, boneIndex1 = 1, weight1 = 1f - t };
                }
                else
                {
                    var t = v * 2f;
                    bw = new BoneWeight { boneIndex0 = 1, weight0 = t, boneIndex1 = 2, weight1 = 1f - t };
                }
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
                    norms[idx] = dir;
                    norms[sideVerts + idx] = -dir;
                    uvs[idx] = new Vector2(u, v);
                    uvs[sideVerts + idx] = new Vector2(u, v);
                    weights[idx] = bw;
                    weights[sideVerts + idx] = bw;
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
                tris.Add(i00); tris.Add(i01); tris.Add(i10);
                tris.Add(i10); tris.Add(i01); tris.Add(i11);
                tris.Add(sideVerts + i00); tris.Add(sideVerts + i10); tris.Add(sideVerts + i01);
                tris.Add(sideVerts + i10); tris.Add(sideVerts + i11); tris.Add(sideVerts + i01);
            }
            var source = new Mesh
            {
                name = "TaperedSkirtThinShell",
                vertices = verts,
                normals = norms,
                uv = uvs,
                triangles = tris.ToArray(),
                boneWeights = weights,
                bindposes = new[]
                {
                    Matrix4x4.Translate(new Vector3(0f, -0.40f, 0f)),
                    Matrix4x4.Translate(new Vector3(0f, -0.20f, 0f)),
                    Matrix4x4.Translate(new Vector3(0f, 0.00f, 0f)),
                },
            };
            source.RecalculateBounds();
            var destination = new Mesh();
            try
            {
                var options = MeshSimplifierOptions.ExtremeAvatar;
                options.PreserveBorderEdges = true;
                options.SkinningProtection.Policy = SkinningProtectionPolicy.On;
                options.SkinningProtection.Enabled = true;
                options.SkinningProtection.PreserveJointTransitions = false;
                options.FaQem.MaxSurfaceDeviation = 0.0020f;
                options.FaQem.ExperimentalUvEnabled = false;

                var report = MeshSimplifier.SimplifyWithReport(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 110 },
                    options,
                    null,
                    destination);

                Assert.Less(report.OutputTriangleCount, 200, "Tapered thin shell must simplify cleanly.");
                var outTris = destination.triangles;
                var outVerts = destination.vertices;
                var outNorms = destination.normals;
                var outWeights = destination.boneWeights;
                int frontTris = 0, backTris = 0;
                for (var i = 0; i < outTris.Length; i += 3)
                {
                    var a = outVerts[outTris[i]];
                    var b = outVerts[outTris[i + 1]];
                    var c = outVerts[outTris[i + 2]];
                    var fn = Vector3.Cross(b - a, c - a);
                    var rad = new Vector3((a.x + b.x + c.x) / 3f, 0f, (a.z + b.z + c.z) / 3f).normalized;
                    if (Vector3.Dot(fn, rad) > 0f) frontTris++;
                    else backTris++;
                }
                Assert.AreEqual(frontTris, backTris, "Tapered skirt walls must collapse synchronously.");

                // Apply a 20-degree per-segment PhysBone sway and verify every front vertex stays outside the back wall.
                var m0 = Matrix4x4.Translate(new Vector3(0f, 0.40f, 0f)) * Matrix4x4.Rotate(Quaternion.Euler(20f, 0f, 15f));
                var m1 = m0 * Matrix4x4.Translate(new Vector3(0f, -0.20f, 0f)) * Matrix4x4.Rotate(Quaternion.Euler(20f, 0f, 15f));
                var m2 = m1 * Matrix4x4.Translate(new Vector3(0f, -0.20f, 0f)) * Matrix4x4.Rotate(Quaternion.Euler(20f, 0f, 15f));
                var skinMats = new[] { m0 * source.bindposes[0], m1 * source.bindposes[1], m2 * source.bindposes[2] };
                var posedVerts = new Vector3[outVerts.Length];
                var posedNorms = new Vector3[outVerts.Length];
                for (var i = 0; i < outVerts.Length; i++)
                {
                    var bw = outWeights[i];
                    var p = outVerts[i];
                    var n = outNorms[i];
                    posedVerts[i] = skinMats[bw.boneIndex0].MultiplyPoint3x4(p) * bw.weight0 +
                                    skinMats[bw.boneIndex1].MultiplyPoint3x4(p) * bw.weight1;
                    posedNorms[i] = (skinMats[bw.boneIndex0].MultiplyVector(n) * bw.weight0 +
                                     skinMats[bw.boneIndex1].MultiplyVector(n) * bw.weight1).normalized;
                }
                for (var i = 0; i < outVerts.Length; i++)
                {
                    var radRest = new Vector3(outVerts[i].x, 0f, outVerts[i].z).normalized;
                    if (Vector3.Dot(outNorms[i], radRest) <= 0.5f) continue;
                    var bestDist = float.MaxValue;
                    var signedSep = 0f;
                    for (var j = 0; j < outVerts.Length; j++)
                    {
                        var radJ = new Vector3(outVerts[j].x, 0f, outVerts[j].z).normalized;
                        if (Vector3.Dot(outNorms[j], radJ) >= -0.5f) continue;
                        var d = (posedVerts[i] - posedVerts[j]).magnitude;
                        if (d < bestDist)
                        {
                            bestDist = d;
                            signedSep = Vector3.Dot(posedVerts[i] - posedVerts[j], posedNorms[i]);
                        }
                    }
                    Assert.Greater(signedSep, 0.0015f, "Front wall must stay strictly outside back wall during sway.");
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(destination);
            }
        }

        [Test]
        public void ThinShellPairingShouldRejectSolidThinCylinderAndMismatchedBoneLayers()
        {
            // 1. Solid 8-sided thin cylinder (e.g. a finger or toe of diameter 6 mm on a 1.6 m body).
            const int segs = 8;
            const int rings = 10;
            const float radius = 0.003f;
            const float length = 0.08f;
            var cylVerts = new Vector3[segs * rings];
            var cylNorms = new Vector3[segs * rings];
            for (var r = 0; r < rings; r++)
            {
                var y = (r / (float)(rings - 1)) * length;
                for (var s = 0; s < segs; s++)
                {
                    var ang = (s / (float)segs) * Mathf.PI * 2f;
                    var dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                    cylVerts[r * segs + s] = dir * radius + new Vector3(0f, y, 0f);
                    cylNorms[r * segs + s] = dir;
                }
            }
            var cylTris = new List<int>();
            for (var r = 0; r < rings - 1; r++)
            for (var s = 0; s < segs; s++)
            {
                var sNext = (s + 1) % segs;
                var a = r * segs + s;
                var b = r * segs + sNext;
                var c = (r + 1) * segs + s;
                var d = (r + 1) * segs + sNext;
                cylTris.Add(a); cylTris.Add(c); cylTris.Add(b);
                cylTris.Add(b); cylTris.Add(c); cylTris.Add(d);
            }
            using (var positions = new NativeArray<float3>(cylVerts.Length, Allocator.Temp))
            using (var normals = new NativeArray<float4>(cylVerts.Length, Allocator.Temp))
            using (var nativeTris = new NativeArray<int3>(cylTris.Count / 3, Allocator.Temp))
            using (var discardedV = new NativeBitArray(cylVerts.Length, Allocator.Temp))
            using (var discardedT = new NativeBitArray(nativeTris.Length, Allocator.Temp))
            using (var containing = new NativeParallelMultiHashMap<int, int>(cylTris.Count, Allocator.Temp))
            {
                for (var i = 0; i < cylVerts.Length; i++)
                {
                    positions.ElementAt(i) = cylVerts[i];
                    normals.ElementAt(i) = new float4(cylNorms[i], 0f);
                }
                for (var ti = 0; ti < nativeTris.Length; ti++)
                {
                    var t = new int3(cylTris[ti * 3], cylTris[ti * 3 + 1], cylTris[ti * 3 + 2]);
                    nativeTris.ElementAt(ti) = t;
                    containing.Add(t.x, ti); containing.Add(t.y, ti); containing.Add(t.z, ti);
                }
                // Pass a full-body scale (1.6 m) so 6 mm diameter < 0.005 * 1.6 = 8 mm; curvature guard must still reject it.
                using var pairs = new FaQemThinShellPairs(
                    positions, normals, nativeTris, discardedV, discardedT, containing,
                    new double3(0d, 0.04d, 0d), 1.6d, enabled: true);
                Assert.That(pairs.HasPairs, Is.False, "Closed solid tubes like fingers/toes must not pair as thin cloth shells.");
            }

            // 2. Two opposite-normal thin sheets weighted to completely different bones must not pair.
            var layered = CreateCurvedThinShellMesh(gridX: 6, gridY: 6, thickness: 0.0015f, facingInwardAirGap: false);
            try
            {
                var lv = layered.vertices;
                var ln = layered.normals;
                var lt = layered.triangles;
                var half = lv.Length / 2;
                using var positions = new NativeArray<float3>(lv.Length, Allocator.Temp);
                using var normals = new NativeArray<float4>(lv.Length, Allocator.Temp);
                using var nativeTris = new NativeArray<int3>(lt.Length / 3, Allocator.Temp);
                using var discardedV = new NativeBitArray(lv.Length, Allocator.Temp);
                using var discardedT = new NativeBitArray(nativeTris.Length, Allocator.Temp);
                using var containing = new NativeParallelMultiHashMap<int, int>(lt.Length, Allocator.Temp);
                using var blendIndices = new NativeArray<uint>(lv.Length, Allocator.Temp);
                using var blendWeights = new NativeArray<float>(lv.Length, Allocator.Temp);
                for (var i = 0; i < lv.Length; i++)
                {
                    positions.ElementAt(i) = lv[i];
                    normals.ElementAt(i) = new float4(ln[i], 0f);
                    blendIndices.ElementAt(i) = i < half ? 0u : 1u;
                    blendWeights.ElementAt(i) = 1f;
                }
                for (var ti = 0; ti < nativeTris.Length; ti++)
                {
                    var t = new int3(lt[ti * 3], lt[ti * 3 + 1], lt[ti * 3 + 2]);
                    nativeTris.ElementAt(ti) = t;
                    containing.Add(t.x, ti); containing.Add(t.y, ti); containing.Add(t.z, ti);
                }
                var bounds = layered.bounds;
                using var pairs = new FaQemThinShellPairs(
                    positions, normals, nativeTris, discardedV, discardedT, containing,
                    (double3)(float3)bounds.center, math.length((double3)(float3)bounds.size), enabled: true,
                    blendIndices, blendWeights);
                Assert.That(pairs.HasPairs, Is.False, "Opposite sheets weighted to different bones must not pair.");
            }
            finally
            {
                Object.DestroyImmediate(layered);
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

        [TestCase(false)]
        [TestCase(true)]
        public void PairedThinShellFollowerWallRespectsSurfaceDeviationInBothVertexOrderings(bool unevenWallFirst)
        {
            const int grid = 8;
            const int side = grid + 1;
            const int sideVerts = side * side;
            var verts = new Vector3[sideVerts * 2];
            var norms = new Vector3[sideVerts * 2];
            var uvs = new Vector2[sideVerts * 2];

            var flatOffset = unevenWallFirst ? sideVerts : 0;
            var unevenOffset = unevenWallFirst ? 0 : sideVerts;

            for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                var i = y * side + x;
                var fx = x / (float)grid;
                var fy = y / (float)grid;
                var unevenZ = -0.003f - 0.004f * ((13 * x + 11 * y + 9 * x * y) % 19) / 18f;

                verts[flatOffset + i] = new Vector3(fx, fy, 0f);
                norms[flatOffset + i] = new Vector3(0f, 0f, 1f);
                uvs[flatOffset + i] = new Vector2(fx, fy);

                verts[unevenOffset + i] = new Vector3(fx, fy, unevenZ);
                norms[unevenOffset + i] = new Vector3(0f, 0f, -1f);
                uvs[unevenOffset + i] = new Vector2(fx, fy);
            }

            var tris = new List<int>(grid * grid * 12);
            var flatSourceTris = new List<(float3 a, float3 b, float3 c)>(grid * grid * 2);
            var unevenSourceTris = new List<(float3 a, float3 b, float3 c)>(grid * grid * 2);

            for (var y = 0; y < grid; y++)
            for (var x = 0; x < grid; x++)
            {
                var i00 = y * side + x;
                var i10 = i00 + 1;
                var i01 = i00 + side;
                var i11 = i01 + 1;

                // Split each cell along lower-right (i10) to upper-left (i01) with opposite winding.
                // Flat wall: +Z normal.
                var fa0 = flatOffset + i00;
                var fa1 = flatOffset + i10;
                var fa2 = flatOffset + i01;
                var fb0 = flatOffset + i10;
                var fb1 = flatOffset + i11;
                var fb2 = flatOffset + i01;
                tris.Add(fa0); tris.Add(fa1); tris.Add(fa2);
                tris.Add(fb0); tris.Add(fb1); tris.Add(fb2);
                flatSourceTris.Add((verts[fa0], verts[fa1], verts[fa2]));
                flatSourceTris.Add((verts[fb0], verts[fb1], verts[fb2]));

                // Uneven wall: -Z normal.
                var ua0 = unevenOffset + i00;
                var ua1 = unevenOffset + i01;
                var ua2 = unevenOffset + i10;
                var ub0 = unevenOffset + i10;
                var ub1 = unevenOffset + i01;
                var ub2 = unevenOffset + i11;
                tris.Add(ua0); tris.Add(ua1); tris.Add(ua2);
                tris.Add(ub0); tris.Add(ub1); tris.Add(ub2);
                unevenSourceTris.Add((verts[ua0], verts[ua1], verts[ua2]));
                unevenSourceTris.Add((verts[ub0], verts[ub1], verts[ub2]));
            }

            var source = new Mesh { name = unevenWallFirst ? "AsymmetricThinShell_UnevenFirst" : "AsymmetricThinShell_FlatFirst" };
            source.vertices = verts;
            source.normals = norms;
            source.uv = uvs;
            source.triangles = tris.ToArray();
            source.RecalculateBounds();

            var output = new Mesh { name = "SimplifiedAsymmetricThinShell" };
            try
            {
                var options = MeshSimplifierOptions.ConservativeAvatar;
                options.FaQem.ExperimentalUvEnabled = false;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 130,
                };

                MeshSimplifier.Simplify(source, target, options, output);

                var outVerts = output.vertices;
                var outTris = output.triangles;
                var outTriCount = outTris.Length / 3;
                Assert.That(outTriCount, Is.GreaterThan(0));
                Assert.That(outTriCount, Is.LessThan(256), "Simplification should still make progress on valid pairs.");

                var limit = options.FaQem.MaxSurfaceDeviation * source.bounds.size.magnitude;
                var flatOutCount = 0;
                var unevenOutCount = 0;
                var maxFlatDist = 0f;
                var maxUnevenDist = 0f;

                for (var t = 0; t < outTris.Length; t += 3)
                {
                    float3 p0 = outVerts[outTris[t]];
                    float3 p1 = outVerts[outTris[t + 1]];
                    float3 p2 = outVerts[outTris[t + 2]];
                    var normal = math.cross(p1 - p0, p2 - p0);
                    var isFlat = normal.z >= 0f;
                    var refTris = isFlat ? flatSourceTris : unevenSourceTris;
                    if (isFlat) flatOutCount++; else unevenOutCount++;

                    var samples = new[]
                    {
                        (p0 + p1 + p2) / 3f,
                        (p0 + p1) * 0.5f,
                        (p1 + p2) * 0.5f,
                        (p2 + p0) * 0.5f,
                    };
                    for (var s = 0; s < samples.Length; s++)
                    {
                        var dist = DistanceToTriangleList(samples[s], refTris);
                        if (isFlat) maxFlatDist = math.max(maxFlatDist, dist);
                        else maxUnevenDist = math.max(maxUnevenDist, dist);
                    }
                }

                Assert.That(flatOutCount, Is.GreaterThan(0));
                Assert.That(unevenOutCount, Is.GreaterThan(0));
                Assert.That(maxFlatDist, Is.LessThanOrEqualTo(limit + 1e-5f),
                    $"Flat wall exceeded deviation limit ({maxFlatDist * 1000f:0.000} mm > {limit * 1000f:0.000} mm) when unevenWallFirst={unevenWallFirst}.");
                Assert.That(maxUnevenDist, Is.LessThanOrEqualTo(limit + 1e-5f),
                    $"Uneven wall exceeded deviation limit ({maxUnevenDist * 1000f:0.000} mm > {limit * 1000f:0.000} mm) when unevenWallFirst={unevenWallFirst}.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        private static float DistanceToTriangleList(float3 p, List<(float3 a, float3 b, float3 c)> triangles)
        {
            var bestSq = float.PositiveInfinity;
            for (var i = 0; i < triangles.Count; i++)
            {
                var (a, b, c) = triangles[i];
                var q = ClosestPointOnTriangle(p, a, b, c);
                var dSq = math.lengthsq(p - q);
                if (dSq < bestSq) bestSq = dSq;
            }
            return math.sqrt(bestSq);
        }

        private static float3 ClosestPointOnTriangle(float3 p, float3 a, float3 b, float3 c)
        {
            var ab = b - a;
            var ac = c - a;
            var ap = p - a;
            var d1 = math.dot(ab, ap);
            var d2 = math.dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;

            var bp = p - b;
            var d3 = math.dot(ab, bp);
            var d4 = math.dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;

            var vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f)
            {
                var v = d1 / (d1 - d3);
                return a + v * ab;
            }

            var cp = p - c;
            var d5 = math.dot(ab, cp);
            var d6 = math.dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;

            var vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f)
            {
                var w = d2 / (d2 - d6);
                return a + w * ac;
            }

            var va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
            {
                var w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                return b + w * (c - b);
            }

            var denom = 1f / (va + vb + vc);
            var vCoord = vb * denom;
            var wCoord = vc * denom;
            return a + ab * vCoord + ac * wCoord;
        }

        [Test]
        public void SurfaceEnvelopeFacingInwardLimitAllowsOutwardAndRejectsInwardCrossing()
        {
            using var positions = new NativeArray<float3>(8, Allocator.Temp);
            // Front wall (+Z normal) at z = 0
            positions.ElementAt(0) = new float3(0f, 0f, 0f);
            positions.ElementAt(1) = new float3(1f, 0f, 0f);
            positions.ElementAt(2) = new float3(1f, 1f, 0f);
            positions.ElementAt(3) = new float3(0f, 1f, 0f);
            // Back wall (-Z normal) at z = -0.001 (1 mm behind front wall)
            positions.ElementAt(4) = new float3(0f, 0f, -0.001f);
            positions.ElementAt(5) = new float3(1f, 0f, -0.001f);
            positions.ElementAt(6) = new float3(1f, 1f, -0.001f);
            positions.ElementAt(7) = new float3(0f, 1f, -0.001f);

            using var triangles = new NativeArray<int3>(4, Allocator.Temp);
            triangles.ElementAt(0) = new int3(0, 1, 2);
            triangles.ElementAt(1) = new int3(0, 2, 3);
            triangles.ElementAt(2) = new int3(4, 6, 5);
            triangles.ElementAt(3) = new int3(4, 7, 6);

            using var discarded = new NativeBitArray(4, Allocator.Temp);
            // Loose global envelope (10 mm) so ContainsFacing alone would accept crossing through the 1 mm shell.
            using var envelope = new FaQemSurfaceEnvelope(positions, triangles, discarded, double3.zero, 1d, 0.01d);
            const double maxInward = 0.00048d;
            var frontN = new double3(0d, 0d, 1d);
            var backN = new double3(0d, 0d, -1d);

            Assert.That(envelope.ContainsFacingInwardLimit(new double3(0.5d, 0.5d, 0.004d), frontN, maxInward), Is.True,
                "Outward convex displacement within global tolerance must be allowed.");
            Assert.That(envelope.ContainsFacingInwardLimit(new double3(0.5d, 0.5d, -0.0004d), frontN, maxInward), Is.True,
                "Small inward displacement within maxInwardDistance must be allowed.");
            Assert.That(envelope.ContainsFacingInwardLimit(new double3(0.5d, 0.5d, -0.0009d), frontN, maxInward), Is.False,
                "Inward drift deeper than maxInwardDistance must be rejected even though the opposite-facing back wall is nearby.");
            Assert.That(envelope.ContainsFacingInwardLimit(new double3(0.5d, 0.5d, -0.002d), frontN, maxInward), Is.False,
                "Crossing completely behind the back wall must be rejected.");
            Assert.That(envelope.ContainsFacingInwardLimit(new double3(0.5d, 0.5d, 0.02d), frontN, maxInward), Is.False,
                "Outward displacement beyond the global envelope tolerance must still be rejected.");

            Assert.That(envelope.ContainsFacingInwardLimit(new double3(0.5d, 0.5d, -0.005d), backN, maxInward), Is.True,
                "Back wall outward displacement along -Z within global tolerance must be allowed.");
            Assert.That(envelope.ContainsFacingInwardLimit(new double3(0.5d, 0.5d, -0.0002d), backN, maxInward), Is.False,
                "Back wall inward drift toward the front wall deeper than maxInwardDistance must be rejected.");

            var zeroTol = envelope.WithTolerance(0d);
            Assert.That(zeroTol.ContainsFacingInwardLimit(new double3(0.5d, 0.5d, 0d), frontN, maxInward), Is.True,
                "Exact on-surface hit must succeed even when tolerance is zero.");
            Assert.That(envelope.ContainsFacingInwardLimit(new double3(0.5d, 0.5d, 0d), double3.zero, maxInward), Is.False,
                "Invalid zero normal must fail closed.");
            Assert.That(envelope.ContainsFacingInwardLimit(new double3(0.5d, 0.5d, 0d), new double3(double.NaN, 0d, 1d), maxInward), Is.False,
                "Invalid NaN normal must fail closed.");

            // P1 #2: A perpendicular rim-cap triangle (-Y normal at y = 0) connecting front and back
            // walls must not mask a genuine wall crossing when the candidate wall normal tilts slightly.
            using var capTris = new NativeArray<int3>(6, Allocator.Temp);
            capTris.ElementAt(0) = new int3(0, 1, 2);
            capTris.ElementAt(1) = new int3(0, 2, 3);
            capTris.ElementAt(2) = new int3(4, 6, 5);
            capTris.ElementAt(3) = new int3(4, 7, 6);
            // Rim cap at y = 0 facing -Y: (0, 4, 1) and (1, 4, 5) -> cross((0,0,-0.001), (1,0,0)) = (0, -0.001, 0).
            capTris.ElementAt(4) = new int3(0, 4, 1);
            capTris.ElementAt(5) = new int3(1, 4, 5);
            using var capDiscarded = new NativeBitArray(6, Allocator.Temp);
            using var capEnvelope = new FaQemSurfaceEnvelope(positions, capTris, capDiscarded, double3.zero, 1d, 0.01d);
            var tiltedFrontN = math.normalize(new double3(0d, -0.1d, 1d));
            Assert.That(capEnvelope.ContainsFacingInwardLimit(new double3(0.5d, 0.0001d, -0.0012d), tiltedFrontN, maxInward), Is.False,
                "A nearly perpendicular rim-cap face must not replace the wall as the inward-depth reference.");

            // P1 #2 (all-unpaired rim cap with large candidate rotation): even when the rim cap has
            // ShellSide = -1 (all-unpaired) and candidate newN rotates strongly toward the cap
            // (0, -1.1, 0.8), passing referenceNormal = oldN = (0, 0, 1) must still exclude the cap.
            using var provSides = new NativeArray<sbyte>(6, Allocator.Temp);
            provSides.ElementAt(0) = 0;  // front wall (Master)
            provSides.ElementAt(1) = 0;  // front wall (Master)
            provSides.ElementAt(2) = 1;  // back wall (Follower)
            provSides.ElementAt(3) = 1;  // back wall (Follower)
            provSides.ElementAt(4) = -1; // all-unpaired UV-split rim cap
            provSides.ElementAt(5) = -1; // all-unpaired UV-split rim cap
            using var provEnvelope = new FaQemSurfaceEnvelope(positions, capTris, capDiscarded, double3.zero, 1d, 0.01d, provSides);
            var immutableFrontRefN = provEnvelope.GetSourceTriangleNormal(0);
            Assert.That(math.length(immutableFrontRefN - frontN), Is.LessThan(1e-6d),
                "Envelope must preserve each source triangle's immutable unit normal.");
            var previouslyAcceptedN = math.normalize(new double3(0d, -0.47d, 0.8d));
            var rotatedTowardCapN = math.normalize(new double3(0d, -1.1d, 0.8d));
            Assert.That(provEnvelope.ContainsFacingInwardLimit(new double3(0.5d, 0.00005d, -0.00047d), previouslyAcceptedN, maxInward, requiredShellSide: 0, referenceNormal: immutableFrontRefN), Is.True,
                "First collapse within 0.48h inward limit must still pass against immutable front reference.");
            Assert.That(provEnvelope.ContainsFacingInwardLimit(new double3(0.5d, 0.00005d, -0.0011d), rotatedTowardCapN, maxInward, requiredShellSide: 0, referenceNormal: immutableFrontRefN), Is.False,
                "Second collapse beyond 0.48h must still reject an all-unpaired rim cap using the immutable source normal.");

            // P2 #7: Equal-distance crease queries must be invariant to source triangle order.
            // Face A (x >= 0, z = +x, normal (-1, 0, 1)/sqrt2) and Face B (x <= 0, z = -x, normal (+1, 0, 1)/sqrt2)
            // share the crease edge x = 0, z = 0. For p = (+0.0006, 0.5, -0.0008), the closest point on BOTH
            // faces is the shared edge (0, 0.5, 0) (exact dSq tie!), while Face A yields signedHeight = -0.00099
            // (< -0.00048 -> False) and Face B yields signedHeight = -0.00014 (>= -0.00048 -> True).
            using var creasePos = new NativeArray<float3>(4, Allocator.Temp);
            creasePos.ElementAt(0) = new float3(0f, 0f, 0f);
            creasePos.ElementAt(1) = new float3(0f, 1f, 0f);
            creasePos.ElementAt(2) = new float3(1f, 0.5f, 1f);  // Face A: cross((1,0.5,1),(0,1,0)) = (-1, 0, +1)
            creasePos.ElementAt(3) = new float3(-1f, 0.5f, 1f); // Face B: cross((0,1,0),(-1,0.5,1)) = (+1, 0, +1)
            using var creaseFwd = new NativeArray<int3>(2, Allocator.Temp);
            creaseFwd.ElementAt(0) = new int3(0, 2, 1);
            creaseFwd.ElementAt(1) = new int3(0, 1, 3);
            using var creaseRev = new NativeArray<int3>(2, Allocator.Temp);
            creaseRev.ElementAt(0) = creaseFwd[1];
            creaseRev.ElementAt(1) = creaseFwd[0];
            using var creaseDisc = new NativeBitArray(2, Allocator.Temp);
            using var envFwd = new FaQemSurfaceEnvelope(creasePos, creaseFwd, creaseDisc, double3.zero, 1d, 0.1d);
            using var envRev = new FaQemSurfaceEnvelope(creasePos, creaseRev, creaseDisc, double3.zero, 1d, 0.1d);
            var creaseQueryPoint = new double3(0.0006d, 0.5d, -0.0008d);
            var bisectorN = new double3(0d, 0d, 1d);
            var fwdSym = envFwd.ContainsFacingInwardLimit(creaseQueryPoint, bisectorN, 0.00048d);
            var revSym = envRev.ContainsFacingInwardLimit(creaseQueryPoint, bisectorN, 0.00048d);
            Assert.That(fwdSym, Is.EqualTo(revSym), "Equal-alignment crease tie-breaking must be invariant to triangle order.");
            Assert.That(fwdSym, Is.False, "Equal-alignment tie must select the conservative (more inward) signed height.");
            var biasedToFaceBN = math.normalize(new double3(1d, 0d, 1d));
            var fwdBiased = envFwd.ContainsFacingInwardLimit(creaseQueryPoint, biasedToFaceBN, 0.00048d);
            var revBiased = envRev.ContainsFacingInwardLimit(creaseQueryPoint, biasedToFaceBN, 0.00048d);
            Assert.That(fwdBiased, Is.EqualTo(revBiased), "Alignment-based crease tie-breaking must be invariant to triangle order.");
            Assert.That(fwdBiased, Is.True, "Stronger normal agreement on an exact tie must select the better-aligned face.");

            // P2 #7 (true chained near-ties across 3 equidistant faces): construct faces whose actual
            // alignments against +Z satisfy d12 <= 1e-9, d23 <= 1e-9, and d13 > 1e-9 (Face 1: +Z align=1,
            // Face 2: tilted 4e-5 rad -> align=1-8.0e-10, Face 3: tilted -5.5e-5 rad -> align=1-1.51e-9).
            // At p = (1e-5, 0.5, -0.5), all 3 faces have closest point (0, 0.5, 0) (exact dSq tie),
            // Face 1 & 2 pass -maxInward = -0.5000000002 while Face 3 fails (-0.50000000055).
            // A naive single-pass tie-breaker would fail in ascending [3, 2, 1] order and pass in [1, 2, 3].
            using var chainPos = new NativeArray<float3>(5, Allocator.Temp);
            chainPos.ElementAt(0) = new float3(0f, 0f, 0f);
            chainPos.ElementAt(1) = new float3(0f, 1f, 0f);
            chainPos.ElementAt(2) = new float3(-1f, 0.5f, 0f);         // Face 1: normal (0, 0, 1)
            chainPos.ElementAt(3) = new float3(-1f, 0.5f, 0.00004f);   // Face 2: normal normalize(+4e-5, 0, 1)
            chainPos.ElementAt(4) = new float3(1f, 0.5f, 0.000055f);   // Face 3: normal normalize(-5.5e-5, 0, 1)
            var n1 = math.normalize(math.cross((double3)chainPos[1] - (double3)chainPos[0], (double3)chainPos[2] - (double3)chainPos[0]));
            var n2 = math.normalize(math.cross((double3)chainPos[1] - (double3)chainPos[0], (double3)chainPos[3] - (double3)chainPos[0]));
            var n3 = math.normalize(math.cross((double3)chainPos[4] - (double3)chainPos[0], (double3)chainPos[1] - (double3)chainPos[0]));
            var a1 = math.dot(n1, bisectorN);
            var a2 = math.dot(n2, bisectorN);
            var a3 = math.dot(n3, bisectorN);
            Assert.That(a1 - a2, Is.GreaterThan(0d).And.LessThanOrEqualTo(1e-9d), "Precondition: adjacent alignment gap a1-a2 must lie within 1e-9.");
            Assert.That(a2 - a3, Is.GreaterThan(0d).And.LessThanOrEqualTo(1e-9d), "Precondition: adjacent alignment gap a2-a3 must lie within 1e-9.");
            Assert.That(a1 - a3, Is.GreaterThan(1e-9d), "Precondition: outer alignment gap a1-a3 must exceed 1e-9.");
            using var chainAsc = new NativeArray<int3>(3, Allocator.Temp);
            chainAsc.ElementAt(0) = new int3(0, 4, 1); // Face 3 (weakest align, rejecting height)
            chainAsc.ElementAt(1) = new int3(0, 1, 3); // Face 2 (middle align, passing height)
            chainAsc.ElementAt(2) = new int3(0, 1, 2); // Face 1 (strongest align, passing height)
            using var chainDesc = new NativeArray<int3>(3, Allocator.Temp);
            chainDesc.ElementAt(0) = chainAsc[2];
            chainDesc.ElementAt(1) = chainAsc[1];
            chainDesc.ElementAt(2) = chainAsc[0];
            using var chainDisc = new NativeBitArray(3, Allocator.Temp);
            using var envAsc = new FaQemSurfaceEnvelope(chainPos, chainAsc, chainDisc, double3.zero, 1d, 1d);
            using var envDesc = new FaQemSurfaceEnvelope(chainPos, chainDesc, chainDisc, double3.zero, 1d, 1d);
            var chainQuery = new double3(0.00001d, 0.5d, -0.5d);
            const double chainLimit = 0.5000000002d;
            var ascRes = envAsc.ContainsFacingInwardLimit(chainQuery, bisectorN, chainLimit);
            var descRes = envDesc.ContainsFacingInwardLimit(chainQuery, bisectorN, chainLimit);
            Assert.That(ascRes, Is.True, "Ascending order must not chain Face 3 into Face 1's alignment tie set.");
            Assert.That(descRes, Is.True, "Descending order must exclude Face 3 outside 1e-9 of Face 1.");
        }

        [Test]
        public void ThinShellPairingPropagatesAcrossShiftedInteriorSkinWeightsWithoutPinholes()
        {
            var mesh = CreateCurvedThinShellMesh(gridX: 6, gridY: 6, thickness: 0.0015f, facingInwardAirGap: false);
            try
            {
                var lv = mesh.vertices;
                var ln = mesh.normals;
                var lt = mesh.triangles;
                var cols = 7;
                var half = lv.Length / 2;
                const int blendDim = 2;

                using var positions = new NativeArray<float3>(lv.Length, Allocator.Temp);
                using var normals = new NativeArray<float4>(lv.Length, Allocator.Temp);
                using var nativeTris = new NativeArray<int3>(lt.Length / 3, Allocator.Temp);
                using var discardedV = new NativeBitArray(lv.Length, Allocator.Temp);
                using var discardedT = new NativeBitArray(nativeTris.Length, Allocator.Temp);
                using var containing = new NativeParallelMultiHashMap<int, int>(lt.Length, Allocator.Temp);
                using var blendIndices = new NativeArray<uint>(lv.Length * blendDim, Allocator.Temp);
                using var blendWeights = new NativeArray<float>(lv.Length * blendDim, Allocator.Temp);

                for (var i = 0; i < lv.Length; i++)
                {
                    positions.ElementAt(i) = lv[i];
                    normals.ElementAt(i) = new float4(ln[i], 0f);
                    blendIndices.ElementAt(i * blendDim) = 0u;
                    blendIndices.ElementAt(i * blendDim + 1) = 1u;
                    blendWeights.ElementAt(i * blendDim) = 0.9f;
                    blendWeights.ElementAt(i * blendDim + 1) = 0.1f;
                }

                // Interior pair with shifted PhysBone falloff (TV = 0.55: above 0.35 seed limit, within 0.85 propagation limit).
                var shiftedFront = 3 * cols + 3;
                var shiftedBack = half + shiftedFront;
                blendWeights.ElementAt(shiftedFront * blendDim) = 0.80f;
                blendWeights.ElementAt(shiftedFront * blendDim + 1) = 0.20f;
                blendWeights.ElementAt(shiftedBack * blendDim) = 0.25f;
                blendWeights.ElementAt(shiftedBack * blendDim + 1) = 0.75f;

                // Interior pair weighted to completely disjoint bones (TV = 1.0 > 0.85): must still stay unpaired.
                var disjointFront = 2 * cols + 2;
                var disjointBack = half + disjointFront;
                blendWeights.ElementAt(disjointFront * blendDim) = 1f;
                blendWeights.ElementAt(disjointFront * blendDim + 1) = 0f;
                blendWeights.ElementAt(disjointBack * blendDim) = 0f;
                blendWeights.ElementAt(disjointBack * blendDim + 1) = 1f;

                for (var ti = 0; ti < nativeTris.Length; ti++)
                {
                    var t = new int3(lt[ti * 3], lt[ti * 3 + 1], lt[ti * 3 + 2]);
                    nativeTris.ElementAt(ti) = t;
                    containing.Add(t.x, ti); containing.Add(t.y, ti); containing.Add(t.z, ti);
                }

                var bounds = mesh.bounds;
                using var pairs = new FaQemThinShellPairs(
                    positions, normals, nativeTris, discardedV, discardedT, containing,
                    (double3)(float3)bounds.center, math.length((double3)(float3)bounds.size), enabled: true,
                    blendIndices, blendWeights);

                Assert.That(pairs.HasPairs, Is.True);
                Assert.That(pairs.Twin[shiftedFront], Is.EqualTo(shiftedBack),
                    "Topological propagation must pair interior cloth vertices with slightly shifted PhysBone falloff instead of punching a pinhole.");
                Assert.That(pairs.Twin[shiftedBack], Is.EqualTo(shiftedFront));
                Assert.That(pairs.Side[disjointFront], Is.EqualTo(FaQemThinShellPairs.SideUnpaired),
                    "Topological propagation must still reject completely disjoint bone weights (TV = 1.0).");
                Assert.That(pairs.Side[disjointBack], Is.EqualTo(FaQemThinShellPairs.SideUnpaired));
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ThinShellPreventsPairedWallCrossingAndSolidifiedRimPokeThrough(bool allowWeldedSeamCollapse)
        {
            var source = CreateSolidifiedRuffleWithRimUvSeamMesh(gridX: 12, gridY: 6, thickness: 0.0006f, out var rimStartIndex);
            var output = new Mesh { name = "SimplifiedSolidifiedRuffle" };
            try
            {
                // First verify that FaQemThinShellPairs pairs the walls and tags the UV-split solidified rim vertices.
                {
                    var sv = source.vertices;
                    var sn = source.normals;
                    var st = source.triangles;
                    using var positions = new NativeArray<float3>(sv.Length, Allocator.Temp);
                    using var normals = new NativeArray<float4>(sv.Length, Allocator.Temp);
                    using var nativeTris = new NativeArray<int3>(st.Length / 3, Allocator.Temp);
                    using var discardedV = new NativeBitArray(sv.Length, Allocator.Temp);
                    using var discardedT = new NativeBitArray(nativeTris.Length, Allocator.Temp);
                    using var containing = new NativeParallelMultiHashMap<int, int>(st.Length, Allocator.Temp);
                    for (var i = 0; i < sv.Length; i++)
                    {
                        positions.ElementAt(i) = sv[i];
                        normals.ElementAt(i) = new float4(sn[i], 0f);
                    }
                    for (var ti = 0; ti < nativeTris.Length; ti++)
                    {
                        var t = new int3(st[ti * 3], st[ti * 3 + 1], st[ti * 3 + 2]);
                        nativeTris.ElementAt(ti) = t;
                        containing.Add(t.x, ti); containing.Add(t.y, ti); containing.Add(t.z, ti);
                    }
                    var bounds = source.bounds;
                    using var pairs = new FaQemThinShellPairs(
                        positions, normals, nativeTris, discardedV, discardedT, containing,
                        (double3)(float3)bounds.center, math.length((double3)(float3)bounds.size), enabled: true);

                    Assert.That(pairs.HasPairs, Is.True, "Double-walled ruffle must detect thin-shell pairs.");
                    var cols = 13;
                    var sideVerts = cols * 7;
                    var taggedBackRimVerts = 0;
                    for (var v = sideVerts; v < sideVerts + cols; v++)
                    {
                        if (pairs.Side[v] == FaQemThinShellPairs.SideUnpaired && math.isfinite(pairs.UnpairedThickness[v]))
                            taggedBackRimVerts++;
                    }
                    Assert.That(taggedBackRimVerts, Is.GreaterThan(0),
                        "Smooth-normal unpaired back-rim vertices must receive local UnpairedThickness.");

                    var taggedFrontRimCapVerts = 0;
                    for (var v = rimStartIndex; v < sv.Length; v++)
                    {
                        if (pairs.Side[v] == FaQemThinShellPairs.SideUnpaired && math.isfinite(pairs.UnpairedThickness[v]))
                            taggedFrontRimCapVerts++;
                    }
                    Assert.That(taggedFrontRimCapVerts, Is.GreaterThan(0),
                        "UV-seam-split rim-cap vertices incident to paired walls must receive local UnpairedThickness.");
                }

                // Simplify aggressively with a loose normalized surface deviation (0.008 * ~0.28 m diagonal
                // = ~2.2 mm, much looser than the 0.6 mm wall thickness).
                var options = MeshSimplifierOptions.ConservativeAvatar;
                options.FaQem.MaxSurfaceDeviation = 0.008f;
                options.FaQem.AllowWeldedSeamCollapse = allowWeldedSeamCollapse;
                var sourceTriCount = source.triangles.Length / 3;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = sourceTriCount * 2 / 5,
                };

                MeshSimplifier.Simplify(source, target, options, output);

                var outVerts = output.vertices;
                var outTris = output.triangles;
                var outTriCount = outTris.Length / 3;
                Assert.That(outTriCount, Is.LessThan(sourceTriCount), "Ruffle should still simplify cleanly.");

                // Collect front-wall (+Z), back-wall (-Z), and rim-cap triangles.
                var frontTris = new List<(double3 a, double3 b, double3 c, int3 idx)>();
                var backTris = new List<(double3 a, double3 b, double3 c, int3 idx)>();
                var capTris = new List<(double3 a, double3 b, double3 c, int3 idx)>();
                for (var t = 0; t < outTris.Length; t += 3)
                {
                    var idx = new int3(outTris[t], outTris[t + 1], outTris[t + 2]);
                    double3 a = (float3)outVerts[idx.x];
                    double3 b = (float3)outVerts[idx.y];
                    double3 c = (float3)outVerts[idx.z];
                    var n = math.cross(b - a, c - a);
                    var len = math.length(n);
                    if (len <= 1e-12d) continue;
                    var nz = n.z / len;
                    if (nz > 0.25d) frontTris.Add((a, b, c, idx));
                    else if (nz < -0.25d) backTris.Add((a, b, c, idx));
                    else capTris.Add((a, b, c, idx));
                }

                Assert.That(frontTris.Count, Is.GreaterThan(0));
                Assert.That(backTris.Count, Is.GreaterThan(0));

                // Check that at every sampled (x, y) covered by both walls (all output vertices, centroids,
                // and a dense XY grid across the ruffle), the front wall stays strictly in front of the back wall.
                var overlapSamples = 0;
                var crossingCount = 0;
                var minSeparation = double.PositiveInfinity;
                void CheckPoint(double x, double y)
                {
                    var hasFront = TryEvaluateMinZOnTriangles(x, y, frontTris, out var minFrontZ);
                    var hasBack = TryEvaluateMaxZOnTriangles(x, y, backTris, out var maxBackZ);
                    if (!hasFront || !hasBack) return;
                    overlapSamples++;
                    var sep = minFrontZ - maxBackZ;
                    if (sep < minSeparation) minSeparation = sep;
                    if (sep <= 0d) crossingCount++;
                }

                for (var i = 0; i < outVerts.Length; i++) CheckPoint(outVerts[i].x, outVerts[i].y);
                for (var i = 0; i < frontTris.Count; i++)
                {
                    var tri = frontTris[i];
                    CheckPoint((tri.a.x + tri.b.x + tri.c.x) / 3d, (tri.a.y + tri.b.y + tri.c.y) / 3d);
                }
                for (var i = 0; i < backTris.Count; i++)
                {
                    var tri = backTris[i];
                    CheckPoint((tri.a.x + tri.b.x + tri.c.x) / 3d, (tri.a.y + tri.b.y + tri.c.y) / 3d);
                }
                for (var gy = 1; gy < 20; gy++)
                for (var gx = 1; gx < 40; gx++)
                {
                    CheckPoint(gx / 40d * 0.24d, gy / 20d * 0.14d);
                }

                Assert.That(overlapSamples, Is.GreaterThan(100),
                    "Ruffle test must verify dense projected front/back wall overlap rather than passing vacuously.");
                Assert.That(crossingCount, Is.EqualTo(0),
                    $"Detected {crossingCount} front/back wall crossings across {overlapSamples} samples (min sep = {minSeparation * 1000d:0.000} mm, weld={allowWeldedSeamCollapse}).");

                // Also verify no rim-cap triangle pierces any non-adjacent front or back wall triangle.
                var capWallCrossings = 0;
                for (var ci = 0; ci < capTris.Count; ci++)
                {
                    var cap = capTris[ci];
                    for (var fi = 0; fi < frontTris.Count; fi++)
                    {
                        if (DoDisjointTrianglesIntersect3D(cap.a, cap.b, cap.c, frontTris[fi].a, frontTris[fi].b, frontTris[fi].c))
                            capWallCrossings++;
                    }
                    for (var bi = 0; bi < backTris.Count; bi++)
                    {
                        if (DoDisjointTrianglesIntersect3D(cap.a, cap.b, cap.c, backTris[bi].a, backTris[bi].b, backTris[bi].c))
                            capWallCrossings++;
                    }
                }
                Assert.That(capWallCrossings, Is.EqualTo(0),
                    $"Detected {capWallCrossings} rim-cap vs wall intersections (weld={allowWeldedSeamCollapse}).");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void WeldedSeamCollapseExecutesOnRuffleUvSeamWithoutWallCrossings()
        {
            // Verify that enabling AllowWeldedSeamCollapse actually collapses vertices on an interior
            // vertical UV seam splitting the ruffle while keeping zero front/back wall crossings.
            var source = CreateSolidifiedRuffleWithRimUvSeamMesh(gridX: 12, gridY: 6, thickness: 0.0006f, out _, addInteriorFrontUvSeam: true);
            var outUnwelded = new Mesh { name = "RuffleUnweldedSeam" };
            var outWelded = new Mesh { name = "RuffleWeldedSeam" };
            try
            {
                var sourceTriCount = source.triangles.Length / 3;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = sourceTriCount / 3,
                };
                var optOff = MeshSimplifierOptions.ConservativeAvatar;
                optOff.FaQem.MaxSurfaceDeviation = 0.008f;
                optOff.FaQem.AllowWeldedSeamCollapse = false;

                var optOn = optOff;
                optOn.FaQem.AllowWeldedSeamCollapse = true;

                MeshSimplifier.Simplify(source, target, optOff, outUnwelded);
                MeshSimplifier.Simplify(source, target, optOn, outWelded);

                static int CountVerticesOnMidX(Mesh m)
                {
                    var verts = m.vertices;
                    var used = new HashSet<int>(m.triangles);
                    var count = 0;
                    foreach (var v in used)
                    {
                        if (Mathf.Abs(verts[v].x - 0.12f) < 2e-3f) count++;
                    }
                    return count;
                }

                var unweldedSeamVerts = CountVerticesOnMidX(outUnwelded);
                var weldedSeamVerts = CountVerticesOnMidX(outWelded);
                Assert.That(weldedSeamVerts, Is.LessThan(unweldedSeamVerts),
                    $"Expected AllowWeldedSeamCollapse=true to collapse vertices along the interior UV seam (welded={weldedSeamVerts}, unwelded={unweldedSeamVerts}).");

                var outVerts = outWelded.vertices;
                var outTris = outWelded.triangles;
                var frontTris = new List<(double3 a, double3 b, double3 c, int3 idx)>();
                var backTris = new List<(double3 a, double3 b, double3 c, int3 idx)>();
                for (var t = 0; t < outTris.Length; t += 3)
                {
                    var idx = new int3(outTris[t], outTris[t + 1], outTris[t + 2]);
                    double3 a = (float3)outVerts[idx.x];
                    double3 b = (float3)outVerts[idx.y];
                    double3 c = (float3)outVerts[idx.z];
                    var n = math.cross(b - a, c - a);
                    var len = math.length(n);
                    if (len <= 1e-12d) continue;
                    var nz = n.z / len;
                    if (nz > 0.25d) frontTris.Add((a, b, c, idx));
                    else if (nz < -0.25d) backTris.Add((a, b, c, idx));
                }
                var overlapSamples = 0;
                var crossings = 0;
                for (var gy = 1; gy < 20; gy++)
                for (var gx = 1; gx < 40; gx++)
                {
                    var x = gx / 40d * 0.24d;
                    var y = gy / 20d * 0.14d;
                    if (TryEvaluateMinZOnTriangles(x, y, frontTris, out var minF) &&
                        TryEvaluateMaxZOnTriangles(x, y, backTris, out var maxB))
                    {
                        overlapSamples++;
                        if (minF <= maxB) crossings++;
                    }
                }
                Assert.That(overlapSamples, Is.GreaterThan(100));
                Assert.That(crossings, Is.EqualTo(0), "Welded seam collapse must not introduce front/back wall crossings.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(outUnwelded);
                Object.DestroyImmediate(outWelded);
            }
        }

        [Test]
        public void UnpairedThinShellGuardRejectsMergedVertexExceedingInwardLimit()
        {
            // P1 #1 regression: A chamfered inward bevel on the unpaired bottom fringe (y = 0) of a
            // flat thin wall (front z >= 0, back z = -h, h = 1 mm):
            //   x=0.08: z=+0.80h, x=0.10 (uA): z=0, x=0.14 (uB): z=0, x=0.16: z=+0.80h.
            // The QEM optimal intersection of the two bevel planes places the collapsed (uA, uB)
            // vertex at (x=0.12, z=-0.80h), while every incident edge midpoint (<= 0.40h inward)
            // and centroid (<= 0.27h inward) passes the 0.48h limit. Checking mergedNorm itself
            // must reject the -0.80h plunge and keep every front-wall vertex >= -0.48h.
            var xs = new[] { 0.00f, 0.04f, 0.08f, 0.10f, 0.14f, 0.16f, 0.20f, 0.24f };
            const int gridY = 6;
            var cols = xs.Length;
            const int rows = gridY + 1;
            var sideVerts = cols * rows;
            const float height = 0.18f;
            const float h = 0.001f;

            var verts = new Vector3[sideVerts * 2];
            var norms = new Vector3[sideVerts * 2];
            var uvs = new Vector2[sideVerts * 2];
            for (var y = 0; y < rows; y++)
            for (var x = 0; x < cols; x++)
            {
                var idx = y * cols + x;
                var fx = xs[x];
                var fy = y / (float)gridY * height;
                var zFront = 0f;
                if (y == 0 && (x == 2 || x == 5)) zFront = 0.80f * h;
                verts[idx] = new Vector3(fx, fy, zFront);
                // Use 90-degree rim normals on row y = 0 so the entire row stays genuinely unpaired
                // (dot with opposite wall = 0 > -0.25) while bordering paired row y = 1.
                norms[idx] = y == 0 ? new Vector3(0f, -1f, 0f) : new Vector3(0f, 0f, 1f);
                uvs[idx] = new Vector2(fx / 0.24f * 0.45f, y / (float)gridY);

                verts[sideVerts + idx] = new Vector3(fx, fy, -h);
                norms[sideVerts + idx] = new Vector3(0f, 0f, -1f);
                uvs[sideVerts + idx] = new Vector2(0.55f + fx / 0.24f * 0.45f, y / (float)gridY);
            }

            var tris = new List<int>((cols - 1) * gridY * 12);
            for (var y = 0; y < gridY; y++)
            for (var x = 0; x < cols - 1; x++)
            {
                var i00 = y * cols + x;
                var i10 = i00 + 1;
                var i01 = i00 + cols;
                var i11 = i01 + 1;
                tris.Add(i00); tris.Add(i10); tris.Add(i01);
                tris.Add(i10); tris.Add(i11); tris.Add(i01);
                tris.Add(sideVerts + i00); tris.Add(sideVerts + i01); tris.Add(sideVerts + i10);
                tris.Add(sideVerts + i10); tris.Add(sideVerts + i01); tris.Add(sideVerts + i11);
            }

            var source = new Mesh { name = "UnpairedInwardVertexTest" };
            var output = new Mesh { name = "UnpairedInwardVertexOut" };
            try
            {
                source.vertices = verts;
                source.normals = norms;
                source.uv = uvs;
                source.triangles = tris.ToArray();
                source.RecalculateBounds();

                var options = MeshSimplifierOptions.ConservativeAvatar;
                options.FaQem.MaxSurfaceDeviation = 0.02f; // Much looser than h = 1 mm
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = tris.Count / 9,
                };
                MeshSimplifier.Simplify(source, target, options, output);

                var outVerts = output.vertices;
                var outTris = output.triangles;
                var frontCount = 0;
                var minFrontZ = float.PositiveInfinity;
                for (var t = 0; t < outTris.Length; t += 3)
                {
                    float3 a = outVerts[outTris[t]];
                    float3 b = outVerts[outTris[t + 1]];
                    float3 c = outVerts[outTris[t + 2]];
                    if (math.cross(b - a, c - a).z <= 0f) continue;
                    frontCount++;
                    minFrontZ = math.min(minFrontZ, math.min(a.z, math.min(b.z, c.z)));
                }
                Assert.That(frontCount, Is.GreaterThan(0));
                Assert.That(minFrontZ, Is.GreaterThanOrEqualTo(-0.48f * h - 1e-5f),
                    $"Unpaired merged vertex plunged to {minFrontZ * 1000f:0.000} mm, exceeding the 0.48h inward limit ({-0.48f * h * 1000f:0.000} mm).");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void PairedThinShellGuardRejectsFlippedDiagonalInteriorCrossing()
        {
            // P1 #3 regression: Opposite diagonals on a paired thin-shell quad can keep positive
            // corner separation h at all 4 vertices while their triangle interiors cross in an X.
            // Build a 4x4 grid (span = 0.20 m -> diagonal ~0.283 m -> maxSeedThick ~1.56 mm,
            // h = 1.2 mm < 1.56 mm so all vertices seed directly!) where the center quad (1,1)-(2,2)
            // has opposite diagonals between Master and Follower, starting separated, with lowered
            // neighbors so collapsing pulls a diagonal corner down unless the intersection guard stops it.
            const int grid = 4;
            const int side = grid + 1;
            const int sideVerts = side * side;
            const float span = 0.20f;
            const float h = 0.0012f;

            var verts = new Vector3[sideVerts * 2];
            var norms = new Vector3[sideVerts * 2];
            var uvs = new Vector2[sideVerts * 2];
            for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                var idx = y * side + x;
                var fx = x / (float)grid * span;
                var fy = y / (float)grid * span;
                // Center quad corners: A=(1,1), B=(2,1), C=(2,2), D=(1,2).
                // Raise B and D to +1.2h, keep A and C at +0.6h -> initially separated at center:
                // Master diag AC mid = +0.6h > Follower diag BD' mid = +0.2h (gap = 0.4h > 0).
                // Lower neighbor (0,1) and (1,0) to -2.5h so collapsing into A pulls A downward.
                var z = 0.6f * h;
                if ((x == 2 && y == 1) || (x == 1 && y == 2)) z = 1.2f * h;
                else if (x == 0 || y == 0) z = -2.5f * h;
                verts[idx] = new Vector3(fx, fy, z);
                norms[idx] = new Vector3(0f, 0f, 1f);
                uvs[idx] = new Vector2(x / (float)grid * 0.45f, y / (float)grid);

                verts[sideVerts + idx] = new Vector3(fx, fy, z - h);
                norms[sideVerts + idx] = new Vector3(0f, 0f, -1f);
                uvs[sideVerts + idx] = new Vector2(0.55f + x / (float)grid * 0.45f, y / (float)grid);
            }

            var tris = new List<int>(grid * grid * 12);
            for (var y = 0; y < grid; y++)
            for (var x = 0; x < grid; x++)
            {
                var i00 = y * side + x;
                var i10 = i00 + 1;
                var i01 = i00 + side;
                var i11 = i01 + 1;
                // Master wall: diagonal i00-i11 (AC) on every cell including center (1,1).
                tris.Add(i00); tris.Add(i10); tris.Add(i11);
                tris.Add(i00); tris.Add(i11); tris.Add(i01);

                // Follower wall: flipped diagonal i10-i01 (BD) on center quad (1,1), matched elsewhere.
                if (x == 1 && y == 1)
                {
                    tris.Add(sideVerts + i00); tris.Add(sideVerts + i01); tris.Add(sideVerts + i10);
                    tris.Add(sideVerts + i10); tris.Add(sideVerts + i01); tris.Add(sideVerts + i11);
                }
                else
                {
                    tris.Add(sideVerts + i00); tris.Add(sideVerts + i11); tris.Add(sideVerts + i10);
                    tris.Add(sideVerts + i00); tris.Add(sideVerts + i01); tris.Add(sideVerts + i11);
                }
            }

            var source = new Mesh { name = "FlippedDiagonalThinShell" };
            var output = new Mesh { name = "FlippedDiagonalThinShellOut" };
            try
            {
                source.vertices = verts;
                source.normals = norms;
                source.uv = uvs;
                source.triangles = tris.ToArray();
                source.RecalculateBounds();

                // Verify that thin-shell pairing actually seeds, pairs all 4 center-quad corners,
                // and leaves the flipped center-quad triangles genuinely unmatched.
                {
                    using var pos = new NativeArray<float3>(verts.Length, Allocator.Temp);
                    using var nrm = new NativeArray<float4>(verts.Length, Allocator.Temp);
                    using var nTris = new NativeArray<int3>(tris.Count / 3, Allocator.Temp);
                    using var dv = new NativeBitArray(verts.Length, Allocator.Temp);
                    using var dt = new NativeBitArray(nTris.Length, Allocator.Temp);
                    using var cont = new NativeParallelMultiHashMap<int, int>(tris.Count, Allocator.Temp);
                    for (var i = 0; i < verts.Length; i++) { pos.ElementAt(i) = verts[i]; nrm.ElementAt(i) = new float4(norms[i], 0f); }
                    for (var ti = 0; ti < nTris.Length; ti++)
                    {
                        var t = new int3(tris[ti * 3], tris[ti * 3 + 1], tris[ti * 3 + 2]);
                        nTris.ElementAt(ti) = t;
                        cont.Add(t.x, ti); cont.Add(t.y, ti); cont.Add(t.z, ti);
                    }
                    var b = source.bounds;
                    using var pairs = new FaQemThinShellPairs(pos, nrm, nTris, dv, dt, cont,
                        (double3)(float3)b.center, math.length((double3)(float3)b.size), enabled: true);
                    Assert.That(pairs.HasPairs, Is.True, "Flipped-diagonal fixture must seed thin-shell pairs.");
                    var centerCorners = new[] { 1 * side + 1, 1 * side + 2, 2 * side + 2, 2 * side + 1 };
                    foreach (var c in centerCorners)
                    {
                        Assert.That(pairs.Twin[c], Is.EqualTo(sideVerts + c), $"Center quad corner {c} must pair with its opposite-wall twin.");
                    }
                    // Verify center Master triangle (A, B, C) has no exact Follower twin (A', B', C').
                    var a = 1 * side + 1; var bv = 1 * side + 2; var cv = 2 * side + 2;
                    var fA = pairs.Twin[a]; var fB = pairs.Twin[bv]; var fC = pairs.Twin[cv];
                    var matchedCenterTri = false;
                    foreach (var fti in cont.GetValuesForKey(fA))
                    {
                        var ft = nTris[fti];
                        if ((ft.x == fA || ft.y == fA || ft.z == fA) &&
                            (ft.x == fB || ft.y == fB || ft.z == fB) &&
                            (ft.x == fC || ft.y == fC || ft.z == fC))
                            matchedCenterTri = true;
                    }
                    Assert.That(matchedCenterTri, Is.False, "Center quad diagonals must genuinely differ between Master and Follower.");
                }

                var options = MeshSimplifierOptions.ConservativeAvatar;
                options.FaQem.MaxSurfaceDeviation = 0.05f;
                options.FaQem.AllowWeldedSeamCollapse = false;
                var sourceTriCount = tris.Count / 3;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = sourceTriCount / 2,
                };
                MeshSimplifier.Simplify(source, target, options, output);

                var outVerts = output.vertices;
                var outTris = output.triangles;
                Assert.That(outTris.Length / 3, Is.LessThan(sourceTriCount), "Fixture must perform actual simplification collapses.");

                var frontTris = new List<(double3 a, double3 b, double3 c)>();
                var backTris = new List<(double3 a, double3 b, double3 c)>();
                for (var t = 0; t < outTris.Length; t += 3)
                {
                    double3 a = (float3)outVerts[outTris[t]];
                    double3 b = (float3)outVerts[outTris[t + 1]];
                    double3 c = (float3)outVerts[outTris[t + 2]];
                    if (math.cross(b - a, c - a).z >= 0d) frontTris.Add((a, b, c));
                    else backTris.Add((a, b, c));
                }

                var intersections = 0;
                for (var fi = 0; fi < frontTris.Count; fi++)
                for (var bi = 0; bi < backTris.Count; bi++)
                {
                    if (DoDisjointTrianglesIntersect3D(
                        frontTris[fi].a, frontTris[fi].b, frontTris[fi].c,
                        backTris[bi].a, backTris[bi].b, backTris[bi].c))
                        intersections++;
                }
                Assert.That(intersections, Is.EqualTo(0),
                    $"Unmatched paired wall triangulation introduced {intersections} 3D front/back triangle intersections.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void PairedThinShellGuardRejectsMixedUnpairedFlippedDiagonalCrossing()
        {
            // Follow-up P1 #1 regression: Square ABCD with opposite diagonals (Master AC, Follower BD)
            // where A and C are paired while B and D are unpaired fringe vertices (90-deg rim normals).
            // All surrounding fully paired triangles match, so only mixed paired/unpaired wall triangles
            // trigger the intersection fallback. Verify zero front/back 3D intersections after simplification.
            const int grid = 4;
            const int side = grid + 1;
            const int sideVerts = side * side;
            const float span = 0.20f;
            const float h = 0.0012f;

            var verts = new Vector3[sideVerts * 2];
            var norms = new Vector3[sideVerts * 2];
            var uvs = new Vector2[sideVerts * 2];
            for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                var idx = y * side + x;
                var fx = x / (float)grid * span;
                var fy = y / (float)grid * span;
                var isBD = (x == 2 && y == 1) || (x == 1 && y == 2);
                var z = 0.6f * h;
                if (isBD) z = 1.2f * h;
                else if (x == 0 || y == 0) z = -2.5f * h;
                verts[idx] = new Vector3(fx, fy, z);
                // Force B and D unpaired via perpendicular rim normals while keeping A, C, and neighbors paired.
                norms[idx] = isBD ? new Vector3(0f, 1f, 0f) : new Vector3(0f, 0f, 1f);
                uvs[idx] = new Vector2(x / (float)grid * 0.45f, y / (float)grid);

                verts[sideVerts + idx] = new Vector3(fx, fy, z - h);
                norms[sideVerts + idx] = isBD ? new Vector3(0f, 1f, 0f) : new Vector3(0f, 0f, -1f);
                uvs[sideVerts + idx] = new Vector2(0.55f + x / (float)grid * 0.45f, y / (float)grid);
            }

            var tris = new List<int>(grid * grid * 12);
            for (var y = 0; y < grid; y++)
            for (var x = 0; x < grid; x++)
            {
                var i00 = y * side + x;
                var i10 = i00 + 1;
                var i01 = i00 + side;
                var i11 = i01 + 1;
                tris.Add(i00); tris.Add(i10); tris.Add(i11);
                tris.Add(i00); tris.Add(i11); tris.Add(i01);

                if (x == 1 && y == 1)
                {
                    tris.Add(sideVerts + i00); tris.Add(sideVerts + i01); tris.Add(sideVerts + i10);
                    tris.Add(sideVerts + i10); tris.Add(sideVerts + i01); tris.Add(sideVerts + i11);
                }
                else
                {
                    tris.Add(sideVerts + i00); tris.Add(sideVerts + i11); tris.Add(sideVerts + i10);
                    tris.Add(sideVerts + i00); tris.Add(sideVerts + i01); tris.Add(sideVerts + i11);
                }
            }

            var source = new Mesh { name = "MixedUnpairedFlippedDiagonal" };
            var output = new Mesh { name = "MixedUnpairedFlippedDiagonalOut" };
            try
            {
                source.vertices = verts;
                source.normals = norms;
                source.uv = uvs;
                source.triangles = tris.ToArray();
                source.RecalculateBounds();

                // Verify A and C are paired while B and D are unpaired.
                {
                    using var pos = new NativeArray<float3>(verts.Length, Allocator.Temp);
                    using var nrm = new NativeArray<float4>(verts.Length, Allocator.Temp);
                    using var nTris = new NativeArray<int3>(tris.Count / 3, Allocator.Temp);
                    using var dv = new NativeBitArray(verts.Length, Allocator.Temp);
                    using var dt = new NativeBitArray(nTris.Length, Allocator.Temp);
                    using var cont = new NativeParallelMultiHashMap<int, int>(tris.Count, Allocator.Temp);
                    for (var i = 0; i < verts.Length; i++) { pos.ElementAt(i) = verts[i]; nrm.ElementAt(i) = new float4(norms[i], 0f); }
                    for (var ti = 0; ti < nTris.Length; ti++)
                    {
                        var t = new int3(tris[ti * 3], tris[ti * 3 + 1], tris[ti * 3 + 2]);
                        nTris.ElementAt(ti) = t;
                        cont.Add(t.x, ti); cont.Add(t.y, ti); cont.Add(t.z, ti);
                    }
                    var b = source.bounds;
                    using var pairs = new FaQemThinShellPairs(pos, nrm, nTris, dv, dt, cont,
                        (double3)(float3)b.center, math.length((double3)(float3)b.size), enabled: true);
                    Assert.That(pairs.HasPairs, Is.True);
                    Assert.That(pairs.Twin[1 * side + 1], Is.EqualTo(sideVerts + 1 * side + 1), "Corner A must be paired.");
                    Assert.That(pairs.Twin[2 * side + 2], Is.EqualTo(sideVerts + 2 * side + 2), "Corner C must be paired.");
                    Assert.That(pairs.Side[1 * side + 2], Is.EqualTo(FaQemThinShellPairs.SideUnpaired), "Corner B must be unpaired.");
                    Assert.That(pairs.Side[2 * side + 1], Is.EqualTo(FaQemThinShellPairs.SideUnpaired), "Corner D must be unpaired.");
                }

                var options = MeshSimplifierOptions.ConservativeAvatar;
                options.FaQem.MaxSurfaceDeviation = 0.05f;
                var sourceTriCount = tris.Count / 3;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = sourceTriCount / 2,
                };
                MeshSimplifier.Simplify(source, target, options, output);

                var outVerts = output.vertices;
                var outTris = output.triangles;
                Assert.That(outTris.Length / 3, Is.LessThan(sourceTriCount));

                var frontTris = new List<(double3 a, double3 b, double3 c)>();
                var backTris = new List<(double3 a, double3 b, double3 c)>();
                for (var t = 0; t < outTris.Length; t += 3)
                {
                    double3 a = (float3)outVerts[outTris[t]];
                    double3 b = (float3)outVerts[outTris[t + 1]];
                    double3 c = (float3)outVerts[outTris[t + 2]];
                    if (math.cross(b - a, c - a).z >= 0d) frontTris.Add((a, b, c));
                    else backTris.Add((a, b, c));
                }
                var intersections = 0;
                for (var fi = 0; fi < frontTris.Count; fi++)
                for (var bi = 0; bi < backTris.Count; bi++)
                {
                    if (DoDisjointTrianglesIntersect3D(
                        frontTris[fi].a, frontTris[fi].b, frontTris[fi].c,
                        backTris[bi].a, backTris[bi].b, backTris[bi].c))
                        intersections++;
                }
                Assert.That(intersections, Is.EqualTo(0),
                    $"Mixed paired/unpaired flipped-diagonal quad introduced {intersections} 3D front/back intersections.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void ThinShellFringeHashFindsWidePropagatedRimRegardlessOfTranslation()
        {
            // P2 #4 regression: Propagated wall thickness can exceed the spatial hash cell width
            // (0.0055 * scale) so 1.5 * h spans multiple cells. Verify UV-seam rim tagging finds
            // the opposite wall across translations regardless of hash-cell boundaries.
            const int gridX = 8;
            const int gridY = 6;
            const int cols = gridX + 1;
            const int rows = gridY + 1;
            const int sideVerts = cols * rows;
            const float width = 0.25f;
            const float height = 0.20f;

            var translations = new[]
            {
                Vector3.zero,
                new Vector3(0.0027f, 0.0019f, 0.0031f),
                new Vector3(-0.0053f, 0.0041f, -0.0022f),
            };
            var baselineTagged = -1;
            for (var ti = 0; ti < translations.Length; ti++)
            {
                var shift = translations[ti];
                var verts = new List<Vector3>(sideVerts * 2 + cols);
                var norms = new List<Vector3>(sideVerts * 2 + cols);
                for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                {
                    var u = x / (float)gridX;
                    var v = y / (float)gridY;
                    // Taper thickness smoothly from 0.0012 m (seeded, < 0.0055 * 0.32 = 0.00176)
                    // at x = 0 to 0.0040 m (propagated, > 2.2 hash cells; 1.5*h = 0.006 m > 3 cells!) at x = gridX.
                    var h = Mathf.Lerp(0.0012f, 0.0040f, u);
                    verts.Add(new Vector3(u * width, v * height, 0f) + shift);
                    norms.Add(new Vector3(0f, 0f, 1f));
                }
                for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                {
                    var u = x / (float)gridX;
                    var v = y / (float)gridY;
                    var h = Mathf.Lerp(0.0012f, 0.0040f, u);
                    verts.Add(new Vector3(u * width, v * height, -h) + shift);
                    // Make top row y = gridY 90-degree smooth-rim unpaired at the wide end so Case B
                    // multi-cell spatial hash must find the front wall across multiple hash cells.
                    norms.Add(y == gridY ? new Vector3(0f, 1f, 0f) : new Vector3(0f, 0f, -1f));
                }

                var tris = new List<int>(gridX * gridY * 12);
                for (var y = 0; y < gridY; y++)
                for (var x = 0; x < gridX; x++)
                {
                    var i00 = y * cols + x;
                    var i10 = i00 + 1;
                    var i01 = i00 + cols;
                    var i11 = i01 + 1;
                    tris.Add(i00); tris.Add(i10); tris.Add(i01);
                    tris.Add(i10); tris.Add(i11); tris.Add(i01);
                    tris.Add(sideVerts + i00); tris.Add(sideVerts + i01); tris.Add(sideVerts + i10);
                    tris.Add(sideVerts + i10); tris.Add(sideVerts + i01); tris.Add(sideVerts + i11);
                }

                var mesh = new Mesh { name = $"TranslatedWideShell_{ti}" };
                try
                {
                    mesh.SetVertices(verts);
                    mesh.SetNormals(norms);
                    mesh.SetTriangles(tris, 0);
                    mesh.RecalculateBounds();
                    using var positions = new NativeArray<float3>(verts.Count, Allocator.Temp);
                    using var normals = new NativeArray<float4>(verts.Count, Allocator.Temp);
                    using var nativeTris = new NativeArray<int3>(tris.Count / 3, Allocator.Temp);
                    using var discardedV = new NativeBitArray(verts.Count, Allocator.Temp);
                    using var discardedT = new NativeBitArray(nativeTris.Length, Allocator.Temp);
                    using var containing = new NativeParallelMultiHashMap<int, int>(tris.Count, Allocator.Temp);
                    for (var i = 0; i < verts.Count; i++)
                    {
                        positions.ElementAt(i) = verts[i];
                        normals.ElementAt(i) = new float4(norms[i], 0f);
                    }
                    for (var k = 0; k < nativeTris.Length; k++)
                    {
                        var t = new int3(tris[k * 3], tris[k * 3 + 1], tris[k * 3 + 2]);
                        nativeTris.ElementAt(k) = t;
                        containing.Add(t.x, k); containing.Add(t.y, k); containing.Add(t.z, k);
                    }
                    var bounds = mesh.bounds;
                    using var pairs = new FaQemThinShellPairs(
                        positions, normals, nativeTris, discardedV, discardedT, containing,
                        (double3)(float3)bounds.center, math.length((double3)(float3)bounds.size), enabled: true);

                    Assert.That(pairs.HasPairs, Is.True);
                    // Thick-end unpaired back-row vertex (x = gridX, y = gridY) is > 2 hash cells from the front wall.
                    var thickBackTop = sideVerts + gridY * cols + gridX;
                    Assert.That(pairs.Side[thickBackTop], Is.EqualTo(FaQemThinShellPairs.SideUnpaired));
                    Assert.That(math.isfinite(pairs.UnpairedThickness[thickBackTop]), Is.True,
                        $"Wide propagated rim vertex must receive UnpairedThickness across multi-cell spatial search (shift #{ti}).");

                    var tagged = 0;
                    for (var v = 0; v < verts.Count; v++)
                        if (pairs.Side[v] == FaQemThinShellPairs.SideUnpaired && math.isfinite(pairs.UnpairedThickness[v])) tagged++;
                    if (baselineTagged < 0) baselineTagged = tagged;
                    else Assert.That(tagged, Is.EqualTo(baselineTagged), "Fringe tagging count must be translation-invariant.");
                }
                finally
                {
                    Object.DestroyImmediate(mesh);
                }
            }
        }

        [Test]
        public void ThinShellGuardsAreScaleInvariantOnMillimeterMesh()
        {
            // P2 #6 regression: Scaling a double-walled ruffle down by 1e-3 produces world squared
            // cross-products ~1e-26 (below 1e-24). Normalized star checks must behave identically.
            const float tinyScale = 1e-3f;
            var normal = CreateSolidifiedRuffleWithRimUvSeamMesh(gridX: 10, gridY: 5, thickness: 0.0006f, out _);
            var tiny = Object.Instantiate(normal);
            var outNormal = new Mesh { name = "ScaleInvariantNormalOut" };
            var outTiny = new Mesh { name = "ScaleInvariantTinyOut" };
            try
            {
                var tv = tiny.vertices;
                for (var i = 0; i < tv.Length; i++) tv[i] *= tinyScale;
                tiny.vertices = tv;
                tiny.RecalculateBounds();

                var options = MeshSimplifierOptions.ConservativeAvatar;
                options.FaQem.MaxSurfaceDeviation = 0.008f;
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = (normal.triangles.Length / 3) * 2 / 5,
                };
                MeshSimplifier.Simplify(normal, target, options, outNormal);
                MeshSimplifier.Simplify(tiny, target, options, outTiny);

                var normalCount = outNormal.triangles.Length / 3;
                var tinyCount = outTiny.triangles.Length / 3;
                Assert.That(math.abs(tinyCount - normalCount), Is.LessThanOrEqualTo(6),
                    $"Scaled ruffle should simplify consistently (normal={normalCount}, tiny={tinyCount}).");

                var outVerts = outTiny.vertices;
                var outTris = outTiny.triangles;
                var frontTris = new List<(double3 a, double3 b, double3 c, int3 idx)>();
                var backTris = new List<(double3 a, double3 b, double3 c, int3 idx)>();
                for (var t = 0; t < outTris.Length; t += 3)
                {
                    var idx = new int3(outTris[t], outTris[t + 1], outTris[t + 2]);
                    double3 a = (float3)outVerts[idx.x];
                    double3 b = (float3)outVerts[idx.y];
                    double3 c = (float3)outVerts[idx.z];
                    var n = math.cross(b - a, c - a);
                    var len = math.length(n);
                    if (len <= 1e-20d) continue;
                    var nz = n.z / len;
                    if (nz > 0.25d) frontTris.Add((a, b, c, idx));
                    else if (nz < -0.25d) backTris.Add((a, b, c, idx));
                }
                var overlap = 0;
                var crossings = 0;
                for (var gy = 1; gy < 16; gy++)
                for (var gx = 1; gx < 32; gx++)
                {
                    var x = gx / 32d * 0.24d * tinyScale;
                    var y = gy / 16d * 0.14d * tinyScale;
                    if (TryEvaluateMinZOnTriangles(x, y, frontTris, out var minF) &&
                        TryEvaluateMaxZOnTriangles(x, y, backTris, out var maxB))
                    {
                        overlap++;
                        if (minF <= maxB) crossings++;
                    }
                }
                Assert.That(overlap, Is.GreaterThan(50));
                Assert.That(crossings, Is.EqualTo(0), "Tiny scaled ruffle must retain zero front/back crossings.");
            }
            finally
            {
                Object.DestroyImmediate(normal);
                Object.DestroyImmediate(tiny);
                Object.DestroyImmediate(outNormal);
                Object.DestroyImmediate(outTiny);
            }
        }

        private static Mesh CreateSolidifiedRuffleWithRimUvSeamMesh(int gridX, int gridY, float thickness, out int rimStartIndex, bool addInteriorFrontUvSeam = false)
        {
            // Rippled double-walled cloth heightfield z(x, y) with steep pleats and a Blender-style
            // solidified closed bottom rim (y = 0) split across a UV seam along the rim corners.
            var cols = gridX + 1;
            var rows = gridY + 1;
            var sideVerts = cols * rows;
            const float width = 0.24f;
            const float height = 0.14f;
            const float amplitude = 0.012f;
            const float waves = 3f;

            var verts = new List<Vector3>(sideVerts * 2 + cols * 2);
            var norms = new List<Vector3>(sideVerts * 2 + cols * 2);
            var uvs = new List<Vector2>(sideVerts * 2 + cols * 2);

            static void EvalSurface(float u, float v, float thickness, out Vector3 front, out Vector3 back, out Vector3 frontN)
            {
                var x = u * width;
                var y = v * height;
                var phase = u * Mathf.PI * 2f * waves;
                var amp = amplitude * (1f - 0.35f * v);
                var z = amp * Mathf.Sin(phase);
                var dzdx = amp * Mathf.Cos(phase) * (Mathf.PI * 2f * waves / width);
                var dzdy = -amplitude * 0.35f / height * Mathf.Sin(phase);
                frontN = new Vector3(-dzdx, -dzdy, 1f).normalized;
                front = new Vector3(x, y, z) + frontN * (thickness * 0.5f);
                back = new Vector3(x, y, z) - frontN * (thickness * 0.5f);
            }

            // Front wall: [0 .. sideVerts - 1]
            for (var y = 0; y < rows; y++)
            for (var x = 0; x < cols; x++)
            {
                var u = x / (float)gridX;
                var v = y / (float)gridY;
                EvalSurface(u, v, thickness, out var front, out _, out var frontN);
                verts.Add(front);
                norms.Add(frontN);
                uvs.Add(new Vector2(u * 0.45f, v));
            }
            // Back wall: [sideVerts .. 2*sideVerts - 1]
            // Even columns on row y = 0 keep back-wall normals (paired with front wall so rim-cap copies
            // are directly incident to paired vertices); odd columns receive 90-degree rim normals
            // (matching Blender Solidify Fill Rim, leaving them unpaired right next to the paired wall).
            // When addInteriorFrontUvSeam is true, the opposing back column at x = gridX / 2 also uses
            // a rim-tilted normal so the vertical front UV seam stays unpaired and eligible for
            // AllowWeldedSeamCollapse while still receiving UnpairedThickness from adjacent paired walls.
            var seamCol = gridX / 2;
            for (var y = 0; y < rows; y++)
            for (var x = 0; x < cols; x++)
            {
                var u = x / (float)gridX;
                var v = y / (float)gridY;
                EvalSurface(u, v, thickness, out _, out var back, out var frontN);
                verts.Add(back);
                var forceBackUnpaired = (y == 0 && (x & 1) == 1) || (addInteriorFrontUvSeam && x == seamCol);
                norms.Add(forceBackUnpaired ? new Vector3(0f, -1f, 0f) : -frontN);
                uvs.Add(new Vector2(0.55f + u * 0.45f, v));
            }

            // Solidified bottom rim (y = 0) with UV seam split on the front rim row (separate UV island)
            // while sharing the back rim row directly with the back wall (mirrors Blender Solidify Fill Rim).
            rimStartIndex = verts.Count;
            for (var x = 0; x < cols; x++)
            {
                var u = x / (float)gridX;
                EvalSurface(u, 0f, thickness, out var front, out _, out _);
                verts.Add(front);
                norms.Add(new Vector3(0f, -1f, 0f));
                uvs.Add(new Vector2(u * 0.45f, -0.1f));
            }

            // Optional vertical UV seam down x = gridX / 2 on the front wall to test welded seam-group collapse.
            var frontSeamDupStart = verts.Count;
            if (addInteriorFrontUvSeam)
            {
                for (var y = 0; y < rows; y++)
                {
                    var u = seamCol / (float)gridX;
                    var v = y / (float)gridY;
                    EvalSurface(u, v, thickness, out var front, out _, out var frontN);
                    verts.Add(front);
                    norms.Add(frontN);
                    uvs.Add(new Vector2(0.25f + u * 0.2f, v + 0.05f));
                }
            }

            var tris = new List<int>(gridX * gridY * 12 + gridX * 6);
            for (var y = 0; y < gridY; y++)
            for (var x = 0; x < gridX; x++)
            {
                var i00 = y * cols + x;
                var i10 = i00 + 1;
                var i01 = i00 + cols;
                var i11 = i01 + 1;
                var f00 = addInteriorFrontUvSeam && x >= seamCol && x == seamCol ? frontSeamDupStart + y : i00;
                var f01 = addInteriorFrontUvSeam && x >= seamCol && x == seamCol ? frontSeamDupStart + y + 1 : i01;
                // Front wall (+Z)
                tris.Add(f00); tris.Add(i10); tris.Add(f01);
                tris.Add(i10); tris.Add(i11); tris.Add(f01);
                // Back wall (-Z)
                tris.Add(sideVerts + i00); tris.Add(sideVerts + i01); tris.Add(sideVerts + i10);
                tris.Add(sideVerts + i10); tris.Add(sideVerts + i01); tris.Add(sideVerts + i11);
            }
            // Bottom rim cap bridging rimStartIndex (coincident with front y=0 across UV seam) to back y=0.
            for (var x = 0; x < gridX; x++)
            {
                var rf0 = rimStartIndex + x;
                var rf1 = rf0 + 1;
                var rb0 = sideVerts + x;
                var rb1 = rb0 + 1;
                tris.Add(rf0); tris.Add(rb0); tris.Add(rf1);
                tris.Add(rf1); tris.Add(rb0); tris.Add(rb1);
            }

            var mesh = new Mesh { name = "SolidifiedRuffleWithRimUvSeam" };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static bool TryEvaluateMinZOnTriangles(double x, double y, List<(double3 a, double3 b, double3 c, int3 idx)> tris, out double minZ)
        {
            minZ = double.PositiveInfinity;
            var found = false;
            for (var i = 0; i < tris.Count; i++)
            {
                if (TryInterpolateZInTriangleXy(x, y, tris[i].a, tris[i].b, tris[i].c, out var z))
                {
                    if (z < minZ) minZ = z;
                    found = true;
                }
            }
            return found;
        }

        private static bool TryEvaluateMaxZOnTriangles(double x, double y, List<(double3 a, double3 b, double3 c, int3 idx)> tris, out double maxZ)
        {
            maxZ = double.NegativeInfinity;
            var found = false;
            for (var i = 0; i < tris.Count; i++)
            {
                if (TryInterpolateZInTriangleXy(x, y, tris[i].a, tris[i].b, tris[i].c, out var z))
                {
                    if (z > maxZ) maxZ = z;
                    found = true;
                }
            }
            return found;
        }

        private static bool DoDisjointTrianglesIntersect3D(double3 a0, double3 a1, double3 a2, double3 b0, double3 b1, double3 b2)
        {
            const double coincidentSq = 1e-10d;
            static bool Coincident(double3 u, double3 v) => math.lengthsq(u - v) <= coincidentSq;

            var minA = math.min(a0, math.min(a1, a2));
            var maxA = math.max(a0, math.max(a1, a2));
            var minB = math.min(b0, math.min(b1, b2));
            var maxB = math.max(b0, math.max(b1, b2));
            if (math.any(maxA < minB - 1e-12d) || math.any(maxB < minA - 1e-12d)) return false;

            var na = math.cross(a1 - a0, a2 - a0);
            var na2 = math.lengthsq(na);
            var nb = math.cross(b1 - b0, b2 - b0);
            var nb2 = math.lengthsq(nb);
            if (na2 <= 1e-24d || nb2 <= 1e-24d) return false;

            var nbLen = math.sqrt(nb2);
            var da0 = math.dot(a0 - b0, nb);
            var da1 = math.dot(a1 - b0, nb);
            var da2 = math.dot(a2 - b0, nb);
            var planeEpsB = 1e-10d * nbLen;
            if ((da0 > planeEpsB && da1 > planeEpsB && da2 > planeEpsB) ||
                (da0 < -planeEpsB && da1 < -planeEpsB && da2 < -planeEpsB))
                return false;

            // Coplanar positive-area overlap check via 2D SAT (allows touching at shared corners/edges).
            if (math.abs(da0) <= planeEpsB && math.abs(da1) <= planeEpsB && math.abs(da2) <= planeEpsB)
            {
                var an = math.abs(nb);
                double2 Proj(double3 p)
                    => an.x >= an.y && an.x >= an.z ? new double2(p.y, p.z) :
                       an.y >= an.z ? new double2(p.x, p.z) : new double2(p.x, p.y);
                var pa0 = Proj(a0); var pa1 = Proj(a1); var pa2 = Proj(a2);
                var pb0 = Proj(b0); var pb1 = Proj(b1); var pb2 = Proj(b2);
                static bool SepAxis(double2 e, double2 x0, double2 x1, double2 x2, double2 y0, double2 y1, double2 y2)
                {
                    var l2 = math.lengthsq(e);
                    if (l2 <= 1e-24d) return false;
                    var inv = math.rsqrt(l2);
                    var ax = new double2(-e.y * inv, e.x * inv);
                    var minX = math.min(math.dot(x0, ax), math.min(math.dot(x1, ax), math.dot(x2, ax)));
                    var maxX = math.max(math.dot(x0, ax), math.max(math.dot(x1, ax), math.dot(x2, ax)));
                    var minY = math.min(math.dot(y0, ax), math.min(math.dot(y1, ax), math.dot(y2, ax)));
                    var maxY = math.max(math.dot(y0, ax), math.max(math.dot(y1, ax), math.dot(y2, ax)));
                    return maxX <= minY + 1e-8d || maxY <= minX + 1e-8d;
                }
                return !(SepAxis(pa1 - pa0, pa0, pa1, pa2, pb0, pb1, pb2) ||
                         SepAxis(pa2 - pa1, pa0, pa1, pa2, pb0, pb1, pb2) ||
                         SepAxis(pa0 - pa2, pa0, pa1, pa2, pb0, pb1, pb2) ||
                         SepAxis(pb1 - pb0, pa0, pa1, pa2, pb0, pb1, pb2) ||
                         SepAxis(pb2 - pb1, pa0, pa1, pa2, pb0, pb1, pb2) ||
                         SepAxis(pb0 - pb2, pa0, pa1, pa2, pb0, pb1, pb2));
            }

            // Non-coplanar: check each edge whose endpoints are not shared with the other triangle.
            static bool SegHitsTri(double3 p, double3 q, double3 t0, double3 t1, double3 t2, double3 n, double n2)
            {
                if (Coincident(p, t0) || Coincident(p, t1) || Coincident(p, t2) ||
                    Coincident(q, t0) || Coincident(q, t1) || Coincident(q, t2))
                    return false;
                var dp = math.dot(p - t0, n);
                var dq = math.dot(q - t0, n);
                if ((dp > 0d && dq > 0d) || (dp < 0d && dq < 0d)) return false;
                var denom = dp - dq;
                if (math.abs(denom) <= 1e-20d) return false;
                var t = dp / denom;
                if (t < -1e-9d || t > 1d + 1e-9d) return false;
                var hit = p + math.saturate(t) * (q - p);
                var ap = hit - t0;
                var u = math.dot(math.cross(ap, t2 - t0), n) / n2;
                var v = math.dot(math.cross(t1 - t0, ap), n) / n2;
                var w = 1d - u - v;
                return u >= -1e-9d && v >= -1e-9d && w >= -1e-9d;
            }

            return SegHitsTri(a0, a1, b0, b1, b2, nb, nb2) || SegHitsTri(a1, a2, b0, b1, b2, nb, nb2) || SegHitsTri(a2, a0, b0, b1, b2, nb, nb2) ||
                   SegHitsTri(b0, b1, a0, a1, a2, na, na2) || SegHitsTri(b1, b2, a0, a1, a2, na, na2) || SegHitsTri(b2, b0, a0, a1, a2, na, na2);
        }

        private static bool TryInterpolateZInTriangleXy(double x, double y, double3 a, double3 b, double3 c, out double z)
        {
            z = 0d;
            var v0x = b.x - a.x; var v0y = b.y - a.y;
            var v1x = c.x - a.x; var v1y = c.y - a.y;
            var denom = v0x * v1y - v1x * v0y;
            if (math.abs(denom) <= 1e-12d) return false;
            var px = x - a.x; var py = y - a.y;
            var u = (px * v1y - v1x * py) / denom;
            var v = (v0x * py - px * v0y) / denom;
            var w = 1d - u - v;
            const double eps = -1e-6d;
            if (u < eps || v < eps || w < eps) return false;
            z = w * a.z + u * b.z + v * c.z;
            return true;
        }
    }
}
