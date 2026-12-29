#nullable enable
#if ENABLE_MODULAR_AVATAR

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using static MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider;
using UnityEngine.UIElements;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    internal partial class MeshiaCascadingAvatarMeshSimplifierEditor
    {
        private void QueueOutputEdit(VisualElement root, int index, int desired)
        {
            var current = CaptureAllocations();
            if (s_analysisInProgress || index < 0 || index >= Target.Entries.Count || !Target.Entries[index].Enabled) return;
            var targetRenderer = Target.Entries[index].GetTargetRenderer(Target);
            var targetSource = targetRenderer != null ? RendererUtility.GetMesh(targetRenderer) : null;
            if (targetRenderer == null || targetSource == null) return;
            var targetSourceFingerprint = SourceMeshRevision.ComputeContentFingerprint(targetSource);
            var hasMeasurement = TryGetExistingEditableMesh(index, current, out var mesh,
                verifyContentFingerprint: true, precomputedFingerprint: targetSourceFingerprint);
            if (!hasMeasurement && !CanRequestPreviewOutput(index) &&
                !CanCreateOnDemandMeshCore(index, verifyContentFingerprint: true, precomputedFingerprint: targetSourceFingerprint))
                return;
            var sourceCount = hasMeasurement ? mesh.SourceCount
                : TryGetAvailableTriangleCount(Target.Entries[index], out var available, targetSourceFingerprint) ? available : 0;
            ++outputEditSerial;
            pendingOutputIndex = index;
            pendingOutputCount = Math.Max(0, Math.Min(sourceCount, desired));
            pendingOutputRenderer = targetRenderer;
            pendingOutputSource = targetSource;
            pendingOutputSourceRevision = SourceMeshRevision.Capture(targetSource);
            pendingOutputSourceFingerprint = targetSourceFingerprint;
            pendingOutputWaitDeadline = -1;
            pendingOutputWaitPreviewVersion = -1;
            RefreshBackgroundCalculationIndicator(root);
            outputFeedbackIndex = -1;
            RefreshAllocationRows(root, current);
            ScheduleOutputEdit(root);
        }

        private void ScheduleOutputEdit(VisualElement root)
        {
            if (outputEditScheduled) return;
            outputEditScheduled = true;
            // Throttle to the latest value; do not restart a debounce timer on
            // every pointer event, which prevents updates during continuous drags.
            root.schedule.Execute(() =>
            {
                outputEditScheduled = false;
                if (this == null || target == null || root.panel == null || pendingOutputIndex < 0) return;
                if (!MatchesPendingOutputIdentity(
                    pendingOutputIndex,
                    pendingOutputRenderer,
                    pendingOutputSource,
                    pendingOutputSourceRevision,
                    verifyContentFingerprint: false))
                {
                    outputEditSerial++;
                    ClearPendingOutputState();
                    RefreshBackgroundCalculationIndicator(root);
                    if (!s_analysisInProgress) RefreshPanelsWithSharedSnapshot(root);
                    return;
                }
                if (estimateRunning)
                {
                    ScheduleOutputEdit(root);
                    return;
                }
                if (pendingOutputWaitPreviewVersion >= 0)
                {
                    var currentPreviewVersion = Preview.MeshiaCascadingAvatarMeshSimplifierPreview.GetPublicationVersion(Target, pendingOutputIndex);
                    if (currentPreviewVersion == pendingOutputWaitPreviewVersion)
                    {
                        var renderer = pendingOutputRenderer;
                        var previewBusy = renderer != null && Preview.PreviewActivity.IsPending(renderer);
                        if (previewBusy)
                        {
                            pendingOutputWaitDeadline = EditorApplication.timeSinceStartup + PendingOutputPreviewTimeoutSeconds;
                            ScheduleOutputEdit(root);
                            return;
                        }
                        if (!CanRequestPreviewOutput(pendingOutputIndex) ||
                            EditorApplication.timeSinceStartup >= pendingOutputWaitDeadline)
                        {
                            outputEditSerial++;
                            ClearPendingOutputState();
                            RefreshBackgroundCalculationIndicator(root);
                            if (!s_analysisInProgress) RefreshPanelsWithSharedSnapshot(root);
                            return;
                        }
                        ScheduleOutputEdit(root);
                        return;
                    }
                    pendingOutputWaitPreviewVersion = -1;
                }
                var index = pendingOutputIndex;
                var desired = pendingOutputCount;
                var serial = outputEditSerial;
                var expectedRenderer = pendingOutputRenderer;
                var expectedSource = pendingOutputSource;
                var expectedSourceRevision = pendingOutputSourceRevision;
                var expectedSourceFingerprint = pendingOutputSourceFingerprint;
                _ = ApplyOutputEditAsyncCore(
                    root,
                    index,
                    desired,
                    serial,
                    expectedRenderer,
                    expectedSource,
                    expectedSourceRevision,
                    expectedSourceFingerprint);
            }).StartingIn(33);
        }

        private System.Threading.Tasks.Task ApplyOutputEditAsync(VisualElement root, int index, int desired, int serial)
        {
            var usePendingIdentity = pendingOutputIndex == index && pendingOutputRenderer != null;
            return ApplyOutputEditAsyncCore(
                root,
                index,
                desired,
                serial,
                usePendingIdentity ? pendingOutputRenderer : null,
                usePendingIdentity ? pendingOutputSource : null,
                usePendingIdentity ? pendingOutputSourceRevision : default,
                usePendingIdentity ? pendingOutputSourceFingerprint : null);
        }

        private async System.Threading.Tasks.Task ApplyOutputEditAsyncCore(
            VisualElement root,
            int index,
            int desired,
            int serial,
            Renderer? expectedRenderer,
            Mesh? expectedSource,
            SourceMeshRevision expectedSourceRevision,
            (ulong H1, ulong H2)? expectedSourceFingerprint)
        {
            if (this == null || target == null) return;
            var currentRenderer = index >= 0 && index < Target.Entries.Count ? Target.Entries[index].GetTargetRenderer(Target) : null;
            var currentSource = currentRenderer != null ? RendererUtility.GetMesh(currentRenderer) : null;
            var hasExpectedIdentity = expectedRenderer != null || expectedSource != null || expectedSourceRevision.IsValid || expectedSourceFingerprint.HasValue;
            if (hasExpectedIdentity &&
                !MatchesPendingOutputIdentity(index, expectedRenderer, expectedSource, expectedSourceRevision, verifyContentFingerprint: false))
            {
                if (serial == outputEditSerial)
                {
                    outputEditSerial++;
                    ClearPendingOutputState();
                    if (root.panel != null && !s_analysisInProgress)
                        RefreshPanelsWithSharedSnapshot(root);
                }
                return;
            }
            var entryFingerprint = SourceMeshRevision.ComputeContentFingerprint(currentSource);
            if (hasExpectedIdentity &&
                !MatchesPendingOutputIdentity(index, expectedRenderer, expectedSource, expectedSourceRevision, expectedSourceFingerprint,
                    verifyContentFingerprint: true, precomputedFingerprint: entryFingerprint))
            {
                Preview.MeshiaCascadingAvatarMeshSimplifierPreview.InvalidateTriangleCountIfStale(currentRenderer, entryFingerprint);
                CutMeshPreparation.Invalidate(currentRenderer);
                if (serial == outputEditSerial)
                {
                    outputEditSerial++;
                    ClearPendingOutputState();
                    if (root.panel != null && !s_analysisInProgress)
                        RefreshPanelsWithSharedSnapshot(root);
                }
                return;
            }
            var starting = CaptureAllocations();
            if (!TryGetOrCreateEditableMeshCore(index, starting, out var mesh, precomputedFingerprint: entryFingerprint))
            {
                // Keep the user's latest request while protection changes rebuild
                // the preview. Never invert the old protection's count curve.
                if (serial == outputEditSerial &&
                    MatchesPendingOutputIdentity(index, expectedRenderer, expectedSource, expectedSourceRevision, expectedSourceFingerprint,
                        verifyContentFingerprint: true, precomputedFingerprint: entryFingerprint) &&
                    CanRequestPreviewOutput(index))
                {
                    pendingOutputWaitPreviewVersion = Preview.MeshiaCascadingAvatarMeshSimplifierPreview.GetPublicationVersion(Target, index);
                    if (pendingOutputWaitDeadline < 0)
                        pendingOutputWaitDeadline = EditorApplication.timeSinceStartup + PendingOutputPreviewTimeoutSeconds;
                    ScheduleOutputEdit(root);
                }
                else if (serial == outputEditSerial)
                {
                    ClearPendingOutputState();
                    if (this != null && target != null && root.panel != null && !s_analysisInProgress)
                        RefreshBudgetGuidance(root);
                }
                return;
            }
            var targetRenderer = expectedRenderer ?? currentRenderer;
            var targetSource = expectedSource ?? currentSource;
            var targetSourceRevision = expectedSourceRevision.IsValid ? expectedSourceRevision : SourceMeshRevision.Capture(targetSource);
            var targetSourceFingerprint = expectedSourceFingerprint ?? entryFingerprint;
            var budget = Target.TargetTriangleCount;
            var reserve = Target.BuildTriangleReserve;
            var autoAdjust = Target.AutoAdjustEnabled;
            bool CurrentFast()
            {
                if (this == null || target == null || serial != outputEditSerial || s_analysisInProgress ||
                    index < 0 || index >= Target.Entries.Count ||
                    Target.Entries[index].GetTargetRenderer(Target) != targetRenderer ||
                    (targetRenderer != null && RendererUtility.GetMesh(targetRenderer) != targetSource) ||
                    (targetSourceRevision.IsValid && (targetSource == null || SourceMeshRevision.Capture(targetSource) != targetSourceRevision)) ||
                    !TryGetExistingEditableMesh(index, starting, out var currentMesh, verifyContentFingerprint: false) || currentMesh != mesh ||
                    Target.TargetTriangleCount != budget || Target.BuildTriangleReserve != reserve ||
                    Target.AutoAdjustEnabled != autoAdjust) return false;
                var snap = CaptureAllocations();
                return snap.Settings == starting.Settings && snap.Counts.SequenceEqual(starting.Counts);
            }
            if (!CurrentFast() ||
                (targetSourceFingerprint.HasValue && entryFingerprint != targetSourceFingerprint) ||
                !TryGetExistingEditableMesh(index, starting, out var initialMesh, verifyContentFingerprint: true, precomputedFingerprint: entryFingerprint) ||
                initialMesh != mesh)
            {
                if (serial == outputEditSerial)
                {
                    ClearPendingOutputState();
                    if (this != null && target != null && root.panel != null && !s_analysisInProgress)
                        RefreshBudgetGuidance(root);
                }
                return;
            }
            estimateRunning = true;
            try
            {
                var entry = Target.Entries[index];
                var previous = entry.TargetTriangleCount;
                var searchTask = MeasuredMeshBudget.FindOutputTargetAsync(mesh, previous, desired, CurrentFast);
                var yielded = !searchTask.IsCompleted;
                var candidate = await searchTask;
                if (!CurrentFast()) return;
                var produced = mesh.Outputs[candidate];
                var isProtectedFaQem = entry.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem &&
                    !entry.DisableProtections && !entry.Options.AllowUnsafeGeometry;
                bool? nextAllowBelowFloor = null;
                FaQemCountProfile? committedRelaxedProfile = null;
                var usedRelaxedFallback = false;

                if (isProtectedFaQem)
                {
                    if (!entry.AllowBelowProtectionFloor && desired < produced && mesh.CanMeasureRelaxedProfile)
                    {
                        var protectedFloor = mesh.CountProfile is { MinimumTarget: 0 } existingFull
                            ? existingFull.ProtectedFloorCount
                            : await mesh.MeasureAsync(0);
                        yielded = true;
                        if (!CurrentFast()) return;
                        if (desired < protectedFloor)
                        {
                            var relaxedProfile = await mesh.MeasureRelaxedProfileAsync();
                            if (!CurrentFast()) return;
                            var floorCount = relaxedProfile.ProtectedFloorCount;
                            if (relaxedProfile.FinalCount < floorCount &&
                                relaxedProfile.TryFindReductionTarget(floorCount, 0, floorCount, floorCount - desired, out var relaxedTarget, out var relaxedOutput) &&
                                relaxedOutput < floorCount)
                            {
                                candidate = relaxedTarget;
                                produced = relaxedOutput;
                                nextAllowBelowFloor = true;
                                committedRelaxedProfile = relaxedProfile;
                                usedRelaxedFallback = true;
                            }
                        }
                    }
                    else if (entry.AllowBelowProtectionFloor)
                    {
                        var currentProfile = mesh.CountProfile;
                        if ((currentProfile == null || currentProfile.MinimumTarget > 0) && mesh.CanMeasureFullProfile)
                        {
                            await mesh.MeasureAsync(0);
                            yielded = true;
                            if (!CurrentFast()) return;
                            currentProfile = mesh.CountProfile;
                        }
                        if (currentProfile != null &&
                            currentProfile.ProtectedFloorCount > 0 &&
                            desired >= currentProfile.ProtectedFloorCount &&
                            produced >= currentProfile.ProtectedFloorCount)
                        {
                            nextAllowBelowFloor = false;
                        }
                    }
                }

                if (yielded)
                {
                    var commitFingerprint = SourceMeshRevision.ComputeContentFingerprint(targetSource);
                    if ((targetSourceFingerprint.HasValue && commitFingerprint != targetSourceFingerprint) ||
                        !TryGetExistingEditableMesh(index, starting, out var finalMesh, verifyContentFingerprint: true, precomputedFingerprint: commitFingerprint) ||
                        finalMesh != mesh)
                    {
                        Preview.MeshiaCascadingAvatarMeshSimplifierPreview.InvalidateTriangleCountIfStale(targetRenderer, commitFingerprint);
                        CutMeshPreparation.Invalidate(targetRenderer);
                        if (serial == outputEditSerial)
                        {
                            outputEditSerial++;
                            ClearPendingOutputState();
                        }
                        return;
                    }
                }

                var allowChanged = nextAllowBelowFloor.HasValue && nextAllowBelowFloor.Value != entry.AllowBelowProtectionFloor;
                if (candidate != previous || allowChanged)
                {
                    SetManualAllocationCore(index, candidate, nextAllowBelowFloor);
                    if (allowChanged && !CanRequestPreviewOutput(index) &&
                        TryGetOrCreateEditableMeshCore(index, CaptureAllocations(), out var updatedOnDemand, precomputedFingerprint: targetSourceFingerprint))
                    {
                        if (committedRelaxedProfile != null)
                        {
                            updatedOnDemand.SetCountProfile(committedRelaxedProfile);
                            updatedOnDemand.Outputs[candidate] = produced;
                        }
                        else if (nextAllowBelowFloor == false)
                        {
                            // At or above the protection floor, strict and relaxed outputs are identical.
                            updatedOnDemand.Outputs[candidate] = produced;
                        }
                    }
                }
                if (produced != desired)
                {
                    outputFeedbackIndex = index;
                    outputFeedbackValue = produced;
                    outputFeedbackUntil = EditorApplication.timeSinceStartup + 8;
                    if (usedRelaxedFallback)
                    {
                        outputFeedback = Format("Requested {0:N0}; achieved {1:N0} with relaxed protection.", desired, produced);
                    }
                    else
                    {
                        outputFeedback = produced == mesh.Outputs[previous]
                            ? Tr("No output change found at these settings.")
                            : Format("Requested {0:N0}; achieved {1:N0} with the current settings.", desired, produced);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception exception)
            {
                Debug.LogException(exception, Target);
            }
            finally
            {
                estimateRunning = false;
                if (serial == outputEditSerial) ClearPendingOutputState();
                if (this != null && target != null && root.panel != null && !s_analysisInProgress)
                {
                    RefreshBudgetGuidance(root);
                    if (pendingOutputIndex >= 0) ScheduleOutputEdit(root);
                }
            }
        }

        private sealed class MeshOutputPopup : PopupWindowContent
        {
            private readonly MeshiaCascadingAvatarMeshSimplifierEditor owner;
            private readonly int index;
            private readonly VisualElement? inspectorRoot;
            private readonly AllocationSnapshot starting;
            private readonly MeasuredMeshSet? inputs;
            private readonly int startingBudget;
            private readonly int startingReserve;
            private int reduction = 1;
            private int candidate = -1;
            private string message = string.Empty;
            private bool running;
            private bool closed;
            private bool showDetails;
            private AllocationSnapshot? cachedPopupSnapshot;
            private int cachedSnapshotStateVersion = -1;
            private int cachedSnapshotAnalysisRevision = -1;
            private int cachedSnapshotTarget = -1;
            private bool cachedSnapshotAllowBelow;
            private bool cachedSnapshotFixed;

            internal MeshOutputPopup(MeshiaCascadingAvatarMeshSimplifierEditor owner, int index)
                : this(owner, index, null)
            {
            }

            internal MeshOutputPopup(MeshiaCascadingAvatarMeshSimplifierEditor owner, int index, VisualElement? inspectorRoot)
            {
                this.owner = owner;
                this.index = index;
                this.inspectorRoot = inspectorRoot;
                starting = owner.CaptureAllocations();
                inputs = owner.measuredMeshes;
                startingBudget = owner.Target.TargetTriangleCount;
                startingReserve = owner.Target.BuildTriangleReserve;
                if (TryGetBuildAnalysisResult(owner.Target, out var analysis) &&
                    analysis.Allocations is { } baseline && baseline.Settings == starting.Settings &&
                    baseline.Counts.Length == starting.Counts.Length && baseline.Outputs.Length == starting.Counts.Length &&
                    inputs != null && owner.HasMeasuredInputs(starting.Settings))
                {
                    long projected = analysis.TriangleCount;
                    var known = true;
                    for (var i = 0; i < starting.Counts.Length; i++)
                    {
                        if (starting.Counts[i] == baseline.Counts[i]) continue;
                        if (baseline.Outputs[i] < 0 || !owner.TryGetOriginalIndexBuildMesh(i, out var mesh) ||
                            !mesh.TryGetOutput(starting.Counts[i], out var output)) { known = false; break; }
                        projected += (long)output - baseline.Outputs[i];
                    }
                    if (known)
                    {
                        reduction = (int)Math.Min(int.MaxValue, Math.Max(1L, projected - startingBudget));
                        if (owner.TryGetOriginalIndexBuildMesh(index, out var entryMesh) &&
                            entryMesh.EnforcesProtectionFloor &&
                            entryMesh.CountProfile is { MinimumTarget: 0 } fullProfile &&
                            fullProfile.ProtectedFloorCount > 0 &&
                            index >= 0 && index < starting.Counts.Length &&
                            entryMesh.TryGetOutput(starting.Counts[index], out var entryOutput))
                        {
                            var safeRoom = Math.Max(0, entryOutput - fullProfile.ProtectedFloorCount);
                            if (safeRoom > 0) reduction = Math.Min(reduction, safeRoom);
                        }
                    }
                }
            }

            private bool Current()
            {
                if (closed || owner == null || owner.target == null || s_analysisInProgress ||
                    inputs == null || inputs != owner.measuredMeshes || !owner.HasMeasuredInputs(starting.Settings) ||
                    owner.Target.TargetTriangleCount != startingBudget || owner.Target.BuildTriangleReserve != startingReserve)
                    return false;
                var snap = owner.CaptureAllocations();
                return snap.Settings == starting.Settings && snap.Counts.SequenceEqual(starting.Counts);
            }

            private bool TryGetMesh(out MeasuredMeshResponse mesh)
            {
                if (Current() && owner.TryGetOriginalIndexBuildMesh(index, out mesh))
                    return true;
                mesh = null!;
                return false;
            }

            private bool VerifyCurrentMeshContent(MeasuredMeshResponse expectedMesh)
            {
                return Current() &&
                    owner.TryGetOriginalIndexBuildMesh(index, out var verified, verifyContentFingerprint: true) &&
                    ReferenceEquals(verified, expectedMesh);
            }

            private bool TryApplyReduction(MeasuredMeshResponse expectedMesh)
            {
                if (running || candidate < 0 || owner == null || owner.target == null ||
                    index < 0 || index >= owner.Target.Entries.Count ||
                    owner.Target.Entries[index].Fixed || !VerifyCurrentMeshContent(expectedMesh))
                {
                    candidate = -1;
                    message = string.Empty;
                    return false;
                }
                owner.ApplyMeshReductionCore(index, candidate, expectedMesh.SourceCount);
                return true;
            }

            private bool TryRestoreProtectionFloor(int protectedFloor)
            {
                if (running || owner == null || owner.target == null || owner.estimateRunning ||
                    index < 0 || index >= owner.Target.Entries.Count)
                    return false;
                var entry = owner.Target.Entries[index];
                if (!entry.Enabled || entry.Fixed || !entry.AllowBelowProtectionFloor) return false;
                owner.RestoreProtectionFloor(index, protectedFloor, inspectorRoot);
                return true;
            }

            private AllocationSnapshot GetCachedPopupSnapshot(MeshiaCascadingAvatarMeshSimplifierRendererEntry entry)
            {
                var rev = CurrentAnalysisRevision;
                if (cachedPopupSnapshot is { } snap &&
                    cachedSnapshotStateVersion == inspectorStateVersion &&
                    cachedSnapshotAnalysisRevision == rev &&
                    cachedSnapshotTarget == entry.TargetTriangleCount &&
                    cachedSnapshotAllowBelow == entry.AllowBelowProtectionFloor &&
                    cachedSnapshotFixed == entry.Fixed)
                {
                    return snap;
                }
                var fresh = owner.CaptureAllocations();
                cachedPopupSnapshot = fresh;
                cachedSnapshotStateVersion = inspectorStateVersion;
                cachedSnapshotAnalysisRevision = rev;
                cachedSnapshotTarget = entry.TargetTriangleCount;
                cachedSnapshotAllowBelow = entry.AllowBelowProtectionFloor;
                cachedSnapshotFixed = entry.Fixed;
                return fresh;
            }

            private void ResolvePopupState(
                out MeasuredMeshResponse? mesh,
                out bool isBuildMesh,
                out int output,
                out int protectedFloor,
                out bool isProtectedFaQem,
                out bool isBelowProtectionFloor,
                out bool isAtProtectionFloor,
                out int baselineOutput)
            {
                mesh = null;
                isBuildMesh = false;
                output = -1;
                protectedFloor = -1;
                isProtectedFaQem = false;
                isBelowProtectionFloor = false;
                isAtProtectionFloor = false;
                baselineOutput = -1;

                if (owner == null || owner.target == null || index < 0 || index >= owner.Target.Entries.Count)
                    return;

                var entry = owner.Target.Entries[index];
                isProtectedFaQem = entry.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem &&
                    !entry.DisableProtections && !entry.Options.AllowUnsafeGeometry;

                var currentSnap = GetCachedPopupSnapshot(entry);
                if (TryGetMesh(out var buildMesh))
                {
                    mesh = buildMesh;
                    isBuildMesh = true;
                }
                else if (owner.TryGetExistingEditableMesh(index, currentSnap, out var editableMesh))
                {
                    mesh = editableMesh;
                }

                var targetCount = isBuildMesh && index < starting.Counts.Length
                    ? starting.Counts[index]
                    : entry.TargetTriangleCount;

                if (mesh != null && mesh.TryGetOutput(targetCount, out var measuredOut))
                {
                    output = measuredOut;
                }
                else if (Preview.MeshiaCascadingAvatarMeshSimplifierPreview.IsEnabled() &&
                    entry.GetTargetRenderer(owner.Target) is { } renderer &&
                    !Preview.PreviewActivity.IsPending(renderer) &&
                    Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(renderer, out var previewCounts))
                {
                    output = previewCounts.simplified;
                }

                if (mesh?.CountProfile is { MinimumTarget: 0, ProtectedFloorCount: > 0 } cp)
                {
                    protectedFloor = cp.ProtectedFloorCount;
                }
                else if (!isBuildMesh && owner.TryGetMatchingProtectionFloorProfile(index, currentSnap, out var matchedProfile) &&
                    matchedProfile.MinimumTarget == 0 && matchedProfile.ProtectedFloorCount > 0)
                {
                    protectedFloor = matchedProfile.ProtectedFloorCount;
                }

                isBelowProtectionFloor = isProtectedFaQem && entry.AllowBelowProtectionFloor &&
                    (protectedFloor <= 0 || output < 0 || output < protectedFloor);
                isAtProtectionFloor = isProtectedFaQem && !isBelowProtectionFloor &&
                    protectedFloor > 0 && output >= 0 && output <= protectedFloor;

                if (output >= 0 && TryGetBuildAnalysisResult(owner.Target, out var analysis) &&
                    string.IsNullOrEmpty(analysis.Error) &&
                    analysis.Allocations is { } baseline)
                {
                    var baselineIndex = -1;
                    if (index < baseline.Outputs.Length && index < baseline.Counts.Length && baseline.Outputs[index] >= 0 &&
                        (baseline.Settings == currentSnap.Settings ||
                         (index < baseline.EntrySettings.Length && index < currentSnap.EntrySettings.Length &&
                          HasSameRendererReference(baseline.EntrySettings[index], currentSnap.EntrySettings[index]))))
                    {
                        baselineIndex = index;
                    }
                    else if (index < currentSnap.EntrySettings.Length)
                    {
                        var currentRefPath = ExtractReferencePathFromEntrySettings(currentSnap.EntrySettings[index]);
                        if (baseline.TryGetFirstValidBaselineIndex(currentRefPath, out var matchedIndex))
                            baselineIndex = matchedIndex;
                    }
                    if (baselineIndex >= 0 && baselineIndex < baseline.Outputs.Length && baseline.Outputs[baselineIndex] >= 0)
                        baselineOutput = baseline.Outputs[baselineIndex];
                }
            }

            public override Vector2 GetWindowSize()
            {
                ResolvePopupState(out _, out var isBuildMesh, out var output, out var protectedFloor,
                    out var isProtectedFaQem, out var isBelowProtectionFloor, out var isAtProtectionFloor, out var baselineOutput);
                var entry = owner != null && owner.target != null && index >= 0 && index < owner.Target.Entries.Count
                    ? owner.Target.Entries[index]
                    : null;
                var extraBaseline = baselineOutput >= 0 ? 18f : 0f;
                var extraFloor = isProtectedFaQem && protectedFloor > 0 ? 18f : 0f;
                var extraLocked = entry != null && entry.Fixed ? 22f : 0f;

                if (isBelowProtectionFloor)
                    return new(370f, 220f + extraFloor + extraBaseline + extraLocked);
                if (isAtProtectionFloor)
                    return new(370f, 210f + extraBaseline);
                if (!isBuildMesh || output < 0)
                    return new(370f, 105f);
                return new(370f, 305f + extraFloor + extraBaseline + extraLocked);
            }
            public override void OnClose() => closed = true;

            public override void OnGUI(Rect rect)
            {
                if (owner == null || owner.target == null || index < 0 || index >= owner.Target.Entries.Count) return;
                var entry = owner.Target.Entries[index];
                GUILayout.Label(entry.GetTargetRenderer(owner.Target)?.name ?? Tr("Mesh output"), EditorStyles.boldLabel);

                ResolvePopupState(out var mesh, out var isBuildMesh, out var output, out var protectedFloor,
                    out var isProtectedFaQem, out var isBelowProtectionFloor, out var isAtProtectionFloor, out var baselineOutput);

                if (isBelowProtectionFloor)
                {
                    GUILayout.Label(output >= 0
                        ? Format("Output: {0:N0}", output)
                        : Format("Target: {0:N0}", entry.TargetTriangleCount));
                    if (protectedFloor > 0)
                        GUILayout.Label(Format("Protection floor: {0:N0}", protectedFloor));
                    if (baselineOutput >= 0)
                        GUILayout.Label(Format("Change since last build: {0:N0} → {1:N0}", baselineOutput, output));
                    EditorGUILayout.HelpBox(
                        protectedFloor > 0
                            ? Format("Warning: Below protection floor ({0:N0}). Shape, seams, or deformation may degrade.", protectedFloor)
                            : Tr("Warning: Below protection floor. Shape, seams, or deformation may degrade."),
                        MessageType.Warning);
                    using (new EditorGUI.DisabledScope(running || owner.estimateRunning || entry.Fixed))
                    {
                        var restoreLabel = protectedFloor > 0
                            ? Format("Restore to protection floor ({0:N0})", protectedFloor)
                            : Tr("Restore full protection");
                        if (GUILayout.Button(restoreLabel))
                        {
                            if (TryRestoreProtectionFloor(protectedFloor))
                                editorWindow.Close();
                            else
                                editorWindow?.Repaint();
                        }
                    }
                    if (entry.Fixed)
                        GUILayout.Label(Tr("Unlock this mesh to restore its protection floor."), EditorStyles.wordWrappedLabel);
                    GUILayout.Label(Tr("Undo restores the previous target."), EditorStyles.wordWrappedMiniLabel);
                    showDetails = EditorGUILayout.Foldout(showDetails, Tr("Calculation details"));
                    if (showDetails) GUILayout.Label(Format("Internal simplifier target: {0:N0}", entry.TargetTriangleCount));
                    return;
                }

                if (isAtProtectionFloor)
                {
                    GUILayout.Label(Format("Output: {0:N0}", output));
                    GUILayout.Label(Format("Protection floor: {0:N0}", protectedFloor));
                    if (baselineOutput >= 0)
                        GUILayout.Label(Format("Change since last build: {0:N0} → {1:N0}", baselineOutput, output));
                    EditorGUILayout.HelpBox(
                        Format("At protection floor ({0:N0}). Drag the slider lower or enter a smaller number to manually relax protections, or adjust this mesh's protection settings.", protectedFloor),
                        MessageType.Info);
                    showDetails = EditorGUILayout.Foldout(showDetails, Tr("Calculation details"));
                    if (showDetails) GUILayout.Label(Format("Internal simplifier target: {0:N0}", entry.TargetTriangleCount));
                    return;
                }

                if (!isBuildMesh || mesh == null)
                {
                    EditorGUILayout.HelpBox(Tr("Analyze Build to refresh this mesh's measurements, then reopen this panel."), MessageType.Info);
                    return;
                }
                var targetCount = starting.Counts[index];
                if (output < 0)
                {
                    GUILayout.Label(Tr("Updating the output for this target..."));
                    return;
                }
                GUILayout.Label(Format("Output: {0:N0}", output));
                if (isProtectedFaQem && protectedFloor > 0)
                    GUILayout.Label(Format("Protection floor: {0:N0}", protectedFloor));
                if (baselineOutput >= 0)
                    GUILayout.Label(Format("Change since last build: {0:N0} → {1:N0}", baselineOutput, output));
                EditorGUILayout.HelpBox(Tr("Before other build tools run. Analyze Build verifies the avatar total."), MessageType.None);
                using (new EditorGUI.DisabledScope(running || owner.estimateRunning || entry.Fixed))
                {
                    var next = Math.Max(1, EditorGUILayout.IntField(Tr("Reduce output by"), reduction));
                    if (next != reduction) { reduction = next; candidate = -1; message = string.Empty; }
                    if (GUILayout.Button(Tr("Measure reduction"))) _ = Measure(mesh, targetCount, output);
                }
                if (entry.Fixed) GUILayout.Label(Tr("Unlock this mesh to reduce its output."), EditorStyles.wordWrappedLabel);
                GUILayout.Label(running ? Tr("Measuring mesh responses...") : message, EditorStyles.wordWrappedLabel);
                using (new EditorGUI.DisabledScope(running || candidate < 0 || !Current() || entry.Fixed))
                {
                    if (GUILayout.Button(Tr("Apply reduction")))
                    {
                        if (TryApplyReduction(mesh))
                            editorWindow.Close();
                        else
                            editorWindow?.Repaint();
                    }
                }
                GUILayout.Label(Tr("Keeps this saving instead of redistributing it. Undo restores the previous targets."), EditorStyles.wordWrappedMiniLabel);
                showDetails = EditorGUILayout.Foldout(showDetails, Tr("Calculation details"));
                if (showDetails) GUILayout.Label(Format("Internal simplifier target: {0:N0}", targetCount));
            }

            private async System.Threading.Tasks.Task Measure(MeasuredMeshResponse mesh, int targetCount, int output)
            {
                if (!VerifyCurrentMeshContent(mesh))
                {
                    candidate = -1;
                    message = string.Empty;
                    if (!closed && editorWindow != null) editorWindow.Repaint();
                    return;
                }
                running = owner.estimateRunning = true;
                candidate = -1;
                try
                {
                    var requestedReduction = reduction;
                    if (mesh.EnforcesProtectionFloor &&
                        mesh.CountProfile is { MinimumTarget: 0, ProtectedFloorCount: > 0 } floorProfile &&
                        output > floorProfile.ProtectedFloorCount)
                    {
                        requestedReduction = Math.Min(requestedReduction, output - floorProfile.ProtectedFloorCount);
                    }
                    var searchTask = MeasuredMeshBudget.FindReductionAsync(mesh, targetCount, requestedReduction, Current);
                    var yielded = !searchTask.IsCompleted;
                    var found = await searchTask;
                    if (!Current() || (yielded && !VerifyCurrentMeshContent(mesh))) return;
                    var saving = output - mesh.Outputs[found];
                    if (saving > 0)
                    {
                        candidate = found;
                        message = Format("{0:N0} fewer triangles · output {1:N0}", saving, mesh.Outputs[found]);
                    }
                    else message = Tr("No suitable reduction found with these settings. Your target is unchanged.");
                }
                catch (OperationCanceledException) { }
                catch (Exception exception)
                {
                    message = Tr("Measurement failed. Your target is unchanged.");
                    Debug.LogException(exception);
                }
                finally
                {
                    running = false;
                    if (owner != null) owner.estimateRunning = false;
                    if (!closed && editorWindow != null) editorWindow.Repaint();
                }
            }
        }

        private void RestoreProtectionFloor(int index, int protectedFloor, VisualElement? root = null)
        {
            if (index < 0 || index >= Target.Entries.Count) return;
            var entry = Target.Entries[index];
            if (!entry.Enabled || entry.Fixed || !entry.AllowBelowProtectionFloor) return;

            CancelPendingOutputEdit();

            var nextTarget = entry.TargetTriangleCount;
            if (protectedFloor > 0)
            {
                nextTarget = Math.Max(nextTarget, protectedFloor);
                if (TryGetOriginalTriangleCount(entry, false, out var maximum))
                    nextTarget = Mathf.Clamp(nextTarget, 0, maximum);
            }

            Undo.IncrementCurrentGroup();
            var undoGroup = Undo.GetCurrentGroup();
            var undoName = Tr("Restore protection floor");
            Undo.SetCurrentGroupName(undoName);
            Undo.RecordObject(Target, undoName);
            entry.AllowBelowProtectionFloor = false;
            entry.TargetTriangleCount = nextTarget;
            EditorUtility.SetDirty(Target);
            serializedObject.Update();
            if (Target.AutoAdjustEnabled)
            {
                AdjustQualityCore(index);
            }
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(undoGroup);
            reversibleEditUndoGroups.Add(undoGroup);
            Undo.IncrementCurrentGroup();
            serializedObject.Update();
            outputFeedbackIndex = -1;
            inspectorStateVersion++;
            InvalidateTriangleAnalysis();
            if (root != null && root.panel != null && !s_analysisInProgress)
                RefreshPanelsWithSharedSnapshot(root);
        }

        private void ApplyMeshReduction(int index, int value)
            => ApplyMeshReductionCore(index, value, sourceCount: null);

        private void ApplyMeshReductionCore(int index, int value, int? sourceCount)
        {
            // This explicit output-saving action keeps other targets unchanged. Ordinary
            // sliders still rebalance; reserve the allocation change so later edits retain it.
            if (index < 0 || index >= Target.Entries.Count) return;
            var entry = Target.Entries[index];
            var previous = entry.TargetTriangleCount;
            var effectivePrevious = sourceCount.HasValue ? Math.Min(previous, sourceCount.Value) : previous;
            if (!entry.Enabled || entry.Fixed || value < 1 || value >= effectivePrevious) return;
            var rawCount = TryGetOriginalTriangleCount(entry, false, out var originalTriangles)
                ? originalTriangles
                : previous;
            var phantomExcessRemoved = Math.Max(0, Math.Min(rawCount, previous) - effectivePrevious);
            var allocationSaving = Math.Max(0, effectivePrevious - value);
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(Target, Tr("Apply reduction"));
            Target.Entries[index].TargetTriangleCount = value;
            var baseReserve = Target.BuildTriangleReserve < 0 && phantomExcessRemoved > 0
                ? Math.Min(0L, (long)Target.BuildTriangleReserve + phantomExcessRemoved)
                : (long)Target.BuildTriangleReserve;
            Target.BuildTriangleReserve = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue,
                baseReserve + allocationSaving));
            EditorUtility.SetDirty(Target);
            Undo.FlushUndoRecordObjects();
            serializedObject.Update();
            InvalidateTriangleAnalysisRevisionOnly();
        }

        private void SetManualAllocation(int index, int value)
            => SetManualAllocationCore(index, value, null);

        private void SetManualAllocationCore(int index, int value, bool? allowBelowProtectionFloor)
        {
            serializedObject.Update();
            if (index < 0 || index >= Target.Entries.Count) return;
            var entry = Target.Entries[index];
            if (!entry.Enabled || !entry.IsValid(Target) ||
                !TryGetOriginalTriangleCount(entry, false, out var maximum)) return;
            value = Mathf.Clamp(value, 0, maximum);
            var previous = entry.TargetTriangleCount;
            var allowChanged = allowBelowProtectionFloor.HasValue && allowBelowProtectionFloor.Value != entry.AllowBelowProtectionFloor;
            if (value == previous && !allowChanged) return;

            Undo.IncrementCurrentGroup();
            var undoGroup = Undo.GetCurrentGroup();
            var undoName = Tr("Change mesh triangle count");
            Undo.SetCurrentGroupName(undoName);

            // Handle both controls explicitly: serialized binding refreshes must never
            // masquerade as another user edit and recursively redistribute the budget.
            var entryProp = EntriesProperty.GetArrayElementAtIndex(index);
            entryProp
                .FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.TargetTriangleCount))
                .intValue = value;
            if (allowChanged)
            {
                entryProp
                    .FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.AllowBelowProtectionFloor))
                    .boolValue = allowBelowProtectionFloor!.Value;
            }
            serializedObject.ApplyModifiedProperties();
            var clearedOtherOverride = false;
            if (Target.AutoAdjustEnabled)
            {
                clearedOtherOverride = AdjustQualityCore(index);
            }
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(undoGroup);
            if (allowChanged || clearedOtherOverride)
                reversibleEditUndoGroups.Add(undoGroup);
            else
                allocationUndoGroups[undoGroup] = undoName;
            // Seal this group so a subsequent geometry edit cannot share it.
            Undo.IncrementCurrentGroup();
            if (allowChanged || clearedOtherOverride)
                InvalidateTriangleAnalysis();
            else
                InvalidateTriangleAnalysisRevisionOnly();
        }

        private static int EstimateMaterialSlotMaskedTriangles(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            Renderer? renderer,
            int originalCount,
            Mesh? effectiveSourceMesh = null,
            int[]? effectiveSubMeshCounts = null)
        {
            if (renderer == null || entry.ProtectedAreas == null || entry.ProtectedAreas.Count == 0)
                return 0;
            var mesh = effectiveSourceMesh != null ? effectiveSourceMesh : RendererUtility.GetMesh(renderer);
            if (mesh == null) return 0;

            HashSet<int>? maskedSlots = null;
            for (var m = 0; m < entry.ProtectedAreas.Count; m++)
            {
                var mask = entry.ProtectedAreas[m];
                if (mask == null || !mask.Enabled || mask.Kind != DecimationMaskKind.MaterialSlots) continue;
                var resolved = DecimationMasks.ResolveMaterialSlotIndices(mesh, mask, out _);
                if (resolved.Length == 0) continue;
                maskedSlots ??= new HashSet<int>();
                for (var s = 0; s < resolved.Length; s++) maskedSlots.Add(resolved[s]);
            }
            if (maskedSlots == null) return 0;

            var subCounts = effectiveSubMeshCounts ?? DecimationMasks.GetSubMeshTriangleCounts(mesh);
            var maskedTris = 0;
            foreach (var s in maskedSlots)
            {
                if (s >= 0 && s < subCounts.Length) maskedTris += subCounts[s];
            }
            return Math.Min(originalCount, maskedTris);
        }

        private int EstimateEntryProtectedFloor(
            int index,
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            Renderer? renderer,
            AllocationSnapshot snapshot,
            int originalCount,
            Mesh? effectiveSourceMesh = null,
            int[]? effectiveSubMeshCounts = null)
        {
            var floor = EstimateMaterialSlotMaskedTriangles(entry, renderer, originalCount, effectiveSourceMesh, effectiveSubMeshCounts);
            if (TryGetMatchingProtectionFloorProfile(index, snapshot, out var profile) &&
                profile.MinimumTarget == 0 && profile.ProtectedFloorCount > 0)
            {
                floor = Math.Max(floor, Math.Min(originalCount, profile.ProtectedFloorCount));
            }
            return floor;
        }

        internal void RebalanceOnEntryEnabled(int enabledIndex)
        {
            serializedObject.ApplyModifiedProperties();
            var target = Target;
            var entries = target.Entries;
            if (enabledIndex < 0 || enabledIndex >= entries.Count)
            {
                AdjustQuality();
                return;
            }

            var snapshot = CaptureAllocations();
            var enabledEntry = entries[enabledIndex];
            if (!enabledEntry.Enabled || enabledEntry.Fixed || !enabledEntry.IsValid(target) ||
                !TryGetEffectiveSourceTriangleCount(enabledIndex, snapshot, out var enabledOriginal, out _, out _, verifyContentFingerprint: true) ||
                enabledOriginal <= 0)
            {
                AdjustQuality();
                return;
            }

            var targetTotalCount = (int)Math.Min(int.MaxValue, Math.Max(0L,
                (long)TargetTriangleCountProperty.intValue - target.BuildTriangleReserve));

            var roleContext = AvatarProtectionPreset.CreateContext(target);
            long lockedTotal = 0L;
            long adjustableOriginalTotal = 0L;
            double totalWeight = 0d;
            double enabledWeight = 0d;
            var enabledFloor = 0;

            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (!entry.IsValid(target)) continue;

                var isBelowFloorOverride = entry.AllowBelowProtectionFloor && !entry.DisableProtections &&
                    !entry.Options.AllowUnsafeGeometry && entry.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem;
                if (!entry.Enabled || entry.Fixed || isBelowFloorOverride)
                {
                    if (TryGetSimplifiedTriangleCount(entry, false, out var currentCount))
                        lockedTotal += Math.Max(0, currentCount);
                    continue;
                }

                if (!TryGetEffectiveSourceTriangleCount(i, snapshot, out var orig, out var effectiveSourceMesh, out var effectiveSubMeshCounts, verifyContentFingerprint: true))
                    continue;

                var renderer = entry.GetTargetRenderer(target);
                var role = AvatarProtectionPreset.ClassifyBudgetRole(roleContext, renderer, entry);
                var floor = EstimateEntryProtectedFloor(i, entry, renderer, snapshot, orig, effectiveSourceMesh, effectiveSubMeshCounts);
                if (i == enabledIndex) enabledFloor = floor;
                var reducible = Math.Max(0, orig - floor);
                adjustableOriginalTotal += orig;
                var mult = AvatarProtectionPreset.GetReductionBudgetMultiplier(role);
                var w = reducible * mult;
                totalWeight += w;
                if (i == enabledIndex) enabledWeight = w;
            }

            long adjustableBudget = Math.Max(0L, targetTotalCount - lockedTotal);
            long totalReductionNeeded = Math.Max(0L, adjustableOriginalTotal - adjustableBudget);

            if (totalReductionNeeded > 0L && totalWeight > 0d && enabledWeight > 0d)
            {
                var enabledReducible = Math.Max(0, enabledOriginal - enabledFloor);
                var fairReduction = (long)Math.Round(totalReductionNeeded * (enabledWeight / totalWeight));
                fairReduction = Math.Clamp(fairReduction, 0L, (long)enabledReducible);
                if (fairReduction == 0L && enabledReducible > 0) fairReduction = 1L;

                var fairTarget = (int)Math.Clamp((long)enabledOriginal - fairReduction, (long)enabledFloor, (long)enabledOriginal);
                if (fairTarget != enabledEntry.TargetTriangleCount)
                {
                    Undo.RecordObject(target, Tr("Adjust Quality"));
                    enabledEntry.TargetTriangleCount = fairTarget;
                    EditorUtility.SetDirty(target);
                    serializedObject.Update();
                    if (AdjustQualityCore(fixedIndex: enabledIndex))
                    {
                        reversibleEditUndoGroups.Add(Undo.GetCurrentGroup());
                        InvalidateTriangleAnalysis();
                    }
                    return;
                }
            }

            AdjustQuality();
        }

        private void AdjustQuality(int fixedIndex = -1)
        {
            if (AdjustQualityCore(fixedIndex))
            {
                reversibleEditUndoGroups.Add(Undo.GetCurrentGroup());
                InvalidateTriangleAnalysis();
            }
        }

        private bool AdjustQualityCore(int fixedIndex = -1)
        {
            serializedObject.ApplyModifiedProperties();
            var target = Target;
            var entries = target.Entries;

            Undo.RecordObject(target, Tr("Adjust Quality"));

            var adjustSnap = CaptureAllocations();
            var allocatedBeforeClamp = GetTotalSimplifiedTriangleCount(false);
            var clampedAnyOverSource = false;
            var roleContext = AvatarProtectionPreset.CreateContext(target);
            var entryRoles = new AvatarMeshRole[entries.Count];
            var entryOriginal = new int[entries.Count];
            var entryMaterialFloor = new int[entries.Count];
            var entryValid = new bool[entries.Count];
            var entryProtectedFloor = new int[entries.Count];
            var anyBelowFloor = false;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (!entry.IsValid(target)) continue;
                var isAdjustableEntry = entry.Enabled && !entry.Fixed && i != fixedIndex;
                int originalCount;
                Mesh? effectiveSourceMesh = null;
                int[]? effectiveSubMeshCounts = null;
                if (isAdjustableEntry)
                {
                    if (!TryGetEffectiveSourceTriangleCount(i, adjustSnap, out originalCount, out effectiveSourceMesh, out effectiveSubMeshCounts, verifyContentFingerprint: true)) continue;
                    // Clamp phantom uncut allocations above the available post-cut mesh so they
                    // cannot starve sibling meshes or create phantom headroom.
                    if (entry.TargetTriangleCount > originalCount)
                    {
                        entry.TargetTriangleCount = originalCount;
                        clampedAnyOverSource = true;
                    }
                }
                else
                {
                    if (!TryGetOriginalTriangleCount(entry, false, out originalCount)) continue;
                }
                var renderer = entry.GetTargetRenderer(target);
                entryValid[i] = true;
                entryOriginal[i] = originalCount;
                entryMaterialFloor[i] = EstimateMaterialSlotMaskedTriangles(entry, renderer, originalCount, effectiveSourceMesh, effectiveSubMeshCounts);
                entryRoles[i] = AvatarProtectionPreset.ClassifyBudgetRole(roleContext, renderer, entry);
                if (entry.AllowBelowProtectionFloor && !entry.DisableProtections &&
                    !entry.Options.AllowUnsafeGeometry && entry.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem)
                {
                    anyBelowFloor = true;
                }
            }
            // Conservatively reconcile a negative BuildTriangleReserve (capped at 0) by the actual
            // nominal allocation delta removed when clamping over-source targets, matching WithinBudget
            // and ApplyMeshReductionCore so legacy phantom reserves cannot overshoot the budget.
            if (clampedAnyOverSource && target.BuildTriangleReserve < 0)
            {
                var clampedExcess = Math.Max(0L, (long)allocatedBeforeClamp - GetTotalSimplifiedTriangleCount(false));
                if (clampedExcess > 0L)
                {
                    target.BuildTriangleReserve = (int)Math.Min(0L, (long)target.BuildTriangleReserve + clampedExcess);
                }
            }
            // Only successful full builds calibrate allocations in either direction.
            // The requested final budget remains unchanged; preview estimates cannot change it.
            var targetTotalCount = (int)Math.Min(int.MaxValue, Math.Max(0L,
                (long)TargetTriangleCountProperty.intValue - target.BuildTriangleReserve));
            if (anyBelowFloor)
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    if (!entryValid[i] || !entries[i].AllowBelowProtectionFloor) continue;
                    if (TryGetMatchingProtectionFloorProfile(i, adjustSnap, out var floorProfile) &&
                        floorProfile.MinimumTarget == 0 && floorProfile.ProtectedFloorCount > 0)
                    {
                        entryProtectedFloor[i] = floorProfile.ProtectedFloorCount;
                    }
                }
            }

            // Role-weighted water-filling using 64-bit aggregate totals and largest-remainder rounding
            // so tiny adjustments always honor role priority instead of list order and huge shared-mesh
            // aggregates never overflow 32-bit ints.
            var clearedAnyOverride = false;
            var candidates = new List<(int Index, int Current, int Capacity, double Weight, double Multiplier, long Floor, double Remainder)>(entries.Count);
            for (int iteration = 0; iteration < 5; iteration++)
            {
                long currentTotal = 0L;
                long adjustableTotal = 0L;
                for (int i = 0; i < entries.Count; i++)
                {
                    if (!entryValid[i]) continue;
                    var entry = entries[i];
                    int triangleCount;
                    if (entry.Enabled && !entry.Fixed && i != fixedIndex)
                    {
                        triangleCount = Math.Min(entryOriginal[i], Math.Max(0, entry.TargetTriangleCount));
                        currentTotal += triangleCount;
                        adjustableTotal += triangleCount;
                    }
                    else
                    {
                        if (!TryGetSimplifiedTriangleCount(entry, false, out triangleCount)) continue;
                        currentTotal += triangleCount;
                    }
                }

                // Excluded/locked meshes can consume the whole budget. Remaining
                // allocations may reach zero; the simplifier still retains its guards.
                long adjustableTargetCount = Math.Max(0L, targetTotalCount - (currentTotal - adjustableTotal));
                long delta = adjustableTargetCount - adjustableTotal;
                if (delta == 0L) break;

                candidates.Clear();
                if (delta < 0L)
                {
                    long need = -delta;
                    double totalWeight = 0d;
                    for (int i = 0; i < entries.Count; i++)
                    {
                        if (!entryValid[i] || i == fixedIndex) continue;
                        var entry = entries[i];
                        if (!entry.Enabled || entry.Fixed) continue;
                        // Never automatically crush a protected FA-QEM mesh that was manually
                        // pushed below its protection floor (or across its known protection floor).
                        if (entry.AllowBelowProtectionFloor && !entry.DisableProtections &&
                            !entry.Options.AllowUnsafeGeometry && entry.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem)
                        {
                            continue;
                        }
                        var currentValue = Math.Min(entryOriginal[i], Math.Max(0, entry.TargetTriangleCount));
                        var reducibleCapacity = Math.Max(0, currentValue - entryMaterialFloor[i]);
                        if (reducibleCapacity <= 0) continue;
                        var mult = AvatarProtectionPreset.GetReductionBudgetMultiplier(entryRoles[i]);
                        var w = reducibleCapacity * mult;
                        if (w <= 0d) continue;
                        totalWeight += w;
                        candidates.Add((i, currentValue, reducibleCapacity, w, mult, 0L, 0d));
                    }
                    if (totalWeight <= 0d || candidates.Count == 0) break;

                    long allocated = 0L;
                    for (int c = 0; c < candidates.Count; c++)
                    {
                        var item = candidates[c];
                        var exact = need * (item.Weight / totalWeight);
                        var floored = Math.Min((long)item.Capacity, (long)Math.Floor(exact));
                        item.Floor = floored;
                        item.Remainder = floored < item.Capacity ? exact - floored : -1d;
                        candidates[c] = item;
                        allocated += floored;
                    }

                    long residual = need - allocated;
                    if (residual > 0L)
                    {
                        candidates.Sort((a, b) =>
                        {
                            var cmp = b.Remainder.CompareTo(a.Remainder);
                            if (cmp != 0) return cmp;
                            cmp = b.Multiplier.CompareTo(a.Multiplier);
                            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
                        });
                        for (int c = 0; c < candidates.Count && residual > 0L; c++)
                        {
                            var item = candidates[c];
                            if (item.Floor >= item.Capacity) continue;
                            item.Floor += 1L;
                            candidates[c] = item;
                            residual--;
                        }
                    }

                    var changedAny = false;
                    for (int c = 0; c < candidates.Count; c++)
                    {
                        var item = candidates[c];
                        if (item.Floor <= 0L) continue;
                        var entry = entries[item.Index];
                        var newValue = (int)Math.Clamp((long)item.Current - item.Floor, 0L, (long)entryOriginal[item.Index]);
                        if (newValue != entry.TargetTriangleCount)
                        {
                            entry.TargetTriangleCount = newValue;
                            changedAny = true;
                        }
                    }
                    if (!changedAny) break;
                }
                else
                {
                    long spare = delta;
                    double totalWeight = 0d;
                    for (int i = 0; i < entries.Count; i++)
                    {
                        if (!entryValid[i] || i == fixedIndex) continue;
                        var entry = entries[i];
                        if (!entry.Enabled || entry.Fixed) continue;
                        var currentValue = Math.Min(entryOriginal[i], Math.Max(0, entry.TargetTriangleCount));
                        var headroom = entryOriginal[i] - currentValue;
                        if (headroom <= 0) continue;
                        var mult = AvatarProtectionPreset.GetIncreaseBudgetMultiplier(entryRoles[i]);
                        var w = headroom * mult;
                        if (w <= 0d) continue;
                        totalWeight += w;
                        candidates.Add((i, currentValue, headroom, w, mult, 0L, 0d));
                    }
                    if (totalWeight <= 0d || candidates.Count == 0) break;

                    long allocated = 0L;
                    for (int c = 0; c < candidates.Count; c++)
                    {
                        var item = candidates[c];
                        var exact = spare * (item.Weight / totalWeight);
                        var floored = Math.Min((long)item.Capacity, (long)Math.Floor(exact));
                        item.Floor = floored;
                        item.Remainder = floored < item.Capacity ? exact - floored : -1d;
                        candidates[c] = item;
                        allocated += floored;
                    }

                    long residual = spare - allocated;
                    if (residual > 0L)
                    {
                        candidates.Sort((a, b) =>
                        {
                            var cmp = b.Remainder.CompareTo(a.Remainder);
                            if (cmp != 0) return cmp;
                            cmp = b.Multiplier.CompareTo(a.Multiplier);
                            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
                        });
                        for (int c = 0; c < candidates.Count && residual > 0L; c++)
                        {
                            var item = candidates[c];
                            if (item.Floor >= item.Capacity) continue;
                            item.Floor += 1L;
                            candidates[c] = item;
                            residual--;
                        }
                    }

                    var changedAny = false;
                    for (int c = 0; c < candidates.Count; c++)
                    {
                        var item = candidates[c];
                        if (item.Floor <= 0L) continue;
                        var entry = entries[item.Index];
                        var newValue = (int)Math.Clamp((long)item.Current + item.Floor, 0L, (long)entryOriginal[item.Index]);
                        if (newValue != entry.TargetTriangleCount)
                        {
                            entry.TargetTriangleCount = newValue;
                            changedAny = true;
                            if (entry.AllowBelowProtectionFloor && entryProtectedFloor[item.Index] > 0 &&
                                newValue >= entryProtectedFloor[item.Index])
                            {
                                entry.AllowBelowProtectionFloor = false;
                                clearedAnyOverride = true;
                            }
                        }
                    }
                    if (!changedAny) break;
                }
            }
            EditorUtility.SetDirty(target);
            serializedObject.Update();
            return clearedAnyOverride;
        }

        private void SetQualityAll(float ratio)
        {
            var target = Target;
            var entries = target.Entries;
            var entriesProperty = EntriesProperty;
            var snapshot = CaptureAllocations();
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (!entry.IsValid(target) || !entry.Enabled || entry.Fixed) continue;

                var entryProperty = entriesProperty.GetArrayElementAtIndex(i);
                if (!TryGetEffectiveSourceTriangleCount(i, snapshot, out var originalTriangleCount, out _, out _, verifyContentFingerprint: true)) continue;
                var targetTriangleCountProperty = entryProperty.FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.TargetTriangleCount));
                targetTriangleCountProperty.intValue = Mathf.Clamp(
                    (int)(originalTriangleCount * ratio),
                    0,
                    originalTriangleCount);
            }
        }
    }
}

#endif
