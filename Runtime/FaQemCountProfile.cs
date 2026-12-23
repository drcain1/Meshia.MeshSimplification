#nullable enable
using System;

namespace MeshiaKai.MeshSimplification
{
    /// <summary>Triangle counts along one unchanged FA-QEM collapse sequence.</summary>
    /// <remarks>Valid only for the exact source mesh and resolved options used to record it.</remarks>
    public sealed class FaQemCountProfile
    {
        private readonly int[] counts;
        /// <summary>The lowest request covered by this profile.</summary>
        public int MinimumTarget { get; }
        /// <summary>The output at the end of the recorded sequence.</summary>
        public int FinalCount => counts[counts.Length - 1];
        /// <summary>
        /// The triangle count where protected FA-QEM collapses stopped before any relaxed fallback
        /// (equals <see cref="FinalCount"/> when relaxed fallback was not used).
        /// </summary>
        public int ProtectedFloorCount { get; }
        /// <summary>Whether this profile includes relaxed collapses below <see cref="ProtectedFloorCount"/>.</summary>
        public bool UsedRelaxedFallback => ProtectedFloorCount > FinalCount;
        /// <summary>Whether the algorithm stopped before reaching its requested count.</summary>
        public bool ReachedLimit { get; }
        internal int Count => counts.Length;

        internal FaQemCountProfile(int requested, int[] counts, int protectedFloorCount = -1)
        {
            if (counts.Length == 0) throw new ArgumentException("An initial count is required.", nameof(counts));
            this.counts = counts;
            ProtectedFloorCount = protectedFloorCount >= 0
                ? Math.Max(FinalCount, Math.Min(counts[0], protectedFloorCount))
                : FinalCount;
            ReachedLimit = FinalCount > Math.Max(0, requested);
            MinimumTarget = ReachedLimit ? 0 : Math.Max(0, requested);
        }

        /// <summary>Looks up an exact output count without rerunning simplification.</summary>
        public bool TryGetOutput(int requested, out int output)
        {
            requested = Math.Max(0, requested);
            output = 0;
            if (requested < MinimumTarget) return false;
            // The target is only a stopping condition. Include the pre-cleanup
            // count: requesting the original count must skip degenerate cleanup.
            var low = 0;
            var high = counts.Length;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                if (counts[middle] > requested) low = middle + 1;
                else high = middle;
            }
            output = counts[Math.Min(low, counts.Length - 1)];
            return true;
        }

        /// <summary>
        /// Finds the highest target in [minTarget, maxTarget] whose output saves at most maxSaving
        /// relative to currentOutput without leaving phantom gaps below a protection floor.
        /// </summary>
        internal bool TryFindReductionTarget(
            int currentOutput, int minTarget, int maxTarget, int maxSaving,
            out int bestTarget, out int bestOutput)
        {
            bestTarget = maxTarget;
            bestOutput = currentOutput;
            minTarget = Math.Max(0, minTarget);
            if (maxSaving <= 0 || minTarget > maxTarget || minTarget < MinimumTarget) return false;
            if (!TryGetOutput(minTarget, out var floorOutput)) return false;
            var minAllowedOutput = Math.Max(floorOutput, currentOutput - maxSaving);
            if (minAllowedOutput >= currentOutput) return false;

            // Find the last index with counts[idx] >= minAllowedOutput (smallest achievable output >= minAllowedOutput).
            var low = 0;
            var high = counts.Length;
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                if (counts[mid] >= minAllowedOutput) low = mid + 1;
                else high = mid;
            }
            var idx = low - 1;
            if (idx < 0 || counts[idx] >= currentOutput) return false;
            bestOutput = counts[idx];
            bestTarget = Math.Max(minTarget, Math.Min(maxTarget, bestOutput));
            return TryGetOutput(bestTarget, out var verified) && verified == bestOutput;
        }

        /// <summary>
        /// Finds a target in [minTarget, maxTarget] whose output maximizes gain <= maxGain
        /// above currentOutput, stepping past protection floors directly.
        /// </summary>
        internal bool TryFindIncreaseTarget(
            int currentOutput, int minTarget, int maxTarget, int maxGain,
            out int bestTarget, out int bestOutput)
        {
            bestTarget = minTarget;
            bestOutput = currentOutput;
            minTarget = Math.Max(0, minTarget);
            if (maxGain <= 0 || minTarget > maxTarget || maxTarget < MinimumTarget) return false;
            if (!TryGetOutput(maxTarget, out var ceilingOutput)) return false;
            var maxAllowedOutput = Math.Min(ceilingOutput, currentOutput + maxGain);
            if (maxAllowedOutput <= currentOutput) return false;

            // Find the first index with counts[idx] <= maxAllowedOutput (largest achievable output <= maxAllowedOutput).
            var low = 0;
            var high = counts.Length;
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                if (counts[mid] > maxAllowedOutput) low = mid + 1;
                else high = mid;
            }
            if (low >= counts.Length || counts[low] <= currentOutput) return false;
            bestOutput = counts[low];
            bestTarget = Math.Max(minTarget, Math.Min(maxTarget, bestOutput));
            return TryGetOutput(bestTarget, out var verified) && verified == bestOutput;
        }
    }
}
