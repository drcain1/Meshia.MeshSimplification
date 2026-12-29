#nullable enable
#if ENABLE_MODULAR_AVATAR

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using MeshiaKai.MeshSimplification.Editor;
using MeshiaKai.MeshSimplification.Editor.Localization;
using static MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider;
using MeshiaKai.MeshSimplification.Ndmf.Editor.Preview;
using UnityEngine.UIElements;
using UnityEditor.UIElements;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    [CustomEditor(typeof(MeshiaCascadingAvatarMeshSimplifier))]
    internal partial class MeshiaCascadingAvatarMeshSimplifierEditor : UnityEditor.Editor
    {
        [Serializable]
        internal sealed class UnmappedBuildRenderer
        {
            public string Name = string.Empty;
            public string AvatarRelativePath = string.Empty;
            public int TriangleCount;
            public bool GeneratedInBuild;
        }

        [Serializable]
        private sealed class AllocationSnapshot
        {
            public int[] Counts = Array.Empty<int>();
            public int[] Outputs = Array.Empty<int>();
            public string Settings = string.Empty;
            public string[] EntrySettings = Array.Empty<string>();
            public UnmappedBuildRenderer[] UnmappedRenderers = Array.Empty<UnmappedBuildRenderer>();
            public bool HasPreDownstreamTriangleCount;
            public int PreDownstreamTriangleCount;
            [NonSerialized] internal string AvatarState = string.Empty;
            [NonSerialized] private Dictionary<string, int>? firstValidIndexByPath;

            internal bool TryGetFirstValidBaselineIndex(string referencePath, out int index)
            {
                if (string.IsNullOrEmpty(referencePath))
                {
                    index = -1;
                    return false;
                }
                if (firstValidIndexByPath == null)
                {
                    var limit = Math.Min(EntrySettings.Length, Math.Min(Outputs.Length, Counts.Length));
                    var map = new Dictionary<string, int>(limit, StringComparer.Ordinal);
                    for (var i = 0; i < limit; i++)
                    {
                        if (Outputs[i] < 0) continue;
                        var path = ExtractReferencePathFromEntrySettings(EntrySettings[i]);
                        if (!string.IsNullOrEmpty(path) && !map.ContainsKey(path))
                            map[path] = i;
                    }
                    firstValidIndexByPath = map;
                }
                return firstValidIndexByPath.TryGetValue(referencePath, out index);
            }
        }

        private readonly struct BuildAnalysisResult
        {
            internal readonly int TriangleCount;
            internal readonly int EstimatedBeforeDownstreamTriangleCount;
            internal readonly int Revision;
            internal readonly string? Error;
            internal readonly AllocationSnapshot? Allocations;

            internal BuildAnalysisResult(
                int triangleCount,
                int estimatedBeforeDownstreamTriangleCount,
                int revision,
                string? error)
            {
                TriangleCount = triangleCount;
                EstimatedBeforeDownstreamTriangleCount = estimatedBeforeDownstreamTriangleCount;
                Revision = revision;
                Error = error;
                Allocations = null;
            }

            internal BuildAnalysisResult(int triangleCount, int estimate, int revision, string? error,
                AllocationSnapshot? allocations) : this(triangleCount, estimate, revision, error)
            {
                Allocations = allocations;
            }
        }

        [Serializable]
        private sealed class SerializedBuildAnalysisResult
        {
            public int TriangleCount;
            public int EstimatedBeforeDownstreamTriangleCount;
            public int Revision;
            public string? Error;
            public AllocationSnapshot? Allocations;
        }

        private const string AnalysisRevisionSessionKey =
            "MeshiaKai.MeshSimplification.CascadingTriangleAnalysis.Revision";
        private const string AnalysisResultSessionKeyPrefix =
            "MeshiaKai.MeshSimplification.CascadingTriangleAnalysis.Result.";

        private static readonly Dictionary<string, BuildAnalysisResult> BuildAnalysisCache = new();
        private static readonly Dictionary<(int instanceId, int sceneHandle), string> BuildAnalysisKeyCache = new();
        private MeasuredMeshSet? measuredMeshes;
        private MeasuredMeshSet? retainedStartingMeshes;
        private readonly Dictionary<int, (SourceMeshRevision sourceRevision, (ulong H1, ulong H2)? sourceFingerprint, string entrySettings, int externalRevision, MeasuredMeshResponse response)> onDemandMeshes = new();
        private string[] lastEntryOrderKeys = Array.Empty<string>();
        private string lastEntryOrderSignature = string.Empty;
        private int[]? fitStartingTargets;
        private int[]? fitStartingOutputs;
        private readonly Dictionary<int, int> fitCutBudgetReferences = new();
        private static int meshInputRevision;
        private static int externalInputRevision;
        private static int inspectorStateVersion;
        private (ulong h1, ulong h2) lastIdlePollHash;
        private bool hasLastIdlePollHash;
        private int cachedAvatarHierarchyVersion = -1;
        private int cachedAvatarRootInstanceId;
        private readonly List<Transform> cachedAvatarTransforms = new();
        private readonly List<int> cachedAvatarChildCounts = new();
        private readonly List<Renderer> cachedAvatarRenderers = new();
        internal int CaptureAllocationsCallCount { get; private set; }
        // Only our isolated allocation operations may retain measured inputs on
        // Undo. Component-only settings/protection edits and reversible
        // GameObject/Renderer visibility toggles keep external geometry
        // captures reusable so sliders stay available and toggling meshes off
        // and back on restores the analyzed estimate without a full rebuild.
        private static readonly Dictionary<int, string> allocationUndoGroups = new();
        private static readonly HashSet<int> reversibleEditUndoGroups = new();
        private static readonly HashSet<int> externalEditUndoGroups = new();
        private static bool externalVisibilityRefreshQueued;
        private static event Action? undoRedoApplied;
        private static event Action? externalVisibilityChanged;
        private VisualElement? inspectorRoot;
        private bool estimateScheduled;
        private bool estimateRunning;
        private readonly Dictionary<int, double> finalResponseScales = new();
        private string finalResponseSettings = string.Empty;
        private int finalResponseInputRevision = -1;
        private int outputEditSerial;
        private bool outputEditScheduled;
        private int pendingOutputIndex = -1;
        private int pendingOutputCount;
        private Renderer? pendingOutputRenderer;
        private Mesh? pendingOutputSource;
        private SourceMeshRevision pendingOutputSourceRevision;
        private (ulong H1, ulong H2)? pendingOutputSourceFingerprint;
        private double pendingOutputWaitDeadline = -1;
        private int pendingOutputWaitPreviewVersion = -1;
        private const double PendingOutputPreviewTimeoutSeconds = 5.0;
        private int outputFeedbackIndex = -1;
        private int outputFeedbackValue;
        private double outputFeedbackUntil;
        private string outputFeedback = string.Empty;
        private string failedEstimate = string.Empty;
        private static bool s_analysisInProgress;
        private static int CurrentAnalysisRevision => SessionState.GetInt(AnalysisRevisionSessionKey, 0);
        private int pendingBudgetEntry = -1;
        private int lastAnalysisReduction;
        private string lastAnalysisRunMessage = string.Empty;
        private int lastAnalysisRunRevision = -1;
        private NoCapacityDiagnostic lastNoCapacityDiagnostic;
        private AvatarProtectionLevel? lastAppliedPreset;
        private AvatarPresetRoleSummary? lastPresetSummary;
        private string lastPresetSettingsSignature = string.Empty;
        private string cachedPresetDetectSettings = string.Empty;
        private AvatarProtectionLevel? cachedActivePreset;
        private int observedBudget;
        private bool observedAutoAdjust;
        private bool bindingEntryItem;
        private readonly HashSet<int> expandedEntries = new();

        [SerializeField] VisualTreeAsset editorVisualTreeAsset = null!;
        [SerializeField] VisualTreeAsset entryEditorVisualTreeAsset = null!;
        [SerializeField] Texture2D brandLogoTexture = null!;
        private MeshiaCascadingAvatarMeshSimplifier Target => (MeshiaCascadingAvatarMeshSimplifier)target;

        private SerializedProperty AutoAdjustEnabledProperty => serializedObject.FindProperty(nameof(MeshiaCascadingAvatarMeshSimplifier.AutoAdjustEnabled));
        private SerializedProperty TargetTriangleCountProperty => serializedObject.FindProperty(nameof(MeshiaCascadingAvatarMeshSimplifier.TargetTriangleCount));
        private SerializedProperty EntriesProperty => serializedObject.FindProperty(nameof(MeshiaCascadingAvatarMeshSimplifier.Entries));

        [InitializeOnLoadMethod]
        private static void InitializeTriangleAnalysisInvalidation()
        {
            Undo.postprocessModifications -= OnPostprocessModifications;
            Undo.postprocessModifications += OnPostprocessModifications;
            Undo.undoRedoEvent -= OnUndoRedo;
            Undo.undoRedoEvent += OnUndoRedo;
            EditorApplication.projectChanged -= OnProjectChanged;
            EditorApplication.projectChanged += OnProjectChanged;
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved -= OnSceneSaved;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved += OnSceneSaved;
        }

        private static void OnProjectChanged()
        {
            inspectorStateVersion++;
            BuildAnalysisKeyCache.Clear();
            InvalidateMeshInputs();
        }

        internal static int SuppressHierarchyChangeDepth;
        private static int s_pendingDeferredInternalHierarchyChanges;
        private static bool s_deferredClearScheduled;

        /// <summary>
        /// Suppresses the single deferred <see cref="EditorApplication.hierarchyChanged"/> notification
        /// emitted by Unity on the next editor loop tick after creating and destroying transient
        /// <see cref="HideFlags.HideAndDontSave"/> scratch objects (e.g. skeleton mirrors).
        /// Cleared automatically on <see cref="EditorApplication.delayCall"/> so subsequent user edits are never missed.
        /// </summary>
        internal static void MarkInternalHierarchyMutation()
        {
            s_pendingDeferredInternalHierarchyChanges++;
            if (!s_deferredClearScheduled)
            {
                s_deferredClearScheduled = true;
                EditorApplication.delayCall += ClearDeferredInternalHierarchySuppression;
            }
        }

        private static void ClearDeferredInternalHierarchySuppression()
        {
            s_deferredClearScheduled = false;
            s_pendingDeferredInternalHierarchyChanges = 0;
        }

        private static void OnHierarchyChanged()
        {
            if (SuppressHierarchyChangeDepth > 0) return;
            if (s_pendingDeferredInternalHierarchyChanges > 0)
            {
                s_pendingDeferredInternalHierarchyChanges--;
                return;
            }
            inspectorStateVersion++;
        }

        private static void OnSceneSaved(UnityEngine.SceneManagement.Scene _)
        {
            BuildAnalysisKeyCache.Clear();
        }

        private static bool IsReversibleVisibilityModification(in PropertyModification modification)
            => (modification.target is GameObject && modification.propertyPath == "m_IsActive") ||
               (modification.target is Renderer && modification.propertyPath == "m_Enabled");

        private static void ScheduleExternalVisibilityRefresh()
        {
            if (externalVisibilityRefreshQueued) return;
            externalVisibilityRefreshQueued = true;
            EditorApplication.delayCall += () =>
            {
                externalVisibilityRefreshQueued = false;
                externalVisibilityChanged?.Invoke();
            };
        }

        private static UndoPropertyModification[] OnPostprocessModifications(UndoPropertyModification[] modifications)
        {
            var onlyAllocationChanged = true;
            var onlyReversibleChanged = modifications.Length > 0;
            var hasVisibilityChange = false;
            if (!s_analysisInProgress)
            {
                inspectorStateVersion++;
                for (var i = 0; i < modifications.Length; i++)
                {
                    var current = modifications[i].currentValue;
                    if (current.target is MeshiaCascadingAvatarMeshSimplifier)
                    {
                        if (!(current.propertyPath.EndsWith("TargetTriangleCount", StringComparison.Ordinal) ||
                              current.propertyPath == "BuildTriangleReserve" ||
                              current.propertyPath == "AutoAdjustEnabled"))
                        {
                            onlyAllocationChanged = false;
                        }
                    }
                    else if (IsReversibleVisibilityModification(current))
                    {
                        onlyAllocationChanged = false;
                        hasVisibilityChange = true;
                    }
                    else
                    {
                        onlyAllocationChanged = false;
                        onlyReversibleChanged = false;
                        break;
                    }
                }
                if (!onlyAllocationChanged)
                {
                    meshInputRevision++;
                    var group = Undo.GetCurrentGroup();
                    allocationUndoGroups.Remove(group);
                    if (onlyReversibleChanged && !externalEditUndoGroups.Contains(group))
                    {
                        reversibleEditUndoGroups.Add(group);
                    }
                    else
                    {
                        externalInputRevision++;
                        reversibleEditUndoGroups.Remove(group);
                        externalEditUndoGroups.Add(group);
                    }
                }
                if (hasVisibilityChange) ScheduleExternalVisibilityRefresh();
            }
            if (onlyAllocationChanged) InvalidateTriangleAnalysisRevisionOnly();
            else InvalidateTriangleAnalysis();
            return modifications;
        }

        private static void InvalidateMeshInputs()
        {
            if (s_analysisInProgress) return;
            meshInputRevision++;
            externalInputRevision++;
        }

        private static void InvalidateComponentSettingsOnly()
        {
            if (!s_analysisInProgress) meshInputRevision++;
        }

        private static void OnUndoRedo(in UndoRedoInfo undo)
        {
            inspectorStateVersion++;
            var isAllocationOnly = allocationUndoGroups.TryGetValue(undo.undoGroup, out var name) && name == undo.undoName;
            var isReversibleOnly = !isAllocationOnly &&
                reversibleEditUndoGroups.Contains(undo.undoGroup) &&
                !externalEditUndoGroups.Contains(undo.undoGroup);
            if (!isAllocationOnly)
            {
                if (isReversibleOnly) InvalidateComponentSettingsOnly();
                else InvalidateMeshInputs();
            }
            if (isAllocationOnly) InvalidateTriangleAnalysisRevisionOnly();
            else InvalidateTriangleAnalysis();
            undoRedoApplied?.Invoke();
        }

        private void RefreshAfterExternalVisibilityChange()
        {
            if (this == null || target == null || inspectorRoot?.panel == null || s_analysisInProgress) return;
            var snapshot = CaptureAllocations();
            if (pendingOutputIndex >= 0 &&
                (!MatchesPendingOutputIdentity(pendingOutputIndex, pendingOutputRenderer, pendingOutputSource, pendingOutputSourceRevision, pendingOutputSourceFingerprint) ||
                 (!CanRequestPreviewOutput(pendingOutputIndex) &&
                  !TryGetExistingEditableMesh(pendingOutputIndex, snapshot, out _) &&
                  !CanCreateOnDemandMesh(pendingOutputIndex))))
            {
                outputEditSerial++;
                ClearPendingOutputState();
            }
            RefreshPanelsWithSharedSnapshot(inspectorRoot, snapshot);
        }

        private void RefreshAfterUndoRedo()
        {
            // An async drag request must never reapply itself after Undo, even if
            // a later Redo happens to restore the same starting allocation.
            CancelPendingOutputEdit();
            if (this == null || target == null) return;
            serializedObject.Update();
            ReconcileEntryStructureIfChanged();
            observedBudget = Target.TargetTriangleCount;
            observedAutoAdjust = Target.AutoAdjustEnabled;
            if (inspectorRoot?.panel == null) return;
            RefreshEntryRows(inspectorRoot);
            RefreshBudgetGuidance(inspectorRoot);
        }

        private void ClearPendingOutputState()
        {
            pendingOutputIndex = -1;
            pendingOutputRenderer = null;
            pendingOutputSource = null;
            pendingOutputSourceRevision = default;
            pendingOutputSourceFingerprint = null;
            pendingOutputWaitDeadline = -1;
            pendingOutputWaitPreviewVersion = -1;
        }

        private bool IsPendingOutputFor(int index, Renderer? renderer)
            => pendingOutputIndex == index && (pendingOutputRenderer == null || pendingOutputRenderer == renderer);

        private bool MatchesPendingOutputIdentity(
            int index,
            Renderer? expectedRenderer,
            Mesh? expectedSource,
            SourceMeshRevision expectedSourceRevision = default,
            (ulong H1, ulong H2)? expectedSourceFingerprint = null,
            bool verifyContentFingerprint = false,
            (ulong H1, ulong H2)? precomputedFingerprint = null)
        {
            if (index < 0 || index >= Target.Entries.Count) return false;
            var currentRenderer = Target.Entries[index].GetTargetRenderer(Target);
            if (expectedRenderer != null)
            {
                if (currentRenderer != expectedRenderer) return false;
                var currentSource = RendererUtility.GetMesh(currentRenderer);
                if (expectedSource != null && currentSource != expectedSource) return false;
                if (expectedSourceRevision.IsValid && (currentSource == null || SourceMeshRevision.Capture(currentSource) != expectedSourceRevision))
                    return false;
                if (verifyContentFingerprint && expectedSourceFingerprint.HasValue)
                {
                    var currentFingerprint = precomputedFingerprint ?? SourceMeshRevision.ComputeContentFingerprint(currentSource);
                    if (currentFingerprint != expectedSourceFingerprint) return false;
                }
            }
            else if (expectedSource != null || expectedSourceRevision.IsValid || expectedSourceFingerprint.HasValue)
            {
                return false;
            }
            return true;
        }

        private void CancelPendingOutputEdit()
        {
            outputEditSerial++;
            ClearPendingOutputState();
            outputFeedbackIndex = -1;
            failedEstimate = string.Empty;
        }

        private string[] CaptureEntryOrderKeys()
        {
            if (target == null) return Array.Empty<string>();
            var entries = Target.Entries;
            if (entries.Count == 0) return Array.Empty<string>();
            var parts = new string[entries.Count];
            for (var i = 0; i < entries.Count; i++)
            {
                var r = entries[i].GetTargetRenderer(Target);
                parts[i] = r != null
                    ? $"{r.GetInstanceID()}:{entries[i].RendererObjectReference.referencePath}"
                    : $"0:{entries[i].RendererObjectReference.referencePath}";
            }
            return parts;
        }

        private string CaptureEntryOrderSignature()
        {
            var keys = CaptureEntryOrderKeys();
            return keys.Length == 0 ? string.Empty : string.Join("|", keys);
        }

        private void UpdateEntryOrderTracking()
        {
            lastEntryOrderKeys = CaptureEntryOrderKeys();
            lastEntryOrderSignature = lastEntryOrderKeys.Length == 0 ? string.Empty : string.Join("|", lastEntryOrderKeys);
        }

        private void RemapExpandedEntries(string[] oldKeys, string[] newKeys)
        {
            if (expandedEntries.Count == 0) return;
            if (oldKeys.Length == 0 || newKeys.Length == 0)
            {
                expandedEntries.Clear();
                return;
            }
            var newIndexByKey = new Dictionary<string, int>(newKeys.Length, StringComparer.Ordinal);
            for (var i = 0; i < newKeys.Length; i++)
            {
                var key = newKeys[i];
                if (string.IsNullOrEmpty(key) || key == "0:") continue;
                newIndexByKey[key] = newIndexByKey.ContainsKey(key) ? -1 : i;
            }
            var remapped = new HashSet<int>();
            foreach (var oldIndex in expandedEntries)
            {
                if (oldIndex < 0 || oldIndex >= oldKeys.Length) continue;
                var oldKey = oldKeys[oldIndex];
                if (newIndexByKey.TryGetValue(oldKey, out var newIndex) && newIndex >= 0)
                    remapped.Add(newIndex);
            }
            expandedEntries.Clear();
            foreach (var index in remapped) expandedEntries.Add(index);
        }

        private void InvalidateStructuralEditorState(bool clearExpanded = true)
        {
            CancelPendingOutputEdit();
            pendingBudgetEntry = -1;
            var newKeys = CaptureEntryOrderKeys();
            if (clearExpanded) expandedEntries.Clear();
            else RemapExpandedEntries(lastEntryOrderKeys, newKeys);
            finalResponseScales.Clear();
            DisposeOnDemandMeshes();
            measuredMeshes?.InvalidateIndexMap();
            lastEntryOrderKeys = newKeys;
            lastEntryOrderSignature = newKeys.Length == 0 ? string.Empty : string.Join("|", newKeys);
        }

        private void ReconcileEntryStructureIfChanged()
        {
            var sig = CaptureEntryOrderSignature();
            if (sig == lastEntryOrderSignature) return;
            InvalidateStructuralEditorState(clearExpanded: false);
        }

        private void OnDisable()
        {
            undoRedoApplied -= RefreshAfterUndoRedo;
            externalVisibilityChanged -= RefreshAfterExternalVisibilityChange;
            inspectorRoot = null;
            outputEditSerial++;
            ClearPendingOutputState();
            DisposeOnDemandMeshes();
            cachedAvatarHierarchyVersion = -1;
            cachedAvatarRootInstanceId = 0;
            cachedAvatarTransforms.Clear();
            cachedAvatarChildCounts.Clear();
            cachedAvatarRenderers.Clear();
            measuredMeshes?.Dispose();
            if (retainedStartingMeshes != measuredMeshes) retainedStartingMeshes?.Dispose();
            measuredMeshes = retainedStartingMeshes = null;
        }

        private void DisposeOnDemandMeshes()
        {
            foreach (var entry in onDemandMeshes.Values) entry.response.Dispose();
            onDemandMeshes.Clear();
        }

        private bool HasMeasuredInputs(string settings) => measuredMeshes != null &&
            !measuredMeshes.HasStaleSourceContent &&
            measuredMeshes.ExternalInputRevision == externalInputRevision &&
            measuredMeshes.Settings == settings;

        private bool IsAnalysisCurrent(BuildAnalysisResult analysis, AllocationSnapshot current)
        {
            if (analysis.Allocations is not { } baseline)
                return analysis.Revision == CurrentAnalysisRevision;
            if (baseline.Settings != current.Settings ||
                baseline.Counts.Length != current.Counts.Length ||
                !baseline.Counts.SequenceEqual(current.Counts))
                return false;
            return analysis.Revision == CurrentAnalysisRevision || HasMeasuredInputs(current.Settings);
        }

        private static string ExtractReferencePathFromEntrySettings(string entrySettings)
        {
            if (string.IsNullOrEmpty(entrySettings)) return string.Empty;
            const string marker = "\"referencePath\":\"";
            var start = entrySettings.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0) return string.Empty;
            start += marker.Length;
            var end = start;
            while (end < entrySettings.Length)
            {
                if (entrySettings[end] == '\\') { end += 2; continue; }
                if (entrySettings[end] == '"') break;
                end++;
            }
            return end > start ? entrySettings.Substring(start, end - start) : string.Empty;
        }

        private static bool HasSameRendererReference(string lhsEntrySettings, string rhsEntrySettings)
        {
            var lhs = ExtractReferencePathFromEntrySettings(lhsEntrySettings);
            var rhs = ExtractReferencePathFromEntrySettings(rhsEntrySettings);
            return !string.IsNullOrEmpty(lhs) && string.Equals(lhs, rhs, StringComparison.Ordinal);
        }

        private bool TryGetBuildMesh(
            int index,
            out MeasuredMeshResponse mesh,
            out string? capturedEntrySettings,
            bool verifyContentFingerprint = false,
            (ulong H1, ulong H2)? precomputedFingerprint = null)
        {
            mesh = null!;
            capturedEntrySettings = null;
            if (measuredMeshes == null || measuredMeshes.ExternalInputRevision != externalInputRevision ||
                index < 0 || index >= Target.Entries.Count)
                return false;

            var entry = Target.Entries[index];
            var renderer = entry.GetTargetRenderer(Target);
            var uncutSource = renderer != null ? RendererUtility.GetMesh(renderer) : null;
            var refPath = entry.RendererObjectReference.referencePath ?? string.Empty;

            if (renderer != null && measuredMeshes.ByRendererId.TryGetValue(renderer.GetInstanceID(), out var byId))
            {
                if (!byId.Response.MatchesIdentity(renderer, uncutSource, refPath, verifyContentFingerprint, precomputedFingerprint))
                {
                    if (verifyContentFingerprint &&
                        byId.Response.MatchesIdentity(renderer, uncutSource, refPath, verifyContentFingerprint: false))
                    {
                        measuredMeshes.InvalidateResponse(byId.Response);
                        measuredMeshes.HasStaleSourceContent = true;
                        InvalidateTriangleAnalysis();
                        if (onDemandMeshes.TryGetValue(renderer.GetInstanceID(), out var staleOnDemand))
                        {
                            staleOnDemand.response.Dispose();
                            onDemandMeshes.Remove(renderer.GetInstanceID());
                        }
                        CutMeshPreparation.Invalidate(renderer);
                    }
                    return false;
                }
                mesh = byId.Response;
                capturedEntrySettings = byId.EntrySettings;
                return true;
            }

            if (!measuredMeshes.Meshes.TryGetValue(index, out var byIndex)) return false;
            if (!byIndex.MatchesIdentity(renderer, uncutSource, refPath, verifyContentFingerprint, precomputedFingerprint))
            {
                if (verifyContentFingerprint &&
                    byIndex.MatchesIdentity(renderer, uncutSource, refPath, verifyContentFingerprint: false))
                {
                    measuredMeshes.InvalidateResponse(byIndex);
                    measuredMeshes.HasStaleSourceContent = true;
                    InvalidateTriangleAnalysis();
                    if (renderer != null && onDemandMeshes.TryGetValue(renderer.GetInstanceID(), out var staleOnDemand))
                    {
                        staleOnDemand.response.Dispose();
                        onDemandMeshes.Remove(renderer.GetInstanceID());
                    }
                    CutMeshPreparation.Invalidate(renderer);
                }
                return false;
            }
            if (index < measuredMeshes.EntryRendererIds.Length && measuredMeshes.EntryRendererIds[index] != 0 &&
                (renderer == null || renderer.GetInstanceID() != measuredMeshes.EntryRendererIds[index]))
                return false;
            if (index < measuredMeshes.EntryRendererPaths.Length && !string.IsNullOrEmpty(measuredMeshes.EntryRendererPaths[index]) &&
                !string.Equals(measuredMeshes.EntryRendererPaths[index], refPath, StringComparison.Ordinal))
                return false;
            if (index < measuredMeshes.EntrySettings.Length)
            {
                var recordedSettings = measuredMeshes.EntrySettings[index];
                if (byIndex.RendererInstanceId == 0 && !string.IsNullOrEmpty(recordedSettings))
                {
                    var recordedPath = ExtractReferencePathFromEntrySettings(recordedSettings);
                    var currentPath = ExtractReferencePathFromEntrySettings(CaptureEntrySettings(entry));
                    if (!string.Equals(recordedPath, currentPath, StringComparison.Ordinal))
                        return false;
                }
                capturedEntrySettings = recordedSettings;
            }
            mesh = byIndex;
            return true;
        }

        private bool HasCurrentBuildMesh(
            int index,
            out MeasuredMeshResponse mesh,
            bool verifyContentFingerprint = false,
            (ulong H1, ulong H2)? precomputedFingerprint = null)
            => TryGetBuildMesh(index, out mesh, out _, verifyContentFingerprint, precomputedFingerprint);

        private bool TryGetOriginalIndexBuildMesh(
            int index,
            out MeasuredMeshResponse mesh,
            bool verifyContentFingerprint = false,
            (ulong H1, ulong H2)? precomputedFingerprint = null)
        {
            if (TryGetBuildMesh(index, out mesh, out _, verifyContentFingerprint, precomputedFingerprint) && mesh.Index == index)
                return true;
            mesh = null!;
            return false;
        }

        private bool IsBuildEntryUnchanged(
            int index,
            AllocationSnapshot current,
            bool verifyContentFingerprint = false,
            (ulong H1, ulong H2)? precomputedFingerprint = null)
            => index >= 0 &&
               index < current.EntrySettings.Length &&
               TryGetBuildMesh(index, out _, out var capturedSettings, verifyContentFingerprint, precomputedFingerprint) &&
               capturedSettings != null &&
               capturedSettings == current.EntrySettings[index];

        private static string StripAllowBelowProtectionFloor(string entrySettings)
            => entrySettings.Replace("\"AllowBelowProtectionFloor\":true", "\"AllowBelowProtectionFloor\":false");

        private bool HasMatchingBuildFloorContext(string currentSettings)
        {
            if (measuredMeshes == null || measuredMeshes.HasStaleSourceContent ||
                measuredMeshes.ExternalInputRevision != externalInputRevision)
                return false;
            var buildSettings = measuredMeshes.Settings;
            if (string.IsNullOrEmpty(buildSettings)) return false;
            var buildAvoid = buildSettings.Contains("\"AvoidLayerClipping\":true", StringComparison.Ordinal);
            var curAvoid = currentSettings.Contains("\"AvoidLayerClipping\":true", StringComparison.Ordinal);
            if (buildAvoid != curAvoid) return false;
            var buildPose = buildSettings.Contains("\"PoseAwareJointSimplification\":true", StringComparison.Ordinal);
            var curPose = currentSettings.Contains("\"PoseAwareJointSimplification\":true", StringComparison.Ordinal);
            if (buildPose != curPose) return false;
            var buildStateIdx = buildSettings.LastIndexOf("|state:", StringComparison.Ordinal);
            var curStateIdx = currentSettings.LastIndexOf("|state:", StringComparison.Ordinal);
            if (buildStateIdx < 0 || curStateIdx < 0 ||
                !string.Equals(buildSettings.Substring(buildStateIdx), currentSettings.Substring(curStateIdx), StringComparison.Ordinal))
                return false;
            return true;
        }

        private bool TryGetMatchingProtectionFloorProfile(
            int index,
            AllocationSnapshot current,
            out FaQemCountProfile profile)
        {
            if (TryGetExistingEditableMesh(index, current, out var activeMesh) &&
                activeMesh.CountProfile is { MinimumTarget: 0, ProtectedFloorCount: > 0 } activeProfile)
            {
                profile = activeProfile;
                return true;
            }
            if (index >= 0 && index < current.EntrySettings.Length &&
                HasMatchingBuildFloorContext(current.Settings) &&
                TryGetBuildMesh(index, out var buildMesh, out var capturedSettings) &&
                buildMesh.CountProfile is { MinimumTarget: 0, ProtectedFloorCount: > 0 } buildProfile &&
                capturedSettings != null &&
                StripAllowBelowProtectionFloor(capturedSettings) == StripAllowBelowProtectionFloor(current.EntrySettings[index]))
            {
                profile = buildProfile;
                return true;
            }
            profile = null!;
            return false;
        }

        private bool TryGetCachedOnDemandMesh(
            int index,
            AllocationSnapshot current,
            out MeasuredMeshResponse mesh,
            bool verifyContentFingerprint = false,
            (ulong H1, ulong H2)? precomputedFingerprint = null)
        {
            mesh = null!;
            if (index < 0 || index >= current.EntrySettings.Length || index >= Target.Entries.Count) return false;
            var entry = Target.Entries[index];
            var renderer = entry.GetTargetRenderer(Target);
            var uncutSource = renderer != null ? RendererUtility.GetMesh(renderer) : null;
            if (renderer == null || uncutSource == null) return false;
            var rendererId = renderer.GetInstanceID();
            if (!onDemandMeshes.TryGetValue(rendererId, out var cached)) return false;
            var currentFingerprint = verifyContentFingerprint
                ? precomputedFingerprint ?? SourceMeshRevision.ComputeContentFingerprint(uncutSource)
                : ((ulong H1, ulong H2)?)null;
            if (cached.externalRevision != externalInputRevision ||
                cached.sourceRevision != SourceMeshRevision.Capture(uncutSource) ||
                cached.entrySettings != current.EntrySettings[index] ||
                !cached.response.MatchesIdentity(renderer, uncutSource, entry.RendererObjectReference.referencePath, verifyContentFingerprint, currentFingerprint) ||
                (verifyContentFingerprint && cached.sourceFingerprint.HasValue && currentFingerprint != cached.sourceFingerprint))
            {
                cached.response.Dispose();
                onDemandMeshes.Remove(rendererId);
                return false;
            }
            mesh = cached.response;
            return true;
        }

        private bool CanRequestPreviewOutput(int index) => index >= 0 && index < Target.Entries.Count &&
            Target.isActiveAndEnabled && Target.Entries[index].Enabled &&
            Target.Entries[index].Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem &&
            MeshiaCascadingAvatarMeshSimplifierPreview.IsEnabled() &&
            Target.Entries[index].GetTargetRenderer(Target) is { } renderer &&
            renderer.gameObject.activeInHierarchy && renderer.enabled &&
            !RendererUtility.IsEditorOnlyInHierarchy(renderer.gameObject) &&
            RendererUtility.GetMesh(renderer) is { } mesh && mesh.GetTriangleCount() > 0;

        private bool CanCreateOnDemandMesh(int index)
            => CanCreateOnDemandMeshCore(index, verifyContentFingerprint: false, precomputedFingerprint: null);

        private bool CanCreateOnDemandMeshCore(
            int index,
            bool verifyContentFingerprint,
            (ulong H1, ulong H2)? precomputedFingerprint)
            => !CanRequestPreviewOutput(index) &&
               index >= 0 && index < Target.Entries.Count && Target.Entries[index].Enabled &&
               HasCurrentBuildMesh(index, out _, verifyContentFingerprint, precomputedFingerprint) &&
               Target.Entries[index].GetTargetRenderer(Target) is { } renderer && RendererUtility.GetMesh(renderer) != null;

        private bool TryGetExistingEditableMesh(
            int index,
            AllocationSnapshot current,
            out MeasuredMeshResponse mesh,
            bool verifyContentFingerprint = false,
            (ulong H1, ulong H2)? precomputedFingerprint = null)
        {
            if (verifyContentFingerprint && !precomputedFingerprint.HasValue &&
                index >= 0 && index < Target.Entries.Count &&
                Target.Entries[index].GetTargetRenderer(Target) is { } renderer &&
                RendererUtility.GetMesh(renderer) is { } uncutSource)
            {
                precomputedFingerprint = SourceMeshRevision.ComputeContentFingerprint(uncutSource);
            }
            if (HasMeasuredInputs(current.Settings) && TryGetOriginalIndexBuildMesh(index, out mesh, verifyContentFingerprint, precomputedFingerprint)) return true;
            if (MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(Target, index, out mesh, verifyContentFingerprint, precomputedFingerprint)) return true;
            if (HasCurrentBuildMesh(index, out var buildMesh, verifyContentFingerprint, precomputedFingerprint) &&
                IsBuildEntryUnchanged(index, current, verifyContentFingerprint, precomputedFingerprint))
            {
                mesh = buildMesh;
                return true;
            }
            if (!CanRequestPreviewOutput(index) && HasCurrentBuildMesh(index, out _, verifyContentFingerprint, precomputedFingerprint) &&
                TryGetCachedOnDemandMesh(index, current, out mesh, verifyContentFingerprint, precomputedFingerprint))
                return true;
            mesh = null!;
            return false;
        }

        private static void InvalidateTriangleAnalysisRevisionOnly()
        {
            if (s_analysisInProgress) return;
            SessionState.SetInt(AnalysisRevisionSessionKey, CurrentAnalysisRevision + 1);
        }

        private static void InvalidateTriangleAnalysis()
        {
            if (s_analysisInProgress)
            {
                return;
            }

            SessionState.SetInt(AnalysisRevisionSessionKey, CurrentAnalysisRevision + 1);
            DownstreamTriangleEstimator.Invalidate();
        }

        [MenuItem("GameObject/Meshia Kai/Meshia Kai Cascading Avatar Mesh Simplifier", false, 0)]
        static void AddCascadingAvatarMeshSimplifier()
        {
            var go = new GameObject("Meshia Kai Avatar Mesh Simplifier");
            var component = go.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AvoidLayerClipping = true;
            component.PoseAwareJointSimplification = true;
            if (Selection.activeGameObject != null)
            {
                go.transform.SetParent(Selection.activeGameObject.transform, false);
                try
                {
                    if (component.RefreshEntriesIfNeeded(null))
                    {
                        var context = AvatarProtectionPreset.CreateContext(component);
                        for (var i = 0; i < component.Entries.Count; i++)
                        {
                            AvatarProtectionPreset.ApplyInitialFaceConfiguration(context, component, component.Entries[i]);
                        }
                        AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Aggressive);
                        for (var i = 0; i < component.Entries.Count; i++)
                        {
                            var entry = component.Entries[i];
                            if (TryGetAvailableTriangleCount(component, entry, out var available))
                                entry.TargetTriangleCount = Math.Min(entry.TargetTriangleCount, available);
                        }
                    }
                }
                catch (InvalidOperationException e)
                {
                    Debug.LogException(e, component);
                }
            }
            Undo.RegisterCreatedObjectUndo(go, Tr("Create Meshia Cascading Avatar Mesh Simplifier"));
            Selection.activeGameObject = go;
        }

        private void OnEnable()
        {
            undoRedoApplied -= RefreshAfterUndoRedo;
            undoRedoApplied += RefreshAfterUndoRedo;
            externalVisibilityChanged -= RefreshAfterExternalVisibilityChange;
            externalVisibilityChanged += RefreshAfterExternalVisibilityChange;
            if (target is MeshiaCascadingAvatarMeshSimplifier)
            {
                observedBudget = Target.TargetTriangleCount;
                observedAutoAdjust = Target.AutoAdjustEnabled;
                RefreshEntries();
                UpdateEntryOrderTracking();
            }
        }

        internal void RefreshEntries()
        {
            if (Target.transform.parent == null)
            {
                return;
            }
            try
            {
                var beforeCount = Target.Entries.Count;
                AvatarProtectionPreset.PresetContext? context = null;
                AvatarProtectionLevel? activePreset = null;
                if (Target.RefreshEntriesIfNeeded(() =>
                    {
                        context = AvatarProtectionPreset.CreateContext(Target);
                        activePreset = beforeCount > 0
                            ? AvatarProtectionPreset.DetectActiveLevel(Target, context, lastAppliedPreset)
                            : null;
                        Undo.IncrementCurrentGroup();
                        Undo.RecordObject(Target, Tr("Get entries"));
                    }))
                {
                    var presetToApply = activePreset ?? AvatarProtectionLevel.Aggressive;
                    context ??= AvatarProtectionPreset.CreateContext(Target);
                    for (var i = beforeCount; i < Target.Entries.Count; i++)
                    {
                        var entry = Target.Entries[i];
                        AvatarProtectionPreset.ApplyInitialFaceConfiguration(context, Target, entry);
                        AvatarProtectionPreset.ApplyToEntry(context, Target, entry, presetToApply);
                        if (TryGetAvailableTriangleCount(Target, entry, out var available))
                            entry.TargetTriangleCount = Math.Min(entry.TargetTriangleCount, available);
                    }
                    cachedPresetDetectSettings = string.Empty;
                    EditorUtility.SetDirty(Target);
                    Undo.FlushUndoRecordObjects();
                    Undo.IncrementCurrentGroup();
                    serializedObject.Update();
                }
            }
            catch (InvalidOperationException e)
            {
                Debug.LogException(e, target);
            }
        }

        private static void AddLegacyConflictBannerIfNeeded(VisualElement root, Component targetComp)
            => SettingsMigrationTool.AddLegacyConflictBannerIfNeeded(root, targetComp);

        public override VisualElement CreateInspectorGUI()
        {
            if (editorVisualTreeAsset == null)
            {
                editorVisualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(
                    AssetDatabase.GUIDToAssetPath("8f81ff79ca9c807bfc38849c86fb96da"));
            }
            if (entryEditorVisualTreeAsset == null)
            {
                entryEditorVisualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(
                    AssetDatabase.GUIDToAssetPath("f578712a53012067ebdbbb60603246f4"));
            }
            if (brandLogoTexture == null)
            {
                brandLogoTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(
                    AssetDatabase.GUIDToAssetPath("6d3af34f2a41837fb8fc92a22e2d57d8"));
            }
            if (brandLogoTexture == null)
            {
                brandLogoTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(
                    "Packages/io.github.drcain1.meshia-kai/Ndmf/Editor/MeshiaKaiLogo.png");
            }
            if (editorVisualTreeAsset == null || entryEditorVisualTreeAsset == null)
            {
                return new HelpBox(Tr("Meshia cascading inspector UI assets could not be loaded."), HelpBoxMessageType.Error);
            }

            VisualElement root = new();
            inspectorRoot = root;
            AddLegacyConflictBannerIfNeeded(root, Target);
            editorVisualTreeAsset.CloneTree(root);
            root.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                estimateScheduled = false;
                outputEditScheduled = false;
                outputEditSerial++;
                ClearPendingOutputState();
            });

            serializedObject.Update();
            observedBudget = Target.TargetTriangleCount;
            observedAutoAdjust = Target.AutoAdjustEnabled;

            root.Bind(serializedObject);
            AddBackgroundCalculationIndicator(root);
            var brandLogoContainer = root.Q<VisualElement>("BrandLogoContainer");
            var brandLogoImage = root.Q<UnityEngine.UIElements.Image>("BrandLogoImage");
            if (brandLogoContainer != null && brandLogoImage != null)
            {
                if (brandLogoTexture != null)
                {
                    brandLogoImage.image = brandLogoTexture;
                    brandLogoImage.scaleMode = ScaleMode.ScaleToFit;
                    if (!EditorGUIUtility.isProSkin)
                    {
                        brandLogoContainer.style.backgroundColor = new Color(40f / 255f, 40f / 255f, 48f / 255f, 0.92f);
                    }
                }
                else
                {
                    brandLogoContainer.style.display = DisplayStyle.None;
                }
            }
            var attachedToRootWarning = root.Q<HelpBox>("AttachedToRootWarning");
            var targetTriangleCountField = root.Q<IntegerField>("TargetTriangleCountField");
            targetTriangleCountField.isDelayed = true;
            var targetTriangleCountPresetDropdownField = root.Q<DropdownField>("TargetTriangleCountPresetDropdownField");
            var adjustButton = root.Q<Button>("AdjustButton");
            var autoAdjustEnabledToggle = root.Q<Toggle>("AutoAdjustEnabledToggle");
            var analyzeNdmfBuildButton = root.Q<Button>("AnalyzeNdmfBuildButton");

            root.Q<Button>("ClearBuildReserveButton").clicked += () =>
            {
                CancelPendingOutputEdit();
                serializedObject.Update();
                serializedObject.FindProperty(nameof(MeshiaCascadingAvatarMeshSimplifier.BuildTriangleReserve)).intValue = 0;
                serializedObject.ApplyModifiedProperties();
                lastAnalysisReduction = 0;
                InvalidateTriangleAnalysisRevisionOnly();
                RefreshBudgetGuidance(root);
            };

            var removeInvalidEntriesButton = root.Q<Button>("RemoveInvalidEntriesButton");
            var inlineRemoveInvalidEntriesButton = root.Q<Button>("InlineRemoveInvalidEntriesButton");
            var resetButton = root.Q<Button>("ResetButton");
            var entriesListView = root.Q<ListView>("EntriesListView");
            var ndmfPreviewToggle = root.Q<Toggle>("NdmfPreviewToggle");
            root.Q<Button>("FindBudgetReductionsButton").clicked += () =>
            {
                root.Q<Foldout>("BudgetBreakdown").value = true;
                RefreshBudgetGuidance(root);
            };
            root.Q<Foldout>("BudgetBreakdown").RegisterValueChangedCallback(_ => RefreshBudgetGuidance(root));
            void RefreshBudgetPanels(ChangeEvent<bool> evt)
            {
                // Nested foldout/toggle changes bubble to the budget foldout too.
                if (evt.target != evt.currentTarget) return;
                RefreshPanelsWithSharedSnapshot(root);
            }
            root.Q<Foldout>("CalculationDetails").RegisterValueChangedCallback(RefreshBudgetPanels);
            root.Q<Foldout>("EstimatesAndBuildDetails").RegisterValueChangedCallback(RefreshBudgetPanels);
            root.Q<Button>("AaoRemovalGuideButton").clicked += () => Application.OpenURL(
                "https://vpm.anatawa12.com/avatar-optimizer/" + (CurrentLocale == "ja" ? "ja" : "en") + "/docs/reference/remove-mesh-by-blendshape/");
            root.Q<Button>("ShapeChangerGuideButton").clicked += () => Application.OpenURL(
                "https://modular-avatar.nadena.dev/" + (CurrentLocale == "ja" ? "ja/" : "") + "docs/reference/reaction/shape-changer");
            root.schedule.Execute(() => RefreshInspectorOnPollTick(root)).Every(500);

            void ApplyProtectionPreset(AvatarProtectionLevel level)
            {
                CancelPendingOutputEdit();
                serializedObject.ApplyModifiedProperties();
                var undoLabel = level switch
                {
                    AvatarProtectionLevel.Extreme => Tr("Apply Extreme Preset"),
                    AvatarProtectionLevel.Aggressive => Tr("Apply Aggressive Preset"),
                    _ => Tr("Apply Conservative Defaults to All Meshes"),
                };
                Undo.IncrementCurrentGroup();
                var undoGroup = Undo.GetCurrentGroup();
                Undo.RecordObject(Target, undoLabel);
                List<int>? previouslyDisabled = null;
                if (level == AvatarProtectionLevel.Extreme)
                {
                    for (var i = 0; i < Target.Entries.Count; i++)
                    {
                        if (!Target.Entries[i].Enabled)
                        {
                            previouslyDisabled ??= new List<int>(1);
                            previouslyDisabled.Add(i);
                        }
                    }
                }
                var summary = AvatarProtectionPreset.Apply(Target, level);
                EditorUtility.SetDirty(Target);
                serializedObject.Update();
                if (level == AvatarProtectionLevel.Extreme && Target.AutoAdjustEnabled && previouslyDisabled != null)
                {
                    for (var i = 0; i < previouslyDisabled.Count; i++)
                    {
                        var idx = previouslyDisabled[i];
                        if (idx < Target.Entries.Count && Target.Entries[idx].Enabled && !Target.Entries[idx].Fixed)
                        {
                            RebalanceOnEntryEnabled(idx);
                        }
                    }
                }
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(undoGroup);
                reversibleEditUndoGroups.Add(undoGroup);
                Undo.IncrementCurrentGroup();
                serializedObject.Update();
                lastAppliedPreset = level;
                lastPresetSummary = summary;
                var currentSettings = CaptureAllocations().Settings;
                lastPresetSettingsSignature = currentSettings;
                cachedPresetDetectSettings = currentSettings;
                cachedActivePreset = level;
                InvalidateTriangleAnalysis();
                entriesListView.Rebuild();
                RefreshBudgetGuidance(root);
            }
            root.Q<Button>("ConservativeDefaultsButton").clicked += () => ApplyProtectionPreset(AvatarProtectionLevel.Conservative);
            root.Q<Button>("AggressiveDefaultsButton").clicked += () => ApplyProtectionPreset(AvatarProtectionLevel.Aggressive);
            root.Q<Button>("ExtremeDefaultsButton").clicked += () => ApplyProtectionPreset(AvatarProtectionLevel.Extreme);

            var allMeshesAlgorithmField = root.Q<DropdownField>("AllMeshesAlgorithmField");
            var algorithms = (MeshiaCascadingSimplificationAlgorithm[])Enum.GetValues(typeof(MeshiaCascadingSimplificationAlgorithm));
            var algorithmNames = algorithms.Select(algorithm => ObjectNames.NicifyVariableName(algorithm.ToString())).ToList();
            allMeshesAlgorithmField.choices = algorithmNames;

            void RefreshAllMeshesAlgorithm()
            {
                if (target == null) return;
                var entries = Target.Entries;
                allMeshesAlgorithmField.SetEnabled(entries.Count > 0);
                var algorithmIndex = entries.Count > 0 ? Array.IndexOf(algorithms, entries[0].Algorithm) : -1;
                var sameAlgorithm = algorithmIndex >= 0 && entries.All(entry => entry.Algorithm == algorithms[algorithmIndex]);
                allMeshesAlgorithmField.SetValueWithoutNotify(entries.Count == 0
                    ? "No meshes"
                    : sameAlgorithm ? algorithmNames[algorithmIndex] : "Mixed");
            }

            allMeshesAlgorithmField.RegisterValueChangedCallback(changeEvent =>
            {
                if (changeEvent.target != allMeshesAlgorithmField) return;
                var algorithmIndex = algorithmNames.IndexOf(changeEvent.newValue);
                if (algorithmIndex < 0)
                {
                    return;
                }

                CancelPendingOutputEdit();
                serializedObject.Update();
                Undo.SetCurrentGroupName(Tr("Change algorithm for all meshes"));
                var selectedAlgorithm = algorithms[algorithmIndex];
                for (var index = 0; index < EntriesProperty.arraySize; index++)
                {
                    var entryProp = EntriesProperty.GetArrayElementAtIndex(index);
                    entryProp
                        .FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.Algorithm))
                        .intValue = (int)selectedAlgorithm;
                    if (selectedAlgorithm != MeshiaCascadingSimplificationAlgorithm.FaQem)
                    {
                        entryProp
                            .FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.AllowBelowProtectionFloor))
                            .boolValue = false;
                        var backupHasProp = entryProp.FindPropertyRelative(
                            nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.ProtectionCycleBackup) + "." +
                            nameof(ProtectionCycleBackupState.HasBackup));
                        if (backupHasProp != null) backupHasProp.boolValue = false;
                    }
                }
                serializedObject.ApplyModifiedProperties();
                InvalidateTriangleAnalysis();
                entriesListView.RefreshItems();
                RefreshAllMeshesAlgorithm();
            });
            root.TrackSerializedObjectValue(serializedObject, _ => RefreshAllMeshesAlgorithm());
            RefreshAllMeshesAlgorithm();

            attachedToRootWarning.style.display = Target.transform.parent == null ? DisplayStyle.Flex : DisplayStyle.None;

            var observedSettings = EditorJsonUtility.ToJson(Target);
            root.RegisterCallback<SerializedPropertyChangeEvent>(changeEvent =>
            {
                if (target == null) return;
                // PropertyField forwards label changes from nested drawers as property
                // notifications too. Only changed data makes a measured build stale.
                var currentSettings = EditorJsonUtility.ToJson(Target);
                if (currentSettings == observedSettings) return;
                observedSettings = currentSettings;
                var path = changeEvent.changedProperty.propertyPath;
                if (path == nameof(MeshiaCascadingAvatarMeshSimplifier.AutoAdjustEnabled)) return;
                if (path.EndsWith("TargetTriangleCount", StringComparison.Ordinal) ||
                    path == nameof(MeshiaCascadingAvatarMeshSimplifier.BuildTriangleReserve))
                {
                    InvalidateTriangleAnalysisRevisionOnly();
                }
                else
                {
                    InvalidateTriangleAnalysis();
                }
            });

            targetTriangleCountField.RegisterValueChangedCallback(changeEvent =>
            {
                if (changeEvent.target != targetTriangleCountField || target == null) return;
                var clamped = Math.Max(0, changeEvent.newValue);
                if (clamped != changeEvent.newValue)
                {
                    targetTriangleCountField.SetValueWithoutNotify(clamped);
                }
                if (!TargetTriangleCountPresetValueToName.TryGetValue(clamped, out var name))
                {
                    name = "Custom";
                }
                targetTriangleCountPresetDropdownField.SetValueWithoutNotify(name);
                // Calibration at another budget is not valid here. Commit the field
                // once (Enter/focus loss), rather than redistributing while typing.
                if (clamped != observedBudget)
                {
                    CancelPendingOutputEdit();
                    observedBudget = clamped;
                    TargetTriangleCountProperty.intValue = clamped;
                    serializedObject.FindProperty(nameof(MeshiaCascadingAvatarMeshSimplifier.BuildTriangleReserve)).intValue = 0;
                    serializedObject.ApplyModifiedProperties();
                    failedEstimate = string.Empty;
                    if (AutoAdjustEnabledProperty.boolValue)
                    {
                        AdjustQuality();
                        serializedObject.ApplyModifiedProperties();
                    }
                }
            });

            targetTriangleCountPresetDropdownField.choices = TargetTriangleCountPresetNameToValue.Keys.ToList();
            targetTriangleCountPresetDropdownField.RegisterValueChangedCallback(changeEvent =>
            {
                if (changeEvent.target != targetTriangleCountPresetDropdownField) return;
                if (TargetTriangleCountPresetNameToValue.TryGetValue(changeEvent.newValue, out var value))
                {
                    TargetTriangleCountProperty.intValue = value;
                    serializedObject.ApplyModifiedProperties();
                }
            });

            adjustButton.clicked += () =>
            {
                CancelPendingOutputEdit();
                AdjustQuality();
                serializedObject.ApplyModifiedProperties();
            };

            autoAdjustEnabledToggle.SetValueWithoutNotify(AutoAdjustEnabledProperty.boolValue);
            autoAdjustEnabledToggle.RegisterValueChangedCallback(changeEvent =>
            {
                if (changeEvent.target != autoAdjustEnabledToggle || target == null) return;
                if (changeEvent.newValue == observedAutoAdjust) return;
                observedAutoAdjust = changeEvent.newValue;
                if (AutoAdjustEnabledProperty.boolValue)
                {
                    AdjustQuality();
                    serializedObject.ApplyModifiedProperties();
                }
            });

            analyzeNdmfBuildButton.clicked += () =>
            {
                AnalyzeNdmfBuild(analyzeNdmfBuildButton);
                RefreshPanelsWithSharedSnapshot(root);
            };
            void RemoveInvalidEntries()
            {
                var target = Target;
                var entries = target.Entries;
                var removedAny = false;

                Undo.IncrementCurrentGroup();
                var undoGroup = Undo.GetCurrentGroup();
                Undo.RecordObject(target, Tr("Remove Invalid Entries"));
                for (int i = 0; i < entries.Count;)
                {
                    var entry = entries[i];
                    if (entry.IsValid(target))
                    {
                        i++;
                    }
                    else
                    {
                        entries.RemoveAt(i);
                        removedAny = true;
                    }
                }
                if (!removedAny)
                {
                    Undo.CollapseUndoOperations(undoGroup);
                    RefreshInvalidEntriesRow(root);
                    return;
                }
                EditorUtility.SetDirty(target);
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(undoGroup);
                reversibleEditUndoGroups.Add(undoGroup);
                Undo.IncrementCurrentGroup();
                InvalidateStructuralEditorState(clearExpanded: true);
                serializedObject.Update();
                entriesListView.Rebuild();
                RefreshBudgetGuidance(root);
            }
            removeInvalidEntriesButton.clicked += RemoveInvalidEntries;
            if (inlineRemoveInvalidEntriesButton != null)
            {
                inlineRemoveInvalidEntriesButton.clicked += RemoveInvalidEntries;
            }
            resetButton.clicked += () =>
            {
                CancelPendingOutputEdit();
                serializedObject.ApplyModifiedProperties();
                var resetContext = AvatarProtectionPreset.CreateContext(Target);
                var resetTargetTriangleCount = Target.TargetTriangleCount;

                Undo.IncrementCurrentGroup();
                var undoGroup = Undo.GetCurrentGroup();
                Undo.RecordObject(Target, Tr("Reset"));
                Target.BuildTriangleReserve = 0;
                foreach (var entry in Target.Entries)
                {
                    var renderer = entry.GetTargetRenderer(Target);
                    entry.Enabled = MeshiaCascadingAvatarMeshSimplifierRendererEntry.IsEnabledByDefault(renderer);
                    entry.Fixed = false;
                    entry.AllowBelowProtectionFloor = false;
                    entry.ProtectionCycleBackup = default;
                }
                foreach (var entry in Target.Entries)
                {
                    if (entry.IsValid(Target))
                        AvatarProtectionPreset.ApplyInitialFaceConfiguration(resetContext, Target, entry);
                }
                AvatarProtectionPreset.Apply(Target, AvatarProtectionLevel.Aggressive);

                var resetSnapshot = CaptureAllocations();
                var originalTriangleCount = 0;
                var excludedTriangleCount = 0;
                var availableByEntry = new int[Target.Entries.Count];
                var validByEntry = new bool[Target.Entries.Count];
                var protectedFloorByEntry = new int[Target.Entries.Count];
                for (var i = 0; i < Target.Entries.Count; i++)
                {
                    var entry = Target.Entries[i];
                    if (!entry.IsValid(Target)) continue;
                    if (!entry.Enabled)
                    {
                        if (!TryGetOriginalTriangleCount(entry, false, out var rawTriangles))
                            continue;
                        validByEntry[i] = true;
                        availableByEntry[i] = rawTriangles;
                        originalTriangleCount += rawTriangles;
                        excludedTriangleCount += rawTriangles;
                    }
                    else
                    {
                        if (!TryGetEffectiveSourceTriangleCount(i, resetSnapshot, out var triangles, out var effectiveSourceMesh, out var effectiveSubMeshCounts, verifyContentFingerprint: true))
                            continue;
                        validByEntry[i] = true;
                        availableByEntry[i] = triangles;
                        originalTriangleCount += triangles;
                        var maskedFloor = EstimateMaterialSlotMaskedTriangles(
                            entry, entry.GetTargetRenderer(Target), triangles, effectiveSourceMesh, effectiveSubMeshCounts);
                        protectedFloorByEntry[i] = maskedFloor;
                        excludedTriangleCount += maskedFloor;
                    }
                }
                var adjustableTriangleCount = Math.Max(0, originalTriangleCount - excludedTriangleCount);
                var quality = adjustableTriangleCount > 0
                    ? Mathf.Clamp01((resetTargetTriangleCount - excludedTriangleCount) / (float)adjustableTriangleCount)
                    : 1f;
                for (var i = 0; i < Target.Entries.Count; i++)
                {
                    if (!validByEntry[i]) continue;
                    var entry = Target.Entries[i];
                    var entryOriginal = availableByEntry[i];
                    if (entry.Enabled)
                    {
                        var floor = protectedFloorByEntry[i];
                        var reducible = Math.Max(0, entryOriginal - floor);
                        entry.TargetTriangleCount = Mathf.Clamp(floor + (int)(reducible * quality), floor, entryOriginal);
                    }
                    else
                    {
                        entry.TargetTriangleCount = entryOriginal;
                    }
                }
                EditorUtility.SetDirty(Target);
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(undoGroup);
                reversibleEditUndoGroups.Add(undoGroup);
                Undo.IncrementCurrentGroup();
                serializedObject.Update();

                var analysisKey = GetBuildAnalysisResultKey(Target);
                BuildAnalysisCache.Remove(analysisKey);
                SessionState.EraseString(analysisKey);
                DisposeOnDemandMeshes();
                if (measuredMeshes != retainedStartingMeshes) measuredMeshes?.Dispose();
                measuredMeshes = null;
                lastAnalysisReduction = 0;
                lastAnalysisRunMessage = string.Empty;
                lastNoCapacityDiagnostic = default;
                failedEstimate = string.Empty;
                lastAppliedPreset = null;
                lastPresetSummary = null;
                lastPresetSettingsSignature = string.Empty;
                cachedPresetDetectSettings = string.Empty;
                cachedActivePreset = null;
                InvalidateTriangleAnalysis();
                entriesListView.Rebuild();
                RefreshBudgetGuidance(root);
            };

            ConfigureEntriesListView(root, entriesListView);

            ndmfPreviewToggle.SetValueWithoutNotify(MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.Value);
            ndmfPreviewToggle.RegisterValueChangedCallback(changeEvent =>
            {
                if (changeEvent.target == ndmfPreviewToggle)
                {
                    MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.Value = changeEvent.newValue;
                }
            });

            Action<bool> onNdmfPreviewEnabledChanged = null!;
            onNdmfPreviewEnabledChanged = newValue =>
            {
                ndmfPreviewToggle.SetValueWithoutNotify(newValue);
                // NDMF's PublishedValue<T>.OnChange is one-shot (cleared before invocation);
                // re-subscribe while attached so repeated external toggles keep the UI in sync.
                if (ndmfPreviewToggle.panel != null)
                {
                    MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.OnChange -= onNdmfPreviewEnabledChanged;
                    MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.OnChange += onNdmfPreviewEnabledChanged;
                }
            };
            void SubscribePreviewToggle()
            {
                MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.OnChange -= onNdmfPreviewEnabledChanged;
                MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.OnChange += onNdmfPreviewEnabledChanged;
                ndmfPreviewToggle.SetValueWithoutNotify(MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.Value);
            }
            ndmfPreviewToggle.RegisterCallback<AttachToPanelEvent>(_ => SubscribePreviewToggle());
            ndmfPreviewToggle.RegisterCallback<DetachFromPanelEvent>(_ =>
                MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.OnChange -= onNdmfPreviewEnabledChanged);
            if (ndmfPreviewToggle.panel != null) SubscribePreviewToggle();

            IVisualElementScheduledItem? scheduledUvPreviewRefresh = null;
            root.TrackSerializedObjectValue(serializedObject, _ =>
            {
                if (this == null || target == null) return;
                ReconcileEntryStructureIfChanged();
                RefreshEntryRows(root);
                RefreshBudgetGuidance(root);
                if (MeshUvPreviewWindow.HasOpenWindow())
                {
                    scheduledUvPreviewRefresh?.Pause();
                    scheduledUvPreviewRefresh = root.schedule.Execute(RefreshOpenUvPreview).StartingIn(150);
                }
            });

            LocalizationProvider.Bind(root, () =>
            {
                if (this == null || target == null) return;
                hasLastIdlePollHash = false;
                RefreshPanelsWithSharedSnapshot(root);
                RefreshAllMeshesAlgorithm();
                targetTriangleCountPresetDropdownField.SetValueWithoutNotify(
                    TargetTriangleCountPresetValueToName.TryGetValue(TargetTriangleCountProperty.intValue, out var preset)
                        ? preset : "Custom");
                Repaint();
            });
            return root;
        }

        private static Dictionary<string, int> TargetTriangleCountPresetNameToValue { get; } = new()
        {
            ["PC-Poor-Medium-Good"] = 70000,
            ["PC-Excellent"] = 32000,
            ["Mobile-Poor"] = 20000,
            ["Mobile-Medium"] = 15000,
            ["Mobile-Good"] = 10000,
            ["Mobile-Excellent"] = 7500,
        };

        private static Dictionary<int, string> TargetTriangleCountPresetValueToName { get; } =
            TargetTriangleCountPresetNameToValue.ToDictionary(keyValue => keyValue.Value, keyValue => keyValue.Key);
    }
}

#endif
