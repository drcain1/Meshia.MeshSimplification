using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Tests
{
    public class FaQemReplayTests
    {
        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(true, true)]
        public async Task AutomaticJointSupportRequiresTheConnectedPairAndMatchesReplay(bool matchingPair, bool disconnected)
        {
            var source = Fixture(true);
            var baseline = new Mesh(); var actual = new Mesh(); var expected = new Mesh();
            try
            {
                source.ClearBlendShapes();
                source.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity, Matrix4x4.identity };
                var weights = new BoneWeight[source.vertexCount];
                for (var i = 0; i < weights.Length; i++)
                    weights[i] = new BoneWeight { boneIndex0 = i / 11 < 5 ? 0 : 1, weight0 = 1 };
                source.boneWeights = weights;
                if (disconnected)
                {
                    var kept = new List<int>(); var triangles = source.triangles;
                    for (var i = 0; i < triangles.Length; i += 3)
                        if (weights[triangles[i]].boneIndex0 == weights[triangles[i + 1]].boneIndex0 &&
                            weights[triangles[i]].boneIndex0 == weights[triangles[i + 2]].boneIndex0)
                            kept.AddRange(new[] { triangles[i], triangles[i + 1], triangles[i + 2] });
                    source.triangles = kept.ToArray();
                }
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = false; options.FaQem.PreserveAttributeSeams = false;
                options.FaQem.MaxSurfaceDeviation = 0;
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 1 };
                MeshSimplifier.Simplify(source, target, options, baseline);
                options.SkinningProtection.AutomaticJointBonePairs.Add(new Unity.Mathematics.int2(0, matchingPair ? 1 : 2));
                MeshSimplifier.Simplify(source, target, options, expected);
                if (matchingPair && !disconnected)
                {
                    Assert.Greater(expected.triangles.Length, baseline.triangles.Length);
                    // Preserve the actual transition and exactly one original support ring.
                    for (var y = 3; y <= 6; y++) for (var x = 1; x < 10; x++)
                        CollectionAssert.Contains(expected.vertices, source.vertices[y * 11 + x]);
                    Assert.Less(expected.triangles.Length, source.triangles.Length, "The whole limb must not be frozen.");
                }
                else
                {
                    CollectionAssert.AreEqual(baseline.vertices, expected.vertices, "Unrelated pairs and disconnected islands must not trigger joint support.");
                    CollectionAssert.AreEqual(baseline.triangles, expected.triangles);
                }
                await MeshSimplifier.SimplifyAsync(source, target, options, actual);
                CollectionAssert.AreEqual(expected.vertices, actual.vertices);
                CollectionAssert.AreEqual(expected.triangles, actual.triangles);
                var plan = await MeshSimplifier.PrepareFaQemReplayAsync(source, options);
                foreach (var count in new[] { 1, 150, 60 })
                {
                    target.Value = count;
                    MeshSimplifier.Simplify(source, target, options, expected);
                    await plan.WriteAsync(count, actual);
                    CollectionAssert.AreEqual(expected.vertices, actual.vertices);
                    CollectionAssert.AreEqual(expected.triangles, actual.triangles);
                }
                Assert.Zero(options.WithoutProtections().SkinningProtection.AutomaticJointBonePairs.Length);
                MeshSimplifier.Simplify(source, new MeshSimplificationTarget { Kind = target.Kind, Value = 1 }, options.WithoutProtections(), actual);
                Assert.LessOrEqual(actual.triangles.Length, baseline.triangles.Length);
            }
            finally
            {
                Object.DestroyImmediate(source); Object.DestroyImmediate(baseline);
                Object.DestroyImmediate(actual); Object.DestroyImmediate(expected);
            }
        }

        static Mesh Fixture(bool flat = false, bool mirrored = false)
        {
            const int size = 10;
            var p = new Vector3[121]; var uv = new List<Vector4>(); var extra = new List<Vector2>();
            var triangles = new List<int>();
            for (var y = 0; y <= size; y++) for (var x = 0; x <= size; x++)
            {
                float u = x / (float)size, v = y / (float)size;
                var i = y * 11 + x;
                p[i] = new Vector3(u, v, flat ? 0 : .12f * Mathf.Sin(u * 4) * Mathf.Cos(v * 3));
                float mapped = flat ? u : u + .06f * Mathf.Sin(v * 5) * Mathf.Sin(u * Mathf.PI);
                uv.Add(new Vector4(.05f + .9f * (mirrored ? 1 - mapped : mapped), .05f + .9f * v, 3, 4));
                extra.Add(new Vector2(7, 8));
                if (x < size && y < size) triangles.AddRange(new[] { i, i + 1, i + 12, i, i + 12, i + 11 });
            }
            var mesh = new Mesh { vertices = p, triangles = triangles.ToArray() };
            mesh.SetUVs(0, uv); mesh.SetUVs(1, extra); mesh.RecalculateNormals(); mesh.RecalculateTangents();
            var delta = new Vector3[p.Length]; var zero = new Vector3[p.Length];
            var weights = new BoneWeight[p.Length];
            for (var i = 0; i < p.Length; i++) { delta[i] = new Vector3(.01f, .02f, .03f); weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1 }; }
            mesh.boneWeights = weights; mesh.bindposes = new[] { Matrix4x4.identity };
            mesh.AddBlendShapeFrame("Translation", 100, delta, zero, zero);
            return mesh;
        }

        static MeshSimplifierOptions Options()
        {
            var options = MeshSimplifierOptions.Default;
            options.FaQem.ExperimentalUvEnabled = true;
            options.FaQem.ExperimentalJointUv = true;
            options.FaQem.ExperimentalUvWeight = 1000;
            options.FaQem.MaxSurfaceDeviation = .01f;
            options.SkinningProtection.Enabled = true;
            return options;
        }


        [TestCase(false, false, false)]
        [TestCase(true, false, false)]
        [TestCase(false, true, false)]
        [TestCase(false, false, true)]
        public async Task ShouldMatchFreshSimplificationInBothSliderDirections(bool mirrored, bool degenerate, bool preserveBones)
        {
            var source = Fixture(false, mirrored);
            if (degenerate)
            {
                var positions = source.vertices;
                positions[12] = positions[11];
                source.vertices = positions;
            }
            var actual = new Mesh();
            var expected = new Mesh();
            try
            {
                var options = Options();
                options.PreserveBorderEdges = !preserveBones;
                var bones = preserveBones ? new System.Collections.BitArray(1, true) : null;
                var plan = await MeshSimplifier.PrepareFaQemReplayAsync(source, options, bones);
                foreach (var count in new[] { 200, 160, 90, 0, 130, 199, 200, 30 })
                {
                    await plan.WriteAsync(count, actual);
                    MeshSimplifier.Simplify(source, new MeshSimplificationTarget
                    {
                        Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = count
                    }, options, bones, expected);
                    CollectionAssert.AreEqual(expected.vertices, actual.vertices, "Positions at " + count);
                    CollectionAssert.AreEqual(expected.triangles, actual.triangles, "Topology at " + count);
                    Assert.IsTrue(plan.Counts.TryGetOutput(count, out var measured));
                    Assert.AreEqual(expected.triangles.Length / 3, measured, "Published slider count at " + count);
                    CollectionAssert.AreEqual(expected.normals, actual.normals, "Normals at " + count);
                    CollectionAssert.AreEqual(expected.tangents, actual.tangents, "Tangents at " + count);
                    CollectionAssert.AreEqual(expected.boneWeights, actual.boneWeights, "Skinning at " + count);
                    CollectionAssert.AreEqual(expected.bindposes, actual.bindposes);
                    Assert.AreEqual(expected.bounds, actual.bounds);
                    for (var channel = 0; channel < 8; channel++)
                    {
                        var a = new List<Vector4>(); var b = new List<Vector4>();
                        actual.GetUVs(channel, a); expected.GetUVs(channel, b);
                        CollectionAssert.AreEqual(b, a, "UV channel " + channel + " at " + count);
                    }
                    Assert.AreEqual(expected.blendShapeCount, actual.blendShapeCount);
                    for (var shape = 0; shape < expected.blendShapeCount; shape++)
                    {
                        Assert.AreEqual(expected.GetBlendShapeName(shape), actual.GetBlendShapeName(shape));
                        var av = new Vector3[actual.vertexCount]; var an = new Vector3[av.Length]; var at = new Vector3[av.Length];
                        var ev = new Vector3[expected.vertexCount]; var en = new Vector3[ev.Length]; var et = new Vector3[ev.Length];
                        actual.GetBlendShapeFrameVertices(shape, 0, av, an, at);
                        expected.GetBlendShapeFrameVertices(shape, 0, ev, en, et);
                        CollectionAssert.AreEqual(ev, av); CollectionAssert.AreEqual(en, an); CollectionAssert.AreEqual(et, at);
                    }
                }
                using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
                var before = actual.vertices;
                Assert.CatchAsync<System.OperationCanceledException>(async () => await plan.WriteAsync(0, actual, cancelled.Token));
                CollectionAssert.AreEqual(before, actual.vertices, "Cancellation must not replace displayed output.");
            }
            finally { Object.DestroyImmediate(source); Object.DestroyImmediate(actual); Object.DestroyImmediate(expected); }
        }

        [Test]
        public void SimplifyBatchForAnalysis_MatchesSimplifyBatchBitForBitAcrossMissReplayAndReuse()
        {
            FaQemReplayCache.Clear();
            var sourceA = Fixture(false, false);
            var sourceB = Fixture(false, true);
            var expectedA = new Mesh();
            var expectedB = new Mesh();
            var expectedA2 = new Mesh();
            var actualA1 = new Mesh();
            var actualB1 = new Mesh();
            var actualA2 = new Mesh();
            var actualB2 = new Mesh();
            try
            {
                var options = Options();
                var targetA1 = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 140 };
                var targetB1 = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 110 };
                var targetA2 = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 90 };

                MeshSimplifier.SimplifyBatch(new[]
                {
                    (sourceA, targetA1, options, (System.Collections.BitArray)null, expectedA),
                    (sourceB, targetB1, options, (System.Collections.BitArray)null, expectedB),
                });
                MeshSimplifier.Simplify(sourceA, targetA2, options, expectedA2);

                // Pass 1: cold cache miss -> computes complete count profiles (MinimumTarget == 0) + stores replay plans.
                var profiles1 = new List<FaQemCountProfile>();
                MeshSimplifier.SimplifyBatchForAnalysis(new[]
                {
                    (sourceA, targetA1, options, (System.Collections.BitArray)null, actualA1),
                    (sourceB, targetB1, options, (System.Collections.BitArray)null, actualB1),
                }, profiles1, null, recordFullProfilesForFullDetail: true);

                Assert.AreEqual(2, profiles1.Count);
                Assert.AreEqual(0, profiles1[0].MinimumTarget);
                Assert.AreEqual(0, profiles1[1].MinimumTarget);
                AssertMeshesIdentical(expectedA, actualA1, "Pass 1 mesh A");
                AssertMeshesIdentical(expectedB, actualB1, "Pass 1 mesh B");
                Assert.GreaterOrEqual(FaQemReplayCache.EntryCount, 2);

                // Pass 2: A changes target (replay hit), B reuses cached output (tryReuseOutput hit).
                var reusedCalls = 0;
                var computedCalls = 0;
                var profiles2 = new List<FaQemCountProfile>();
                MeshSimplifier.SimplifyBatchForAnalysis(new[]
                {
                    (sourceA, targetA2, options, (System.Collections.BitArray)null, actualA2),
                    (sourceB, targetB1, options, (System.Collections.BitArray)null, actualB2),
                }, profiles2, null, recordFullProfilesForFullDetail: true,
                tryReuseOutput: (idx, _) =>
                {
                    if (idx == 1)
                    {
                        reusedCalls++;
                        return (true, profiles1[1]);
                    }
                    return (false, null);
                },
                onComputedOutput: (_, _, _) => computedCalls++);

                Assert.AreEqual(1, reusedCalls);
                Assert.AreEqual(1, computedCalls);
                Assert.AreEqual(0, profiles2[0].MinimumTarget);
                Assert.AreSame(profiles1[1], profiles2[1]);
                AssertMeshesIdentical(expectedA2, actualA2, "Pass 2 replayed mesh A");
            }
            finally
            {
                FaQemReplayCache.Clear();
                Object.DestroyImmediate(sourceA); Object.DestroyImmediate(sourceB);
                Object.DestroyImmediate(expectedA); Object.DestroyImmediate(expectedB); Object.DestroyImmediate(expectedA2);
                Object.DestroyImmediate(actualA1); Object.DestroyImmediate(actualB1);
                Object.DestroyImmediate(actualA2); Object.DestroyImmediate(actualB2);
            }
        }

        [Test]
        public void FaQemReplayCacheKey_DistinguishesMeshAndOptionMutations()
        {
            var meshA = Fixture(false, false);
            var meshB = Object.Instantiate(meshA);
            var meshC = Object.Instantiate(meshA);
            try
            {
                var options = Options();
                var hashA = MeshContentFingerprint.Compute(meshA);
                var hashB = MeshContentFingerprint.Compute(meshB);
                Assert.AreEqual(hashA, hashB, "Identical mesh copies must produce the same geometry fingerprint.");

                // Mutate one vertex position on meshB.
                var verts = meshB.vertices;
                verts[5] += new Vector3(0.01f, 0f, 0f);
                meshB.vertices = verts;
                Assert.AreNotEqual(hashA, MeshContentFingerprint.Compute(meshB), "Vertex mutation must invalidate fingerprint.");

                // Mutate one bone weight on meshC.
                var weights = meshC.boneWeights;
                weights[3] = new BoneWeight { boneIndex0 = 0, weight0 = 0.5f, boneIndex1 = 0, weight1 = 0.5f };
                meshC.boneWeights = weights;
                Assert.AreNotEqual(hashA, MeshContentFingerprint.Compute(meshC), "Bone weight mutation must invalidate fingerprint.");

                // Mutate VisibilityBoneIndices, PreserveBones, and ProtectedVertexSelection.
                var keyBase = new FaQemReplayCache.Key(hashA, options, null, null);
                var visOpts = options;
                visOpts.SkinningProtection.VisibilityBoneIndices.Add(0);
                Assert.AreNotEqual(keyBase, new FaQemReplayCache.Key(hashA, visOpts, null, null));

                var preserve = new System.Collections.BitArray(2);
                preserve[1] = true;
                // When PreserveBorderEdges is true, preserveBones is unused so keys match.
                Assert.AreEqual(keyBase, new FaQemReplayCache.Key(hashA, options, preserve, null));

                var borderOffOpts = options;
                borderOffOpts.PreserveBorderEdges = false;
                var keyBorderOffBase = new FaQemReplayCache.Key(hashA, borderOffOpts, null, null);
                var keyBorderOffPreserve = new FaQemReplayCache.Key(hashA, borderOffOpts, preserve, null);
                Assert.AreNotEqual(keyBorderOffBase, keyBorderOffPreserve,
                    "PreserveBones bit change must invalidate key when PreserveBorderEdges is false.");

                var preserveWithTrailingZeros = new System.Collections.BitArray(64);
                preserveWithTrailingZeros[1] = true;
                Assert.AreEqual(keyBorderOffPreserve, new FaQemReplayCache.Key(hashA, borderOffOpts, preserveWithTrailingZeros, null),
                    "Trailing false bits in PreserveBones must canonicalize to the same key.");

                var mask = new bool[meshA.vertexCount];
                mask[0] = true;
                var protection = new ProtectedVertexSelection(mask);
                Assert.AreNotEqual(keyBase, new FaQemReplayCache.Key(hashA, options, null, protection));
            }
            finally
            {
                Object.DestroyImmediate(meshA); Object.DestroyImmediate(meshB); Object.DestroyImmediate(meshC);
            }
        }

        [Test]
        public void FaQemCountProfile_InverseLookupsAvoidFloorDriftAndFindExactSteps()
        {
            var profile = new FaQemCountProfile(0, new[] { 200, 198, 194, 190, 185, 180 });
            // Floor plateau: minTarget = 120, floorOutput = 180. Asking to save 20 from 198 should target 180, not 120.
            Assert.IsTrue(profile.TryFindReductionTarget(198, 120, 198, 25, out var redTarget, out var redOutput));
            Assert.AreEqual(180, redOutput);
            Assert.AreEqual(180, redTarget);

            // Partial reduction: asking to save 5 from 198 -> minAllowed = 193 -> smallest >= 193 is 194.
            Assert.IsTrue(profile.TryFindReductionTarget(198, 120, 198, 5, out redTarget, out redOutput));
            Assert.AreEqual(194, redOutput);
            Assert.AreEqual(194, redTarget);

            // Increase starting below floor (current = 120, produced = 180), asking +12 -> maxAllowed = 192 -> largest <= 192 is 190.
            Assert.IsTrue(profile.TryFindIncreaseTarget(180, 121, 200, 12, out var incTarget, out var incOutput));
            Assert.AreEqual(190, incOutput);
            Assert.AreEqual(190, incTarget);
        }

        [Test]
        public async Task PairedThinShell_ReplayAndAnalysisBatchMatchFreshSimplificationBitForBit()
        {
            FaQemReplayCache.Clear();
            var source = FaQemTopologyTests.CreateCurvedThinShellMesh(gridX: 8, gridY: 8, thickness: 0.0004f, facingInwardAirGap: false);
            var deltaV = new Vector3[source.vertexCount];
            for (var i = 0; i < deltaV.Length; i++) deltaV[i] = new Vector3(0f, 0.002f, 0f);
            source.AddBlendShapeFrame("RuffleLift", 100f, deltaV, null, null);
            source.RecalculateTangents();
            var expected = new Mesh();
            var replayed = new Mesh();
            var batched = new Mesh();
            try
            {
                var options = Options();
                options.FaQem.MaxSurfaceDeviation = 0.0035f;
                var plan = await MeshSimplifier.PrepareFaQemReplayAsync(source, options);

                // Include odd / mid-pair targets (e.g., 254, 198, 142) to verify atomic Master+Follower replay parity.
                foreach (var targetCount in new[] { 256, 254, 252, 198, 142, 140, 100, 0 })
                {
                    var target = new MeshSimplificationTarget
                    {
                        Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                        Value = targetCount,
                    };
                    MeshSimplifier.Simplify(source, target, options, null, expected);
                    await plan.WriteAsync(targetCount, replayed);
                    AssertMeshesIdentical(expected, replayed, "Paired thin-shell replay at " + targetCount);
                    Assert.IsTrue(plan.Counts.TryGetOutput(targetCount, out var profileOut));
                    Assert.AreEqual(expected.triangles.Length / 3, profileOut, "Profile count at " + targetCount);

                    var profiles = new List<FaQemCountProfile>();
                    MeshSimplifier.SimplifyBatchForAnalysis(
                        new[] { (source, target, options, (System.Collections.BitArray)null, batched) },
                        profiles, null, recordFullProfilesForFullDetail: true);
                    AssertMeshesIdentical(expected, batched, "Paired thin-shell analysis batch at " + targetCount);
                }
            }
            finally
            {
                FaQemReplayCache.Clear();
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(expected);
                Object.DestroyImmediate(replayed);
                Object.DestroyImmediate(batched);
            }
        }

        [Test]
        public async Task TwoStageRelaxedFallback_MatchesProtectedAtAndAboveFloorRelaxesBelowAndMatchesReplayBitForBit()
        {
            FaQemReplayCache.Clear();
            var source = FaQemTopologyTests.CreateCurvedThinShellMesh(gridX: 8, gridY: 8, thickness: 0.0004f, facingInwardAirGap: false);
            var deltaV = new Vector3[source.vertexCount];
            for (var i = 0; i < deltaV.Length; i++) deltaV[i] = new Vector3(0f, 0.002f, 0f);
            source.AddBlendShapeFrame("RuffleLift", 100f, deltaV, null, null);
            source.RecalculateTangents();

            // Protect a small patch of vertices so we also verify Stage 2b still honors Protected Areas.
            var protectedMask = new bool[source.vertexCount];
            var protectedPositions = new List<Vector3>();
            var srcVerts = source.vertices;
            for (var i = 0; i < System.Math.Min(6, source.vertexCount); i++)
            {
                protectedMask[i] = true;
                protectedPositions.Add(srcVerts[i]);
            }
            var protection = new ProtectedVertexSelection(protectedMask);

            var strictAtZero = new Mesh();
            var strictAtFloor = new Mesh();
            var relaxedAtFloor = new Mesh();
            var relaxedBelow = new Mesh();
            var replayed = new Mesh();
            var batched = new Mesh();
            try
            {
                var strictOpts = Options();
                strictOpts.FaQem.MaxSurfaceDeviation = 0.0005f;
                strictOpts.FaQem.AllowRelaxedFallback = false;

                var relaxedOpts = strictOpts;
                relaxedOpts.FaQem.AllowRelaxedFallback = true;

                // Replay cache keys must distinguish strict vs relaxed fallback options.
                var hash = MeshContentFingerprint.Compute(source);
                Assert.AreNotEqual(
                    new FaQemReplayCache.Key(hash, strictOpts, null, protection),
                    new FaQemReplayCache.Key(hash, relaxedOpts, null, protection),
                    "AllowRelaxedFallback must partition FaQemReplayCache keys.");

                var strictReport = MeshSimplifier.SimplifyWithReport(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 0 },
                    strictOpts, null, strictAtZero, protection);
                var protectedFloor = strictAtZero.triangles.Length / 3;
                Assert.Greater(protectedFloor, 40, "Strict run should hit a meaningful protection floor on the curved thin shell.");
                Assert.IsFalse(strictReport.UsedFaQemRelaxedFallback);
                Assert.AreEqual(protectedFloor, strictReport.FaQemProtectedFloorTriangleCount);

                // Above and at the protected floor, relaxed fallback must produce BIT-EXACT identical output to strict FA-QEM.
                var aboveTarget = protectedFloor + 20;
                foreach (var safeTarget in new[] { aboveTarget, protectedFloor })
                {
                    var t = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = safeTarget };
                    MeshSimplifier.Simplify(source, t, strictOpts, null, strictAtFloor, protection);
                    var rReport = MeshSimplifier.SimplifyWithReport(source, t, relaxedOpts, null, relaxedAtFloor, protection);
                    AssertMeshesIdentical(strictAtFloor, relaxedAtFloor, "Relaxed must match strict bit-for-bit at target " + safeTarget);
                    Assert.IsFalse(rReport.UsedFaQemRelaxedFallback, "Relaxed fallback must not engage at or above protected floor.");
                }

                // Below the protected floor, two-stage relaxation must push strictly lower while honoring Protected Areas.
                var plan = await MeshSimplifier.PrepareFaQemReplayAsync(source, relaxedOpts, null, protection);
                Assert.AreEqual(protectedFloor, plan.Counts.ProtectedFloorCount,
                    "Count profile must preserve exact Stage 1 protected floor.");
                Assert.IsTrue(plan.Counts.UsedRelaxedFallback, "Count profile must report relaxed continuation below floor.");
                Assert.Less(plan.Counts.FinalCount, protectedFloor / 2,
                    "Two-stage relaxed fallback should push far below the strict protection floor.");

                var midBelow = (protectedFloor + plan.Counts.FinalCount) / 2;
                foreach (var targetCount in new[] { aboveTarget, protectedFloor, protectedFloor - 6, midBelow, 0 })
                {
                    var t = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = targetCount };
                    var rep = MeshSimplifier.SimplifyWithReport(source, t, relaxedOpts, null, relaxedBelow, protection);
                    await plan.WriteAsync(targetCount, replayed);
                    AssertMeshesIdentical(relaxedBelow, replayed, "Two-stage relaxed replay at " + targetCount);
                    Assert.IsTrue(plan.Counts.TryGetOutput(targetCount, out var profileOut));
                    Assert.AreEqual(relaxedBelow.triangles.Length / 3, profileOut, "Profile count at " + targetCount);

                    if (targetCount < protectedFloor && rep.OutputTriangleCount < protectedFloor)
                    {
                        Assert.IsTrue(rep.UsedFaQemRelaxedFallback, "Report must flag relaxed fallback at " + targetCount);
                        Assert.AreEqual(protectedFloor, rep.FaQemProtectedFloorTriangleCount, "Report must record exact floor at " + targetCount);
                    }

                    var profiles = new List<FaQemCountProfile>();
                    MeshSimplifier.SimplifyBatchForAnalysis(
                        new[] { (source, t, relaxedOpts, (System.Collections.BitArray)null, batched) },
                        profiles, new[] { protection }, recordFullProfilesForFullDetail: true);
                    AssertMeshesIdentical(relaxedBelow, batched, "Two-stage relaxed analysis batch at " + targetCount);
                    Assert.AreEqual(protectedFloor, profiles[0].ProtectedFloorCount);
                }

                // Verify explicitly protected vertices survived intact even at target 0 (Stage 2b hard relax).
                var outVerts = relaxedBelow.vertices;
                for (var p = 0; p < protectedPositions.Count; p++)
                {
                    var found = false;
                    for (var v = 0; v < outVerts.Length; v++)
                    {
                        if ((outVerts[v] - protectedPositions[p]).sqrMagnitude < 1e-10f)
                        {
                            found = true;
                            break;
                        }
                    }
                    Assert.IsTrue(found, $"Protected vertex {p} must survive intact even in Stage 2b hard relax.");
                }
            }
            finally
            {
                FaQemReplayCache.Clear();
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(strictAtZero);
                Object.DestroyImmediate(strictAtFloor);
                Object.DestroyImmediate(relaxedAtFloor);
                Object.DestroyImmediate(relaxedBelow);
                Object.DestroyImmediate(replayed);
                Object.DestroyImmediate(batched);
            }
        }

        [Test]
        public void MultiSubMeshWithoutWeldedGroups_PreservesExactSubMeshBoundaryWhenAllowWeldedSeamCollapseEnabled()
        {
            // Build a single sheet with NO coincident split vertices (so FaQemSeamGroups.HasGroups == false)
            // spanning 33 submeshes so submesh 0 and submesh 32 collide in the 32-bit
            // VertexContainingSubMeshIndices bitmask (1u << (32 & 31) == 1u << 0), relying strictly on
            // FaQemSeamGroups.HasSubMeshMismatch to keep the submesh 0 / submesh 32 boundary intact.
            var source = new Mesh();
            var output = new Mesh();
            try
            {
                const int cols = 5;
                const int rows = 4;
                var ys = new[] { 0f, 0.14f, 0.16f, 0.30f };
                var verts = new Vector3[cols * rows];
                var uvs = new Vector2[cols * rows];
                for (var r = 0; r < rows; r++)
                {
                    for (var c = 0; c < cols; c++)
                    {
                        float z = (c == 2) ? 0.08f : 0f;
                        verts[r * cols + c] = new Vector3(c * 0.1f, ys[r], z);
                        uvs[r * cols + c] = new Vector2(c / (float)(cols - 1), r / (float)(rows - 1));
                    }
                }
                var sub0 = new List<int>();
                var sub1 = new List<int>();
                var sub32 = new List<int>();
                for (var r = 0; r < rows - 1; r++)
                {
                    for (var c = 0; c < cols - 1; c++)
                    {
                        var bl = r * cols + c;
                        var br = bl + 1;
                        var tl = bl + cols;
                        var tr = tl + 1;
                        // Row 0 -> sub0, Row 1 -> sub32 (collides with sub0 in 32-bit bitmask!), Row 2 -> sub1.
                        var targetList = r == 0 ? sub0 : r == 1 ? sub32 : sub1;
                        targetList.Add(bl); targetList.Add(tl); targetList.Add(tr);
                        targetList.Add(bl); targetList.Add(tr); targetList.Add(br);
                    }
                }
                source.vertices = verts;
                source.uv = uvs;
                source.subMeshCount = 33;
                source.SetTriangles(sub0, 0);
                source.SetTriangles(sub1, 1);
                for (var sm = 2; sm < 32; sm++) source.SetTriangles(System.Array.Empty<int>(), sm);
                source.SetTriangles(sub32, 32);
                source.RecalculateNormals();
                source.RecalculateBounds();

                var options = Options();
                options.PreserveBorderEdges = true;
                options.FaQem.PreserveAttributeSeams = true;
                options.FaQem.AllowWeldedSeamCollapse = true;
                options.FaQem.MaxSurfaceDeviation = 0f;
                options.FaQem.ExperimentalUvEnabled = false;
                options.FaQem.ExperimentalJointUv = false;
                options.FaQem.AllowRelaxedFallback = false;

                MeshSimplifier.Simplify(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 1 },
                    options, null, output);

                var outVerts = output.vertices;
                void AssertSubMeshYRange(int sm, float minY, float maxY)
                {
                    var tris = output.GetTriangles(sm);
                    Assert.Greater(tris.Length, 0, $"Submesh {sm} must retain faces.");
                    foreach (var vi in tris)
                    {
                        Assert.GreaterOrEqual(outVerts[vi].y, minY - 1e-4f, $"Submesh {sm} drifted below {minY}.");
                        Assert.LessOrEqual(outVerts[vi].y, maxY + 1e-4f, $"Submesh {sm} drifted above {maxY}.");
                    }
                }
                AssertSubMeshYRange(0, 0f, 0.14f);
                AssertSubMeshYRange(32, 0.14f, 0.16f);
                AssertSubMeshYRange(1, 0.16f, 0.30f);
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public async Task Stage2b_PreservedBorderBonesDoNotDivergeOrPoisonReplayCache()
        {
            FaQemReplayCache.Clear();
            var source = Fixture(flat: false, mirrored: false);
            var directNoBones = new Mesh();
            var directWithBones = new Mesh();
            var replayedWithBones = new Mesh();
            try
            {
                var opts = Options();
                opts.PreserveBorderEdges = true;
                opts.AllowUnsafeGeometry = false;
                opts.FaQem.MaxSurfaceDeviation = 0.0005f;
                opts.FaQem.AllowRelaxedFallback = true;
                opts.FaQem.ExperimentalUvEnabled = true;
                opts.FaQem.ExperimentalJointUv = true;

                var bones = new System.Collections.BitArray(2);
                bones[0] = true; // Fixture weights all vertices to bone 0

                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 12 };
                MeshSimplifier.Simplify(source, target, opts, null, directNoBones);
                MeshSimplifier.Simplify(source, target, opts, bones, directWithBones);
                AssertMeshesIdentical(directNoBones, directWithBones, "Stage 2b with PreserveBorderEdges=true must ignore preserveBones");

                // Prepare replay with null bones, then replay with non-null bones sharing the same cache key.
                _ = await MeshSimplifier.PrepareFaQemReplayAsync(source, opts, null);
                var planWithBones = await MeshSimplifier.PrepareFaQemReplayAsync(source, opts, bones);
                await planWithBones.WriteAsync(12, replayedWithBones);
                AssertMeshesIdentical(directWithBones, replayedWithBones, "Cached Stage 2b replay must match direct output bit-for-bit");

                // Also verify WithoutProtections clears AllowRelaxedFallback for replay cache key consistency.
                var unprotectedA = opts.WithoutProtections();
                var strictOpts = opts;
                strictOpts.FaQem.AllowRelaxedFallback = false;
                var unprotectedB = strictOpts.WithoutProtections();
                Assert.IsFalse(unprotectedA.FaQem.AllowRelaxedFallback);
                Assert.AreEqual(unprotectedA, unprotectedB);
            }
            finally
            {
                FaQemReplayCache.Clear();
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(directNoBones);
                Object.DestroyImmediate(directWithBones);
                Object.DestroyImmediate(replayedWithBones);
            }
        }

        [Test]
        public void Stage2a_UnweightedNeighborDoesNotZeroOutSkinnedVertexWeights()
        {
            var source = Fixture(flat: true, mirrored: false);
            var output = new Mesh();
            try
            {
                // Make an interior ring of vertices unweighted (weight sum 0) while neighbors remain weighted to bone 0.
                var weights = source.boneWeights;
                for (var y = 3; y <= 6; y++)
                {
                    for (var x = 3; x <= 6; x++)
                        weights[y * 11 + x] = default;
                }
                source.boneWeights = weights;

                var opts = Options();
                opts.PreserveBorderEdges = true;
                opts.SkinningProtection.Enabled = true;
                opts.SkinningProtection.Strength = 2f;
                opts.SkinningProtection.MaxWeightDistance = 0.05f;
                opts.SkinningProtection.MaxDiscardedWeight = 0.05f;
                opts.FaQem.MaxSurfaceDeviation = 0.0005f;
                opts.FaQem.AllowRelaxedFallback = true;

                // Target in Stage 2a (above border minimum of 40 tris, below strict floor).
                MeshSimplifier.Simplify(
                    source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 80 },
                    opts, null, output);

                // Skinned border vertices must retain valid non-zero weights and finite positions.
                var outVerts = output.vertices;
                var outWeights = output.boneWeights;
                var weightedCount = 0;
                for (var i = 0; i < outVerts.Length; i++)
                {
                    Assert.IsTrue(float.IsFinite(outVerts[i].x) && float.IsFinite(outVerts[i].y) && float.IsFinite(outVerts[i].z));
                    var sum = outWeights[i].weight0 + outWeights[i].weight1 + outWeights[i].weight2 + outWeights[i].weight3;
                    if (sum > 0.5f) weightedCount++;
                }
                Assert.Greater(weightedCount, 20, "Stage 2a must not wipe skinned vertices to zero bone weights.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(output);
            }
        }

        private static void AssertMeshesIdentical(Mesh expected, Mesh actual, string label)
        {
            CollectionAssert.AreEqual(expected.vertices, actual.vertices, label + " vertices");
            CollectionAssert.AreEqual(expected.triangles, actual.triangles, label + " triangles");
            CollectionAssert.AreEqual(expected.normals, actual.normals, label + " normals");
            CollectionAssert.AreEqual(expected.tangents, actual.tangents, label + " tangents");
            CollectionAssert.AreEqual(expected.boneWeights, actual.boneWeights, label + " boneWeights");
            CollectionAssert.AreEqual(expected.bindposes, actual.bindposes, label + " bindposes");
            Assert.AreEqual(expected.bounds, actual.bounds, label + " bounds");
            Assert.AreEqual(expected.blendShapeCount, actual.blendShapeCount, label + " blendShapeCount");
            for (var s = 0; s < expected.blendShapeCount; s++)
            {
                var ev = new Vector3[expected.vertexCount]; var en = new Vector3[ev.Length]; var et = new Vector3[ev.Length];
                var av = new Vector3[actual.vertexCount]; var an = new Vector3[av.Length]; var at = new Vector3[av.Length];
                expected.GetBlendShapeFrameVertices(s, 0, ev, en, et);
                actual.GetBlendShapeFrameVertices(s, 0, av, an, at);
                CollectionAssert.AreEqual(ev, av, label + " blendshape vertices");
                CollectionAssert.AreEqual(en, an, label + " blendshape normals");
                CollectionAssert.AreEqual(et, at, label + " blendshape tangents");
            }
        }
    }
}
