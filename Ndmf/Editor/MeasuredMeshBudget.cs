#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    /// <summary>Lightweight snapshot of an uncut scene mesh's identity and in-place mutation state.</summary>
    internal readonly struct SourceMeshRevision : IEquatable<SourceMeshRevision>
    {
        internal readonly int InstanceId;
        internal readonly int DirtyCount;
        internal readonly int VertexCount;
        internal readonly int TriangleCount;
        internal readonly int SubMeshCount;
        internal readonly int BlendShapeCount;
        internal readonly int BoundsHash;

        internal bool IsValid => InstanceId != 0;

        private SourceMeshRevision(
            int instanceId,
            int dirtyCount,
            int vertexCount,
            int triangleCount,
            int subMeshCount,
            int blendShapeCount,
            int boundsHash)
        {
            InstanceId = instanceId;
            DirtyCount = dirtyCount;
            VertexCount = vertexCount;
            TriangleCount = triangleCount;
            SubMeshCount = subMeshCount;
            BlendShapeCount = blendShapeCount;
            BoundsHash = boundsHash;
        }

        private struct NonPersistentContentState
        {
            internal int LastRawDirty;
            internal int VertexCount;
            internal int TriangleCount;
            internal int SubMeshCount;
            internal int BlendShapeCount;
            internal int BoundsHash;
            internal MeshContentFingerprint ContentFingerprint;
            internal int ContentEpoch;
        }

        private static readonly Dictionary<Mesh, NonPersistentContentState> NonPersistentStates = new();

        private static void PruneDeadNonPersistentStates()
        {
            if (NonPersistentStates.Count < 64) return;
            List<Mesh>? dead = null;
            foreach (var key in NonPersistentStates.Keys)
            {
                if (key == null)
                {
                    dead ??= new List<Mesh>();
                    dead.Add(key!);
                }
            }
            if (dead == null) return;
            foreach (var key in dead) NonPersistentStates.Remove(key);
        }

        private static int ResolveDirtyRevision(
            Mesh mesh,
            int rawDirty,
            int vertexCount,
            int triangleCount,
            int subMeshCount,
            int blendShapeCount,
            int boundsHash)
        {
            // Persistent asset meshes do not have their dirty count bumped by Object.Instantiate.
            if (UnityEditor.EditorUtility.IsPersistent(mesh))
                return rawDirty;

            // Scene-embedded / HideAndDontSave meshes (e.g. [ExecuteInEditMode] morph tools like
            // EreMorphVRChat) can have Unity's dirty count bumped during Object.Instantiate or NDMF
            // clone builds without changing any geometry, skinning, bindpose, or blendshape data.
            // Track a content-verified epoch for non-persistent meshes so O(1) warm checks remain
            // fast while benign dirty bumps never falsely invalidate builds or live previews.
            if (NonPersistentStates.TryGetValue(mesh, out var state))
            {
                var sameMeta = state.VertexCount == vertexCount &&
                    state.TriangleCount == triangleCount &&
                    state.SubMeshCount == subMeshCount &&
                    state.BlendShapeCount == blendShapeCount &&
                    state.BoundsHash == boundsHash;
                if (sameMeta && state.LastRawDirty == rawDirty)
                    return state.ContentEpoch;

                var fullFp = MeshContentFingerprint.ComputeFullOutputFingerprint(
                    mesh, MeshContentFingerprint.Compute(mesh, useMeshUtility: true));
                state.LastRawDirty = rawDirty;
                if (!sameMeta || fullFp != state.ContentFingerprint)
                {
                    state.VertexCount = vertexCount;
                    state.TriangleCount = triangleCount;
                    state.SubMeshCount = subMeshCount;
                    state.BlendShapeCount = blendShapeCount;
                    state.BoundsHash = boundsHash;
                    state.ContentFingerprint = fullFp;
                    state.ContentEpoch++;
                }
                NonPersistentStates[mesh] = state;
                return state.ContentEpoch;
            }

            PruneDeadNonPersistentStates();
            var initialFp = MeshContentFingerprint.ComputeFullOutputFingerprint(
                mesh, MeshContentFingerprint.Compute(mesh, useMeshUtility: true));
            NonPersistentStates[mesh] = new NonPersistentContentState
            {
                LastRawDirty = rawDirty,
                VertexCount = vertexCount,
                TriangleCount = triangleCount,
                SubMeshCount = subMeshCount,
                BlendShapeCount = blendShapeCount,
                BoundsHash = boundsHash,
                ContentFingerprint = initialFp,
                ContentEpoch = 1,
            };
            return 1;
        }

        internal static SourceMeshRevision Capture(Mesh? mesh)
        {
            if (mesh == null) return default;
            var bounds = mesh.bounds;
            var boundsHash = HashCode.Combine(
                bounds.center.x, bounds.center.y, bounds.center.z,
                bounds.size.x, bounds.size.y, bounds.size.z);
            var vertexCount = mesh.vertexCount;
            var triangleCount = mesh.GetTriangleCount();
            var subMeshCount = mesh.subMeshCount;
            var blendShapeCount = mesh.blendShapeCount;
            var rawDirty = UnityEditor.EditorUtility.GetDirtyCount(mesh);
            var dirtyRevision = ResolveDirtyRevision(
                mesh, rawDirty, vertexCount, triangleCount, subMeshCount, blendShapeCount, boundsHash);
            return new SourceMeshRevision(
                mesh.GetInstanceID(),
                dirtyRevision,
                vertexCount,
                triangleCount,
                subMeshCount,
                blendShapeCount,
                boundsHash);
        }

        internal static int ContentFingerprintCallCount;

        internal static (ulong H1, ulong H2)? ComputeContentFingerprint(Mesh? mesh)
        {
            if (mesh == null) return null;
            ContentFingerprintCallCount++;
            var fp = MeshContentFingerprint.Compute(mesh, useMeshUtility: true);
            return (fp.H1, fp.H2);
        }

        public bool Equals(SourceMeshRevision other)
            => InstanceId == other.InstanceId &&
               DirtyCount == other.DirtyCount &&
               VertexCount == other.VertexCount &&
               TriangleCount == other.TriangleCount &&
               SubMeshCount == other.SubMeshCount &&
               BlendShapeCount == other.BlendShapeCount &&
               BoundsHash == other.BoundsHash;

        public override bool Equals(object? obj) => obj is SourceMeshRevision other && Equals(other);
        public override int GetHashCode()
            => HashCode.Combine(InstanceId, DirtyCount, VertexCount, TriangleCount, SubMeshCount, BlendShapeCount, BoundsHash);
        public static bool operator ==(SourceMeshRevision left, SourceMeshRevision right) => left.Equals(right);
        public static bool operator !=(SourceMeshRevision left, SourceMeshRevision right) => !left.Equals(right);
    }

    // Owns a copy of the exact input seen by the build, plus results of bounded trials.
    internal sealed class MeasuredMeshResponse : IDisposable
    {
        internal readonly int Index;
        internal readonly int SourceCount;
        internal readonly Dictionary<int, int> Outputs = new();
        private readonly Func<int, int> evaluate;
        private readonly Func<int, Task<int>>? evaluateAsync;
        private readonly Mesh? ownedSource;
        private FaQemCountProfile? countProfile;
        private readonly Func<FaQemCountProfile>? measureProfile;
        private readonly Func<Task<FaQemCountProfile>>? measureProfileAsync;
        private readonly Func<Task<FaQemCountProfile>>? measureRelaxedProfileAsync;
        private readonly (Mesh Source, MeshSimplifierOptions Options, System.Collections.BitArray? Bones, ProtectedVertexSelection? Protection, FaQemInputs? Inputs)? batchProfileRequest;
        private Task<FaQemCountProfile>? pendingProfile;
        private FaQemCountProfile? relaxedProfile;
        private Task<FaQemCountProfile>? pendingRelaxedProfile;
        private int pendingMeasurements;
        private bool disposed;

        internal Mesh? SourceMesh => disposed ? null : ownedSource;
        internal int[]? SourceSubMeshCounts { get; }
        internal SourceVertexRanges CutOverlapVertexRanges { get; }
        internal bool CutPrepared { get; }
        internal bool AllowsProtectedFloorFitting { get; }
        internal bool EnforcesProtectionFloor { get; }
        internal bool CanMeasureFullProfile => !disposed && (countProfile is { MinimumTarget: 0 } || measureProfileAsync != null);
        internal bool CanMeasureRelaxedProfile => !disposed && (relaxedProfile != null || measureRelaxedProfileAsync != null);
        internal int RendererInstanceId { get; }
        internal int SourceMeshInstanceId { get; }
        internal string RendererReferencePath { get; }
        internal SourceMeshRevision SourceRevision { get; }
        internal (ulong H1, ulong H2)? SourceFingerprint { get; }
        internal FaQemCountProfile? CountProfile => disposed ? null : countProfile;

        internal MeasuredMeshResponse(int index, int sourceCount, int requested, int produced,
            Func<int, int> evaluate, Mesh? ownedSource = null, Func<int, Task<int>>? evaluateAsync = null,
            FaQemCountProfile? countProfile = null, Func<FaQemCountProfile>? measureProfile = null,
            Func<Task<FaQemCountProfile>>? measureProfileAsync = null,
            SourceVertexRanges cutOverlapVertexRanges = default, bool cutPrepared = false,
            (Mesh Source, MeshSimplifierOptions Options, System.Collections.BitArray? Bones, ProtectedVertexSelection? Protection, FaQemInputs? Inputs)? batchProfileRequest = null,
            bool allowsProtectedFloorFitting = false,
            int rendererInstanceId = 0, int sourceMeshInstanceId = 0, string? rendererReferencePath = null,
            SourceMeshRevision sourceMeshRevision = default, (ulong H1, ulong H2)? sourceMeshFingerprint = null,
            bool enforcesProtectionFloor = false,
            Func<Task<FaQemCountProfile>>? measureRelaxedProfileAsync = null,
            int[]? sourceSubMeshCounts = null)
        {
            Index = index;
            SourceCount = sourceCount;
            SourceSubMeshCounts = sourceSubMeshCounts;
            this.evaluate = evaluate;
            this.evaluateAsync = evaluateAsync;
            this.ownedSource = ownedSource;
            this.countProfile = countProfile;
            this.measureProfile = measureProfile;
            this.measureProfileAsync = measureProfileAsync;
            this.measureRelaxedProfileAsync = measureRelaxedProfileAsync;
            this.batchProfileRequest = batchProfileRequest;
            CutOverlapVertexRanges = cutOverlapVertexRanges;
            CutPrepared = cutPrepared;
            AllowsProtectedFloorFitting = allowsProtectedFloorFitting;
            EnforcesProtectionFloor = enforcesProtectionFloor || allowsProtectedFloorFitting;
            RendererInstanceId = rendererInstanceId;
            SourceMeshInstanceId = sourceMeshInstanceId != 0 ? sourceMeshInstanceId : sourceMeshRevision.InstanceId;
            RendererReferencePath = rendererReferencePath ?? string.Empty;
            SourceRevision = sourceMeshRevision;
            SourceFingerprint = sourceMeshFingerprint;
            if (requested >= 0 && produced >= 0) Outputs[requested] = produced;
        }

        internal bool MatchesIdentity(
            Renderer? renderer,
            Mesh? uncutSource,
            string? referencePath,
            bool verifyContentFingerprint = false,
            (ulong H1, ulong H2)? precomputedFingerprint = null)
        {
            if (disposed) return false;
            if (RendererInstanceId != 0 && (renderer == null || renderer.GetInstanceID() != RendererInstanceId))
                return false;
            if (SourceMeshInstanceId != 0 && (uncutSource == null || uncutSource.GetInstanceID() != SourceMeshInstanceId))
                return false;
            if (!string.IsNullOrEmpty(RendererReferencePath) &&
                !string.Equals(RendererReferencePath, referencePath, StringComparison.Ordinal))
                return false;
            if (SourceRevision.IsValid && (uncutSource == null || SourceMeshRevision.Capture(uncutSource) != SourceRevision))
                return false;
            if (verifyContentFingerprint && SourceFingerprint.HasValue)
            {
                var currentFingerprint = precomputedFingerprint ?? SourceMeshRevision.ComputeContentFingerprint(uncutSource);
                if (currentFingerprint != SourceFingerprint) return false;
            }
            return true;
        }

        internal bool HasCountProfile => countProfile != null || measureProfileAsync != null;

        internal bool NeedsFullProfileFor(int requested)
            => !disposed && measureProfile != null &&
               (countProfile == null || Math.Max(0, requested) < countProfile.MinimumTarget);

        internal bool TryGetBatchProfileRequest(
            out (Mesh Source, int MinimumTarget, MeshSimplifierOptions Options, System.Collections.BitArray? Bones, ProtectedVertexSelection? Protection, FaQemInputs? Inputs) request)
        {
            if (!disposed && batchProfileRequest is { } spec && spec.Source != null)
            {
                request = (spec.Source, 0, spec.Options, spec.Bones, spec.Protection, spec.Inputs);
                return true;
            }
            request = default;
            return false;
        }

        internal void SetCountProfile(FaQemCountProfile profile)
        {
            if (disposed) return;
            countProfile = profile;
        }

        internal bool TryGetOutput(int requested, out int output)
        {
            if (disposed) throw new ObjectDisposedException(nameof(MeasuredMeshResponse));
            if (Outputs.TryGetValue(requested, out output)) return true;
            if (countProfile == null || !countProfile.TryGetOutput(requested, out output)) return false;
            Outputs[requested] = output;
            return true;
        }

        internal int Measure(int requested)
        {
            if (disposed) throw new ObjectDisposedException(nameof(MeasuredMeshResponse));
            if (!TryGetOutput(requested, out var output))
            {
                if (measureProfile != null)
                {
                    countProfile = measureProfile();
                    if (!countProfile.TryGetOutput(requested, out output)) throw new InvalidOperationException("Incomplete count profile.");
                }
                else output = evaluate(requested);
                if (output < 0 || output > SourceCount) throw new InvalidOperationException("Invalid mesh measurement.");
                Outputs[requested] = output;
            }
            return output;
        }

        // Invoked on Unity's main thread. The evaluator yields while Unity jobs run;
        // never fall back to the blocking evaluator from the inspector update path.
        internal async Task<int> MeasureAsync(int requested)
        {
            if (disposed) throw new ObjectDisposedException(nameof(MeasuredMeshResponse));
            if (TryGetOutput(requested, out var cached)) return cached;
            if (evaluateAsync == null && measureProfileAsync == null) throw new InvalidOperationException("Async mesh measurement is unavailable.");
            pendingMeasurements++;
            try
            {
                int output;
                if (measureProfileAsync != null)
                {
                    // Projection and output editing can request the same curve.
                    // Share that expensive job rather than computing it twice.
                    var task = pendingProfile ??= measureProfileAsync();
                    FaQemCountProfile profile;
                    try { profile = await task; }
                    finally { if (pendingProfile == task && task.IsCompleted) pendingProfile = null; }
                    if (!profile.TryGetOutput(requested, out output)) throw new InvalidOperationException("Incomplete count profile.");
                    if (!disposed) countProfile = profile;
                }
                else output = await evaluateAsync!(requested);
                if (output < 0 || output > SourceCount) throw new InvalidOperationException("Invalid mesh measurement.");
                if (!disposed) Outputs[requested] = output;
                return output;
            }
            finally
            {
                pendingMeasurements--;
                if (disposed && pendingMeasurements == 0) ReleaseSource();
            }
        }

        internal async Task<FaQemCountProfile> MeasureRelaxedProfileAsync()
        {
            if (disposed) throw new ObjectDisposedException(nameof(MeasuredMeshResponse));
            if (relaxedProfile != null) return relaxedProfile;
            if (measureRelaxedProfileAsync == null)
                throw new InvalidOperationException("Relaxed FA-QEM measurement is unavailable.");
            pendingMeasurements++;
            try
            {
                var task = pendingRelaxedProfile ??= measureRelaxedProfileAsync();
                FaQemCountProfile profile;
                try { profile = await task; }
                finally { if (pendingRelaxedProfile == task && task.IsCompleted) pendingRelaxedProfile = null; }
                if (!disposed) relaxedProfile = profile;
                return profile;
            }
            finally
            {
                pendingMeasurements--;
                if (disposed && pendingMeasurements == 0) ReleaseSource();
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // An inspector can close, reload, or start a build while a job reads
            // this source. Retain it until that asynchronous operation finishes.
            if (pendingMeasurements == 0) ReleaseSource();
        }

        private void ReleaseSource()
        {
            if (ownedSource != null) UnityEngine.Object.DestroyImmediate(ownedSource);
        }
    }

    internal sealed class MeasuredMeshSet : IDisposable
    {
        internal string Settings = string.Empty;
        internal string AvatarState = string.Empty;
        internal int InputRevision;
        internal int ExternalInputRevision;
        internal bool HasStaleSourceContent;
        internal string[] EntrySettings = Array.Empty<string>();
        internal int[] EntryRendererIds = Array.Empty<int>();
        internal string[] EntryRendererPaths = Array.Empty<string>();
        internal readonly Dictionary<int, MeasuredMeshResponse> Meshes = new();
        internal readonly Dictionary<int, (MeasuredMeshResponse Response, string EntrySettings)> ByRendererId = new();

        internal void InvalidateIndexMap()
        {
            foreach (var mesh in Meshes.Values)
            {
                if (mesh.RendererInstanceId == 0 || !ByRendererId.TryGetValue(mesh.RendererInstanceId, out var kept) || kept.Response != mesh)
                    mesh.Dispose();
            }
            Meshes.Clear();
            EntrySettings = Array.Empty<string>();
            EntryRendererIds = Array.Empty<int>();
            EntryRendererPaths = Array.Empty<string>();
        }

        internal bool InvalidateResponse(MeasuredMeshResponse target)
        {
            if (target == null) return false;
            var removed = false;
            List<int>? staleIndices = null;
            foreach (var pair in Meshes)
            {
                if (ReferenceEquals(pair.Value, target))
                {
                    staleIndices ??= new List<int>();
                    staleIndices.Add(pair.Key);
                }
            }
            if (staleIndices != null)
            {
                foreach (var key in staleIndices) Meshes.Remove(key);
                removed = true;
            }
            List<int>? staleRenderers = null;
            foreach (var pair in ByRendererId)
            {
                if (ReferenceEquals(pair.Value.Response, target))
                {
                    staleRenderers ??= new List<int>();
                    staleRenderers.Add(pair.Key);
                }
            }
            if (staleRenderers != null)
            {
                foreach (var key in staleRenderers) ByRendererId.Remove(key);
                removed = true;
            }
            if (removed) target.Dispose();
            return removed;
        }

        public void Dispose()
        {
            foreach (var mesh in Meshes.Values) mesh.Dispose();
            foreach (var item in ByRendererId.Values) item.Response.Dispose();
            Meshes.Clear();
            ByRendererId.Clear();
        }
    }

    internal static class MeasuredMeshBudget
    {
        internal static void RebaseCutBudgets(int[] targets, int[] outputs, IReadOnlyDictionary<int, int> survivingOutputs)
        {
            foreach (var pair in survivingOutputs)
            {
                if (pair.Key < 0 || pair.Key >= targets.Length || pair.Key >= outputs.Length || pair.Value < 0) continue;
                targets[pair.Key] = Math.Min(targets[pair.Key], pair.Value);
                outputs[pair.Key] = Math.Min(outputs[pair.Key], pair.Value);
            }
        }

        // Learn only from an isolated edit between complete builds. Multiple
        // changed meshes cannot identify an individual downstream response.
        internal static bool TryLearnFinalScale(int[] beforeTargets, int[] afterTargets,
            int[] beforeOutputs, int[] afterOutputs, int beforeFinal, int afterFinal,
            out int index, out double scale)
        {
            index = -1;
            scale = 1;
            if (beforeTargets.Length != afterTargets.Length || beforeOutputs.Length != beforeTargets.Length ||
                afterOutputs.Length != beforeTargets.Length) return false;
            for (var i = 0; i < beforeTargets.Length; i++)
            {
                if (beforeTargets[i] == afterTargets[i] && beforeOutputs[i] == afterOutputs[i]) continue;
                if (index >= 0) { index = -1; return false; }
                index = i;
            }
            if (index < 0 || beforeOutputs[index] < 0 || afterOutputs[index] < 0) return false;
            var outputDelta = (long)afterOutputs[index] - beforeOutputs[index];
            if (outputDelta == 0) return false;
            scale = ((long)afterFinal - beforeFinal) / (double)outputDelta;
            return scale >= .125 && scale <= 8;
        }

        // A manual reduction never removes more output than requested. Probe a bounded
        // set of targets without committing them, and return the best measured saving.
        internal static async Task<int> FindReductionAsync(MeasuredMeshResponse mesh,
            int current, int reduction, Func<bool> stillCurrent)
        {
            var effectiveCurrent = Math.Min(current, mesh.SourceCount);
            if (reduction <= 0 || effectiveCurrent <= 1) return current;
            var produced = await mesh.MeasureAsync(current);
            var best = current;
            var bestSaving = 0;
            var high = effectiveCurrent;
            var low = 1;
            var trial = Math.Max(low, effectiveCurrent - reduction);
            var maxAttempts = mesh.HasCountProfile ? 20 : 8;
            for (var attempt = 0; attempt < maxAttempts && low < high; attempt++)
            {
                if (!stillCurrent()) throw new OperationCanceledException();
                var output = await mesh.MeasureAsync(trial);
                if (!stillCurrent()) throw new OperationCanceledException();
                var saving = produced - output;
                if (saving > bestSaving && saving <= reduction)
                {
                    best = trial;
                    bestSaving = saving;
                    if (saving == reduction) break;
                }
                if (saving > reduction) low = trial + 1;
                else high = trial;
                if (low >= high) break;
                trial = low + (high - low) / 2;
            }
            return best;
        }

        internal static async Task<int> FindOutputTargetAsync(MeasuredMeshResponse mesh,
            int current, int desiredOutput, Func<bool> stillCurrent)
        {
            if (!stillCurrent()) throw new OperationCanceledException();
            var produced = await mesh.MeasureAsync(current);
            if (!stillCurrent()) throw new OperationCanceledException();
            desiredOutput = Math.Max(0, Math.Min(mesh.SourceCount, desiredOutput));
            if (desiredOutput < produced)
                return await FindReductionAsync(mesh, current, produced - desiredOutput, stillCurrent);
            if (desiredOutput == produced) return current;
            var low = current;
            var high = mesh.SourceCount;
            var best = current;
            var bestOutput = produced;
            var trial = (int)Math.Min(high, (long)current + desiredOutput - produced);
            var maxAttempts = mesh.HasCountProfile ? 20 : 8;
            for (var attempt = 0; low < high && attempt < maxAttempts; attempt++)
            {
                if (!stillCurrent()) throw new OperationCanceledException();
                var output = await mesh.MeasureAsync(trial);
                if (!stillCurrent()) throw new OperationCanceledException();
                if (output > bestOutput && output <= desiredOutput)
                {
                    best = trial;
                    bestOutput = output;
                    if (output == desiredOutput) break;
                }
                if (output > desiredOutput) high = trial - 1;
                else low = trial;
                if (low >= high) break;
                trial = low + (high - low + 1) / 2;
            }
            return best;
        }

        internal readonly struct PlanResult
        {
            internal readonly Dictionary<int, int> Targets;
            internal readonly long PlannedFinalDelta;
            internal readonly long TotalRunCapacity;
            internal readonly long TotalFloorCapacity;
            internal readonly bool HasExactFloorCapacity;
            internal readonly bool ExhaustedRunCapacity;

            internal PlanResult(
                Dictionary<int, int> targets,
                long plannedFinalDelta,
                long totalRunCapacity,
                long totalFloorCapacity,
                bool hasExactFloorCapacity,
                bool exhaustedRunCapacity)
            {
                Targets = targets;
                PlannedFinalDelta = plannedFinalDelta;
                TotalRunCapacity = totalRunCapacity;
                TotalFloorCapacity = totalFloorCapacity;
                HasExactFloorCapacity = hasExactFloorCapacity;
                ExhaustedRunCapacity = exhaustedRunCapacity;
            }
        }

        private sealed class ReductionCandidate
        {
            internal MeasuredMeshResponse Mesh = null!;
            internal int Current, Produced, Floor, FloorOutput, Capacity, Share;
            internal int Floor25, Floor50, FloorFull;
            internal int Cap25, Cap50, CapFull;
            internal long Weight;
            internal double Scale;
        }

        private sealed class IncreaseCandidate
        {
            internal MeasuredMeshResponse Mesh = null!;
            internal int Current, Produced, Ceiling, CeilingOutput, Capacity, Share;
            internal long Weight;
            internal double Scale;
        }

        private static void PrewarmMissingProfiles(
            IReadOnlyList<MeasuredMeshResponse> meshes,
            IReadOnlyList<int> requiredTargets,
            Func<bool>? cancel)
        {
            var pendingMeshes = new List<MeasuredMeshResponse>();
            var requests = new List<(Mesh Source, int MinimumTarget, MeshSimplifierOptions Options, System.Collections.BitArray? Bones, ProtectedVertexSelection? Protection, FaQemInputs? Inputs)>();
            for (var i = 0; i < meshes.Count; i++)
            {
                var mesh = meshes[i];
                if (mesh.NeedsFullProfileFor(requiredTargets[i]) && mesh.TryGetBatchProfileRequest(out var req))
                {
                    pendingMeshes.Add(mesh);
                    requests.Add(req);
                }
            }
            if (requests.Count <= 1) return;
            if (cancel?.Invoke() == true) throw new OperationCanceledException();
            var profiles = MeshSimplifier.MeasureFaQemCountsBatch(requests, useMeshUtility: true);
            for (var i = 0; i < pendingMeshes.Count; i++)
                pendingMeshes[i].SetCountProfile(profiles[i]);
        }

        private static PlanResult PlanReductionsDetailed(IReadOnlyList<MeasuredMeshResponse> meshes,
            IReadOnlyList<int> targets, long reduction, Func<bool>? cancel,
            IReadOnlyList<int>? startingTargets, IReadOnlyList<int>? startingOutputs,
            IReadOnlyDictionary<int, double>? finalScales,
            IReadOnlyDictionary<int, AvatarMeshRole>? roles = null)
        {
            var probeFloors = new int[meshes.Count];
            for (var i = 0; i < meshes.Count; i++)
            {
                var current = targets[meshes[i].Index];
                var start = startingTargets?[meshes[i].Index] ?? current;
                var effectiveStart = Math.Min(start, meshes[i].SourceCount);
                probeFloors[i] = (meshes[i].AllowsProtectedFloorFitting || meshes[i].EnforcesProtectionFloor)
                    ? 0
                    : Math.Max(1, (int)Math.Ceiling(effectiveStart * .75));
            }
            PrewarmMissingProfiles(meshes, probeFloors, cancel);

            var candidates = new List<ReductionCandidate>();
            long totalRunCapacity = 0;
            long totalFloorCapacity = 0;
            var hasExactFloorCapacity = meshes.Count > 0;
            for (var i = 0; i < meshes.Count; i++)
            {
                var mesh = meshes[i];
                if (cancel?.Invoke() == true) throw new OperationCanceledException();
                var current = targets[mesh.Index];
                var effectiveCurrent = Math.Min(current, mesh.SourceCount);
                var start = startingTargets?[mesh.Index] ?? current;
                var effectiveStart = Math.Min(start, mesh.SourceCount);
                var scale = finalScales != null && finalScales.TryGetValue(mesh.Index, out var observed) &&
                    observed >= .125 && observed <= 8 ? observed : 1;
                var produced = mesh.Measure(current);
                if (mesh.EnforcesProtectionFloor && mesh.NeedsFullProfileFor(0))
                    mesh.Measure(0);

                FaQemCountProfile? fullProfile = mesh.CountProfile is { MinimumTarget: 0 } fp ? fp : null;
                var protectedFloor = fullProfile != null ? fullProfile.ProtectedFloorCount : 0;
                if (fullProfile != null)
                {
                    var absRoom = Math.Max(0, produced - protectedFloor);
                    totalFloorCapacity += (long)Math.Floor(absRoom * scale);
                }
                else
                {
                    hasExactFloorCapacity = false;
                }

                // Tier 1: gentle 25% per-run limit across all unlocked meshes (strict ceiling
                // for unprotected / non-FA-QEM meshes). Never erode starting baselines across
                // verification passes of the same run, and never cross a FA-QEM protection floor.
                var startOutput = startingOutputs != null && startingOutputs[mesh.Index] >= 0
                    ? startingOutputs[mesh.Index] : produced;
                var minProtectedTarget = mesh.EnforcesProtectionFloor && fullProfile != null ? Math.Max(1, protectedFloor) : 1;
                var floor25 = Math.Max(minProtectedTarget, (int)Math.Ceiling(effectiveStart * .75));
                var minProtectedOutput = mesh.EnforcesProtectionFloor && fullProfile != null ? protectedFloor : 0;
                var outputRoom25 = Math.Max(0, produced - Math.Max(minProtectedOutput, (int)Math.Ceiling(startOutput * .75)));
                var floorOutput25 = effectiveCurrent > floor25 && outputRoom25 > 0 ? mesh.Measure(floor25) : produced;
                var cap25 = effectiveCurrent > floor25 && outputRoom25 > 0
                    ? (int)Math.Min(int.MaxValue, Math.Floor(Math.Min(outputRoom25, Math.Max(0, produced - floorOutput25)) * scale))
                    : 0;

                // Tiers 2 & 3 (50%, then down to the exact FA-QEM protection floor): available
                // only for protection-guarded FA-QEM meshes with complete count profiles, so
                // Auto Adjust can reach tight budgets (e.g., 70k under Extreme) without weakening
                // any geometry, seam, skinning, joint, or mask protection.
                var floor50 = floor25;
                var floorFull = floor25;
                var cap50 = cap25;
                var capFull = cap25;
                if (mesh.AllowsProtectedFloorFitting && fullProfile != null)
                {
                    var protFloor = Math.Max(1, protectedFloor);
                    if (effectiveCurrent > protFloor && produced > protectedFloor)
                    {
                        floor50 = Math.Max(protFloor, (int)Math.Ceiling(effectiveStart * .50));
                        var outputRoom50 = Math.Max(0, produced - Math.Max(protectedFloor, (int)Math.Ceiling(startOutput * .50)));
                        var floorOutput50 = effectiveCurrent > floor50 && outputRoom50 > 0 ? mesh.Measure(floor50) : produced;
                        cap50 = Math.Max(cap25, effectiveCurrent > floor50 && outputRoom50 > 0
                            ? (int)Math.Min(int.MaxValue, Math.Floor(Math.Min(outputRoom50, Math.Max(0, produced - floorOutput50)) * scale))
                            : 0);

                        floorFull = protFloor;
                        capFull = Math.Max(cap50,
                            (int)Math.Min(int.MaxValue, Math.Floor((produced - protectedFloor) * scale)));
                    }
                }

                if (capFull <= 0) continue;
                totalRunCapacity += capFull;
                var reductionMult = roles != null && roles.TryGetValue(mesh.Index, out var meshRole)
                    ? AvatarProtectionPreset.GetReductionBudgetMultiplier(meshRole)
                    : 1.0d;
                candidates.Add(new ReductionCandidate
                {
                    Mesh = mesh,
                    Current = effectiveCurrent,
                    Produced = produced,
                    Floor = floor25,
                    FloorOutput = floorOutput25,
                    Capacity = capFull,
                    Floor25 = floor25,
                    Floor50 = floor50,
                    FloorFull = floorFull,
                    Cap25 = cap25,
                    Cap50 = cap50,
                    CapFull = capFull,
                    Weight = Math.Max(1L, (long)Math.Round(Math.Max(1, effectiveStart) * reductionMult * 100.0d)),
                    Scale = scale,
                });
            }

            // Water-fill measured capacity in proportion to the user's starting
            // allocations: first within the gentle 25% tier, then 50%, then down to
            // exact FA-QEM protection floors only if earlier tiers could not fit the budget.
            var remaining = reduction;
            void WaterFillTier(Func<ReductionCandidate, int> tierCapacity)
            {
                while (remaining > 0)
                {
                    var active = candidates.Where(c => c.Share < tierCapacity(c)).ToArray();
                    if (active.Length == 0) break;
                    var weight = active.Sum(c => c.Weight);
                    var passRemaining = remaining;
                    foreach (var c in active)
                    {
                        var cap = tierCapacity(c);
                        var share = (int)Math.Min(remaining, Math.Min(cap - c.Share,
                            Math.Max(1L, (long)(passRemaining * (double)c.Weight / weight))));
                        c.Share += share;
                        remaining -= share;
                        if (remaining == 0) break;
                    }
                }
            }
            WaterFillTier(c => c.Cap25);
            WaterFillTier(c => c.Cap50);
            WaterFillTier(c => c.CapFull);

            var plan = new Dictionary<int, int>();
            long plannedFinalDelta = 0;
            foreach (var c in candidates.Where(c => c.Share > 0))
            {
                var rawShare = (int)Math.Min(int.MaxValue, Math.Floor(c.Share / c.Scale));
                var best = c.Current;
                var bestGain = 0;
                var effectiveFloor = c.Share <= c.Cap25 ? c.Floor25 : c.Share <= c.Cap50 ? c.Floor50 : c.FloorFull;

                if (c.Mesh.CountProfile is { } profile && effectiveFloor >= profile.MinimumTarget)
                {
                    if (profile.TryFindReductionTarget(c.Produced, effectiveFloor, c.Current, rawShare, out var exactTarget, out var exactOutput))
                    {
                        best = exactTarget;
                        bestGain = c.Produced - exactOutput;
                        c.Mesh.Measure(best);
                    }
                }
                else
                {
                    var lower = c.Floor;
                    var upper = c.Current;
                    var lowerGain = c.Produced - c.FloorOutput;
                    var upperGain = 0;
                    var bisectPlateau = false;
                    if (lowerGain <= rawShare) { best = lower; bestGain = lowerGain; }
                    for (var attempt = 0; bestGain < rawShare && upper - lower > 1 && attempt < 8; attempt++)
                    {
                        if (cancel?.Invoke() == true) throw new OperationCanceledException();
                        var fraction = !bisectPlateau && lowerGain > upperGain
                            ? Math.Max(0, Math.Min(1, (rawShare - upperGain) / (double)(lowerGain - upperGain))) : .5;
                        var offset = Math.Max(1, Math.Min(upper - lower - 1, (int)Math.Round((upper - lower) * fraction)));
                        var trial = upper - offset;
                        var gain = c.Produced - c.Mesh.Measure(trial);
                        // Interpolation can repeatedly land on a protection plateau.
                        // Bisect next time to leave it. Keep the search bounded, like
                        // manual output edits; FA-QEM probes use its cached count trace.
                        bisectPlateau = gain == lowerGain || gain == upperGain;
                        if (gain > bestGain && gain <= rawShare) { best = trial; bestGain = gain; }
                        if (gain > rawShare) { lower = trial; lowerGain = gain; }
                        else { upper = trial; upperGain = gain; }
                    }
                }

                if (bestGain > 0)
                {
                    plan[c.Mesh.Index] = best;
                    plannedFinalDelta -= (long)Math.Floor(bestGain * c.Scale);
                }
            }
            return new PlanResult(plan, plannedFinalDelta, totalRunCapacity, totalFloorCapacity, hasExactFloorCapacity, remaining > 0);
        }

        // No targets are changed here. A candidate earns budget only from measured
        // output changes. Flat, reversed, or wildly discontinuous probes earn none.
        internal static Dictionary<int, int> Plan(IReadOnlyList<MeasuredMeshResponse> meshes,
            IReadOnlyList<int> targets, long outputChange, Func<bool>? cancel = null,
            IReadOnlyList<int>? startingTargets = null, IReadOnlyList<int>? startingOutputs = null,
            IReadOnlyDictionary<int, double>? finalScales = null,
            IReadOnlyDictionary<int, AvatarMeshRole>? roles = null)
            => PlanDetailed(meshes, targets, outputChange, cancel, startingTargets, startingOutputs, finalScales, roles).Targets;

        internal static PlanResult PlanDetailed(IReadOnlyList<MeasuredMeshResponse> meshes,
            IReadOnlyList<int> targets, long outputChange, Func<bool>? cancel = null,
            IReadOnlyList<int>? startingTargets = null, IReadOnlyList<int>? startingOutputs = null,
            IReadOnlyDictionary<int, double>? finalScales = null,
            IReadOnlyDictionary<int, AvatarMeshRole>? roles = null)
        {
            if (outputChange < 0)
                return PlanReductionsDetailed(meshes, targets, -outputChange, cancel, startingTargets, startingOutputs, finalScales, roles);
            if (outputChange == 0)
                return new PlanResult(new Dictionary<int, int>(), 0, 0, 0, false, false);
            return PlanIncreasesDetailed(meshes, targets, outputChange, cancel, finalScales, roles);
        }

        private static PlanResult PlanIncreasesDetailed(IReadOnlyList<MeasuredMeshResponse> meshes,
            IReadOnlyList<int> targets, long increase, Func<bool>? cancel,
            IReadOnlyDictionary<int, double>? finalScales,
            IReadOnlyDictionary<int, AvatarMeshRole>? roles = null)
        {
            var candidates = new List<IncreaseCandidate>();
            long totalRunCapacity = 0;
            foreach (var mesh in meshes)
            {
                if (cancel?.Invoke() == true) throw new OperationCanceledException();
                var scale = finalScales != null && finalScales.TryGetValue(mesh.Index, out var observed) &&
                    observed >= .125 && observed <= 8 ? observed : 1;
                var maxMeshIncrease = (long)Math.Floor(increase / scale);
                if (maxMeshIncrease <= 0) continue;

                var current = targets[mesh.Index];
                var produced = mesh.Measure(current);
                var ceiling = mesh.SourceCount;
                if (current >= ceiling || produced >= ceiling) continue;

                int probeCeiling;
                if (mesh.CountProfile != null)
                {
                    probeCeiling = ceiling;
                }
                else
                {
                    // Start probing above produced so meshes currently sitting below
                    // their protection floor are not blind-spotted by a flat plateau.
                    var baseStart = Math.Max(current, produced);
                    var room = ceiling - baseStart;
                    if (room <= 0) continue;
                    var step = (int)Math.Min(room, Math.Max(1L, Math.Max(baseStart / 4, maxMeshIncrease)));
                    probeCeiling = baseStart + step;
                }

                var ceilingOutput = mesh.Measure(probeCeiling);
                var rawCapacity = ceilingOutput - produced;
                if (rawCapacity <= 0) continue;
                var capacity = (int)Math.Min(int.MaxValue, Math.Floor(rawCapacity * scale));
                if (capacity <= 0) continue;

                totalRunCapacity += capacity;
                var increaseMult = roles != null && roles.TryGetValue(mesh.Index, out var meshRole)
                    ? AvatarProtectionPreset.GetIncreaseBudgetMultiplier(meshRole)
                    : 1.0d;
                candidates.Add(new IncreaseCandidate
                {
                    Mesh = mesh,
                    Current = current,
                    Produced = produced,
                    Ceiling = probeCeiling,
                    CeilingOutput = ceilingOutput,
                    Capacity = capacity,
                    Weight = Math.Max(1L, (long)Math.Round(Math.Max(1, rawCapacity) * increaseMult * 100.0d)),
                    Scale = scale,
                });
            }

            // Water-fill increase capacity proportionally to each mesh's available
            // headroom toward its source geometry instead of dumping into one mesh.
            var remaining = increase;
            while (remaining > 0)
            {
                var active = candidates.Where(c => c.Share < c.Capacity).ToArray();
                if (active.Length == 0) break;
                var weight = active.Sum(c => c.Weight);
                var passRemaining = remaining;
                foreach (var c in active)
                {
                    var share = (int)Math.Min(remaining, Math.Min(c.Capacity - c.Share,
                        Math.Max(1L, (long)(passRemaining * (double)c.Weight / weight))));
                    c.Share += share;
                    remaining -= share;
                    if (remaining == 0) break;
                }
            }

            var plan = new Dictionary<int, int>();
            long plannedFinalDelta = 0;
            foreach (var c in candidates.Where(c => c.Share > 0))
            {
                var rawShare = (int)Math.Min(int.MaxValue, Math.Floor(c.Share / c.Scale));
                if (rawShare <= 0) continue;

                var bestTarget = c.Current;
                long bestGain = 0;

                if (c.Mesh.CountProfile is { } profile && c.Ceiling >= profile.MinimumTarget)
                {
                    if (profile.TryFindIncreaseTarget(c.Produced, c.Current + 1, c.Ceiling, rawShare, out var exactTarget, out var exactOutput))
                    {
                        bestTarget = exactTarget;
                        bestGain = exactOutput - c.Produced;
                        c.Mesh.Measure(bestTarget);
                    }
                }
                else
                {
                    var lower = c.Current;
                    var upper = c.Ceiling;
                    long lowerGain = 0;
                    long upperGain = c.CeilingOutput - c.Produced;
                    if (upperGain <= rawShare)
                    {
                        bestTarget = upper;
                        bestGain = upperGain;
                    }
                    else
                    {
                        // If current sits below a floor plateau (produced > current), probe produced first
                        // to collapse the flat plateau in one step without skipping offset curves.
                        if (c.Produced > lower && c.Produced < upper)
                        {
                            if (cancel?.Invoke() == true) throw new OperationCanceledException();
                            var floorEdgeGain = (long)(c.Mesh.Measure(c.Produced) - c.Produced);
                            if (floorEdgeGain > bestGain && floorEdgeGain <= rawShare)
                            {
                                bestTarget = c.Produced;
                                bestGain = floorEdgeGain;
                            }
                            if (floorEdgeGain > rawShare) { upper = c.Produced; upperGain = floorEdgeGain; }
                            else { lower = c.Produced; lowerGain = floorEdgeGain; }
                        }

                        var bisectPlateau = false;
                        for (var attempt = 0; bestGain < rawShare && upper - lower > 1 && attempt < 8; attempt++)
                        {
                            var width = upper - lower;
                            var fraction = !bisectPlateau && upperGain > lowerGain
                                ? Math.Max(0, Math.Min(1, (rawShare - lowerGain) / (double)(upperGain - lowerGain))) : .5;
                            var offset = Math.Max(1, Math.Min(width - 1, (int)Math.Round(width * fraction)));
                            var midpoint = lower + offset;
                            if (midpoint == lower || midpoint == upper) break;
                            if (cancel?.Invoke() == true) throw new OperationCanceledException();
                            var middleGain = (long)(c.Mesh.Measure(midpoint) - c.Produced);
                            bisectPlateau = middleGain == lowerGain || middleGain == upperGain;
                            if (middleGain > bestGain && middleGain <= rawShare)
                            {
                                bestTarget = midpoint;
                                bestGain = middleGain;
                            }
                            if (middleGain == rawShare) break;
                            if (middleGain > rawShare) { upper = midpoint; upperGain = middleGain; }
                            else { lower = midpoint; lowerGain = middleGain; }
                        }
                    }
                }

                // Increases cannot overshoot.
                if (bestGain <= 0 || bestGain > rawShare) continue;
                plan[c.Mesh.Index] = bestTarget;
                plannedFinalDelta += (long)Math.Floor(bestGain * c.Scale);
            }

            return new PlanResult(plan, plannedFinalDelta, totalRunCapacity, totalRunCapacity, false, remaining > 0);
        }
    }
}
