#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using MeshiaKai.MeshSimplification.Editor;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Tests
{
    public sealed class NonReadableMeshTests
    {
        [Test]
        public void PublicRuntimeApiShouldRejectNonReadableMeshWhileEditorApiSucceeds()
        {
            var readable = CreateSkinnedBlendShapeMesh("ReadableTube");
            var nonReadable = Object.Instantiate(readable);
            nonReadable.name = "NonReadableTube";
            nonReadable.UploadMeshData(markNoLongerReadable: true);

            var expected = new Mesh();
            var editorSync = new Mesh();
            var editorReport = new Mesh();
            var editorHistory = new Mesh();
            var editorBatch = new Mesh();
            var runtimeOut = new Mesh();

            try
            {
                Assert.That(nonReadable.isReadable, Is.False);
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 80,
                };
                var options = MeshSimplifierOptions.ConservativeAvatar;

                // Public runtime API retains Unity's strict isReadable contract.
                Assert.Throws<InvalidOperationException>(() =>
                    MeshSimplifier.Simplify(nonReadable, target, options, runtimeOut));
                Assert.Throws<InvalidOperationException>(() =>
                    MeshSimplifier.SimplifyWithReport(nonReadable, target, options, runtimeOut));
                Assert.Throws<InvalidOperationException>(() =>
                    MeshSimplifier.SimplifyBatch(new[] { (nonReadable, target, options, runtimeOut) }));
                Assert.Throws<InvalidOperationException>(() =>
                    MeshSimplifier.MeasureFaQemCounts(nonReadable, 0, options));

                // Reference simplification on readable copy
                MeshSimplifier.Simplify(readable, target, options, expected);

                // EditorMeshSimplifier sync, report, history, and batch must all succeed and match readable output bit-for-bit.
                EditorMeshSimplifier.Simplify(nonReadable, target, options, editorSync);
                var report = EditorMeshSimplifier.SimplifyWithReport(nonReadable, target, options, editorReport);
                var history = EditorMeshSimplifier.SimplifyWithHistory(nonReadable, target, options, editorHistory);
                EditorMeshSimplifier.SimplifyBatch(new[] { (nonReadable, target, options, editorBatch) });
                var counts = EditorMeshSimplifier.MeasureFaQemCounts(nonReadable, 0, options);

                Assert.That(editorSync.triangles, Is.EqualTo(expected.triangles));
                Assert.That(editorSync.vertices, Is.EqualTo(expected.vertices));
                Assert.That(editorSync.boneWeights, Is.EqualTo(expected.boneWeights));
                Assert.That(editorSync.blendShapeCount, Is.EqualTo(expected.blendShapeCount));
                Assert.That(editorReport.triangles, Is.EqualTo(expected.triangles));
                Assert.That(report.OutputTriangleCount, Is.EqualTo(expected.triangles.Length / 3));
                Assert.That(editorHistory.triangles, Is.EqualTo(expected.triangles));
                Assert.That(history.OutputVertexToSourceVertex.Length, Is.EqualTo(editorHistory.vertexCount));
                Assert.That(editorBatch.triangles, Is.EqualTo(expected.triangles));
                Assert.That(counts.TryGetOutput(80, out var profileOut), Is.True);
                Assert.That(profileOut, Is.EqualTo(expected.triangles.Length / 3));

                // Verify blendshape deltas survived intact on the non-readable source.
                var expDelta = new Vector3[expected.vertexCount];
                var actDelta = new Vector3[editorSync.vertexCount];
                expected.GetBlendShapeFrameVertices(0, 0, expDelta, null, null);
                editorSync.GetBlendShapeFrameVertices(0, 0, actDelta, null, null);
                Assert.That(actDelta, Is.EqualTo(expDelta));
            }
            finally
            {
                Object.DestroyImmediate(readable);
                Object.DestroyImmediate(nonReadable);
                Object.DestroyImmediate(expected);
                Object.DestroyImmediate(editorSync);
                Object.DestroyImmediate(editorReport);
                Object.DestroyImmediate(editorHistory);
                Object.DestroyImmediate(editorBatch);
                Object.DestroyImmediate(runtimeOut);
            }
        }

        [Test]
        public async Task EditorAsyncReplayAndAnalysisBatchShouldMatchReadableOnNonReadableSkinnedBlendShapeMesh()
        {
            var readable = CreateSkinnedBlendShapeMesh("ReadableAsync");
            var nonReadable = Object.Instantiate(readable);
            nonReadable.name = "NonReadableAsync";
            nonReadable.UploadMeshData(markNoLongerReadable: true);

            var expected = new Mesh();
            var editorAsync = new Mesh();
            var replayOut = new Mesh();
            var analysisOut = new Mesh();

            try
            {
                Assert.That(nonReadable.isReadable, Is.False);
                var target = new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                    Value = 70,
                };
                var options = MeshSimplifierOptions.ConservativeAvatar;

                MeshSimplifier.Simplify(readable, target, options, expected);

                // Async Editor simplification
                await EditorMeshSimplifier.SimplifyAsync(nonReadable, target, options, editorAsync);
                Assert.That(editorAsync.triangles, Is.EqualTo(expected.triangles));
                Assert.That(editorAsync.boneWeights, Is.EqualTo(expected.boneWeights));

                // FA-QEM Replay preparation + write
                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(nonReadable, options, useMeshUtility: true);
                await replay.WriteAsync((int)target.Value, replayOut);
                Assert.That(replayOut.triangles, Is.EqualTo(expected.triangles));
                Assert.That(replayOut.vertices, Is.EqualTo(expected.vertices));

                // Analyze Build batch path
                var profiles = new List<FaQemCountProfile?>();
                MeshSimplifier.SimplifyBatchForAnalysis(
                    new[] { (nonReadable, target, options, (BitArray?)null, analysisOut) },
                    profiles,
                    null,
                    recordFullProfilesForFullDetail: true,
                    useMeshUtility: true);
                Assert.That(analysisOut.triangles, Is.EqualTo(expected.triangles));
                Assert.That(profiles.Count, Is.EqualTo(1));
                Assert.That(profiles[0], Is.Not.Null);
            }
            finally
            {
                Object.DestroyImmediate(readable);
                Object.DestroyImmediate(nonReadable);
                Object.DestroyImmediate(expected);
                Object.DestroyImmediate(editorAsync);
                Object.DestroyImmediate(replayOut);
                Object.DestroyImmediate(analysisOut);
            }
        }

        private static Mesh CreateSkinnedBlendShapeMesh(string name)
        {
            const int rings = 12;
            const int sides = 10;
            var cols = sides + 1;
            var vertices = new Vector3[rings * cols];
            var uvs = new Vector2[vertices.Length];
            var weights = new BoneWeight[vertices.Length];
            var deltas = new Vector3[vertices.Length];
            var triangles = new int[(rings - 1) * sides * 6];

            for (var r = 0; r < rings; r++)
            {
                var tx = (float)r / (rings - 1);
                var x = (tx - 0.5f) * 1.0f;
                var blend = Mathf.Clamp01((tx - 0.35f) / 0.30f);
                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / sides;
                    var angle = c == sides ? 0f : u * Mathf.PI * 2f;
                    var idx = r * cols + c;
                    var radial = new Vector3(0f, Mathf.Cos(angle), Mathf.Sin(angle));
                    vertices[idx] = new Vector3(x, radial.y * 0.1f, radial.z * 0.1f);
                    uvs[idx] = new Vector2(tx, u);
                    weights[idx] = new BoneWeight { boneIndex0 = 0, weight0 = 1f - blend, boneIndex1 = 1, weight1 = blend };
                    deltas[idx] = radial * (0.02f * Mathf.Sin(tx * Mathf.PI));
                }
            }

            var t = 0;
            for (var r = 0; r < rings - 1; r++)
            {
                for (var c = 0; c < sides; c++)
                {
                    var a = r * cols + c;
                    var b = a + 1;
                    var d = a + cols;
                    var e = d + 1;
                    triangles[t++] = a;
                    triangles[t++] = b;
                    triangles[t++] = d;
                    triangles[t++] = b;
                    triangles[t++] = e;
                    triangles[t++] = d;
                }
            }

            var mesh = new Mesh
            {
                name = name,
                vertices = vertices,
                uv = uvs,
                triangles = triangles,
                boneWeights = weights,
                bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity },
            };
            mesh.AddBlendShapeFrame("FitShape", 100f, deltas, null, null);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
