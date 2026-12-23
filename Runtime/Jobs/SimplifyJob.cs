using System;
using Unity.Burst;
using Unity.Burst.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Mathematics.Geometry;
using Unity.Profiling;
using UnityEngine;
namespace MeshiaKai.MeshSimplification
{
    [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
    partial struct SimplifyJob : IJob
    {
        [BurstCompile]
        internal static class ProfilerMarkers
        {
            public static readonly ProfilerMarker MergeVertexAttributeData = new(nameof(MergeVertexAttributeData));
            public static readonly ProfilerMarker ResolveMergedVertexReferences = new(nameof(ResolveMergedVertexReferences));
            public static readonly ProfilerMarker CollectMergedVertexContainingTriangles = new(nameof(CollectMergedVertexContainingTriangles));
            public static readonly ProfilerMarker RecomputeMerges = new(nameof(RecomputeMerges));
            public static readonly ProfilerMarker ApplyMerge = new(nameof(ApplyMerge));
            public static readonly ProfilerMarker DiscardNonReferencedVertices = new(nameof(DiscardNonReferencedVertices));
        }
        public NativeArray<float3> VertexPositionBuffer;
        public NativeArray<float4> VertexNormalBuffer;
        public NativeArray<float4> VertexTangentBuffer;
        public NativeArray<float4> VertexColorBuffer;
        public NativeArray<float4> VertexTexCoord0Buffer;
        public NativeArray<float4> VertexTexCoord1Buffer;
        public NativeArray<float4> VertexTexCoord2Buffer;
        public NativeArray<float4> VertexTexCoord3Buffer;
        public NativeArray<float4> VertexTexCoord4Buffer;
        public NativeArray<float4> VertexTexCoord5Buffer;
        public NativeArray<float4> VertexTexCoord6Buffer;
        public NativeArray<float4> VertexTexCoord7Buffer;

        public NativeArray<float> VertexBlendWeightBuffer;
        public NativeArray<uint> VertexBlendIndicesBuffer;

        public NativeArray<uint> VertexContainingSubMeshIndices;


        public NativeList<BlendShapeData> BlendShapes;

        public NativeArray<int3> Triangles;
        public NativeArray<int> VertexVersions;
        public NativeArray<ErrorQuadric> VertexErrorQuadrics;
        public NativeParallelMultiHashMap<int, int> VertexContainingTriangles;
        public NativeParallelMultiHashMap<int, int> VertexMergeOpponentVertices;
        public NativeBitArray VertexIsBorderEdgeBits;
        public NativeMinPriorityQueue<VertexMerge> VertexMerges;
        public MeshSimplifierOptions Options;

        public NativeBitArray DiscardedVertex;

        public NativeBitArray DiscardedTriangle;
        public NativeBitArray PreserveBorderEdgesBoneIndices;

        public NativeArray<float3> TriangleNormals;
        public NativeHashSet<int2> SmartLinks;
        [ReadOnly]
        public NativeArray<int> UvLoopSourceToTarget;
        public NativeArray<int> UvLoopDiagnostics;
        public bool AllowUvLoopFallback;
        public NativeArray<ulong> BlenderTraceLineage;
        public NativeList<BlenderCollapseTraceRecord> BlenderTraceRecords;
        public NativeArray<int> BlenderTraceState;
        public bool BlenderTraceEnabled;
        [ReadOnly]

        public Mesh.MeshData Mesh;

        public MeshSimplificationTarget SimplificationTarget;
        private int VertexCount;
        private int TriangleCount;
        private UnsafeList<BlenderErrorQuadric> BlenderErrorQuadrics;
        bool UseBlenderDecimate;
        // FA-QEM owns its queue and invalidation.  Keeping this separate is
        // important: the legacy merge factory performs a full candidate pass.
        bool UseFaQem;
        MergeFactory MergeFactory => new()
        {
            VertexPositionBuffer = VertexPositionBuffer,
            VertexNormalBuffer = VertexNormalBuffer,
            VertexBlendWeightBuffer = VertexBlendWeightBuffer,
            VertexBlendIndicesBuffer = VertexBlendIndicesBuffer,
            VertexErrorQuadrics = VertexErrorQuadrics,
            TriangleNormals = TriangleNormals,
            VertexContainingTriangles = VertexContainingTriangles,

            VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
            PreserveBorderEdgesBoneIndices = PreserveBorderEdgesBoneIndices,
            PreserveBorderEdges = Options.PreserveBorderEdges,
            PreserveSurfaceCurvature = Options.PreserveSurfaceCurvature,
        };

        readonly PreservedVertexPredicator PreservedVertexPredicator => new()
        {
            VertexBlendWeightBuffer = VertexBlendWeightBuffer,
            VertexBlendIndicesBuffer = VertexBlendIndicesBuffer,
            VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
            PreserveBorderEdgesBoneIndices = PreserveBorderEdgesBoneIndices,
            VertexBoneCount = VertexPositionBuffer.Length > 0 ? VertexBlendIndicesBuffer.Length / VertexPositionBuffer.Length : 0,
            PreserveBorderEdges = Options.PreserveBorderEdges,
            AllowUnsafeGeometry = Options.AllowUnsafeGeometry,
        };

        public void Execute()
        {
            UseBlenderDecimate = false;
            using var visibilityBoneLookup = BuildVisibilityBoneLookup();
            VisibilityBoneLookup = visibilityBoneLookup;
            VertexCount = DiscardedVertex.Length - DiscardedVertex.CountBits(0, DiscardedVertex.Length);
            TriangleCount = DiscardedTriangle.Length - DiscardedTriangle.CountBits(0, DiscardedTriangle.Length);
            switch (SimplificationTarget.Kind)
            {
                case MeshSimplificationTargetKind.RelativeVertexCount:
                    {
                        var targetVertexCount = (int)(Mesh.vertexCount * SimplificationTarget.Value);
                        while (targetVertexCount < VertexCount && VertexMerges.TryDequeue(out var merge))
                        {
                            if (IsValidMerge(merge))
                            {
                                ApplyMerge(merge);
                            }
                        }
                    }
                    break;
                case MeshSimplificationTargetKind.AbsoluteVertexCount:
                    {
                        var targetVertexCount = (int)SimplificationTarget.Value;
                        while (targetVertexCount < VertexCount && VertexMerges.TryDequeue(out var merge))
                        {
                            if (IsValidMerge(merge))
                            {
                                ApplyMerge(merge);
                            }
                        }
                    }
                    break;
                case MeshSimplificationTargetKind.ScaledTotalError:
                    {

                        var vertexPositions = Mesh.GetVertexPositions();

                        MinMaxAABB bounds = new()
                        {
                            Max = float.NegativeInfinity,
                            Min = float.PositiveInfinity,
                        };

                        for (int vertexIndex = 0; vertexIndex < vertexPositions.Length; vertexIndex++)
                        {
                            if (DiscardedVertex.IsSet(vertexIndex))
                            {
                                continue;
                            }
                            bounds.Encapsulate(vertexPositions[vertexIndex]);
                        }

                        if (!bounds.IsValid)
                        {
                            return;
                        }

                        var boundsScale = math.lengthsq(bounds.Extents);
                        var vertexCountScale = Mesh.vertexCount;
                        var maxTotalError = SimplificationTarget.Value * boundsScale * vertexCountScale;
                        var totalError = 0f;

                        while (VertexMerges.TryPeek(out var merge) && totalError + merge.Cost < maxTotalError)
                        {
                            VertexMerges.Dequeue();
                            if (IsValidMerge(merge))
                            {
                                ApplyMerge(merge);
                                totalError += merge.Cost;
                            }
                        }
                    }
                    break;
                case MeshSimplificationTargetKind.AbsoluteTotalError:
                    {
                        var maxTotalError = SimplificationTarget.Value;
                        var totalError = 0f;

                        while (VertexMerges.TryPeek(out var merge) && totalError + merge.Cost < maxTotalError)
                        {
                            VertexMerges.Dequeue();
                            if (IsValidMerge(merge))
                            {
                                ApplyMerge(merge);
                                totalError += merge.Cost;
                            }
                        }
                    }
                    break;

                case MeshSimplificationTargetKind.RelativeTriangleCount:
                    {
                        var targetTriangleCount = (int)(Triangles.Length * SimplificationTarget.Value);
                        while (targetTriangleCount < TriangleCount && VertexMerges.TryDequeue(out var merge))
                        {
                            if (IsValidMerge(merge))
                            {
                                ApplyMerge(merge);
                            }
                        }
                    }
                    break;
                case MeshSimplificationTargetKind.AbsoluteTriangleCount:
                    {
                        var targetTriangleCount = (int)SimplificationTarget.Value;
                        while (targetTriangleCount < TriangleCount && VertexMerges.TryDequeue(out var merge))
                        {
                            if (IsValidMerge(merge))
                            {
                                ApplyMerge(merge);
                            }
                        }
                    }
                    break;
                case MeshSimplificationTargetKind.BlenderDecimateRatio:
                    {
                        var ratio = math.saturate(SimplificationTarget.Value);
                        if (ratio >= 1f)
                        {
                            break;
                        }

                        var targetTriangleCount = (int)(TriangleCount * ratio);
                        RunBlenderDecimate(targetTriangleCount);
                    }
                    break;
                case MeshSimplificationTargetKind.UvLoopDissolveTriangleCount:
                    {
                        var targetTriangleCount = math.max(0, (int)SimplificationTarget.Value);
                        if (targetTriangleCount >= TriangleCount)
                        {
                            break;
                        }

                        if (UvLoopDiagnostics[UvLoopDissolveDiagnostics.LoopPhaseStopped] == 0 &&
                            UvLoopSourceToTarget.Length == VertexPositionBuffer.Length)
                        {
                            ApplyUvLoopDissolveMappings();
                        }

                        if (AllowUvLoopFallback && targetTriangleCount < TriangleCount)
                        {
                            UvLoopDiagnostics[UvLoopDissolveDiagnostics.UsedBlenderFallback] = 1;
                            RunBlenderDecimate(targetTriangleCount);
                        }
                    }
                    break;
                case MeshSimplificationTargetKind.FaQemTriangleCount:
                    {
                        RunFaQem(math.max(0, (int)SimplificationTarget.Value));
                    }
                    break;
            }
        }

        void ApplyUvLoopDissolveMappings()
        {
            for (var source = 0; source < UvLoopSourceToTarget.Length; source++)
            {
                var target = UvLoopSourceToTarget[source];
                if (target < 0 || target == source || IsDiscardedVertex(source) ||
                    IsDiscardedVertex(target) || !IsTopologicalEdge(source, target))
                {
                    continue;
                }

                ApplyMerge(new VertexMerge
                {
                    VertexAIndex = target,
                    VertexBIndex = source,
                    VertexAVersion = VertexVersions[target],
                    VertexBVersion = VertexVersions[source],
                    Position = VertexPositionBuffer[target],
                    Cost = 0f,
                }, preserveVertexAAttributes: true);
            }
        }

        void RunBlenderDecimate(int targetTriangleCount)
        {
            UseBlenderDecimate = true;
            using var blenderErrorQuadrics = new UnsafeList<BlenderErrorQuadric>(
                VertexPositionBuffer.Length,
                Allocator.Temp,
                NativeArrayOptions.ClearMemory);
            blenderErrorQuadrics.Resize(VertexPositionBuffer.Length, NativeArrayOptions.ClearMemory);
            BlenderErrorQuadrics = blenderErrorQuadrics;
            PrepareBlenderDecimate();
            while (targetTriangleCount < TriangleCount && VertexMerges.TryDequeue(out var merge))
            {
                if (!HasValidVersion(merge))
                {
                    continue;
                }
                if (merge.Cost == float.MaxValue)
                {
                    break;
                }
                if (IsBlenderCollapseValid(merge))
                {
                    RecordAcceptedBlenderCollapse(merge);
                    ApplyMerge(merge);
                }
            }
        }

        /*
         * Blender-compatible collapse policy.
         *
         * Derived from Blender 5.2's bmesh_decimate_collapse.cc and its
         * BM_mesh_decimate_collapse entry point. Blender is licensed under
         * GPL-2.0-or-later; this port of that policy carries the same terms.
         */
        void PrepareBlenderDecimate()
        {
            RebuildBlenderQuadrics();
            VertexMerges.Clear();
            VertexMergeOpponentVertices.Clear();

            using var queuedEdges = new UnsafeHashSet<int2>(math.max(TriangleCount * 3, 1), Allocator.Temp);
            for (var triangleIndex = 0; triangleIndex < Triangles.Length; triangleIndex++)
            {
                if (IsDiscardedTriangle(triangleIndex))
                {
                    continue;
                }

                var triangle = Triangles[triangleIndex];
                for (var edgeIndex = 0; edgeIndex < 3; edgeIndex++)
                {
                    var a = triangle[edgeIndex];
                    var b = triangle[(edgeIndex + 1) % 3];
                    if (a == b || IsDiscardedVertex(a) || IsDiscardedVertex(b))
                    {
                        continue;
                    }

                    var edge = new int2(math.min(a, b), math.max(a, b));
                    if (!queuedEdges.Add(edge))
                    {
                        continue;
                    }

                    VertexMergeOpponentVertices.Add(edge.x, edge.y);
                    VertexMergeOpponentVertices.Add(edge.y, edge.x);
                    EnqueueBlenderMerge(edge.x, edge.y);
                }
            }
        }

        void RebuildBlenderQuadrics()
        {
            for (var triangleIndex = 0; triangleIndex < Triangles.Length; triangleIndex++)
            {
                if (IsDiscardedTriangle(triangleIndex))
                {
                    continue;
                }

                var triangle = Triangles[triangleIndex];
                var a = VertexPositionBuffer[triangle.x];
                var b = VertexPositionBuffer[triangle.y];
                var c = VertexPositionBuffer[triangle.z];
                var normal = math.normalizesafe(math.cross(b - a, c - a));
                TriangleNormals[triangleIndex] = normal;
                if (math.lengthsq(normal) == 0f)
                {
                    continue;
                }

                var quadric = new BlenderErrorQuadric((double3)normal, (double3)(a + b + c) / 3.0);
                BlenderErrorQuadrics.ElementAt(triangle.x) += quadric;
                BlenderErrorQuadrics.ElementAt(triangle.y) += quadric;
                BlenderErrorQuadrics.ElementAt(triangle.z) += quadric;
            }

            using var visitedEdges = new UnsafeHashSet<int2>(math.max(TriangleCount * 3, 1), Allocator.Temp);
            for (var triangleIndex = 0; triangleIndex < Triangles.Length; triangleIndex++)
            {
                if (IsDiscardedTriangle(triangleIndex))
                {
                    continue;
                }

                var triangle = Triangles[triangleIndex];
                AddBlenderBoundaryQuadric(visitedEdges, triangle.x, triangle.y, triangleIndex);
                AddBlenderBoundaryQuadric(visitedEdges, triangle.y, triangle.z, triangleIndex);
                AddBlenderBoundaryQuadric(visitedEdges, triangle.z, triangle.x, triangleIndex);
            }
        }

        void AddBlenderBoundaryQuadric(UnsafeHashSet<int2> visitedEdges, int vertexA, int vertexB, int triangleIndex)
        {
            var edge = new int2(math.min(vertexA, vertexB), math.max(vertexA, vertexB));
            if (!visitedEdges.Add(edge) || CountSharedActiveTriangles(edge.x, edge.y) != 1)
            {
                return;
            }

            var a = VertexPositionBuffer[edge.x];
            var b = VertexPositionBuffer[edge.y];
            var edgePlaneNormal = math.normalizesafe(math.cross(b - a, TriangleNormals[triangleIndex]));
            if (math.lengthsq(edgePlaneNormal) == 0f)
            {
                return;
            }

            const float boundaryPreserveWeight = 100f;
            var boundaryQuadric = new BlenderErrorQuadric((double3)edgePlaneNormal, (double3)(a + b) * 0.5) * boundaryPreserveWeight;
            BlenderErrorQuadrics.ElementAt(edge.x) += boundaryQuadric;
            BlenderErrorQuadrics.ElementAt(edge.y) += boundaryQuadric;
        }

        void EnqueueBlenderMerge(int vertexA, int vertexB)
        {
            if (vertexA == vertexB || IsDiscardedVertex(vertexA) || IsDiscardedVertex(vertexB))
            {
                return;
            }

            var edge = new int2(math.min(vertexA, vertexB), math.max(vertexA, vertexB));
            if (!IsTopologicalEdge(edge.x, edge.y) || !TryComputeBlenderMerge(edge, out var position, out var cost))
            {
                return;
            }

            VertexMerges.Enqueue(new VertexMerge
            {
                VertexAIndex = edge.x,
                VertexBIndex = edge.y,
                VertexAVersion = VertexVersions[edge.x],
                VertexBVersion = VertexVersions[edge.y],
                Position = position,
                Cost = cost,
            });
        }

        readonly bool TryComputeBlenderMerge(int2 edge, out float3 position, out float cost)
        {
            var quadric = BlenderErrorQuadrics[edge.x] + BlenderErrorQuadrics[edge.y];
            var positionX = (double3)VertexPositionBuffer[edge.x];
            var positionY = (double3)VertexPositionBuffer[edge.y];
            if (!quadric.TryOptimize(out var optimizedPosition))
            {
                optimizedPosition = (positionX + positionY) * 0.5;
            }

            cost = (float)math.abs(quadric.Evaluate(optimizedPosition));
            if (!IsSkinningCollapseValid(edge.x, edge.y, (float3)optimizedPosition, out var skinningPenalty))
            {
                position = default;
                return false;
            }
            if (cost < 1e-12f)
            {
                var edgeLength = math.distance(VertexPositionBuffer[edge.x], VertexPositionBuffer[edge.y]);
                var normalDot = VertexNormalBuffer.Length == 0
                    ? 1f
                    : math.abs(math.dot(VertexNormalBuffer[edge.x].xyz, VertexNormalBuffer[edge.y].xyz));

                // MESH_OT_decimate always supplies weights. With the default
                // full selection both endpoint weights are 1 and the default
                // vertex-group factor is 1, producing Blender's factor of 3.
                cost = ComputeBlenderTopologyFallbackCost(edgeLength, normalDot, cost);
            }

            // Blender's fallback above replaces the geometric cost for flat or
            // singular quadrics. Apply the skinning term afterwards so the
            // protection cannot be silently discarded on that path. The
            // Blender quadric is evaluated in world coordinates (its plane
            // inputs use world positions), so skinningPenalty already carries
            // the matching world edge-length scale.
            if (Options.SkinningProtection.Enabled)
                cost += Options.SkinningProtection.Strength * skinningPenalty * skinningPenalty;

            position = (float3)optimizedPosition;
            return math.all(math.isfinite(position)) && math.isfinite(cost);
        }

        internal static float ComputeBlenderTopologyFallbackCost(float edgeLength, float normalDot, float quadricCost)
        {
            const float floatEpsilon = 1.192092896e-07f;
            return (normalDot / math.min(-edgeLength, -floatEpsilon) - quadricCost) * 3f;
        }

        readonly bool IsTopologicalEdge(int vertexA, int vertexB)
        {
            return CountSharedActiveTriangles(vertexA, vertexB) != 0;
        }

        readonly int CountSharedActiveTriangles(int vertexA, int vertexB)
        {
            var count = 0;
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertexA))
            {
                if (!IsDiscardedTriangle(triangleIndex) && math.any(Triangles[triangleIndex] == vertexB))
                {
                    count++;
                }
            }
            return count;
        }

        readonly bool IsBlenderTopologicallyValid(int vertexA, int vertexB)
        {
            var sharedFaceCount = CountSharedActiveTriangles(vertexA, vertexB);
            if (sharedFaceCount is < 1 or > 2 || HasNonManifoldIncidentEdge(vertexA) || HasNonManifoldIncidentEdge(vertexB))
            {
                return false;
            }

            using var validCommonNeighbors = new UnsafeHashSet<int>(2, Allocator.Temp);
            using var vertexANeighbors = new UnsafeHashSet<int>(16, Allocator.Temp);

            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertexA))
            {
                if (IsDiscardedTriangle(triangleIndex))
                {
                    continue;
                }

                var triangle = Triangles[triangleIndex];
                for (var i = 0; i < 3; i++)
                {
                    var neighbor = triangle[i];
                    if (neighbor != vertexA)
                    {
                        vertexANeighbors.Add(neighbor);
                    }
                    if (neighbor != vertexA && neighbor != vertexB && math.any(triangle == vertexB))
                    {
                        validCommonNeighbors.Add(neighbor);
                    }
                }
            }

            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertexB))
            {
                if (IsDiscardedTriangle(triangleIndex))
                {
                    continue;
                }

                var triangle = Triangles[triangleIndex];
                for (var i = 0; i < 3; i++)
                {
                    var neighbor = triangle[i];
                    if (neighbor != vertexB && vertexANeighbors.Contains(neighbor) && !validCommonNeighbors.Contains(neighbor))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        readonly bool HasNonManifoldIncidentEdge(int vertex)
        {
            using var neighbors = new UnsafeHashSet<int>(16, Allocator.Temp);
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (IsDiscardedTriangle(triangleIndex))
                {
                    continue;
                }

                var triangle = Triangles[triangleIndex];
                for (var i = 0; i < 3; i++)
                {
                    if (triangle[i] != vertex)
                    {
                        neighbors.Add(triangle[i]);
                    }
                }
            }

            foreach (var neighbor in neighbors)
            {
                if (CountSharedActiveTriangles(vertex, neighbor) > 2)
                {
                    return true;
                }
            }
            return false;
        }

        readonly bool WillBlenderCollapseFlip(VertexMerge merge, int vertex, int opponentVertex)
        {
            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (IsDiscardedTriangle(triangleIndex))
                {
                    continue;
                }

                var triangle = Triangles[triangleIndex];
                if (math.any(triangle == opponentVertex))
                {
                    continue;
                }

                int previousVertex;
                int nextVertex;
                if (triangle.x == vertex)
                {
                    previousVertex = triangle.z;
                    nextVertex = triangle.y;
                }
                else if (triangle.y == vertex)
                {
                    previousVertex = triangle.x;
                    nextVertex = triangle.z;
                }
                else
                {
                    previousVertex = triangle.y;
                    nextVertex = triangle.x;
                }

                var previous = VertexPositionBuffer[previousVertex];
                var next = VertexPositionBuffer[nextVertex];
                var other = previous - next;
                var existing = math.cross(other, previous - VertexPositionBuffer[vertex]);
                var optimized = math.cross(other, previous - merge.Position);
                if (math.dot(existing, optimized) <= (math.lengthsq(existing) + math.lengthsq(optimized)) * 0.01f)
                {
                    return true;
                }
            }
            return false;
        }

        readonly bool IsValidMerge(VertexMerge merge)
        {
            var vertexA = merge.VertexAIndex;
            var vertexB = merge.VertexBIndex;
            bool versionCheck = HasValidVersion(merge);
            if (!versionCheck)
            {
                return false;
            }
            if (UseBlenderDecimate)
            {
                return IsBlenderCollapseValid(merge);
            }
            if (Options.AllowUnsafeGeometry) return math.all(math.isfinite(merge.Position));
            if (WillMakeContainingTriangleFlipped(merge, vertexA, vertexB))
            {
                return false;
            }
            if (WillMakeContainingTriangleFlipped(merge, vertexB, vertexA))
            {
                return false;
            }
            return true;
        }

        readonly bool IsBlenderCollapseValid(VertexMerge merge)
        {
            return IsBlenderTopologicallyValid(merge.VertexAIndex, merge.VertexBIndex) &&
                   IsSkinningCollapseValid(merge.VertexAIndex, merge.VertexBIndex, merge.Position, out _) &&
                   math.all(math.isfinite(merge.Position)) &&
                   (Options.AllowUnsafeGeometry ||
                    (!WillBlenderCollapseFlip(merge, merge.VertexAIndex, merge.VertexBIndex) &&
                     !WillBlenderCollapseFlip(merge, merge.VertexBIndex, merge.VertexAIndex)));
        }

        void RecordAcceptedBlenderCollapse(VertexMerge merge)
        {
            if (!BlenderTraceEnabled)
                return;

            var sequence = BlenderTraceState[0]++;
            if ((BlenderTraceLineage[merge.VertexAIndex] | BlenderTraceLineage[merge.VertexBIndex]) == 0)
                return;
            if (BlenderTraceRecords.Length >= BlenderTraceRecords.Capacity)
            {
                BlenderTraceState[1] = 1;
                return;
            }

            ComputeBlenderTraceBreakdown(merge, out var geometricCost, out var usedFallback,
                out var metricsAvailable, out var distance, out var discarded, out var penalty);
            var skinningCost = Options.SkinningProtection.Enabled
                ? Options.SkinningProtection.Strength * penalty * penalty
                : 0f;
            var acceptanceTotal = geometricCost + skinningCost;
            BlenderTraceRecords.Add(new BlenderCollapseTraceRecord
            {
                acceptedSequence = sequence,
                vertexA = merge.VertexAIndex,
                vertexB = merge.VertexBIndex,
                vertexALineage = BlenderTraceLineage[merge.VertexAIndex],
                vertexBLineage = BlenderTraceLineage[merge.VertexBIndex],
                position = merge.Position,
                lerpFactor = ComputeLerpFactor(merge.VertexAIndex, merge.VertexBIndex, merge.Position),
                queuedTotalCost = merge.Cost,
                acceptanceGeometricCost = geometricCost,
                usedTopologyFallback = usedFallback,
                skinningMetricsAvailable = metricsAvailable,
                weightDistance = distance,
                discardedWeight = discarded,
                skinningPenalty = penalty,
                skinningCost = skinningCost,
                acceptanceTotalCost = acceptanceTotal,
                queuedMinusAcceptanceCost = merge.Cost - acceptanceTotal,
            });
        }

        readonly void ComputeBlenderTraceBreakdown(VertexMerge merge, out float geometricCost, out bool usedFallback,
            out bool metricsAvailable, out float distance, out float discarded, out float penalty)
        {
            var edge = new int2(merge.VertexAIndex, merge.VertexBIndex);
            var quadric = BlenderErrorQuadrics[edge.x] + BlenderErrorQuadrics[edge.y];
            geometricCost = (float)math.abs(quadric.Evaluate((double3)merge.Position));
            usedFallback = geometricCost < 1e-12f;
            if (usedFallback)
            {
                var edgeLength = math.distance(VertexPositionBuffer[edge.x], VertexPositionBuffer[edge.y]);
                var normalDot = VertexNormalBuffer.Length == 0 ? 1f :
                    math.abs(math.dot(VertexNormalBuffer[edge.x].xyz, VertexNormalBuffer[edge.y].xyz));
                geometricCost = ComputeBlenderTopologyFallbackCost(edgeLength, normalDot, geometricCost);
            }
            metricsAvailable = TryComputeSkinningTraceMetrics(edge.x, edge.y, merge.Position,
                out distance, out discarded, out penalty);
        }

        readonly bool TryComputeSkinningTraceMetrics(int vertexA, int vertexB, float3 position,
            out float distance, out float discarded, out float penalty)
        {
            distance = 0f;
            discarded = 0f;
            penalty = 0f;
            if (VertexBlendWeightBuffer.Length == 0 || VertexBlendIndicesBuffer.Length == 0 || VertexPositionBuffer.Length == 0)
                return false;
            var dimension = VertexBlendIndicesBuffer.Length / VertexPositionBuffer.Length;
            if (dimension <= 0 || dimension > 32 || VertexBlendWeightBuffer.Length < VertexPositionBuffer.Length * dimension)
                return false;
            Span<uint> indices = stackalloc uint[dimension * 2];
            Span<float> weights = stackalloc float[dimension * 2];
            var allIndices = VertexBlendIndicesBuffer.AsSpan();
            var allWeights = VertexBlendWeightBuffer.AsSpan();
            allIndices.Slice(vertexA * dimension, dimension).CopyTo(indices[..dimension]);
            allIndices.Slice(vertexB * dimension, dimension).CopyTo(indices.Slice(dimension, dimension));
            allWeights.Slice(vertexA * dimension, dimension).CopyTo(weights[..dimension]);
            allWeights.Slice(vertexB * dimension, dimension).CopyTo(weights.Slice(dimension, dimension));
            for (var i = 0; i < dimension * 2; i++) if (!math.isfinite(weights[i])) return false;
            distance = SkinningCollapseMetrics.TotalVariation(indices[..dimension], weights[..dimension],
                indices.Slice(dimension, dimension), weights.Slice(dimension, dimension));
            Span<uint> mergedIndices = stackalloc uint[dimension];
            Span<float> mergedWeights = stackalloc float[dimension];
            if (!SkinningCollapseMetrics.TrySimulateMerged(indices[..dimension], weights[..dimension],
                indices.Slice(dimension, dimension), weights.Slice(dimension, dimension),
                ComputeLerpFactor(vertexA, vertexB, position), mergedIndices, mergedWeights, out discarded)) return false;
            var edgeLength = math.distance(VertexPositionBuffer[vertexA], VertexPositionBuffer[vertexB]);
            penalty = math.saturate(distance) * math.max(0f, edgeLength);
            return math.isfinite(distance) && math.isfinite(discarded) && math.isfinite(penalty);
        }

        readonly bool IsSkinningCollapseValid(int vertexA, int vertexB, float3 mergePosition, out float penalty, float normalizationScale = 1f, bool preserveVertexAAttributes = false, bool relaxSkinningLimits = false)
        {
            penalty = 0f;
            if (!IsVisibilityCollapseValid(vertexA, vertexB, mergePosition, preserveVertexAAttributes)) return false;
            if (!Options.SkinningProtection.Enabled || VertexBlendWeightBuffer.Length == 0 || VertexBlendIndicesBuffer.Length == 0) return true;
            if (VertexPositionBuffer.Length == 0) return false;
            var dimension = VertexBlendIndicesBuffer.Length / VertexPositionBuffer.Length;
            // The merge simulator is intentionally allocation-free for Burst;
            // keep the temporary union bounded before allocating its spans.
            if (dimension <= 0 || VertexBlendWeightBuffer.Length < VertexPositionBuffer.Length * dimension) return false;
            if (dimension > 32) return relaxSkinningLimits;
            var allIndices = VertexBlendIndicesBuffer.AsSpan();
            var allWeights = VertexBlendWeightBuffer.AsSpan();
            var indicesA = allIndices.Slice(vertexA * dimension, dimension);
            var indicesB = allIndices.Slice(vertexB * dimension, dimension);
            var weightsA = allWeights.Slice(vertexA * dimension, dimension);
            var weightsB = allWeights.Slice(vertexB * dimension, dimension);
            var hasA = false; var hasB = false;
            for (var i = 0; i < dimension; i++)
            {
                if (!math.isfinite(weightsA[i]) || !math.isfinite(weightsB[i])) return false;
                hasA |= weightsA[i] > 1e-8f; hasB |= weightsB[i] > 1e-8f;
            }
            if (!hasA && !hasB) return true;
            var distance = SkinningCollapseMetrics.TotalVariation(indicesA, weightsA, indicesB, weightsB);
            var discarded = 0f;
            if (!preserveVertexAAttributes)
            {
                Span<uint> mergedIndices = stackalloc uint[dimension];
                Span<float> mergedWeights = stackalloc float[dimension];
                if (!SkinningCollapseMetrics.TrySimulateMerged(indicesA, weightsA, indicesB, weightsB, ComputeLerpFactor(vertexA, vertexB, mergePosition), mergedIndices, mergedWeights, out discarded))
                    return false;
            }
            if (!relaxSkinningLimits && (distance > Options.SkinningProtection.MaxWeightDistance || discarded > Options.SkinningProtection.MaxDiscardedWeight)) return false;
            var edgeLength = math.distance(VertexPositionBuffer[vertexA], VertexPositionBuffer[vertexB]);
            penalty = math.saturate(distance) * math.max(0f, edgeLength / math.max(normalizationScale, 1e-20f));
            return math.isfinite(penalty);
        }

        private readonly bool HasValidVersion(VertexMerge merge)
        {
            return merge.VertexAVersion == VertexVersions[merge.VertexAIndex] & merge.VertexBVersion == VertexVersions[merge.VertexBIndex];
        }

        readonly bool WillMakeContainingTriangleFlipped(VertexMerge merge, int vertex, int opponentVertex)
        {
            foreach (var vertexAContainingTriangleIndex in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                var triangle = Triangles[vertexAContainingTriangleIndex];

                if (math.any(triangle == opponentVertex))
                {
                    continue;
                }
                int vertex1, vertex2;

                if (triangle.x == vertex)
                {
                    vertex1 = triangle.y;
                    vertex2 = triangle.z;
                }
                else if (triangle.y == vertex)
                {
                    vertex1 = triangle.z;
                    vertex2 = triangle.x;
                }
                else
                {
                    vertex1 = triangle.x;
                    vertex2 = triangle.y;
                }
                var triangleVertexPositions = new float3x3
                {
                    c0 = merge.Position,
                    c1 = VertexPositionBuffer[vertex1],
                    c2 = VertexPositionBuffer[vertex2],
                };


                var originalTriangleNormal = TriangleNormals[vertexAContainingTriangleIndex];
                if (math.lengthsq(originalTriangleNormal) <= 1e-20f)
                {
                    continue;
                }
                var newCross = math.cross(triangleVertexPositions.c1 - triangleVertexPositions.c0, triangleVertexPositions.c2 - triangleVertexPositions.c0);
                var newCrossLengthSq = math.lengthsq(newCross);
                if (!math.isfinite(newCrossLengthSq) || newCrossLengthSq <= 1e-20f)
                {
                    return true;
                }
                var triangleNormalAfterMerge = newCross * math.rsqrt(newCrossLengthSq);
                var dot = math.dot(originalTriangleNormal, triangleNormalAfterMerge);

                if (!(dot >= Options.MinNormalDot))
                {
                    return true;
                }
            }
            return false;
        }

        readonly bool IsDiscardedVertex(int vertex) => DiscardedVertex.IsSet(vertex);

        void DiscardVertex(int vertex)
        {
            if (!IsDiscardedVertex(vertex))
            {
                DiscardedVertex.Set(vertex, true);
                VertexCount--;
                VertexVersions[vertex]++;
            }

        }
        readonly bool IsDiscardedTriangle(int triangleIndex) => DiscardedTriangle.IsSet(triangleIndex);
        void DiscardTriangle(int triangleIndex)
        {
            if (!IsDiscardedTriangle(triangleIndex))
            {
                DiscardedTriangle.Set(triangleIndex, true);
                TriangleCount--;
            }

        }
        public void ApplyMerge(VertexMerge merge, bool preserveVertexAAttributes = false)
        {
            using (ProfilerMarkers.ApplyMerge.Auto())
            {
                // FA-QEM may apply thousands of merges in one job. These
                // short-lived lists must release their backing memory now.
                var mergeAllocator = UseFaQem ? Allocator.TempJob : Allocator.Temp;

                var vertexA = merge.VertexAIndex;
                var vertexB = merge.VertexBIndex;

                var vertexAIsBorderEdge = VertexIsBorderEdgeBits.IsSet(vertexA);
                var vertexBIsBorderEdge = VertexIsBorderEdgeBits.IsSet(vertexB);

                var containsBorderEdge = vertexAIsBorderEdge | vertexBIsBorderEdge;

                var checkPreserved = !preserveVertexAAttributes && !UseBlenderDecimate && !UseFaQem && !Options.AllowUnsafeGeometry;
                var preservedVertexPredicator = PreservedVertexPredicator;

                var shouldPreserveVertexA = preserveVertexAAttributes ||
                    (checkPreserved && preservedVertexPredicator.IsPreserved(vertexA));

                var shouldPreserveVertexB = checkPreserved && preservedVertexPredicator.IsPreserved(vertexB);

                if (shouldPreserveVertexB)
                {
                    (vertexA, vertexB) = (vertexB, vertexA);
                }

                if (BlenderTraceEnabled)
                {
                    BlenderTraceLineage[vertexA] |= BlenderTraceLineage[vertexB];
                    BlenderTraceLineage[vertexB] = 0;
                }

                if (!(shouldPreserveVertexA | shouldPreserveVertexB))
                {
                    MergeVertexAttributeData(vertexA, vertexB, merge.Position);
                }

                VertexIsBorderEdgeBits.Set(vertexA, containsBorderEdge);
                VertexIsBorderEdgeBits.Set(vertexB, containsBorderEdge);



                // FA-QEM-only initialization omits the unused legacy quadrics.
                if (VertexErrorQuadrics.Length != 0)
                    VertexErrorQuadrics.ElementAt(vertexA) += VertexErrorQuadrics[vertexB];
                if (UseBlenderDecimate)
                {
                    BlenderErrorQuadrics.ElementAt(vertexA) += BlenderErrorQuadrics[vertexB];
                }

                VertexVersions.ElementAt(vertexA)++;

                using var nonReferencedVertices = new UnsafeList<int>(16, mergeAllocator);

                using var vertexBContainingTriangles = new UnsafeList<int>(16, mergeAllocator);
                foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertexB))
                {
                    vertexBContainingTriangles.Add(triangleIndex);
                }

                VertexContainingTriangles.Remove(vertexB);
                nonReferencedVertices.Add(vertexB);

                // Replace reference to vertexB in triangles to vertexA.
                using (ProfilerMarkers.ResolveMergedVertexReferences.Auto())
                {
                    using var discardingTriangles = new UnsafeList<int>(vertexBContainingTriangles.Length, mergeAllocator);
                    using (ProfilerMarkers.CollectMergedVertexContainingTriangles.Auto())
                    {
                        foreach (var triangleIndex in vertexBContainingTriangles)
                        {
                            ref var triangleVertices = ref GetTriangleVertices(triangleIndex);


                            // Replace vertexB in triangle to vertexA.
                            if (math.any(triangleVertices == vertexA))
                            {
                                // Triangle vertices (a, b, ?) => (a, a, ?)
                                // The triangle has only 2 vertices... discarding it
                                discardingTriangles.Add(triangleIndex);
                            }
                            else
                            {
                                // Triangle vertices (b, ?, ?) => (a, ?, ?)
                                triangleVertices = math.select(triangleVertices, vertexA, triangleVertices == vertexB);
                                VertexContainingTriangles.Add(vertexA, triangleIndex);
                            }
                        }
                    }


                    foreach (var triangleIndex in discardingTriangles)
                    {
                        // Discard vertex which doesn't belong to any triangle.

                        // We need to collect them to discardingTriangles temporary
                        // because the vertex potentially gets new belonging triangle
                        // while iterating.
                        var triangleVertices = GetTriangleVertices(triangleIndex);
                        for (int i = 0; i < 3; i++)
                        {
                            var vertex = triangleVertices[i];
                            if (vertex == vertexB)
                            {
                                continue;
                            }
                            VertexContainingTriangles.Remove(vertex, triangleIndex);
                            if (!VertexContainingTriangles.ContainsKey(vertex))
                            {

                                nonReferencedVertices.Add(vertex);
                            }
                        }
                        DiscardTriangle(triangleIndex);
                    }
                }


                // Replace all reference to vertexB in merge opponents lookup.
                // Also, we need to recompute merges.

                if (!nonReferencedVertices.Contains(vertexA) && !UseFaQem)
                {
                    using (ProfilerMarkers.RecomputeMerges.Auto())
                    {
                        foreach (var vertexAOpponentVertex in VertexMergeOpponentVertices.GetValuesForKey(vertexA))
                        {
                            if (UseBlenderDecimate)
                            {
                                EnqueueBlenderMerge(vertexA, vertexAOpponentVertex);
                            }
                            else if (MergeFactory.TryComputeMerge(new(vertexA, vertexAOpponentVertex), out var position, out var cost))
                            {
                                VertexMerges.Enqueue(new VertexMerge
                                {
                                    VertexAIndex = vertexA,
                                    VertexBIndex = vertexAOpponentVertex,
                                    VertexAVersion = VertexVersions[vertexA],
                                    VertexBVersion = VertexVersions[vertexAOpponentVertex],
                                    Position = position,
                                    Cost = cost,
                                });
                            }

                        }

                        // Recompute merge with vertexB since it was merged into vertexA
                        {
                            using var vertexBOpponentVertices = new UnsafeList<int>(16, Allocator.Temp);
                            foreach (var vertexBOpponentVertex in VertexMergeOpponentVertices.GetValuesForKey(vertexB))
                            {
                                vertexBOpponentVertices.Add(vertexBOpponentVertex);
                            }
                            foreach (var vertexBOpponentVertex in vertexBOpponentVertices)
                            {
                                if (vertexBOpponentVertex == vertexA)
                                {
                                    continue;
                                }

                                foreach (var vertexAOpponentVertex in VertexMergeOpponentVertices.GetValuesForKey(vertexA))
                                {
                                    if (vertexBOpponentVertex == vertexAOpponentVertex)
                                    {
                                        goto NextVertexBOpponent;
                                    }
                                }

                                if (UseBlenderDecimate)
                                {
                                    EnqueueBlenderMerge(vertexA, vertexBOpponentVertex);
                                    VertexMergeOpponentVertices.Add(vertexA, vertexBOpponentVertex);
                                    VertexMergeOpponentVertices.Add(vertexBOpponentVertex, vertexA);
                                }
                                else if (MergeFactory.TryComputeMerge(new(vertexA, vertexBOpponentVertex), out var position, out var cost))
                                {
                                    VertexMerges.Enqueue(new VertexMerge
                                    {
                                        VertexAIndex = vertexA,
                                        VertexBIndex = vertexBOpponentVertex,
                                        VertexAVersion = VertexVersions[vertexA],
                                        VertexBVersion = VertexVersions[vertexBOpponentVertex],
                                        Position = position,
                                        Cost = cost,
                                    });
                                    VertexMergeOpponentVertices.Add(vertexA, vertexBOpponentVertex);
                                    VertexMergeOpponentVertices.Add(vertexBOpponentVertex, vertexA);
                                }
                            NextVertexBOpponent:;
                            }
                        }

                        if (UseBlenderDecimate)
                        {
                            // Blender also revisits the edge opposite the kept
                            // vertex in every incident triangle. An overlap that
                            // made that edge invalid may have disappeared.
                            foreach (var triangleIndex in VertexContainingTriangles.GetValuesForKey(vertexA))
                            {
                                if (IsDiscardedTriangle(triangleIndex))
                                {
                                    continue;
                                }

                                var triangle = Triangles[triangleIndex];
                                int outerA;
                                int outerB;
                                if (triangle.x == vertexA)
                                {
                                    outerA = triangle.y;
                                    outerB = triangle.z;
                                }
                                else if (triangle.y == vertexA)
                                {
                                    outerA = triangle.x;
                                    outerB = triangle.z;
                                }
                                else
                                {
                                    outerA = triangle.x;
                                    outerB = triangle.y;
                                }
                                EnqueueBlenderMerge(outerA, outerB);
                            }
                        }
                    }

                }
                using (ProfilerMarkers.DiscardNonReferencedVertices.Auto())
                {

                    foreach (var nonReferencedVertex in nonReferencedVertices)
                    {
                        if (IsDiscardedVertex(nonReferencedVertex))
                        {
                            continue;
                        }
                        if (VertexMergeOpponentVertices.IsEmpty)
                        {
                            DiscardVertex(nonReferencedVertex);
                            continue;
                        }
                        using var opponentVertices = new UnsafeList<int>(16, mergeAllocator);
                        foreach (var opponentVertex in VertexMergeOpponentVertices.GetValuesForKey(nonReferencedVertex))
                        {
                            opponentVertices.Add(opponentVertex);
                        }
                        VertexMergeOpponentVertices.Remove(nonReferencedVertex);
                        foreach (var opponentVertex in opponentVertices)
                        {

                            VertexMergeOpponentVertices.Remove(opponentVertex, nonReferencedVertex);
                        }
                        DiscardVertex(nonReferencedVertex);
                    }
                }
            }
        }
        readonly ref int3 GetTriangleVertices(int triangleIndex)
        {
            return ref Triangles.ElementAt(triangleIndex);
        }
        void MergeVertexAttributeData(int vertexA, int vertexB, float3 mergePosition)
        {
            using (ProfilerMarkers.MergeVertexAttributeData.Auto())
            {
                if (!UseBlenderDecimate && Options.UseBarycentricCoordinateInterpolation)
                {

                    foreach (var vertexAContainingTriangleIndex in VertexContainingTriangles.GetValuesForKey(vertexA))
                    {
                        var triangle = Triangles[vertexAContainingTriangleIndex];
                        if (math.any(triangle == vertexB))
                        {
                            float3x3 triangleVertexPositions = new()
                            {
                                c0 = VertexPositionBuffer[triangle.x],
                                c1 = VertexPositionBuffer[triangle.y],
                                c2 = VertexPositionBuffer[triangle.z],
                            };


                            float lerpFactor = ComputeLerpFactor(vertexA, vertexB, mergePosition);
                            var barycentricCoordinate = ComputeBarycentricCoordinate(triangleVertexPositions, mergePosition);


                            VertexPositionBuffer[vertexA] = mergePosition;
                            MergeNormalVertexAttribute(VertexNormalBuffer, triangle, vertexA, barycentricCoordinate);
                            MergeNormalVertexAttribute(VertexTangentBuffer, triangle, vertexA, barycentricCoordinate);

                            MergeVectorVertexAttribute(VertexColorBuffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord0Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord1Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord2Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord3Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord4Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord5Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord6Buffer, triangle, vertexA, barycentricCoordinate);
                            MergeVectorVertexAttribute(VertexTexCoord7Buffer, triangle, vertexA, barycentricCoordinate);


                            MergeBlendWeightAndIndices(vertexA, vertexB, lerpFactor);

                            MergeBlendShapes(triangle, vertexA, barycentricCoordinate);
                            return;
                        }
                    }
                }
                {
                    float lerpFactor = ComputeLerpFactor(vertexA, vertexB, mergePosition);

                    VertexPositionBuffer[vertexA] = mergePosition;

                    MergeNormalVertexAttribute(VertexNormalBuffer, vertexA, vertexB, lerpFactor);
                    MergeNormalVertexAttribute(VertexTangentBuffer, vertexA, vertexB, lerpFactor);

                    MergeVectorVertexAttribute(VertexColorBuffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord0Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord1Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord2Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord3Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord4Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord5Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord6Buffer, vertexA, vertexB, lerpFactor);
                    MergeVectorVertexAttribute(VertexTexCoord7Buffer, vertexA, vertexB, lerpFactor);

                    MergeBlendWeightAndIndices(vertexA, vertexB, lerpFactor);

                    MergeBlendShapes(vertexA, vertexB, lerpFactor);
                }
            }



        }
        readonly float ComputeLerpFactor(int vertexA, int vertexB, float3 mergePosition)
        {
            var a = VertexPositionBuffer[vertexA];
            var b = VertexPositionBuffer[vertexB];
            var c = mergePosition;
            var ab = b - a;
            var ac = c - a;
            var factor = math.lengthsq(ab) > 1.192092896e-07f ? math.dot(ab, ac) / math.lengthsq(ab) : 0.5f;
            return UseBlenderDecimate ? factor : math.saturate(factor);
        }

        readonly float3 ComputeBarycentricCoordinate(float3x3 triangleVertexPositions, float3 position)
        {
            var AB = (double3)triangleVertexPositions.c1 - (double3)triangleVertexPositions.c0;
            var AC = (double3)triangleVertexPositions.c2 - (double3)triangleVertexPositions.c0;
            var AP = (double3)position - (double3)triangleVertexPositions.c0;

            var dotABAB = math.dot(AB, AB);
            var dotABAC = math.dot(AB, AC);
            var dotACAC = math.dot(AC, AC);
            var dotAPAB = math.dot(AP, AB);
            var dotAPAC = math.dot(AP, AC);
            var denom = dotABAB * dotACAC - dotABAC * dotABAC;

            // Use a scale-relative threshold so millimeter-scale triangles do not collapse barycentrics.
            var minDenom = math.max(1e-24d, 1e-12d * dotABAB * dotACAC);
            if (!math.isfinite(denom) || math.abs(denom) < minDenom)
            {
                return new float3(1f, 0f, 0f);
            }

            var y = (dotACAC * dotAPAB - dotABAC * dotAPAC) / denom;
            var z = (dotABAB * dotAPAC - dotABAC * dotAPAB) / denom;
            var x = 1d - y - z;
            return new float3((float)x, (float)y, (float)z);
        }

        static void MergeVectorVertexAttribute(Span<float4> vertexAttributeData, int vertexA, int vertexB, float lerpFactor)
        {
            if (!vertexAttributeData.IsEmpty)
            {
                vertexAttributeData[vertexA] = math.lerp(vertexAttributeData[vertexA], vertexAttributeData[vertexB], lerpFactor);
            }
        }
        static void MergeVectorVertexAttribute(Span<float4> vertexAttributeData, int3 triangle, int destinationVertex, float3 barycentricCoordinate)
        {
            if (!vertexAttributeData.IsEmpty)
            {
                vertexAttributeData[destinationVertex] = vertexAttributeData[triangle.x] * barycentricCoordinate.x + vertexAttributeData[triangle.y] * barycentricCoordinate.y + vertexAttributeData[triangle.z] * barycentricCoordinate.z;
            }
        }
        static void MergeNormalVertexAttribute(Span<float4> vertexAttributeData, int vertexA, int vertexB, float lerpFactor)
        {
            if (!vertexAttributeData.IsEmpty)
            {
                vertexAttributeData[vertexA].xyz = math.normalizesafe(math.lerp(vertexAttributeData[vertexA].xyz, vertexAttributeData[vertexB].xyz, lerpFactor));
            }
        }
        static void MergeNormalVertexAttribute(Span<float4> vertexAttributeData, int3 triangle, int destinationVertex, float3 barycentricCoordinate)
        {
            if (!vertexAttributeData.IsEmpty)
            {
                vertexAttributeData[destinationVertex].xyz = math.normalizesafe(vertexAttributeData[triangle.x].xyz * barycentricCoordinate.x + vertexAttributeData[triangle.y].xyz * barycentricCoordinate.y + vertexAttributeData[triangle.z].xyz * barycentricCoordinate.z);
            }
        }

        void MergeBlendShapes(int vertexA, int vertexB, float lerpFactor)
        {
            for (int shapeIndex = 0; shapeIndex < BlendShapes.Length; shapeIndex++)
            {
                var frames = BlendShapes[shapeIndex].Frames;
                for (int frameIndex = 0; frameIndex < frames.Length; frameIndex++)
                {
                    var frame = frames[frameIndex];
                    var deltaVertices = frame.DeltaVertices;
                    var deltaNormals = frame.DeltaNormals;
                    var deltaTangents = frame.DeltaTangents;
                    deltaVertices[vertexA] = math.lerp(deltaVertices[vertexA], deltaVertices[vertexB], lerpFactor);


                    // Blend-shape deltas are offsets, not directions: normalization changes their strength.
                    deltaNormals[vertexA] = math.lerp(deltaNormals[vertexA], deltaNormals[vertexB], lerpFactor);

                    deltaTangents[vertexA] = math.lerp(deltaTangents[vertexA], deltaTangents[vertexB], lerpFactor);
                }
            }
        }


        void MergeBlendShapes(int3 triangle, int destinationVertex, float3 barycentricCoordinate)
        {
            for (int shapeIndex = 0; shapeIndex < BlendShapes.Length; shapeIndex++)
            {
                var frames = BlendShapes[shapeIndex].Frames;
                for (int frameIndex = 0; frameIndex < frames.Length; frameIndex++)
                {
                    var frame = frames[frameIndex];
                    var deltaVertices = frame.DeltaVertices;
                    var deltaNormals = frame.DeltaNormals;
                    var deltaTangents = frame.DeltaTangents;
                    deltaVertices[destinationVertex] = deltaVertices[triangle.x] * barycentricCoordinate.x + deltaVertices[triangle.y] * barycentricCoordinate.y + deltaVertices[triangle.z] * barycentricCoordinate.z;
                    // Preserve offset magnitudes here, just as in the edge interpolation path.
                    deltaNormals[destinationVertex] = deltaNormals[triangle.x] * barycentricCoordinate.x + deltaNormals[triangle.y] * barycentricCoordinate.y + deltaNormals[triangle.z] * barycentricCoordinate.z;
                    deltaTangents[destinationVertex] = deltaTangents[triangle.x] * barycentricCoordinate.x + deltaTangents[triangle.y] * barycentricCoordinate.y + deltaTangents[triangle.z] * barycentricCoordinate.z;


                }
            }
        }

        [SkipLocalsInit]
        private void MergeBlendWeightAndIndices(int vertexA, int vertexB, float lerpFactor)
        {
            if (VertexBlendWeightBuffer.Length == 0 || VertexBlendIndicesBuffer.Length == 0 || VertexPositionBuffer.Length == 0)
            {
                return;
            }

            var vertexBlendWeights = VertexBlendWeightBuffer.AsSpan();
            var vertexBlendIndices = VertexBlendIndicesBuffer.AsSpan();
            var dimension = VertexBlendIndicesBuffer.Length / VertexPositionBuffer.Length;
            if (dimension <= 0)
            {
                return;
            }

            var clampedLerp = math.saturate(lerpFactor);
            var mergedBlendWeights = vertexBlendWeights.Slice(vertexA * dimension, dimension);
            var mergedBlendIndices = vertexBlendIndices.Slice(vertexA * dimension, dimension);

            if (dimension <= 32)
            {
                Span<uint> outIndices = stackalloc uint[dimension];
                Span<float> outWeights = stackalloc float[dimension];
                var indicesA = vertexBlendIndices.Slice(vertexA * dimension, dimension);
                var weightsA = vertexBlendWeights.Slice(vertexA * dimension, dimension);
                var indicesB = vertexBlendIndices.Slice(vertexB * dimension, dimension);
                var weightsB = vertexBlendWeights.Slice(vertexB * dimension, dimension);

                if (SkinningCollapseMetrics.TrySimulateMerged(indicesA, weightsA, indicesB, weightsB, clampedLerp, outIndices, outWeights, out _))
                {
                    outIndices.CopyTo(mergedBlendIndices);
                    outWeights.CopyTo(mergedBlendWeights);
                }
                else
                {
                    // Zero-weight or invalid vertices must stay zero rather than dividing by zero into NaN.
                    for (var i = 0; i < dimension; i++)
                    {
                        mergedBlendIndices[i] = 0u;
                        mergedBlendWeights[i] = 0f;
                    }
                }
                return;
            }

            // Fallback for meshes with > 32 influences per vertex.
            Span<float> blendWeightsAB = stackalloc float[dimension * 2];
            Span<uint> blendIndicesAB = stackalloc uint[dimension * 2];
            var blendWeightsA = blendWeightsAB[..dimension];
            var blendWeightsB = blendWeightsAB.Slice(dimension, dimension);
            var blendIndicesA = blendIndicesAB[..dimension];
            var blendIndicesB = blendIndicesAB.Slice(dimension, dimension);
            vertexBlendWeights.Slice(vertexA * dimension, dimension).CopyTo(blendWeightsA);
            vertexBlendWeights.Slice(vertexB * dimension, dimension).CopyTo(blendWeightsB);
            vertexBlendIndices.Slice(vertexA * dimension, dimension).CopyTo(blendIndicesA);
            vertexBlendIndices.Slice(vertexB * dimension, dimension).CopyTo(blendIndicesB);
            for (var i = 0; i < dimension; i++)
            {
                blendWeightsA[i] = math.max(0f, blendWeightsA[i]) * (1f - clampedLerp);
                blendWeightsB[i] = math.max(0f, blendWeightsB[i]) * clampedLerp;
            }
            for (var a = 0; a < dimension; a++)
            {
                if (blendWeightsA[a] < 0f) continue;
                var indexA = blendIndicesA[a];
                for (var a2 = a + 1; a2 < dimension; a2++)
                {
                    if (blendWeightsA[a2] >= 0f && blendIndicesA[a2] == indexA)
                    {
                        blendWeightsA[a] += blendWeightsA[a2];
                        blendWeightsA[a2] = float.NegativeInfinity;
                    }
                }
                for (var b = 0; b < dimension; b++)
                {
                    if (blendWeightsB[b] >= 0f && blendIndicesB[b] == indexA)
                    {
                        blendWeightsA[a] += blendWeightsB[b];
                        blendWeightsB[b] = float.NegativeInfinity;
                    }
                }
            }
            var sum = 0f;
            for (var slot = 0; slot < dimension; slot++)
            {
                var bestIdx = -1;
                var bestWeight = float.NegativeInfinity;
                for (var i = 0; i < blendWeightsAB.Length; i++)
                {
                    if (blendWeightsAB[i] > bestWeight)
                    {
                        bestWeight = blendWeightsAB[i];
                        bestIdx = i;
                    }
                }
                if (bestIdx >= 0 && bestWeight > 0f)
                {
                    mergedBlendWeights[slot] = bestWeight;
                    mergedBlendIndices[slot] = blendIndicesAB[bestIdx];
                    blendWeightsAB[bestIdx] = float.NegativeInfinity;
                    sum += bestWeight;
                }
                else
                {
                    mergedBlendWeights[slot] = 0f;
                    mergedBlendIndices[slot] = 0u;
                }
            }
            if (sum > 1e-8f)
            {
                var invSum = math.rcp(sum);
                for (var i = 0; i < dimension; i++) mergedBlendWeights[i] *= invSum;
            }
        }
    }


    struct PreservedVertexPredicator
    {
        public NativeArray<float> VertexBlendWeightBuffer;
        public NativeArray<uint> VertexBlendIndicesBuffer;
        public NativeBitArray VertexIsBorderEdgeBits;
        public NativeBitArray PreserveBorderEdgesBoneIndices;
        public int VertexBoneCount;
        public bool PreserveBorderEdges;
        public bool AllowUnsafeGeometry;
        public readonly bool IsPreserved(int vertexIndex)
        {
            if (AllowUnsafeGeometry)
            {
                return false;
            }
            if (VertexIsBorderEdgeBits.IsSet(vertexIndex))
            {
                if (PreserveBorderEdges)
                {
                    return true;
                }
                if (VertexBoneCount > 0 && VertexBlendIndicesBuffer.Length > 0 && PreserveBorderEdgesBoneIndices.Length > 0)
                {
                    var baseOffset = vertexIndex * VertexBoneCount;
                    var hasWeights = VertexBlendWeightBuffer.Length == VertexBlendIndicesBuffer.Length;
                    for (int i = 0; i < VertexBoneCount; i++)
                    {
                        var offset = baseOffset + i;
                        if (hasWeights && !(VertexBlendWeightBuffer[offset] > 0f))
                        {
                            continue;
                        }
                        var bone = (int)VertexBlendIndicesBuffer[offset];
                        if ((uint)bone < (uint)PreserveBorderEdgesBoneIndices.Length && PreserveBorderEdgesBoneIndices.IsSet(bone))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }
    }
}


