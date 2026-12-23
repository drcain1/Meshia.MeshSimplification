using System;
using Unity.Collections;
using Unity.Mathematics;

namespace MeshiaKai.MeshSimplification
{
    partial struct SimplifyJob
    {
        public NativeList<FaQemCollapseRecord> FaQemCollapseHistory;
        public NativeList<FaQemAffectedFace> FaQemAffectedFaces;
        public bool RecordFaQemHistory;
        public NativeList<int> FaQemTriangleCounts;
        public bool RecordFaQemCounts;
        public NativeList<FaQemReplayStep> FaQemReplaySteps;
        public bool RecordFaQemReplay, ReplayFaQem;
        public bool HasSourceBlendShapes;
        public bool SkipOutputOnlyWork;

        [ReadOnly] public NativeArray<byte> ProtectedVertices;
        [ReadOnly] public NativeArray<float3> ActiveBlendShapeDeltas;
        [ReadOnly] public NativeArray<float> VertexMaxDeviation;
        [ReadOnly] public NativeArray<float4x4> PoseSkinMatrices;
        public int PoseCount;
        public int PoseBoneCount;
        readonly bool IsExplicitlyProtected(int vertex) => ProtectedVertices.Length != 0 && ProtectedVertices[vertex] != 0;

        const byte FaQemDeformableDegenerateVertex = 2;
        const byte FaQemJointTransitionVertex = 4;
        const byte FaQemCutOverlapVertex = 16;
        // Match the conservative surface limit locally, without weakening tighter user settings.
        const double FaQemCutOverlapTolerance = .0005d;
        // Balance displayed active-blendshape fidelity equally with rest-pose geometry so
        // unaffected regions keep the exact same geometry-to-UV/skinning ratio.
        const double FaQemDisplayedShapeWeight = 0.5d;
        // Balance sampled bent-pose geometry equally with rest/displayed geometry so rigid
        // bone segments retain identical geometry-to-UV/skinning balance.
        const double FaQemPoseWeight = 0.5d;

        struct FaQemDisplayedShape
        {
            public NativeArray<float3> ActiveDeltas;
            public NativeArray<FaQemQuadric> Quadrics;
            public double3 Center;
            public double Scale;
            public NativeArray<FaQemQuadric> PoseQuadrics;
            public NativeArray<double3> PoseCenters;
            public NativeArray<double> PoseScales;
            public int PoseCount;
            public int PoseBoneCount;
            public int VertexCount;
            public readonly bool Active => Quadrics.Length != 0;
            public readonly bool HasPoses => PoseCount > 0;
            public readonly bool HasAnyExtraShape => Quadrics.Length != 0 || PoseCount > 0;
        }

        struct FaQemCandidate : IComparable<FaQemCandidate>
        {
            public int A, B;
            public int RevisionA, RevisionB;
            public float3 Position;
            public float2 Uv;
            public bool SolvedUv;
            public int FollowerA, FollowerB;
            public int FollowerRevisionA, FollowerRevisionB;
            public float3 FollowerPosition;
            public bool IsSeamGroup;
            public double Cost;

            public readonly bool HasFollower => FollowerA >= 0;

            public readonly int CompareTo(FaQemCandidate other)
            {
                var byCost = Cost.CompareTo(other.Cost);
                if (byCost != 0) return byCost;
                var byA = A.CompareTo(other.A);
                return byA != 0 ? byA : B.CompareTo(other.B);
            }
        }

        internal void RunFaQem(int targetTriangleCount)
        {
            targetTriangleCount = math.max(0, targetTriangleCount);
            if (RecordFaQemCounts) FaQemTriangleCounts.Add(TriangleCount);
            if (TriangleCount <= targetTriangleCount || VertexCount == 0) return;

            var settings = Options.FaQem.Effective;
            if (!TryGetFaQemNormalization(out var center, out var scale)) return;
            using var seamFlags = new NativeArray<byte>(VertexPositionBuffer.Length, Allocator.Temp, NativeArrayOptions.ClearMemory);
            RemoveFaQemDegenerateFaces(seamFlags);
            if (ReplayFaQem)
            {
                UseFaQem = true;
                var changed = false;
                var pendingPairedFollowup = false;
                foreach (var step in FaQemReplaySteps)
                {
                    if (!pendingPairedFollowup && TriangleCount <= targetTriangleCount) break;
                    if (IsExplicitlyProtected(step.A) || IsExplicitlyProtected(step.B))
                        throw new InvalidOperationException("Cached reduction conflicts with protected areas.");
                    ApplyMerge(new VertexMerge
                    {
                        VertexAIndex = step.A, VertexBIndex = step.B,
                        VertexAVersion = VertexVersions[step.A], VertexBVersion = VertexVersions[step.B],
                        Position = step.Position
                    }, preserveVertexAAttributes: step.PreserveSurvivorAttributes);
                    if (step.SolvedUv)
                    {
                        var uv = VertexTexCoord0Buffer[step.A];
                        uv.xy = step.Uv;
                        VertexTexCoord0Buffer[step.A] = uv;
                        changed = true;
                    }
                    else if (step.PreserveSurvivorAttributes)
                    {
                        changed = true;
                    }
                    pendingPairedFollowup = step.PairedWithNext;
                }
                if (changed && !SkipOutputOnlyWork) RebuildFaQemUvTangents();
                UseFaQem = false;
                return;
            }
            if (RecordFaQemCounts) FaQemTriangleCounts.Add(TriangleCount);
            using var sourceQuadrics = new NativeArray<FaQemQuadric>(VertexPositionBuffer.Length, Allocator.Temp);
            InitializeFaQemJointTransitions(seamFlags);
            InitializeFaQemVisibilityBoundaries(seamFlags);
            var hasCutOverlap = false;
            if (!Options.AllowUnsafeGeometry && Options.PreserveBorderEdges && Options.CutOverlapVertexRanges.RangeCount > 0)
            {
                var wordOffset = 0;
                while (Options.CutOverlapVertexRanges.TryReadNext(ref wordOffset, out var start, out var end))
                {
                    var clampedStart = math.max(0, start);
                    var clampedEnd = math.min(seamFlags.Length, end);
                    for (var v = clampedStart; v < clampedEnd; v++)
                    {
                        seamFlags.ElementAt(v) |= FaQemCutOverlapVertex;
                        hasCutOverlap = true;
                    }
                }
            }
            InitializeFaQemSeamFlags(seamFlags, settings.PreserveAttributeSeams, center, scale);
            using var thinShell = new FaQemThinShellPairs(
                VertexPositionBuffer, VertexNormalBuffer, Triangles,
                DiscardedVertex, DiscardedTriangle, VertexContainingTriangles,
                center, scale, !Options.AllowUnsafeGeometry,
                VertexBlendIndicesBuffer, VertexBlendWeightBuffer);
            using var seamGroups = new FaQemSeamGroups(
                Mesh, VertexPositionBuffer, VertexNormalBuffer, VertexTexCoord0Buffer,
                Triangles, DiscardedVertex, DiscardedTriangle,
                VertexContainingTriangles, VertexBlendIndicesBuffer, VertexBlendWeightBuffer,
                BlendShapes, in thinShell, seamFlags, center, scale,
                settings.PreserveAttributeSeams && settings.AllowWeldedSeamCollapse && !Options.AllowUnsafeGeometry);
            InitializeFaQemSourceQuadrics(sourceQuadrics, center, scale, settings, in seamGroups);
            var hasDisplayedShape = TryGetFaQemDisplayedNormalization(scale, out var dispCenter, out var dispScale);
            using var activeDeltas = new NativeArray<float3>(hasDisplayedShape ? VertexPositionBuffer.Length : 0, Allocator.Temp);
            using var displayedQuadrics = new NativeArray<FaQemQuadric>(hasDisplayedShape ? VertexPositionBuffer.Length : 0, Allocator.Temp, NativeArrayOptions.ClearMemory);
            if (hasDisplayedShape)
            {
                activeDeltas.CopyFrom(ActiveBlendShapeDeltas);
                InitializeFaQemDisplayedQuadrics(displayedQuadrics, activeDeltas, dispCenter, dispScale, settings, in seamGroups);
            }
            var poseVertexCount = VertexPositionBuffer.Length;
            var boneDim = poseVertexCount > 0 ? VertexBlendIndicesBuffer.Length / poseVertexCount : 0;
            var canUsePoses = PoseCount > 0 && PoseBoneCount > 0 &&
                PoseSkinMatrices.Length == PoseCount * PoseBoneCount &&
                boneDim > 0 && boneDim <= 32 &&
                VertexBlendWeightBuffer.Length == VertexBlendIndicesBuffer.Length;
            var activePoseCount = canUsePoses ? PoseCount : 0;
            using var poseQuadrics = new NativeArray<FaQemQuadric>(activePoseCount * poseVertexCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            using var poseCenters = new NativeArray<double3>(activePoseCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            using var poseScales = new NativeArray<double>(activePoseCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            if (activePoseCount > 0 &&
                !InitializeFaQemPoseQuadrics(poseQuadrics, poseCenters, poseScales, activeDeltas, hasDisplayedShape, scale, settings, in seamGroups, boneDim))
            {
                activePoseCount = 0;
            }
            var displayed = new FaQemDisplayedShape
            {
                ActiveDeltas = activeDeltas,
                Quadrics = displayedQuadrics,
                Center = dispCenter,
                Scale = dispScale,
                PoseQuadrics = poseQuadrics,
                PoseCenters = poseCenters,
                PoseScales = poseScales,
                PoseCount = activePoseCount,
                PoseBoneCount = PoseBoneCount,
                VertexCount = poseVertexCount,
            };
            var hasPerVertexDeviation = false;
            if (!Options.AllowUnsafeGeometry && VertexMaxDeviation.Length == VertexPositionBuffer.Length)
            {
                for (var v = 0; v < VertexMaxDeviation.Length; v++)
                {
                    if (!IsDiscardedVertex(v) && math.isfinite(VertexMaxDeviation[v]) && VertexMaxDeviation[v] >= 0f)
                    {
                        hasPerVertexDeviation = true;
                        break;
                    }
                }
            }
            var hasThinShellUnpairedFringe = false;
            if (!Options.AllowUnsafeGeometry && thinShell.HasPairs && thinShell.UnpairedThickness.IsCreated)
            {
                for (var v = 0; v < thinShell.UnpairedThickness.Length; v++)
                {
                    if (!IsDiscardedVertex(v) && math.isfinite(thinShell.UnpairedThickness[v]) && thinShell.UnpairedThickness[v] > 0f)
                    {
                        hasThinShellUnpairedFringe = true;
                        break;
                    }
                }
            }
            using var localMaxDeviation = new NativeArray<float>(hasPerVertexDeviation ? VertexPositionBuffer.Length : 0, Allocator.Temp);
            if (hasPerVertexDeviation) localMaxDeviation.CopyFrom(VertexMaxDeviation);
            using var uvQuadrics = new NativeArray<FaQemUvQuadric>(
                settings.ExperimentalUvEnabled && settings.ExperimentalUvWeight > 0 && VertexTexCoord0Buffer.Length != 0 ? VertexPositionBuffer.Length : 0,
                Allocator.Temp, NativeArrayOptions.ClearMemory);
            if (uvQuadrics.Length != 0) InitializeFaQemUvQuadrics(uvQuadrics, center, scale);
            using var envelope = new FaQemSurfaceEnvelope(VertexPositionBuffer, Triangles, DiscardedTriangle,
                center, scale, settings.MaxSurfaceDeviation > 0 ? settings.MaxSurfaceDeviation :
                    (hasCutOverlap || hasPerVertexDeviation || hasThinShellUnpairedFringe) ? double.PositiveInfinity : 0);
            UseFaQem = true;
            using var revisions = new NativeArray<int>(VertexPositionBuffer.Length, Allocator.Temp, NativeArrayOptions.ClearMemory);
            // The queue can grow as stale candidates await removal. Reclaim
            // replaced backing buffers immediately rather than at job end.
            using var queue = new NativeMinPriorityQueue<FaQemCandidate>(math.max(1, TriangleCount * 3), Allocator.Persistent);
            using var topologyWorkspace = new FaQemTopology.Workspace(Allocator.Temp);
            using var affectedVertices = new NativeHashSet<int>(64, Allocator.Temp);
            using var affectedTwinSync = new NativeList<int>(64, Allocator.Temp);
            using var affectedEdges = new NativeHashSet<int2>(384, Allocator.Temp);
            BuildFaQemCandidates(queue, sourceQuadrics, in displayed, uvQuadrics, revisions, seamFlags, localMaxDeviation, in thinShell, in seamGroups, center, scale, settings, envelope);
            var changedUv = false;
            while (TriangleCount > targetTriangleCount && queue.TryDequeue(out var candidate))
            {
                if (candidate.IsSeamGroup)
                {
                    if (IsDiscardedVertex(candidate.A) || IsDiscardedVertex(candidate.B) ||
                        candidate.RevisionA != revisions[candidate.A] || candidate.RevisionB != revisions[candidate.B] ||
                        (thinShell.HasPairs && (thinShell.Side[candidate.A] >= 0 || thinShell.Side[candidate.B] >= 0)))
                        continue;
                    if (!TryEvaluateSeamGroupDirection(
                            candidate.A, candidate.B, sourceQuadrics, in displayed, uvQuadrics, revisions, seamFlags, localMaxDeviation,
                            in thinShell, in seamGroups, center, scale, settings, envelope, topologyWorkspace,
                            validateTopology: true, out var groupPairs, out _))
                        continue;

                    affectedVertices.Clear();
                    var stayGroup = seamGroups.GroupId[candidate.A];
                    for (var pi = 0; pi < groupPairs.Length; pi++)
                    {
                        CollectFaQemStarVertices(groupPairs[pi].x, affectedVertices);
                        CollectFaQemStarVertices(groupPairs[pi].y, affectedVertices);
                    }
                    if (stayGroup >= 0)
                    {
                        foreach (var member in seamGroups.GroupMembers.GetValuesForKey(stayGroup))
                        {
                            if (!IsDiscardedVertex(member)) affectedVertices.Add(member);
                        }
                    }

                    for (var pi = 0; pi < groupPairs.Length; pi++)
                    {
                        var pairStay = groupPairs[pi].x;
                        var pairMove = groupPairs[pi].y;
                        var pairPos = VertexPositionBuffer[pairStay];
                        var pairMergedDelta = displayed.Active ? activeDeltas[pairStay] : default;
                        var pairCand = new FaQemCandidate
                        {
                            A = pairStay, B = pairMove,
                            RevisionA = revisions[pairStay], RevisionB = revisions[pairMove],
                            Position = pairPos, FollowerA = -1, FollowerB = -1,
                            IsSeamGroup = true, Cost = candidate.Cost,
                        };
                        RecordFaQemCollapse(pairCand);
                        if (RecordFaQemReplay)
                        {
                            FaQemReplaySteps.Add(new FaQemReplayStep
                            {
                                A = pairStay, B = pairMove, Position = pairPos,
                                Uv = default, SolvedUv = false,
                                PairedWithNext = pi < groupPairs.Length - 1,
                                PreserveSurvivorAttributes = true,
                            });
                        }
                        seamFlags.ElementAt(pairStay) |= (byte)(seamFlags[pairMove] & FaQemCutOverlapVertex);
                        if (localMaxDeviation.Length != 0)
                            localMaxDeviation.ElementAt(pairStay) = math.min(localMaxDeviation[pairStay], localMaxDeviation[pairMove]);
                        if (thinShell.HasPairs && thinShell.UnpairedThickness.IsCreated)
                            thinShell.UnpairedThickness.ElementAt(pairStay) = math.min(thinShell.UnpairedThickness[pairStay], thinShell.UnpairedThickness[pairMove]);
                        ApplyMerge(new VertexMerge
                        {
                            VertexAIndex = pairStay,
                            VertexBIndex = pairMove,
                            VertexAVersion = VertexVersions[pairStay],
                            VertexBVersion = VertexVersions[pairMove],
                            Position = pairPos,
                            Cost = (float)math.min(candidate.Cost, float.MaxValue),
                        }, preserveVertexAAttributes: true);
                        sourceQuadrics.ElementAt(pairStay) = sourceQuadrics[pairStay] + sourceQuadrics[pairMove];
                        if (displayed.Active)
                        {
                            activeDeltas.ElementAt(pairStay) = pairMergedDelta;
                            displayedQuadrics.ElementAt(pairStay) = displayedQuadrics[pairStay] + displayedQuadrics[pairMove];
                        }
                        if (displayed.HasPoses)
                        {
                            for (var p = 0; p < activePoseCount; p++)
                            {
                                var pOff = p * poseVertexCount;
                                poseQuadrics.ElementAt(pOff + pairStay) = poseQuadrics[pOff + pairStay] + poseQuadrics[pOff + pairMove];
                            }
                        }
                        if (uvQuadrics.Length != 0)
                            uvQuadrics.ElementAt(pairStay) = uvQuadrics[pairStay] + uvQuadrics[pairMove];
                        seamGroups.RemoveVertex(pairMove);
                        CollectFaQemStarVertices(pairStay, affectedVertices);
                    }
                    changedUv = true;
                    if (RecordFaQemCounts) FaQemTriangleCounts.Add(TriangleCount);
                    SyncAffectedPartners(affectedVertices, affectedTwinSync, in thinShell, in seamGroups);
                    foreach (var affectedVertex in affectedVertices)
                    {
                        if (IsDiscardedVertex(affectedVertex)) continue;
                        revisions.ElementAt(affectedVertex)++;
                    }
                    affectedEdges.Clear();
                    foreach (var affectedVertex in affectedVertices)
                        CollectFaQemOneRingEdges(affectedEdges, affectedVertex);
                    foreach (var edge in affectedEdges)
                        EnqueueFaQemCandidate(queue, sourceQuadrics, in displayed, uvQuadrics, revisions, seamFlags, localMaxDeviation, in thinShell, in seamGroups, edge, center, scale, settings, envelope);
                    continue;
                }

                if (IsDiscardedVertex(candidate.A) || IsDiscardedVertex(candidate.B) ||
                    candidate.RevisionA != revisions[candidate.A] || candidate.RevisionB != revisions[candidate.B] ||
                    !FaQemTopology.LinkConditionLocal(new int2(candidate.A, candidate.B), Triangles, DiscardedTriangle, VertexContainingTriangles, topologyWorkspace) ||
                    IsFaQemProtected(candidate.A, candidate.B, seamFlags, settings, in seamGroups) ||
                    (candidate.SolvedUv && !IsFaQemJointUvValid(new int2(candidate.A, candidate.B), candidate.Uv)) ||
                    !IsSkinningCollapseValid(candidate.A, candidate.B, candidate.Position, out _, (float)scale) ||
                    !IsFaQemPlacementValid(candidate, settings, in displayed, center, scale, envelope, seamFlags, localMaxDeviation) ||
                    (!candidate.HasFollower && !Options.AllowUnsafeGeometry &&
                        WillFaQemUnpairedThinShellCross(candidate.A, candidate.B, candidate.Position, center, scale, envelope, in thinShell))) continue;

                FaQemCandidate followerCandidate = default;
                if (candidate.HasFollower)
                {
                    if (IsDiscardedVertex(candidate.FollowerA) || IsDiscardedVertex(candidate.FollowerB) ||
                        candidate.FollowerRevisionA != revisions[candidate.FollowerA] ||
                        candidate.FollowerRevisionB != revisions[candidate.FollowerB] ||
                        !FaQemTopology.LinkConditionLocal(new int2(candidate.FollowerA, candidate.FollowerB), Triangles, DiscardedTriangle, VertexContainingTriangles, topologyWorkspace) ||
                        IsFaQemProtected(candidate.FollowerA, candidate.FollowerB, seamFlags, settings, in seamGroups) ||
                        !IsSkinningCollapseValid(candidate.FollowerA, candidate.FollowerB, candidate.FollowerPosition, out _, (float)scale)) continue;
                    followerCandidate = new FaQemCandidate
                    {
                        A = candidate.FollowerA, B = candidate.FollowerB,
                        RevisionA = candidate.FollowerRevisionA, RevisionB = candidate.FollowerRevisionB,
                        Position = candidate.FollowerPosition,
                        FollowerA = -1, FollowerB = -1,
                        Cost = candidate.Cost,
                    };
                    if (!IsFaQemPlacementValid(followerCandidate, settings, in displayed, center, scale, envelope, seamFlags, localMaxDeviation)) continue;
                    if (!Options.AllowUnsafeGeometry &&
                        WillFaQemThinShellWallsCross(candidate.A, candidate.B, candidate.Position,
                            candidate.FollowerA, candidate.FollowerB, candidate.FollowerPosition, in thinShell)) continue;
                }

                RecordFaQemCollapse(candidate);
                if (RecordFaQemReplay) FaQemReplaySteps.Add(new FaQemReplayStep
                {
                    A = candidate.A, B = candidate.B, Position = candidate.Position,
                    Uv = candidate.Uv, SolvedUv = candidate.SolvedUv,
                    PairedWithNext = candidate.HasFollower,
                });
                var survivor = candidate.A;
                var removed = candidate.B;
                var mergedDelta = displayed.Active ? PredictMergedActiveDelta(survivor, removed, candidate.Position, activeDeltas) : default;
                seamFlags.ElementAt(survivor) |= (byte)(seamFlags[removed] & FaQemCutOverlapVertex);
                if (localMaxDeviation.Length != 0)
                    localMaxDeviation.ElementAt(survivor) = math.min(localMaxDeviation[survivor], localMaxDeviation[removed]);
                if (!candidate.HasFollower && thinShell.HasPairs && thinShell.UnpairedThickness.IsCreated && thinShell.Side[survivor] == FaQemThinShellPairs.SideUnpaired)
                    thinShell.UnpairedThickness.ElementAt(survivor) = math.min(thinShell.UnpairedThickness[survivor], thinShell.UnpairedThickness[removed]);
                affectedVertices.Clear();
                CollectFaQemStarVertices(survivor, affectedVertices);
                CollectFaQemStarVertices(removed, affectedVertices);
                ApplyMerge(new VertexMerge
                {
                    VertexAIndex = survivor,
                    VertexBIndex = removed,
                    VertexAVersion = VertexVersions[survivor],
                    VertexBVersion = VertexVersions[removed],
                    Position = candidate.Position,
                    Cost = (float)math.min(candidate.Cost, float.MaxValue),
                });
                if (candidate.SolvedUv)
                {
                    var uv = VertexTexCoord0Buffer[survivor];
                    uv.xy = candidate.Uv;
                    VertexTexCoord0Buffer[survivor] = uv;
                    changedUv = true;
                }
                sourceQuadrics.ElementAt(survivor) = sourceQuadrics[survivor] + sourceQuadrics[removed];
                if (displayed.Active)
                {
                    activeDeltas.ElementAt(survivor) = mergedDelta;
                    displayedQuadrics.ElementAt(survivor) = displayedQuadrics[survivor] + displayedQuadrics[removed];
                }
                if (displayed.HasPoses)
                {
                    for (var p = 0; p < activePoseCount; p++)
                    {
                        var pOff = p * poseVertexCount;
                        poseQuadrics.ElementAt(pOff + survivor) = poseQuadrics[pOff + survivor] + poseQuadrics[pOff + removed];
                    }
                }
                if (uvQuadrics.Length != 0)
                    uvQuadrics.ElementAt(survivor) = uvQuadrics[survivor] + uvQuadrics[removed];
                CollectFaQemStarVertices(survivor, affectedVertices);

                if (candidate.HasFollower)
                {
                    thinShell.Offset.ElementAt(survivor) = candidate.FollowerPosition - candidate.Position;
                    RecordFaQemCollapse(followerCandidate);
                    if (RecordFaQemReplay) FaQemReplaySteps.Add(new FaQemReplayStep
                    {
                        A = followerCandidate.A, B = followerCandidate.B, Position = followerCandidate.Position,
                        Uv = default, SolvedUv = false, PairedWithNext = false,
                    });
                    var fSurvivor = followerCandidate.A;
                    var fRemoved = followerCandidate.B;
                    var fMergedDelta = displayed.Active ? PredictMergedActiveDelta(fSurvivor, fRemoved, followerCandidate.Position, activeDeltas) : default;
                    seamFlags.ElementAt(fSurvivor) |= (byte)(seamFlags[fRemoved] & FaQemCutOverlapVertex);
                    if (localMaxDeviation.Length != 0)
                        localMaxDeviation.ElementAt(fSurvivor) = math.min(localMaxDeviation[fSurvivor], localMaxDeviation[fRemoved]);
                    CollectFaQemStarVertices(fSurvivor, affectedVertices);
                    CollectFaQemStarVertices(fRemoved, affectedVertices);
                    ApplyMerge(new VertexMerge
                    {
                        VertexAIndex = fSurvivor,
                        VertexBIndex = fRemoved,
                        VertexAVersion = VertexVersions[fSurvivor],
                        VertexBVersion = VertexVersions[fRemoved],
                        Position = followerCandidate.Position,
                        Cost = (float)math.min(candidate.Cost, float.MaxValue),
                    });
                    sourceQuadrics.ElementAt(fSurvivor) = sourceQuadrics[fSurvivor] + sourceQuadrics[fRemoved];
                    if (displayed.Active)
                    {
                        activeDeltas.ElementAt(fSurvivor) = fMergedDelta;
                        displayedQuadrics.ElementAt(fSurvivor) = displayedQuadrics[fSurvivor] + displayedQuadrics[fRemoved];
                    }
                    if (displayed.HasPoses)
                    {
                        for (var p = 0; p < activePoseCount; p++)
                        {
                            var pOff = p * poseVertexCount;
                            poseQuadrics.ElementAt(pOff + fSurvivor) = poseQuadrics[pOff + fSurvivor] + poseQuadrics[pOff + fRemoved];
                        }
                    }
                    if (uvQuadrics.Length != 0)
                        uvQuadrics.ElementAt(fSurvivor) = uvQuadrics[fSurvivor] + uvQuadrics[fRemoved];
                    CollectFaQemStarVertices(fSurvivor, affectedVertices);
                }

                if (RecordFaQemCounts) FaQemTriangleCounts.Add(TriangleCount);
                SyncAffectedPartners(affectedVertices, affectedTwinSync, in thinShell, in seamGroups);
                // Revisions must be advanced for the complete change set
                // before any replacement candidates are queued. Queueing
                // during the first pass creates entries that become
                // immediately stale when a later affected vertex is
                // advanced, and repeats the same edge many times.
                foreach (var affectedVertex in affectedVertices)
                {
                    if (IsDiscardedVertex(affectedVertex)) continue;
                    revisions.ElementAt(affectedVertex)++;
                }
                affectedEdges.Clear();
                foreach (var affectedVertex in affectedVertices)
                    CollectFaQemOneRingEdges(affectedEdges, affectedVertex);
                foreach (var edge in affectedEdges)
                    EnqueueFaQemCandidate(queue, sourceQuadrics, in displayed, uvQuadrics, revisions, seamFlags, localMaxDeviation, in thinShell, in seamGroups, edge, center, scale, settings, envelope);
            }
            if (changedUv && !SkipOutputOnlyWork) RebuildFaQemUvTangents();
            UseFaQem = false;
        }

        void SyncAffectedPartners(NativeHashSet<int> affectedVertices, NativeList<int> scratch, in FaQemThinShellPairs thinShell, in FaQemSeamGroups seamGroups)
        {
            if (!thinShell.HasPairs && !seamGroups.HasGroups) return;
            scratch.Clear();
            foreach (var affectedVertex in affectedVertices)
            {
                if (thinShell.HasPairs)
                {
                    var tw = thinShell.Twin[affectedVertex];
                    if (tw >= 0 && !IsDiscardedVertex(tw)) scratch.Add(tw);
                }
                if (seamGroups.HasGroups && (uint)affectedVertex < (uint)seamGroups.GroupId.Length)
                {
                    var g = seamGroups.GroupId[affectedVertex];
                    if (g >= 0)
                    {
                        foreach (var member in seamGroups.GroupMembers.GetValuesForKey(g))
                        {
                            if (!IsDiscardedVertex(member)) scratch.Add(member);
                        }
                    }
                }
            }
            for (var i = 0; i < scratch.Length; i++)
                affectedVertices.Add(scratch[i]);
        }

        void RemoveFaQemDegenerateFaces(NativeArray<byte> seamFlags)
        {
            var hasDeformation = HasSourceBlendShapes || BlendShapes.Length > 0 || VertexBlendWeightBuffer.Length > 0;
            for (var ti = 0; ti < Triangles.Length; ti++)
                if (!IsDiscardedTriangle(ti) && !FaQemTopology.IsGeometricallyValid(Triangles[ti], VertexPositionBuffer))
                {
                    var degenerate = Triangles[ti];
                    var hasExplicitlyProtected = IsExplicitlyProtected(degenerate.x) || IsExplicitlyProtected(degenerate.y) || IsExplicitlyProtected(degenerate.z);
                    // A flat rest-pose face can open under a blend shape or skinning.
                    // Keep its vertices fixed even when optional seam/border guards are off.
                    if ((hasDeformation || hasExplicitlyProtected) && degenerate.x != degenerate.y &&
                        degenerate.y != degenerate.z && degenerate.z != degenerate.x)
                    {
                        seamFlags.ElementAt(degenerate.x) |= FaQemDeformableDegenerateVertex;
                        seamFlags.ElementAt(degenerate.y) |= FaQemDeformableDegenerateVertex;
                        seamFlags.ElementAt(degenerate.z) |= FaQemDeformableDegenerateVertex;
                        continue;
                    }
                    if (hasExplicitlyProtected) continue;
                    VertexContainingTriangles.Remove(degenerate.x, ti);
                    VertexContainingTriangles.Remove(degenerate.y, ti);
                    VertexContainingTriangles.Remove(degenerate.z, ti);
                    if (!VertexContainingTriangles.ContainsKey(degenerate.x)) DiscardVertex(degenerate.x);
                    if (!VertexContainingTriangles.ContainsKey(degenerate.y)) DiscardVertex(degenerate.y);
                    if (!VertexContainingTriangles.ContainsKey(degenerate.z)) DiscardVertex(degenerate.z);
                    DiscardTriangle(ti);
                }
        }

        readonly bool TryGetFaQemNormalization(out double3 center, out double scale)
        {
            var min = new double3(double.PositiveInfinity);
            var max = new double3(double.NegativeInfinity);
            for (var i = 0; i < VertexPositionBuffer.Length; i++)
            {
                if (IsDiscardedVertex(i)) continue;
                var p = (double3)VertexPositionBuffer[i];
                if (!math.all(math.isfinite(p))) { center = default; scale = 0d; return false; }
                min = math.min(min, p); max = math.max(max, p);
            }
            center = (min + max) * 0.5d;
            scale = math.length(max - min);
            if (!math.isfinite(scale) || scale <= 1e-15) scale = 1d;
            return math.all(math.isfinite(center));
        }

        void InitializeFaQemSourceQuadrics(NativeArray<FaQemQuadric> quadrics, double3 center, double scale, FaQemOptions settings, in FaQemSeamGroups seamGroups)
        {
            using var fallbackNormals = new NativeArray<double3>(quadrics.Length, Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (var triangleIndex = 0; triangleIndex < Triangles.Length; triangleIndex++)
            {
                if (IsDiscardedTriangle(triangleIndex) || !FaQemTopology.IsGeometricallyValid(Triangles[triangleIndex], VertexPositionBuffer)) continue;
                var t = Triangles[triangleIndex];
                var a = ((double3)VertexPositionBuffer[t.x] - center) / scale;
                var b = ((double3)VertexPositionBuffer[t.y] - center) / scale;
                var c = ((double3)VertexPositionBuffer[t.z] - center) / scale;
                var cross = math.cross(b - a, c - a);
                var twiceArea = math.length(cross);
                if (!math.isfinite(twiceArea) || twiceArea <= FaQemMath.AreaEpsilon) continue;
                var normal = cross / twiceArea;
                var area = 0.5d * twiceArea;
                var planeWeight = settings.UseInverseAreaWeighting
                    ? 1d / (settings.PlaneAreaWeight * math.max(area, FaQemMath.AreaEpsilon))
                    : settings.PlaneAreaWeight;
                var q = FaQemQuadric.Plane(normal, a, planeWeight);
                quadrics[t.x] += q; quadrics[t.y] += q; quadrics[t.z] += q;
                fallbackNormals.ElementAt(t.x) += cross;
                fallbackNormals.ElementAt(t.y) += cross;
                fallbackNormals.ElementAt(t.z) += cross;
            }
            if (settings.NormalWeight > 0d)
            {
                // Eq. 10 is a source-vertex term, so add one tangent-plane
                // quadric per vertex rather than multiplying it by valence.
                for (var vertex = 0; vertex < quadrics.Length; vertex++)
                {
                    if (IsDiscardedVertex(vertex)) continue;
                    var normal = fallbackNormals[vertex];
                    if (VertexNormalBuffer.Length == quadrics.Length)
                    {
                        var sourceNormal = (double3)VertexNormalBuffer[vertex].xyz;
                        if (math.all(math.isfinite(sourceNormal)) && math.lengthsq(sourceNormal) > FaQemMath.AreaEpsilon)
                            normal = sourceNormal;
                    }
                    normal = math.normalizesafe(normal);
                    if (math.lengthsq(normal) > FaQemMath.AreaEpsilon)
                    {
                        var point = ((double3)VertexPositionBuffer[vertex] - center) / scale;
                        quadrics[vertex] += FaQemQuadric.Plane(normal, point, settings.NormalWeight);
                    }
                }
            }
            AddFaQemSourceBoundaryQuadrics(quadrics, center, scale, settings.BoundaryWeight, in seamGroups);
        }

        void AddFaQemSourceBoundaryQuadrics(NativeArray<FaQemQuadric> quadrics, double3 center, double scale, double weight, in FaQemSeamGroups seamGroups)
        {
            if (weight <= 0d) return;
            using var incidence = new NativeHashMap<int2, int>(math.max(1, TriangleCount * 3), Allocator.Temp);
            for (var ti = 0; ti < Triangles.Length; ti++)
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                IncrementFaQemIncidence(incidence, FaQemTopology.CanonicalEdge(t.x, t.y));
                IncrementFaQemIncidence(incidence, FaQemTopology.CanonicalEdge(t.y, t.z));
                IncrementFaQemIncidence(incidence, FaQemTopology.CanonicalEdge(t.z, t.x));
            }
            using var boundaryNeighbors = new NativeParallelMultiHashMap<int, int>(math.max(1, incidence.Count / 4 + 16), Allocator.Temp);
            foreach (var pair in incidence)
            {
                if (pair.Value != 1) continue;
                if (seamGroups.HasGroups && seamGroups.IsSeamEdge(pair.Key.x, pair.Key.y, VertexPositionBuffer, Triangles, DiscardedTriangle, VertexContainingTriangles))
                    continue;
                boundaryNeighbors.Add(pair.Key.x, pair.Key.y);
                boundaryNeighbors.Add(pair.Key.y, pair.Key.x);
            }
            using var neighbors = new NativeHashSet<int>(8, Allocator.Temp);
            for (var v = 0; v < quadrics.Length; v++)
            {
                if (IsDiscardedVertex(v)) continue;
                var first = int.MaxValue;
                var second = int.MaxValue;
                neighbors.Clear();
                foreach (var neighbor in boundaryNeighbors.GetValuesForKey(v))
                {
                    if (!neighbors.Add(neighbor)) continue;
                    if (neighbor < first) { second = first; first = neighbor; }
                    else if (neighbor < second) second = neighbor;
                }
                // Equation 6-9 is defined for the two ordered boundary
                // neighbors at a vertex. Non-manifold boundary fans with
                // three or more neighbors have no unambiguous stencil.
                if (neighbors.Count != 2 || first == int.MaxValue || second == int.MaxValue) continue;
                var v1 = ((double3)VertexPositionBuffer[v] - center) / scale;
                var v2 = ((double3)VertexPositionBuffer[first] - center) / scale;
                var v3 = ((double3)VertexPositionBuffer[second] - center) / scale;
                var delta1 = v3 - v2;
                var length = math.length(delta1);
                if (!math.isfinite(length) || length <= 1e-12) continue;
                var delta2 = v3 - 2d * v1 + v2;
                var curvature = math.length(math.cross(delta1, delta2)) / (length * length * length);
                if (!math.isfinite(curvature) || curvature <= 0d) continue;
                var n1 = math.cross(v1 - v2, v3 - v1); // Equation 7, deliberately unnormalized.
                var d = v1 - v2;                       // Equation 8, deliberately unnormalized.
                var scaledWeight = weight * curvature;
                quadrics[v] += FaQemQuadric.Plane(n1, v1, scaledWeight) + FaQemQuadric.Plane(d, v1, scaledWeight);
            }
        }

        static void IncrementFaQemIncidence(NativeHashMap<int2, int> incidence, int2 edge)
        {
            if (incidence.TryGetValue(edge, out var count)) incidence[edge] = count + 1;
            else incidence.Add(edge, 1);
        }

        readonly bool TryGetFaQemDisplayedNormalization(double restScale, out double3 center, out double scale)
        {
            center = default;
            scale = 0d;
            if (ActiveBlendShapeDeltas.Length != VertexPositionBuffer.Length) return false;
            var min = new double3(double.PositiveInfinity);
            var max = new double3(double.NegativeInfinity);
            var anyNonZero = false;
            for (var i = 0; i < VertexPositionBuffer.Length; i++)
            {
                if (IsDiscardedVertex(i)) continue;
                var d = ActiveBlendShapeDeltas[i];
                if (!math.all(math.isfinite(d))) return false;
                if (math.lengthsq(d) > 1e-16f) anyNonZero = true;
                var p = (double3)VertexPositionBuffer[i] + (double3)d;
                if (!math.all(math.isfinite(p))) return false;
                min = math.min(min, p);
                max = math.max(max, p);
            }
            if (!anyNonZero) return false;
            center = (min + max) * 0.5d;
            var diag = math.length(max - min);
            if (!math.isfinite(diag) || !math.all(math.isfinite(center))) return false;
            scale = math.max(restScale, diag);
            if (!math.isfinite(scale) || scale <= 1e-15d) scale = 1d;
            return true;
        }

        void InitializeFaQemDisplayedQuadrics(NativeArray<FaQemQuadric> quadrics, NativeArray<float3> activeDeltas,
            double3 dispCenter, double dispScale, FaQemOptions settings, in FaQemSeamGroups seamGroups)
        {
            using var fallbackNormals = new NativeArray<double3>(quadrics.Length, Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (var triangleIndex = 0; triangleIndex < Triangles.Length; triangleIndex++)
            {
                if (IsDiscardedTriangle(triangleIndex)) continue;
                var t = Triangles[triangleIndex];
                if (t.x == t.y || t.y == t.z || t.z == t.x) continue;
                var a = ((double3)VertexPositionBuffer[t.x] + (double3)activeDeltas[t.x] - dispCenter) / dispScale;
                var b = ((double3)VertexPositionBuffer[t.y] + (double3)activeDeltas[t.y] - dispCenter) / dispScale;
                var c = ((double3)VertexPositionBuffer[t.z] + (double3)activeDeltas[t.z] - dispCenter) / dispScale;
                var cross = math.cross(b - a, c - a);
                var twiceArea = math.length(cross);
                if (!math.isfinite(twiceArea) || twiceArea <= FaQemMath.AreaEpsilon) continue;
                var normal = cross / twiceArea;
                var area = 0.5d * twiceArea;
                var planeWeight = settings.UseInverseAreaWeighting
                    ? 1d / (settings.PlaneAreaWeight * math.max(area, FaQemMath.AreaEpsilon))
                    : settings.PlaneAreaWeight;
                var q = FaQemQuadric.Plane(normal, a, planeWeight);
                quadrics.ElementAt(t.x) += q;
                quadrics.ElementAt(t.y) += q;
                quadrics.ElementAt(t.z) += q;
                fallbackNormals.ElementAt(t.x) += cross;
                fallbackNormals.ElementAt(t.y) += cross;
                fallbackNormals.ElementAt(t.z) += cross;
            }
            if (settings.NormalWeight > 0d)
            {
                for (var vertex = 0; vertex < quadrics.Length; vertex++)
                {
                    if (IsDiscardedVertex(vertex)) continue;
                    var normal = math.normalizesafe(fallbackNormals[vertex]);
                    if (math.lengthsq(normal) > FaQemMath.AreaEpsilon)
                    {
                        var point = ((double3)VertexPositionBuffer[vertex] + (double3)activeDeltas[vertex] - dispCenter) / dispScale;
                        quadrics.ElementAt(vertex) += FaQemQuadric.Plane(normal, point, settings.NormalWeight);
                    }
                }
            }
            AddFaQemDisplayedBoundaryQuadrics(quadrics, activeDeltas, dispCenter, dispScale, settings.BoundaryWeight, in seamGroups);
        }

        void AddFaQemDisplayedBoundaryQuadrics(NativeArray<FaQemQuadric> quadrics, NativeArray<float3> activeDeltas,
            double3 dispCenter, double dispScale, double weight, in FaQemSeamGroups seamGroups)
        {
            if (weight <= 0d) return;
            using var incidence = new NativeHashMap<int2, int>(math.max(1, TriangleCount * 3), Allocator.Temp);
            for (var ti = 0; ti < Triangles.Length; ti++)
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                IncrementFaQemIncidence(incidence, FaQemTopology.CanonicalEdge(t.x, t.y));
                IncrementFaQemIncidence(incidence, FaQemTopology.CanonicalEdge(t.y, t.z));
                IncrementFaQemIncidence(incidence, FaQemTopology.CanonicalEdge(t.z, t.x));
            }
            using var boundaryNeighbors = new NativeParallelMultiHashMap<int, int>(math.max(1, incidence.Count / 4 + 16), Allocator.Temp);
            foreach (var pair in incidence)
            {
                if (pair.Value != 1) continue;
                if (seamGroups.HasGroups && seamGroups.IsSeamEdge(pair.Key.x, pair.Key.y, VertexPositionBuffer, Triangles, DiscardedTriangle, VertexContainingTriangles))
                    continue;
                boundaryNeighbors.Add(pair.Key.x, pair.Key.y);
                boundaryNeighbors.Add(pair.Key.y, pair.Key.x);
            }
            using var neighbors = new NativeHashSet<int>(8, Allocator.Temp);
            for (var v = 0; v < quadrics.Length; v++)
            {
                if (IsDiscardedVertex(v)) continue;
                var first = int.MaxValue;
                var second = int.MaxValue;
                neighbors.Clear();
                foreach (var neighbor in boundaryNeighbors.GetValuesForKey(v))
                {
                    if (!neighbors.Add(neighbor)) continue;
                    if (neighbor < first) { second = first; first = neighbor; }
                    else if (neighbor < second) second = neighbor;
                }
                if (neighbors.Count != 2 || first == int.MaxValue || second == int.MaxValue) continue;
                var v1 = ((double3)VertexPositionBuffer[v] + (double3)activeDeltas[v] - dispCenter) / dispScale;
                var v2 = ((double3)VertexPositionBuffer[first] + (double3)activeDeltas[first] - dispCenter) / dispScale;
                var v3 = ((double3)VertexPositionBuffer[second] + (double3)activeDeltas[second] - dispCenter) / dispScale;
                var delta1 = v3 - v2;
                var length = math.length(delta1);
                if (!math.isfinite(length) || length <= 1e-12) continue;
                var delta2 = v3 - 2d * v1 + v2;
                var curvature = math.length(math.cross(delta1, delta2)) / (length * length * length);
                if (!math.isfinite(curvature) || curvature <= 0d) continue;
                var n1 = math.cross(v1 - v2, v3 - v1);
                var d = v1 - v2;
                var scaledWeight = weight * curvature;
                quadrics.ElementAt(v) += FaQemQuadric.Plane(n1, v1, scaledWeight) + FaQemQuadric.Plane(d, v1, scaledWeight);
            }
        }

        readonly float3 PredictMergedActiveDelta(int vertexA, int vertexB, float3 mergePosition, NativeArray<float3> activeDeltas)
        {
            if (!UseBlenderDecimate && Options.UseBarycentricCoordinateInterpolation)
            {
                foreach (var ti in VertexContainingTriangles.GetValuesForKey(vertexA))
                {
                    if (IsDiscardedTriangle(ti)) continue;
                    var triangle = Triangles[ti];
                    if (math.any(triangle == vertexB))
                    {
                        var triPos = new float3x3
                        {
                            c0 = VertexPositionBuffer[triangle.x],
                            c1 = VertexPositionBuffer[triangle.y],
                            c2 = VertexPositionBuffer[triangle.z],
                        };
                        var bary = ComputeBarycentricCoordinate(triPos, mergePosition);
                        return activeDeltas[triangle.x] * bary.x + activeDeltas[triangle.y] * bary.y + activeDeltas[triangle.z] * bary.z;
                    }
                }
            }
            var lerpFactor = ComputeLerpFactor(vertexA, vertexB, mergePosition);
            return math.lerp(activeDeltas[vertexA], activeDeltas[vertexB], lerpFactor);
        }

        readonly float3 SkinPointForPose(
            float3 point,
            ReadOnlySpan<uint> indices,
            ReadOnlySpan<float> weights,
            int poseIndex,
            int boneCount)
        {
            var rowOffset = poseIndex * boneCount;
            var acc = float3.zero;
            var weightSum = 0f;
            var p4 = new float4(point, 1f);
            for (var i = 0; i < indices.Length; i++)
            {
                var w = weights[i];
                if (!(w > 0f)) continue;
                var bi = (int)indices[i];
                if ((uint)bi >= (uint)boneCount) continue;
                acc += math.mul(PoseSkinMatrices[rowOffset + bi], p4).xyz * w;
                weightSum += w;
            }
            if (weightSum > 1e-6f)
                return math.abs(weightSum - 1f) > 1e-4f ? acc / weightSum : acc;
            return point;
        }

        bool InitializeFaQemPoseQuadrics(
            NativeArray<FaQemQuadric> poseQuadrics,
            NativeArray<double3> poseCenters,
            NativeArray<double> poseScales,
            NativeArray<float3> activeDeltas,
            bool hasDisplayedShape,
            double restScale,
            FaQemOptions settings,
            in FaQemSeamGroups seamGroups,
            int boneDim)
        {
            var vCount = VertexPositionBuffer.Length;
            using var posedVerts = new NativeArray<float3>(vCount, Allocator.Temp);
            using var fallbackNormals = new NativeArray<double3>(vCount, Allocator.Temp);
            using var boundaryStencils = new NativeList<int3>(math.max(1, TriangleCount / 4), Allocator.Temp);
            if (settings.BoundaryWeight > 0d)
            {
                using var incidence = new NativeHashMap<int2, int>(math.max(1, TriangleCount * 3), Allocator.Temp);
                for (var ti = 0; ti < Triangles.Length; ti++)
                {
                    if (IsDiscardedTriangle(ti)) continue;
                    var t = Triangles[ti];
                    IncrementFaQemIncidence(incidence, FaQemTopology.CanonicalEdge(t.x, t.y));
                    IncrementFaQemIncidence(incidence, FaQemTopology.CanonicalEdge(t.y, t.z));
                    IncrementFaQemIncidence(incidence, FaQemTopology.CanonicalEdge(t.z, t.x));
                }
                using var boundaryNeighbors = new NativeParallelMultiHashMap<int, int>(math.max(1, incidence.Count / 4 + 16), Allocator.Temp);
                foreach (var pair in incidence)
                {
                    if (pair.Value != 1) continue;
                    if (seamGroups.HasGroups && seamGroups.IsSeamEdge(pair.Key.x, pair.Key.y, VertexPositionBuffer, Triangles, DiscardedTriangle, VertexContainingTriangles))
                        continue;
                    boundaryNeighbors.Add(pair.Key.x, pair.Key.y);
                    boundaryNeighbors.Add(pair.Key.y, pair.Key.x);
                }
                using var neighbors = new NativeHashSet<int>(8, Allocator.Temp);
                for (var v = 0; v < vCount; v++)
                {
                    if (IsDiscardedVertex(v)) continue;
                    var first = int.MaxValue;
                    var second = int.MaxValue;
                    neighbors.Clear();
                    foreach (var neighbor in boundaryNeighbors.GetValuesForKey(v))
                    {
                        if (!neighbors.Add(neighbor)) continue;
                        if (neighbor < first) { second = first; first = neighbor; }
                        else if (neighbor < second) second = neighbor;
                    }
                    if (neighbors.Count == 2 && first != int.MaxValue && second != int.MaxValue)
                        boundaryStencils.Add(new int3(v, first, second));
                }
            }

            var allIndices = VertexBlendIndicesBuffer.AsSpan();
            var allWeights = VertexBlendWeightBuffer.AsSpan();

            for (var p = 0; p < PoseCount; p++)
            {
                var min = new double3(double.PositiveInfinity);
                var max = new double3(double.NegativeInfinity);
                for (var v = 0; v < vCount; v++)
                {
                    if (IsDiscardedVertex(v)) continue;
                    var srcPos = hasDisplayedShape ? VertexPositionBuffer[v] + activeDeltas[v] : VertexPositionBuffer[v];
                    var posed = SkinPointForPose(
                        srcPos,
                        allIndices.Slice(v * boneDim, boneDim),
                        allWeights.Slice(v * boneDim, boneDim),
                        p,
                        PoseBoneCount);
                    if (!math.all(math.isfinite(posed))) return false;
                    posedVerts.ElementAt(v) = posed;
                    min = math.min(min, (double3)posed);
                    max = math.max(max, (double3)posed);
                }
                var pCenter = (min + max) * 0.5d;
                var pDiag = math.length(max - min);
                if (!math.isfinite(pDiag) || !math.all(math.isfinite(pCenter))) return false;
                var pScale = math.max(restScale, pDiag);
                if (!math.isfinite(pScale) || pScale <= 1e-15d) pScale = 1d;
                poseCenters.ElementAt(p) = pCenter;
                poseScales.ElementAt(p) = pScale;

                for (var v = 0; v < vCount; v++) fallbackNormals.ElementAt(v) = double3.zero;
                var pOff = p * vCount;
                for (var ti = 0; ti < Triangles.Length; ti++)
                {
                    if (IsDiscardedTriangle(ti)) continue;
                    var t = Triangles[ti];
                    if (t.x == t.y || t.y == t.z || t.z == t.x) continue;
                    var a = ((double3)posedVerts[t.x] - pCenter) / pScale;
                    var b = ((double3)posedVerts[t.y] - pCenter) / pScale;
                    var c = ((double3)posedVerts[t.z] - pCenter) / pScale;
                    var cross = math.cross(b - a, c - a);
                    var twiceArea = math.length(cross);
                    if (!math.isfinite(twiceArea) || twiceArea <= FaQemMath.AreaEpsilon) continue;
                    var normal = cross / twiceArea;
                    var area = 0.5d * twiceArea;
                    var planeWeight = settings.UseInverseAreaWeighting
                        ? 1d / (settings.PlaneAreaWeight * math.max(area, FaQemMath.AreaEpsilon))
                        : settings.PlaneAreaWeight;
                    var q = FaQemQuadric.Plane(normal, a, planeWeight);
                    poseQuadrics.ElementAt(pOff + t.x) += q;
                    poseQuadrics.ElementAt(pOff + t.y) += q;
                    poseQuadrics.ElementAt(pOff + t.z) += q;
                    fallbackNormals.ElementAt(t.x) += cross;
                    fallbackNormals.ElementAt(t.y) += cross;
                    fallbackNormals.ElementAt(t.z) += cross;
                }
                if (settings.NormalWeight > 0d)
                {
                    for (var v = 0; v < vCount; v++)
                    {
                        if (IsDiscardedVertex(v)) continue;
                        var normal = math.normalizesafe(fallbackNormals[v]);
                        if (math.lengthsq(normal) > FaQemMath.AreaEpsilon)
                        {
                            var point = ((double3)posedVerts[v] - pCenter) / pScale;
                            poseQuadrics.ElementAt(pOff + v) += FaQemQuadric.Plane(normal, point, settings.NormalWeight);
                        }
                    }
                }
                if (settings.BoundaryWeight > 0d && boundaryStencils.Length > 0)
                {
                    for (var bi = 0; bi < boundaryStencils.Length; bi++)
                    {
                        var st = boundaryStencils[bi];
                        var v1 = ((double3)posedVerts[st.x] - pCenter) / pScale;
                        var v2 = ((double3)posedVerts[st.y] - pCenter) / pScale;
                        var v3 = ((double3)posedVerts[st.z] - pCenter) / pScale;
                        var delta1 = v3 - v2;
                        var length = math.length(delta1);
                        if (!math.isfinite(length) || length <= 1e-12) continue;
                        var delta2 = v3 - 2d * v1 + v2;
                        var curvature = math.length(math.cross(delta1, delta2)) / (length * length * length);
                        if (!math.isfinite(curvature) || curvature <= 0d) continue;
                        var n1 = math.cross(v1 - v2, v3 - v1);
                        var d = v1 - v2;
                        var scaledWeight = settings.BoundaryWeight * curvature;
                        poseQuadrics.ElementAt(pOff + st.x) += FaQemQuadric.Plane(n1, v1, scaledWeight) + FaQemQuadric.Plane(d, v1, scaledWeight);
                    }
                }
            }
            return true;
        }

        readonly double EvaluateFaQemGeometryCost(
            FaQemQuadric restQ,
            double3 restNorm,
            int vertexA,
            int vertexB,
            float3 restWorld,
            in FaQemDisplayedShape displayed,
            bool preserveSurvivorAttributes = false)
        {
            var restCost = restQ.Evaluate(restNorm);
            if (!displayed.HasAnyExtraShape) return restCost;
            var baseCost = restCost;
            var mergedDelta = float3.zero;
            if (displayed.Active)
            {
                mergedDelta = preserveSurvivorAttributes
                    ? displayed.ActiveDeltas[vertexA]
                    : PredictMergedActiveDelta(vertexA, vertexB, restWorld, displayed.ActiveDeltas);
                var dispNorm = ((double3)restWorld + (double3)mergedDelta - displayed.Center) / displayed.Scale;
                var dispCost = (displayed.Quadrics[vertexA] + displayed.Quadrics[vertexB]).Evaluate(dispNorm);
                if (!math.isfinite(restCost) || !math.isfinite(dispCost)) return double.NaN;
                baseCost = (1d - FaQemDisplayedShapeWeight) * math.max(0d, restCost) +
                           FaQemDisplayedShapeWeight * math.max(0d, dispCost);
            }
            if (!displayed.HasPoses) return baseCost;

            var boneDim = VertexBlendIndicesBuffer.Length / VertexPositionBuffer.Length;
            var allIndices = VertexBlendIndicesBuffer.AsSpan();
            var allWeights = VertexBlendWeightBuffer.AsSpan();
            var indicesA = allIndices.Slice(vertexA * boneDim, boneDim);
            var weightsA = allWeights.Slice(vertexA * boneDim, boneDim);
            Span<uint> mergedIndices = stackalloc uint[boneDim];
            Span<float> mergedWeights = stackalloc float[boneDim];
            if (preserveSurvivorAttributes)
            {
                indicesA.CopyTo(mergedIndices);
                weightsA.CopyTo(mergedWeights);
            }
            else
            {
                var indicesB = allIndices.Slice(vertexB * boneDim, boneDim);
                var weightsB = allWeights.Slice(vertexB * boneDim, boneDim);
                var lerpFactor = ComputeLerpFactor(vertexA, vertexB, restWorld);
                if (!SkinningCollapseMetrics.TrySimulateMerged(indicesA, weightsA, indicesB, weightsB, lerpFactor, mergedIndices, mergedWeights, out _))
                    return double.NaN;
            }

            var shapedWorld = restWorld + mergedDelta;
            var poseCostSum = 0d;
            var vCount = displayed.VertexCount;
            for (var p = 0; p < displayed.PoseCount; p++)
            {
                var posedWorld = SkinPointForPose(shapedWorld, mergedIndices, mergedWeights, p, displayed.PoseBoneCount);
                var posedNorm = ((double3)posedWorld - displayed.PoseCenters[p]) / displayed.PoseScales[p];
                var pOff = p * vCount;
                var pCost = (displayed.PoseQuadrics[pOff + vertexA] + displayed.PoseQuadrics[pOff + vertexB]).Evaluate(posedNorm);
                if (!math.isfinite(pCost)) return double.NaN;
                poseCostSum += math.max(0d, pCost);
            }
            var meanPoseCost = poseCostSum / displayed.PoseCount;
            if (!math.isfinite(baseCost) || !math.isfinite(meanPoseCost)) return double.NaN;
            return (1d - FaQemPoseWeight) * math.max(0d, baseCost) + FaQemPoseWeight * meanPoseCost;
        }

        void BuildFaQemCandidates(NativeMinPriorityQueue<FaQemCandidate> queue, NativeArray<FaQemQuadric> sourceQuadrics, in FaQemDisplayedShape displayed, NativeArray<FaQemUvQuadric> uvQuadrics,
            NativeArray<int> revisions, NativeArray<byte> seamFlags, NativeArray<float> localMaxDeviation, in FaQemThinShellPairs thinShell, in FaQemSeamGroups seamGroups,
            double3 center, double scale, FaQemOptions settings, FaQemSurfaceEnvelope envelope)
        {
            using var edges = new NativeHashSet<int2>(math.max(1, TriangleCount * 3), Allocator.Temp);
            for (var i = 0; i < Triangles.Length; i++)
            {
                if (IsDiscardedTriangle(i)) continue;
                var t = Triangles[i];
                edges.Add(FaQemTopology.CanonicalEdge(t.x, t.y));
                edges.Add(FaQemTopology.CanonicalEdge(t.y, t.z));
                edges.Add(FaQemTopology.CanonicalEdge(t.z, t.x));
            }
            foreach (var edge in edges)
            {
                EnqueueFaQemCandidate(queue, sourceQuadrics, in displayed, uvQuadrics, revisions, seamFlags, localMaxDeviation, in thinShell, in seamGroups, edge, center, scale, settings, envelope);
            }
        }

        void CollectFaQemOneRingEdges(NativeHashSet<int2> edges, int vertex)
        {
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                // Only endpoints whose revisions changed need new candidates.
                // The opposite edge is unchanged unless one of its endpoints is
                // also in the affected set, in which case that endpoint adds it.
                // Re-enqueuing it here repeats the solve and leaves duplicate
                // candidates with the same revisions in the queue.
                for (var i = 0; i < 3; i++)
                {
                    if (t[i] != vertex) continue;
                    edges.Add(FaQemTopology.CanonicalEdge(vertex, t[(i + 1) % 3]));
                    edges.Add(FaQemTopology.CanonicalEdge(vertex, t[(i + 2) % 3]));
                    break;
                }
            }
        }

        void CollectFaQemStarVertices(int vertex, NativeHashSet<int> result)
        {
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var triangle = Triangles[ti];
                result.Add(triangle.x);
                result.Add(triangle.y);
                result.Add(triangle.z);
            }
        }

        readonly bool TryEvaluateFaQemFollowerPlacement(int followerA, int followerB, float3 followerWorld,
            FaQemQuadric followerQ, in FaQemDisplayedShape displayed, NativeArray<FaQemUvQuadric> uvQuadrics, NativeArray<byte> seamFlags,
            NativeArray<float> localMaxDeviation, double3 center, double scale, FaQemOptions settings, FaQemSurfaceEnvelope envelope,
            out double followerCost)
        {
            followerCost = 0d;
            if (!math.all(math.isfinite(followerWorld))) return false;
            var followerNorm = ((double3)followerWorld - center) / scale;
            var cost = EvaluateFaQemGeometryCost(followerQ, followerNorm, followerA, followerB, followerWorld, in displayed);
            if (settings.AreaWeight > 0d && !Options.PreserveBorderEdges)
                cost += settings.AreaWeight * ComputeFaQemAreaCost(new int2(followerA, followerB), followerNorm, center, scale);
            if (uvQuadrics.Length != 0)
            {
                var uv = PredictFaQemMergedUv(followerA, followerB, followerWorld);
                var uvCost = (uvQuadrics[followerA] + uvQuadrics[followerB]).ComputeError(followerNorm, (double2)uv);
                if (!math.isfinite(uvCost) || uvCost < -1e-8d) return false;
                cost += settings.ExperimentalUvWeight * math.max(0d, uvCost);
            }
            if (!IsSkinningCollapseValid(followerA, followerB, followerWorld, out var skinningPenalty, (float)scale)) return false;
            if (Options.SkinningProtection.Enabled)
                cost += Options.SkinningProtection.Strength * skinningPenalty * skinningPenalty;
            if (!math.isfinite(cost)) return false;
            var followerCandidate = new FaQemCandidate
            {
                A = followerA, B = followerB, Position = followerWorld,
                FollowerA = -1, FollowerB = -1, Cost = math.max(0d, cost),
            };
            // Enforce the active surface envelope (including tighter cut-overlap and
            // per-vertex proximity tolerances) as well as normal-flip and degenerate-face
            // checks on the follower wall so varying wall thickness cannot drift past limits.
            if (!IsFaQemPlacementValid(followerCandidate, settings, in displayed, center, scale, envelope, seamFlags, localMaxDeviation)) return false;
            followerCost = math.max(0d, cost);
            return true;
        }

        readonly bool TryEvaluateSeamGroupDirection(
            int stayRep,
            int moveRep,
            NativeArray<FaQemQuadric> sourceQuadrics,
            in FaQemDisplayedShape displayed,
            NativeArray<FaQemUvQuadric> uvQuadrics,
            NativeArray<int> revisions,
            NativeArray<byte> seamFlags,
            NativeArray<float> localMaxDeviation,
            in FaQemThinShellPairs thinShell,
            in FaQemSeamGroups seamGroups,
            double3 center,
            double scale,
            FaQemOptions settings,
            FaQemSurfaceEnvelope envelope,
            FaQemTopology.Workspace topologyWorkspace,
            bool validateTopology,
            out FixedList128Bytes<int2> pairs,
            out FaQemCandidate candidate)
        {
            candidate = new FaQemCandidate { FollowerA = -1, FollowerB = -1, Cost = double.PositiveInfinity };
            pairs = default;
            if (thinShell.HasPairs && (thinShell.Side[stayRep] >= 0 || thinShell.Side[moveRep] >= 0))
                return false;
            if (!seamGroups.TryResolveCollapsePairs(
                    stayRep, moveRep, VertexPositionBuffer, DiscardedVertex, Triangles, DiscardedTriangle,
                    VertexContainingTriangles, out pairs))
                return false;

            var totalCost = 0d;
            for (var i = 0; i < pairs.Length; i++)
            {
                var q = pairs[i].x;
                var p = pairs[i].y;
                if (q == p || IsDiscardedVertex(q) || IsDiscardedVertex(p)) return false;
                if (thinShell.HasPairs && (thinShell.Side[q] >= 0 || thinShell.Side[p] >= 0)) return false;
                if (IsFaQemProtected(q, p, seamFlags, settings, in seamGroups)) return false;
                if (validateTopology && !FaQemTopology.LinkConditionLocal(new int2(q, p), Triangles, DiscardedTriangle, VertexContainingTriangles, topologyWorkspace))
                    return false;

                var stayWorld = VertexPositionBuffer[q];
                var stayNorm = ((double3)stayWorld - center) / scale;
                var moveNorm = ((double3)VertexPositionBuffer[p] - center) / scale;
                if (!FaQemMath.IsCollapsibleEdge(stayNorm, moveNorm)) return false;
                if (WillFaQemSeamUvFlip(q, p)) return false;
                if (WillFaQemSeamVertexNormalInvert(q, p, stayWorld)) return false;

                var pairQ = sourceQuadrics[q] + sourceQuadrics[p];
                var cost = EvaluateFaQemGeometryCost(pairQ, stayNorm, q, p, stayWorld, in displayed, preserveSurvivorAttributes: true);
                if (settings.AreaWeight > 0d && !Options.PreserveBorderEdges)
                    cost += settings.AreaWeight * ComputeFaQemAreaCost(new int2(q, p), stayNorm, center, scale);
                if (uvQuadrics.Length != 0)
                {
                    var uv = VertexTexCoord0Buffer[q].xy;
                    var uvCost = (uvQuadrics[q] + uvQuadrics[p]).ComputeError(stayNorm, (double2)uv);
                    if (!math.isfinite(uvCost) || uvCost < -1e-8d) return false;
                    cost += settings.ExperimentalUvWeight * math.max(0d, uvCost);
                }
                if (!IsSkinningCollapseValid(q, p, stayWorld, out var skinPenalty, (float)scale, preserveVertexAAttributes: true)) return false;
                if (Options.SkinningProtection.Enabled)
                    cost += Options.SkinningProtection.Strength * skinPenalty * skinPenalty;
                if (!math.isfinite(cost)) return false;

                var pairCand = new FaQemCandidate
                {
                    A = q, B = p, Position = stayWorld,
                    FollowerA = -1, FollowerB = -1, IsSeamGroup = true,
                    Cost = math.max(0d, cost),
                };
                if (!IsFaQemPlacementValid(pairCand, settings, in displayed, center, scale, envelope, seamFlags, localMaxDeviation)) return false;
                if (!Options.AllowUnsafeGeometry && WillFaQemUnpairedThinShellCross(q, p, stayWorld, center, scale, envelope, in thinShell)) return false;
                totalCost += pairCand.Cost;
            }

            if (!math.isfinite(totalCost)) return false;
            var repStay = pairs[0].x;
            var repMove = pairs[0].y;
            candidate = new FaQemCandidate
            {
                A = repStay,
                B = repMove,
                RevisionA = revisions[repStay],
                RevisionB = revisions[repMove],
                Position = VertexPositionBuffer[repStay],
                FollowerA = -1,
                FollowerB = -1,
                IsSeamGroup = true,
                Cost = totalCost,
            };
            return true;
        }

        readonly bool WillFaQemSeamUvFlip(int stayVertex, int moveVertex)
        {
            if (VertexTexCoord0Buffer.Length != VertexPositionBuffer.Length) return false;
            var uvStay = VertexTexCoord0Buffer[stayVertex].xy;
            var uvMove = VertexTexCoord0Buffer[moveVertex].xy;
            if (!math.all(math.isfinite(uvStay)) || !math.all(math.isfinite(uvMove))) return true;
            if (math.any(math.floor(uvStay) != math.floor(uvMove))) return true;
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(moveVertex))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                if (math.any(t == stayVertex)) continue;
                var u0 = VertexTexCoord0Buffer[t.x].xy;
                var u1 = VertexTexCoord0Buffer[t.y].xy;
                var u2 = VertexTexCoord0Buffer[t.z].xy;
                var before = UvSignedArea(u0, u1, u2);
                var after = UvSignedArea(
                    t.x == moveVertex ? uvStay : u0,
                    t.y == moveVertex ? uvStay : u1,
                    t.z == moveVertex ? uvStay : u2);
                if (!math.isfinite(after) || before * after < 0d ||
                    math.abs(after) < math.abs(before) * 0.05d) return true;
                if (math.abs(before) < 1e-14d && math.abs(after) > 1e-14d) return true;
            }
            return false;
        }

        static bool IsCornerVertexNormalInverted(float3 oldFaceN, float3 newFaceN, float3 oldVertexNormal, float3 newVertexNormal)
        {
            var oldLenSq = math.lengthsq(oldVertexNormal);
            var newLenSq = math.lengthsq(newVertexNormal);
            if (!math.isfinite(oldLenSq) || !math.isfinite(newLenSq) || oldLenSq <= 1e-12f || newLenSq <= 1e-12f)
                return false;
            var oldVn = oldVertexNormal * math.rsqrt(oldLenSq);
            var newVn = newVertexNormal * math.rsqrt(newLenSq);
            var oldDot = math.dot(oldFaceN, oldVn);
            var newDot = math.dot(newFaceN, newVn);
            return (oldDot > 0f && newDot < 0f) || (oldDot > 0.1f && newDot < 0.05f);
        }

        readonly bool WillFaQemSeamVertexNormalInvert(int stayVertex, int moveVertex, float3 stayWorld)
        {
            if (VertexNormalBuffer.Length != VertexPositionBuffer.Length) return false;
            var rawVnStay = VertexNormalBuffer[stayVertex].xyz;
            var rawVnMove = VertexNormalBuffer[moveVertex].xyz;
            var oldPos = (double3)VertexPositionBuffer[moveVertex];
            var newPos = (double3)stayWorld;
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(moveVertex))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                if (math.any(t == stayVertex)) continue;
                var i1 = t.x == moveVertex ? t.y : t.y == moveVertex ? t.z : t.x;
                var i2 = t.x == moveVertex ? t.z : t.y == moveVertex ? t.x : t.y;
                var p1 = (double3)VertexPositionBuffer[i1];
                var p2 = (double3)VertexPositionBuffer[i2];
                var oldCross = math.cross(p1 - oldPos, p2 - oldPos);
                var oldLenSq = math.lengthsq(oldCross);
                if (!math.isfinite(oldLenSq) || oldLenSq <= 1e-24d) continue;
                var oldFaceN = (float3)(oldCross * math.rsqrt(oldLenSq));

                var newCross = math.cross(p1 - newPos, p2 - newPos);
                var newLenSq = math.lengthsq(newCross);
                if (!math.isfinite(newLenSq) || newLenSq <= 1e-24d) return true;
                var newFaceN = (float3)(newCross * math.rsqrt(newLenSq));

                if (IsCornerVertexNormalInverted(oldFaceN, newFaceN, rawVnMove, rawVnStay)) return true;
                var vn1 = VertexNormalBuffer[i1].xyz;
                if (IsCornerVertexNormalInverted(oldFaceN, newFaceN, vn1, vn1)) return true;
                var vn2 = VertexNormalBuffer[i2].xyz;
                if (IsCornerVertexNormalInverted(oldFaceN, newFaceN, vn2, vn2)) return true;
            }
            return false;
        }

        void EnqueueFaQemCandidate(NativeMinPriorityQueue<FaQemCandidate> queue, NativeArray<FaQemQuadric> sourceQuadrics, in FaQemDisplayedShape displayed, NativeArray<FaQemUvQuadric> uvQuadrics,
            NativeArray<int> revisions, NativeArray<byte> seamFlags, NativeArray<float> localMaxDeviation, in FaQemThinShellPairs thinShell, in FaQemSeamGroups seamGroups, int2 edge, double3 center, double scale, FaQemOptions settings,
            FaQemSurfaceEnvelope envelope)
        {
            if (edge.x == edge.y || IsDiscardedVertex(edge.x) || IsDiscardedVertex(edge.y) ||
                IsFaQemProtected(edge.x, edge.y, seamFlags, settings, in seamGroups)) return;

            if (seamGroups.HasGroups && (seamGroups.IsWeldedSeamVertex(edge.x) || seamGroups.IsWeldedSeamVertex(edge.y)))
            {
                // Never collapse an unlocked welded seam vertex against a thin-shell paired interior vertex;
                // doing so would either desynchronize the thin-shell pair or tear the welded seam.
                if (thinShell.HasPairs && (thinShell.Side[edge.x] >= 0 || thinShell.Side[edge.y] >= 0)) return;
                var bestSeam = new FaQemCandidate { FollowerA = -1, FollowerB = -1, Cost = double.PositiveInfinity };
                if (TryEvaluateSeamGroupDirection(
                        edge.x, edge.y, sourceQuadrics, in displayed, uvQuadrics, revisions, seamFlags, localMaxDeviation,
                        in thinShell, in seamGroups, center, scale, settings, envelope, default,
                        validateTopology: false, out _, out var dir1) && dir1.Cost < bestSeam.Cost)
                {
                    bestSeam = dir1;
                }
                if (TryEvaluateSeamGroupDirection(
                        edge.y, edge.x, sourceQuadrics, in displayed, uvQuadrics, revisions, seamFlags, localMaxDeviation,
                        in thinShell, in seamGroups, center, scale, settings, envelope, default,
                        validateTopology: false, out _, out var dir2) && dir2.Cost < bestSeam.Cost)
                {
                    bestSeam = dir2;
                }
                if (math.isfinite(bestSeam.Cost)) queue.Enqueue(bestSeam);
                return;
            }

            var isPaired = false;
            var pinToSurvivor = false;
            var followerA = -1;
            var followerB = -1;
            var followerOffsetA = float3.zero;
            var followerOffsetB = float3.zero;
            FaQemQuadric followerQ = default;
            if (thinShell.HasPairs)
            {
                var sideA = thinShell.Side[edge.x];
                var sideB = thinShell.Side[edge.y];
                if (sideA == FaQemThinShellPairs.SideFollower && sideB == FaQemThinShellPairs.SideFollower) return;
                if (sideA != sideB)
                {
                    // Never collapse directly between a Master vertex and a Follower vertex.
                    if (sideA >= 0 && sideB >= 0) return;
                    // On a boundary between a paired thin-shell vertex and an unpaired vertex,
                    // merge the unpaired vertex into the paired vertex without moving the paired
                    // vertex; WillFaQemUnpairedThinShellCross bounds inward drift to 0.48x wall
                    // thickness and checks paired-corner separation so curved pleats cannot cross.
                    if (sideB >= 0) edge = new int2(edge.y, edge.x);
                    pinToSurvivor = true;
                }
                else if (sideA == FaQemThinShellPairs.SideMaster)
                {
                    followerA = thinShell.Twin[edge.x];
                    followerB = thinShell.Twin[edge.y];
                    if (followerA < 0 || followerB < 0 || followerA == followerB ||
                        IsDiscardedVertex(followerA) || IsDiscardedVertex(followerB) ||
                        FaQemTopology.CountIncidentFacesLocal(new int2(followerA, followerB), Triangles, DiscardedTriangle, VertexContainingTriangles) <= 0 ||
                        IsFaQemProtected(followerA, followerB, seamFlags, settings, in seamGroups)) return;
                    followerOffsetA = thinShell.Offset[edge.x];
                    followerOffsetB = thinShell.Offset[edge.y];
                    followerQ = sourceQuadrics[followerA] + sourceQuadrics[followerB];
                    isPaired = true;
                }
            }

            // Topology is validated when a current candidate is popped.
            var q = sourceQuadrics[edge.x] + sourceQuadrics[edge.y];
            var a = ((double3)VertexPositionBuffer[edge.x] - center) / scale;
            var b = ((double3)VertexPositionBuffer[edge.y] - center) / scale;
            if (!FaQemMath.IsCollapsibleEdge(a, b)) return;
            var optimal = pinToSurvivor ? a : q.TrySolve(out var solved) ? solved : FaQemMath.SelectFiniteMinimum(q, a, b);
            var best = new FaQemCandidate { FollowerA = -1, FollowerB = -1, Cost = double.PositiveInfinity };
            var hasLocalDeviation = localMaxDeviation.Length != 0 &&
                (HasLocalDeviationInStar(edge.x, localMaxDeviation) || HasLocalDeviationInStar(edge.y, localMaxDeviation) ||
                 (isPaired && (HasLocalDeviationInStar(followerA, localMaxDeviation) || HasLocalDeviationInStar(followerB, localMaxDeviation))));
            var hasUnpairedThinTol = !isPaired && !Options.AllowUnsafeGeometry && thinShell.HasPairs && thinShell.UnpairedThickness.IsCreated &&
                (math.isfinite(thinShell.UnpairedThickness[edge.x]) || math.isfinite(thinShell.UnpairedThickness[edge.y]));
            var hasEnvelopeCheck = !Options.AllowUnsafeGeometry &&
                (settings.MaxSurfaceDeviation > 0f ||
                 hasLocalDeviation ||
                 hasUnpairedThinTol ||
                 ((seamFlags[edge.x] | seamFlags[edge.y]) & FaQemCutOverlapVertex) != 0 ||
                 (isPaired && ((seamFlags[followerA] | seamFlags[followerB]) & FaQemCutOverlapVertex) != 0));
            var attemptCount = pinToSurvivor ? 1 : (hasEnvelopeCheck || isPaired || displayed.HasAnyExtraShape ? 4 : 1);
            // Keep the paper's optimal placement when valid. If the optional
            // envelope rejects it, try endpoints and midpoint before giving up.
            // When an active displayed shape is present, evaluate all four placements
            // so the displayed curvature can guide endpoint/midpoint preference.
            for (var attempt = 0; attempt < attemptCount; attempt++)
            {
                var position = attempt == 0 ? optimal : attempt == 1 ? a : attempt == 2 ? b : (a + b) * 0.5d;
                var world = pinToSurvivor ? VertexPositionBuffer[edge.x] : (float3)(position * scale + center);
                var cost = EvaluateFaQemGeometryCost(q, position, edge.x, edge.y, world, in displayed);
                if (settings.AreaWeight > 0d && !Options.PreserveBorderEdges)
                    cost += settings.AreaWeight * ComputeFaQemAreaCost(edge, position, center, scale);
                if (uvQuadrics.Length != 0)
                {
                    var uv = PredictFaQemMergedUv(edge.x, edge.y, world);
                    var uvCost = (uvQuadrics[edge.x] + uvQuadrics[edge.y]).ComputeError(position, (double2)uv);
                    if (!math.isfinite(uvCost) || uvCost < -1e-8d) continue;
                    cost += settings.ExperimentalUvWeight * math.max(0d, uvCost);
                }
                if (!IsSkinningCollapseValid(edge.x, edge.y, world, out var skinningPenalty, (float)scale)) continue;
                if (Options.SkinningProtection.Enabled)
                    cost += Options.SkinningProtection.Strength * skinningPenalty * skinningPenalty;
                if (!math.isfinite(cost) || !math.all(math.isfinite(world))) continue;
                var masterCost = math.max(0d, cost);
                var candidate = new FaQemCandidate
                {
                    A = edge.x, B = edge.y, RevisionA = revisions[edge.x], RevisionB = revisions[edge.y],
                    Position = world, FollowerA = -1, FollowerB = -1, Cost = masterCost,
                };
                if ((hasEnvelopeCheck || displayed.HasAnyExtraShape) && !IsFaQemPlacementValid(candidate, settings, in displayed, center, scale, envelope, seamFlags, localMaxDeviation)) continue;
                if (hasUnpairedThinTol && WillFaQemUnpairedThinShellCross(edge.x, edge.y, world, center, scale, envelope, in thinShell)) continue;
                if (isPaired)
                {
                    var edgeT = ComputeLerpFactor(edge.x, edge.y, world);
                    var followerWorld = world + math.lerp(followerOffsetA, followerOffsetB, edgeT);
                    if (!TryEvaluateFaQemFollowerPlacement(followerA, followerB, followerWorld, followerQ, in displayed, uvQuadrics,
                        seamFlags, localMaxDeviation, center, scale, settings, envelope, out var followerCost)) continue;
                    if (!Options.AllowUnsafeGeometry &&
                        WillFaQemThinShellWallsCross(edge.x, edge.y, world, followerA, followerB, followerWorld, in thinShell)) continue;
                    candidate.FollowerA = followerA;
                    candidate.FollowerB = followerB;
                    candidate.FollowerRevisionA = revisions[followerA];
                    candidate.FollowerRevisionB = revisions[followerB];
                    candidate.FollowerPosition = followerWorld;
                    candidate.Cost = 0.5d * (masterCost + followerCost);
                }
                if (candidate.Cost < best.Cost) best = candidate;
                if (attempt == 0 && !displayed.HasAnyExtraShape) break;
            }
            if (!pinToSurvivor && settings.ExperimentalJointUv && uvQuadrics.Length != 0 &&
                !PreservedVertexPredicator.IsPreserved(edge.x) && !PreservedVertexPredicator.IsPreserved(edge.y))
            {
                var uvQuadric = uvQuadrics[edge.x] + uvQuadrics[edge.y];
                var combined = uvQuadric.WithGeometry(q, settings.ExperimentalUvWeight);
                if (combined.TrySolveOptimal(out var jointPosition, out var jointUv) &&
                    math.lengthsq(jointPosition - (a + b) * .5d) <= 4d * math.lengthsq(b - a) &&
                    IsFaQemJointUvValid(edge, (float2)jointUv))
                {
                    var world = (float3)(jointPosition * scale + center);
                    // Score the rounded values that will actually be written.
                    jointPosition = ((double3)world - center) / scale;
                    jointUv = (double2)(float2)jointUv;
                    var uvCost = uvQuadric.ComputeError(jointPosition, jointUv);
                    var cost = EvaluateFaQemGeometryCost(q, jointPosition, edge.x, edge.y, world, in displayed) +
                        settings.ExperimentalUvWeight * math.max(0d, uvCost);
                    if (settings.AreaWeight > 0d && !Options.PreserveBorderEdges)
                        cost += settings.AreaWeight * ComputeFaQemAreaCost(edge, jointPosition, center, scale);
                    if (math.isfinite(uvCost) && uvCost >= -1e-8d &&
                        IsSkinningCollapseValid(edge.x, edge.y, world, out var penalty, (float)scale))
                    {
                        if (Options.SkinningProtection.Enabled) cost += Options.SkinningProtection.Strength * penalty * penalty;
                        var masterCost = math.max(0d, cost);
                        var candidate = new FaQemCandidate
                        {
                            A = edge.x, B = edge.y,
                            RevisionA = revisions[edge.x], RevisionB = revisions[edge.y], Position = world,
                            Uv = (float2)jointUv, SolvedUv = true,
                            FollowerA = -1, FollowerB = -1, Cost = masterCost,
                        };
                        var valid = math.isfinite(cost) &&
                            IsFaQemPlacementValid(candidate, settings, in displayed, center, scale, envelope, seamFlags, localMaxDeviation) &&
                            (!hasUnpairedThinTol || !WillFaQemUnpairedThinShellCross(edge.x, edge.y, world, center, scale, envelope, in thinShell));
                        if (valid && isPaired)
                        {
                            var edgeT = ComputeLerpFactor(edge.x, edge.y, world);
                            var followerWorld = world + math.lerp(followerOffsetA, followerOffsetB, edgeT);
                            valid = TryEvaluateFaQemFollowerPlacement(followerA, followerB, followerWorld, followerQ, in displayed, uvQuadrics,
                                seamFlags, localMaxDeviation, center, scale, settings, envelope, out var followerCost) &&
                                (Options.AllowUnsafeGeometry ||
                                 !WillFaQemThinShellWallsCross(edge.x, edge.y, world, followerA, followerB, followerWorld, in thinShell));
                            if (valid)
                            {
                                candidate.FollowerA = followerA;
                                candidate.FollowerB = followerB;
                                candidate.FollowerRevisionA = revisions[followerA];
                                candidate.FollowerRevisionB = revisions[followerB];
                                candidate.FollowerPosition = followerWorld;
                                candidate.Cost = 0.5d * (masterCost + followerCost);
                            }
                        }
                        if (valid && candidate.Cost < best.Cost) best = candidate;
                    }
                }
            }
            if (math.isfinite(best.Cost)) queue.Enqueue(best);
        }

        readonly double ComputeFaQemAreaCost(int2 candidate, double3 position, double3 center, double scale)
        {
            return ComputeFaQemStarAreaCost(candidate, candidate.x, -1, position, center, scale) +
                   ComputeFaQemStarAreaCost(candidate, candidate.y, candidate.x, position, center, scale);
        }

        readonly double ComputeFaQemStarAreaCost(int2 candidate, int vertex, int skipVertex,
            double3 position, double3 center, double scale)
        {
            var result = 0d;
            // Visit each incident face once. An open boundary edge belongs to
            // only one face, so it needs no additional edge deduplication set.
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                if (skipVertex >= 0 && math.any(t == skipVertex)) continue;
                for (var j = 0; j < 3; j++)
                {
                    var edge = FaQemTopology.CanonicalEdge(t[j], t[(j + 1) % 3]);
                    if (edge.x != candidate.x && edge.x != candidate.y && edge.y != candidate.x && edge.y != candidate.y) continue;
                    if (FaQemTopology.CountIncidentFacesLocal(edge, Triangles, DiscardedTriangle, VertexContainingTriangles) != 1) continue;
                    var a = ((double3)VertexPositionBuffer[edge.x] - center) / scale;
                    var b = ((double3)VertexPositionBuffer[edge.y] - center) / scale;
                    result += FaQemMath.AreaEdgeCost(a, b, position);
                }
            }
            return result;
        }

        void InitializeFaQemJointTransitions(NativeArray<byte> flags)
        {
            var preserveTransitions = Options.SkinningProtection.PreserveJointTransitions;
            var autoPairCount = Options.SkinningProtection.AutomaticJointBonePairs.Length;
            if ((!preserveTransitions && autoPairCount == 0) ||
                Options.AllowUnsafeGeometry || VertexBlendIndicesBuffer.Length == 0) return;
            var dimension = VertexBlendIndicesBuffer.Length / VertexPositionBuffer.Length;
            if (dimension == 0 || VertexBlendWeightBuffer.Length != VertexBlendIndicesBuffer.Length) return;

            var selectedCount = Options.SkinningProtection.JointProtectionBoneIndices.Length;
            using var selectedBones = new NativeHashSet<int>(math.max(1, selectedCount), Allocator.Temp);
            for (var i = 0; i < selectedCount; i++)
                selectedBones.Add(Options.SkinningProtection.JointProtectionBoneIndices[i]);

            using var autoPairs = new NativeHashSet<int2>(math.max(1, autoPairCount), Allocator.Temp);
            for (var i = 0; i < autoPairCount; i++)
            {
                var p = Options.SkinningProtection.AutomaticJointBonePairs[i];
                autoPairs.Add(new int2(math.min(p.x, p.y), math.max(p.x, p.y)));
            }

            using var dominant = new NativeArray<int>(flags.Length, Allocator.Temp);
            for (var vertex = 0; vertex < flags.Length; vertex++)
            {
                dominant.ElementAt(vertex) = SkinningCollapseMetrics.DominantBone(
                    VertexBlendIndicesBuffer.AsSpan().Slice(vertex * dimension, dimension),
                    VertexBlendWeightBuffer.AsSpan().Slice(vertex * dimension, dimension));
            }
            for (var ti = 0; ti < Triangles.Length; ti++)
            {
                if (IsDiscardedTriangle(ti)) continue;
                var triangle = Triangles[ti];
                for (var edge = 0; edge < 3; edge++)
                {
                    var a = triangle[edge];
                    var b = triangle[(edge + 1) % 3];
                    var domA = dominant[a];
                    var domB = dominant[b];
                    if (domA < 0 || domB < 0 || domA == domB) continue;
                    var preserve = preserveTransitions &&
                        (selectedCount == 0 || selectedBones.Contains(domA) || selectedBones.Contains(domB));
                    if (!preserve && autoPairCount > 0)
                        preserve = autoPairs.Contains(new int2(math.min(domA, domB), math.max(domA, domB)));
                    if (!preserve) continue;
                    flags.ElementAt(a) |= FaQemJointTransitionVertex;
                    flags.ElementAt(b) |= FaQemJointTransitionVertex;
                }
            }
            // Freeze only one source support ring: do not grow this region as collapses
            // proceed, or the whole rigid segment would eventually become protected.
            using var transitionFlags = new NativeArray<byte>(flags, Allocator.Temp);
            for (var ti = 0; ti < Triangles.Length; ti++)
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                if (((transitionFlags[t.x] | transitionFlags[t.y] | transitionFlags[t.z]) & FaQemJointTransitionVertex) == 0) continue;
                flags.ElementAt(t.x) |= FaQemJointTransitionVertex;
                flags.ElementAt(t.y) |= FaQemJointTransitionVertex;
                flags.ElementAt(t.z) |= FaQemJointTransitionVertex;
            }
        }

        readonly bool WouldDiscardExplicitlyProtectedVertex(int a, int b)
        {
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(a))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                if (!math.any(t == b)) continue;
                var third = t.x != a && t.x != b ? t.x : t.y != a && t.y != b ? t.y : t.z;
                if (!IsExplicitlyProtected(third)) continue;
                var hasSurvivingTriangle = false;
                foreach (var pti in VertexContainingTriangles.GetValuesForKey(third))
                {
                    if (IsDiscardedTriangle(pti)) continue;
                    var pt = Triangles[pti];
                    if (!(math.any(pt == a) && math.any(pt == b)))
                    {
                        hasSurvivingTriangle = true;
                        break;
                    }
                }
                if (!hasSurvivingTriangle) return true;
            }
            return false;
        }

        readonly bool IsFaQemProtected(int a, int b, NativeArray<byte> seamFlags, FaQemOptions settings, in FaQemSeamGroups seamGroups)
        {
            if (ProtectedVertices.Length != 0)
            {
                if (IsExplicitlyProtected(a) || IsExplicitlyProtected(b) || WouldDiscardExplicitlyProtectedVertex(a, b))
                    return true;
            }
            if (((seamFlags[a] | seamFlags[b]) & FaQemVisibilityBoundaryVertex) != 0) return true;
            if (Options.AllowUnsafeGeometry) return false;
            // Contact faces use a tighter local envelope, allowing safe in-surface reduction.
            if (((seamFlags[a] | seamFlags[b]) & (FaQemDeformableDegenerateVertex | FaQemJointTransitionVertex)) != 0) return true;
            if (IsFaQemPreservedBoundary(a, in seamGroups) || IsFaQemPreservedBoundary(b, in seamGroups)) return true;
            if (VertexContainingSubMeshIndices.Length == VertexPositionBuffer.Length && VertexContainingSubMeshIndices[a] != VertexContainingSubMeshIndices[b]) return true;
            if (seamGroups.HasSubMeshMismatch(a, b, DiscardedTriangle, VertexContainingTriangles)) return true;
            return settings.PreserveAttributeSeams && (IsFaQemSeamVertex(a, seamFlags) || IsFaQemSeamVertex(b, seamFlags));
        }

        readonly bool IsFaQemPreservedBoundary(int vertex, in FaQemSeamGroups seamGroups)
        {
            if (!Options.PreserveBorderEdges)
            {
                if (VertexBlendIndicesBuffer.Length == 0 || PreserveBorderEdgesBoneIndices.Length == 0) return false;
                var boneCount = VertexBlendIndicesBuffer.Length / VertexPositionBuffer.Length;
                var hasWeights = VertexBlendWeightBuffer.Length == VertexBlendIndicesBuffer.Length;
                var hasPreservedBone = false;
                for (var i = 0; i < boneCount; i++)
                {
                    var offset = vertex * boneCount + i;
                    if (hasWeights && !(VertexBlendWeightBuffer[offset] > 0f)) continue;
                    var bone = (int)VertexBlendIndicesBuffer[offset];
                    if ((uint)bone < (uint)PreserveBorderEdgesBoneIndices.Length && PreserveBorderEdgesBoneIndices.IsSet(bone))
                    {
                        hasPreservedBone = true;
                        break;
                    }
                }
                if (!hasPreservedBone) return false;
            }

            foreach (var ti in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                for (var j = 0; j < 3; j++)
                {
                    if (t[j] != vertex) continue;
                    var edge = FaQemTopology.CanonicalEdge(vertex, t[(j + 1) % 3]);
                    if (FaQemTopology.CountIncidentFacesLocal(edge, Triangles, DiscardedTriangle, VertexContainingTriangles) == 1 &&
                        !seamGroups.IsSeamEdge(edge.x, edge.y, VertexPositionBuffer, Triangles, DiscardedTriangle, VertexContainingTriangles))
                        return true;
                    edge = FaQemTopology.CanonicalEdge(vertex, t[(j + 2) % 3]);
                    if (FaQemTopology.CountIncidentFacesLocal(edge, Triangles, DiscardedTriangle, VertexContainingTriangles) == 1 &&
                        !seamGroups.IsSeamEdge(edge.x, edge.y, VertexPositionBuffer, Triangles, DiscardedTriangle, VertexContainingTriangles))
                        return true;
                    break;
                }
            }
            return false;
        }

        readonly bool IsFaQemSeamVertex(int vertex, NativeArray<byte> seamFlags)
        {
            return seamFlags.Length == VertexPositionBuffer.Length && (seamFlags[vertex] & 1) != 0;
        }

        void InitializeFaQemSeamFlags(NativeArray<byte> flags, bool enabled, double3 center, double scale)
        {
            if (!enabled) return;
            var tolerance = math.max(1e-7d, scale * 1e-6d);
            using var buckets = new NativeParallelMultiHashMap<int3, int>(math.max(1, VertexPositionBuffer.Length), Allocator.Temp);
            for (var vertex = 0; vertex < VertexPositionBuffer.Length; vertex++)
            {
                if (IsDiscardedVertex(vertex)) continue;
                buckets.Add((int3)math.floor(((double3)VertexPositionBuffer[vertex] - center) / tolerance), vertex);
            }
            for (var vertex = 0; vertex < VertexPositionBuffer.Length; vertex++)
            {
                if (IsDiscardedVertex(vertex)) continue;
                var p = (double3)VertexPositionBuffer[vertex];
                var key = (int3)math.floor((p - center) / tolerance);
                for (var dx = -1; dx <= 1; dx++) for (var dy = -1; dy <= 1; dy++) for (var dz = -1; dz <= 1; dz++)
                    foreach (var other in buckets.GetValuesForKey(key + new int3(dx, dy, dz)))
                    {
                        if (other <= vertex || IsDiscardedVertex(other) || math.lengthsq((double3)VertexPositionBuffer[other] - p) > tolerance * tolerance) continue;
                        // Separate indices can stitch disconnected face fans even
                        // when every appearance attribute matches. FA-QEM does
                        // not collapse those fans together, so moving either
                        // copy independently opens a crack. Keep both fixed.
                        flags.ElementAt(vertex) |= 1;
                        flags.ElementAt(other) |= 1;
                    }
            }
        }

        readonly FaQemSurfaceEnvelope ResolveFaQemLocalEnvelope(
            FaQemSurfaceEnvelope envelope,
            NativeArray<byte> seamFlags,
            NativeArray<float> localMaxDeviation,
            int a,
            int b)
        {
            var tol = ((seamFlags[a] | seamFlags[b]) & FaQemCutOverlapVertex) != 0
                ? FaQemCutOverlapTolerance
                : double.PositiveInfinity;
            if (localMaxDeviation.Length != 0)
            {
                var local = math.min((double)localMaxDeviation[a], (double)localMaxDeviation[b]);
                if (local < tol) tol = local;
            }
            return double.IsPositiveInfinity(tol) ? envelope : envelope.WithTolerance(tol);
        }

        readonly bool IsFaQemPlacementValid(FaQemCandidate candidate, FaQemOptions settings, in FaQemDisplayedShape displayed, double3 center, double scale,
            FaQemSurfaceEnvelope envelope, NativeArray<byte> seamFlags, NativeArray<float> localMaxDeviation)
        {
            if (!math.all(math.isfinite(candidate.Position))) return false;
            if (Options.AllowUnsafeGeometry) return true;
            var localEnvelope = ResolveFaQemLocalEnvelope(envelope, seamFlags, localMaxDeviation, candidate.A, candidate.B);
            if (!localEnvelope.Contains(((double3)candidate.Position - center) / scale)) return false;
            var merge = new VertexMerge { VertexAIndex = candidate.A, VertexBIndex = candidate.B, Position = candidate.Position };
            if (WillFaQemFlip(merge, candidate.A, candidate.B, settings.MinNormalDot, center, scale, envelope, seamFlags, localMaxDeviation) ||
                WillFaQemFlip(merge, candidate.B, candidate.A, settings.MinNormalDot, center, scale, envelope, seamFlags, localMaxDeviation))
            {
                return false;
            }
            if (displayed.HasPoses && WillFaQemPoseFlip(candidate.A, candidate.B, candidate.Position, in displayed, preserveSurvivorAttributes: candidate.IsSeamGroup))
            {
                return false;
            }
            return true;
        }

        readonly bool WillFaQemPoseFlip(int vertexA, int vertexB, float3 mergedWorld, in FaQemDisplayedShape displayed, bool preserveSurvivorAttributes = false)
        {
            var boneDim = VertexBlendIndicesBuffer.Length / VertexPositionBuffer.Length;
            var allIndices = VertexBlendIndicesBuffer.AsSpan();
            var allWeights = VertexBlendWeightBuffer.AsSpan();
            var indicesA = allIndices.Slice(vertexA * boneDim, boneDim);
            var indicesB = allIndices.Slice(vertexB * boneDim, boneDim);
            var weightsA = allWeights.Slice(vertexA * boneDim, boneDim);
            var weightsB = allWeights.Slice(vertexB * boneDim, boneDim);
            Span<uint> mergedIndices = stackalloc uint[boneDim];
            Span<float> mergedWeights = stackalloc float[boneDim];
            if (preserveSurvivorAttributes)
            {
                indicesA.CopyTo(mergedIndices);
                weightsA.CopyTo(mergedWeights);
            }
            else
            {
                var lerpFactor = ComputeLerpFactor(vertexA, vertexB, mergedWorld);
                if (!SkinningCollapseMetrics.TrySimulateMerged(indicesA, weightsA, indicesB, weightsB, lerpFactor, mergedIndices, mergedWeights, out _))
                    return true;
            }

            var mergedDelta = displayed.Active
                ? (preserveSurvivorAttributes ? displayed.ActiveDeltas[vertexA] : PredictMergedActiveDelta(vertexA, vertexB, mergedWorld, displayed.ActiveDeltas))
                : float3.zero;
            var shapedMerged = mergedWorld + mergedDelta;
            var shapedA = displayed.Active ? VertexPositionBuffer[vertexA] + displayed.ActiveDeltas[vertexA] : VertexPositionBuffer[vertexA];
            var shapedB = displayed.Active ? VertexPositionBuffer[vertexB] + displayed.ActiveDeltas[vertexB] : VertexPositionBuffer[vertexB];

            for (var p = 0; p < displayed.PoseCount; p++)
            {
                var invPoseScale = 1d / math.max(1e-15d, displayed.PoseScales[p]);
                var newPosed = SkinPointForPose(shapedMerged, mergedIndices, mergedWeights, p, displayed.PoseBoneCount);
                if (!math.all(math.isfinite(newPosed))) return true;
                var newNorm = (double3)newPosed * invPoseScale;

                var oldPosedA = SkinPointForPose(shapedA, indicesA, weightsA, p, displayed.PoseBoneCount);
                var oldNormA = (double3)oldPosedA * invPoseScale;
                if (math.lengthsq(newNorm - oldNormA) > 1e-16d &&
                    WillFaQemStarPoseFlip(vertexA, vertexB, oldNormA, newNorm, invPoseScale, p, boneDim, allIndices, allWeights, in displayed))
                {
                    return true;
                }

                var oldPosedB = SkinPointForPose(shapedB, indicesB, weightsB, p, displayed.PoseBoneCount);
                var oldNormB = (double3)oldPosedB * invPoseScale;
                if (math.lengthsq(newNorm - oldNormB) > 1e-16d &&
                    WillFaQemStarPoseFlip(vertexB, vertexA, oldNormB, newNorm, invPoseScale, p, boneDim, allIndices, allWeights, in displayed))
                {
                    return true;
                }
            }
            return false;
        }

        readonly bool HasLocalDeviationInStar(int vertex, NativeArray<float> localMaxDeviation)
        {
            if (localMaxDeviation.Length == 0) return false;
            if (math.isfinite(localMaxDeviation[vertex])) return true;
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                if (math.isfinite(localMaxDeviation[t.x]) ||
                    math.isfinite(localMaxDeviation[t.y]) ||
                    math.isfinite(localMaxDeviation[t.z]))
                {
                    return true;
                }
            }
            return false;
        }

        readonly bool WillFaQemStarPoseFlip(
            int vertex,
            int opponent,
            double3 oldNormV,
            double3 newNormV,
            double invPoseScale,
            int poseIndex,
            int boneDim,
            ReadOnlySpan<uint> allIndices,
            ReadOnlySpan<float> allWeights,
            in FaQemDisplayedShape displayed)
        {
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                if (math.any(t == opponent)) continue;
                var i1 = t.x == vertex ? t.y : t.y == vertex ? t.z : t.x;
                var i2 = t.x == vertex ? t.z : t.y == vertex ? t.x : t.y;

                var s1 = displayed.Active ? VertexPositionBuffer[i1] + displayed.ActiveDeltas[i1] : VertexPositionBuffer[i1];
                var s2 = displayed.Active ? VertexPositionBuffer[i2] + displayed.ActiveDeltas[i2] : VertexPositionBuffer[i2];
                var p1 = (double3)SkinPointForPose(s1, allIndices.Slice(i1 * boneDim, boneDim), allWeights.Slice(i1 * boneDim, boneDim), poseIndex, displayed.PoseBoneCount) * invPoseScale;
                var p2 = (double3)SkinPointForPose(s2, allIndices.Slice(i2 * boneDim, boneDim), allWeights.Slice(i2 * boneDim, boneDim), poseIndex, displayed.PoseBoneCount) * invPoseScale;

                var oldCross = math.cross(p1 - oldNormV, p2 - oldNormV);
                var oldLenSq = math.lengthsq(oldCross);
                if (!math.isfinite(oldLenSq) || oldLenSq <= 1e-24d) continue;

                var newCross = math.cross(p1 - newNormV, p2 - newNormV);
                var newLenSq = math.lengthsq(newCross);
                if (!math.all(math.isfinite(newCross)) || newLenSq <= 1e-24d) return true;
                if (math.dot(oldCross, newCross) <= 0d) return true;
            }
            return false;
        }

        readonly bool WillFaQemFlip(VertexMerge merge, int vertex, int opponent, float minNormalDot, double3 center, double scale,
            FaQemSurfaceEnvelope envelope, NativeArray<byte> seamFlags, NativeArray<float> localMaxDeviation)
        {
            // When the vertex itself does not move and the opponent does not tighten
            // the local cut-overlap or layer-proximity envelope, its surviving star is geometrically unchanged.
            if (math.all(merge.Position == VertexPositionBuffer[vertex]) &&
                (seamFlags[opponent] & FaQemCutOverlapVertex) == 0 &&
                (localMaxDeviation.Length == 0 || localMaxDeviation[opponent] >= localMaxDeviation[vertex]))
            {
                return false;
            }
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                if (math.any(t == opponent)) continue;
                var i1 = t.x == vertex ? t.y : t.y == vertex ? t.z : t.x;
                var i2 = t.x == vertex ? t.z : t.y == vertex ? t.x : t.y;
                var origin = ((double3)VertexPositionBuffer[vertex] - center) / scale;
                var p1 = ((double3)VertexPositionBuffer[i1] - center) / scale;
                var p2 = ((double3)VertexPositionBuffer[i2] - center) / scale;
                var merged = ((double3)merge.Position - center) / scale;
                var oldCross = math.cross(p1 - origin, p2 - origin);
                var newCross = math.cross(p1 - merged, p2 - merged);
                if (!math.all(math.isfinite(newCross)) || math.lengthsq(newCross) <= 1e-24d) return true;
                var newNormal = math.normalizesafe(newCross);
                if (math.dot(math.normalizesafe(oldCross), newNormal) < minNormalDot) return true;
                // Checking only the replacement vertex misses new triangles
                // that cut across a curved source surface. Use same-hemisphere
                // checks so opposite walls of a thin shell cannot mask drift.
                var cutTol = ((seamFlags[vertex] | seamFlags[opponent] | seamFlags[i1] | seamFlags[i2]) & FaQemCutOverlapVertex) != 0
                    ? FaQemCutOverlapTolerance
                    : double.PositiveInfinity;
                if (localMaxDeviation.Length == 0)
                {
                    var faceEnvelope = double.IsPositiveInfinity(cutTol) ? envelope : envelope.WithTolerance(cutTol);
                    if (!faceEnvelope.ContainsFacing((merged + p1) * 0.5d, newNormal) ||
                        !faceEnvelope.ContainsFacing((merged + p2) * 0.5d, newNormal) ||
                        !faceEnvelope.ContainsFacing((p1 + p2) * 0.5d, newNormal) ||
                        !faceEnvelope.ContainsFacing((merged + p1 + p2) / 3d, newNormal)) return true;
                }
                else
                {
                    // Apply per-sample local deviation tolerances so a single constrained vertex on the
                    // fringe of a proximity zone tightly guards both edges touching it without over-locking
                    // the opposite unconstrained edge of the triangle.
                    var tolM = math.min((double)localMaxDeviation[vertex], (double)localMaxDeviation[opponent]);
                    var tol1 = (double)localMaxDeviation[i1];
                    var tol2 = (double)localMaxDeviation[i2];
                    var tolMP1 = math.min(cutTol, math.min(tolM, tol1));
                    var tolMP2 = math.min(cutTol, math.min(tolM, tol2));
                    var tolP12 = math.min(cutTol, math.min(tol1, tol2));
                    var tolCen = math.min(cutTol, math.min(tolM, math.min(tol1, tol2)));
                    if (!(double.IsPositiveInfinity(tolMP1) ? envelope : envelope.WithTolerance(tolMP1)).ContainsFacing((merged + p1) * 0.5d, newNormal) ||
                        !(double.IsPositiveInfinity(tolMP2) ? envelope : envelope.WithTolerance(tolMP2)).ContainsFacing((merged + p2) * 0.5d, newNormal) ||
                        !(double.IsPositiveInfinity(tolP12) ? envelope : envelope.WithTolerance(tolP12)).ContainsFacing((p1 + p2) * 0.5d, newNormal) ||
                        !(double.IsPositiveInfinity(tolCen) ? envelope : envelope.WithTolerance(tolCen)).ContainsFacing((merged + p1 + p2) / 3d, newNormal))
                        return true;
                }
            }
            return false;
        }

        readonly bool WillFaQemThinShellWallsCross(
            int masterA,
            int masterB,
            float3 masterWorld,
            int followerA,
            int followerB,
            float3 followerWorld,
            in FaQemThinShellPairs thinShell)
        {
            if (!thinShell.HasPairs) return false;
            var offA = (double3)thinShell.Offset[masterA];
            var offB = (double3)thinShell.Offset[masterB];
            var newOff = (double3)followerWorld - (double3)masterWorld;
            if (!math.all(math.isfinite(newOff))) return true;
            var newLen = math.length(newOff);
            var minOldLen = math.min(math.length(offA), math.length(offB));
            if (newLen <= 1e-9d || newLen < 0.25d * minOldLen) return true;

            return WillFaQemThinShellStarCross(masterA, masterB, masterWorld, newOff, isMasterStar: true, in thinShell) ||
                   WillFaQemThinShellStarCross(masterB, masterA, masterWorld, newOff, isMasterStar: true, in thinShell) ||
                   WillFaQemThinShellStarCross(followerA, followerB, followerWorld, -newOff, isMasterStar: false, in thinShell) ||
                   WillFaQemThinShellStarCross(followerB, followerA, followerWorld, -newOff, isMasterStar: false, in thinShell);
        }

        readonly bool WillFaQemUnpairedThinShellCross(
            int a,
            int b,
            float3 mergedWorld,
            double3 center,
            double scale,
            FaQemSurfaceEnvelope envelope,
            in FaQemThinShellPairs thinShell)
        {
            if (!thinShell.HasPairs || !thinShell.UnpairedThickness.IsCreated) return false;
            var h = math.min(thinShell.UnpairedThickness[a], thinShell.UnpairedThickness[b]);
            if (!math.isfinite(h) || h <= 0f) return false;
            // Limit inward drift of unpaired thin-shell rim/fringe wall triangles toward the
            // opposite wall to 0.48x local wall thickness (0.48 + 0.48 = 0.96 < 1.0) while
            // letting outward convex motion simplify within the global envelope, and verify
            // live offset separation at every paired corner touching the star.
            const double unpairedThinShellMarginFactor = 0.48d;
            var maxInward = (unpairedThinShellMarginFactor * h) / scale;
            var mergedNorm = ((double3)mergedWorld - center) / scale;

            return WillFaQemUnpairedStarCross(a, b, mergedWorld, mergedNorm, center, scale, envelope, maxInward, in thinShell) ||
                   WillFaQemUnpairedStarCross(b, a, mergedWorld, mergedNorm, center, scale, envelope, maxInward, in thinShell);
        }

        readonly bool WillFaQemUnpairedStarCross(
            int vertex,
            int opponent,
            float3 mergedWorld,
            double3 mergedNorm,
            double3 center,
            double scale,
            FaQemSurfaceEnvelope envelope,
            double maxInward,
            in FaQemThinShellPairs thinShell)
        {
            if (math.all(mergedWorld == VertexPositionBuffer[vertex])) return false;
            var oldPos = (double3)VertexPositionBuffer[vertex];
            var newPos = (double3)mergedWorld;
            var oppSide = thinShell.Side[opponent];
            var hasOppOffset = oppSide >= 0;
            var oppOffset = hasOppOffset
                ? GetThinShellSelfToTwin(opponent, oppSide == FaQemThinShellPairs.SideMaster, in thinShell)
                : double3.zero;
            var thinEnv = envelope.WithTolerance(maxInward);
            var mergedAnchored = !hasOppOffset || thinEnv.Contains(mergedNorm);
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                if (math.any(t == opponent)) continue;
                var i1 = t.x == vertex ? t.y : t.y == vertex ? t.z : t.x;
                var i2 = t.x == vertex ? t.z : t.y == vertex ? t.x : t.y;
                var s1 = thinShell.Side[i1];
                var s2 = thinShell.Side[i2];
                // Skip pure rim-cap triangles (all three corners unpaired) so solidified bottom
                // scallops can simplify along the hem without false Euclidean rejections; only
                // guard triangles that actually belong to a paired front/back wall.
                if (!hasOppOffset && s1 < 0 && s2 < 0) continue;
                var p1 = (double3)VertexPositionBuffer[i1];
                var p2 = (double3)VertexPositionBuffer[i2];
                var oldCross = math.cross(p1 - oldPos, p2 - oldPos);
                var oldLenSq = math.lengthsq(oldCross);
                if (!math.isfinite(oldLenSq) || oldLenSq <= 1e-24d) continue;
                var newCross = math.cross(p1 - newPos, p2 - newPos);
                var newLenSq = math.lengthsq(newCross);
                if (!math.all(math.isfinite(newCross)) || newLenSq <= 1e-24d) return true;
                var oldN = oldCross * math.rsqrt(oldLenSq);
                var newN = newCross * math.rsqrt(newLenSq);

                if (hasOppOffset && IsThinShellCornerCrossing(oldN, newN, oppOffset, oppOffset)) return true;
                if (s1 >= 0)
                {
                    var off1 = GetThinShellSelfToTwin(i1, s1 == FaQemThinShellPairs.SideMaster, in thinShell);
                    if (IsThinShellCornerCrossing(oldN, newN, off1, off1)) return true;
                }
                if (s2 >= 0)
                {
                    var off2 = GetThinShellSelfToTwin(i2, s2 == FaQemThinShellPairs.SideMaster, in thinShell);
                    if (IsThinShellCornerCrossing(oldN, newN, off2, off2)) return true;
                }
                var n1 = (p1 - center) / scale;
                var n2 = (p2 - center) / scale;
                var p1Anchored = s1 < 0 || thinEnv.Contains(n1);
                var p2Anchored = s2 < 0 || thinEnv.Contains(n2);
                if (mergedAnchored && p1Anchored && !envelope.ContainsFacingInwardLimit((mergedNorm + n1) * 0.5d, newN, maxInward)) return true;
                if (mergedAnchored && p2Anchored && !envelope.ContainsFacingInwardLimit((mergedNorm + n2) * 0.5d, newN, maxInward)) return true;
                if (mergedAnchored && p1Anchored && p2Anchored && !envelope.ContainsFacingInwardLimit((mergedNorm + n1 + n2) / 3d, newN, maxInward)) return true;
            }
            return false;
        }

        readonly bool WillFaQemThinShellStarCross(
            int vertex,
            int opponent,
            float3 newPosWorld,
            double3 newSelfToTwin,
            bool isMasterStar,
            in FaQemThinShellPairs thinShell)
        {
            var expectedSide = isMasterStar ? FaQemThinShellPairs.SideMaster : FaQemThinShellPairs.SideFollower;
            var oldPos = (double3)VertexPositionBuffer[vertex];
            var newPos = (double3)newPosWorld;
            var oldSelfToTwin = GetThinShellSelfToTwin(vertex, isMasterStar, in thinShell);
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                if (math.any(t == opponent)) continue;
                var i1 = t.x == vertex ? t.y : t.y == vertex ? t.z : t.x;
                var i2 = t.x == vertex ? t.z : t.y == vertex ? t.x : t.y;
                var p1 = (double3)VertexPositionBuffer[i1];
                var p2 = (double3)VertexPositionBuffer[i2];
                var oldCross = math.cross(p1 - oldPos, p2 - oldPos);
                var oldLenSq = math.lengthsq(oldCross);
                if (!math.isfinite(oldLenSq) || oldLenSq <= 1e-24d) continue;
                var newCross = math.cross(p1 - newPos, p2 - newPos);
                var newLenSq = math.lengthsq(newCross);
                if (!math.all(math.isfinite(newCross)) || newLenSq <= 1e-24d) return true;
                var oldN = oldCross * math.rsqrt(oldLenSq);
                var newN = newCross * math.rsqrt(newLenSq);

                if (IsThinShellCornerCrossing(oldN, newN, oldSelfToTwin, newSelfToTwin)) return true;
                if (thinShell.Side[i1] == expectedSide)
                {
                    var off1 = GetThinShellSelfToTwin(i1, isMasterStar, in thinShell);
                    if (IsThinShellCornerCrossing(oldN, newN, off1, off1)) return true;
                }
                if (thinShell.Side[i2] == expectedSide)
                {
                    var off2 = GetThinShellSelfToTwin(i2, isMasterStar, in thinShell);
                    if (IsThinShellCornerCrossing(oldN, newN, off2, off2)) return true;
                }
            }
            return false;
        }

        static double3 GetThinShellSelfToTwin(int vertex, bool isMaster, in FaQemThinShellPairs thinShell)
        {
            if (isMaster) return (double3)thinShell.Offset[vertex];
            var master = thinShell.Twin[vertex];
            return master >= 0 ? -(double3)thinShell.Offset[master] : double3.zero;
        }

        static bool IsThinShellCornerCrossing(double3 oldN, double3 newN, double3 oldSelfToTwin, double3 newSelfToTwin)
        {
            var oldLen = math.length(oldSelfToTwin);
            if (!math.isfinite(oldLen) || oldLen <= 1e-9d) return false;
            var newLen = math.length(newSelfToTwin);
            if (!math.isfinite(newLen) || newLen <= 1e-9d) return true;
            var oldSep = math.dot(oldSelfToTwin, -oldN);
            if (oldSep <= 0d) return false;
            var newSep = math.dot(newSelfToTwin, -newN);
            if (newSep <= 0d) return true;
            var oldCos = oldSep / oldLen;
            var newCos = newSep / newLen;
            // Always reject literal wall inversion (newSep <= 0 above). Additionally reject
            // steep shear into the near-tangential (< 0.09, ~5 deg) danger zone while allowing
            // already-oblique sharp creases unless they lose more than half their cosine margin.
            var minCos = math.min(0.09d, oldCos * 0.5d);
            return newCos < minCos;
        }

        void RecordFaQemCollapse(FaQemCandidate candidate)
        {
            if (!RecordFaQemHistory) return;
            var start = FaQemAffectedFaces.Length;
            using var faceSet = new NativeHashSet<int>(32, Allocator.TempJob);
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(candidate.A)) faceSet.Add(ti);
            foreach (var ti in VertexContainingTriangles.GetValuesForKey(candidate.B)) faceSet.Add(ti);
            using var faces = new NativeList<int>(faceSet.Count, Allocator.TempJob);
            foreach (var ti in faceSet) if (!IsDiscardedTriangle(ti)) faces.Add(ti);
            for (var i = 1; i < faces.Length; i++)
            {
                var value = faces[i];
                var j = i - 1;
                while (j >= 0 && faces[j] > value) { faces.ElementAt(j + 1) = faces[j]; j--; }
                faces.ElementAt(j + 1) = value;
            }
            foreach (var ti in faces)
            {
                var t = Triangles[ti];
                FaQemAffectedFaces.Add(new FaQemAffectedFace { OriginalTriangleIndex = ti, SubMeshIndex = FindFaQemSubMesh(t), VerticesBefore = t });
            }
            FaQemCollapseHistory.Add(new FaQemCollapseRecord
            {
                RemovedVertex = candidate.B, SurvivorVertex = candidate.A,
                RemovedPosition = VertexPositionBuffer[candidate.B], SurvivorPositionBefore = VertexPositionBuffer[candidate.A],
                SurvivorPositionAfter = candidate.Position, IncidentFaceStart = start,
                IncidentFaceCount = FaQemAffectedFaces.Length - start,
            });
        }

        readonly int FindFaQemSubMesh(int3 triangle)
        {
            if (VertexContainingSubMeshIndices.Length != VertexPositionBuffer.Length) return -1;
            var mask = VertexContainingSubMeshIndices[triangle.x] | VertexContainingSubMeshIndices[triangle.y] | VertexContainingSubMeshIndices[triangle.z];
            if (mask != 0 && (mask & (mask - 1)) == 0)
                for (var i = 0; i < 32; i++) if ((mask & (1u << i)) != 0) return i;
            // A vertex mask cannot identify a triangle when records overlap
            // multiple submeshes. Preserve the ambiguity instead of assigning
            // a deterministic but incorrect slot.
            return -1;
        }
    }
}
