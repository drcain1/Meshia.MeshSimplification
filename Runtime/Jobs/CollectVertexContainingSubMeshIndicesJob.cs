using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

namespace MeshiaKai.MeshSimplification
{
    // Collect exact per-vertex submesh bitmasks from each submesh's index buffer rather than
    // [firstVertex, firstVertex + vertexCount), which over-marks interleaved multi-submesh vertices.
    [BurstCompile]
    struct CollectVertexContainingSubMeshIndicesJob : IJob
    {
        [ReadOnly] public Mesh.MeshData Mesh;

        public NativeList<uint> VertexContainingSubMeshIndices;

        public void Execute()
        {
            VertexContainingSubMeshIndices.Clear();
            VertexContainingSubMeshIndices.Resize(Mesh.vertexCount, NativeArrayOptions.ClearMemory);
            var limit = Mesh.subMeshCount < 32 ? Mesh.subMeshCount : 32;
            var masks = VertexContainingSubMeshIndices.AsArray();
            switch (Mesh.indexFormat)
            {
                case IndexFormat.UInt16:
                    {
                        var indexBuffer = Mesh.GetIndexData<ushort>();
                        for (int subMeshIndex = 0; subMeshIndex < limit; subMeshIndex++)
                        {
                            var subMesh = Mesh.GetSubMesh(subMeshIndex);
                            uint bit = 1u << subMeshIndex;
                            var subMeshIndices = indexBuffer.GetSubArray(subMesh.indexStart, subMesh.indexCount);
                            for (int i = 0; i < subMeshIndices.Length; i++)
                            {
                                var vertexIndex = subMesh.baseVertex + subMeshIndices[i];
                                if ((uint)vertexIndex < (uint)masks.Length)
                                {
                                    masks[vertexIndex] |= bit;
                                }
                            }
                        }
                    }
                    break;
                case IndexFormat.UInt32:
                    {
                        var indexBuffer = Mesh.GetIndexData<int>();
                        for (int subMeshIndex = 0; subMeshIndex < limit; subMeshIndex++)
                        {
                            var subMesh = Mesh.GetSubMesh(subMeshIndex);
                            uint bit = 1u << subMeshIndex;
                            var subMeshIndices = indexBuffer.GetSubArray(subMesh.indexStart, subMesh.indexCount);
                            for (int i = 0; i < subMeshIndices.Length; i++)
                            {
                                var vertexIndex = subMesh.baseVertex + subMeshIndices[i];
                                if ((uint)vertexIndex < (uint)masks.Length)
                                {
                                    masks[vertexIndex] |= bit;
                                }
                            }
                        }
                    }
                    break;
            }
        }
    }
}