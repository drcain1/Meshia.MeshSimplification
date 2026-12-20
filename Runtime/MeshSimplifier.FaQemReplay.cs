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
    internal struct FaQemReplayStep
    {
        internal int A, B;
        internal float3 Position;
        internal float2 Uv;
        internal bool SolvedUv;
        internal bool PairedWithNext;
    }

    public partial struct MeshSimplifier
    {
        internal sealed class FaQemReplay
        {
            private readonly Mesh source;
            private readonly ProtectedVertexSelection? protection;
            private readonly MeshSimplifierOptions options;
            private readonly BitArray? bones;
            private readonly FaQemReplayStep[] steps;
            private readonly bool useMeshUtility;
            internal readonly FaQemCountProfile Counts;

            internal FaQemReplay(Mesh source, MeshSimplifierOptions options, BitArray? bones, FaQemReplayStep[] steps, FaQemCountProfile counts, ProtectedVertexSelection? protection, bool useMeshUtility = false)
            {
                this.source = source;
                this.protection = protection;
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
                }, options, bones, destination, steps, cancellationToken, protection, useMeshUtility);
        }

        internal static async Task<FaQemReplay> PrepareFaQemReplayAsync(Mesh source,
            MeshSimplifierOptions options, BitArray? bones = null, ProtectedVertexSelection? protection = null,
            CancellationToken cancellationToken = default, bool useMeshUtility = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var preserved = bones == null ? null : (BitArray)bones.Clone();
            var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 0 };
            ValidateFaQemTarget(target, options);
            protection?.Validate(target, source.vertexCount);
            var key = new FaQemReplayCache.Key(MeshContentFingerprint.Compute(source, useMeshUtility), options, preserved, protection);
            if (FaQemReplayCache.TryGet(in key, out var cached))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new FaQemReplay(source, options, preserved, cached.Steps, cached.Counts, protection, useMeshUtility);
            }
            using var measurement = new FaQemCountMeasurement(source, 0, options, preserved, true, protection, useMeshUtility);
            while (!measurement.Pending.IsCompleted) await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            var steps = measurement.CompleteReplay();
            var counts = measurement.Complete();
            FaQemReplayCache.Store(in key, steps, counts);
            return new FaQemReplay(source, options, preserved, steps, counts, protection, useMeshUtility);
        }
    }
}
