#nullable enable
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using Unity.Mathematics;
using UnityEngine;

namespace MeshiaKai.MeshSimplification
{
    // Only validated decisions are recorded. Replaying uses the same merge and
    // mesh-writing paths, including skin weights, blend shapes and UV tangents.
    // Flags are packed into a single 4-byte uint so Burst/managed struct layout stays
    // 32 bytes with zero trailing-bool padding hazards.
    internal struct FaQemReplayStep
    {
        private const uint FlagSolvedUv = 1u << 0;
        private const uint FlagPairedWithNext = 1u << 1;
        private const uint FlagPreserveSurvivorAttributes = 1u << 2;
        private const uint FlagRelaxedFallback = 1u << 3;
        private const uint FlagRebuildTangents = 1u << 4;

        internal int A, B;
        internal float3 Position;
        internal float2 Uv;
        internal uint Flags;

        internal bool SolvedUv
        {
            readonly get => (Flags & FlagSolvedUv) != 0u;
            set => Flags = value ? (Flags | FlagSolvedUv) : (Flags & ~FlagSolvedUv);
        }

        internal bool PairedWithNext
        {
            readonly get => (Flags & FlagPairedWithNext) != 0u;
            set => Flags = value ? (Flags | FlagPairedWithNext) : (Flags & ~FlagPairedWithNext);
        }

        internal bool PreserveSurvivorAttributes
        {
            readonly get => (Flags & FlagPreserveSurvivorAttributes) != 0u;
            set => Flags = value ? (Flags | FlagPreserveSurvivorAttributes) : (Flags & ~FlagPreserveSurvivorAttributes);
        }

        internal bool RelaxedFallback
        {
            readonly get => (Flags & FlagRelaxedFallback) != 0u;
            set => Flags = value ? (Flags | FlagRelaxedFallback) : (Flags & ~FlagRelaxedFallback);
        }

        internal bool RebuildTangents
        {
            readonly get => (Flags & FlagRebuildTangents) != 0u;
            set => Flags = value ? (Flags | FlagRebuildTangents) : (Flags & ~FlagRebuildTangents);
        }
    }

    public partial struct MeshSimplifier
    {
        internal sealed class FaQemReplay
        {
            private readonly Mesh source;
            private readonly ProtectedVertexSelection? protection;
            private readonly FaQemInputs? faQemInputs;
            private readonly MeshSimplifierOptions options;
            private readonly BitArray? bones;
            private readonly FaQemReplayStep[] steps;
            private readonly bool useMeshUtility;
            internal readonly FaQemCountProfile Counts;

            internal FaQemReplay(Mesh source, MeshSimplifierOptions options, BitArray? bones, FaQemReplayStep[] steps, FaQemCountProfile counts, ProtectedVertexSelection? protection, bool useMeshUtility = false, FaQemInputs? faQemInputs = null)
            {
                this.source = source;
                this.protection = protection;
                this.faQemInputs = FaQemInputs.Normalize(faQemInputs);
                this.options = options;
                this.bones = bones;
                this.steps = steps;
                this.useMeshUtility = useMeshUtility;
                Counts = counts;
            }

            // The owner must invalidate this plan when the source, options or pose
            // changes. It is intentionally scoped to a prepared preview, not global.
            internal Task WriteAsync(int target, Mesh destination, CancellationToken cancellationToken = default)
                => SimplifyAsync(source, new MeshSimplificationTarget
                {
                    Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = target
                }, options, bones, destination, steps, cancellationToken, protection, useMeshUtility, faQemInputs);
        }

        internal static async Task<FaQemReplay> PrepareFaQemReplayAsync(Mesh source,
            MeshSimplifierOptions options, BitArray? bones = null, ProtectedVertexSelection? protection = null,
            CancellationToken cancellationToken = default, bool useMeshUtility = false, FaQemInputs? faQemInputs = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var preserved = bones == null ? null : (BitArray)bones.Clone();
            var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 0 };
            ValidateFaQemTarget(target, options);
            protection?.Validate(target, source.vertexCount);
            faQemInputs?.Validate(target, source);
            var normalizedInputs = ResolveEffectiveFaQemInputs(source, target, in options, faQemInputs, useMeshUtility);
            var deltaHash = ActiveBlendShapeWeights.ComputeReplayBlendShapeDeltaHash(source, in options, normalizedInputs?.ActiveBlendShapes);
            var key = new FaQemReplayCache.Key(MeshContentFingerprint.Compute(source, useMeshUtility), in options, preserved, protection, normalizedInputs, deltaHash);
            if (FaQemReplayCache.TryGet(key, out var cached))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new FaQemReplay(source, options, preserved, cached.Steps, cached.Counts, protection, useMeshUtility, normalizedInputs);
            }
            using var measurement = new FaQemCountMeasurement(source, 0, options, preserved, true, protection, useMeshUtility, normalizedInputs, resolveFaQemInputs: false);
            while (!measurement.Pending.IsCompleted) await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            var steps = measurement.CompleteReplay();
            var counts = measurement.Complete();
            FaQemReplayCache.Store(key, steps, counts);
            return new FaQemReplay(source, options, preserved, steps, counts, protection, useMeshUtility, normalizedInputs);
        }
    }
}
