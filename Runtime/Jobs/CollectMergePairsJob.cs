using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
namespace MeshiaKai.MeshSimplification
{
    [BurstCompile]
    struct CollectMergePairsJob : IJob
    {
        [ReadOnly]
        public NativeHashSet<int2> Edges;
        [ReadOnly]
        public NativeHashSet<int2> SmartLinks;
        public bool UseSmartLinks;
        public NativeList<int2> MergePairs;

        public void Execute()
        {

            var maxPairCount = Edges.Count + (UseSmartLinks ? SmartLinks.Count : 0);


            MergePairs.Clear();
            if (MergePairs.Capacity < maxPairCount)
            {
                MergePairs.Capacity = maxPairCount;
            }

            if (UseSmartLinks)
            {
                foreach (var link in SmartLinks)
                {
                    if (!(Edges.Contains(link) || Edges.Contains(link.yx)))
                    {
                        MergePairs.AddNoResize(link);
                    }
                }
            }

            foreach (var pair in Edges)
            {
                if (pair.x == pair.y)
                {
                    continue;
                }
                if (pair.x < pair.y)
                {
                    MergePairs.AddNoResize(pair);
                }
                else
                {
                    if (!Edges.Contains(pair.yx))
                    {
                        MergePairs.AddNoResize(pair.yx);
                    }
                }
            }
        }
    }
}


