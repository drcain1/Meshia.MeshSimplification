#nullable enable
#if ENABLE_MODULAR_AVATAR

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using static MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider;
using nadena.dev.ndmf;
using nadena.dev.ndmf.platform;
using nadena.dev.ndmf.preview;
using nadena.dev.ndmf.runtime;
using UnityEngine.UIElements;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    internal partial class MeshiaCascadingAvatarMeshSimplifierEditor
    {
        internal enum BuildFitStop
        {
            Measured, WithinBudget, Cancelled, Failed, NoProgress, NoCapacity, Limit
        }

        private readonly struct NoCapacityDiagnostic
        {
            internal readonly bool Valid;
            internal readonly bool BlockedByProtections;
            internal readonly bool BlockedBySafetyLimit;
            internal readonly long LowestReachable;

            internal NoCapacityDiagnostic(bool blockedByProtections, bool blockedBySafetyLimit, long lowestReachable)
            {
                Valid = true;
                BlockedByProtections = blockedByProtections;
                BlockedBySafetyLimit = blockedBySafetyLimit;
                LowestReachable = lowestReachable;
            }
        }

        private static string FormatNoCapacityReason(int budget, NoCapacityDiagnostic diagnostic)
        {
            if (diagnostic.Valid && diagnostic.BlockedByProtections)
            {
                return Format(
                    "Cannot reach {0:N0} with current settings (lowest reachable: ~{1:N0}). Kept the starting allocations; review exclusions, locks, unmapped meshes, or protections.",
                    budget, diagnostic.LowestReachable);
            }
            if (diagnostic.Valid && diagnostic.BlockedBySafetyLimit)
            {
                return Tr("Needs a larger reduction than Auto Adjust's 25% per-run safety limit. Kept the starting allocations; lower allocations manually or relax protections.");
            }
            return Tr("Cannot safely fit this budget. Kept the starting allocations; review exclusions, locks, or protections.");
        }

        // A fitting run commits only a verified target-range result. All other
        // exits roll back every trial, not merely the last unsuccessful step.
        internal static BuildFitStop RunBoundedBuildFit(bool autoAdjust, int budget,
            Func<int, bool> cancelBeforeBuild, Func<int?> measure, Func<bool> correct, Action? rollback = null,
            int? initialEstimate = null)
        {
            var maxBuilds = autoAdjust ? 4 : 1;
            long previousDistance = long.MaxValue;
            var attemptedCorrection = false;
            BuildFitStop Finish(BuildFitStop stop)
            {
                if (attemptedCorrection && stop != BuildFitStop.WithinBudget && stop != BuildFitStop.Measured)
                    rollback?.Invoke();
                return stop;
            }
            try
            {
                if (cancelBeforeBuild(0)) return Finish(BuildFitStop.Cancelled);
                if (autoAdjust && initialEstimate.HasValue &&
                    (initialEstimate.Value > budget || (long)budget - initialEstimate.Value > Math.Max(1, budget / 1000)))
                {
                    // Planning may use the last build plus measured mesh changes.
                    // It never counts as verification, including when no safe
                    // correction is found. Always run the complete pipeline next.
                    attemptedCorrection = true;
                    correct();
                }
                for (var pass = 0; pass < maxBuilds; pass++)
                {
                    var measured = measure();
                    if (!measured.HasValue) return Finish(BuildFitStop.Failed);
                    if (!autoAdjust) return Finish(BuildFitStop.Measured);
                    var excess = (long)measured.Value - budget;
                    var distance = excess > 0 ? excess : Math.Max(0, -excess - Math.Max(1, budget / 1000));
                    if (distance == 0) return Finish(BuildFitStop.WithinBudget);
                    if (distance >= previousDistance) return Finish(BuildFitStop.NoProgress);
                    if (pass + 1 == maxBuilds) return Finish(BuildFitStop.Limit);
                    if (cancelBeforeBuild(pass + 1)) return Finish(BuildFitStop.Cancelled);
                    attemptedCorrection = true;
                    if (!correct()) return Finish(excess <= 0 ? BuildFitStop.WithinBudget : BuildFitStop.NoCapacity);
                    previousDistance = distance;
                }
                return Finish(BuildFitStop.Limit);
            }
            catch
            {
                if (attemptedCorrection) rollback?.Invoke();
                throw;
            }
        }

        private void AnalyzeNdmfBuild(Button button)
        {
            if (s_analysisInProgress) return;
            CancelPendingOutputEdit();
            CutMeshPreparation.Invalidate();
            lastAnalysisReduction = 0;
            lastAnalysisRunMessage = string.Empty;
            lastNoCapacityDiagnostic = default;
            var avatarRoot = RuntimeUtil.FindAvatarInParents(Target.transform);
            if (avatarRoot == null)
            {
                StoreBuildAnalysisResult(Target, new BuildAnalysisResult(
                    0, 0, CurrentAnalysisRevision, "Could not find the avatar root."));
                return;
            }

            var originalButtonText = button.text;
            var previousDisablePreviewDepth = NDMFPreview.DisablePreviewDepth;
            var autoAdjust = Target.AutoAdjustEnabled;
            var maxBuilds = autoAdjust ? 4 : 1;
            var completed = 0;
            var allocatedBeforeBuild = 0;
            var startingAllocations = Target.Entries.Select(entry => entry.TargetTriangleCount).ToArray();
            var startingAllowBelowFloor = Target.Entries.Select(entry => entry.AllowBelowProtectionFloor).ToArray();
            var startingReserve = Target.BuildTriangleReserve;
            fitStartingTargets = (int[])startingAllocations.Clone();
            fitCutBudgetReferences.Clear();
            fitStartingOutputs = null;
            BuildAnalysisResult? startingAnalysis = null;
            var startingAnalysisVerified = false;
            retainedStartingMeshes = null;
            void RestoreStartingAllocations()
            {
                if (Target.BuildTriangleReserve == startingReserve &&
                    Target.Entries.Select(entry => entry.TargetTriangleCount).SequenceEqual(startingAllocations) &&
                    Target.Entries.Select(entry => entry.AllowBelowProtectionFloor).SequenceEqual(startingAllowBelowFloor)) return;
                Undo.RecordObject(Target, Tr("Correct allocations from build"));
                for (var i = 0; i < startingAllocations.Length; i++)
                {
                    Target.Entries[i].TargetTriangleCount = startingAllocations[i];
                    Target.Entries[i].AllowBelowProtectionFloor = startingAllowBelowFloor[i];
                }
                Target.BuildTriangleReserve = startingReserve;
                if (measuredMeshes != retainedStartingMeshes) measuredMeshes?.Dispose();
                measuredMeshes = retainedStartingMeshes;
                EditorUtility.SetDirty(Target);
                serializedObject.Update();
                SessionState.SetInt(AnalysisRevisionSessionKey, CurrentAnalysisRevision + 1);
                DownstreamTriangleEstimator.Invalidate();
                if (startingAnalysis is { } baseline)
                    StoreBuildAnalysisResult(Target, new BuildAnalysisResult(baseline.TriangleCount,
                        baseline.EstimatedBeforeDownstreamTriangleCount,
                        startingAnalysisVerified ? CurrentAnalysisRevision : baseline.Revision, baseline.Error, baseline.Allocations));
            }
            Undo.IncrementCurrentGroup();
            var undoGroup = Undo.GetCurrentGroup();
            s_analysisInProgress = true;
            NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth + 1;
            button.SetEnabled(false);
            button.text = Tr("Analyzing...");
            SetAnalyzeButtonHighlight(button, false);
            var previousSession = NdmfPlugin.ActiveAnalysisSession;
            var analysisSession = new NdmfPlugin.AnalysisBuildSession(
                recordFullProfilesForFullDetail: autoAdjust,
                cacheOutputs: autoAdjust);
            NdmfPlugin.ActiveAnalysisSession = analysisSession;
            try
            {
                // Keep a genuine baseline for rollback. A projected count must
                // never be stored or restored as a verified build result.
                // Old allocations were made before permanent cuts were visible to
                // Meshia. Obtain their untouched build baseline before any fitting.
                var needsCutMigration = Target.Entries.Any(entry => entry.Enabled && !entry.Fixed &&
                    entry.CutBudgetVersion == 0 && entry.GetTargetRenderer(Target) is { } renderer &&
                    RendererUtility.GetMesh(renderer) is { } mesh &&
                    CutMeshPreparation.PreparedTriangleCount(renderer, mesh,
                        entry.CreateTarget(mesh.GetTriangleCount()), entry.Options) < mesh.GetTriangleCount());
                var prepared = needsCutMigration ? null : PrepareBuildEstimate();
                if (prepared.HasValue)
                {
                    if (TryGetBuildAnalysisResult(Target, out var previous))
                    {
                        startingAnalysis = previous;
                        startingAnalysisVerified = IsAnalysisCurrent(previous, CaptureAllocations());
                    }
                    retainedStartingMeshes = measuredMeshes;
                    fitStartingOutputs = prepared.Value.Allocations?.Outputs;
                }
                allocatedBeforeBuild = GetTotalSimplifiedTriangleCount(false);
                var stop = RunBoundedBuildFit(autoAdjust, Target.TargetTriangleCount,
                    pass => EditorUtility.DisplayCancelableProgressBar("Meshia",
                        Format("Analyzing build {0} of {1}. Cancel stops before the next build.", pass + 1, maxBuilds),
                        (float)pass / maxBuilds),
                    () =>
                    {
                        lastAnalysisReduction = 0;
                        allocatedBeforeBuild = GetTotalSimplifiedTriangleCount(false);
                        prepared = null;
                        var analysis = MeasureNdmfBuild(avatarRoot.gameObject);
                        StoreBuildAnalysisResult(Target, analysis);
                        if (completed == 0 && string.IsNullOrEmpty(analysis.Error) &&
                            Target.Entries.Select(entry => entry.TargetTriangleCount).SequenceEqual(startingAllocations) &&
                            Target.BuildTriangleReserve == startingReserve)
                        {
                            startingAnalysis = analysis;
                            startingAnalysisVerified = true;
                            fitStartingOutputs = analysis.Allocations?.Outputs?.ToArray();
                            if (fitStartingOutputs != null && fitStartingTargets != null)
                                MeasuredMeshBudget.RebaseCutBudgets(fitStartingTargets, fitStartingOutputs, fitCutBudgetReferences);
                            if (retainedStartingMeshes != measuredMeshes) retainedStartingMeshes?.Dispose();
                            retainedStartingMeshes = measuredMeshes;
                        }
                        completed++;
                        return string.IsNullOrEmpty(analysis.Error) ? (int?)analysis.TriangleCount : null;
                    },
                    () => ApplyAnalyzedBudgetCorrection(allocatedBeforeBuild, prepared),
                    RestoreStartingAllocations, prepared?.TriangleCount);
                if (stop != BuildFitStop.WithinBudget && stop != BuildFitStop.Measured)
                    failedEstimate = string.Empty;
                if (stop == BuildFitStop.WithinBudget)
                {
                    var hasOverSourceTargets = false;
                    if (autoAdjust)
                    {
                        for (var i = 0; i < Target.Entries.Count; i++)
                        {
                            var entry = Target.Entries[i];
                            if (!entry.Enabled || entry.Fixed) continue;
                            if (TryGetOriginalIndexBuildMesh(i, out var buildMesh) &&
                                entry.TargetTriangleCount > buildMesh.SourceCount)
                            {
                                hasOverSourceTargets = true;
                                break;
                            }
                        }
                    }
                    if (fitCutBudgetReferences.Count != 0 || hasOverSourceTargets)
                    {
                        Undo.RecordObject(Target, Tr("Correct allocations from build"));
                        foreach (var index in fitCutBudgetReferences.Keys) Target.Entries[index].CutBudgetVersion = 1;
                        if (hasOverSourceTargets)
                        {
                            var allocatedBeforeClamp = GetTotalSimplifiedTriangleCount(false);
                            for (var i = 0; i < Target.Entries.Count; i++)
                            {
                                var entry = Target.Entries[i];
                                if (!entry.Enabled || entry.Fixed) continue;
                                if (TryGetOriginalIndexBuildMesh(i, out var buildMesh) &&
                                    entry.TargetTriangleCount > buildMesh.SourceCount)
                                {
                                    var previousTarget = entry.TargetTriangleCount;
                                    var clampedTarget = buildMesh.SourceCount;
                                    entry.TargetTriangleCount = clampedTarget;
                                    if (buildMesh.TryGetOutput(previousTarget, out var previousOutput) &&
                                        !buildMesh.Outputs.ContainsKey(clampedTarget))
                                    {
                                        buildMesh.Outputs[clampedTarget] = previousOutput;
                                    }
                                }
                            }
                            var clampedExcess = Math.Max(0L, (long)allocatedBeforeClamp - GetTotalSimplifiedTriangleCount(false));
                            if (clampedExcess > 0L && Target.BuildTriangleReserve < 0)
                            {
                                Target.BuildTriangleReserve = (int)Math.Min(0L, (long)Target.BuildTriangleReserve + clampedExcess);
                            }
                            if (TryGetBuildAnalysisResult(Target, out var latestAnalysis) &&
                                string.IsNullOrEmpty(latestAnalysis.Error) &&
                                latestAnalysis.Allocations is { } latestAllocations)
                            {
                                var updatedCounts = latestAllocations.Counts.ToArray();
                                for (var i = 0; i < updatedCounts.Length && i < Target.Entries.Count; i++)
                                {
                                    if (TryGetSimplifiedTriangleCount(Target.Entries[i], false, out var refreshedCount))
                                        updatedCounts[i] = refreshedCount;
                                }
                                var updatedAllocations = new AllocationSnapshot
                                {
                                    Counts = updatedCounts,
                                    Outputs = latestAllocations.Outputs.ToArray(),
                                    Settings = latestAllocations.Settings,
                                    EntrySettings = latestAllocations.EntrySettings.ToArray(),
                                    UnmappedRenderers = latestAllocations.UnmappedRenderers,
                                    HasPreDownstreamTriangleCount = latestAllocations.HasPreDownstreamTriangleCount,
                                    PreDownstreamTriangleCount = latestAllocations.PreDownstreamTriangleCount,
                                    AvatarState = latestAllocations.AvatarState,
                                };
                                StoreBuildAnalysisResult(Target, new BuildAnalysisResult(
                                    latestAnalysis.TriangleCount,
                                    latestAnalysis.EstimatedBeforeDownstreamTriangleCount,
                                    latestAnalysis.Revision,
                                    latestAnalysis.Error,
                                    updatedAllocations));
                            }
                        }
                        EditorUtility.SetDirty(Target);
                        serializedObject.Update();
                    }
                }
                var reason = stop switch
                {
                    BuildFitStop.WithinBudget => Tr("Within budget."),
                    BuildFitStop.Cancelled => Tr("Cancelled. Kept the allocations from before this run."),
                    BuildFitStop.Failed => Tr("A trial build failed. Kept the starting allocations; any displayed baseline result belongs to those settings."),
                    BuildFitStop.NoProgress => Tr("Fitting stopped improving. Restored all allocations and the allowance from before this run."),
                    BuildFitStop.NoCapacity => FormatNoCapacityReason(Target.TargetTriangleCount, lastNoCapacityDiagnostic),
                    BuildFitStop.Limit => Tr("Reached the four-build limit without fitting. Restored the starting allocations and their measured result."),
                    _ => string.Empty,
                };
                lastAnalysisRunMessage = Format("Builds analyzed: {0}.", completed) + " " + reason;
                lastAnalysisRunRevision = CurrentAnalysisRevision;
            }
            catch (OperationCanceledException)
            {
                RestoreStartingAllocations();
                lastAnalysisRunMessage = Tr("Cancelled. Kept the allocations from before this run.");
                lastAnalysisRunRevision = CurrentAnalysisRevision;
            }
            catch (Exception exception)
            {
                RestoreStartingAllocations();
                Debug.LogException(exception, Target);
                lastAnalysisRunMessage = Tr("Analysis interrupted. Restored the starting allocations; analyze again if their result is out of date.");
                lastAnalysisRunRevision = CurrentAnalysisRevision;
                failedEstimate = string.Empty;
            }
            finally
            {
                NdmfPlugin.ActiveAnalysisSession = previousSession;
                analysisSession.Dispose();
                EditorUtility.ClearProgressBar();
                NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth;
                button.text = originalButtonText;
                button.SetEnabled(true);
                if (retainedStartingMeshes != measuredMeshes) retainedStartingMeshes?.Dispose();
                retainedStartingMeshes = null;
                fitStartingTargets = fitStartingOutputs = null;
                fitCutBudgetReferences.Clear();
                try
                {
                    // Drain generated Undo records while the analysis guard is active.
                    Undo.FlushUndoRecordObjects();
                    Undo.CollapseUndoOperations(undoGroup);
                }
                finally
                {
                    EditorApplication.delayCall += CompleteTriangleAnalysis;
                    UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
                }
            }
        }

        private BuildAnalysisResult MeasureNdmfBuild(GameObject avatarRoot)
        {
            var allocations = CaptureAllocations();
            var previousInputsValid = HasMeasuredInputs(allocations.Settings);
            EnsureFinalResponseSettings(allocations.Settings);
            allocations.Outputs = Enumerable.Repeat(-1, Target.Entries.Count).ToArray();
            var captured = new MeasuredMeshSet
            {
                Settings = allocations.Settings,
                AvatarState = allocations.AvatarState,
                InputRevision = meshInputRevision,
                ExternalInputRevision = externalInputRevision,
                EntrySettings = allocations.EntrySettings,
                EntryRendererIds = Target.Entries.Select(e => e.GetTargetRenderer(Target)?.GetInstanceID() ?? 0).ToArray(),
                EntryRendererPaths = Target.Entries.Select(e => e.RendererObjectReference.referencePath ?? string.Empty).ToArray(),
            };
            GameObject? clone = null;
            MeshiaCascadingAvatarMeshSimplifier? cloneComponent = null;
            var simplifiedCloneRenderers = new System.Collections.Generic.Dictionary<Renderer, int>();
            void CaptureMesh(GameObject root, Renderer renderer, Mesh source, MeshSimplificationTarget targetValue,
                MeshSimplifierOptions options, System.Collections.BitArray? preserve, Mesh output, FaQemCountProfile? profile,
                ProtectedVertexSelection? protection, FaQemInputs? faQemInputs)
            {
                if (root != clone) return;
                var produced = output.GetTriangleCount();
                simplifiedCloneRenderers[renderer] = produced;
                if (cloneComponent == null) return;
                var index = cloneComponent.Entries.FindIndex(entry => entry.Enabled && entry.GetTargetRenderer(cloneComponent) == renderer);
                if (index < 0) return;
                var entry = Target.Entries[index];
                var uncutSource = RendererUtility.GetMesh(renderer);
                if (protection == null && fitStartingTargets != null && entry.CutBudgetVersion == 0 && !entry.Fixed &&
                    !fitCutBudgetReferences.ContainsKey(index) && uncutSource != null &&
                    source.GetTriangleCount() < uncutSource.GetTriangleCount())
                {
                    var legacyOutput = new Mesh();
                    try
                    {
                        MeshSimplifier.Simplify(uncutSource, targetValue, options, preserve, legacyOutput);
                        using var legacyCut = CutMeshPreparation.Prepare(renderer, legacyOutput, targetValue, options);
                        fitCutBudgetReferences[index] = legacyCut.Mesh.GetTriangleCount();
                    }
                    finally { DestroyImmediate(legacyOutput); }
                }
                var bones = preserve == null ? null : (System.Collections.BitArray)preserve.Clone();
                var requested = Target.Entries[index].TargetTriangleCount;
                var liveRenderer = entry.GetTargetRenderer(Target);
                var liveRendererId = liveRenderer != null ? liveRenderer.GetInstanceID() : 0;
                var liveUncutSource = liveRenderer != null ? RendererUtility.GetMesh(liveRenderer) : null;
                var liveSourceId = liveUncutSource != null ? liveUncutSource.GetInstanceID() : 0;
                var liveSourceRevision = SourceMeshRevision.Capture(liveUncutSource);
                var liveSourceFingerprint = SourceMeshRevision.ComputeContentFingerprint(liveUncutSource);
                var liveRefPath = entry.RendererObjectReference.referencePath ?? string.Empty;
                var cutPrepared = CutMeshPreparation.Supports(targetValue, options);
                var unsupportedMaskedAlgorithm = protection != null && protection.Count > 0 &&
                    entry.Algorithm != MeshiaCascadingSimplificationAlgorithm.FaQem;
                var sourceCopy = Instantiate(source);
                sourceCopy.hideFlags = HideFlags.HideAndDontSave;
                var ownedByResponse = false;
                try
                {
                    var sourceCount = sourceCopy.GetTriangleCount();
                    MeasuredMeshResponse capturedResponse;
                    if (unsupportedMaskedAlgorithm)
                    {
                        // Non-FA-QEM entries with active masks stay unchanged in build; do not
                        // fabricate reducible FA-QEM curves for budget fitting.
                        capturedResponse = new MeasuredMeshResponse(index, sourceCount, requested, produced,
                            _ => produced, sourceCopy, _ => System.Threading.Tasks.Task.FromResult(produced),
                            cutOverlapVertexRanges: options.CutOverlapVertexRanges, cutPrepared: cutPrepared,
                            rendererInstanceId: liveRendererId, sourceMeshInstanceId: liveSourceId, rendererReferencePath: liveRefPath,
                            sourceMeshRevision: liveSourceRevision, sourceMeshFingerprint: liveSourceFingerprint);
                    }
                    else
                    {
                        var enforcesProtectionFloor = targetValue.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
                            !entry.DisableProtections && !options.AllowUnsafeGeometry;
                        System.Func<System.Threading.Tasks.Task<FaQemCountProfile>>? measureRelaxedAsync =
                            enforcesProtectionFloor && !options.FaQem.Effective.AllowRelaxedFallback
                                ? async () =>
                                {
                                    var relaxedOptions = options;
                                    var relaxedFaQem = relaxedOptions.FaQem.Effective;
                                    relaxedFaQem.AllowRelaxedFallback = true;
                                    relaxedOptions.FaQem = relaxedFaQem;
                                    var replay = await MeshSimplifier.PrepareFaQemReplayAsync(
                                        sourceCopy, relaxedOptions, bones, protection, useMeshUtility: true, faQemInputs: faQemInputs);
                                    return replay.Counts;
                                }
                                : null;
                        capturedResponse = new MeasuredMeshResponse(index, sourceCount, requested, produced, count =>
                        {
                            var destination = new Mesh();
                            try
                            {
                                var trial = targetValue;
                                trial.Value = trial.Kind == MeshSimplificationTargetKind.BlenderDecimateRatio
                                    ? Mathf.Clamp01(count / (float)Math.Max(1, sourceCount)) : count;
                                MeshSimplifier.SimplifyWithReportInternal(sourceCopy, trial, options, bones, destination, protection, useMeshUtility: true, faQemInputs: faQemInputs);
                                return destination.GetTriangleCount();
                            }
                            finally { DestroyImmediate(destination); }
                        }, sourceCopy, async count =>
                        {
                            var destination = new Mesh();
                            try
                            {
                                var trial = targetValue;
                                trial.Value = trial.Kind == MeshSimplificationTargetKind.BlenderDecimateRatio
                                    ? Mathf.Clamp01(count / (float)Math.Max(1, sourceCount)) : count;
                                await MeshSimplifier.SimplifyAsyncInternal(sourceCopy, trial, options, bones, destination, protection: protection, useMeshUtility: true, faQemInputs: faQemInputs);
                                return destination.GetTriangleCount();
                            }
                            finally { DestroyImmediate(destination); }
                        }, profile,
                            targetValue.Kind == MeshSimplificationTargetKind.FaQemTriangleCount
                                ? () => MeshSimplifier.MeasureFaQemCounts(sourceCopy, 0, options, bones, protection, useMeshUtility: true, faQemInputs: faQemInputs) : null,
                            targetValue.Kind == MeshSimplificationTargetKind.FaQemTriangleCount
                                ? () => MeshSimplifier.MeasureFaQemCountsAsyncInternal(sourceCopy, 0, options, bones, protection: protection, useMeshUtility: true, faQemInputs: faQemInputs) : null,
                            cutOverlapVertexRanges: options.CutOverlapVertexRanges,
                            cutPrepared: cutPrepared,
                            batchProfileRequest: targetValue.Kind == MeshSimplificationTargetKind.FaQemTriangleCount
                                ? (sourceCopy, options, bones, protection, faQemInputs) : null,
                            allowsProtectedFloorFitting: enforcesProtectionFloor &&
                                (options.FaQem.Effective.MaxSurfaceDeviation > 0f ||
                                 (faQemInputs?.PerVertexDeviationLimits?.HasAnyLimit ?? false) ||
                                 (faQemInputs?.BlendShapeDeformation != null && !faQemInputs.BlendShapeDeformation.IsEmpty)),
                            rendererInstanceId: liveRendererId, sourceMeshInstanceId: liveSourceId, rendererReferencePath: liveRefPath,
                            sourceMeshRevision: liveSourceRevision, sourceMeshFingerprint: liveSourceFingerprint,
                            enforcesProtectionFloor: enforcesProtectionFloor,
                            measureRelaxedProfileAsync: measureRelaxedAsync);
                    }
                    allocations.Outputs[index] = produced;
                    if (captured.Meshes.TryGetValue(index, out var old)) captured.InvalidateResponse(old);
                    captured.Meshes[index] = capturedResponse;
                    ownedByResponse = true;
                    if (liveRendererId != 0)
                        captured.ByRendererId[liveRendererId] = (capturedResponse, allocations.EntrySettings[index]);
                }
                finally
                {
                    if (!ownedByResponse && sourceCopy != null) DestroyImmediate(sourceCopy);
                }
            }
            var finalTriangleCount = 0;
            var estimate = GetTotalEstimatedFinalTriangleCount(true);
            string? error = null;
            try
            {
                clone = Instantiate(avatarRoot);
                clone.name = $"{avatarRoot.name} (Meshia Triangle Analysis)";
                clone.SetActive(true);
                var componentPath = AnimationUtility.CalculateTransformPath(Target.transform, avatarRoot.transform);
                var cloneTransform = string.IsNullOrEmpty(componentPath) ? clone.transform : clone.transform.Find(componentPath);
                var componentIndex = Array.IndexOf(Target.GetComponents<MeshiaCascadingAvatarMeshSimplifier>(), Target);
                cloneComponent = cloneTransform == null ? null : cloneTransform.GetComponents<MeshiaCascadingAvatarMeshSimplifier>().ElementAtOrDefault(componentIndex);
                var mappedCloneRenderers = new System.Collections.Generic.HashSet<Renderer>();
                foreach (var casc in clone.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(true))
                {
                    if (!casc.enabled) continue;
                    foreach (var entry in casc.Entries)
                    {
                        if (entry.GetTargetRenderer(casc) is { } mapped)
                            mappedCloneRenderers.Add(mapped);
                    }
                }
                foreach (var single in clone.GetComponentsInChildren<MeshiaMeshSimplifier>(true))
                {
                    if (single.enabled && single.TryGetComponent<Renderer>(out var mapped))
                        mappedCloneRenderers.Add(mapped);
                }
                var preBuildClonePaths = new System.Collections.Generic.Dictionary<Renderer, string>();
                var preBuildSourceTris = new System.Collections.Generic.Dictionary<Renderer, int>();
                foreach (var renderer in clone.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer is MeshRenderer or SkinnedMeshRenderer && !RendererUtility.IsEditorOnlyInHierarchy(renderer.gameObject))
                    {
                        preBuildClonePaths[renderer] = AnimationUtility.CalculateTransformPath(renderer.transform, clone.transform);
                        preBuildSourceTris[renderer] = RendererUtility.GetMesh(renderer)?.GetTriangleCount() ?? 0;
                    }
                }
                NdmfPlugin.MeshMeasured += CaptureMesh;
                var buildContext = AvatarProcessor.ProcessAvatar(clone, AmbientPlatform.CurrentPlatform);
                if (!buildContext.Successful) error = "Build reported errors; count may be incomplete.";
                allocations.UnmappedRenderers = CollectUnmappedBuildRenderers(
                    clone, mappedCloneRenderers, preBuildClonePaths, out finalTriangleCount);
                long preDownstreamSum = 0;
                foreach (var pair in preBuildSourceTris)
                {
                    preDownstreamSum += simplifiedCloneRenderers.TryGetValue(pair.Key, out var simplifiedTris)
                        ? simplifiedTris : pair.Value;
                }
                foreach (var pair in simplifiedCloneRenderers)
                {
                    if (!preBuildSourceTris.ContainsKey(pair.Key)) preDownstreamSum += pair.Value;
                }
                allocations.HasPreDownstreamTriangleCount = true;
                allocations.PreDownstreamTriangleCount = (int)Math.Min(int.MaxValue, preDownstreamSum);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception, Target);
                error = exception.Message;
            }
            finally
            {
                NdmfPlugin.MeshMeasured -= CaptureMesh;
                if (clone != null) DestroyImmediate(clone);
                try
                {
                    AvatarProcessor.CleanTemporaryAssets();
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception, Target);
                    error ??= exception.Message;
                }
                // Build plugin Undo records must not invalidate the next sample.
                Undo.FlushUndoRecordObjects();
            }
            if (string.IsNullOrEmpty(error))
            {
                DisposeOnDemandMeshes();
                if (measuredMeshes != retainedStartingMeshes) measuredMeshes?.Dispose();
                measuredMeshes = captured;
                UpdateEntryOrderTracking();
                failedEstimate = string.Empty;
            }
            else captured.Dispose();
            if (previousInputsValid && string.IsNullOrEmpty(error) && TryGetBuildAnalysisResult(Target, out var previous) &&
                string.IsNullOrEmpty(previous.Error) && previous.Allocations is { } before && before.Settings == allocations.Settings)
            {
                if (MeasuredMeshBudget.TryLearnFinalScale(before.Counts, allocations.Counts, before.Outputs, allocations.Outputs,
                    previous.TriangleCount, finalTriangleCount, out var index, out var scale))
                    finalResponseScales[index] = scale;
                else if (index >= 0) finalResponseScales.Remove(index);
            }
            return new BuildAnalysisResult(finalTriangleCount, estimate, CurrentAnalysisRevision, error, allocations);
        }

        internal static UnmappedBuildRenderer[] CollectUnmappedBuildRenderers(
            GameObject builtAvatar,
            System.Collections.Generic.HashSet<Renderer> mappedRenderers,
            System.Collections.Generic.Dictionary<Renderer, string> preBuildPaths,
            out int totalTriangleCount)
        {
            totalTriangleCount = 0;
            var unmapped = new System.Collections.Generic.List<UnmappedBuildRenderer>();
            foreach (var renderer in builtAvatar.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer is not (MeshRenderer or SkinnedMeshRenderer) || RendererUtility.GetMesh(renderer) is not { } mesh)
                    continue;
                var tris = mesh.GetTriangleCount();
                totalTriangleCount += tris;
                if (tris <= 0 || mappedRenderers.Contains(renderer))
                    continue;
                if (preBuildPaths.TryGetValue(renderer, out var relPath))
                {
                    unmapped.Add(new UnmappedBuildRenderer
                    {
                        Name = renderer.name,
                        AvatarRelativePath = relPath,
                        TriangleCount = tris,
                        GeneratedInBuild = false,
                    });
                }
                else if (!renderer.name.StartsWith("$$AAO_", StringComparison.Ordinal))
                {
                    unmapped.Add(new UnmappedBuildRenderer
                    {
                        Name = renderer.name,
                        AvatarRelativePath = string.Empty,
                        TriangleCount = tris,
                        GeneratedInBuild = true,
                    });
                }
            }
            return unmapped
                .OrderByDescending(u => u.TriangleCount)
                .ThenBy(u => u.Name, StringComparer.Ordinal)
                .ToArray();
        }

        private bool TryGetOrCreateEditableMesh(int index, AllocationSnapshot current, out MeasuredMeshResponse mesh)
            => TryGetOrCreateEditableMeshCore(index, current, out mesh, precomputedFingerprint: null);

        private bool TryGetOrCreateEditableMeshCore(
            int index,
            AllocationSnapshot current,
            out MeasuredMeshResponse mesh,
            (ulong H1, ulong H2)? precomputedFingerprint)
        {
            if (!precomputedFingerprint.HasValue &&
                index >= 0 && index < Target.Entries.Count &&
                Target.Entries[index].GetTargetRenderer(Target) is { } currentRenderer &&
                RendererUtility.GetMesh(currentRenderer) is { } currentUncutSource)
            {
                precomputedFingerprint = SourceMeshRevision.ComputeContentFingerprint(currentUncutSource);
            }
            if (TryGetExistingEditableMesh(index, current, out mesh, verifyContentFingerprint: true, precomputedFingerprint: precomputedFingerprint)) return true;
            if (!CanCreateOnDemandMeshCore(index, verifyContentFingerprint: true, precomputedFingerprint: precomputedFingerprint) ||
                index >= current.EntrySettings.Length ||
                !HasCurrentBuildMesh(index, out var buildMesh, verifyContentFingerprint: true, precomputedFingerprint: precomputedFingerprint))
            {
                mesh = null!;
                return false;
            }

            var entry = Target.Entries[index];
            var renderer = entry.GetTargetRenderer(Target)!;
            var uncutSource = RendererUtility.GetMesh(renderer)!;
            var avatarRoot = RuntimeUtil.FindAvatarInParents(Target.transform)?.gameObject
                ?? (Target.transform.parent != null ? Target.transform.parent.gameObject : Target.gameObject);
            var (resolvedOptions, preserveBones) = NdmfPlugin.ResolveCascadingEntryOptions(
                avatarRoot, Target, entry, visibilityRenderer: renderer);
            var targetValue = entry.CreateTarget(uncutSource.GetTriangleCount());
            var wantsCuts = CutMeshPreparation.Supports(targetValue, resolvedOptions);
            var rendererId = renderer.GetInstanceID();
            var uncutSourceId = uncutSource.GetInstanceID();
            var uncutSourceRevision = SourceMeshRevision.Capture(uncutSource);
            var uncutSourceFingerprint = precomputedFingerprint ?? SourceMeshRevision.ComputeContentFingerprint(uncutSource);
            var refPath = entry.RendererObjectReference.referencePath ?? string.Empty;
            Mesh sourceCopy;
            if (buildMesh.SourceMesh != null && buildMesh.CutPrepared == wantsCuts &&
                buildMesh.MatchesIdentity(renderer, uncutSource, refPath, verifyContentFingerprint: true, precomputedFingerprint: uncutSourceFingerprint))
            {
                sourceCopy = Instantiate(buildMesh.SourceMesh);
                if (!resolvedOptions.AllowUnsafeGeometry && resolvedOptions.PreserveBorderEdges &&
                    buildMesh.CutOverlapVertexRanges.RangeCount > 0)
                {
                    resolvedOptions.CutOverlapVertexRanges = buildMesh.CutOverlapVertexRanges;
                }
            }
            else
            {
                using var prepared = CutMeshPreparation.Prepare(renderer, uncutSource, targetValue, resolvedOptions);
                sourceCopy = Instantiate(prepared.Mesh);
            }
            sourceCopy.hideFlags = HideFlags.HideAndDontSave;
            var ownedByResponse = false;
            try
            {
                var sourceCount = sourceCopy.GetTriangleCount();
                var protection = DecimationMasks.Resolve(renderer, sourceCopy, entry.ProtectedAreas);
                targetValue = DecimationMasks.SupportedTarget(entry.CreateTarget(sourceCount), sourceCopy, protection);
                var bones = preserveBones == null ? null : (System.Collections.BitArray)preserveBones.Clone();
                var unsupportedMaskedAlgorithm = protection != null && protection.Count > 0 &&
                    entry.Algorithm != MeshiaCascadingSimplificationAlgorithm.FaQem;
                FaQemInputs? faQemInputs = null;
                if (!unsupportedMaskedAlgorithm && targetValue.Kind == MeshSimplificationTargetKind.FaQemTriangleCount)
                {
                    var activeShapes = ActiveBlendShapeWeights.FromRenderer(renderer, sourceCopy);
                    PerVertexDeviationLimits? layerLimits = null;
                    SampledPoseData? sampledPoses = null;
                    PerVertexImportanceWeights? hairWeights = null;
                    if (!entry.DisableProtections && !resolvedOptions.AllowUnsafeGeometry)
                    {
                        var isHair = resolvedOptions.FaQem.Effective.PreserveHairStrands;
                        object? layerRoleContext = null;
                        var needLayerProximity = Target.AvoidLayerClipping &&
                            !LayerProximityProtection.IsExcludedFromLayerProximity(avatarRoot, renderer, ref layerRoleContext);
                        if (needLayerProximity || isHair)
                        {
                            var siblingRenderers = new List<Renderer>();
                            var siblingMeshes = new List<Mesh>();
                            var layerComputeMask = new List<bool>();
                            var layerObstacleMask = new List<bool>();
                            var hairComputeMask = new List<bool>();
                            var hairOccluderMask = new List<bool>();
                            var extraPreparations = new List<CutMeshPreparation>();
                            var unsafeRenderers = needLayerProximity
                                ? LayerProximityProtection.CollectUnsafeObstacleRenderers(avatarRoot)
                                : null;
                            var selfIdx = -1;
                            try
                            {
                                foreach (var sibling in avatarRoot.GetComponentsInChildren<Renderer>(true))
                                {
                                    if (sibling == null || sibling is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                                    if (RendererUtility.IsEditorOnlyInHierarchy(sibling.gameObject)) continue;
                                    var siblingExcludedHair = needLayerProximity && sibling != renderer &&
                                        LayerProximityProtection.IsExcludedFromLayerProximity(avatarRoot, sibling, ref layerRoleContext);
                                    if (!isHair && siblingExcludedHair) continue;
                                    Mesh? siblingMesh;
                                    if (sibling == renderer)
                                    {
                                        siblingMesh = sourceCopy;
                                    }
                                    else
                                    {
                                        var rawSiblingMesh = RendererUtility.GetMesh(sibling);
                                        if (rawSiblingMesh == null || rawSiblingMesh.GetTriangleCount() == 0) continue;
                                        var (siblingTarget, siblingOptions) = ResolveEffectiveSiblingCutConfig(avatarRoot, sibling, rawSiblingMesh);
                                        var siblingPrepared = CutMeshPreparation.Prepare(
                                            sibling,
                                            rawSiblingMesh,
                                            siblingTarget,
                                            siblingOptions);
                                        extraPreparations.Add(siblingPrepared);
                                        siblingMesh = siblingPrepared.Mesh;
                                    }
                                    if (siblingMesh == null || siblingMesh.GetTriangleCount() == 0) continue;
                                    var isSelf = sibling == renderer;
                                    if (isSelf) selfIdx = siblingRenderers.Count;
                                    var isActive = RendererUtility.IsActiveRelativeToRoot(sibling.gameObject, avatarRoot) && sibling.enabled;
                                    siblingRenderers.Add(sibling);
                                    siblingMeshes.Add(siblingMesh);
                                    layerComputeMask.Add(needLayerProximity && isSelf);
                                    layerObstacleMask.Add(needLayerProximity && isActive && !siblingExcludedHair &&
                                        !(unsafeRenderers != null && unsafeRenderers.Contains(sibling)));
                                    hairComputeMask.Add(isHair && isSelf);
                                    hairOccluderMask.Add(isHair && isActive);
                                }
                                if (selfIdx >= 0)
                                {
                                    if (needLayerProximity && siblingRenderers.Count > 1)
                                    {
                                        var calculated = LayerProximityProtection.Calculate(
                                            siblingRenderers, siblingMeshes, layerComputeMask, layerObstacleMask);
                                        layerLimits = calculated[selfIdx];
                                    }
                                    if (isHair)
                                    {
                                        var calculatedHair = HairStrandProtection.Calculate(
                                            siblingRenderers, siblingMeshes, hairComputeMask, hairOccluderMask);
                                        hairWeights = calculatedHair[selfIdx];
                                    }
                                }
                            }
                            finally
                            {
                                foreach (var extraPrep in extraPreparations) extraPrep.Dispose();
                            }
                        }
                        if (Target.PoseAwareJointSimplification || isHair)
                        {
                            var rigSnapshot = HumanoidPoseSampler.Capture(
                                avatarRoot,
                                includeHumanoid: Target.PoseAwareJointSimplification,
                                includeSwinging: true);
                            if (rigSnapshot != null)
                            {
                                sampledPoses = rigSnapshot.BuildForRenderer(
                                    renderer,
                                    sourceCopy,
                                    maxPoses: isHair ? 1 : int.MaxValue,
                                    swingingOnly: !Target.PoseAwareJointSimplification);
                            }
                        }
                    }
                    PerVertexDeviationLimits? fingerLimits = null;
                    if (!entry.DisableProtections && !resolvedOptions.AllowUnsafeGeometry)
                    {
                        fingerLimits = FingerDeviationProtection.Calculate(
                            avatarRoot, renderer, sourceCopy, resolvedOptions);
                    }
                    var combinedLimits = PerVertexDeviationLimits.CombineMin(layerLimits, fingerLimits);
                    faQemInputs = FaQemInputs.Normalize(
                        new FaQemInputs(activeShapes, combinedLimits, sampledPoses, hairWeights));
                    if (!entry.DisableProtections && !resolvedOptions.AllowUnsafeGeometry &&
                        FaceBlendShapeProtection.ShouldApply(resolvedOptions))
                    {
                        var faceResult = FaceBlendShapeProtection.Calculate(
                            avatarRoot, renderer, sourceCopy, resolvedOptions, activeShapes,
                            protectedVertices: protection);
                        FaceBlendShapeProtection.ApplyResolved(ref resolvedOptions, ref faQemInputs, in faceResult);
                    }
                }
                MeasuredMeshResponse response;
                if (unsupportedMaskedAlgorithm)
                {
                    response = new MeasuredMeshResponse(index, sourceCount, -1, -1,
                        _ => sourceCount, sourceCopy, _ => System.Threading.Tasks.Task.FromResult(sourceCount),
                        cutOverlapVertexRanges: resolvedOptions.CutOverlapVertexRanges, cutPrepared: wantsCuts,
                        rendererInstanceId: rendererId, sourceMeshInstanceId: uncutSourceId, rendererReferencePath: refPath,
                        sourceMeshRevision: uncutSourceRevision, sourceMeshFingerprint: uncutSourceFingerprint);
                }
                else
                {
                    var enforcesProtectionFloor = targetValue.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
                        !entry.DisableProtections && !resolvedOptions.AllowUnsafeGeometry;
                    System.Func<System.Threading.Tasks.Task<FaQemCountProfile>>? measureRelaxedAsync =
                        enforcesProtectionFloor && !resolvedOptions.FaQem.Effective.AllowRelaxedFallback
                            ? async () =>
                            {
                                var relaxedOptions = resolvedOptions;
                                var relaxedFaQem = relaxedOptions.FaQem.Effective;
                                relaxedFaQem.AllowRelaxedFallback = true;
                                relaxedOptions.FaQem = relaxedFaQem;
                                var replay = await MeshSimplifier.PrepareFaQemReplayAsync(
                                    sourceCopy, relaxedOptions, bones, protection, useMeshUtility: true, faQemInputs: faQemInputs);
                                return replay.Counts;
                            }
                            : null;
                    response = new MeasuredMeshResponse(index, sourceCount, -1, -1, count =>
                    {
                        var destination = new Mesh();
                        try
                        {
                            var trial = targetValue;
                            trial.Value = trial.Kind == MeshSimplificationTargetKind.BlenderDecimateRatio
                                ? Mathf.Clamp01(count / (float)Math.Max(1, sourceCount)) : count;
                            MeshSimplifier.SimplifyWithReportInternal(sourceCopy, trial, resolvedOptions, bones, destination, protection, useMeshUtility: true, faQemInputs: faQemInputs);
                            return destination.GetTriangleCount();
                        }
                        finally { DestroyImmediate(destination); }
                    }, sourceCopy, async count =>
                    {
                        var destination = new Mesh();
                        try
                        {
                            var trial = targetValue;
                            trial.Value = trial.Kind == MeshSimplificationTargetKind.BlenderDecimateRatio
                                ? Mathf.Clamp01(count / (float)Math.Max(1, sourceCount)) : count;
                            await MeshSimplifier.SimplifyAsyncInternal(sourceCopy, trial, resolvedOptions, bones, destination, protection: protection, useMeshUtility: true, faQemInputs: faQemInputs);
                            return destination.GetTriangleCount();
                        }
                        finally { DestroyImmediate(destination); }
                    }, null,
                        targetValue.Kind == MeshSimplificationTargetKind.FaQemTriangleCount
                            ? () => MeshSimplifier.MeasureFaQemCounts(sourceCopy, 0, resolvedOptions, bones, protection, useMeshUtility: true, faQemInputs: faQemInputs) : null,
                        targetValue.Kind == MeshSimplificationTargetKind.FaQemTriangleCount
                            ? () => MeshSimplifier.MeasureFaQemCountsAsyncInternal(sourceCopy, 0, resolvedOptions, bones, protection: protection, useMeshUtility: true, faQemInputs: faQemInputs) : null,
                        cutOverlapVertexRanges: resolvedOptions.CutOverlapVertexRanges,
                        cutPrepared: wantsCuts,
                        rendererInstanceId: rendererId, sourceMeshInstanceId: uncutSourceId, rendererReferencePath: refPath,
                        sourceMeshRevision: uncutSourceRevision, sourceMeshFingerprint: uncutSourceFingerprint,
                        enforcesProtectionFloor: enforcesProtectionFloor,
                        measureRelaxedProfileAsync: measureRelaxedAsync);
                }
                if (onDemandMeshes.TryGetValue(rendererId, out var old)) old.response.Dispose();
                onDemandMeshes[rendererId] = (uncutSourceRevision, uncutSourceFingerprint, current.EntrySettings[index], externalInputRevision, response);
                ownedByResponse = true;
                mesh = response;
                return true;
            }
            finally
            {
                if (!ownedByResponse && sourceCopy != null) DestroyImmediate(sourceCopy);
            }
        }

        private void EnsureFinalResponseSettings(string settings)
        {
            if (finalResponseInputRevision == externalInputRevision && finalResponseSettings == settings) return;
            finalResponseScales.Clear();
            finalResponseSettings = settings;
            finalResponseInputRevision = externalInputRevision;
        }

        private BuildAnalysisResult? PrepareBuildEstimate()
        {
            if (!Target.AutoAdjustEnabled || !TryGetBuildAnalysisResult(Target, out var baseline) ||
                !string.IsNullOrEmpty(baseline.Error) || baseline.Allocations is not { } previous) return null;
            var current = CaptureAllocations();
            if (!HasMeasuredInputs(current.Settings) || previous.Settings != current.Settings ||
                previous.Counts.Length != current.Counts.Length || previous.Outputs.Length != current.Counts.Length) return null;
            EnsureFinalResponseSettings(current.Settings);
            current.Outputs = (int[])previous.Outputs.Clone();
            long projected = baseline.TriangleCount;
            for (var i = 0; i < current.Counts.Length; i++)
            {
                if (current.Counts[i] == previous.Counts[i]) continue;
                if (previous.Outputs[i] < 0 || !TryGetOriginalIndexBuildMesh(i, out var mesh)) return null;
                if (EditorUtility.DisplayCancelableProgressBar("Meshia", Tr("Measuring mesh responses..."),
                    i / (float)Math.Max(1, current.Counts.Length))) throw new OperationCanceledException();
                current.Outputs[i] = mesh.Measure(current.Counts[i]);
                var scale = finalResponseScales.TryGetValue(i, out var observed) ? observed : 1;
                projected += (long)Math.Round(((long)current.Outputs[i] - previous.Outputs[i]) * scale);
            }
            return new BuildAnalysisResult((int)Math.Max(0, Math.Min(int.MaxValue, projected)),
                baseline.EstimatedBeforeDownstreamTriangleCount, CurrentAnalysisRevision, null, current);
        }

        private bool ApplyAnalyzedBudgetCorrection(int analyzedAllocation, BuildAnalysisResult? prepared = null)
        {
            lastNoCapacityDiagnostic = default;
            var hasAnalysis = TryGetBuildAnalysisResult(Target, out var analysis);
            if (prepared.HasValue) { analysis = prepared.Value; hasAnalysis = true; }
            if (!Target.AutoAdjustEnabled || !hasAnalysis ||
                analysis.Revision != CurrentAnalysisRevision || !string.IsNullOrEmpty(analysis.Error) ||
                GetTotalSimplifiedTriangleCount(false) != analyzedAllocation) return false;
            var settings = CaptureAllocations().Settings;
            if (!HasMeasuredInputs(settings)) return false;
            var tolerance = Math.Max(1, Target.TargetTriangleCount / 1000);
            var rawDifference = (long)Target.TargetTriangleCount - analysis.TriangleCount;
            if (rawDifference >= 0 && rawDifference <= tolerance) return false;
            // Leave room for indivisible collapses in either direction. A plan
            // landing two triangles over must not cost another whole build.
            var difference = rawDifference - tolerance / 2;
            var candidateList = new System.Collections.Generic.List<MeasuredMeshResponse>(Target.Entries.Count);
            var candidateRoles = new System.Collections.Generic.Dictionary<int, AvatarMeshRole>(Target.Entries.Count);
            var roleContext = AvatarProtectionPreset.CreateContext(Target);
            for (var i = 0; i < Target.Entries.Count; i++)
            {
                if (!Target.Entries[i].Enabled || Target.Entries[i].Fixed) continue;
                if (TryGetOriginalIndexBuildMesh(i, out var candidateMesh))
                {
                    candidateList.Add(candidateMesh);
                    candidateRoles[i] = AvatarProtectionPreset.ClassifyBudgetRole(roleContext, Target.Entries[i].GetTargetRenderer(Target), Target.Entries[i]);
                }
            }
            var candidates = candidateList.ToArray();
            var targets = Target.Entries.Select(entry => entry.TargetTriangleCount).ToArray();
            if (candidates.Length == 0) return false;
            EnsureFinalResponseSettings(settings);
            var planResult = MeasuredMeshBudget.PlanDetailed(candidates, targets, difference,
                () => EditorUtility.DisplayCancelableProgressBar("Meshia", Tr("Measuring mesh responses..."), .5f),
                fitStartingTargets, fitStartingOutputs, finalResponseScales, candidateRoles);

            void RecordReductionNoCapacityDiagnostic()
            {
                if (rawDifference >= 0 || !planResult.HasExactFloorCapacity) return;
                var lowestReachable = Math.Max(0L, analysis.TriangleCount - planResult.TotalFloorCapacity);
                var blockedByProtections = lowestReachable > Target.TargetTriangleCount;
                var blockedBySafetyLimit = !blockedByProtections && planResult.TotalFloorCapacity > planResult.TotalRunCapacity;
                lastNoCapacityDiagnostic = new NoCapacityDiagnostic(blockedByProtections, blockedBySafetyLimit, lowestReachable);
            }

            if (planResult.Targets.Count == 0)
            {
                RecordReductionNoCapacityDiagnostic();
                return false;
            }

            // Skip a provably doomed verification build when every adjustable mesh's
            // full-run capacity is exhausted and even the upper bound on possible
            // downstream savings cannot bring the verified build within budget.
            if (!prepared.HasValue && rawDifference < 0 && planResult.ExhaustedRunCapacity &&
                analysis.Allocations is { HasPreDownstreamTriangleCount: true } verifiedAllocations)
            {
                var excess = -rawDifference;
                var hasObservedAmplification = finalResponseScales.Values.Any(s => s > 1.0001);
                var downstreamInflation = Math.Max(0L, (long)analysis.TriangleCount - verifiedAllocations.PreDownstreamTriangleCount);
                if (!hasObservedAmplification &&
                    planResult.TotalRunCapacity + downstreamInflation + candidates.Length < excess)
                {
                    RecordReductionNoCapacityDiagnostic();
                    return false;
                }
            }

            Undo.RecordObject(Target, Tr("Correct allocations from build"));
            // Clamp any unlocked candidate whose TargetTriangleCount exceeds its measured
            // post-cut SourceCount so phantom cut triangles never inflate `allocated` or
            // poison `BuildTriangleReserve`.
            for (var i = 0; i < candidates.Length; i++)
            {
                var candidateMesh = candidates[i];
                var candidateEntry = Target.Entries[candidateMesh.Index];
                if (candidateEntry.TargetTriangleCount > candidateMesh.SourceCount)
                {
                    candidateEntry.TargetTriangleCount = candidateMesh.SourceCount;
                }
            }
            foreach (var item in planResult.Targets)
            {
                Target.Entries[item.Key].TargetTriangleCount = item.Value;
                if (Target.Entries[item.Key].AllowBelowProtectionFloor &&
                    TryGetOriginalIndexBuildMesh(item.Key, out var plannedMesh) &&
                    plannedMesh.CountProfile is { MinimumTarget: 0, ProtectedFloorCount: > 0 } plannedProfile &&
                    item.Value >= plannedProfile.ProtectedFloorCount)
                {
                    Target.Entries[item.Key].AllowBelowProtectionFloor = false;
                }
            }
            var allocated = GetTotalSimplifiedTriangleCount(false);
            Target.BuildTriangleReserve = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, (long)Target.TargetTriangleCount - allocated));
            EditorUtility.SetDirty(Target);
            serializedObject.Update();
            lastAnalysisReduction = analyzedAllocation - allocated;
            Undo.FlushUndoRecordObjects();
            SessionState.SetInt(AnalysisRevisionSessionKey, CurrentAnalysisRevision + 1);
            DownstreamTriangleEstimator.Invalidate();
            return true;
        }

        private static void CompleteTriangleAnalysis()
        {
            try
            {
                // Build plugins can record Undo changes on generated materials and
                // animation assets. Unity may deliver those records after delayCall;
                // drain them while invalidation is still suppressed for this build.
                Undo.FlushUndoRecordObjects();
            }
            finally
            {
                s_analysisInProgress = false;
            }
        }

        private static bool TryGetBuildAnalysisResult(
            MeshiaCascadingAvatarMeshSimplifier target,
            out BuildAnalysisResult result)
        {
            var key = GetBuildAnalysisResultKey(target);
            if (BuildAnalysisCache.TryGetValue(key, out result))
            {
                return true;
            }

            var json = SessionState.GetString(key, string.Empty);
            if (string.IsNullOrEmpty(json) || JsonUtility.FromJson<SerializedBuildAnalysisResult>(json) is not { } stored)
            {
                result = default;
                return false;
            }

            result = new BuildAnalysisResult(
                stored.TriangleCount,
                stored.EstimatedBeforeDownstreamTriangleCount,
                stored.Revision,
                string.IsNullOrEmpty(stored.Error) ? null : stored.Error, stored.Allocations);
            BuildAnalysisCache[key] = result;
            return true;
        }

        private static void StoreBuildAnalysisResult(
            MeshiaCascadingAvatarMeshSimplifier target,
            BuildAnalysisResult result)
        {
            var key = GetBuildAnalysisResultKey(target);
            BuildAnalysisCache[key] = result;
            SessionState.SetString(key, JsonUtility.ToJson(new SerializedBuildAnalysisResult
            {
                TriangleCount = result.TriangleCount,
                EstimatedBeforeDownstreamTriangleCount = result.EstimatedBeforeDownstreamTriangleCount,
                Revision = result.Revision,
                Error = result.Error,
                Allocations = result.Allocations,
            }));
        }

        private static string GetBuildAnalysisResultKey(MeshiaCascadingAvatarMeshSimplifier target)
        {
            var cacheKey = (target.GetInstanceID(), target.gameObject.scene.handle);
            if (!BuildAnalysisKeyCache.TryGetValue(cacheKey, out var result))
            {
                result = AnalysisResultSessionKeyPrefix + GlobalObjectId.GetGlobalObjectIdSlow(target);
                BuildAnalysisKeyCache[cacheKey] = result;
            }
            return result;
        }

        private bool TryGetAnalyzedCalibration(
            MeshiaCascadingAvatarMeshSimplifier target,
            AllocationSnapshot current,
            out BuildAnalysisResult calibration,
            out bool stale)
        {
            if (TryGetBuildAnalysisResult(target, out calibration) &&
                calibration.TriangleCount > 0 &&
                calibration.EstimatedBeforeDownstreamTriangleCount > 0 &&
                string.IsNullOrEmpty(calibration.Error))
            {
                stale = !IsAnalysisCurrent(calibration, current);
                return true;
            }

            stale = false;
            return false;
        }

        private static (MeshSimplificationTarget Target, MeshSimplifierOptions Options) ResolveEffectiveSiblingCutConfig(
            GameObject avatarRoot,
            Renderer sibling,
            Mesh rawSiblingMesh)
            => CutMeshPreparation.ResolveEffectiveSiblingConfig(avatarRoot, sibling, rawSiblingMesh);

        private static bool IsSiblingCutSupported(GameObject avatarRoot, Renderer sibling)
        {
            var rawMesh = RendererUtility.GetMesh(sibling);
            if (rawMesh == null || rawMesh.GetTriangleCount() == 0) return false;
            var (target, options) = ResolveEffectiveSiblingCutConfig(avatarRoot, sibling, rawMesh);
            return CutMeshPreparation.Supports(target, options);
        }
    }
}

#endif
