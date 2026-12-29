#nullable enable
#if ENABLE_MODULAR_AVATAR

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Pool;
using UnityEditor;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf.runtime;
using static MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider;
using MeshiaKai.MeshSimplification.Ndmf.Editor.Preview;
using UnityEngine.UIElements;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    internal partial class MeshiaCascadingAvatarMeshSimplifierEditor
    {
        private static readonly Texture?[] SpinnerFrames = new Texture?[12];
        private static readonly Regex CutBudgetVersionRegex = new("\"CutBudgetVersion\":-?\\d+", RegexOptions.Compiled);
        private static readonly Regex ProtectionCycleBackupRegex = new("\"ProtectionCycleBackup\":\\{[^}]*\\}", RegexOptions.Compiled);
        private static readonly Regex AllocationNumberRegex = new("\"(?:TargetTriangleCount|BuildTriangleReserve)\":-?\\d+", RegexOptions.Compiled);
        private static readonly Regex AutoAdjustRegex = new("\"AutoAdjustEnabled\":(?:true|false)", RegexOptions.Compiled);

        private static Texture? GetSpinnerFrame(int frame)
        {
            return SpinnerFrames[frame] ??= EditorGUIUtility.IconContent($"WaitSpin{frame:00}")?.image;
        }

        private void AddBackgroundCalculationIndicator(VisualElement root)
        {
            var header = root.Q<Foldout>("EstimatesAndBuildDetails").Q<Toggle>();
            var indicator = new VisualElement { name = "BackgroundCalculationIndicator", pickingMode = PickingMode.Ignore };
            indicator.style.flexDirection = FlexDirection.Row;
            indicator.style.alignItems = Align.Center;
            indicator.style.marginLeft = 8;
            indicator.style.flexShrink = 0;
            indicator.style.visibility = Visibility.Hidden;
            var spinner = new Image { name = "BackgroundCalculationSpinner", pickingMode = PickingMode.Ignore };
            spinner.style.width = spinner.style.height = 12;
            spinner.style.marginRight = 3;
            indicator.Add(spinner);
            var label = new Label { name = "BackgroundCalculationLabel", pickingMode = PickingMode.Ignore };
            label.style.fontSize = 11;
            indicator.Add(label);
            // Keep the badge in the foldout header, including when the body is collapsed.
            // Hidden (rather than removed) reserves its width so the heading never jumps.
            header.Add(indicator);
            root.schedule.Execute(() => RefreshBackgroundCalculationIndicator(root)).Every(100);
            RefreshBackgroundCalculationIndicator(root);
        }

        private void RefreshBackgroundCalculationIndicator(VisualElement root)
        {
            var indicator = root.Q<VisualElement>("BackgroundCalculationIndicator");
            if (indicator == null) return;
            var previewBusy = false;
            if (this != null && target != null && Target.isActiveAndEnabled && MeshiaCascadingAvatarMeshSimplifierPreview.IsEnabled())
            {
                var entries = Target.Entries;
                for (var i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    if (entry.Enabled && entry.GetTargetRenderer(Target) is { } renderer && PreviewActivity.IsPending(renderer))
                    {
                        previewBusy = true;
                        break;
                    }
                }
            }
            var busy = this != null && target != null && !s_analysisInProgress &&
                (pendingOutputIndex >= 0 || estimateScheduled || estimateRunning || previewBusy);
            indicator.style.visibility = busy ? Visibility.Visible : Visibility.Hidden;
            if (!busy) return;
            root.Q<Label>("BackgroundCalculationLabel").text = previewBusy && pendingOutputIndex < 0 && !estimateRunning
                ? Tr("Updating preview...") : Tr("Calculating...");
            var frame = (int)(EditorApplication.timeSinceStartup * 10) % 12;
            root.Q<Image>("BackgroundCalculationSpinner").image = GetSpinnerFrame(frame);
        }

        private void RefreshInspectorOnPollTick(VisualElement root)
        {
            if (this == null || target == null || root.panel == null) return;
            var quickHash = ComputeQuickPollFingerprint(root);
            if (hasLastIdlePollHash && quickHash == lastIdlePollHash) return;
            lastIdlePollHash = quickHash;
            hasLastIdlePollHash = true;
            RefreshPanelsWithSharedSnapshot(root);
        }

        private void RefreshPanelsWithSharedSnapshot(VisualElement root, AllocationSnapshot? sharedAllocations = null)
        {
            if (this == null || target == null) return;
            var snapshot = sharedAllocations ?? CaptureAllocations();
            RefreshPreviewShortfallsCore(root, snapshot);
            RefreshBudgetGuidanceCore(root, snapshot);
            lastIdlePollHash = ComputeQuickPollFingerprint(root);
            hasLastIdlePollHash = true;
        }

        private (ulong h1, ulong h2) ComputeQuickPollFingerprint(VisualElement root)
        {
            ulong h1 = 14695981039346656037UL;
            ulong h2 = 1099511628211UL;
            void AddInt(int value)
            {
                unchecked
                {
                    h1 = (h1 ^ (uint)value) * 1099511628211UL;
                    h2 = (h2 * 6364136223846793005UL) ^ (uint)(value + 0x9e3779b9);
                }
            }
            void AddUlong(ulong value)
            {
                AddInt((int)value);
                AddInt((int)(value >> 32));
            }
            void AddString(string? text)
            {
                if (string.IsNullOrEmpty(text)) { AddInt(0); return; }
                AddInt(text!.Length);
                for (var i = 0; i < text.Length; i++) AddInt(text[i]);
            }

            AddString(CurrentLocale);
            AddInt(inspectorStateVersion);
            AddInt(EditorUtility.GetDirtyCount(Target));
            AddInt(CurrentAnalysisRevision);
            AddInt(lastAnalysisRunRevision);
            AddString(lastAnalysisRunMessage);
            AddInt(meshInputRevision);
            AddInt(externalInputRevision);
            AddInt(Target.enabled ? 1 : 0);
            AddInt(Target.gameObject.activeInHierarchy ? 1 : 0);
            AddInt(Target.TargetTriangleCount);
            AddInt(Target.BuildTriangleReserve);
            AddInt(Target.AutoAdjustEnabled ? 1 : 0);
            AddInt(Target.AvoidLayerClipping ? 1 : 0);
            AddInt(Target.PoseAwareJointSimplification ? 1 : 0);
            AddInt(AreCalculationDetailsVisible(root) ? 1 : 0);
            AddInt(root.Q<Foldout>("BudgetBreakdown")?.value == true ? 1 : 0);
            AddInt(MeshiaCascadingAvatarMeshSimplifierPreview.IsEnabled() ? 1 : 0);
            AddInt(pendingOutputIndex);
            AddInt(pendingOutputCount);
            AddInt(estimateScheduled ? 1 : 0);
            AddInt(estimateRunning ? 1 : 0);
            AddInt(s_analysisInProgress ? 1 : 0);
            AddInt(outputFeedbackIndex >= 0 && EditorApplication.timeSinceStartup < outputFeedbackUntil ? 1 : 0);

            var entries = Target.Entries;
            AddInt(entries.Count);
            for (var i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                AddInt(e.Enabled ? 1 : 0);
                AddInt(e.Fixed ? 1 : 0);
                AddInt(e.DisableProtections ? 1 : 0);
                AddInt(e.AllowBelowProtectionFloor ? 1 : 0);
                AddInt(e.TargetTriangleCount);
                AddInt(e.CutBudgetVersion);
                AddInt((int)e.Algorithm);
                var opts = e.Options;
                AddInt(opts.AllowUnsafeGeometry ? 1 : 0);
                AddInt(opts.PreserveBorderEdges ? 1 : 0);
                AddInt(opts.PreserveSurfaceCurvature ? 1 : 0);
                AddInt(opts.UseBarycentricCoordinateInterpolation ? 1 : 0);
                AddInt(opts.EnableSmartLink ? 1 : 0);
                AddInt(opts.MinNormalDot.GetHashCode());
                AddInt(opts.VertexLinkDistance.GetHashCode());
                AddInt(opts.VertexLinkMinNormalDot.GetHashCode());
                AddInt(opts.VertexLinkColorDistance.GetHashCode());
                AddInt(opts.VertexLinkUvDistance.GetHashCode());
                AddInt(opts.SkinningProtection.GetHashCode());
                AddInt(opts.FaQem.GetHashCode());
                AddInt(opts.CutOverlapVertexRanges.GetHashCode());
                AddUlong(e.PreserveJointTransitionsBones);
                AddUlong(e.PreserveBorderEdgesBones);
                AddString(e.RendererObjectReference.referencePath);

                var masks = e.ProtectedAreas;
                AddInt(masks != null ? masks.Count : 0);
                if (masks != null)
                {
                    for (var m = 0; m < masks.Count; m++)
                    {
                        var mask = masks[m];
                        if (mask == null) { AddInt(-1); continue; }
                        AddInt(mask.Enabled ? 1 : 0);
                        AddInt((int)mask.Kind);
                        AddInt(mask.MaterialSlot);
                        AddInt((int)mask.BlendShapeMode);
                        AddString(mask.BlendShapeFilter);
                        AddInt(mask.BlendShapeDeltaThreshold.GetHashCode());
                        AddInt(mask.BlendShapeExpandRadius.GetHashCode());
                        var blendShapeNames = mask.BlendShapeNames;
                        AddInt(blendShapeNames != null ? blendShapeNames.Count : 0);
                        if (blendShapeNames != null)
                        {
                            for (var n = 0; n < blendShapeNames.Count; n++) AddString(blendShapeNames[n]);
                        }
                        var materialSlotIndices = mask.MaterialSlotIndices;
                        AddInt(materialSlotIndices != null ? materialSlotIndices.Count : 0);
                        if (materialSlotIndices != null)
                        {
                            for (var s = 0; s < materialSlotIndices.Count; s++) AddInt(materialSlotIndices[s]);
                        }
                        if (mask.Texture != null)
                        {
                            AddInt(mask.Texture.GetInstanceID());
                            AddInt(mask.Texture.imageContentsHash.GetHashCode());
                            AddInt((int)mask.Texture.updateCount);
                            AddInt(mask.Texture.width);
                            AddInt(mask.Texture.height);
                            AddInt((int)mask.Texture.wrapModeU);
                            AddInt((int)mask.Texture.wrapModeV);
                        }
                        else AddInt(0);
                        AddInt(mask.SourceMesh != null ? mask.SourceMesh.GetInstanceID() : 0);
                    }
                }

                var r = e.GetTargetRenderer(Target);
                if (r != null)
                {
                    AddInt(r.GetInstanceID());
                    AddInt(r.enabled ? 1 : 0);
                    AddInt(r.gameObject.activeInHierarchy ? 1 : 0);
                    AddInt(r.gameObject.CompareTag("EditorOnly") ? 1 : 0);
                    var mesh = RendererUtility.GetMesh(r);
                    var meshRev = SourceMeshRevision.Capture(mesh);
                    AddInt(meshRev.InstanceId);
                    AddInt(meshRev.DirtyCount);
                    AddInt(meshRev.VertexCount);
                    AddInt(meshRev.TriangleCount);
                    AddInt(meshRev.SubMeshCount);
                    AddInt(meshRev.BlendShapeCount);
                    AddInt(meshRev.BoundsHash);
                    AddInt(PreviewActivity.IsPending(r) ? 1 : 0);
                    if (MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(r, out var prev))
                    {
                        AddInt(prev.proxy);
                        AddInt(prev.simplified);
                    }
                    else AddInt(-1);
                }
                else AddInt(0);
            }

            // Include all transforms and renderers under the avatar root (including unlisted renderers)
            // using lists cached across hierarchy changes so idle poll ticks allocate nothing.
            var avatarRoot = RuntimeUtil.FindAvatarInParents(Target.transform)?.gameObject
                ?? (Target.transform.parent != null ? Target.transform.parent.gameObject : Target.gameObject);
            EnsureCachedAvatarHierarchy(avatarRoot);
            AddInt(avatarRoot.activeInHierarchy ? 1 : 0);
            var rootScale = avatarRoot.transform.lossyScale;
            AddInt(Mathf.RoundToInt(rootScale.x * 10000f));
            AddInt(Mathf.RoundToInt(rootScale.y * 10000f));
            AddInt(Mathf.RoundToInt(rootScale.z * 10000f));
            var quickAnimator = avatarRoot.GetComponent<Animator>();
            AddInt(quickAnimator != null && quickAnimator.isHuman ? 1 : 0);
            AddInt(quickAnimator != null && quickAnimator.avatar != null ? quickAnimator.avatar.GetInstanceID() : 0);
            AddString(FingerDeviationProtection.ComputeAvatarDependencySignature(avatarRoot));

            var anyHairConfigured = false;
            var anyFaceBlendShapeConfigured = false;
            HashSet<Renderer>? quickHairTargets = null;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.DisableProtections || entry.Options.AllowUnsafeGeometry ||
                    entry.Algorithm != MeshiaCascadingSimplificationAlgorithm.FaQem)
                    continue;
                var entryRenderer = entry.GetTargetRenderer(Target);
                if (entry.Options.FaQem.Effective.PreserveHairStrands)
                {
                    anyHairConfigured = true;
                    if (entryRenderer != null)
                    {
                        quickHairTargets ??= new HashSet<Renderer>();
                        quickHairTargets.Add(entryRenderer);
                    }
                }
                if (entry.Options.FaQem.Effective.PreserveFacialBlendShapes)
                {
                    anyFaceBlendShapeConfigured = true;
                    if (entryRenderer != null)
                    {
                        AddString(FaceBlendShapeProtection.ComputeRendererDependencySignature(avatarRoot, entryRenderer));
                    }
                }
                if (FingerDeviationProtection.MayApply(entry.Options) && entryRenderer != null)
                {
                    AddString(FingerDeviationProtection.ComputeRendererDependencySignature(entryRenderer));
                }
            }
            if (anyFaceBlendShapeConfigured)
            {
                AddString(FaceBlendShapeProtection.ComputeAvatarDependencySignature(avatarRoot));
            }
            if (Target.PoseAwareJointSimplification || anyHairConfigured)
            {
                AddString(HumanoidPoseSampler.ComputePoseDependencySignature(
                    avatarRoot, Target.PoseAwareJointSimplification, includeSwinging: true));
            }
            if (anyHairConfigured)
            {
                AddString(HairStrandProtection.ComputeOccluderDependencySignature(
                    avatarRoot, sibling => IsSiblingCutSupported(avatarRoot, sibling), quickHairTargets));
            }

            AddInt(cachedAvatarTransforms.Count);
            for (var i = 0; i < cachedAvatarTransforms.Count; i++)
            {
                var t = cachedAvatarTransforms[i];
                if (t == null) { AddInt(-1); continue; }
                var go = t.gameObject;
                AddInt(t.GetInstanceID());
                AddInt(t.childCount);
                AddInt(go.activeSelf ? 1 : 0);
                AddInt(go.CompareTag("EditorOnly") ? 1 : 0);
            }
            AddInt(cachedAvatarRenderers.Count);
            for (var i = 0; i < cachedAvatarRenderers.Count; i++)
            {
                var r = cachedAvatarRenderers[i];
                if (r == null) { AddInt(-1); continue; }
                var kind = r is SkinnedMeshRenderer ? 2 : r is MeshRenderer ? 1 : 0;
                AddInt(r.GetInstanceID());
                AddInt(kind);
                AddInt(r.enabled ? 1 : 0);
                AddInt(r.gameObject.activeInHierarchy ? 1 : 0);
                AddInt(r.gameObject.CompareTag("EditorOnly") ? 1 : 0);
                var mesh = kind != 0 ? RendererUtility.GetMesh(r) : null;
                var meshRev = SourceMeshRevision.Capture(mesh);
                AddInt(meshRev.InstanceId);
                AddInt(meshRev.DirtyCount);
                AddInt(meshRev.VertexCount);
                AddInt(meshRev.TriangleCount);
                AddInt(meshRev.SubMeshCount);
                AddInt(meshRev.BlendShapeCount);
                AddInt(meshRev.BoundsHash);
            }
            return (h1, h2);
        }

        private void EnsureCachedAvatarHierarchy(GameObject avatarRoot)
        {
            var rootId = avatarRoot.GetInstanceID();
            var stale = cachedAvatarHierarchyVersion != inspectorStateVersion ||
                cachedAvatarRootInstanceId != rootId ||
                cachedAvatarTransforms.Count != cachedAvatarChildCounts.Count;
            if (!stale)
            {
                for (var i = 0; i < cachedAvatarTransforms.Count; i++)
                {
                    var t = cachedAvatarTransforms[i];
                    if (t == null || t.childCount != cachedAvatarChildCounts[i])
                    {
                        stale = true;
                        break;
                    }
                }
            }
            if (stale)
            {
                cachedAvatarTransforms.Clear();
                avatarRoot.GetComponentsInChildren(true, cachedAvatarTransforms);
                cachedAvatarChildCounts.Clear();
                for (var i = 0; i < cachedAvatarTransforms.Count; i++)
                {
                    cachedAvatarChildCounts.Add(cachedAvatarTransforms[i].childCount);
                }
                cachedAvatarHierarchyVersion = inspectorStateVersion;
                cachedAvatarRootInstanceId = rootId;
            }
            // Always rescan renderers into the reused list so AddComponent<Renderer>()
            // on an existing child (which does not change any transform childCount) is
            // detected on the very next poll tick without allocating a new list.
            cachedAvatarRenderers.Clear();
            avatarRoot.GetComponentsInChildren(true, cachedAvatarRenderers);
        }

        private void RefreshPreviewShortfalls(VisualElement root)
            => RefreshPreviewShortfallsCore(root, null);

        private void RefreshPreviewShortfallsCore(VisualElement root, AllocationSnapshot? sharedAllocations)
        {
            if (target == null || !AreCalculationDetailsVisible(root)) return;
            var panel = root.Q<VisualElement>("PreviewShortfalls");
            // A complete, current build supersedes per-mesh preview estimates, even
            // when the final avatar is over budget. The analyzed count reports that.
            if (TryGetBuildAnalysisResult(Target, out var analysis) &&
                string.IsNullOrEmpty(analysis.Error) &&
                IsAnalysisCurrent(analysis, sharedAllocations ?? CaptureAllocations()))
            {
                panel.style.display = DisplayStyle.None;
                return;
            }

            var shortfalls = 0;
            foreach (var entry in Target.Entries)
            {
                if (!entry.Enabled || !entry.IsValid(Target) || entry.GetTargetRenderer(Target) is not { } renderer ||
                    !MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(renderer, out var count) ||
                    count.simplified <= entry.TargetTriangleCount + 1) continue;
                shortfalls++;
            }

            panel.style.display = shortfalls > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (shortfalls == 0) return;
            root.Q<HelpBox>("PreviewShortfallSummary").text = Format(
                "{0} meshes exceeded their allocations in the last preview. This does not confirm the final avatar is over budget. Analyze Build to check the current total.", shortfalls);
        }

        private static bool AreCalculationDetailsVisible(VisualElement root) =>
            root.Q<Foldout>("EstimatesAndBuildDetails").value && root.Q<Foldout>("CalculationDetails").value;

        private void RefreshInvalidEntriesRow(VisualElement root)
        {
            var row = root.Q<VisualElement>("InvalidEntriesRow");
            if (row == null || this == null || target == null) return;
            var invalidCount = 0;
            var entries = Target.Entries;
            for (var i = 0; i < entries.Count; i++)
            {
                if (!entries[i].IsValid(Target)) invalidCount++;
            }
            row.style.display = invalidCount > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (invalidCount == 0) return;
            var summary = root.Q<Label>("InvalidEntriesSummary");
            if (summary != null)
            {
                summary.text = invalidCount == 1
                    ? Tr("1 invalid or EditorOnly entry in list.")
                    : Format("{0} invalid or EditorOnly entries in list.", invalidCount);
            }
        }

        private bool HasCompletePreviewCounts()
        {
            var any = false;
            foreach (var entry in Target.Entries)
            {
                if (!entry.Enabled || !entry.IsValid(Target)) continue;
                any = true;
                if (entry.GetTargetRenderer(Target) is not { } renderer ||
                    PreviewActivity.IsPending(renderer) ||
                    !MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(renderer, out _)) return false;
            }
            return any;
        }

        private void RefreshBudgetGuidance(VisualElement root)
            => RefreshBudgetGuidanceCore(root, null);

        private void RefreshBudgetGuidanceCore(VisualElement root, AllocationSnapshot? sharedAllocations)
        {
            if (target == null) return;
            // Share this snapshot only within this refresh. A later refresh must
            // see Undo, protection changes, and newly measured allocations.
            var currentAllocations = sharedAllocations ?? CaptureAllocations();
            RefreshPresetFeedback(root, currentAllocations);
            var budget = Target.TargetTriangleCount;
            var runSummary = root.Q<Label>("AnalysisRunSummary");
            runSummary.text = lastAnalysisRunRevision == CurrentAnalysisRevision ? lastAnalysisRunMessage : string.Empty;
            runSummary.style.display = string.IsNullOrEmpty(runSummary.text) ? DisplayStyle.None : DisplayStyle.Flex;
            string? allocationSummary = null;
            var result = root.Q<Label>("BuildResultSummary");
            var summary = root.Q<Label>("BudgetSummary");
            summary.tooltip = Format("Auto Adjust accepts results up to {0:N0} triangles below this limit to avoid repeated builds for tiny differences.", Math.Max(1, budget / 1000));
            var warning = false;
            var failed = false;
            var outOfDate = false;
            root.Q<Label>("AllocationSummary").tooltip = Tr("Uses measured changes from individual meshes and the last complete build. Later build steps may respond differently. Analyze Build verifies the final result.");
            var hasAnalysis = TryGetBuildAnalysisResult(Target, out var analysis);
            if (hasAnalysis)
            {
                failed = !string.IsNullOrEmpty(analysis.Error);
                outOfDate = !IsAnalysisCurrent(analysis, currentAllocations);
                // Upgrade a still-current session result without requiring a build.
                // A stale legacy result has no trustworthy allocation baseline.
                if (!failed && !outOfDate && analysis.Allocations == null)
                {
                    analysis = new BuildAnalysisResult(analysis.TriangleCount,
                        analysis.EstimatedBeforeDownstreamTriangleCount, analysis.Revision, analysis.Error, currentAllocations);
                    StoreBuildAnalysisResult(Target, analysis);
                }
                if (!failed) allocationSummary = GetAllocationProjectionText(root, analysis, currentAllocations);
                if (failed)
                {
                    result.text = Tr("Build result: unavailable");
                    summary.text = Tr("Analysis failed or was incomplete. See calculation details and try again.");
                }
                else if (outOfDate)
                {
                    result.text = Format("Last build: {0:N0} - Out of date", analysis.TriangleCount);
                    summary.text = lastAnalysisReduction > 0
                        ? Format("Auto Adjust lowered allocations by {0:N0} triangles. Analyze again to verify.", lastAnalysisReduction)
                        : lastAnalysisReduction < 0
                            ? Format("Auto Adjust raised allocations by {0:N0} triangles. Analyze again to verify.", -(long)lastAnalysisReduction)
                            : Tr("Settings changed. Analyze again to update the result.");
                }
                else
                {
                    result.text = Format("Build result: {0:N0}", analysis.TriangleCount);
                    warning = analysis.TriangleCount > budget;
                    summary.text = warning
                        ? Format("{0:N0} triangles over budget", analysis.TriangleCount - budget)
                        : Format("Within budget · {0:N0} below limit", budget - analysis.TriangleCount);
                }
            }
            else
            {
                // Never present a partial preview sum as an avatar total before a
                // complete NDMF build analysis has measured all meshes and build tools.
                result.text = Tr("Build result: not analyzed");
                summary.text = Tr("Analyze to check the final triangle count.");
            }
            root.Q<Label>("AllocationSummary").text = allocationSummary ?? Tr("Estimated output: analyze to update");
            result.style.display = hasAnalysis && !failed && !outOfDate
                ? DisplayStyle.None : DisplayStyle.Flex;
            RefreshBackgroundCalculationIndicator(root);
            summary.EnableInClassList("budget-warning", warning);
            summary.EnableInClassList("budget-error", failed);
            result.EnableInClassList("budget-out-of-date", outOfDate);
            result.style.opacity = outOfDate ? .65f : 1f;
            summary.style.color = failed
                ? new StyleColor(EditorGUIUtility.isProSkin ? new Color(1f, .45f, .4f) : new Color(.7f, .12f, .08f))
                : warning
                    ? new StyleColor(EditorGUIUtility.isProSkin ? new Color(1f, .75f, .3f) : new Color(.55f, .32f, .02f))
                    : new StyleColor(StyleKeyword.Null);
            SetAnalyzeButtonHighlight(root.Q<Button>("AnalyzeNdmfBuildButton"), !s_analysisInProgress && (!hasAnalysis || outOfDate || failed));

            RefreshAllocationRows(root, currentAllocations);
            RefreshInvalidEntriesRow(root);
            if (AreCalculationDetailsVisible(root))
            {
                var reserve = Target.BuildTriangleReserve;
                root.Q<VisualElement>("BuildReserveRow").style.display = reserve != 0 ? DisplayStyle.Flex : DisplayStyle.None;
                root.Q<Button>("ClearBuildReserveButton").style.display = reserve != 0 ? DisplayStyle.Flex : DisplayStyle.None;
                root.Q<Label>("BuildReserveSummary").text = reserve < 0
                    ? Format("Build allocation boost: {0:N0} triangles", -(long)reserve)
                    : Format("Allocation allowance: {0:N0} triangles", reserve);
                var hasPreview = HasCompletePreviewCounts();
                var details = new List<string> { Format("Allocated: {0:N0} / {1:N0}", GetTotalSimplifiedTriangleCount(false), budget),
                    Format("Original triangles: {0:N0}", GetTotalOriginalTriangleCount()),
                    hasPreview
                        ? Format("Meshia output (last preview): {0:N0}", GetTotalSimplifiedTriangleCount(true))
                        : Tr("Preview counts are not available for every mesh.") };
                var estimatedFinal = hasPreview ? GetTotalEstimatedFinalTriangleCount(true) : 0;
                if (hasAnalysis && !failed && DownstreamTriangleEstimator.IsAaoAvailable && hasPreview)
                    details.Add(Format("AAO estimate: {0:N0}", estimatedFinal));
                if (hasPreview && TryGetAnalyzedCalibration(Target, currentAllocations, out var calibration, out var calibrationStale))
                {
                    var calibratedFinal = DownstreamTriangleEstimator.ApplyAnalyzedDelta(estimatedFinal,
                        calibration.EstimatedBeforeDownstreamTriangleCount, calibration.TriangleCount);
                    details.Add(Format("Calibrated estimate: {0:N0}", calibratedFinal) +
                        (calibrationStale ? Tr(" - Out of date") : string.Empty));
                }
                if (failed) details.Add(Format("NDMF analysis failed: {0}", Tr(analysis.Error!)));
                root.Q<Label>("TriangleCountLabel").text = string.Join("\n", details);
            }

            if (!root.Q<Foldout>("BudgetBreakdown").value) return;
            var budgetRoleContext = AvatarProtectionPreset.CreateContext(Target);
            var hasLooserPeerDeviation = Target.Entries.Any(e =>
                e.Enabled && e.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem &&
                !e.DisableProtections && e.Options.FaQem.MaxSurfaceDeviation >= 0.001f);
            var rows = new List<(int index, Renderer renderer, int group, int count, string text)>();
            for (var index = 0; index < Target.Entries.Count; index++)
            {
                var entry = Target.Entries[index];
                if (!entry.IsValid(Target) || entry.GetTargetRenderer(Target) is not { } renderer ||
                    RendererUtility.GetMesh(renderer) is not { } mesh) continue;
                var hasPreview = MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(renderer, out var preview);
                var original = mesh.GetTriangleCount();
                var count = entry.Enabled && hasPreview ? preview.simplified : original;
                var hasMeasuredCount = entry.Enabled && hasPreview;
                var group = !entry.Enabled ? 1 : hasPreview ? 0 : 2;
                var text = !entry.Enabled
                    ? Format("{0}: not being simplified; {1:N0} source triangles.", renderer.name, original)
                    : hasPreview
                        ? Format("{0}: last preview {1:N0}; original {2:N0}.", renderer.name, count, original)
                        : Format("{0}: {1:N0} source triangles; output not measured yet.", renderer.name, original);
                if (entry.Enabled && string.IsNullOrEmpty(analysis.Error) && analysis.Allocations is { } baseline &&
                    index < baseline.Outputs.Length && index < baseline.Counts.Length && baseline.Outputs[index] >= 0 &&
                    (index >= baseline.EntrySettings.Length || index >= currentAllocations.EntrySettings.Length ||
                     HasSameRendererReference(baseline.EntrySettings[index], currentAllocations.EntrySettings[index])))
                {
                    count = baseline.Outputs[index];
                    hasMeasuredCount = true;
                    var fresh = false;
                    if (baseline.Settings == currentAllocations.Settings)
                    {
                        if (HasMeasuredInputs(currentAllocations.Settings) &&
                            HasCurrentBuildMesh(index, out var response) &&
                            response.TryGetOutput(entry.TargetTriangleCount, out var cached)) { count = cached; fresh = true; }
                        else fresh = IsAnalysisCurrent(analysis, currentAllocations) && baseline.Counts[index] == entry.TargetTriangleCount;
                    }
                    group = 0;
                    text = fresh
                        ? Format("{0}: output {1:N0}; original {2:N0}.", renderer.name, count, original)
                        : Format("{0}: last measured {1:N0}; original {2:N0}. Analyze to update.", renderer.name, count, original);
                }
                if (entry.Enabled)
                {
                    TryGetEffectiveSourceTriangleCount(index, currentAllocations, out _, out var effectiveSourceMesh, out var effectiveSubMeshCounts, verifyContentFingerprint: false);
                    var hint = DescribeBudgetFloorHints(entry, hasMeasuredCount ? count : -1, hasLooserPeerDeviation, renderer, Target.AvoidLayerClipping, effectiveSourceMesh, effectiveSubMeshCounts);
                    if (!string.IsNullOrEmpty(hint)) text += " " + hint;
                }
                if (entry.Fixed) text += Tr(" Fixed for Auto Adjust.");
                rows.Add((index, renderer, group, count, text));
            }

            var unmappedRows = new List<(UnmappedBuildRenderer item, Renderer? sceneRenderer, string text)>();
            if (hasAnalysis && string.IsNullOrEmpty(analysis.Error) && analysis.Allocations?.UnmappedRenderers is { Length: > 0 } unmapped)
            {
                var avatarRoot = RuntimeUtil.FindAvatarInParents(Target.transform)?.gameObject
                    ?? (Target.transform.parent != null ? Target.transform.parent.gameObject : Target.gameObject);
                var currentRenderers = new HashSet<Renderer>(
                    Target.Entries.Select(e => e.GetTargetRenderer(Target)).Where(r => r != null)!);
                foreach (var item in unmapped)
                {
                    if (item == null || item.TriangleCount <= 0) continue;
                    Renderer? sceneRenderer = null;
                    if (!item.GeneratedInBuild && !string.IsNullOrEmpty(item.AvatarRelativePath))
                    {
                        var found = avatarRoot.transform.Find(item.AvatarRelativePath);
                        if (found != null && found.TryGetComponent<Renderer>(out var r) &&
                            MeshiaCascadingAvatarMeshSimplifierRendererEntry.IsValidTarget(r))
                        {
                            if (currentRenderers.Contains(r)) continue;
                            sceneRenderer = r;
                        }
                    }
                    var rowText = sceneRenderer != null
                        ? Format("{0}: {1:N0} triangles in last build (not in Meshia).", item.Name, item.TriangleCount)
                        : Format("{0}: {1:N0} triangles in last build (generated during build).", item.Name, item.TriangleCount);
                    unmappedRows.Add((item, sceneRenderer, rowText));
                }
            }

            var excludeFromInactiveHints = new HashSet<Renderer>(
                Target.Entries.Select(e => e.GetTargetRenderer(Target)).Where(r => r != null)!);
            foreach (var unmappedRow in unmappedRows)
            {
                if (unmappedRow.sceneRenderer != null) excludeFromInactiveHints.Add(unmappedRow.sceneRenderer);
            }
            var inactiveToggleableRows = DiscoverInactiveToggleableRenderers(Target, excludeFromInactiveHints);

            var ordered = rows.OrderBy(row => row.group).ThenByDescending(row => row.count).ThenBy(row => row.index).ToList();
            var container = root.Q<VisualElement>("BudgetMeshRows");
            // Preserve focus and scroll position on repaints when the data has not changed.
            var signature = CurrentLocale + "|" +
                string.Join("|", ordered.Select(row => row.index + ":" + row.renderer.GetInstanceID() + ":" + row.group + ":" + row.text)) +
                "||" + string.Join("|", unmappedRows.Select(u => u.item.AvatarRelativePath + ":" + (u.sceneRenderer != null ? u.sceneRenderer.GetInstanceID() : 0) + ":" + u.text)) +
                "||" + string.Join("|", inactiveToggleableRows.Select(h => h.Renderer.GetInstanceID() + ":" + h.TriangleCount));
            if (container.userData is string previous && previous == signature) return;
            container.userData = signature;
            container.Clear();
            if (ordered.Count == 0 && unmappedRows.Count == 0 && inactiveToggleableRows.Count == 0)
                container.Add(new Label(Tr("No eligible meshes in this component.")));
            var lastGroup = -1;
            foreach (var row in ordered)
            {
                if (row.group != lastGroup)
                {
                    lastGroup = row.group;
                    container.Add(new Label(Tr(row.group == 0 ? "Meshes being simplified" : row.group == 1 ? "Not being simplified" : "Other meshes"))
                        { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 8 } });
                }
                var item = new VisualElement { name = "BudgetMeshRow", userData = row.index };
                var entry = Target.Entries[row.index];
                var detectedRole = AvatarProtectionPreset.ClassifyBudgetRole(budgetRoleContext, row.renderer, entry);
                item.tooltip = Format(
                    "Auto Adjust priority: {0} ({1})",
                    Tr(AvatarProtectionPreset.GetBudgetPriorityTierKey(detectedRole)),
                    Tr(AvatarProtectionPreset.GetRoleDisplayKey(detectedRole)));
                item.Add(new Label(row.text) { style = { whiteSpace = WhiteSpace.Normal } });
                item.Add(new Button(() => OpenBudgetMeshSettings(root, entry)) { text = Tr("Open mesh settings") });
                container.Add(item);
            }
            if (unmappedRows.Count > 0)
            {
                container.Add(new Label(Tr("Unmapped meshes in last build"))
                    { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 8 } });
                foreach (var unmappedRow in unmappedRows)
                {
                    var item = new VisualElement { name = "UnmappedBudgetMeshRow" };
                    item.Add(new Label(unmappedRow.text) { style = { whiteSpace = WhiteSpace.Normal } });
                    if (unmappedRow.sceneRenderer is { } addTarget)
                    {
                        item.Add(new Button(() => AddUnmappedRendererToMeshia(root, addTarget)) { text = Tr("Add to Meshia") });
                    }
                    container.Add(item);
                }
            }
            if (inactiveToggleableRows.Count > 0)
            {
                container.Add(new Label(Tr("Inactive toggleable meshes (not in Meshia)"))
                    { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 8 } });
                foreach (var hint in inactiveToggleableRows)
                {
                    var item = new VisualElement { name = "InactiveToggleableMeshRow" };
                    var rowText = Format(
                        "{0}: {1:N0} source triangles (inactive toggleable; Analyze Build verifies final inclusion).",
                        hint.Renderer.name,
                        hint.TriangleCount);
                    item.Add(new Label(rowText) { style = { whiteSpace = WhiteSpace.Normal } });
                    var addTarget = hint.Renderer;
                    item.Add(new Button(() => AddUnmappedRendererToMeshia(root, addTarget)) { text = Tr("Add to Meshia") });
                    container.Add(item);
                }
            }
        }

        internal static List<(Renderer Renderer, int TriangleCount)> DiscoverInactiveToggleableRenderers(
            MeshiaCascadingAvatarMeshSimplifier component,
            ISet<Renderer>? exclude = null)
        {
            var discovered = new List<(Renderer Renderer, int TriangleCount)>();
            if (component == null) return discovered;
            var scopeOrigin = component.transform.parent;
            if (scopeOrigin == null) return discovered;
            var avatarRoot = RuntimeUtil.FindAvatarInParents(component.transform)?.gameObject ?? scopeOrigin.gameObject;

            var otherScopeOrigins = new HashSet<Transform>();
            foreach (var childSimplifier in scopeOrigin.gameObject.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(true))
            {
                if (childSimplifier != component && childSimplifier.enabled && childSimplifier.transform.parent != null && childSimplifier.transform.parent != scopeOrigin)
                    otherScopeOrigins.Add(childSimplifier.transform.parent);
            }

            // Collect roots explicitly referenced by active or inactive Modular Avatar ObjectToggle components.
            var toggleableRoots = new HashSet<Transform>();
            foreach (var toggle in avatarRoot.GetComponentsInChildren<ModularAvatarObjectToggle>(true))
            {
                if (toggle == null || RendererUtility.IsEditorOnlyInHierarchy(toggle.gameObject)) continue;
                if (toggle.Objects == null) continue;
                foreach (var entry in toggle.Objects)
                {
                    var targetGo = entry.Object?.Get(toggle);
                    if (targetGo != null) toggleableRoots.Add(targetGo.transform);
                }
            }

            foreach (var renderer in scopeOrigin.gameObject.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null || renderer is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                if (renderer.gameObject.activeInHierarchy) continue;
                if (exclude != null && exclude.Contains(renderer)) continue;
                if (!MeshiaCascadingAvatarMeshSimplifierRendererEntry.IsValidTarget(renderer)) continue;
                if (RendererUtility.IsEditorOnlyInHierarchy(renderer.gameObject)) continue;

                if (otherScopeOrigins.Count > 0)
                {
                    var ownedByOther = false;
                    for (var cur = renderer.transform; cur != null && cur != scopeOrigin; cur = cur.parent)
                    {
                        if (otherScopeOrigins.Contains(cur)) { ownedByOther = true; break; }
                    }
                    if (ownedByOther) continue;
                }

                if (HasDeleteDuringUploadInHierarchy(renderer.transform, avatarRoot.transform)) continue;

                // Walk upward to verify that toggling an MA ObjectToggle target or VRCFury toggle component
                // can actually activate this renderer: every inactive ancestor between the renderer and
                // avatarRoot must be controlled by a toggle (an independently disabled intermediate child
                // below a toggled parent stays inactive even when the parent is turned on).
                var isToggleable = false;
                var encounteredIndependentInactive = false;
                for (var cur = renderer.transform; cur != null && cur != avatarRoot.transform; cur = cur.parent)
                {
                    if (!encounteredIndependentInactive &&
                        (toggleableRoots.Contains(cur) || HasVrcFuryToggleComponent(cur.gameObject)))
                    {
                        // Confirm all remaining ancestors above cur up to avatarRoot are active, or also toggled.
                        var ancestorsReachable = true;
                        for (var above = cur.parent; above != null && above != avatarRoot.transform; above = above.parent)
                        {
                            if (!above.gameObject.activeSelf &&
                                !toggleableRoots.Contains(above) &&
                                !HasVrcFuryToggleComponent(above.gameObject))
                            {
                                ancestorsReachable = false;
                                break;
                            }
                        }
                        if (ancestorsReachable)
                        {
                            isToggleable = true;
                            break;
                        }
                    }

                    if (!cur.gameObject.activeSelf)
                    {
                        // This node itself is inactive and was not a toggle root; enabling a higher
                        // ancestor alone cannot activate the renderer.
                        encounteredIndependentInactive = true;
                        break;
                    }
                }
                if (!isToggleable) continue;

                var mesh = RendererUtility.GetMesh(renderer);
                var triCount = mesh != null ? mesh.GetTriangleCount() : 0;
                if (triCount > 0) discovered.Add((renderer, triCount));
            }

            discovered.Sort((a, b) =>
            {
                var cmp = b.TriangleCount.CompareTo(a.TriangleCount);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.Renderer.name, b.Renderer.name);
            });
            return discovered;
        }

        private static bool HasDeleteDuringUploadInHierarchy(Transform leaf, Transform stopAt)
        {
            for (var cur = leaf; cur != null; cur = cur.parent)
            {
                var components = cur.GetComponents<Component>();
                for (var i = 0; i < components.Length; i++)
                {
                    var comp = components[i];
                    if (comp == null) continue;
                    var typeName = comp.GetType().Name;
                    if (typeName.IndexOf("DeleteDuringUpload", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        typeName.IndexOf("RemoveFromUpload", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
                if (cur == stopAt) break;
            }
            return false;
        }

        private static bool HasVrcFuryToggleComponent(GameObject go)
        {
            var components = go.GetComponents<Component>();
            for (var i = 0; i < components.Length; i++)
            {
                var comp = components[i];
                if (comp == null) continue;
                var type = comp.GetType();
                var fullName = type.FullName;
                if (string.IsNullOrEmpty(fullName)) continue;
                if (!(fullName!.StartsWith("VF.", StringComparison.Ordinal) ||
                      fullName.StartsWith("VRCFury", StringComparison.Ordinal)))
                {
                    continue;
                }

                // Positively identify VRCFury toggle features rather than matching arbitrary VF components
                // (e.g. SPS, GestureManager, UnlimitedParameters, or DeleteDuringUpload).
                if (type.Name.IndexOf("Toggle", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

                if (string.Equals(type.Name, "VRCFury", StringComparison.Ordinal))
                {
                    try
                    {
                        using var so = new SerializedObject(comp);
                        var content = so.FindProperty("content");
                        var managedType = content?.managedReferenceFullTypename;
                        if (!string.IsNullOrEmpty(managedType) &&
                            managedType!.IndexOf("Toggle", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return true;
                        }
                    }
                    catch
                    {
                        // Ignore unexpected VRCFury serialization shapes cleanly.
                    }
                }
            }
            return false;
        }

        private void RefreshPresetFeedback(VisualElement root, AllocationSnapshot currentAllocations)
        {
            if (cachedPresetDetectSettings != currentAllocations.Settings)
            {
                cachedPresetDetectSettings = currentAllocations.Settings;
                cachedActivePreset = AvatarProtectionPreset.DetectActiveLevel(Target, lastAppliedPreset);
            }
            var active = cachedActivePreset;
            var accent = EditorGUIUtility.isProSkin ? new Color(0.28f, 0.58f, 0.88f, 1f) : new Color(0.14f, 0.42f, 0.78f, 1f);
            var tint = EditorGUIUtility.isProSkin ? new Color(0.22f, 0.44f, 0.68f, 0.35f) : new Color(0.18f, 0.46f, 0.82f, 0.16f);

            void StyleButton(string name, AvatarProtectionLevel level)
            {
                var button = root.Q<Button>(name);
                if (button == null) return;
                var isMatch = active.HasValue && active.Value == level;
                button.EnableInClassList("active-preset", isMatch);
                button.style.borderLeftColor = button.style.borderRightColor =
                    button.style.borderTopColor = button.style.borderBottomColor =
                        isMatch ? new StyleColor(accent) : new StyleColor(StyleKeyword.Null);
                button.style.backgroundColor = isMatch ? new StyleColor(tint) : new StyleColor(StyleKeyword.Null);
            }

            StyleButton("ConservativeDefaultsButton", AvatarProtectionLevel.Conservative);
            StyleButton("AggressiveDefaultsButton", AvatarProtectionLevel.Aggressive);
            StyleButton("ExtremeDefaultsButton", AvatarProtectionLevel.Extreme);

            var summaryLabel = root.Q<Label>("PresetSummaryLabel");
            if (summaryLabel == null) return;
            var showSummary = lastAppliedPreset.HasValue && lastPresetSummary.HasValue &&
                lastPresetSettingsSignature == currentAllocations.Settings;
            summaryLabel.style.display = showSummary ? DisplayStyle.Flex : DisplayStyle.None;
            if (!showSummary)
            {
                summaryLabel.text = string.Empty;
                return;
            }
            summaryLabel.text = FormatPresetSummary(lastAppliedPreset!.Value, lastPresetSummary!.Value);
        }

        private static void SetAnalyzeButtonHighlight(Button? button, bool highlight)
        {
            if (button == null) return;
            button.EnableInClassList("analyze-recommended", highlight);
            var accent = EditorGUIUtility.isProSkin ? new Color(0.90f, 0.65f, 0.22f, 1f) : new Color(0.75f, 0.48f, 0.08f, 1f);
            var tint = EditorGUIUtility.isProSkin ? new Color(0.85f, 0.58f, 0.16f, 0.22f) : new Color(0.92f, 0.68f, 0.20f, 0.20f);
            button.style.borderLeftColor = button.style.borderRightColor =
                button.style.borderTopColor = button.style.borderBottomColor =
                    highlight ? new StyleColor(accent) : new StyleColor(StyleKeyword.Null);
            button.style.borderLeftWidth = highlight ? new StyleFloat(3f) : new StyleFloat(StyleKeyword.Null);
            button.style.backgroundColor = highlight ? new StyleColor(tint) : new StyleColor(StyleKeyword.Null);
            button.style.unityFontStyleAndWeight = highlight ? new StyleEnum<FontStyle>(FontStyle.Bold) : new StyleEnum<FontStyle>(StyleKeyword.Null);
        }

        internal static string FormatPresetSummary(AvatarProtectionLevel level, AvatarPresetRoleSummary summary)
        {
            var levelLabel = level switch
            {
                AvatarProtectionLevel.Extreme => Tr("Extreme"),
                AvatarProtectionLevel.Aggressive => Tr("Aggressive"),
                _ => Tr("Conservative"),
            };
            if (level == AvatarProtectionLevel.Conservative)
                return Format("Applied {0} to all {1} meshes.", levelLabel, summary.ProtectedCount + summary.StandardCount);

            var protectedParts = new List<string>();
            if (summary.FaceCount > 0) protectedParts.Add(Format("{0} face", summary.FaceCount));
            if (summary.BodyAndHandsCount > 0) protectedParts.Add(Format("{0} body/hands", summary.BodyAndHandsCount));
            if (summary.HairCount > 0) protectedParts.Add(Format("{0} hair", summary.HairCount));
            if (summary.PhysBoneCount > 0) protectedParts.Add(Format("{0} PhysBone", summary.PhysBoneCount));
            if (summary.LimbClothingCount > 0) protectedParts.Add(Format("{0} joint clothing", summary.LimbClothingCount));
            if (summary.FallbackCount > 0) protectedParts.Add(Format("{0} other protected", summary.FallbackCount));

            if (protectedParts.Count > 0 && summary.StandardCount > 0)
                return Format("Applied {0} — protected: {1}; standard: {2} clothing/other.",
                    levelLabel, string.Join(", ", protectedParts), summary.StandardCount);
            if (protectedParts.Count > 0)
                return Format("Applied {0} — protected: {1}.", levelLabel, string.Join(", ", protectedParts));
            return Format("Applied {0} — standard: {1} clothing/other.", levelLabel, summary.StandardCount);
        }

        private static string? DescribeProtectedAreasLimiter(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            Renderer? renderer,
            Mesh? effectiveSourceMesh,
            int[]? effectiveSubMeshCounts,
            out int lockedMaterialTriangles)
        {
            lockedMaterialTriangles = 0;
            if (entry.ProtectedAreas == null || entry.ProtectedAreas.Count == 0) return null;
            var hasAnyEnabled = false;
            var hasOtherEnabledMask = false;
            var hasInvalidMaterialMask = false;
            HashSet<int>? maskedSlots = null;
            var mesh = effectiveSourceMesh != null
                ? effectiveSourceMesh
                : (renderer != null ? RendererUtility.GetMesh(renderer) : null);
            for (var i = 0; i < entry.ProtectedAreas.Count; i++)
            {
                var mask = entry.ProtectedAreas[i];
                if (mask == null || !mask.Enabled) continue;
                hasAnyEnabled = true;
                if (mask.Kind == DecimationMaskKind.MaterialSlots)
                {
                    if (mesh != null)
                    {
                        var resolved = DecimationMasks.ResolveMaterialSlotIndices(mesh, mask, out var missingSlots);
                        if (resolved.Length == 0 || (missingSlots != null && missingSlots.Count > 0))
                        {
                            hasInvalidMaterialMask = true;
                        }
                        if (resolved.Length > 0)
                        {
                            maskedSlots ??= new HashSet<int>();
                            for (var s = 0; s < resolved.Length; s++) maskedSlots.Add(resolved[s]);
                        }
                    }
                }
                else
                {
                    hasOtherEnabledMask = true;
                }
            }
            if (!hasAnyEnabled) return null;
            if (!hasInvalidMaterialMask && mesh != null && maskedSlots != null && maskedSlots.Count > 0)
            {
                var subCounts = effectiveSubMeshCounts ?? DecimationMasks.GetSubMeshTriangleCounts(mesh);
                foreach (var s in maskedSlots)
                {
                    if (s >= 0 && s < subCounts.Length) lockedMaterialTriangles += subCounts[s];
                }
                if (lockedMaterialTriangles > 0)
                {
                    return hasOtherEnabledMask
                        ? Format("Protected areas ({0}/{1} material slots, {2:N0} tris locked + other masks)",
                            maskedSlots.Count, mesh.subMeshCount, lockedMaterialTriangles)
                        : Format("Protected areas ({0}/{1} material slots, {2:N0} tris locked)",
                            maskedSlots.Count, mesh.subMeshCount, lockedMaterialTriangles);
                }
            }
            return Tr("Protected areas");
        }

        internal static string DescribeBudgetFloorHints(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            int measuredOutput,
            bool hasLooserPeerDeviation,
            Renderer? renderer = null,
            bool avoidLayerClipping = false,
            Mesh? effectiveSourceMesh = null,
            int[]? effectiveSubMeshCounts = null)
        {
            if (entry == null || !entry.Enabled) return string.Empty;
            var parts = new List<string>();
            var isFaQem = entry.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem;
            var dev = entry.Options.FaQem.Effective.MaxSurfaceDeviation;
            if (entry.AllowBelowProtectionFloor && !entry.DisableProtections && !entry.Options.AllowUnsafeGeometry && isFaQem)
            {
                parts.Add(Tr("Below protection floor (manual override): shape, seams, or deformation may degrade."));
            }
            if (measuredOutput >= 0 && measuredOutput > entry.TargetTriangleCount + 1)
            {
                var limiters = new List<string>();
                // Protected areas (MaterialSlots, painted, blendshape, bone masks) stay active
                // even when DisableProtections bypasses geometry/skinning guards.
                var protectedAreasLimiter = DescribeProtectedAreasLimiter(entry, renderer, effectiveSourceMesh, effectiveSubMeshCounts, out var lockedMaterialTriangles);
                if (!string.IsNullOrEmpty(protectedAreasLimiter))
                    limiters.Add(protectedAreasLimiter!);
                if (!entry.DisableProtections)
                {
                    if (isFaQem && (entry.Options.SkinningProtection.PreserveJointTransitions ||
                        entry.Options.SkinningProtection.Policy != SkinningProtectionPolicy.Off))
                        limiters.Add(Tr("Skinning / joint protection"));
                    if (isFaQem && avoidLayerClipping)
                        limiters.Add(Tr("Avoid clipping between layers"));
                    if (isFaQem && entry.Options.FaQem.Effective.PreserveFacialBlendShapes)
                        limiters.Add(Tr("Facial blendshape protection"));
                    if (isFaQem && dev > 0f && dev <= 0.0015f)
                    {
                        limiters.Add(AvatarProtectionPreset.TryGetWorldBoundsDiagonal(renderer, out var worldDiag)
                            ? Format("Max Surface Deviation ({0:0.####}, ~{1:0.##} mm)", dev, dev * worldDiag * 1000f)
                            : Format("Max Surface Deviation ({0:0.####})", dev));
                    }
                    if (entry.Options.PreserveBorderEdges)
                        limiters.Add(Tr("Preserve Border Edges"));
                }
                var excess = measuredOutput - entry.TargetTriangleCount;
                parts.Add(limiters.Count > 0
                    ? Format("Hit floor (+{0:N0} above target). Active limits: {1}.", excess, string.Join(", ", limiters))
                    : Format("Hit floor (+{0:N0} above target).", excess));
                if (lockedMaterialTriangles > 0 &&
                    (lockedMaterialTriangles >= entry.TargetTriangleCount || lockedMaterialTriangles * 2L >= measuredOutput))
                {
                    parts.Add(Tr("Review Protected areas to adjust locked material slots if you need more reduction."));
                }
            }
            else if (hasLooserPeerDeviation && isFaQem && !entry.DisableProtections &&
                dev > 0f && dev < 0.00075f)
            {
                parts.Add(Tr("Uses stricter default surface deviation (0.0005) than other meshes."));
            }
            return string.Join(" ", parts);
        }

        private void AddUnmappedRendererToMeshia(VisualElement root, Renderer sceneRenderer)
        {
            if (target == null || sceneRenderer == null || !MeshiaCascadingAvatarMeshSimplifierRendererEntry.IsValidTarget(sceneRenderer))
                return;
            if (Target.Entries.Any(e => e.GetTargetRenderer(Target) == sceneRenderer))
                return;
            var context = AvatarProtectionPreset.CreateContext(Target);
            var activePreset = AvatarProtectionPreset.DetectActiveLevel(Target, context, lastAppliedPreset);
            Undo.RecordObject(Target, Tr("Add mesh to Meshia"));
            var added = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(sceneRenderer);
            AvatarProtectionPreset.ApplyInitialFaceConfiguration(context, Target, added);
            AvatarProtectionPreset.ApplyToEntry(context, Target, added, activePreset ?? AvatarProtectionLevel.Aggressive);
            Target.Entries.Add(added);
            EditorUtility.SetDirty(Target);
            serializedObject.Update();
            ReconcileEntryStructureIfChanged();
            cachedPresetDetectSettings = string.Empty;
            InvalidateTriangleAnalysis();
            root.Q<ListView>("EntriesListView")?.Rebuild();
            RefreshBudgetGuidance(root);
            OpenBudgetMeshSettings(root, added);
        }

        private void OpenBudgetMeshSettings(VisualElement root, MeshiaCascadingAvatarMeshSimplifierRendererEntry entry)
        {
            var index = Target.Entries.IndexOf(entry);
            if (index < 0) return;
            if (entry.GetTargetRenderer(Target) is { } renderer) EditorGUIUtility.PingObject(renderer);
            var list = root.Q<ListView>("EntriesListView");
            expandedEntries.Add(index);
            pendingBudgetEntry = index;
            list.ScrollToItem(index);
            var item = list.Query<TemplateContainer>().ToList().FirstOrDefault(element => element.userData is int boundIndex && boundIndex == index);
            if (item != null)
            {
                pendingBudgetEntry = -1;
                item.Q<Toggle>("OptionsToggle").value = true;
                item.Q<IntegerField>("TargetTriangleCountField").Focus();
            }
            // The list may be inside the inspector's own scroll view.
            root.schedule.Execute(() =>
            {
                var scroll = list.parent;
                while (scroll != null && scroll is not ScrollView) scroll = scroll.parent;
                (scroll as ScrollView)?.ScrollTo(list);
            });
        }

        private static string CaptureEntrySettings(MeshiaCascadingAvatarMeshSimplifierRendererEntry entry)
            => CaptureEntrySettingsWithMask(entry, DecimationMasks.ContentSignature(entry.ProtectedAreas));

        private static string CaptureEntrySettingsWithMask(MeshiaCascadingAvatarMeshSimplifierRendererEntry entry, string maskSignature)
            => JsonUtility.ToJson(entry with { TargetTriangleCount = 0, CutBudgetVersion = 0, Fixed = false, ProtectedAreas = null!, ProtectionCycleBackup = default })
               + "|" + maskSignature;

        private string CaptureAvatarState()
        {
            var avatarRoot = RuntimeUtil.FindAvatarInParents(Target.transform)?.gameObject
                ?? (Target.transform.parent != null ? Target.transform.parent.gameObject : Target.gameObject);
            ulong hash1 = 14695981039346656037UL;
            ulong hash2 = 1099511628211UL;
            void AddInt(int value)
            {
                unchecked
                {
                    hash1 = (hash1 ^ (uint)value) * 1099511628211UL;
                    hash2 = (hash2 * 6364136223846793005UL) ^ (uint)(value + 0x9e3779b9);
                }
            }
            void AddString(string? text)
            {
                if (string.IsNullOrEmpty(text))
                {
                    AddInt(0);
                    return;
                }
                AddInt(text!.Length);
                for (var i = 0; i < text.Length; i++) AddInt(text[i]);
            }

            AddInt(Target.enabled ? 1 : 0);
            AddInt(Target.gameObject.activeInHierarchy ? 1 : 0);
            AddInt(avatarRoot.activeInHierarchy ? 1 : 0);
            var rootScale = avatarRoot.transform.lossyScale;
            AddInt(Mathf.RoundToInt(rootScale.x * 10000f));
            AddInt(Mathf.RoundToInt(rootScale.y * 10000f));
            AddInt(Mathf.RoundToInt(rootScale.z * 10000f));
            var animator = avatarRoot.GetComponent<Animator>();
            AddInt(animator != null && animator.isHuman ? 1 : 0);
            AddInt(animator != null && animator.avatar != null ? animator.avatar.GetInstanceID() : 0);
            AddString(FingerDeviationProtection.ComputeAvatarDependencySignature(avatarRoot));
            AddString(FaceBlendShapeProtection.ComputeAvatarDependencySignature(avatarRoot));
            AddString(HumanoidPoseSampler.ComputePoseDependencySignature(
                avatarRoot, Target.PoseAwareJointSimplification, includeSwinging: true));

            using (ListPool<Transform>.Get(out var transforms))
            {
                avatarRoot.GetComponentsInChildren(true, transforms);
                AddInt(transforms.Count);
                for (var i = 0; i < transforms.Count; i++)
                {
                    var t = transforms[i];
                    var go = t.gameObject;
                    AddString(go.name);
                    AddInt(t.childCount);
                    AddInt(go.activeSelf ? 1 : 0);
                    AddInt(go.CompareTag("EditorOnly") ? 1 : 0);
                }
            }

            using (ListPool<Renderer>.Get(out var renderers))
            {
                avatarRoot.GetComponentsInChildren(true, renderers);
                AddInt(renderers.Count);
                for (var i = 0; i < renderers.Count; i++)
                {
                    var r = renderers[i];
                    var kind = r is SkinnedMeshRenderer ? 2 : r is MeshRenderer ? 1 : 0;
                    AddInt(kind);
                    AddInt(r.enabled ? 1 : 0);
                    var mesh = kind != 0 ? RendererUtility.GetMesh(r) : null;
                    var meshRev = SourceMeshRevision.Capture(mesh);
                    AddInt(meshRev.InstanceId);
                    AddInt(meshRev.DirtyCount);
                    AddInt(meshRev.VertexCount);
                    AddInt(meshRev.TriangleCount);
                    AddInt(meshRev.SubMeshCount);
                    AddInt(meshRev.BlendShapeCount);
                    AddInt(meshRev.BoundsHash);
                    AddString(mesh != null ? mesh.name : null);
                    var sharedMaterials = r.sharedMaterials;
                    AddInt(sharedMaterials != null ? sharedMaterials.Length : -1);
                    if (sharedMaterials != null)
                    {
                        for (var m = 0; m < sharedMaterials.Length; m++)
                        {
                            var mat = sharedMaterials[m];
                            AddString(mat != null ? mat.name : null);
                        }
                    }
                    if (r is SkinnedMeshRenderer skin)
                    {
                        var bones = skin.bones;
                        AddInt(bones != null ? bones.Length : -1);
                        if (bones != null)
                        {
                            for (var b = 0; b < bones.Length; b++)
                            {
                                var bone = bones[b];
                                AddInt(bone != null ? bone.GetInstanceID() : 0);
                            }
                        }
                    }
                }
            }

            return $"{hash1:x16}{hash2:x16}";
        }

        private AllocationSnapshot CaptureAllocations()
        {
            CaptureAllocationsCallCount++;
            // Compare allocation edits separately from algorithm/protection/exclusion
            // edits. The latter cannot be estimated from a simple triangle delta.
            var entries = Target.Entries;
            var counts = new int[entries.Count];
            var entrySettings = new string[entries.Count];
            var avatarRoot = RuntimeUtil.FindAvatarInParents(Target.transform)?.gameObject
                ?? (Target.transform.parent != null ? Target.transform.parent.gameObject : Target.gameObject);
            var avatarState = CaptureAvatarState();
            var proximitySignature = Target.AvoidLayerClipping
                ? LayerProximityProtection.ComputeObstacleDependencySignature(avatarRoot, avatarState + "|ext:" + externalInputRevision)
                : null;
            var anyHairEntry = false;
            var anyFingerEntry = false;
            var anyFaceBlendShapeEntry = false;
            HashSet<Renderer>? targetHairRenderers = null;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.DisableProtections || entry.Options.AllowUnsafeGeometry ||
                    entry.Algorithm != MeshiaCascadingSimplificationAlgorithm.FaQem)
                    continue;
                if (entry.Options.FaQem.Effective.PreserveHairStrands)
                {
                    anyHairEntry = true;
                    var r = entry.GetTargetRenderer(Target);
                    if (r != null)
                    {
                        targetHairRenderers ??= new HashSet<Renderer>();
                        targetHairRenderers.Add(r);
                    }
                }
                if (entry.Options.FaQem.Effective.PreserveFacialBlendShapes) anyFaceBlendShapeEntry = true;
                if (FingerDeviationProtection.MayApply(entry.Options)) anyFingerEntry = true;
            }
            var hairOccluderSignature = anyHairEntry
                ? HairStrandProtection.ComputeOccluderDependencySignature(
                    avatarRoot, sibling => IsSiblingCutSupported(avatarRoot, sibling), targetHairRenderers)
                : null;
            var fullPoseSignature = Target.PoseAwareJointSimplification
                ? HumanoidPoseSampler.ComputePoseDependencySignature(avatarRoot, includeHumanoid: true, includeSwinging: true)
                : null;
            var swingOnlyPoseSignature = !Target.PoseAwareJointSimplification && anyHairEntry
                ? HumanoidPoseSampler.ComputePoseDependencySignature(avatarRoot, includeHumanoid: false, includeSwinging: true)
                : null;
            var avatarFingerSignature = anyFingerEntry
                ? FingerDeviationProtection.ComputeAvatarDependencySignature(avatarRoot)
                : null;
            var avatarFaceSignature = anyFaceBlendShapeEntry
                ? FaceBlendShapeProtection.ComputeAvatarDependencySignature(avatarRoot)
                : null;
            var maskSignatures = new System.Text.StringBuilder();
            var rendererFingerSignatures = anyFingerEntry ? new System.Text.StringBuilder() : null;
            var rendererFaceSignatures = anyFaceBlendShapeEntry ? new System.Text.StringBuilder() : null;
            for (var i = 0; i < entries.Count; i++)
            {
                if (i > 0) maskSignatures.Append(';');
                var maskSig = DecimationMasks.ContentSignature(entries[i].ProtectedAreas);
                maskSignatures.Append(maskSig);
                counts[i] = TryGetSimplifiedTriangleCount(entries[i], false, out var count) ? count : -1;
                var entryProtectedFaQem = !entries[i].DisableProtections &&
                    !entries[i].Options.AllowUnsafeGeometry &&
                    entries[i].Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem;
                var entryIsHair = entryProtectedFaQem && entries[i].Options.FaQem.Effective.PreserveHairStrands;
                var entryProx = proximitySignature != null && !entries[i].DisableProtections && !entries[i].Options.AllowUnsafeGeometry
                    ? "|prox:" + proximitySignature
                    : "|prox:off";
                var entryHair = hairOccluderSignature != null && entryIsHair
                    ? "|hair:" + hairOccluderSignature
                    : "|hair:off";
                var entryPose = !entryProtectedFaQem
                    ? "|pose:off"
                    : Target.PoseAwareJointSimplification
                        ? "|pose:full:" + fullPoseSignature
                        : entryIsHair
                            ? "|pose:swing:" + swingOnlyPoseSignature
                            : "|pose:off";
                string entryFinger;
                if (entryProtectedFaQem && avatarFingerSignature != null &&
                    FingerDeviationProtection.MayApply(entries[i].Options))
                {
                    var rFingerSig = FingerDeviationProtection.ComputeRendererDependencySignature(entries[i].GetTargetRenderer(Target));
                    entryFinger = "|finger:" + avatarFingerSignature + ":" + rFingerSig;
                    rendererFingerSignatures?.Append(';').Append(i).Append('=').Append(rFingerSig);
                }
                else
                {
                    entryFinger = "|finger:off";
                }
                string entryFace;
                if (entryProtectedFaQem && avatarFaceSignature != null &&
                    entries[i].Options.FaQem.Effective.PreserveFacialBlendShapes)
                {
                    var rFaceSig = FaceBlendShapeProtection.ComputeRendererDependencySignature(avatarRoot, entries[i].GetTargetRenderer(Target));
                    entryFace = "|facebs:" + avatarFaceSignature + ":" + rFaceSig;
                    rendererFaceSignatures?.Append(';').Append(i).Append('=').Append(rFaceSig);
                }
                else
                {
                    entryFace = "|facebs:off";
                }
                entrySettings[i] = CaptureEntrySettingsWithMask(entries[i], maskSig) + entryProx + entryHair + entryPose + entryFinger + entryFace;
            }
            var settings = EditorJsonUtility.ToJson(Target) + maskSignatures.ToString();
            settings = CutBudgetVersionRegex.Replace(settings, "\"CutBudgetVersion\":0");
            settings = ProtectionCycleBackupRegex.Replace(settings, "\"ProtectionCycleBackup\":{}");
            settings = AllocationNumberRegex.Replace(settings, "\"allocation\":0");
            settings = AutoAdjustRegex.Replace(settings, "\"AutoAdjustEnabled\":false");
            settings += "|state:" + avatarState +
                "|prox:" + (proximitySignature ?? "off") +
                "|hair:" + (hairOccluderSignature ?? "off") +
                "|pose:" + (fullPoseSignature != null ? "full:" + fullPoseSignature : swingOnlyPoseSignature != null ? "swing:" + swingOnlyPoseSignature : "off") +
                "|finger:" + (avatarFingerSignature != null ? avatarFingerSignature + rendererFingerSignatures : "off") +
                "|facebs:" + (avatarFaceSignature != null ? avatarFaceSignature + rendererFaceSignatures : "off");
            return new AllocationSnapshot
            {
                Counts = counts,
                Settings = settings,
                EntrySettings = entrySettings,
                AvatarState = avatarState,
            };
        }

        private string? GetAllocationProjectionText(VisualElement root, BuildAnalysisResult analysis, AllocationSnapshot current)
        {
            if (analysis.Allocations is not { } baseline) return null;
            if (current.Settings != baseline.Settings || current.Counts.Length != baseline.Counts.Length) return null;
            var changed = Enumerable.Range(0, current.Counts.Length)
                .Where(i => current.Counts[i] != baseline.Counts[i]).ToArray();
            if (changed.Length == 0)
            {
                return IsAnalysisCurrent(analysis, current)
                    ? Format("Measured output: {0:N0} / {1:N0}", analysis.TriangleCount, Target.TargetTriangleCount)
                    : null;
            }
            if (!HasMeasuredInputs(current.Settings) || baseline.Outputs.Length != current.Counts.Length) return null;
            var changedMeshes = new MeasuredMeshResponse[changed.Length];
            for (var ci = 0; ci < changed.Length; ci++)
            {
                var idx = changed[ci];
                if (baseline.Outputs[idx] < 0 || !TryGetOriginalIndexBuildMesh(idx, out var mesh)) return null;
                changedMeshes[ci] = mesh;
            }
            var missingList = new List<int>();
            for (var ci = 0; ci < changed.Length; ci++)
            {
                var idx = changed[ci];
                if (!changedMeshes[ci].TryGetOutput(current.Counts[idx], out _)) missingList.Add(idx);
            }
            if (missingList.Count > 0)
            {
                var missing = missingList.ToArray();
                var key = string.Join(",", current.Counts);
                if (failedEstimate == key) return null;
                if (!estimateScheduled && !estimateRunning && !s_analysisInProgress)
                {
                    estimateScheduled = true;
                    root.schedule.Execute(() =>
                    {
                        estimateScheduled = false;
                        if (this == null || target == null || root.panel == null || s_analysisInProgress) return;
                        if (!HasMeasuredInputs(current.Settings) || !CaptureAllocations().Counts.SequenceEqual(current.Counts))
                        {
                            RefreshPanelsWithSharedSnapshot(root);
                            return;
                        }
                        _ = MeasureAllocationProjectionAsync(root, current, missing, key);
                    }).StartingIn(250);
                }
                return Tr("Estimated output: measuring changed meshes...");
            }
            long delta = 0;
            for (var ci = 0; ci < changed.Length; ci++)
            {
                var idx = changed[ci];
                delta += (long)changedMeshes[ci].Outputs[current.Counts[idx]] - baseline.Outputs[idx];
            }
            var projected = Math.Max(0L, analysis.TriangleCount + delta);
            return projected > Target.TargetTriangleCount
                ? Format("Estimated output: ~{0:N0} / {1:N0} ({2:N0} over)", projected, Target.TargetTriangleCount, projected - Target.TargetTriangleCount)
                : Format("Estimated output: ~{0:N0} / {1:N0} ({2:N0} spare)", projected, Target.TargetTriangleCount, Target.TargetTriangleCount - projected);
        }

        private async System.Threading.Tasks.Task MeasureAllocationProjectionAsync(
            VisualElement root, AllocationSnapshot current, int[] missing, string key)
        {
            if (estimateRunning || measuredMeshes == null) return;
            var inputs = measuredMeshes;
            estimateRunning = true;
            bool StillCurrent()
            {
                if (this == null || target == null || s_analysisInProgress ||
                    inputs != measuredMeshes || !HasMeasuredInputs(current.Settings)) return false;
                var snap = CaptureAllocations();
                return snap.Settings == current.Settings && snap.Counts.SequenceEqual(current.Counts);
            }
            try
            {
                foreach (var i in missing)
                {
                    // Coalesce edits: finish the running job, then skip any remaining
                    // outdated requests. The next refresh schedules the latest values.
                    if (!StillCurrent()) break;
                    if (!TryGetOriginalIndexBuildMesh(i, out var meshResponse)) break;
                    await meshResponse.MeasureAsync(current.Counts[i]);
                }
            }
            catch (Exception exception)
            {
                if (StillCurrent())
                {
                    failedEstimate = key;
                    Debug.LogException(exception, Target);
                }
            }
            finally
            {
                estimateRunning = false;
                if (this != null && target != null && root.panel != null && !s_analysisInProgress)
                    RefreshPanelsWithSharedSnapshot(root);
            }
        }

        private int GetTotalSimplifiedTriangleCount(bool usePreview)
        {
            var totalCount = 0;
            var target = Target;
            foreach (var entry in target.Entries)
            {
                if (entry.IsValid(target))
                {
                    totalCount += TryGetSimplifiedTriangleCount(entry, usePreview, out var triangleCount) ? triangleCount : 0;
                }
            }
            return totalCount;
        }

        private int GetTotalOriginalTriangleCount()
        {
            var totalCount = 0;
            var target = Target;
            foreach (var entry in target.Entries)
            {
                if (entry.IsValid(target))
                {
                    totalCount += TryGetOriginalTriangleCount(entry, false, out var triangleCount) ? triangleCount : 0;
                }
            }
            return totalCount;
        }

        private int GetTotalEstimatedFinalTriangleCount(bool usePreview)
        {
            var totalCount = 0;
            var target = Target;
            foreach (var entry in target.Entries)
            {
                if (entry.IsValid(target) && TryGetEstimatedFinalTriangleCount(entry, usePreview, out var triangleCount))
                {
                    totalCount += triangleCount;
                }
            }
            return totalCount;
        }

        private bool TryGetEstimatedFinalTriangleCount(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            bool preferPreview,
            out int triangleCount)
        {
            if (!TryGetSimplifiedTriangleCount(entry, preferPreview, out triangleCount) ||
                entry.GetTargetRenderer(Target) is not { } renderer)
            {
                return false;
            }

            var source = RendererUtility.GetMesh(renderer);
            int? preparedCount = entry.Enabled && source != null
                ? CutMeshPreparation.PreparedTriangleCount(renderer, source, entry.CreateTarget(source.GetTriangleCount()), entry.Options)
                : null;
            triangleCount = DownstreamTriangleEstimator.EstimateFinalTriangleCount(renderer, triangleCount, preparedCount);
            return true;
        }

        private bool TryGetSimplifiedTriangleCount(MeshiaCascadingAvatarMeshSimplifierRendererEntry entry, bool preferPreview, out int triangleCount)
        {
            if (!entry.Enabled)
            {
                return TryGetOriginalTriangleCount(entry, preferPreview, out triangleCount);
            }
            if (entry.GetTargetRenderer(Target) is not { } targetRenderer)
            {
                triangleCount = -1;
                return false;
            }
            if (preferPreview && MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(targetRenderer, out var triCount))
            {
                triangleCount = triCount.simplified;
                return true;
            }
            if (RendererUtility.GetMesh(targetRenderer) is { } mesh)
            {
                triangleCount = Math.Min(mesh.GetTriangleCount(), entry.TargetTriangleCount);
                return true;
            }
            triangleCount = -1;
            return false;
        }

        private bool TryGetOriginalTriangleCount(MeshiaCascadingAvatarMeshSimplifierRendererEntry entry, bool preferPreview, out int triangleCount)
        {
            if (entry.GetTargetRenderer(Target) is not { } targetRenderer)
            {
                triangleCount = -1;
                return false;
            }
            if (preferPreview && MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(targetRenderer, out var triCount))
            {
                triangleCount = triCount.proxy;
                return true;
            }
            if (RendererUtility.GetMesh(targetRenderer) is { } mesh)
            {
                triangleCount = mesh.GetTriangleCount();
                return true;
            }
            triangleCount = -1;
            return false;
        }
    }
}

#endif
