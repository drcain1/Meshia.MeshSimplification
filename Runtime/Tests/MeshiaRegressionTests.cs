#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MeshiaKai.MeshSimplification.Editor;
using MeshiaKai.MeshSimplification.Editor.Localization;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Tests
{
    public class MeshiaRegressionTests
    {
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        [TestCase(5)]
        [TestCase(7)]
        [TestCase(8)]
        [TestCase(15)]
        [TestCase(16)]
        [TestCase(33)]
        public void UnsafeKdTree_Split_RetainsAllPoints(int count)
        {
            var points = new float3[count];
            for (var i = 0; i < count; i++)
            {
                points[i] = new float3(i * 0.37f, math.sin(i * 1.1f), math.cos(i * 0.7f));
            }

            using var tree = new UnsafeKdTree(Allocator.Temp);
            var results = new UnsafeList<int>(math.max(1, count), Allocator.Temp);
            try
            {
                tree.Initialize(points);
                tree.QueryPointsInSphere(points, float3.zero, 1000f, ref results);

                Assert.AreEqual(count, results.Length);
                var seen = new HashSet<int>();
                for (var i = 0; i < results.Length; i++)
                {
                    Assert.IsTrue(seen.Add(results[i]), $"Duplicate point index {results[i]} returned.");
                }
                for (var i = 0; i < count; i++)
                {
                    Assert.IsTrue(seen.Contains(i), $"Point index {i} was dropped from KD-tree.");
                }
            }
            finally
            {
                results.Dispose();
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SNorm8Vertex
        {
            public float3 Position;
            public sbyte Nx, Ny, Nz, Nw;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SNorm16Vertex
        {
            public float3 Position;
            public short Nx, Ny, Nz, Nw;
        }

        [TestCase(VertexAttributeFormat.SNorm8)]
        [TestCase(VertexAttributeFormat.SNorm16)]
        public void SNormNormals_PreserveNegativeComponentsThroughSimplification(VertexAttributeFormat format)
        {
            var source = new Mesh();
            var destination = new Mesh();
            try
            {
                const int size = 3;
                var vertexCount = size * size;
                source.SetVertexBufferParams(vertexCount,
                    new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                    new VertexAttributeDescriptor(VertexAttribute.Normal, format, 4));
                if (format == VertexAttributeFormat.SNorm8)
                {
                    var verts = new SNorm8Vertex[vertexCount];
                    for (var y = 0; y < size; y++)
                    for (var x = 0; x < size; x++)
                    {
                        verts[y * size + x] = new SNorm8Vertex
                        {
                            Position = new float3(x, y, 0f),
                            Nx = -90,
                            Ny = -60,
                            Nz = 64,
                            Nw = 0,
                        };
                    }
                    source.SetVertexBufferData(verts, 0, 0, vertexCount);
                }
                else
                {
                    var verts = new SNorm16Vertex[vertexCount];
                    for (var y = 0; y < size; y++)
                    for (var x = 0; x < size; x++)
                    {
                        verts[y * size + x] = new SNorm16Vertex
                        {
                            Position = new float3(x, y, 0f),
                            Nx = -23000,
                            Ny = -15000,
                            Nz = 16000,
                            Nw = 0,
                        };
                    }
                    source.SetVertexBufferData(verts, 0, 0, vertexCount);
                }

                var tris = new List<int>();
                for (var y = 0; y < size - 1; y++)
                for (var x = 0; x < size - 1; x++)
                {
                    var a = y * size + x;
                    tris.Add(a); tris.Add(a + 1); tris.Add(a + size);
                    tris.Add(a + 1); tris.Add(a + size + 1); tris.Add(a + size);
                }
                source.SetIndexBufferParams(tris.Count, IndexFormat.UInt16);
                var idx16 = new ushort[tris.Count];
                for (var i = 0; i < tris.Count; i++) idx16[i] = (ushort)tris[i];
                source.SetIndexBufferData(idx16, 0, 0, idx16.Length);
                source.subMeshCount = 1;
                source.SetSubMesh(0, new SubMeshDescriptor(0, idx16.Length, MeshTopology.Triangles));

                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = false;
                MeshSimplifier.Simplify(source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 4 },
                    options, destination);

                var normals = destination.normals;
                Assert.Greater(normals.Length, 0);
                foreach (var n in normals)
                {
                    Assert.Less(n.x, -0.5f, "Negative X normal component must not be clamped to 0.");
                    Assert.Less(n.y, -0.3f, "Negative Y normal component must not be clamped to 0.");
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(destination);
            }
        }

        [TestCase(MeshSimplificationTargetKind.AbsoluteTriangleCount)]
        [TestCase(MeshSimplificationTargetKind.FaQemTriangleCount)]
        public void ZeroBoneWeights_DoNotProduceNaNWhenMerged(MeshSimplificationTargetKind kind)
        {
            var source = CreateGrid(4);
            var destination = new Mesh();
            try
            {
                source.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
                source.boneWeights = new BoneWeight[source.vertexCount];
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = false;
                MeshSimplifier.Simplify(source, new MeshSimplificationTarget { Kind = kind, Value = 4 }, options, destination);
                Assert.Less(destination.triangles.Length, source.triangles.Length);
                foreach (var bw in destination.boneWeights)
                {
                    Assert.IsFalse(float.IsNaN(bw.weight0) || float.IsNaN(bw.weight1) || float.IsNaN(bw.weight2) || float.IsNaN(bw.weight3));
                    Assert.AreEqual(0f, bw.weight0);
                    Assert.AreEqual(0f, bw.weight1);
                    Assert.AreEqual(0f, bw.weight2);
                    Assert.AreEqual(0f, bw.weight3);
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(destination);
            }
        }

        [Test]
        public void SimplifyBatch_ZeroOutputVerticesWithBlendShapes_DoesNotCrash()
        {
            var source = new Mesh();
            var destination = new Mesh();
            try
            {
                source.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                source.triangles = new[] { 0, 1, 2 };
                source.RecalculateNormals();
                source.AddBlendShapeFrame("Shift", 100f,
                    new[] { Vector3.up * 0.1f, Vector3.zero, Vector3.zero }, null, null);
                var options = MeshSimplifierOptions.Default;
                options.AllowUnsafeGeometry = true;
                options.PreserveBorderEdges = false;
                Assert.DoesNotThrow(() => MeshSimplifier.SimplifyBatch(new[]
                {
                    (source, new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = 0 }, options, destination),
                }));
                if (destination.vertexCount == 0)
                {
                    Assert.AreEqual(0, destination.blendShapeCount);
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(destination);
            }
        }

        [TestCase(MeshSimplificationTargetKind.AbsoluteTriangleCount)]
        [TestCase(MeshSimplificationTargetKind.FaQemTriangleCount)]
        public void PreserveBorderEdgesBoneIndices_IgnoresZeroWeightSlots(MeshSimplificationTargetKind kind)
        {
            var source = CreateGrid(5);
            var preservedZeroWeight = new Mesh();
            var preservedActiveWeight = new Mesh();
            try
            {
                source.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
                var weights = new BoneWeight[source.vertexCount];
                for (var i = 0; i < weights.Length; i++)
                {
                    weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f, boneIndex1 = 1, weight1 = 0f };
                }
                source.boneWeights = weights;
                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = false;
                var target = new MeshSimplificationTarget { Kind = kind, Value = 2 };

                MeshSimplifier.Simplify(source, target, options, new BitArray(new[] { false, true }), preservedZeroWeight);
                MeshSimplifier.Simplify(source, target, options, new BitArray(new[] { true, false }), preservedActiveWeight);

                Assert.Less(preservedZeroWeight.triangles.Length, preservedActiveWeight.triangles.Length,
                    "A zero-weight bone slot must not lock border vertices.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(preservedZeroWeight);
                Object.DestroyImmediate(preservedActiveWeight);
            }
        }

        [Test]
        public void NonTriangleSubMesh_ProducesValidSubMeshDescriptorAfterSimplification()
        {
            var source = CreateGrid(4);
            var destination = new Mesh();
            try
            {
                var triIndices = source.triangles;
                source.subMeshCount = 2;
                source.SetIndices(triIndices, MeshTopology.Triangles, 0);
                source.SetIndices(new[] { 0, 1, 1, 2 }, MeshTopology.Lines, 1);

                var options = MeshSimplifierOptions.Default;
                options.PreserveBorderEdges = false;
                MeshSimplifier.Simplify(source,
                    new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 4 },
                    options, destination);

                Assert.AreEqual(2, destination.subMeshCount);
                Assert.AreEqual(MeshTopology.Lines, destination.GetTopology(1));
                var lineSubMesh = destination.GetSubMesh(1);
                Assert.GreaterOrEqual(lineSubMesh.firstVertex, 0);
                Assert.GreaterOrEqual(lineSubMesh.baseVertex, 0);
            }
            finally
            {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(destination);
            }
        }

        [UnityTest]
        public IEnumerator LocalizationProvider_SetMinimumAndSetRange_RejectNonFiniteValues()
        {
            var window = ScriptableObject.CreateInstance<EditorLocalizationTests.TestWindow>();
            try
            {
                var minField = new FloatField();
                var rangeField = new FloatField();
                LocalizationProvider.SetMinimum(minField, 0.5f);
                LocalizationProvider.SetRange(rangeField, 0f, 1f);
                window.rootVisualElement.Add(minField);
                window.rootVisualElement.Add(rangeField);
                window.Show();
                yield return null;

                minField.value = 1f;
                minField.value = float.NaN;
                Assert.AreEqual(0.5f, minField.value);
                minField.value = float.PositiveInfinity;
                Assert.AreEqual(0.5f, minField.value);
                minField.value = float.NegativeInfinity;
                Assert.AreEqual(0.5f, minField.value);
                minField.value = -2f;
                Assert.AreEqual(0.5f, minField.value);

                rangeField.value = 0.5f;
                Assert.AreEqual(0.5f, rangeField.value);
                rangeField.value = float.NaN;
                Assert.AreEqual(0f, rangeField.value);
                rangeField.value = float.PositiveInfinity;
                Assert.AreEqual(0f, rangeField.value);
                rangeField.value = 5f;
                Assert.AreEqual(1f, rangeField.value);
                rangeField.value = -5f;
                Assert.AreEqual(0f, rangeField.value);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator MeshSimplifierOptionsDrawer_MultiObjectEditing_ResetsAndTogglesSafely()
        {
            var first = ScriptableObject.CreateInstance<EditorLocalizationTests.Host>();
            var second = ScriptableObject.CreateInstance<EditorLocalizationTests.Host>();
            var window = ScriptableObject.CreateInstance<EditorLocalizationTests.TestWindow>();
            try
            {
                first.Options = MeshSimplifierOptions.Default;
                first.Options.EnableSmartLink = true;
                first.Options.SkinningProtection.Policy = SkinningProtectionPolicy.On;
                second.Options = MeshSimplifierOptions.ExtremeAvatar;
                second.Options.EnableSmartLink = false;
                second.Options.SkinningProtection.Policy = SkinningProtectionPolicy.Off;

                using var serialized = new SerializedObject(new Object[] { first, second });
                var root = new MeshSimplifierOptionsDrawer().CreatePropertyGUI(serialized.FindProperty("Options"));
                window.rootVisualElement.Add(root);
                window.Show();
                for (var i = 0; i < 5; i++) yield return null;

                Assert.IsTrue(root.Q<Toggle>("SkinningProtectionAuto").showMixedValue);
                Assert.AreEqual(DisplayStyle.Flex, root.Q<GroupBox>("SmartLinkOptionsGroup").style.display.value);

                var reset = root.Q<Button>("ResetOptionsButton");
                typeof(Clickable).GetMethod("SimulateSingleClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(reset.clickable, new object?[] { null, 0 });
                for (var i = 0; i < 5; i++) yield return null;

                Assert.AreEqual(MeshSimplifierOptions.ConservativeAvatar, first.Options);
                Assert.AreEqual(MeshSimplifierOptions.ConservativeAvatar, second.Options);
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
            }
        }

        private static Mesh CreateGrid(int size)
        {
            var mesh = new Mesh();
            var verts = new Vector3[size * size];
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                verts[y * size + x] = new Vector3(x, y, 0f);
            var tris = new List<int>((size - 1) * (size - 1) * 6);
            for (var y = 0; y < size - 1; y++)
            for (var x = 0; x < size - 1; x++)
            {
                var a = y * size + x;
                tris.Add(a); tris.Add(a + 1); tris.Add(a + size);
                tris.Add(a + 1); tris.Add(a + size + 1); tris.Add(a + size);
            }
            mesh.vertices = verts;
            mesh.triangles = tris.ToArray();
            mesh.RecalculateNormals();
            return mesh;
        }
    }
}
