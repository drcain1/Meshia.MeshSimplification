using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace MeshiaKai.MeshSimplification
{
    [BurstCompile]
    struct RemoveHighCostSmartLinksJob : IJobParallelForDefer
    {
        [ReadOnly]
        public NativeArray<float4> VertexNormalBuffer;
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

        public float VertexLinkMinNormalDot;
        public float VertexLinkColorDistance;
        public float VertexLinkUvDistance;

        public NativeArray<UnsafeList<int2>> SubMeshSmartLinkLists;

        public void Execute(int subMeshIndex)
        {
            ref var subMeshSmartLinkList = ref SubMeshSmartLinkLists.ElementAt(subMeshIndex);
            var subMeshSmartLinkIndex = 0;

            var squaredMaxColorDistance = VertexLinkColorDistance * VertexLinkColorDistance;
            var squaredMaxUvDistance = VertexLinkUvDistance * VertexLinkUvDistance;

            while (subMeshSmartLinkIndex < subMeshSmartLinkList.Length)
            {
                var link = subMeshSmartLinkList[subMeshSmartLinkIndex];
                if (
                       (VertexNormalBuffer.Length == 0 || VertexLinkMinNormalDot <= NormalDot(link))
                    && (VertexColorBuffer.Length == 0 || SquaredDistance(VertexColorBuffer, link) < squaredMaxColorDistance)
                    && (VertexTexCoord0Buffer.Length == 0 || SquaredDistance(VertexTexCoord0Buffer, link) < squaredMaxUvDistance)
                    && (VertexTexCoord1Buffer.Length == 0 || SquaredDistance(VertexTexCoord1Buffer, link) < squaredMaxUvDistance)
                    && (VertexTexCoord2Buffer.Length == 0 || SquaredDistance(VertexTexCoord2Buffer, link) < squaredMaxUvDistance)
                    && (VertexTexCoord3Buffer.Length == 0 || SquaredDistance(VertexTexCoord3Buffer, link) < squaredMaxUvDistance)
                    && (VertexTexCoord4Buffer.Length == 0 || SquaredDistance(VertexTexCoord4Buffer, link) < squaredMaxUvDistance)
                    && (VertexTexCoord5Buffer.Length == 0 || SquaredDistance(VertexTexCoord5Buffer, link) < squaredMaxUvDistance)
                    && (VertexTexCoord6Buffer.Length == 0 || SquaredDistance(VertexTexCoord6Buffer, link) < squaredMaxUvDistance)
                    && (VertexTexCoord7Buffer.Length == 0 || SquaredDistance(VertexTexCoord7Buffer, link) < squaredMaxUvDistance)
                    )
                {
                    subMeshSmartLinkIndex++;
                }
                else
                {
                    subMeshSmartLinkList.RemoveAtSwapBack(subMeshSmartLinkIndex);
                }
            }
        }
        float NormalDot(int2 link)
        {
            return math.dot(VertexNormalBuffer[link.x].xyz, VertexNormalBuffer[link.y].xyz);
        }
        static float SquaredDistance(NativeArray<float4> buffer, int2 link)
        {
            return math.distancesq(buffer[link.x], buffer[link.y]);
        }
    }
}


