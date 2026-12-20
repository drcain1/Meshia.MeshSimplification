using System;
using Unity.Burst;
using Unity.Burst.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace MeshiaKai.MeshSimplification
{
    [BurstCompile]
    struct WriteToMeshDataJob : IJob
    {
        [ReadOnly]
        public NativeArray<float3> VertexPositionBuffer;
        [ReadOnly]
        public NativeArray<float4> VertexNormalBuffer;
        [ReadOnly]
        public NativeArray<float4> VertexTangentBuffer;
        [ReadOnly]
        public NativeArray<float4> VertexColorBuffer;
        [ReadOnly]
        public NativeArray<float4> VertexTexCoord0Buffer;
        [ReadOnly]
        public NativeArray<float4> VertexTexCoord1Buffer;
        [ReadOnly]
        public NativeArray<float4> VertexTexCoord2Buffer;
        [ReadOnly]
        public NativeArray<float4> VertexTexCoord3Buffer;
        [ReadOnly]
        public NativeArray<float4> VertexTexCoord4Buffer;
        [ReadOnly]
        public NativeArray<float4> VertexTexCoord5Buffer;
        [ReadOnly]
        public NativeArray<float4> VertexTexCoord6Buffer;
        [ReadOnly]
        public NativeArray<float4> VertexTexCoord7Buffer;

        public NativeArray<float> VertexBlendWeightBuffer;
        [ReadOnly]
        public NativeArray<uint> VertexBlendIndicesBuffer;
        [ReadOnly]
        public NativeArray<uint> VertexContainingSubMeshIndices;
        [ReadOnly]
        public NativeList<BlendShapeData> BlendShapes;
        [ReadOnly]
        public NativeArray<int3> Triangles;
        [ReadOnly]
        public NativeBitArray DiscardedVertex;
        [ReadOnly]
        public NativeBitArray DiscardedTriangle;

        public Mesh.MeshData SourceMesh;
        public Mesh.MeshData DestinationMesh;
        public NativeList<BlendShapeData> DestinationBlendShapes;
        public AllocatorManager.AllocatorHandle Allocator;

        public void Execute()
        {
            var sourceVertexCount = SourceMesh.vertexCount;
            var destinationVertexCount = sourceVertexCount - (DiscardedVertex.Length == 0 ? 0 : DiscardedVertex.CountBits(0, DiscardedVertex.Length));
            int destinationTriangleIndexCount = 0;

            for (int subMeshIndex = 0, triangleIndex = 0; subMeshIndex < SourceMesh.subMeshCount; subMeshIndex++)
            {
                var sourceSubMeshDescriptor = SourceMesh.GetSubMesh(subMeshIndex);
                if (sourceSubMeshDescriptor.topology is MeshTopology.Triangles)
                {
                    int triangleCount = sourceSubMeshDescriptor.indexCount / 3;
                    destinationTriangleIndexCount += triangleCount - (triangleCount == 0 ? 0 : DiscardedTriangle.CountBits(triangleIndex, triangleCount));
                    triangleIndex += triangleCount;
                }
            }

            var destinationToSourceVertexIndex = new NativeArray<int>(destinationVertexCount, Unity.Collections.Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var sourceToDestinationVertexIndex = new NativeArray<int>(sourceVertexCount, Unity.Collections.Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var destinationToSourceTriangleIndex = new NativeArray<int>(destinationTriangleIndexCount, Unity.Collections.Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var destinationSubMeshes = new NativeArray<SubMeshDescriptor>(SourceMesh.subMeshCount, Unity.Collections.Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            using var _d2s = destinationToSourceVertexIndex;
            using var _s2d = sourceToDestinationVertexIndex;
            using var _d2st = destinationToSourceTriangleIndex;
            using var _sub = destinationSubMeshes;

            for (int sourceVertexIndex = 0, destinationVertexIndex = 0; sourceVertexIndex < sourceVertexCount; sourceVertexIndex++)
            {
                if (DiscardedVertex.IsSet(sourceVertexIndex))
                {
                    sourceToDestinationVertexIndex[sourceVertexIndex] = -1;
                    continue;
                }
                destinationToSourceVertexIndex[destinationVertexIndex] = sourceVertexIndex;
                sourceToDestinationVertexIndex[sourceVertexIndex] = destinationVertexIndex;
                destinationVertexIndex++;
            }

            {
                var destinationIndexBufferIndex = 0;
                var destinationTriangleIndex = 0;
                var sourceTriangleIndex = 0;
                for (int subMeshIndex = 0; subMeshIndex < SourceMesh.subMeshCount; subMeshIndex++)
                {
                    var sourceSubMeshDescriptor = SourceMesh.GetSubMesh(subMeshIndex);
                    var minVertex = int.MaxValue;
                    var maxVertex = -1;
                    var indexStart = destinationIndexBufferIndex;

                    if (sourceSubMeshDescriptor.topology is MeshTopology.Triangles)
                    {
                        var sourceSubMeshTriangleCount = sourceSubMeshDescriptor.indexCount / 3;
                        var sourceSubMeshTriangleEnd = sourceTriangleIndex + sourceSubMeshTriangleCount;
                        for (; sourceTriangleIndex < sourceSubMeshTriangleEnd; sourceTriangleIndex++)
                        {
                            if (!DiscardedTriangle.IsSet(sourceTriangleIndex))
                            {
                                destinationToSourceTriangleIndex[destinationTriangleIndex++] = sourceTriangleIndex;
                                var t = Triangles[sourceTriangleIndex];
                                var dx = sourceToDestinationVertexIndex[t.x];
                                var dy = sourceToDestinationVertexIndex[t.y];
                                var dz = sourceToDestinationVertexIndex[t.z];
                                minVertex = math.min(minVertex, math.min(dx, math.min(dy, dz)));
                                maxVertex = math.max(maxVertex, math.max(dx, math.max(dy, dz)));
                                destinationIndexBufferIndex += 3;
                            }
                        }
                    }
                    else
                    {
                        if (SourceMesh.indexFormat == IndexFormat.UInt16)
                        {
                            var sourceSubMeshIndices = SourceMesh.GetIndexData<ushort>().GetSubArray(sourceSubMeshDescriptor.indexStart, sourceSubMeshDescriptor.indexCount);
                            for (var i = 0; i < sourceSubMeshIndices.Length; i++)
                            {
                                var dst = sourceToDestinationVertexIndex[sourceSubMeshIndices[i] + sourceSubMeshDescriptor.baseVertex];
                                if (dst >= 0)
                                {
                                    minVertex = math.min(minVertex, dst);
                                    maxVertex = math.max(maxVertex, dst);
                                }
                            }
                        }
                        else
                        {
                            var sourceSubMeshIndices = SourceMesh.GetIndexData<int>().GetSubArray(sourceSubMeshDescriptor.indexStart, sourceSubMeshDescriptor.indexCount);
                            for (var i = 0; i < sourceSubMeshIndices.Length; i++)
                            {
                                var dst = sourceToDestinationVertexIndex[sourceSubMeshIndices[i] + sourceSubMeshDescriptor.baseVertex];
                                if (dst >= 0)
                                {
                                    minVertex = math.min(minVertex, dst);
                                    maxVertex = math.max(maxVertex, dst);
                                }
                            }
                        }
                        destinationIndexBufferIndex += sourceSubMeshDescriptor.indexCount;
                    }

                    destinationSubMeshes[subMeshIndex] = new SubMeshDescriptor
                    {
                        bounds = sourceSubMeshDescriptor.bounds,
                        topology = sourceSubMeshDescriptor.topology,
                        indexStart = indexStart,
                        indexCount = destinationIndexBufferIndex - indexStart,
                        firstVertex = maxVertex >= minVertex ? minVertex : 0,
                        vertexCount = maxVertex >= minVertex ? maxVertex - minVertex + 1 : 0,
                    };
                }
            }

            var destinationIndexFormat = IndexFormat.UInt16;
            for (int subMeshIndex = 0; subMeshIndex < SourceMesh.subMeshCount; subMeshIndex++)
            {
                if (destinationSubMeshes[subMeshIndex].vertexCount >= ushort.MaxValue)
                {
                    destinationIndexFormat = IndexFormat.UInt32;
                    break;
                }
            }

            var maxIndexBufferValue = destinationIndexFormat == IndexFormat.UInt16 ? (long)ushort.MaxValue : uint.MaxValue;
            var currentDestinationBaseVertex = 0;
            for (int subMeshIndex = 0; subMeshIndex < SourceMesh.subMeshCount; subMeshIndex++)
            {
                ref var destinationSubMesh = ref destinationSubMeshes.ElementAt(subMeshIndex);
                if (destinationSubMesh.vertexCount > 0)
                {
                    if (destinationSubMesh.firstVertex < currentDestinationBaseVertex ||
                        (long)destinationSubMesh.firstVertex + destinationSubMesh.vertexCount - currentDestinationBaseVertex >= maxIndexBufferValue)
                    {
                        currentDestinationBaseVertex = destinationSubMesh.firstVertex;
                    }
                    destinationSubMesh.baseVertex = currentDestinationBaseVertex;
                }
                else
                {
                    destinationSubMesh.baseVertex = 0;
                }
            }

            using var vertexAttributeDescriptors = SourceMesh.GetVertexAttributeDescriptors(Unity.Collections.Allocator.Temp);
            DestinationMesh.SetVertexBufferParams(destinationVertexCount, vertexAttributeDescriptors.AsArray());

            var destinationVertexPositions = DestinationMesh.GetVertexPositions();
            for (int i = 0; i < destinationVertexPositions.Length; i++)
            {
                destinationVertexPositions[i] = VertexPositionBuffer[destinationToSourceVertexIndex[i]];
            }

            SetVertexAttributeData(DestinationMesh, VertexAttribute.Normal, VertexNormalBuffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.Tangent, VertexTangentBuffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.Color, VertexColorBuffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.TexCoord0, VertexTexCoord0Buffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.TexCoord1, VertexTexCoord1Buffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.TexCoord2, VertexTexCoord2Buffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.TexCoord3, VertexTexCoord3Buffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.TexCoord4, VertexTexCoord4Buffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.TexCoord5, VertexTexCoord5Buffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.TexCoord6, VertexTexCoord6Buffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.TexCoord7, VertexTexCoord7Buffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.BlendWeight, VertexBlendWeightBuffer, destinationToSourceVertexIndex);
            SetVertexAttributeData(DestinationMesh, VertexAttribute.BlendIndices, VertexBlendIndicesBuffer.Reinterpret<int>(), destinationToSourceVertexIndex);

            if (DestinationBlendShapes.Capacity < BlendShapes.Length)
            {
                DestinationBlendShapes.Capacity = BlendShapes.Length;
            }

            for (int shapeIndex = 0; shapeIndex < BlendShapes.Length; shapeIndex++)
            {
                var sourceBlendShape = BlendShapes[shapeIndex];
                var sourceFrames = sourceBlendShape.Frames;

                UnsafeText destinationBlendShapeName = new(sourceBlendShape.Name.Length, Allocator);
                destinationBlendShapeName.CopyFrom(sourceBlendShape.Name);
                UnsafeList<BlendShapeFrameData> destinationFrames = new(sourceFrames.Length, Allocator);

                for (int frameIndex = 0; frameIndex < sourceFrames.Length; frameIndex++)
                {
                    var sourceFrame = sourceFrames[frameIndex];
                    var sourceDeltaVertices = sourceFrame.DeltaVertices;
                    var sourceDeltaNormals = sourceFrame.DeltaNormals;
                    var sourceDeltaTangents = sourceFrame.DeltaTangents;

                    UnsafeList<float3> destinationDeltaVertices = new(destinationVertexCount, Allocator);
                    UnsafeList<float3> destinationDeltaNormals = new(destinationVertexCount, Allocator);
                    UnsafeList<float3> destinationDeltaTangents = new(destinationVertexCount, Allocator);
                    destinationDeltaVertices.Resize(destinationVertexCount, NativeArrayOptions.UninitializedMemory);
                    destinationDeltaNormals.Resize(destinationVertexCount, NativeArrayOptions.UninitializedMemory);
                    destinationDeltaTangents.Resize(destinationVertexCount, NativeArrayOptions.UninitializedMemory);

                    for (int destinationVertexIndex = 0; destinationVertexIndex < destinationVertexCount; destinationVertexIndex++)
                    {
                        var sourceVertexIndex = destinationToSourceVertexIndex[destinationVertexIndex];
                        destinationDeltaVertices[destinationVertexIndex] = sourceDeltaVertices[sourceVertexIndex];
                        destinationDeltaNormals[destinationVertexIndex] = sourceDeltaNormals[sourceVertexIndex];
                        destinationDeltaTangents[destinationVertexIndex] = sourceDeltaTangents[sourceVertexIndex];
                    }

                    destinationFrames.Add(new()
                    {
                        Weight = sourceFrame.Weight,
                        DeltaVertices = destinationDeltaVertices,
                        DeltaNormals = destinationDeltaNormals,
                        DeltaTangents = destinationDeltaTangents,
                    });
                }
                DestinationBlendShapes.Add(new()
                {
                    Name = destinationBlendShapeName,
                    Frames = destinationFrames,
                });
            }

            var removedTriangles = DiscardedTriangle.Length == 0 ? 0 : DiscardedTriangle.CountBits(0, DiscardedTriangle.Length);
            DestinationMesh.SetIndexBufferParams(SourceMesh.GetIndexCount() - removedTriangles * 3, destinationIndexFormat);

            if (destinationIndexFormat == IndexFormat.UInt16)
            {
                WriteIndices16(destinationSubMeshes, destinationToSourceTriangleIndex, sourceToDestinationVertexIndex);
            }
            else
            {
                WriteIndices32(destinationSubMeshes, destinationToSourceTriangleIndex, sourceToDestinationVertexIndex);
            }

            DestinationMesh.subMeshCount = destinationSubMeshes.Length;
            for (int subMeshIndex = 0; subMeshIndex < destinationSubMeshes.Length; subMeshIndex++)
            {
                DestinationMesh.SetSubMesh(subMeshIndex, destinationSubMeshes[subMeshIndex]);
            }
        }

        void WriteIndices16(NativeArray<SubMeshDescriptor> destinationSubMeshes, NativeArray<int> destinationToSourceTriangleIndex, NativeArray<int> sourceToDestinationVertexIndex)
        {
            var destinationSubMeshTriangleStart = 0;
            var destinationIndices = DestinationMesh.GetIndexData<ushort>();
            for (int subMeshIndex = 0; subMeshIndex < SourceMesh.subMeshCount; subMeshIndex++)
            {
                var destinationSubMesh = destinationSubMeshes[subMeshIndex];
                if (destinationSubMesh.topology is MeshTopology.Triangles)
                {
                    var destinationSubMeshTriangleCount = destinationSubMesh.indexCount / 3;
                    for (int i = 0; i < destinationSubMeshTriangleCount; i++)
                    {
                        var sourceTriangle = Triangles[destinationToSourceTriangleIndex[destinationSubMeshTriangleStart + i]];
                        var destinationTriangle = new int3(
                            sourceToDestinationVertexIndex[sourceTriangle.x],
                            sourceToDestinationVertexIndex[sourceTriangle.y],
                            sourceToDestinationVertexIndex[sourceTriangle.z]) - destinationSubMesh.baseVertex;
                        var start = i * 3 + destinationSubMesh.indexStart;
                        destinationIndices[start + 0] = (ushort)destinationTriangle.x;
                        destinationIndices[start + 1] = (ushort)destinationTriangle.y;
                        destinationIndices[start + 2] = (ushort)destinationTriangle.z;
                    }
                    destinationSubMeshTriangleStart += destinationSubMeshTriangleCount;
                }
                else
                {
                    var sourceSubMesh = SourceMesh.GetSubMesh(subMeshIndex);
                    var dstSlice = destinationIndices.GetSubArray(destinationSubMesh.indexStart, destinationSubMesh.indexCount);
                    if (SourceMesh.indexFormat == IndexFormat.UInt16)
                    {
                        var srcSlice = SourceMesh.GetIndexData<ushort>().GetSubArray(sourceSubMesh.indexStart, sourceSubMesh.indexCount);
                        for (int i = 0; i < destinationSubMesh.indexCount; i++)
                        {
                            var dst = sourceToDestinationVertexIndex[srcSlice[i] + sourceSubMesh.baseVertex];
                            dstSlice[i] = dst >= 0 ? (ushort)(dst - destinationSubMesh.baseVertex) : (ushort)0;
                        }
                    }
                    else
                    {
                        var srcSlice = SourceMesh.GetIndexData<int>().GetSubArray(sourceSubMesh.indexStart, sourceSubMesh.indexCount);
                        for (int i = 0; i < destinationSubMesh.indexCount; i++)
                        {
                            var dst = sourceToDestinationVertexIndex[srcSlice[i] + sourceSubMesh.baseVertex];
                            dstSlice[i] = dst >= 0 ? (ushort)(dst - destinationSubMesh.baseVertex) : (ushort)0;
                        }
                    }
                }
            }
        }

        void WriteIndices32(NativeArray<SubMeshDescriptor> destinationSubMeshes, NativeArray<int> destinationToSourceTriangleIndex, NativeArray<int> sourceToDestinationVertexIndex)
        {
            var destinationSubMeshTriangleStart = 0;
            var destinationIndices = DestinationMesh.GetIndexData<int>();
            for (int subMeshIndex = 0; subMeshIndex < SourceMesh.subMeshCount; subMeshIndex++)
            {
                var destinationSubMesh = destinationSubMeshes[subMeshIndex];
                if (destinationSubMesh.topology is MeshTopology.Triangles)
                {
                    var destinationSubMeshTriangleCount = destinationSubMesh.indexCount / 3;
                    for (int i = 0; i < destinationSubMeshTriangleCount; i++)
                    {
                        var sourceTriangle = Triangles[destinationToSourceTriangleIndex[destinationSubMeshTriangleStart + i]];
                        var destinationTriangle = new int3(
                            sourceToDestinationVertexIndex[sourceTriangle.x],
                            sourceToDestinationVertexIndex[sourceTriangle.y],
                            sourceToDestinationVertexIndex[sourceTriangle.z]) - destinationSubMesh.baseVertex;
                        var start = i * 3 + destinationSubMesh.indexStart;
                        destinationIndices[start + 0] = destinationTriangle.x;
                        destinationIndices[start + 1] = destinationTriangle.y;
                        destinationIndices[start + 2] = destinationTriangle.z;
                    }
                    destinationSubMeshTriangleStart += destinationSubMeshTriangleCount;
                }
                else
                {
                    var sourceSubMesh = SourceMesh.GetSubMesh(subMeshIndex);
                    var dstSlice = destinationIndices.GetSubArray(destinationSubMesh.indexStart, destinationSubMesh.indexCount);
                    if (SourceMesh.indexFormat == IndexFormat.UInt16)
                    {
                        var srcSlice = SourceMesh.GetIndexData<ushort>().GetSubArray(sourceSubMesh.indexStart, sourceSubMesh.indexCount);
                        for (int i = 0; i < destinationSubMesh.indexCount; i++)
                        {
                            var dst = sourceToDestinationVertexIndex[srcSlice[i] + sourceSubMesh.baseVertex];
                            dstSlice[i] = dst >= 0 ? dst - destinationSubMesh.baseVertex : 0;
                        }
                    }
                    else
                    {
                        var srcSlice = SourceMesh.GetIndexData<int>().GetSubArray(sourceSubMesh.indexStart, sourceSubMesh.indexCount);
                        for (int i = 0; i < destinationSubMesh.indexCount; i++)
                        {
                            var dst = sourceToDestinationVertexIndex[srcSlice[i] + sourceSubMesh.baseVertex];
                            dstSlice[i] = dst >= 0 ? dst - destinationSubMesh.baseVertex : 0;
                        }
                    }
                }
            }
        }

        static void SetVertexAttributeData(Mesh.MeshData mesh, VertexAttribute vertexAttribute, NativeArray<float4> vertexAttributeData, NativeArray<int> destinationToSourceVertexIndex)
        {
            if (!mesh.HasVertexAttribute(vertexAttribute)) return;
            var format = mesh.GetVertexAttributeFormat(vertexAttribute);
            var dimension = mesh.GetVertexAttributeDimension(vertexAttribute);
            var streamIndex = mesh.GetVertexAttributeStream(vertexAttribute);
            var stream = mesh.GetVertexData<byte>(streamIndex);
            var offset = mesh.GetVertexAttributeOffset(vertexAttribute);
            var stride = mesh.GetVertexBufferStride(streamIndex);

            for (int i = 0; i < mesh.vertexCount; i++)
            {
                SetVertexAttributeDataElement(stream, stride, offset, format, dimension, i, vertexAttributeData[destinationToSourceVertexIndex[i]]);
            }
        }

        static void SetVertexAttributeData(Mesh.MeshData mesh, VertexAttribute vertexAttribute, ReadOnlySpan<float> vertexAttributeData, NativeArray<int> destinationToSourceVertexIndex)
        {
            if (!mesh.HasVertexAttribute(vertexAttribute)) return;
            var format = mesh.GetVertexAttributeFormat(vertexAttribute);
            var dimension = mesh.GetVertexAttributeDimension(vertexAttribute);
            var streamIndex = mesh.GetVertexAttributeStream(vertexAttribute);
            var stream = mesh.GetVertexData<byte>(streamIndex);
            var offset = mesh.GetVertexAttributeOffset(vertexAttribute);
            var stride = mesh.GetVertexBufferStride(streamIndex);

            for (int i = 0; i < mesh.vertexCount; i++)
            {
                var sourceIndex = destinationToSourceVertexIndex[i];
                SetVertexAttributeDataElement(stream, stride, offset, format, i, vertexAttributeData.Slice(dimension * sourceIndex, dimension));
            }
        }

        static void SetVertexAttributeData(Mesh.MeshData mesh, VertexAttribute vertexAttribute, ReadOnlySpan<int> vertexAttributeData, NativeArray<int> destinationToSourceVertexIndex)
        {
            if (!mesh.HasVertexAttribute(vertexAttribute)) return;
            var format = mesh.GetVertexAttributeFormat(vertexAttribute);
            var dimension = mesh.GetVertexAttributeDimension(vertexAttribute);
            var streamIndex = mesh.GetVertexAttributeStream(vertexAttribute);
            var stream = mesh.GetVertexData<byte>(streamIndex);
            var offset = mesh.GetVertexAttributeOffset(vertexAttribute);
            var stride = mesh.GetVertexBufferStride(streamIndex);

            for (int i = 0; i < mesh.vertexCount; i++)
            {
                var sourceIndex = destinationToSourceVertexIndex[i];
                SetVertexAttributeDataElement(stream, stride, offset, format, i, vertexAttributeData.Slice(dimension * sourceIndex, dimension));
            }
        }

        public static unsafe void SetVertexAttributeDataElement(NativeArray<byte> stream, int stride, int offset, VertexAttributeFormat format, int dimension, int vertexIndex, float4 value)
        {
            SetVertexAttributeDataElement(stream, stride, offset, format, vertexIndex, new ReadOnlySpan<float>(&value, dimension));
        }

        public static unsafe void SetVertexAttributeDataElement(NativeArray<byte> stream, int stride, int offset, VertexAttributeFormat format, int vertexIndex, ReadOnlySpan<float> value)
        {
            var ptr = (byte*)stream.GetUnsafePtr() + (stride * vertexIndex + offset);
            switch (format)
            {
                case VertexAttributeFormat.Float32:
                    {
                        var vertexComponents = (float*)ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = value[i];
                    }
                    break;
                case VertexAttributeFormat.Float16:
                    {
                        var vertexComponents = (half*)ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = (half)value[i];
                    }
                    break;
                case VertexAttributeFormat.UNorm8:
                    {
                        var vertexComponents = ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = (byte)math.round(math.saturate(value[i]) * byte.MaxValue);
                    }
                    break;
                case VertexAttributeFormat.SNorm8:
                    {
                        var vertexComponents = (sbyte*)ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = (sbyte)math.round(math.clamp(value[i], -1f, 1f) * sbyte.MaxValue);
                    }
                    break;
                case VertexAttributeFormat.UNorm16:
                    {
                        var vertexComponents = (ushort*)ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = (ushort)math.round(math.saturate(value[i]) * ushort.MaxValue);
                    }
                    break;
                case VertexAttributeFormat.SNorm16:
                    {
                        var vertexComponents = (short*)ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = (short)math.round(math.clamp(value[i], -1f, 1f) * short.MaxValue);
                    }
                    break;
                default:
                    throw new NotSupportedException($"The assigned {nameof(VertexAttributeFormat)} is not supported yet.");
            }
        }

        public static unsafe void SetVertexAttributeDataElement(NativeArray<byte> stream, int stride, int offset, VertexAttributeFormat format, int vertexIndex, ReadOnlySpan<int> value)
        {
            var ptr = (byte*)stream.GetUnsafePtr() + (stride * vertexIndex + offset);
            switch (format)
            {
                case VertexAttributeFormat.UInt8:
                    {
                        var vertexComponents = ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = (byte)value[i];
                    }
                    break;
                case VertexAttributeFormat.SInt8:
                    {
                        var vertexComponents = (sbyte*)ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = (sbyte)value[i];
                    }
                    break;
                case VertexAttributeFormat.UInt16:
                    {
                        var vertexComponents = (ushort*)ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = (ushort)value[i];
                    }
                    break;
                case VertexAttributeFormat.SInt16:
                    {
                        var vertexComponents = (short*)ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = (short)value[i];
                    }
                    break;
                case VertexAttributeFormat.UInt32:
                    {
                        var vertexComponents = (uint*)ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = (uint)value[i];
                    }
                    break;
                case VertexAttributeFormat.SInt32:
                    {
                        var vertexComponents = (int*)ptr;
                        for (int i = 0; i < value.Length; i++) vertexComponents[i] = value[i];
                    }
                    break;
                default:
                    throw new NotSupportedException($"The assigned {nameof(VertexAttributeFormat)} is not supported yet.");
            }
        }
    }
}
