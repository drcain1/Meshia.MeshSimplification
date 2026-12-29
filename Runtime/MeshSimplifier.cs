#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.Rendering;

namespace MeshiaKai.MeshSimplification
{
    public partial struct MeshSimplifier : INativeDisposable
    {
        internal static bool ForceDirectBoundaryAreaCostForTests;

        NativeList<float3> VertexPositionBuffer;

        NativeList<float4> VertexNormalBuffer;
        NativeList<float4> VertexTangentBuffer;

        NativeList<float4> VertexColorBuffer;

        NativeList<float4> VertexTexCoord0Buffer;
        NativeList<float4> VertexTexCoord1Buffer;
        NativeList<float4> VertexTexCoord2Buffer;
        NativeList<float4> VertexTexCoord3Buffer;
        NativeList<float4> VertexTexCoord4Buffer;
        NativeList<float4> VertexTexCoord5Buffer;
        NativeList<float4> VertexTexCoord6Buffer;
        NativeList<float4> VertexTexCoord7Buffer;

        NativeList<float> VertexBlendWeightBuffer;
        NativeList<uint> VertexBlendIndicesBuffer;

        NativeList<uint> VertexContainingSubMeshIndices;

        NativeList<ErrorQuadric> VertexErrorQuadrics;

        NativeList<int> VertexVersions;

        NativeList<int3> Triangles;
        NativeList<float3> TriangleNormals;

        NativeParallelMultiHashMap<int, int> VertexMergeOpponentVertices;
        NativeParallelMultiHashMap<int, int> VertexContainingTriangles;

        NativeBitArray VertexIsDiscardedBits;
        NativeBitArray VertexIsBorderEdgeBits;
        NativeBitArray TriangleIsDiscardedBits;

        NativeHashSet<int2> SmartLinks;

        NativeMinPriorityQueue<VertexMerge> VertexMerges;
        NativeList<FaQemCollapseRecord> FaQemCollapseHistory;
        NativeList<FaQemAffectedFace> FaQemAffectedFaces;
        bool RecordFaQemHistory;
        NativeList<int> FaQemTriangleCounts;
        bool RecordFaQemCounts;
        NativeList<FaQemReplayStep> FaQemReplaySteps;
        NativeArray<int> FaQemDiagnostics;
        bool RecordFaQemReplay, ReplayFaQem;
        bool HasSourceBlendShapes;
        bool SkipOutputOnlyWork;
        NativeArray<ulong> BlenderTraceLineage;
        NativeList<BlenderCollapseTraceRecord> BlenderTraceRecords;
        NativeArray<int> BlenderTraceState;
        bool BlenderTraceEnabled;

        MeshSimplifierOptions Options;
        NativeList<byte> ProtectedVertices;
        NativeList<float3> ActiveBlendShapeDeltas;
        NativeList<float> VertexMaxDeviation;
        NativeList<float> VertexImportanceWeights;
        float StrandGuardThreshold;
        NativeList<float4x4> PoseSkinMatrices;
        int PoseCount;
        int PoseBoneCount;
        NativeList<int> BlendShapeDeltaOffsets;
        NativeList<BlendShapeSparseDelta> BlendShapeDeltaEntries;
        NativeList<ulong> BlendShapeVertexMasks;
        NativeList<float3> BlendShapeGuardDeltas;
        int BlendShapeGuardShapeCount;
        float BlendShapeDeltaScale;
        float BlendShapeMaxDeltaDeviation;
        float BlendShapePenaltyStrength;
        bool FaQemInputsConfigured;

        AllocatorManager.AllocatorHandle Allocator;
        const int MaxUvLoopDissolvePasses = 16;

        void SetProtection(ProtectedVertexSelection? protection)
        {
            if (protection == null || protection.Count == 0)
            {
                ProtectedVertices.Clear();
                return;
            }
            ProtectedVertices.ResizeUninitialized(protection.Length);
            for (var i = 0; i < protection.Length; i++) ProtectedVertices[i] = protection[i] ? (byte)1 : (byte)0;
        }

        internal static FaQemInputs? ResolveEffectiveFaQemInputs(
            Mesh source,
            MeshSimplificationTarget target,
            in MeshSimplifierOptions options,
            FaQemInputs? faQemInputs,
            bool useMeshUtility)
        {
            var normalized = FaQemInputs.Normalize(faQemInputs);
            if (target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount || options.AllowUnsafeGeometry)
                return normalized;

            var faQem = options.FaQem.Effective;
            var deformation = normalized?.BlendShapeDeformation;
            if (deformation == null && faQem.PreserveFacialBlendShapes && source.blendShapeCount > 0)
            {
                var normalizedMaxDelta = BlendShapeDeformationData.ResolveNormalizedMaxDeltaDeviation(faQem.MaxSurfaceDeviation);
                deformation = BlendShapeDeformationData.FromMesh(
                    source,
                    guardedShapeIndices: null,
                    normalizedMaxDeltaDeviation: normalizedMaxDelta,
                    penaltyStrength: BlendShapeDeformationData.DefaultPenaltyStrength,
                    priorityGuardShapeIndices: null,
                    useMeshUtility: useMeshUtility);
                if (deformation != null && !deformation.IsEmpty)
                {
                    normalized = normalized != null
                        ? normalized.WithBlendShapeDeformation(deformation)
                        : FaQemInputs.FromBlendShapeDeformation(deformation);
                }
            }

            if (deformation != null && !deformation.IsEmpty && faQem.MaxSurfaceDeviation > 0f)
            {
                var expansionLimits = deformation.BuildExpansionDeviationLimits(faQem.MaxSurfaceDeviation);
                if (expansionLimits != null && expansionLimits.HasAnyLimit)
                {
                    var mergedLimits = PerVertexDeviationLimits.CombineMin(normalized?.PerVertexDeviationLimits, expansionLimits);
                    if (!ReferenceEquals(mergedLimits, normalized?.PerVertexDeviationLimits))
                    {
                        normalized = normalized != null
                            ? normalized.WithPerVertexDeviationLimits(mergedLimits)
                            : FaQemInputs.FromPerVertexDeviationLimits(mergedLimits);
                    }
                }
            }

            return normalized;
        }

        void SetFaQemInputs(Mesh source, MeshSimplificationTarget target, FaQemInputs? faQemInputs)
        {
            FaQemInputsConfigured = true;
            ActiveBlendShapeDeltas.Clear();
            VertexMaxDeviation.Clear();
            VertexImportanceWeights.Clear();
            StrandGuardThreshold = PerVertexImportanceWeights.DefaultGuardThreshold;
            PoseSkinMatrices.Clear();
            PoseCount = 0;
            PoseBoneCount = 0;
            BlendShapeDeltaOffsets.Clear();
            BlendShapeDeltaEntries.Clear();
            BlendShapeVertexMasks.Clear();
            BlendShapeGuardDeltas.Clear();
            BlendShapeGuardShapeCount = 0;
            BlendShapeDeltaScale = 0f;
            BlendShapeMaxDeltaDeviation = 0f;
            BlendShapePenaltyStrength = 0f;
            if (ReplayFaQem || target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount) return;
            var active = faQemInputs?.ActiveBlendShapes;
            if (active != null && !active.IsEmpty)
                active.FillCombinedDeltas(source, ActiveBlendShapeDeltas);
            var limits = faQemInputs?.PerVertexDeviationLimits;
            if (limits != null && limits.HasAnyLimit)
            {
                VertexMaxDeviation.ResizeUninitialized(limits.Length);
                for (var i = 0; i < limits.Length; i++) VertexMaxDeviation[i] = limits[i];
            }
            var weights = faQemInputs?.PerVertexImportanceWeights;
            if (weights != null && !weights.IsEmpty)
            {
                VertexImportanceWeights.ResizeUninitialized(weights.Length);
                for (var i = 0; i < weights.Length; i++) VertexImportanceWeights[i] = weights[i];
                StrandGuardThreshold = weights.GuardThreshold;
            }
            var poses = faQemInputs?.SampledPoses;
            if (poses != null && !poses.IsEmpty)
            {
                var span = poses.AsSpan();
                PoseSkinMatrices.ResizeUninitialized(span.Length);
                for (var i = 0; i < span.Length; i++) PoseSkinMatrices[i] = span[i];
                PoseCount = poses.PoseCount;
                PoseBoneCount = poses.BoneCount;
            }
            var deformation = faQemInputs?.BlendShapeDeformation;
            if (deformation != null && !deformation.IsEmpty)
            {
                var offsets = deformation.VertexOffsets;
                BlendShapeDeltaOffsets.ResizeUninitialized(offsets.Length);
                for (var i = 0; i < offsets.Length; i++) BlendShapeDeltaOffsets[i] = offsets[i];

                var entries = deformation.Entries;
                BlendShapeDeltaEntries.ResizeUninitialized(entries.Length);
                for (var i = 0; i < entries.Length; i++) BlendShapeDeltaEntries[i] = entries[i];

                var masks = deformation.VertexShapeMasks;
                BlendShapeVertexMasks.ResizeUninitialized(masks.Length);
                for (var i = 0; i < masks.Length; i++) BlendShapeVertexMasks[i] = masks[i];

                if (deformation.GuardShapeCount > 0)
                {
                    deformation.FillEffectiveGuardDeltas(source, active, BlendShapeGuardDeltas);
                    BlendShapeGuardShapeCount = BlendShapeGuardDeltas.Length > 0 ? deformation.GuardShapeCount : 0;
                }

                BlendShapeDeltaScale = deformation.DeltaScale;
                BlendShapeMaxDeltaDeviation = deformation.MaxDeltaDeviation;
                BlendShapePenaltyStrength = deformation.PenaltyStrength;
            }
        }

        static void ValidateFaQemTarget(MeshSimplificationTarget target, MeshSimplifierOptions options)
        {
            options.SkinningProtection.Validate();
            if (target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount) return;
            options.FaQem.Validate();
            if (!math.isfinite(target.Value) || target.Value < 0 || target.Value >= int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(target), "FA-QEM requires a finite nonnegative triangle budget below Int32.MaxValue.");
            }
        }
        /// <summary>
        /// Simplifies the given <paramref name="mesh"/> and writes the result to <paramref name="destination"/>.
        /// </summary>
        /// <param name="mesh">The mesh to simplify.</param>
        /// <param name="target">The simplification target for this mesh simplification.</param>
        /// <param name="options">The options for this mesh simplification.</param>
        /// <param name="destination">The destination to write simplified mesh.</param>
        /// <remarks>To process multiple meshes at once, use <see cref="SimplifyBatch(IReadOnlyList{ValueTuple{Mesh, MeshSimplificationTarget, MeshSimplifierOptions, Mesh}})"/> instead.</remarks>
        public static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, Mesh destination)
            => _ = SimplifyWithReport(mesh, target, options, null, destination);
        /// <summary>
        /// Simplifies the given <paramref name="mesh"/> and writes the result to <paramref name="destination"/>.
        /// </summary>
        /// <param name="mesh">The mesh to simplify.</param>
        /// <param name="target">The simplification target for this mesh simplification.</param>
        /// <param name="options">The options for this mesh simplification.</param>
        /// <param name="destination">The destination to write simplified mesh.</param>
        /// <remarks>To process multiple meshes at once, use <see cref="SimplifyBatch(IReadOnlyList{ValueTuple{Mesh, MeshSimplificationTarget, MeshSimplifierOptions, Mesh}})"/> instead.</remarks>
        public static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination)
            => _ = SimplifyWithReport(mesh, target, options, preserveBorderEdgesBoneIndices, destination);

        /// <summary>Simplifies a mesh while leaving explicitly selected source vertices unchanged.</summary>
        public static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, Mesh destination, ProtectedVertexSelection? protection)
            => _ = SimplifyWithReport(mesh, target, options, null, destination, protection);

        /// <summary>Simplifies a mesh while leaving explicitly selected source vertices unchanged.</summary>
        public static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, ProtectedVertexSelection? protection)
            => _ = SimplifyWithReport(mesh, target, options, preserveBorderEdgesBoneIndices, destination, protection);

        /// <summary>Simplifies a mesh with optional vertex protection and auxiliary FA-QEM inputs.</summary>
        public static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, ProtectedVertexSelection? protection, FaQemInputs? faQemInputs)
            => _ = SimplifyWithReport(mesh, target, options, preserveBorderEdgesBoneIndices, destination, protection, faQemInputs);

        /// <summary>
        /// Simplifies a mesh and reports which UV loop-dissolve and fallback stages contributed.
        /// </summary>
        /// <param name="mesh">The source mesh.</param>
        /// <param name="target">The requested simplification target.</param>
        /// <param name="options">The simplification options.</param>
        /// <param name="destination">The destination mesh.</param>
        /// <returns>A report describing UV loop and Blender fallback usage.</returns>
        public static MeshSimplificationReport SimplifyWithReport(
            Mesh mesh,
            MeshSimplificationTarget target,
            MeshSimplifierOptions options,
            Mesh destination)
            => SimplifyWithReport(mesh, target, options, null, destination);

        /// <summary>
        /// Simplifies a mesh and reports which UV loop-dissolve and fallback stages contributed.
        /// </summary>
        /// <param name="mesh">The source mesh.</param>
        /// <param name="target">The requested simplification target.</param>
        /// <param name="options">The simplification options.</param>
        /// <param name="preserveBorderEdgesBoneIndices">Bones whose border vertices should be preserved.</param>
        /// <param name="destination">The destination mesh.</param>
        /// <returns>A report describing UV loop and Blender fallback usage.</returns>
        static NativeBitArray CopyPreserveBones(BitArray? preserveBorderEdgesBoneIndices, AllocatorManager.AllocatorHandle allocator)
        {
            var result = new NativeBitArray(preserveBorderEdgesBoneIndices?.Length ?? 0, allocator, NativeArrayOptions.ClearMemory);
            if (preserveBorderEdgesBoneIndices is not null)
            {
                for (int i = 0; i < preserveBorderEdgesBoneIndices.Length; i++)
                {
                    result.Set(i, preserveBorderEdgesBoneIndices[i]);
                }
            }
            return result;
        }

        static void DisposeBlendShapes(NativeList<BlendShapeData> blendShapes)
        {
            if (!blendShapes.IsCreated) return;
            foreach (var blendShape in blendShapes)
            {
                blendShape.Dispose();
            }
            blendShapes.Dispose();
        }

        public static MeshSimplificationReport SimplifyWithReport(Mesh mesh, MeshSimplificationTarget target,
            MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination)
            => SimplifyWithReport(mesh, target, options, preserveBorderEdgesBoneIndices, destination, null);

        /// <summary>Simplifies a mesh while leaving explicitly selected source vertices unchanged.</summary>
        public static MeshSimplificationReport SimplifyWithReport(
            Mesh mesh,
            MeshSimplificationTarget target,
            MeshSimplifierOptions options,
            BitArray? preserveBorderEdgesBoneIndices,
            Mesh destination, ProtectedVertexSelection? protection)
            => SimplifyWithReportInternal(mesh, target, options, preserveBorderEdgesBoneIndices, destination, protection, useMeshUtility: false);

        /// <summary>Simplifies a mesh with optional vertex protection and auxiliary FA-QEM inputs.</summary>
        public static MeshSimplificationReport SimplifyWithReport(
            Mesh mesh,
            MeshSimplificationTarget target,
            MeshSimplifierOptions options,
            BitArray? preserveBorderEdgesBoneIndices,
            Mesh destination, ProtectedVertexSelection? protection, FaQemInputs? faQemInputs)
            => SimplifyWithReportInternal(mesh, target, options, preserveBorderEdgesBoneIndices, destination, protection, useMeshUtility: false, faQemInputs: faQemInputs);

        internal static MeshSimplificationReport SimplifyWithReportInternal(
            Mesh mesh,
            MeshSimplificationTarget target,
            MeshSimplifierOptions options,
            BitArray? preserveBorderEdgesBoneIndices,
            Mesh destination,
            ProtectedVertexSelection? protection,
            bool useMeshUtility,
            FaQemInputs? faQemInputs = null)
        {
            ValidateFaQemTarget(target, options);
            protection?.Validate(target, mesh.vertexCount);
            faQemInputs?.Validate(target, mesh);
            var resolvedFaQemInputs = ResolveEffectiveFaQemInputs(mesh, target, in options, faQemInputs, useMeshUtility);
            Allocator allocator = Unity.Collections.Allocator.TempJob;
            var inputTriangleCount = mesh.GetTriangleCount();
            using var originalMeshDataArray = MeshDataHelpers.AcquireReadOnlyMeshData(mesh, useMeshUtility);
            var originalMeshData = originalMeshDataArray[0];
            var blendShapes = BlendShapeData.GetMeshBlendShapes(mesh, allocator);
            var meshSimplifier = new MeshSimplifier(allocator);
            var nativePreserveBorderEdgesBoneIndices = CopyPreserveBones(preserveBorderEdgesBoneIndices, allocator);
            var simplifiedMeshDataArray = Mesh.AllocateWritableMeshData(1);
            var simplifiedBlendShapes = new NativeList<BlendShapeData>(allocator);
            var uvLoopDiagnostics = new NativeArray<int>(UvLoopDissolveDiagnostics.Length, allocator, NativeArrayOptions.ClearMemory);
            var applied = false;
            JobHandle pending = default;
            try
            {
                meshSimplifier.SetProtection(protection);
                meshSimplifier.SetFaQemInputs(mesh, target, resolvedFaQemInputs);
                pending = meshSimplifier.ScheduleLoadMeshData(originalMeshData, options, nativePreserveBorderEdgesBoneIndices,
                    target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount);
                pending = meshSimplifier.ScheduleSimplifyWithDiagnostics(
                    originalMeshData,
                    blendShapes,
                    target,
                    nativePreserveBorderEdgesBoneIndices,
                    uvLoopDiagnostics,
                    pending);
                pending = meshSimplifier.ScheduleWriteMeshData(originalMeshData, blendShapes, simplifiedMeshDataArray[0], simplifiedBlendShapes, pending);
                JobHandle.ScheduleBatchedJobs();
                pending.Complete();

                var report = new MeshSimplificationReport(
                    uvLoopDiagnostics[UvLoopDissolveDiagnostics.PassCount],
                    uvLoopDiagnostics[UvLoopDissolveDiagnostics.DissolvedTriangleCount],
                    uvLoopDiagnostics[UvLoopDissolveDiagnostics.UsedBlenderFallback] != 0);

                ApplySimplifiedMesh(mesh, simplifiedMeshDataArray, simplifiedBlendShapes.AsArray(), destination);
                applied = true;

                var isFaQem = target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount;
                var protectedFloor = isFaQem && meshSimplifier.FaQemDiagnostics.IsCreated &&
                    meshSimplifier.FaQemDiagnostics.Length >= FaQemDiagnosticsLayout.Length
                    ? meshSimplifier.FaQemDiagnostics[FaQemDiagnosticsLayout.ProtectedFloorTriangleCount]
                    : 0;
                var usedRelaxedFallback = isFaQem && meshSimplifier.FaQemDiagnostics.IsCreated &&
                    meshSimplifier.FaQemDiagnostics.Length >= FaQemDiagnosticsLayout.Length &&
                    meshSimplifier.FaQemDiagnostics[FaQemDiagnosticsLayout.UsedRelaxedFallback] != 0;

                return new MeshSimplificationReport(report.UvLoopDissolvePassCount, report.UvLoopDissolvedTriangleCount,
                    report.UsedBlenderFallback, isFaQem,
                    inputTriangleCount, destination.GetTriangleCount(),
                    isFaQem ? (int)target.Value : 0,
                    protectedFloor, usedRelaxedFallback);
            }
            finally
            {
                pending.Complete();
                if (!applied) simplifiedMeshDataArray.Dispose();
                uvLoopDiagnostics.Dispose();
                DisposeBlendShapes(simplifiedBlendShapes);
                DisposeBlendShapes(blendShapes);
                nativePreserveBorderEdgesBoneIndices.Dispose();
                meshSimplifier.Dispose();
            }
        }
        public static void SimplifyBatch(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, Mesh Destination)> parameters)
            => SimplifyBatch(parameters.Select<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, Mesh Destination), (Mesh, MeshSimplificationTarget, MeshSimplifierOptions, BitArray?, Mesh)>(p => (p.Mesh, p.Target, p.Options, null, p.Destination)).ToList());

        /// <summary>Simplifies geometry and records collapse history and source-index maps for diagnostics.</summary>
        /// <remarks>This method creates no materials or textures. Output identifiers reference the immutable input mesh.</remarks>
        public static FaQemHistory SimplifyWithHistory(Mesh mesh, MeshSimplificationTarget target,
            MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination)
            => SimplifyWithHistory(mesh, target, options, preserveBorderEdgesBoneIndices, destination, null);

        /// <summary>Simplifies with immutable vertex protection and records source-index correspondence.</summary>
        public static FaQemHistory SimplifyWithHistory(Mesh mesh, MeshSimplificationTarget target,
            MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, ProtectedVertexSelection? protection)
            => SimplifyWithHistoryInternal(mesh, target, options, preserveBorderEdgesBoneIndices, destination, protection, useMeshUtility: false);

        /// <summary>Simplifies with optional vertex protection and auxiliary FA-QEM inputs while recording collapse history.</summary>
        public static FaQemHistory SimplifyWithHistory(Mesh mesh, MeshSimplificationTarget target,
            MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, ProtectedVertexSelection? protection, FaQemInputs? faQemInputs)
            => SimplifyWithHistoryInternal(mesh, target, options, preserveBorderEdgesBoneIndices, destination, protection, useMeshUtility: false, faQemInputs: faQemInputs);

        internal static FaQemHistory SimplifyWithHistoryInternal(Mesh mesh, MeshSimplificationTarget target,
            MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, ProtectedVertexSelection? protection, bool useMeshUtility, FaQemInputs? faQemInputs = null)
        {
            if (target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount)
                throw new ArgumentException("Collapse history requires the FA-QEM target.", nameof(target));
            ValidateFaQemTarget(target, options);
            protection?.Validate(target, mesh.vertexCount);
            faQemInputs?.Validate(target, mesh);
            var resolvedFaQemInputs = ResolveEffectiveFaQemInputs(mesh, target, in options, faQemInputs, useMeshUtility);
            const Allocator allocator = Unity.Collections.Allocator.TempJob;
            using var original = MeshDataHelpers.AcquireReadOnlyMeshData(mesh, useMeshUtility);
            var blendShapes = BlendShapeData.GetMeshBlendShapes(mesh, allocator);
            var simplifier = new MeshSimplifier(allocator) { RecordFaQemHistory = true };
            var preserve = CopyPreserveBones(preserveBorderEdgesBoneIndices, allocator);
            var output = Mesh.AllocateWritableMeshData(1);
            var outputBlendShapes = new NativeList<BlendShapeData>(allocator);
            var applied = false;
            JobHandle pending = default;
            try
            {
                simplifier.SetProtection(protection);
                simplifier.SetFaQemInputs(mesh, target, resolvedFaQemInputs);
                pending = simplifier.ScheduleLoadMeshData(original[0], options, preserve, false);
                pending = simplifier.ScheduleSimplify(original[0], blendShapes, target, preserve, pending);
                pending = simplifier.ScheduleWriteMeshData(original[0], blendShapes, output[0], outputBlendShapes, pending);
                pending.Complete();
                var vertices = new List<int>();
                var triangles = new List<int>();
                for (var i = 0; i < simplifier.VertexIsDiscardedBits.Length; i++)
                    if (!simplifier.VertexIsDiscardedBits.IsSet(i)) vertices.Add(i);
                for (var i = 0; i < simplifier.TriangleIsDiscardedBits.Length; i++)
                    if (!simplifier.TriangleIsDiscardedBits.IsSet(i)) triangles.Add(i);
                var history = new FaQemHistory(simplifier.FaQemCollapseHistory.AsArray().ToArray(),
                    simplifier.FaQemAffectedFaces.AsArray().ToArray(), vertices.ToArray(), triangles.ToArray());
                ApplySimplifiedMesh(mesh, output, outputBlendShapes.AsArray(), destination);
                applied = true;
                return history;
            }
            finally
            {
                pending.Complete();
                if (!applied) output.Dispose();
                DisposeBlendShapes(outputBlendShapes);
                DisposeBlendShapes(blendShapes);
                preserve.Dispose();
                simplifier.Dispose();
            }
        }

        /// <summary>Runs Blender decimation and records accepted collapses touching selected input vertices.</summary>
        /// <remarks>This diagnostic API records accepted collapses only and does not alter collapse decisions.</remarks>
        public static BlenderCollapseTrace SimplifyWithBlenderTraceForDiagnostics(
            Mesh mesh,
            MeshSimplificationTarget target,
            MeshSimplifierOptions options,
            BitArray? preserveBorderEdgesBoneIndices,
            IReadOnlyList<int> sourceVertexIds,
            int maxRecords,
            Mesh destination)
        {
            ValidateFaQemTarget(target, options);
            if (target.Kind != MeshSimplificationTargetKind.BlenderDecimateRatio)
                throw new ArgumentException("Blender tracing requires a Blender decimate target.", nameof(target));
            if (sourceVertexIds == null) throw new ArgumentNullException(nameof(sourceVertexIds));
            if (sourceVertexIds.Count == 0 || sourceVertexIds.Count > 64)
                throw new ArgumentOutOfRangeException(nameof(sourceVertexIds), "Select between 1 and 64 distinct input vertices.");
            if (maxRecords < 1 || maxRecords > 4096)
                throw new ArgumentOutOfRangeException(nameof(maxRecords), "The trace capacity must be between 1 and 4096.");

            var distinct = new HashSet<int>();
            for (var i = 0; i < sourceVertexIds.Count; i++)
            {
                var vertex = sourceVertexIds[i];
                if (vertex < 0 || vertex >= mesh.vertexCount)
                    throw new ArgumentOutOfRangeException(nameof(sourceVertexIds), $"Input vertex {vertex} is outside the mesh.");
                if (!distinct.Add(vertex))
                    throw new ArgumentException("Selected input vertices must be distinct.", nameof(sourceVertexIds));
            }

            const Allocator allocator = Unity.Collections.Allocator.TempJob;
            using var original = MeshDataHelpers.AcquireReadOnlyMeshData(mesh, useMeshUtility: false);
            var blendShapes = BlendShapeData.GetMeshBlendShapes(mesh, allocator);
            var simplifier = new MeshSimplifier(allocator);
            var preserve = CopyPreserveBones(preserveBorderEdgesBoneIndices, allocator);
            var output = Mesh.AllocateWritableMeshData(1);
            var outputBlendShapes = new NativeList<BlendShapeData>(allocator);
            var applied = false;
            JobHandle pending = default;
            try
            {
                simplifier.BlenderTraceLineage.Dispose();
                simplifier.BlenderTraceRecords.Dispose();
                simplifier.BlenderTraceState.Dispose();
                simplifier.BlenderTraceLineage = new NativeArray<ulong>(mesh.vertexCount, allocator, NativeArrayOptions.ClearMemory);
                simplifier.BlenderTraceRecords = new NativeList<BlenderCollapseTraceRecord>(maxRecords, allocator);
                simplifier.BlenderTraceState = new NativeArray<int>(2, allocator, NativeArrayOptions.ClearMemory);
                simplifier.BlenderTraceEnabled = true;
                for (var i = 0; i < sourceVertexIds.Count; i++) simplifier.BlenderTraceLineage[sourceVertexIds[i]] = 1UL << i;
                pending = simplifier.ScheduleLoadMeshData(original[0], options, preserve);
                pending = simplifier.ScheduleSimplify(original[0], blendShapes, target, preserve, pending);
                pending = simplifier.ScheduleWriteMeshData(original[0], blendShapes, output[0], outputBlendShapes, pending);
                pending.Complete();
                var result = new BlenderCollapseTrace
                {
                    sourceVertexIds = sourceVertexIds.ToArray(),
                    records = simplifier.BlenderTraceRecords.AsArray().ToArray(),
                    truncated = simplifier.BlenderTraceState[1] != 0,
                };
                ApplySimplifiedMesh(mesh, output, outputBlendShapes.AsArray(), destination);
                applied = true;
                return result;
            }
            finally
            {
                pending.Complete();
                if (!applied) output.Dispose();
                DisposeBlendShapes(outputBlendShapes);
                DisposeBlendShapes(blendShapes);
                preserve.Dispose();
                simplifier.Dispose();
            }
        }

        public static void SimplifyBatch(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters)
            => SimplifyBatch(parameters, null);

        /// <summary>Simplifies meshes and optionally captures reusable FA-QEM count profiles, in input order.</summary>
        public static void SimplifyBatch(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters,
            IList<FaQemCountProfile?>? countProfiles)
            => SimplifyBatch(parameters, countProfiles, null);

        /// <summary>Simplifies a batch with one optional immutable vertex selection per input mesh.</summary>
        public static void SimplifyBatch(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters,
            IList<FaQemCountProfile?>? countProfiles, IReadOnlyList<ProtectedVertexSelection?>? protections)
            => SimplifyBatchInternal(parameters, countProfiles, protections, useMeshUtility: false);

        /// <summary>Simplifies a batch with optional per-mesh vertex protection and auxiliary FA-QEM inputs.</summary>
        public static void SimplifyBatch(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters,
            IList<FaQemCountProfile?>? countProfiles, IReadOnlyList<ProtectedVertexSelection?>? protections, IReadOnlyList<FaQemInputs?>? faQemInputs)
            => SimplifyBatchInternal(parameters, countProfiles, protections, useMeshUtility: false, faQemInputs: faQemInputs);

        internal static void SimplifyBatchInternal(IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters,
            IList<FaQemCountProfile?>? countProfiles, IReadOnlyList<ProtectedVertexSelection?>? protections, bool useMeshUtility, IReadOnlyList<FaQemInputs?>? faQemInputs = null, IList<int>? protectedFloorCounts = null)
        {
            if (protections != null)
            {
                if (protections.Count != parameters.Count) throw new ArgumentException("Protection count does not match batch.");
                for (var i = 0; i < parameters.Count; i++) protections[i]?.Validate(parameters[i].Target, parameters[i].Mesh.vertexCount);
            }
            if (faQemInputs != null)
            {
                if (faQemInputs.Count != parameters.Count) throw new ArgumentException("FA-QEM input count does not match batch.");
                for (var i = 0; i < parameters.Count; i++) faQemInputs[i]?.Validate(parameters[i].Target, parameters[i].Mesh);
            }
            countProfiles?.Clear();
            protectedFloorCounts?.Clear();
            if (parameters.Count == 0) return;
            foreach (var parameter in parameters) ValidateFaQemTarget(parameter.Target, parameter.Options);
            Allocator allocator = Unity.Collections.Allocator.TempJob;

            using (ListPool<Mesh>.Get(out var meshes))
            using (ListPool<Mesh>.Get(out var destinations))
            {
                var count = parameters.Count;
                var blendShapesList = new NativeList<BlendShapeData>[count];
                var simplifiedBlendShapesList = new NativeList<BlendShapeData>[count];
                var preserveBonesList = new NativeBitArray[count];
                var meshSimplifiers = new MeshSimplifier[count];
                var hasSimplifier = new bool[count];
                var jobHandles = new JobHandle[count];
                foreach (var parameter in parameters)
                {
                    meshes.Add(parameter.Mesh);
                    destinations.Add(parameter.Destination);
                }

                using var originalMeshDataArray = MeshDataHelpers.AcquireReadOnlyMeshData(meshes, useMeshUtility);
                var simplifiedMeshDataArray = Mesh.AllocateWritableMeshData(originalMeshDataArray.Length);
                var applied = false;
                var scheduledCount = 0;
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        var (mesh, target, options, preserveBorderEdgesBoneIndices, destination) = parameters[i];
                        var originalMeshData = originalMeshDataArray[i];
                        var blendShapes = BlendShapeData.GetMeshBlendShapes(mesh, allocator);
                        blendShapesList[i] = blendShapes;
                        meshSimplifiers[i] = new MeshSimplifier(allocator)
                        {
                            RecordFaQemCounts = countProfiles != null && target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount,
                        };
                        hasSimplifier[i] = true;
                        meshSimplifiers[i].SetProtection(protections?[i]);
                        meshSimplifiers[i].SetFaQemInputs(mesh, target, ResolveEffectiveFaQemInputs(mesh, target, in options, faQemInputs?[i], useMeshUtility));
                        preserveBonesList[i] = CopyPreserveBones(preserveBorderEdgesBoneIndices, allocator);
                        var load = meshSimplifiers[i].ScheduleLoadMeshData(originalMeshData, options, preserveBonesList[i],
                            target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount);
                        var simplifiedBlendShapes = new NativeList<BlendShapeData>(allocator);
                        simplifiedBlendShapesList[i] = simplifiedBlendShapes;

                        var simplify = meshSimplifiers[i].ScheduleSimplify(originalMeshData, blendShapes, target, preserveBonesList[i], load);
                        var write = meshSimplifiers[i].ScheduleWriteMeshData(originalMeshData, blendShapes, simplifiedMeshDataArray[i], simplifiedBlendShapes, simplify);
                        jobHandles[i] = write;
                        scheduledCount = i + 1;
                    }
                    JobHandle.ScheduleBatchedJobs();
                    jobHandles.AsSpan().CombineDependencies().Complete();
                    if (countProfiles != null)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            var floor = meshSimplifiers[i].FaQemDiagnostics.IsCreated && meshSimplifiers[i].FaQemDiagnostics.Length >= FaQemDiagnosticsLayout.Length
                                ? meshSimplifiers[i].FaQemDiagnostics[FaQemDiagnosticsLayout.ProtectedFloorTriangleCount]
                                : -1;
                            countProfiles.Add(meshSimplifiers[i].RecordFaQemCounts
                                ? new FaQemCountProfile((int)parameters[i].Target.Value, meshSimplifiers[i].FaQemTriangleCounts.AsArray().ToArray(), floor) : null);
                        }
                    }
                    if (protectedFloorCounts != null)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            var isFaQem = parameters[i].Target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount;
                            protectedFloorCounts.Add(isFaQem && meshSimplifiers[i].FaQemDiagnostics.IsCreated &&
                                meshSimplifiers[i].FaQemDiagnostics.Length >= FaQemDiagnosticsLayout.Length
                                ? meshSimplifiers[i].FaQemDiagnostics[FaQemDiagnosticsLayout.ProtectedFloorTriangleCount]
                                : -1);
                        }
                    }
                    ApplySimplifiedMeshes(meshes, simplifiedMeshDataArray, simplifiedBlendShapesList, destinations);
                    applied = true;
                }
                finally
                {
                    if (scheduledCount > 0)
                        jobHandles.AsSpan(0, scheduledCount).CombineDependencies().Complete();
                    if (!applied) simplifiedMeshDataArray.Dispose();
                    for (int i = 0; i < count; i++)
                    {
                        DisposeBlendShapes(simplifiedBlendShapesList[i]);
                        DisposeBlendShapes(blendShapesList[i]);
                        if (preserveBonesList[i].IsCreated) preserveBonesList[i].Dispose();
                        if (hasSimplifier[i]) meshSimplifiers[i].Dispose();
                    }
                }
            }
        }

        /// <summary>
        /// Simplifies a batch during Analyze Build, reusing verified FA-QEM replay plans and
        /// optional unchanged-target outputs while capturing complete count profiles down to zero.
        /// </summary>
        internal static void SimplifyBatchForAnalysis(
            IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters,
            IList<FaQemCountProfile?> countProfiles,
            IReadOnlyList<ProtectedVertexSelection?>? protections,
            bool recordFullProfilesForFullDetail,
            Func<int, MeshContentFingerprint, (bool Hit, FaQemCountProfile? Profile)>? tryReuseOutput = null,
            Action<int, MeshContentFingerprint, FaQemCountProfile?>? onComputedOutput = null,
            bool useMeshUtility = false,
            IReadOnlyList<FaQemInputs?>? faQemInputs = null)
        {
            if (protections != null)
            {
                if (protections.Count != parameters.Count) throw new ArgumentException("Protection count does not match batch.");
                for (var i = 0; i < parameters.Count; i++) protections[i]?.Validate(parameters[i].Target, parameters[i].Mesh.vertexCount);
            }
            if (faQemInputs != null)
            {
                if (faQemInputs.Count != parameters.Count) throw new ArgumentException("FA-QEM input count does not match batch.");
                for (var i = 0; i < parameters.Count; i++) faQemInputs[i]?.Validate(parameters[i].Target, parameters[i].Mesh);
            }
            countProfiles.Clear();
            var count = parameters.Count;
            if (count == 0) return;
            foreach (var parameter in parameters) ValidateFaQemTarget(parameter.Target, parameter.Options);

            using (ListPool<Mesh>.Get(out var allMeshes))
            {
                for (var i = 0; i < count; i++) allMeshes.Add(parameters[i].Mesh);

                using var originalMeshDataArray = MeshDataHelpers.AcquireReadOnlyMeshData(allMeshes, useMeshUtility);
                var fingerprints = MeshContentFingerprint.ComputeBatch(allMeshes, originalMeshDataArray);

                var reusedOutput = new bool[count];
                var resolvedProfiles = new FaQemCountProfile?[count];
                var replayEntries = new FaQemReplayCache.Entry?[count];
                var cacheKeys = new FaQemReplayCache.Key?[count];
                var stage1MissIndices = new List<int>();
                var stage1Requests = new List<(Mesh Source, int MinimumTarget, MeshSimplifierOptions Options, BitArray? PreserveBones, ProtectedVertexSelection? Protection, FaQemInputs? Inputs)>();

                var resolvedInputs = new FaQemInputs?[count];
                for (var i = 0; i < count; i++)
                {
                    var (mesh, target, options, preserve, _) = parameters[i];
                    var protection = protections?[i];
                    var inputs = ResolveEffectiveFaQemInputs(mesh, target, in options, faQemInputs?[i], useMeshUtility);
                    resolvedInputs[i] = inputs;
                    var isFaQem = target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount;
                    var activeDeltaHash = isFaQem ? ActiveBlendShapeWeights.ComputeReplayBlendShapeDeltaHash(mesh, in options, inputs?.ActiveBlendShapes) : 0UL;

                    if (tryReuseOutput != null)
                    {
                        var reused = tryReuseOutput(i, fingerprints[i]);
                        if (reused.Hit)
                        {
                            reusedOutput[i] = true;
                            resolvedProfiles[i] = reused.Profile;
                            if (resolvedProfiles[i] == null && isFaQem)
                            {
                                var reuseKey = new FaQemReplayCache.Key(fingerprints[i], in options, preserve, protection, inputs, activeDeltaHash);
                                if (FaQemReplayCache.TryGet(reuseKey, out var cachedForReuse))
                                    resolvedProfiles[i] = cachedForReuse.Counts;
                            }
                            continue;
                        }
                    }

                    if (!isFaQem) continue;

                    var key = new FaQemReplayCache.Key(fingerprints[i], in options, preserve, protection, inputs, activeDeltaHash);
                    cacheKeys[i] = key;
                    if (FaQemReplayCache.TryGet(key, out var cached))
                    {
                        replayEntries[i] = cached;
                        resolvedProfiles[i] = cached.Counts;
                    }
                    else if (recordFullProfilesForFullDetail || (int)target.Value < originalMeshDataArray[i].GetTriangleCount())
                    {
                        stage1MissIndices.Add(i);
                        stage1Requests.Add((mesh, 0, options, preserve, protection, inputs));
                    }
                }

                // Stage 1: run FA-QEM collapse search to 0 in parallel for cache misses only.
                if (stage1Requests.Count > 0)
                {
                    var stage1Steps = new FaQemReplayStep[]?[stage1Requests.Count];
                    var stage1Profiles = MeasureFaQemCountsBatch(stage1Requests, recordReplay: true, replaySteps: stage1Steps, useMeshUtility: useMeshUtility, resolveFaQemInputs: false);
                    for (var m = 0; m < stage1MissIndices.Count; m++)
                    {
                        var idx = stage1MissIndices[m];
                        var steps = stage1Steps[m]!;
                        var profile = stage1Profiles[m];
                        FaQemReplayCache.Store(cacheKeys[idx]!, steps, profile);
                        replayEntries[idx] = new FaQemReplayCache.Entry(steps, profile);
                        resolvedProfiles[idx] = profile;
                    }
                }

                // Stage 2: replay FA-QEM steps (or run non-FA-QEM / full-detail fallback) and write output meshes in parallel.
                var workIndices = new List<int>(count);
                for (var i = 0; i < count; i++)
                {
                    if (!reusedOutput[i]) workIndices.Add(i);
                }

                if (workIndices.Count > 0)
                {
                    Allocator allocator = Unity.Collections.Allocator.TempJob;
                    var workCount = workIndices.Count;
                    var workMeshes = new List<Mesh>(workCount);
                    var workDestinations = new List<Mesh>(workCount);
                    var blendShapesList = new NativeList<BlendShapeData>[workCount];
                    var simplifiedBlendShapesList = new NativeList<BlendShapeData>[workCount];
                    var preserveBonesList = new NativeBitArray[workCount];
                    var meshSimplifiers = new MeshSimplifier[workCount];
                    var hasSimplifier = new bool[workCount];
                    var jobHandles = new JobHandle[workCount];

                    var simplifiedMeshDataArray = Mesh.AllocateWritableMeshData(workCount);
                    var applied = false;
                    var scheduledCount = 0;
                    try
                    {
                        for (var w = 0; w < workCount; w++)
                        {
                            var idx = workIndices[w];
                            var (mesh, target, options, preserve, destination) = parameters[idx];
                            workMeshes.Add(mesh);
                            workDestinations.Add(destination);

                            var originalMeshData = originalMeshDataArray[idx];
                            var blendShapes = BlendShapeData.GetMeshBlendShapes(mesh, allocator);
                            blendShapesList[w] = blendShapes;

                            var replay = replayEntries[idx];
                            ref var simplifier = ref meshSimplifiers[w];
                            simplifier = new MeshSimplifier(allocator)
                            {
                                RecordFaQemCounts = replay == null && target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount,
                                ReplayFaQem = replay != null,
                            };
                            hasSimplifier[w] = true;
                            if (replay != null && replay.Steps.Length > 0)
                            {
                                simplifier.FaQemReplaySteps.ResizeUninitialized(replay.Steps.Length);
                                NativeArray<FaQemReplayStep>.Copy(replay.Steps, simplifier.FaQemReplaySteps.AsArray());
                            }
                            simplifier.SetProtection(protections?[idx]);
                            simplifier.SetFaQemInputs(mesh, target, resolvedInputs[idx]);

                            preserveBonesList[w] = CopyPreserveBones(preserve, allocator);
                            var load = simplifier.ScheduleLoadMeshData(originalMeshData, options, preserveBonesList[w],
                                target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount);
                            var simplifiedBlendShapes = new NativeList<BlendShapeData>(allocator);
                            simplifiedBlendShapesList[w] = simplifiedBlendShapes;

                            var simplify = simplifier.ScheduleSimplify(originalMeshData, blendShapes, target, preserveBonesList[w], load);
                            var write = simplifier.ScheduleWriteMeshData(originalMeshData, blendShapes, simplifiedMeshDataArray[w], simplifiedBlendShapes, simplify);
                            jobHandles[w] = write;
                            scheduledCount = w + 1;
                        }

                        JobHandle.ScheduleBatchedJobs();
                        jobHandles.AsSpan().CombineDependencies().Complete();

                        for (var w = 0; w < workCount; w++)
                        {
                            var idx = workIndices[w];
                            if (resolvedProfiles[idx] == null && meshSimplifiers[w].RecordFaQemCounts)
                            {
                                var floor = meshSimplifiers[w].FaQemDiagnostics.IsCreated &&
                                    meshSimplifiers[w].FaQemDiagnostics.Length >= FaQemDiagnosticsLayout.Length
                                    ? meshSimplifiers[w].FaQemDiagnostics[FaQemDiagnosticsLayout.ProtectedFloorTriangleCount]
                                    : -1;
                                resolvedProfiles[idx] = new FaQemCountProfile(
                                    (int)parameters[idx].Target.Value,
                                    meshSimplifiers[w].FaQemTriangleCounts.AsArray().ToArray(),
                                    floor);
                            }
                        }

                        ApplySimplifiedMeshes(workMeshes, simplifiedMeshDataArray, simplifiedBlendShapesList, workDestinations);
                        applied = true;
                    }
                    finally
                    {
                        if (scheduledCount > 0)
                            jobHandles.AsSpan(0, scheduledCount).CombineDependencies().Complete();
                        if (!applied) simplifiedMeshDataArray.Dispose();
                        for (var w = 0; w < workCount; w++)
                        {
                            DisposeBlendShapes(simplifiedBlendShapesList[w]);
                            DisposeBlendShapes(blendShapesList[w]);
                            if (preserveBonesList[w].IsCreated) preserveBonesList[w].Dispose();
                            if (hasSimplifier[w]) meshSimplifiers[w].Dispose();
                        }
                    }

                    if (onComputedOutput != null)
                    {
                        for (var w = 0; w < workCount; w++)
                        {
                            var idx = workIndices[w];
                            onComputedOutput(idx, fingerprints[idx], resolvedProfiles[idx]);
                        }
                    }
                }

                for (var i = 0; i < count; i++) countProfiles.Add(resolvedProfiles[i]);
            }
        }
        /// <summary>
        /// Asynchronously simplifies the given <paramref name="mesh"/> and writes the result to <paramref name="destination"/>.
        /// </summary>
        /// <param name="mesh">The mesh to simplify.</param>
        /// <param name="target">The simplification target for this mesh simplification.</param>
        /// <param name="options">The options for this mesh simplification.</param>
        /// <param name="destination">The destination to write simplified mesh.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation requests. The default value is <see cref="CancellationToken.None"/>.</param>
        /// <returns>A task that represents the asynchronous mesh simplification operation.</returns>
        public static Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, Mesh destination, CancellationToken cancellationToken = default)
            => SimplifyAsync(mesh, target, options, null, destination, cancellationToken);

        /// <summary>
        /// Asynchronously simplifies the given <paramref name="mesh"/> and writes the result to <paramref name="destination"/>.
        /// </summary>
        /// <param name="mesh">The mesh to simplify.</param>
        /// <param name="target">The simplification target for this mesh simplification.</param>
        /// <param name="options">The options for this mesh simplification.</param>
        /// <param name="destination">The destination to write simplified mesh.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation requests. The default value is <see cref="CancellationToken.None"/>.</param>
        /// <returns>A task that represents the asynchronous mesh simplification operation.</returns>
        public static Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, CancellationToken cancellationToken = default)
            => SimplifyAsync(mesh, target, options, preserveBorderEdgesBoneIndices, destination, null, cancellationToken);

        /// <summary>Asynchronously simplifies a mesh with immutable source vertex protection.</summary>
        public static Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, ProtectedVertexSelection? protection, CancellationToken cancellationToken = default)
            => SimplifyAsync(mesh, target, options, preserveBorderEdgesBoneIndices, destination, null, cancellationToken, protection, useMeshUtility: false, faQemInputs: null);

        /// <summary>Asynchronously simplifies a mesh with optional vertex protection and auxiliary FA-QEM inputs.</summary>
        public static Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, ProtectedVertexSelection? protection, FaQemInputs? faQemInputs, CancellationToken cancellationToken)
            => SimplifyAsync(mesh, target, options, preserveBorderEdgesBoneIndices, destination, null, cancellationToken, protection, useMeshUtility: false, faQemInputs: faQemInputs);

        internal static Task SimplifyAsyncInternal(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, BitArray? preserveBorderEdgesBoneIndices, Mesh destination, ProtectedVertexSelection? protection, bool useMeshUtility, CancellationToken cancellationToken = default, FaQemInputs? faQemInputs = null)
            => SimplifyAsync(mesh, target, options, preserveBorderEdgesBoneIndices, destination, null, cancellationToken, protection, useMeshUtility, faQemInputs);

        private static async Task SimplifyAsync(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options,
            BitArray? preserveBorderEdgesBoneIndices, Mesh destination, FaQemReplayStep[]? replay, CancellationToken cancellationToken, ProtectedVertexSelection? protection, bool useMeshUtility = false, FaQemInputs? faQemInputs = null)
        {
            ValidateFaQemTarget(target, options);
            cancellationToken.ThrowIfCancellationRequested();
            protection?.Validate(target, mesh.vertexCount);
            faQemInputs?.Validate(target, mesh);
            Allocator allocator = Unity.Collections.Allocator.Persistent;
            using var originalMeshDataArray = MeshDataHelpers.AcquireReadOnlyMeshData(mesh, useMeshUtility);
            var originalMeshData = originalMeshDataArray[0];
            var blendShapes = BlendShapeData.GetMeshBlendShapes(mesh, allocator);
            var meshSimplifier = new MeshSimplifier(allocator);
            meshSimplifier.SetProtection(protection);
            var nativePreserveBorderEdgesBoneIndices = CopyPreserveBones(preserveBorderEdgesBoneIndices, allocator);
            var simplifiedMeshDataArray = Mesh.AllocateWritableMeshData(1);
            var simplifiedBlendShapes = new NativeList<BlendShapeData>(allocator);
            var applied = false;
            JobHandle pending = default;
            try
            {
                if (replay != null)
                {
                    meshSimplifier.ReplayFaQem = true;
                    foreach (var step in replay) meshSimplifier.FaQemReplaySteps.Add(step);
                }
                var effectiveInputs = replay != null
                    ? faQemInputs
                    : ResolveEffectiveFaQemInputs(mesh, target, in options, faQemInputs, useMeshUtility);
                meshSimplifier.SetFaQemInputs(mesh, target, effectiveInputs);

                pending = meshSimplifier.ScheduleLoadMeshData(originalMeshData, options, nativePreserveBorderEdgesBoneIndices,
                    target.Kind != MeshSimplificationTargetKind.FaQemTriangleCount);
                pending = meshSimplifier.ScheduleSimplify(originalMeshData, blendShapes, target, nativePreserveBorderEdgesBoneIndices, pending);
                pending = meshSimplifier.ScheduleWriteMeshData(originalMeshData, blendShapes, simplifiedMeshDataArray[0], simplifiedBlendShapes, pending);
                JobHandle.ScheduleBatchedJobs();
                while (!pending.IsCompleted)
                {
                    await Task.Yield();
                }
                pending.Complete();

                cancellationToken.ThrowIfCancellationRequested();
                if (mesh == null || destination == null)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                ApplySimplifiedMesh(mesh, simplifiedMeshDataArray, simplifiedBlendShapes.AsArray(), destination);
                applied = true;
            }
            finally
            {
                pending.Complete();
                if (!applied) simplifiedMeshDataArray.Dispose();
                DisposeBlendShapes(simplifiedBlendShapes);
                DisposeBlendShapes(blendShapes);
                nativePreserveBorderEdgesBoneIndices.Dispose();
                meshSimplifier.Dispose();
            }
        }

        private static void ApplySimplifiedMesh(Mesh mesh, Mesh.MeshDataArray simplifiedMeshDataArray, ReadOnlySpan<BlendShapeData> simplifiedBlendShapes, Mesh destination)
        {
            Mesh.ApplyAndDisposeWritableMeshData(simplifiedMeshDataArray, destination, MeshUpdateFlags.DontValidateIndices);
            CopyBoundsAndBindposes(mesh, destination);

            // https://github.com/RamType0/MeshiaKai.MeshSimplification/issues/23
            // Setting blend shapes on a mesh with no vertices possibly causes crash.
            if (destination.vertexCount != 0)
            {
                BlendShapeData.SetBlendShapes(destination, simplifiedBlendShapes);
            }
            else
            {
                destination.ClearBlendShapes();
            }
        }

        private static void CopyBoundsAndBindposes(Mesh source, Mesh destination)
        {
            if (source != destination)
            {
                destination.bounds = source.bounds;
#if UNITY_2023_1_OR_NEWER
                var bindposes = source.GetBindposes();
                if (bindposes.Length != 0)
                {
                    destination.SetBindposes(bindposes);
                }
#else
                var bindposes = source.bindposes;
                if (bindposes.Length != 0)
                {
                    destination.bindposes = bindposes;
                }
#endif
            }
        }

        private static void ApplySimplifiedMeshes(List<Mesh> meshes, Mesh.MeshDataArray simplifiedMeshDataArray, ReadOnlySpan<NativeList<BlendShapeData>> simplifiedBlendShapesList, List<Mesh> destinations)
        {
            Mesh.ApplyAndDisposeWritableMeshData(simplifiedMeshDataArray, destinations, MeshUpdateFlags.DontValidateIndices);
            for (int i = 0; i < meshes.Count; i++)
            {
                var mesh = meshes[i];
                var destination = destinations[i];
                var simplifiedBlendShapes = simplifiedBlendShapesList[i];
                CopyBoundsAndBindposes(mesh, destination);
                // https://github.com/RamType0/MeshiaKai.MeshSimplification/issues/23
                // Setting blend shapes on a mesh with no vertices possibly causes crash.
                if (destination.vertexCount != 0)
                {
                    BlendShapeData.SetBlendShapes(destination, simplifiedBlendShapes.AsArray());
                }
                else
                {
                    destination.ClearBlendShapes();
                }
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="MeshSimplifier"/> with the given allocator.
        /// </summary>
        /// <param name="allocator">The <see cref="AllocatorManager.AllocatorHandle"/> for this <see cref="MeshSimplifier"/>.</param>
        public MeshSimplifier(AllocatorManager.AllocatorHandle allocator)
        {
            VertexPositionBuffer = new(allocator);

            VertexNormalBuffer = new(allocator);
            VertexTangentBuffer = new(allocator);

            VertexColorBuffer = new(allocator);

            VertexTexCoord0Buffer = new(allocator);
            VertexTexCoord1Buffer = new(allocator);
            VertexTexCoord2Buffer = new(allocator);
            VertexTexCoord3Buffer = new(allocator);
            VertexTexCoord4Buffer = new(allocator);
            VertexTexCoord5Buffer = new(allocator);
            VertexTexCoord6Buffer = new(allocator);
            VertexTexCoord7Buffer = new(allocator);

            VertexBlendWeightBuffer = new(allocator);
            VertexBlendIndicesBuffer = new(allocator);

            VertexContainingSubMeshIndices = new(allocator);

            VertexErrorQuadrics = new(allocator);


            VertexVersions = new(allocator);

            Triangles = new(allocator);
            TriangleNormals = new(allocator);

            VertexMergeOpponentVertices = new(0, allocator);
            VertexContainingTriangles = new(0, allocator);

            VertexIsDiscardedBits = new(0, allocator, NativeArrayOptions.UninitializedMemory);
            VertexIsBorderEdgeBits = new(0, allocator, NativeArrayOptions.UninitializedMemory);
            TriangleIsDiscardedBits = new(0, allocator, NativeArrayOptions.UninitializedMemory);

            SmartLinks = new(0, allocator);

            VertexMerges = new(allocator);
            FaQemCollapseHistory = new(allocator);
            FaQemAffectedFaces = new(allocator);
            RecordFaQemHistory = false;
            FaQemTriangleCounts = new(allocator);
            RecordFaQemCounts = false;
            FaQemReplaySteps = new(allocator);
            RecordFaQemReplay = ReplayFaQem = false;
            HasSourceBlendShapes = false;
            SkipOutputOnlyWork = false;
            var arrayAllocator = allocator.ToAllocator;
            FaQemDiagnostics = new(FaQemDiagnosticsLayout.Length, arrayAllocator, NativeArrayOptions.ClearMemory);
            BlenderTraceLineage = new(0, arrayAllocator);
            BlenderTraceRecords = new NativeList<BlenderCollapseTraceRecord>(allocator);
            BlenderTraceState = new(0, arrayAllocator);
            BlenderTraceEnabled = false;
            Options = default;
            ProtectedVertices = new(allocator);
            ActiveBlendShapeDeltas = new(allocator);
            VertexMaxDeviation = new(allocator);
            VertexImportanceWeights = new(allocator);
            StrandGuardThreshold = PerVertexImportanceWeights.DefaultGuardThreshold;
            PoseSkinMatrices = new(allocator);
            PoseCount = 0;
            PoseBoneCount = 0;
            BlendShapeDeltaOffsets = new(allocator);
            BlendShapeDeltaEntries = new(allocator);
            BlendShapeVertexMasks = new(allocator);
            BlendShapeGuardDeltas = new(allocator);
            BlendShapeGuardShapeCount = 0;
            BlendShapeDeltaScale = 0f;
            BlendShapeMaxDeltaDeviation = 0f;
            BlendShapePenaltyStrength = 0f;
            FaQemInputsConfigured = false;

            Allocator = allocator;

        }

        /// <summary>
        /// Creates and schedules a job that will load mesh data from the <paramref name="meshData"/> into this <see cref="MeshSimplifier"/>.
        /// </summary>
        /// <param name="meshData">The mesh data to load.</param>
        /// <param name="options">The options for this mesh simplification.</param>
        /// <param name="dependency">The handle of a job which the new job will depend upon.</param>
        /// <returns>The handle of a new job that will load mesh data from the <paramref name="meshData"/> into this <see cref="MeshSimplifier"/>.</returns>
        public JobHandle ScheduleLoadMeshData(Mesh.MeshData meshData, MeshSimplifierOptions options, JobHandle dependency = default)
        {
            NativeBitArray preserveBorderEdgesBoneIndices = new(0, Allocator);
            var jobHandle = ScheduleLoadMeshData(meshData, options, preserveBorderEdgesBoneIndices, dependency);

            return preserveBorderEdgesBoneIndices.Dispose(jobHandle);
        }

        /// <summary>
         /// Creates and schedules a job that will load mesh data from the <paramref name="meshData"/> into this <see cref="MeshSimplifier"/>.
         /// </summary>
         /// <param name="meshData">The mesh data to load.</param>
         /// <param name="options">The options for this mesh simplification.</param>
         /// <param name="dependency">The handle of a job which the new job will depend upon.</param>
         /// <returns>The handle of a new job that will load mesh data from the <paramref name="meshData"/> into this <see cref="MeshSimplifier"/>.</returns>
        public JobHandle ScheduleLoadMeshData(Mesh.MeshData meshData, MeshSimplifierOptions options, NativeBitArray preserveBorderEdgesBoneIndices, JobHandle dependency = default)
        {
            FaQemInputsConfigured = false;
            return ScheduleLoadMeshData(meshData, options, preserveBorderEdgesBoneIndices, true, dependency);
        }

        // High-level FA-QEM calls know which algorithm follows. The public loader
        // still prepares every structure so callers may switch algorithms later.
        private JobHandle ScheduleLoadMeshData(Mesh.MeshData meshData, MeshSimplifierOptions options,
            NativeBitArray preserveBorderEdgesBoneIndices, bool prepareLegacyCandidates, JobHandle dependency = default)
        {
            Options = options;
            var constructVertexPositionBuffer = ScheduleCopyVertexPositionBuffer(meshData, dependency);
            var constructVertexNormalBuffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.Normal, dependency);
            var constructVertexTangentBuffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.Tangent, dependency);
            var constructVertexColorBuffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.Color, dependency);
            var constructVertexTexcoord0Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord0, dependency);
            var constructVertexTexcoord1Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord1, dependency);
            var constructVertexTexcoord2Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord2, dependency);
            var constructVertexTexcoord3Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord3, dependency);
            var constructVertexTexcoord4Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord4, dependency);
            var constructVertexTexcoord5Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord5, dependency);
            var constructVertexTexcoord6Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord6, dependency);
            var constructVertexTexcoord7Buffer = ScheduleCopyVertexAttributeBufferAsFloat4(meshData, VertexAttribute.TexCoord7, dependency);
            var constructVertexBlendWeightBuffer = ScheduleCopyVertexBlendWeightBuffer(meshData, dependency);
            var constructVertexBlendIndicesBuffer = ScheduleCopyVertexBlendIndicesBuffer(meshData, dependency);

            var collectVertexContainingSubMeshIndices = ScheduleCollectVertexContainingSubMeshIndices(meshData, dependency);
            var initializeVertexVersions = ScheduleInitializeVertexVersions(meshData, dependency);

            var constructTriangles = ScheduleCopyTriangles(meshData, dependency);

            var constructVertexContainingTrianglesAndTriangleDiscardedBits = ScheduleInitializeVertexContainingTrianglesAndTriangleIsDiscardedBits(constructTriangles);

            var constructEdges = ScheduleConstructEdges(out var edges, Triangles, constructTriangles, Allocator);

            var constructVertexIsDiscardedBits = ScheduleInitializeVertexIsDiscardedBits(meshData, dependency, constructVertexContainingTrianglesAndTriangleDiscardedBits);
            var collectSmartLinks = prepareLegacyCandidates && options.EnableSmartLink
                ? ScheduleCollectSmartLinks(
                    meshData,
                    VertexPositionBuffer,
                    VertexNormalBuffer,
                    VertexColorBuffer,
                    VertexTexCoord0Buffer,
                    VertexTexCoord1Buffer,
                    VertexTexCoord2Buffer,
                    VertexTexCoord3Buffer,
                    VertexTexCoord4Buffer,
                    VertexTexCoord5Buffer,
                    VertexTexCoord6Buffer,
                    VertexTexCoord7Buffer,
                    VertexIsDiscardedBits,
                    options,
                    SmartLinks,
                    dependency,
                    constructVertexPositionBuffer,
                    stackalloc[]
                    {
                        constructVertexNormalBuffer,
                        constructVertexColorBuffer,
                        constructVertexTexcoord0Buffer,
                        constructVertexTexcoord1Buffer,
                        constructVertexTexcoord2Buffer,
                        constructVertexTexcoord3Buffer,
                        constructVertexTexcoord4Buffer,
                        constructVertexTexcoord5Buffer,
                        constructVertexTexcoord6Buffer,
                        constructVertexTexcoord7Buffer,
                    }.CombineDependencies(),
                    constructVertexIsDiscardedBits,
                    Allocator
                    )
                : new JobHandle();


            var constructVertexIsBorderEdgeBits = ScheduleInitializeVertexIsBorderEdgeBits(meshData, edges, dependency, constructEdges);
            JobHandle constructVertexErrorQuadrics = default;
            JobHandle constructTriangleNormalsAndErrorQuadrics = default;
            JobHandle constructVertexMerges = default;
            JobHandle edgesDispose;
            JobHandle triangleErrorQuadricsDispose = default;
            JobHandle mergePairsDispose = default;
            if (prepareLegacyCandidates)
            {
                var constructMergePairs = ScheduleConstructMergePairs(out var mergePairs, edges, SmartLinks, options.EnableSmartLink, JobHandle.CombineDependencies(constructEdges, collectSmartLinks), Allocator);

                NativeList<ErrorQuadric> triangleErrorQuadrics = new(Allocator);
                constructTriangleNormalsAndErrorQuadrics = ScheduleInitializeTriangleNormalsAndTriangleErrorQuadrics(meshData, triangleErrorQuadrics, dependency, constructVertexPositionBuffer, constructTriangles);

                constructVertexErrorQuadrics = ScheduleInitializeVertexErrorQuadrics(meshData, edges, triangleErrorQuadrics, dependency, constructVertexPositionBuffer, constructTriangles, constructVertexContainingTrianglesAndTriangleDiscardedBits, constructEdges, constructTriangleNormalsAndErrorQuadrics);

                edgesDispose = edges.Dispose(JobHandle.CombineDependencies(constructMergePairs, constructVertexIsBorderEdgeBits, constructVertexErrorQuadrics));

                triangleErrorQuadricsDispose = triangleErrorQuadrics.Dispose(constructVertexErrorQuadrics);

                constructVertexMerges = ScheduleInitializeVertexMerges(mergePairs, preserveBorderEdgesBoneIndices, constructVertexPositionBuffer, constructVertexNormalBuffer, constructVertexBlendWeightBuffer, constructVertexBlendIndicesBuffer, constructVertexErrorQuadrics, constructTriangleNormalsAndErrorQuadrics, constructVertexContainingTrianglesAndTriangleDiscardedBits, constructVertexIsBorderEdgeBits, constructMergePairs);

                mergePairsDispose = mergePairs.Dispose(constructVertexMerges);
            }
            else edgesDispose = edges.Dispose(constructVertexIsBorderEdgeBits);

            return stackalloc[]
            {
                dependency,

                constructVertexPositionBuffer,

                constructVertexNormalBuffer,
                constructVertexTangentBuffer,

                constructVertexColorBuffer,

                constructVertexTexcoord0Buffer,
                constructVertexTexcoord1Buffer,
                constructVertexTexcoord2Buffer,
                constructVertexTexcoord3Buffer,
                constructVertexTexcoord4Buffer,
                constructVertexTexcoord5Buffer,
                constructVertexTexcoord6Buffer,
                constructVertexTexcoord7Buffer,

                constructVertexBlendWeightBuffer,
                constructVertexBlendIndicesBuffer,

                collectVertexContainingSubMeshIndices,

                initializeVertexVersions,

                constructVertexErrorQuadrics,

                constructTriangles,
                constructTriangleNormalsAndErrorQuadrics,

                constructVertexContainingTrianglesAndTriangleDiscardedBits,

                constructVertexIsDiscardedBits,
                constructVertexIsBorderEdgeBits,

                collectSmartLinks,
                constructVertexMerges,
                edgesDispose,
                triangleErrorQuadricsDispose,
                mergePairsDispose,

            }.CombineDependencies();

        }
        void ValidateLowLevelScheduleSimplifySupport(MeshSimplificationTarget target)
        {
            ValidateFaQemTarget(target, Options);
            if (target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
                !Options.AllowUnsafeGeometry &&
                Options.FaQem.Effective.PreserveFacialBlendShapes &&
                !FaQemInputsConfigured)
            {
                throw new NotSupportedException(
                    "FaQemOptions.PreserveFacialBlendShapes requires resolved FaQemInputs. Use the high-level MeshSimplifier.Simplify, SimplifyAsync, SimplifyBatch, or SimplifyWithReport APIs instead of low-level ScheduleSimplify.");
            }
        }

        /// <summary>
        /// Creates and schedules a job that will simplify the mesh data.
        /// </summary>
        /// <param name="meshData">The mesh data to simplify. It must be the same with the mesh which was passed to <see cref="ScheduleLoadMeshData(Mesh.MeshData, MeshSimplifierOptions, JobHandle)"/>.</param>
        /// <param name="blendShapes">The blend shapes of the <paramref name="meshData"/>.</param>
        /// <param name="target">The simplification target for this mesh simplification.</param>
        /// <param name="dependency">The handle of a job which the new job will depend upon.</param>
        /// <returns>The handle of the new job.</returns>
        /// <remarks>
        /// After you call <see cref="ScheduleLoadMeshData(Mesh.MeshData, MeshSimplifierOptions, JobHandle)"/>, you can call this method repeatedly to incrementally simplify the same mesh data with different targets.
        /// Auxiliary FA-QEM inputs and <see cref="FaQemOptions.PreserveFacialBlendShapes"/> require resolved mesh blendshape metadata; use the high-level <see cref="Simplify(Mesh, MeshSimplificationTarget, MeshSimplifierOptions, Mesh)"/>, <see cref="SimplifyAsync(Mesh, MeshSimplificationTarget, MeshSimplifierOptions, Mesh, CancellationToken)"/>, <c>SimplifyBatch</c>, or <see cref="SimplifyWithReport(Mesh, MeshSimplificationTarget, MeshSimplifierOptions, Mesh)"/> APIs instead.
        /// </remarks>
        public JobHandle ScheduleSimplify(Mesh.MeshData meshData, NativeList<BlendShapeData> blendShapes, MeshSimplificationTarget target, JobHandle dependency)
        {
            ValidateLowLevelScheduleSimplifySupport(target);
            NativeBitArray preserveBorderEdgesBoneIndices = new(0, Allocator);
            var jobHandle = ScheduleSimplify(meshData, blendShapes, target, preserveBorderEdgesBoneIndices, dependency);

            return preserveBorderEdgesBoneIndices.Dispose(jobHandle);
        }/// <summary>
         /// Creates and schedules a job that will simplify the mesh data.
         /// </summary>
         /// <param name="meshData">The mesh data to simplify. It must be the same with the mesh which was passed to <see cref="ScheduleLoadMeshData(Mesh.MeshData, MeshSimplifierOptions, JobHandle)"/>.</param>
         /// <param name="blendShapes">The blend shapes of the <paramref name="meshData"/>.</param>
         /// <param name="target">The simplification target for this mesh simplification.</param>
         /// <param name="dependency">The handle of a job which the new job will depend upon.</param>
         /// <returns>The handle of the new job.</returns>
         /// <remarks>
         /// After you call <see cref="ScheduleLoadMeshData(Mesh.MeshData, MeshSimplifierOptions, JobHandle)"/>, you can call this method repeatedly to incrementally simplify the same mesh data with different targets.
         /// Auxiliary FA-QEM inputs and <see cref="FaQemOptions.PreserveFacialBlendShapes"/> require resolved mesh blendshape metadata; use the high-level <see cref="Simplify(Mesh, MeshSimplificationTarget, MeshSimplifierOptions, Mesh)"/>, <see cref="SimplifyAsync(Mesh, MeshSimplificationTarget, MeshSimplifierOptions, Mesh, CancellationToken)"/>, <c>SimplifyBatch</c>, or <see cref="SimplifyWithReport(Mesh, MeshSimplificationTarget, MeshSimplifierOptions, Mesh)"/> APIs instead.
         /// </remarks>
        public JobHandle ScheduleSimplify(Mesh.MeshData meshData, NativeList<BlendShapeData> blendShapes, MeshSimplificationTarget target, NativeBitArray preserveBorderEdgesBoneIndices, JobHandle dependency)
        {
            ValidateLowLevelScheduleSimplifySupport(target);
            NativeArray<int> uvLoopDiagnostics = new(
                UvLoopDissolveDiagnostics.Length,
                Allocator.ToAllocator,
                NativeArrayOptions.ClearMemory);
            var simplify = ScheduleSimplifyWithDiagnostics(
                meshData,
                blendShapes,
                target,
                preserveBorderEdgesBoneIndices,
                uvLoopDiagnostics,
                dependency);
            return uvLoopDiagnostics.Dispose(simplify);
        }

        JobHandle ScheduleSimplifyWithDiagnostics(
            Mesh.MeshData meshData,
            NativeList<BlendShapeData> blendShapes,
            MeshSimplificationTarget target,
            NativeBitArray preserveBorderEdgesBoneIndices,
            NativeArray<int> uvLoopDiagnostics,
            JobHandle dependency)
        {
            var arrayAllocator = Allocator.ToAllocator;
            if (target.Kind != MeshSimplificationTargetKind.UvLoopDissolveTriangleCount || Options.AllowUnsafeGeometry)
            {
                NativeArray<int> noMappings = new(0, arrayAllocator);
                var simplify = CreateSimplifyJob(
                    meshData,
                    blendShapes,
                    target,
                    preserveBorderEdgesBoneIndices,
                    noMappings,
                    uvLoopDiagnostics,
                    allowUvLoopFallback: true).Schedule(dependency);
                return noMappings.Dispose(simplify);
            }

            var simplifyDependency = dependency;
            for (var pass = 0; pass < MaxUvLoopDissolvePasses; pass++)
            {
                NativeArray<int> uvLoopSourceToTarget = new(
                    meshData.vertexCount,
                    arrayAllocator,
                    NativeArrayOptions.UninitializedMemory);
                var reconstruct = new UvLoopDissolveJob
                {
                    Mesh = meshData,
                    VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                    VertexNormalBuffer = VertexNormalBuffer.AsDeferredJobArray(),
                    VertexTexCoord0Buffer = VertexTexCoord0Buffer.AsDeferredJobArray(),
                    VertexBlendWeightBuffer = VertexBlendWeightBuffer.AsDeferredJobArray(),
                    VertexBlendIndicesBuffer = VertexBlendIndicesBuffer.AsDeferredJobArray(),
                    Triangles = Triangles.AsDeferredJobArray(),
                    TriangleNormals = TriangleNormals.AsDeferredJobArray(),
                    VertexContainingTriangles = VertexContainingTriangles,
                    VertexMergeOpponentVertices = VertexMergeOpponentVertices,
                    DiscardedTriangle = TriangleIsDiscardedBits,
                    DiscardedVertex = VertexIsDiscardedBits,
                    SourceToTarget = uvLoopSourceToTarget,
                    Diagnostics = uvLoopDiagnostics,
                    TargetTriangleCount = math.max(0, (int)target.Value),
                }.Schedule(simplifyDependency);

                var applyLoopDissolve = CreateSimplifyJob(
                    meshData,
                    blendShapes,
                    target,
                    preserveBorderEdgesBoneIndices,
                    uvLoopSourceToTarget,
                    uvLoopDiagnostics,
                    allowUvLoopFallback: false).Schedule(reconstruct);
                simplifyDependency = uvLoopSourceToTarget.Dispose(applyLoopDissolve);
            }

            NativeArray<int> finalMappings = new(0, arrayAllocator);
            var applyFallback = CreateSimplifyJob(
                meshData,
                blendShapes,
                target,
                preserveBorderEdgesBoneIndices,
                finalMappings,
                uvLoopDiagnostics,
                allowUvLoopFallback: true).Schedule(simplifyDependency);
            return finalMappings.Dispose(applyFallback);
        }

        SimplifyJob CreateSimplifyJob(
            Mesh.MeshData meshData,
            NativeList<BlendShapeData> blendShapes,
            MeshSimplificationTarget target,
            NativeBitArray preserveBorderEdgesBoneIndices,
            NativeArray<int> uvLoopSourceToTarget,
            NativeArray<int> uvLoopDiagnostics,
            bool allowUvLoopFallback)
        {
            return new SimplifyJob
            {
                Mesh = meshData,
                SimplificationTarget = target,
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                VertexNormalBuffer = VertexNormalBuffer.AsDeferredJobArray(),
                VertexTangentBuffer = VertexTangentBuffer.AsDeferredJobArray(),
                VertexColorBuffer = VertexColorBuffer.AsDeferredJobArray(),
                VertexTexCoord0Buffer = VertexTexCoord0Buffer.AsDeferredJobArray(),
                VertexTexCoord1Buffer = VertexTexCoord1Buffer.AsDeferredJobArray(),
                VertexTexCoord2Buffer = VertexTexCoord2Buffer.AsDeferredJobArray(),
                VertexTexCoord3Buffer = VertexTexCoord3Buffer.AsDeferredJobArray(),
                VertexTexCoord4Buffer = VertexTexCoord4Buffer.AsDeferredJobArray(),
                VertexTexCoord5Buffer = VertexTexCoord5Buffer.AsDeferredJobArray(),
                VertexTexCoord6Buffer = VertexTexCoord6Buffer.AsDeferredJobArray(),
                VertexTexCoord7Buffer = VertexTexCoord7Buffer.AsDeferredJobArray(),
                BlendShapes = blendShapes,
                VertexBlendWeightBuffer = VertexBlendWeightBuffer.AsDeferredJobArray(),
                VertexBlendIndicesBuffer = VertexBlendIndicesBuffer.AsDeferredJobArray(),
                VertexContainingSubMeshIndices = VertexContainingSubMeshIndices.AsDeferredJobArray(),
                VertexVersions = VertexVersions.AsDeferredJobArray(),
                Triangles = Triangles.AsDeferredJobArray(),
                TriangleNormals = TriangleNormals.AsDeferredJobArray(),
                VertexContainingTriangles = VertexContainingTriangles,
                VertexErrorQuadrics = VertexErrorQuadrics.AsDeferredJobArray(),
                VertexMergeOpponentVertices = VertexMergeOpponentVertices,
                DiscardedTriangle = TriangleIsDiscardedBits,
                DiscardedVertex = VertexIsDiscardedBits,
                VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
                Options = Options,
                ProtectedVertices = ProtectedVertices.AsArray(),
                ActiveBlendShapeDeltas = ActiveBlendShapeDeltas.AsArray(),
                VertexMaxDeviation = VertexMaxDeviation.AsArray(),
                VertexImportanceWeights = VertexImportanceWeights.AsArray(),
                StrandGuardThreshold = StrandGuardThreshold,
                PoseSkinMatrices = PoseSkinMatrices.AsArray(),
                PoseCount = PoseCount,
                PoseBoneCount = PoseBoneCount,
                BlendShapeDeltaOffsets = BlendShapeDeltaOffsets.AsArray(),
                BlendShapeDeltaEntries = BlendShapeDeltaEntries.AsArray(),
                BlendShapeVertexMasks = BlendShapeVertexMasks.AsArray(),
                BlendShapeGuardDeltas = BlendShapeGuardDeltas.AsArray(),
                BlendShapeGuardShapeCount = BlendShapeGuardShapeCount,
                BlendShapeDeltaScale = BlendShapeDeltaScale,
                BlendShapeMaxDeltaDeviation = BlendShapeMaxDeltaDeviation,
                BlendShapePenaltyStrength = BlendShapePenaltyStrength,
                VertexMerges = VertexMerges,
                FaQemCollapseHistory = FaQemCollapseHistory,
                FaQemAffectedFaces = FaQemAffectedFaces,
                RecordFaQemHistory = RecordFaQemHistory,
                FaQemTriangleCounts = FaQemTriangleCounts,
                RecordFaQemCounts = RecordFaQemCounts,
                FaQemReplaySteps = FaQemReplaySteps,
                FaQemDiagnostics = FaQemDiagnostics,
                RecordFaQemReplay = RecordFaQemReplay,
                ReplayFaQem = ReplayFaQem,
                HasSourceBlendShapes = HasSourceBlendShapes,
                SkipOutputOnlyWork = SkipOutputOnlyWork,
                UseDirectBoundaryAreaCost = ForceDirectBoundaryAreaCostForTests,
                BlenderTraceLineage = BlenderTraceLineage,
                BlenderTraceRecords = BlenderTraceRecords,
                BlenderTraceState = BlenderTraceState,
                BlenderTraceEnabled = BlenderTraceEnabled,
                PreserveBorderEdgesBoneIndices = preserveBorderEdgesBoneIndices,
                SmartLinks = SmartLinks,
                UvLoopSourceToTarget = uvLoopSourceToTarget,
                UvLoopDiagnostics = uvLoopDiagnostics,
                AllowUvLoopFallback = allowUvLoopFallback,
            };
        }


        /// <summary>
        /// Creates and schedules a job that will simplify the mesh data..
        /// </summary>
        /// <param name="meshData">The original mesh data.</param>
        /// <param name="blendShapes">The blend shapes of the <paramref name="meshData"/>.</param>
        /// <param name="destinationMeshData">The destination to write simplified mesh data.</param>
        /// <param name="destinationBlendShapes">The destination to write simplified blend shapes.</param>
        /// <param name="dependency">The handle of a job which the new job will depend upon.</param>
        /// <returns>The handle of the new job.</returns>
        /// <remarks>
        /// After you call <see cref="ScheduleLoadMeshData(Mesh.MeshData, MeshSimplifierOptions, JobHandle)"/>, you can call this method repeatedly to incrementally simplify the same mesh data with different targets.
        /// </remarks>
        public JobHandle ScheduleWriteMeshData(Mesh.MeshData meshData, NativeList<BlendShapeData> blendShapes, Mesh.MeshData destinationMeshData, NativeList<BlendShapeData> destinationBlendShapes, JobHandle dependency)
        {
            return new WriteToMeshDataJob
            {
                SourceMesh = meshData,
                DestinationMesh = destinationMeshData,
                DestinationBlendShapes = destinationBlendShapes,
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                VertexNormalBuffer = VertexNormalBuffer.AsDeferredJobArray(),
                VertexTangentBuffer = VertexTangentBuffer.AsDeferredJobArray(),
                VertexColorBuffer = VertexColorBuffer.AsDeferredJobArray(),
                VertexTexCoord0Buffer = VertexTexCoord0Buffer.AsDeferredJobArray(),
                VertexTexCoord1Buffer = VertexTexCoord1Buffer.AsDeferredJobArray(),
                VertexTexCoord2Buffer = VertexTexCoord2Buffer.AsDeferredJobArray(),
                VertexTexCoord3Buffer = VertexTexCoord3Buffer.AsDeferredJobArray(),
                VertexTexCoord4Buffer = VertexTexCoord4Buffer.AsDeferredJobArray(),
                VertexTexCoord5Buffer = VertexTexCoord5Buffer.AsDeferredJobArray(),
                VertexTexCoord6Buffer = VertexTexCoord6Buffer.AsDeferredJobArray(),
                VertexTexCoord7Buffer = VertexTexCoord7Buffer.AsDeferredJobArray(),
                BlendShapes = blendShapes,
                VertexBlendWeightBuffer = VertexBlendWeightBuffer.AsDeferredJobArray(),
                VertexBlendIndicesBuffer = VertexBlendIndicesBuffer.AsDeferredJobArray(),
                VertexContainingSubMeshIndices = VertexContainingSubMeshIndices.AsDeferredJobArray(),
                Triangles = Triangles.AsDeferredJobArray(),
                DiscardedTriangle = TriangleIsDiscardedBits,
                DiscardedVertex = VertexIsDiscardedBits,
                Allocator = Allocator,
            }.Schedule(dependency);
        }
        /// <summary>
        /// Creates and schedules a job that will dispose this <see cref="MeshSimplifier"/>.
        /// </summary>
        /// <param name="inputDeps">The handle of a job which the new job will depend upon.</param>
        /// <returns>The handle of a new job that will dispose this <see cref="MeshSimplifier"/>. The new job depends upon <paramref name="inputDeps"/>.</returns>
        public JobHandle Dispose(JobHandle inputDeps)
        {
            return stackalloc[]
            {
                VertexPositionBuffer.Dispose(inputDeps),
                VertexNormalBuffer.Dispose(inputDeps),
                VertexTangentBuffer.Dispose(inputDeps),
                VertexColorBuffer.Dispose(inputDeps),
                VertexTexCoord0Buffer.Dispose(inputDeps),
                VertexTexCoord1Buffer.Dispose(inputDeps),
                VertexTexCoord2Buffer.Dispose(inputDeps),
                VertexTexCoord3Buffer.Dispose(inputDeps),
                VertexTexCoord4Buffer.Dispose(inputDeps),
                VertexTexCoord5Buffer.Dispose(inputDeps),

                VertexTexCoord6Buffer.Dispose(inputDeps),
                VertexTexCoord7Buffer.Dispose(inputDeps),

                VertexBlendWeightBuffer.Dispose(inputDeps),
                VertexBlendIndicesBuffer.Dispose(inputDeps),

                VertexContainingSubMeshIndices.Dispose(inputDeps),

                VertexErrorQuadrics.Dispose(inputDeps),
                VertexVersions.Dispose(inputDeps),
                Triangles.Dispose(inputDeps),
                TriangleNormals.Dispose(inputDeps),
                VertexMergeOpponentVertices.Dispose(inputDeps),
                VertexContainingTriangles.Dispose(inputDeps),
                VertexIsDiscardedBits.Dispose(inputDeps),

                VertexIsBorderEdgeBits.Dispose(inputDeps),
                TriangleIsDiscardedBits.Dispose (inputDeps),
                SmartLinks.Dispose(inputDeps),
                VertexMerges.Dispose(inputDeps),
                FaQemCollapseHistory.Dispose(inputDeps),
                FaQemAffectedFaces.Dispose(inputDeps),
                FaQemTriangleCounts.Dispose(inputDeps),
                FaQemReplaySteps.Dispose(inputDeps),
                FaQemDiagnostics.IsCreated ? FaQemDiagnostics.Dispose(inputDeps) : inputDeps,
                ProtectedVertices.Dispose(inputDeps),
                ActiveBlendShapeDeltas.Dispose(inputDeps),
                VertexMaxDeviation.Dispose(inputDeps),
                VertexImportanceWeights.Dispose(inputDeps),
                PoseSkinMatrices.Dispose(inputDeps),
                BlendShapeDeltaOffsets.Dispose(inputDeps),
                BlendShapeDeltaEntries.Dispose(inputDeps),
                BlendShapeVertexMasks.Dispose(inputDeps),
                BlendShapeGuardDeltas.Dispose(inputDeps),
                BlenderTraceLineage.IsCreated ? BlenderTraceLineage.Dispose(inputDeps) : inputDeps,
                BlenderTraceRecords.IsCreated ? BlenderTraceRecords.Dispose(inputDeps) : inputDeps,
                BlenderTraceState.IsCreated ? BlenderTraceState.Dispose(inputDeps) : inputDeps,
            }.CombineDependencies();
        }
        /// <summary>
        /// Disposes this <see cref="MeshSimplifier"/> and releases all its resources.
        /// </summary>
        public void Dispose()
        {
            VertexPositionBuffer.Dispose();
            VertexNormalBuffer.Dispose();
            VertexTangentBuffer.Dispose();
            VertexColorBuffer.Dispose();
            VertexTexCoord0Buffer.Dispose();
            VertexTexCoord1Buffer.Dispose();
            VertexTexCoord2Buffer.Dispose();
            VertexTexCoord3Buffer.Dispose();
            VertexTexCoord4Buffer.Dispose();
            VertexTexCoord5Buffer.Dispose();

            VertexTexCoord6Buffer.Dispose();
            VertexTexCoord7Buffer.Dispose();

            VertexBlendWeightBuffer.Dispose();
            VertexBlendIndicesBuffer.Dispose();

            VertexContainingSubMeshIndices.Dispose();

            VertexErrorQuadrics.Dispose();
            VertexVersions.Dispose();
            Triangles.Dispose();
            TriangleNormals.Dispose();
            VertexMergeOpponentVertices.Dispose();
            VertexContainingTriangles.Dispose();
            VertexIsDiscardedBits.Dispose();

            VertexIsBorderEdgeBits.Dispose();
            TriangleIsDiscardedBits.Dispose();
            SmartLinks.Dispose();
            VertexMerges.Dispose();
            FaQemCollapseHistory.Dispose();
            FaQemAffectedFaces.Dispose();
            FaQemTriangleCounts.Dispose();
            FaQemReplaySteps.Dispose();
            if (FaQemDiagnostics.IsCreated) FaQemDiagnostics.Dispose();
            ProtectedVertices.Dispose();
            ActiveBlendShapeDeltas.Dispose();
            VertexMaxDeviation.Dispose();
            VertexImportanceWeights.Dispose();
            PoseSkinMatrices.Dispose();
            BlendShapeDeltaOffsets.Dispose();
            BlendShapeDeltaEntries.Dispose();
            BlendShapeVertexMasks.Dispose();
            BlendShapeGuardDeltas.Dispose();
            if (BlenderTraceLineage.IsCreated) BlenderTraceLineage.Dispose();
            if (BlenderTraceRecords.IsCreated) BlenderTraceRecords.Dispose();
            if (BlenderTraceState.IsCreated) BlenderTraceState.Dispose();
        }


        JobHandle ScheduleCopyVertexPositionBuffer(Mesh.MeshData meshData, JobHandle meshDependency)
        {
            return new CopyVertexPositionBufferJob
            {
                Mesh = meshData,
                VertexPositionBuffer = VertexPositionBuffer,
            }.Schedule(meshDependency);
        }
        JobHandle ScheduleCopyVertexAttributeBufferAsFloat4(Mesh.MeshData meshData, VertexAttribute vertexAttribute, JobHandle meshDependency)
        {
            var targetBuffer = vertexAttribute switch
            {
                VertexAttribute.Normal => VertexNormalBuffer,
                VertexAttribute.Tangent => VertexTangentBuffer,
                VertexAttribute.Color => VertexColorBuffer,
                VertexAttribute.TexCoord0 => VertexTexCoord0Buffer,
                VertexAttribute.TexCoord1 => VertexTexCoord1Buffer,
                VertexAttribute.TexCoord2 => VertexTexCoord2Buffer,
                VertexAttribute.TexCoord3 => VertexTexCoord3Buffer,
                VertexAttribute.TexCoord4 => VertexTexCoord4Buffer,
                VertexAttribute.TexCoord5 => VertexTexCoord5Buffer,
                VertexAttribute.TexCoord6 => VertexTexCoord6Buffer,
                VertexAttribute.TexCoord7 => VertexTexCoord7Buffer,
                _ => throw new ArgumentOutOfRangeException(nameof(vertexAttribute)),
            };
            return new CopyVertexAttributeBufferAsFloat4Job
            {
                Mesh = meshData,
                VertexAttribute = vertexAttribute,
                VertexAttributeBuffer = targetBuffer,
            }.Schedule(meshDependency);
        }
        JobHandle ScheduleCopyVertexBlendWeightBuffer(Mesh.MeshData meshData, JobHandle meshDependency)
        {
            return new CopyVertexBlendWeightBufferJob
            {
                Mesh = meshData,
                VertexBlendWeightBuffer = VertexBlendWeightBuffer,
            }.Schedule(meshDependency);
        }
        JobHandle ScheduleCopyVertexBlendIndicesBuffer(Mesh.MeshData meshData, JobHandle meshDependency)
        {
            return new CopyVertexBlendIndicesBufferJob
            {
                Mesh = meshData,
                VertexBlendIndicesBuffer = VertexBlendIndicesBuffer,
            }.Schedule(meshDependency);
        }
        JobHandle ScheduleCollectVertexContainingSubMeshIndices(Mesh.MeshData mesh, JobHandle meshDependency)
        {
            return new CollectVertexContainingSubMeshIndicesJob
            {
                Mesh = mesh,
                VertexContainingSubMeshIndices = VertexContainingSubMeshIndices,
            }.Schedule(meshDependency);
        }

        JobHandle ScheduleInitializeVertexVersions(Mesh.MeshData mesh, JobHandle meshDependency)
        {
            return new InitializeVertexListJob<int>
            {
                MeshData = mesh,
                Buffer = VertexVersions,
                Options = NativeArrayOptions.ClearMemory,
            }.Schedule(meshDependency);
        }

        JobHandle ScheduleCopyTriangles(Mesh.MeshData mesh, JobHandle meshDependency)
        {
            return new CopyTrianglesJob
            {
                Mesh = mesh,
                Triangles = Triangles,
            }.Schedule(meshDependency);
        }
        JobHandle ScheduleInitializeVertexContainingTrianglesAndTriangleIsDiscardedBits(JobHandle trianglesDependency)
        {
            return new CollectVertexContainingTrianglesAndMarkInvalidTrianglesJob
            {
                Triangles = Triangles.AsDeferredJobArray(),
                VertexContainingTriangles = VertexContainingTriangles,
                TriangleIsDiscardedBits = TriangleIsDiscardedBits,
            }.Schedule(trianglesDependency);
        }
        static JobHandle ScheduleConstructEdges(out NativeHashSet<int2> edges, NativeList<int3> triangles, JobHandle dependency, AllocatorManager.AllocatorHandle allocator)
        {
            edges = new(0, allocator);
            return new CollectEdgesJob
            {
                Triangles = triangles.AsDeferredJobArray(),
                Edges = edges,
            }.Schedule(dependency);
        }
        JobHandle ScheduleInitializeVertexIsDiscardedBits(
            Mesh.MeshData mesh,
            JobHandle meshDependency,
            JobHandle vertexContainingTrianglesDependency)
        {
            return new FindNonReferencedVerticesJob
            {
                Mesh = mesh,
                VertexContainingTriangles = VertexContainingTriangles,
                VertexIsDiscardedBits = VertexIsDiscardedBits,
            }.Schedule(JobHandle.CombineDependencies(meshDependency, vertexContainingTrianglesDependency));
        }
        static JobHandle ScheduleCollectSmartLinks(
            Mesh.MeshData mesh,

            NativeList<float3> vertexPositionBuffer,
            NativeList<float4> vertexNormalBuffer,
            NativeList<float4> vertexColorBuffer,
            NativeList<float4> vertexTexcoord0Buffer,
            NativeList<float4> vertexTexcoord1Buffer,
            NativeList<float4> vertexTexcoord2Buffer,
            NativeList<float4> vertexTexcoord3Buffer,
            NativeList<float4> vertexTexcoord4Buffer,
            NativeList<float4> vertexTexcoord5Buffer,
            NativeList<float4> vertexTexcoord6Buffer,
            NativeList<float4> vertexTexcoord7Buffer,
            NativeBitArray vertexIsDiscardedBits,
            MeshSimplifierOptions options,
            NativeHashSet<int2> smartLinks,
            JobHandle meshDependency,
            JobHandle vertexPositionBufferDependency,
            JobHandle otherVertexAttributeBufferDependency,
            JobHandle vertexIsDiscardedBitsDependency,
            AllocatorManager.AllocatorHandle allocator
            )
        {

            NativeList<UnsafeList<int2>> subMeshSmartLinkLists = new(allocator);
            var initializeSubMeshSmartLinkLists = new InitializeSubMeshListJob<UnsafeList<int2>>
            {
                MeshData = mesh,
                Options = NativeArrayOptions.UninitializedMemory,
                Buffer = subMeshSmartLinkLists,
            }.Schedule(meshDependency);
            var collectNeighborVertexPairs = new CollectNeighborVertexPairsJob
            {
                Mesh = mesh,
                VertexPositionBuffer = vertexPositionBuffer.AsDeferredJobArray(),
                VertexIsDiscardedBits = vertexIsDiscardedBits,
                VertexLinkDistance = options.VertexLinkDistance,
                SubMeshSmartLinkListAllocator = allocator,
                SubMeshSmartLinkLists = subMeshSmartLinkLists.AsDeferredJobArray(),
            }.Schedule(subMeshSmartLinkLists, 1, JobHandle.CombineDependencies(initializeSubMeshSmartLinkLists, vertexPositionBufferDependency, vertexIsDiscardedBitsDependency));
            var removeHighCostSmartLinks = new RemoveHighCostSmartLinksJob
            {
                VertexNormalBuffer = vertexNormalBuffer.AsDeferredJobArray(),
                VertexColorBuffer = vertexColorBuffer.AsDeferredJobArray(),
                VertexTexCoord0Buffer = vertexTexcoord0Buffer.AsDeferredJobArray(),
                VertexTexCoord1Buffer = vertexTexcoord1Buffer.AsDeferredJobArray(),
                VertexTexCoord2Buffer = vertexTexcoord2Buffer.AsDeferredJobArray(),
                VertexTexCoord3Buffer = vertexTexcoord3Buffer.AsDeferredJobArray(),
                VertexTexCoord4Buffer = vertexTexcoord4Buffer.AsDeferredJobArray(),
                VertexTexCoord5Buffer = vertexTexcoord5Buffer.AsDeferredJobArray(),
                VertexTexCoord6Buffer = vertexTexcoord6Buffer.AsDeferredJobArray(),
                VertexTexCoord7Buffer = vertexTexcoord7Buffer.AsDeferredJobArray(),

                VertexLinkMinNormalDot = options.VertexLinkMinNormalDot,
                VertexLinkColorDistance = options.VertexLinkColorDistance,
                VertexLinkUvDistance = options.VertexLinkUvDistance,
                SubMeshSmartLinkLists = subMeshSmartLinkLists.AsDeferredJobArray(),
            }.Schedule(subMeshSmartLinkLists, 1, JobHandle.CombineDependencies(collectNeighborVertexPairs, otherVertexAttributeBufferDependency));

            var collectSmartLinks = new CollectSmartLinksJob
            {
                SubMeshSmartLinkLists = subMeshSmartLinkLists.AsDeferredJobArray(),
                SmartLinks = smartLinks,
            }.Schedule(removeHighCostSmartLinks);
            return subMeshSmartLinkLists.Dispose(collectSmartLinks);
        }
        static JobHandle ScheduleConstructMergePairs(out NativeList<int2> mergePairs, NativeHashSet<int2> edges, NativeHashSet<int2> smartLinks, bool useSmartLinks, JobHandle dependency, AllocatorManager.AllocatorHandle allocator)
        {
            mergePairs = new(allocator);
            return new CollectMergePairsJob
            {
                Edges = edges,
                SmartLinks = smartLinks,
                UseSmartLinks = useSmartLinks,
                MergePairs = mergePairs,
            }.Schedule(dependency);
        }

        JobHandle ScheduleInitializeVertexIsBorderEdgeBits(Mesh.MeshData mesh, NativeHashSet<int2> edges, JobHandle meshDependency, JobHandle edgesDependency)
        {
            return new MarkBorderEdgeVerticesJob
            {
                Mesh = mesh,
                Edges = edges,
                VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
            }.Schedule(JobHandle.CombineDependencies(meshDependency, edgesDependency));
        }


        JobHandle ScheduleInitializeTriangleNormalsAndTriangleErrorQuadrics(
            Mesh.MeshData mesh,
            NativeList<ErrorQuadric> triangleErrorQuadrics,
            JobHandle meshDependency,
            JobHandle vertexPositionBufferDependency,
            JobHandle trianglesDependency)
        {

            var initializeTriangleNormalsJob = new InitializeTriangleListJob<float3>
            {
                MeshData = mesh,
                Options = NativeArrayOptions.UninitializedMemory,
                Buffer = TriangleNormals,
            }.Schedule(meshDependency);

            var initializeTriangleErrorQuadricsJob = new InitializeTriangleListJob<ErrorQuadric>
            {
                MeshData = mesh,
                Options = NativeArrayOptions.UninitializedMemory,
                Buffer = triangleErrorQuadrics,
            }.Schedule(meshDependency);

            var computeTriangleNormalsAndErrorQuadrics = new ComputeTriangleNormalsAndErrorQuadricsJob
            {
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                Triangles = Triangles.AsDeferredJobArray(),
                TriangleNormals = TriangleNormals.AsDeferredJobArray(),
                TriangleErrorQuadrics = triangleErrorQuadrics.AsDeferredJobArray(),
            }.Schedule(
                Triangles,
            JobsUtility.CacheLineSize,
            stackalloc[]
            {
                vertexPositionBufferDependency,
                trianglesDependency,
                initializeTriangleNormalsJob,
                initializeTriangleErrorQuadricsJob,
            }.CombineDependencies());

            return computeTriangleNormalsAndErrorQuadrics;
        }

        JobHandle ScheduleInitializeVertexErrorQuadrics(
            Mesh.MeshData mesh,
            NativeHashSet<int2> edges,
            NativeList<ErrorQuadric> triangleErrorQuadrics,
            JobHandle meshDependency,
            JobHandle vertexPositionBufferDependency,
            JobHandle trianglesDependency,
            JobHandle vertexContainingTrianglesDependency,
            JobHandle edgesDependency,
            JobHandle triangleErrorQuadricsDependency)
        {

            var initializeVertexErrorQuadricsJob = new InitializeVertexListJob<ErrorQuadric>
            {
                MeshData = mesh,
                Options = NativeArrayOptions.UninitializedMemory,
                Buffer = VertexErrorQuadrics,
            }.Schedule(meshDependency);

            var computeVertexErrorQuadricsJob = new ComputeVertexErrorQuadricsJob
            {
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                Triangles = Triangles.AsDeferredJobArray(),
                VertexContainingTriangles = VertexContainingTriangles,
                Edges = edges,
                TriangleErrorQuadrics = triangleErrorQuadrics.AsDeferredJobArray(),
                VertexErrorQuadrics = VertexErrorQuadrics.AsDeferredJobArray(),
            }.Schedule(VertexErrorQuadrics, JobsUtility.CacheLineSize,
            stackalloc[]
            {
                vertexPositionBufferDependency,
                trianglesDependency,
                vertexContainingTrianglesDependency,
                edgesDependency,
                triangleErrorQuadricsDependency,
                initializeVertexErrorQuadricsJob,
            }.CombineDependencies());

            return computeVertexErrorQuadricsJob;
        }
        JobHandle ScheduleInitializeVertexMerges(
            NativeList<int2> edges,
            NativeBitArray preserveBorderEdgesBoneIndices,
            JobHandle vertexPositionBufferDependency,
            JobHandle vertexNormalBufferDependency,
            JobHandle vertexBlendWeightBufferDependency,
            JobHandle vertexBlendIndicesBufferDependency,
            JobHandle vertexErrorQuadricsDependency,
            JobHandle triangleNormalsDependency,
            JobHandle vertexContainingTrianglesDependency,
            JobHandle vertexIsBorderEdgeBitsDependency,
            JobHandle edgesDependency)
        {
            NativeList<VertexMerge> unorderedDirtyVertexMerges = new(Allocator);
            var initializeVertexMergesJob = new InitializeUnorderedDirtyVertexMergesJob
            {
                Edges = edges.AsDeferredJobArray(),
                UnorderedDirtyVertexMerges = unorderedDirtyVertexMerges,
            }.Schedule(edgesDependency);

            var computeMergesJob = new ComputeMergesJob
            {
                VertexPositionBuffer = VertexPositionBuffer.AsDeferredJobArray(),
                VertexNormalBuffer = VertexNormalBuffer.AsDeferredJobArray(),
                VertexBlendWeightBuffer = VertexBlendWeightBuffer.AsDeferredJobArray(),
                VertexErrorQuadrics = VertexErrorQuadrics.AsDeferredJobArray(),
                TriangleNormals = TriangleNormals.AsDeferredJobArray(),
                VertexContainingTriangles = VertexContainingTriangles,
                VertexIsBorderEdgeBits = VertexIsBorderEdgeBits,
                Edges = edges.AsDeferredJobArray(),
                UnorderedDirtyVertexMerges = unorderedDirtyVertexMerges.AsDeferredJobArray(),

                PreserveBorderEdges = Options.PreserveBorderEdges,
                PreserveSurfaceCurvature = Options.PreserveSurfaceCurvature,
                VertexBlendIndicesBuffer = VertexBlendIndicesBuffer.AsDeferredJobArray(),
                PreserveBorderEdgesBoneIndices = preserveBorderEdgesBoneIndices,
            // This output list is resized by initializeVertexMergesJob. Using it as the
            // deferred iteration source also patches the output array's length before
            // ComputeMergesJob starts; scheduling from edges could leave that length at 0.
            }.Schedule(unorderedDirtyVertexMerges, JobsUtility.CacheLineSize,
            stackalloc[]
            {
                vertexPositionBufferDependency,
                // Smart linking may be disabled, so its jobs cannot provide this dependency.
                vertexNormalBufferDependency,
                vertexBlendWeightBufferDependency,
                vertexBlendIndicesBufferDependency,
                vertexErrorQuadricsDependency,
                triangleNormalsDependency,
                vertexContainingTrianglesDependency,
                vertexIsBorderEdgeBitsDependency,
                edgesDependency,
                initializeVertexMergesJob,
            }.CombineDependencies());
            var collectVertexMergeOpponentsJob = new CollectVertexMergeOpponmentsJob
            {
                UnorderedDirtyVertexMerges = unorderedDirtyVertexMerges.AsDeferredJobArray(),
                VertexMergeOpponentVertices = VertexMergeOpponentVertices,
            }.Schedule(computeMergesJob);
            var collectVertexMergesJob = new CollectVertexMergesJob
            {
                UnorderedDirtyVertexMerges = unorderedDirtyVertexMerges.AsDeferredJobArray(),
                VertexMerges = VertexMerges,
            }.Schedule(computeMergesJob);
            var jobHandle = JobHandle.CombineDependencies(collectVertexMergeOpponentsJob, collectVertexMergesJob);
            return unorderedDirtyVertexMerges.Dispose(jobHandle);
        }


    }
}
