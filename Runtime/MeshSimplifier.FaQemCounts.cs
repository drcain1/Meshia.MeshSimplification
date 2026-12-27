#nullable enable
using System;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace MeshiaKai.MeshSimplification
{
    public partial struct MeshSimplifier
    {
        /// <summary>Measures an FA-QEM count sequence without constructing an output Unity mesh.</summary>
        public static FaQemCountProfile MeasureFaQemCounts(Mesh source, int minimumTarget,
            MeshSimplifierOptions options, BitArray? preserveBones = null)
            => MeasureFaQemCounts(source, minimumTarget, options, preserveBones, null);

        /// <summary>Measures a reduction sequence constrained by an immutable vertex selection.</summary>
        public static FaQemCountProfile MeasureFaQemCounts(Mesh source, int minimumTarget,
            MeshSimplifierOptions options, BitArray? preserveBones, ProtectedVertexSelection? protection)
            => MeasureFaQemCounts(source, minimumTarget, options, preserveBones, protection, useMeshUtility: false, faQemInputs: null);

        /// <summary>Measures a reduction sequence with optional vertex protection and auxiliary FA-QEM inputs.</summary>
        public static FaQemCountProfile MeasureFaQemCounts(Mesh source, int minimumTarget,
            MeshSimplifierOptions options, BitArray? preserveBones, ProtectedVertexSelection? protection, FaQemInputs? faQemInputs)
            => MeasureFaQemCounts(source, minimumTarget, options, preserveBones, protection, useMeshUtility: false, faQemInputs: faQemInputs);

        internal static FaQemCountProfile MeasureFaQemCounts(Mesh source, int minimumTarget,
            MeshSimplifierOptions options, BitArray? preserveBones, ProtectedVertexSelection? protection, bool useMeshUtility, FaQemInputs? faQemInputs = null)
        {
            using var measurement = new FaQemCountMeasurement(source, minimumTarget, options, preserveBones, protection: protection, useMeshUtility: useMeshUtility, faQemInputs: faQemInputs);
            return measurement.Complete();
        }

        /// <summary>Measures an FA-QEM count sequence while yielding to the editor during the job.</summary>
        public static Task<FaQemCountProfile> MeasureFaQemCountsAsync(Mesh source, int minimumTarget,
            MeshSimplifierOptions options, BitArray? preserveBones = null, CancellationToken cancellationToken = default)
            => MeasureFaQemCountsAsync(source, minimumTarget, options, preserveBones, null, cancellationToken);

        /// <summary>Asynchronously measures a reduction sequence constrained by an immutable selection.</summary>
        public static Task<FaQemCountProfile> MeasureFaQemCountsAsync(Mesh source, int minimumTarget,
            MeshSimplifierOptions options, BitArray? preserveBones, ProtectedVertexSelection? protection, CancellationToken cancellationToken = default)
            => MeasureFaQemCountsAsyncInternal(source, minimumTarget, options, preserveBones, protection, useMeshUtility: false, cancellationToken, faQemInputs: null);

        /// <summary>Asynchronously measures a reduction sequence with optional vertex protection and auxiliary FA-QEM inputs.</summary>
        public static Task<FaQemCountProfile> MeasureFaQemCountsAsync(Mesh source, int minimumTarget,
            MeshSimplifierOptions options, BitArray? preserveBones, ProtectedVertexSelection? protection, FaQemInputs? faQemInputs, CancellationToken cancellationToken)
            => MeasureFaQemCountsAsyncInternal(source, minimumTarget, options, preserveBones, protection, useMeshUtility: false, cancellationToken, faQemInputs: faQemInputs);

        internal static async Task<FaQemCountProfile> MeasureFaQemCountsAsyncInternal(Mesh source, int minimumTarget,
            MeshSimplifierOptions options, BitArray? preserveBones, ProtectedVertexSelection? protection, bool useMeshUtility, CancellationToken cancellationToken = default, FaQemInputs? faQemInputs = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var measurement = new FaQemCountMeasurement(source, minimumTarget, options, preserveBones, protection: protection, useMeshUtility: useMeshUtility, faQemInputs: faQemInputs);
            while (!measurement.Pending.IsCompleted) await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return measurement.Complete();
        }

        /// <summary>Measures multiple FA-QEM count sequences in parallel across worker threads.</summary>
        internal static FaQemCountProfile[] MeasureFaQemCountsBatch(
            System.Collections.Generic.IReadOnlyList<(Mesh Source, int MinimumTarget, MeshSimplifierOptions Options, BitArray? PreserveBones, ProtectedVertexSelection? Protection, FaQemInputs? Inputs)> requests,
            bool recordReplay = false,
            FaQemReplayStep[]?[]? replaySteps = null,
            bool useMeshUtility = false,
            bool resolveFaQemInputs = true)
        {
            var count = requests.Count;
            if (count == 0) return Array.Empty<FaQemCountProfile>();
            var measurements = new FaQemCountMeasurement?[count];
            var handles = new NativeArray<JobHandle>(count, Unity.Collections.Allocator.Temp);
            var scheduled = 0;
            try
            {
                for (var i = 0; i < count; i++)
                {
                    var req = requests[i];
                    var measurement = new FaQemCountMeasurement(
                        req.Source, req.MinimumTarget, req.Options, req.PreserveBones, recordReplay, req.Protection, useMeshUtility, req.Inputs, resolveFaQemInputs);
                    measurements[i] = measurement;
                    handles[i] = measurement.Pending;
                    scheduled = i + 1;
                }
                JobHandle.ScheduleBatchedJobs();
                JobHandle.CombineDependencies(handles).Complete();
                var profiles = new FaQemCountProfile[count];
                for (var i = 0; i < count; i++)
                {
                    var measurement = measurements[i]!;
                    if (recordReplay && replaySteps != null) replaySteps[i] = measurement.CompleteReplay();
                    profiles[i] = measurement.Complete();
                }
                return profiles;
            }
            finally
            {
                if (scheduled > 0)
                    JobHandle.CombineDependencies(handles.GetSubArray(0, scheduled)).Complete();
                handles.Dispose();
                for (var i = 0; i < count; i++) measurements[i]?.Dispose();
            }
        }

        private sealed class FaQemCountMeasurement : IDisposable
        {
            private Mesh.MeshDataArray original;
            private NativeList<BlendShapeData> blendShapes;
            private NativeBitArray preserve;
            private MeshSimplifier simplifier;
            private bool hasOriginal, hasSimplifier;
            private readonly int requested;
            internal JobHandle Pending;

            internal FaQemCountMeasurement(Mesh source, int minimumTarget, MeshSimplifierOptions options, BitArray? bones, bool recordReplay = false, ProtectedVertexSelection? protection = null, bool useMeshUtility = false, FaQemInputs? faQemInputs = null, bool resolveFaQemInputs = true)
            {
                requested = Math.Max(0, minimumTarget);
                var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = requested };
                ValidateFaQemTarget(target, options);
                protection?.Validate(target, source.vertexCount);
                faQemInputs?.Validate(target, source);
                var effectiveFaQemInputs = resolveFaQemInputs
                    ? ResolveEffectiveFaQemInputs(source, target, in options, faQemInputs, useMeshUtility)
                    : FaQemInputs.Normalize(faQemInputs);
                try
                {
                    original = MeshDataHelpers.AcquireReadOnlyMeshData(source, useMeshUtility);
                    hasOriginal = true;
                    // Load blendshapes whenever welded seam grouping can run (Stage 1 hair/seam
                    // modes or Stage 2a/2b fallback) so FaQemSeamGroups locks blendshape-diverging
                    // seams identically to full Simplify output.
                    var needBlendShapesForSeams = ActiveBlendShapeWeights.NeedsBlendShapesForSeams(source, in options);
                    blendShapes = needBlendShapesForSeams
                        ? BlendShapeData.GetMeshBlendShapes(source, Unity.Collections.Allocator.Persistent)
                        : new NativeList<BlendShapeData>(0, Unity.Collections.Allocator.Persistent);
                    preserve = CopyPreserveBones(bones, Unity.Collections.Allocator.Persistent);
                    simplifier = new MeshSimplifier(Unity.Collections.Allocator.Persistent)
                    {
                        RecordFaQemCounts = true,
                        RecordFaQemReplay = recordReplay,
                        HasSourceBlendShapes = source.blendShapeCount > 0,
                        SkipOutputOnlyWork = true,
                    };
                    hasSimplifier = true;
                    simplifier.SetProtection(protection);
                    simplifier.SetFaQemInputs(source, target, effectiveFaQemInputs);
                    Pending = simplifier.ScheduleLoadMeshData(original[0], options, preserve, false);
                    Pending = simplifier.ScheduleSimplify(original[0], blendShapes, target, preserve, Pending);
                    JobHandle.ScheduleBatchedJobs();
                }
                catch { Dispose(); throw; }
            }

            internal FaQemCountProfile Complete()
            {
                Pending.Complete();
                var protectedFloor = simplifier.FaQemDiagnostics.IsCreated && simplifier.FaQemDiagnostics.Length >= FaQemDiagnosticsLayout.Length
                    ? simplifier.FaQemDiagnostics[FaQemDiagnosticsLayout.ProtectedFloorTriangleCount]
                    : -1;
                return new FaQemCountProfile(requested, simplifier.FaQemTriangleCounts.AsArray().ToArray(), protectedFloor);
            }

            internal FaQemReplayStep[] CompleteReplay()
            {
                Pending.Complete();
                return simplifier.FaQemReplaySteps.AsArray().ToArray();
            }

            public void Dispose()
            {
                Pending.Complete();
                if (hasSimplifier) simplifier.Dispose();
                if (preserve.IsCreated) preserve.Dispose();
                if (blendShapes.IsCreated)
                {
                    DisposeBlendShapes(blendShapes);
                }
                if (hasOriginal) original.Dispose();
            }
        }
    }
}
