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
                    var taggedUnpairedVerts = 0;
                    for (var v = 0; v < sv.Length; v++)
                    {
                        if (pairs.Side[v] == FaQemThinShellPairs.SideUnpaired && math.isfinite(pairs.UnpairedThickness[v]))
                            taggedUnpairedVerts++;
                    }
                    Assert.That(taggedUnpairedVerts, Is.GreaterThan(0),
                        "Unpaired solidified rim vertices split by a UV seam must still receive local UnpairedThickness.");
                }

                // Simplify aggressively with a loose surface deviation (8 mm >> 0.6 mm wall thickness).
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

                // Collect front-wall (+Z) and back-wall (-Z) triangles in XY projection.
                var frontTris = new List<(double3 a, double3 b, double3 c)>();
                var backTris = new List<(double3 a, double3 b, double3 c)>();
                for (var t = 0; t < outTris.Length; t += 3)
                {
                    double3 a = (float3)outVerts[outTris[t]];
                    double3 b = (float3)outVerts[outTris[t + 1]];
                    double3 c = (float3)outVerts[outTris[t + 2]];
                    var n = math.cross(b - a, c - a);
                    var len = math.length(n);
                    if (len <= 1e-12d) continue;
                    var nz = n.z / len;
                    if (nz > 0.25d) frontTris.Add((a, b, c));
                    else if (nz < -0.25d) backTris.Add((a, b, c));
                }

                Assert.That(frontTris.Count, Is.GreaterThan(0));
                Assert.That(backTris.Count, Is.GreaterThan(0));

                // Check that at every sampled (x, y) covered by both walls (all output vertices, centroids,
                // and a dense XY grid across the ruffle), the front wall stays strictly in front of the back wall.
                var crossingCount = 0;
                var minSeparation = double.PositiveInfinity;
                void CheckPoint(double x, double y)
                {
                    var hasFront = TryEvaluateMaxZOnTriangles(x, y, frontTris, out var frontZ);
                    var hasBack = TryEvaluateMinZOnTriangles(x, y, backTris, out var backZ);
                    if (!hasFront || !hasBack) return;
                    // Also check max backZ vs min frontZ to catch any fold or poke-through.
                    TryEvaluateMinZOnTriangles(x, y, frontTris, out var minFrontZ);
                    TryEvaluateMaxZOnTriangles(x, y, backTris, out var maxBackZ);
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

                Assert.That(crossingCount, Is.EqualTo(0),
                    $"Detected {crossingCount} front/back wall crossings (min sep = {minSeparation * 1000d:0.000} mm, weld={allowWeldedSeamCollapse}).");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        private static Mesh CreateSolidifiedRuffleWithRimUvSeamMesh(int gridX, int gridY, float thickness, out int rimStartIndex)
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
            // Row y = 0 shares vertices with the solidified bottom rim and receives a smooth rim-tilted
            // normal (matching Blender Solidify Fill Rim), leaving it unpaired right next to the paired wall.
            for (var y = 0; y < rows; y++)
            for (var x = 0; x < cols; x++)
            {
                var u = x / (float)gridX;
                var v = y / (float)gridY;
                EvalSurface(u, v, thickness, out _, out var back, out var frontN);
                verts.Add(back);
                norms.Add(y == 0 ? (-frontN + new Vector3(0f, -2.5f, 0f)).normalized : -frontN);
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

            var tris = new List<int>(gridX * gridY * 12 + gridX * 6);
            for (var y = 0; y < gridY; y++)
            for (var x = 0; x < gridX; x++)
            {
                var i00 = y * cols + x;
                var i10 = i00 + 1;
                var i01 = i00 + cols;
                var i11 = i01 + 1;
                // Front wall (+Z)
                tris.Add(i00); tris.Add(i10); tris.Add(i01);
                tris.Add(i10); tris.Add(i11); tris.Add(i01);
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

        private static bool TryEvaluateMinZOnTriangles(double x, double y, List<(double3 a, double3 b, double3 c)> tris, out double minZ)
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

        private static bool TryEvaluateMaxZOnTriangles(double x, double y, List<(double3 a, double3 b, double3 c)> tris, out double maxZ)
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
