#nullable enable
#if ENABLE_MODULAR_AVATAR

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using Meshia.MeshSimplification.Editor;
using Meshia.MeshSimplification.Editor.Localization;
using static Meshia.MeshSimplification.Editor.Localization.LocalizationProvider;
using Meshia.MeshSimplification.Ndmf.Editor.Preview;
using UnityEngine.UIElements;
using UnityEditor.UIElements;

namespace Meshia.MeshSimplification.Ndmf.Editor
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
            "Meshia.MeshSimplification.CascadingTriangleAnalysis.Revision";
        private const string AnalysisResultSessionKeyPrefix =
            "Meshia.MeshSimplification.CascadingTriangleAnalysis.Result.";

        private static readonly Dictionary<string, BuildAnalysisResult> BuildAnalysisCache = new();
        private static readonly Dictionary<(int instanceId, int sceneHandle), string> BuildAnalysisKeyCache = new();
        private MeasuredMeshSet? measuredMeshes;
        private MeasuredMeshSet? retainedStartingMeshes;
        private readonly Dictionary<int, (string entrySettings, int externalRevision, MeasuredMeshResponse response)> onDemandMeshes = new();
        private int[]? fitStartingTargets;
        private int[]? fitStartingOutputs;
        private readonly Dictionary<int, int> fitCutBudgetReferences = new();
        private static int meshInputRevision;
        private static int externalInputRevision;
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
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved -= OnSceneSaved;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved += OnSceneSaved;
        }

        private static void OnProjectChanged()
        {
            BuildAnalysisKeyCache.Clear();
            InvalidateMeshInputs();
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
            if (pendingOutputIndex >= 0 && !CanRequestPreviewOutput(pendingOutputIndex) &&
                !TryGetExistingEditableMesh(pendingOutputIndex, CaptureAllocations(), out _) &&
                !CanCreateOnDemandMesh(pendingOutputIndex))
            {
                outputEditSerial++;
                pendingOutputIndex = -1;
            }
            RefreshPreviewShortfalls(inspectorRoot);
            RefreshBudgetGuidance(inspectorRoot);
        }

        private void RefreshAfterUndoRedo()
        {
            // An async drag request must never reapply itself after Undo, even if
            // a later Redo happens to restore the same starting allocation.
            outputEditSerial++;
            pendingOutputIndex = -1;
            outputFeedbackIndex = -1;
            failedEstimate = string.Empty;
            if (this == null || target == null) return;
            serializedObject.Update();
            observedBudget = Target.TargetTriangleCount;
            observedAutoAdjust = Target.AutoAdjustEnabled;
            if (inspectorRoot?.panel == null) return;
            RefreshEntryRows(inspectorRoot);
            RefreshBudgetGuidance(inspectorRoot);
        }

        private void OnDisable()
        {
            undoRedoApplied -= RefreshAfterUndoRedo;
            externalVisibilityChanged -= RefreshAfterExternalVisibilityChange;
            inspectorRoot = null;
            outputEditSerial++;
            pendingOutputIndex = -1;
            DisposeOnDemandMeshes();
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

        private bool HasCurrentBuildMesh(int index, out MeasuredMeshResponse mesh)
        {
            mesh = null!;
            return measuredMeshes != null &&
                measuredMeshes.ExternalInputRevision == externalInputRevision &&
                measuredMeshes.Meshes.TryGetValue(index, out mesh);
        }

        private bool IsBuildEntryUnchanged(int index, AllocationSnapshot current)
            => measuredMeshes != null &&
               index >= 0 &&
               index < measuredMeshes.EntrySettings.Length &&
               index < current.EntrySettings.Length &&
               measuredMeshes.EntrySettings[index] == current.EntrySettings[index];

        private bool TryGetCachedOnDemandMesh(int index, AllocationSnapshot current, out MeasuredMeshResponse mesh)
        {
            mesh = null!;
            if (index < 0 || index >= current.EntrySettings.Length) return false;
            if (!onDemandMeshes.TryGetValue(index, out var cached)) return false;
            if (cached.externalRevision != externalInputRevision || cached.entrySettings != current.EntrySettings[index])
            {
                cached.response.Dispose();
                onDemandMeshes.Remove(index);
                return false;
            }
            mesh = cached.response;
            return true;
        }

        private bool CanRequestPreviewOutput(int index) => index >= 0 && index < Target.Entries.Count &&
            Target.gameObject.activeInHierarchy && Target.Entries[index].Enabled &&
            Target.Entries[index].Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem &&
            MeshiaCascadingAvatarMeshSimplifierPreview.IsEnabled() &&
            Target.Entries[index].GetTargetRenderer(Target) is { } renderer &&
            renderer.gameObject.activeInHierarchy && renderer.enabled &&
            !RendererUtility.IsEditorOnlyInHierarchy(renderer.gameObject) &&
            RendererUtility.GetMesh(renderer) is { } mesh && mesh.GetTriangleCount() > 0;

        private bool CanCreateOnDemandMesh(int index) => !CanRequestPreviewOutput(index) &&
            index >= 0 && index < Target.Entries.Count && Target.Entries[index].Enabled &&
            HasCurrentBuildMesh(index, out _) &&
            Target.Entries[index].GetTargetRenderer(Target) is { } renderer && RendererUtility.GetMesh(renderer) != null;

        private bool TryGetExistingEditableMesh(int index, AllocationSnapshot current, out MeasuredMeshResponse mesh)
        {
            if (HasMeasuredInputs(current.Settings) && measuredMeshes!.Meshes.TryGetValue(index, out mesh)) return true;
            if (MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(Target, index, out mesh)) return true;
            if (HasCurrentBuildMesh(index, out var buildMesh) && IsBuildEntryUnchanged(index, current))
            {
                mesh = buildMesh;
                return true;
            }
            if (!CanRequestPreviewOutput(index) && HasCurrentBuildMesh(index, out _) &&
                TryGetCachedOnDemandMesh(index, current, out mesh))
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

        [MenuItem("GameObject/Meshia Mesh Simplification/Meshia Cascading Avatar Mesh Simplifier", false, 0)]
        static void AddCascadingAvatarMeshSimplifier()
        {
            var go = new GameObject("Meshia Cascading Avatar Mesh Simplifier");
            var component = go.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            if (Selection.activeGameObject != null)
            {
                go.transform.SetParent(Selection.activeGameObject.transform, false);
                try
                {
                    if (component.RefreshEntriesIfNeeded(null))
                    {
                        AvatarProtectionPreset.Apply(component, AvatarProtectionLevel.Aggressive);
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
            }
        }

        private void RefreshEntries()
        {
            if (Target.transform.parent == null)
            {
                return;
            }
            try
            {
                var beforeCount = Target.Entries.Count;
                var activePreset = beforeCount > 0 ? AvatarProtectionPreset.DetectActiveLevel(Target, lastAppliedPreset) : null;
                if (Target.RefreshEntriesIfNeeded(() =>
                    {
                        Undo.IncrementCurrentGroup();
                        Undo.RecordObject(Target, Tr("Get entries"));
                    }))
                {
                    var presetToApply = activePreset ?? AvatarProtectionLevel.Aggressive;
                    var context = AvatarProtectionPreset.CreateContext(Target);
                    for (var i = beforeCount; i < Target.Entries.Count; i++)
                    {
                        AvatarProtectionPreset.ApplyToEntry(context, Target, Target.Entries[i], presetToApply);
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

        public override VisualElement CreateInspectorGUI()
        {
            if (editorVisualTreeAsset == null)
            {
                editorVisualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(
                    AssetDatabase.GUIDToAssetPath("3152adf210475e149955bf3e826b403d"));
            }
            if (entryEditorVisualTreeAsset == null)
            {
                entryEditorVisualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(
                    AssetDatabase.GUIDToAssetPath("89f639b7d364db64283afa25c01d1ae3"));
            }
            if (brandLogoTexture == null)
            {
                brandLogoTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(
                    AssetDatabase.GUIDToAssetPath("15e0baabf04bc2b4d8542fe4289b423e"));
            }
            if (brandLogoTexture == null)
            {
                brandLogoTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(
                    "Packages/io.github.drcain1.meshia.mesh-simplification/Ndmf/Editor/MeshiaKaiLogo.png");
            }
            if (editorVisualTreeAsset == null || entryEditorVisualTreeAsset == null)
            {
                return new HelpBox(Tr("Meshia cascading inspector UI assets could not be loaded."), HelpBoxMessageType.Error);
            }

            VisualElement root = new();
            inspectorRoot = root;
            editorVisualTreeAsset.CloneTree(root);
            root.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                estimateScheduled = false;
                outputEditScheduled = false;
                outputEditSerial++;
                pendingOutputIndex = -1;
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
                RefreshPreviewShortfalls(root);
                RefreshBudgetGuidance(root);
            }
            root.Q<Foldout>("CalculationDetails").RegisterValueChangedCallback(RefreshBudgetPanels);
            root.Q<Foldout>("EstimatesAndBuildDetails").RegisterValueChangedCallback(RefreshBudgetPanels);
            root.Q<Button>("AaoRemovalGuideButton").clicked += () => Application.OpenURL(
                "https://vpm.anatawa12.com/avatar-optimizer/" + (CurrentLocale == "ja" ? "ja" : "en") + "/docs/reference/remove-mesh-by-blendshape/");
            root.Q<Button>("ShapeChangerGuideButton").clicked += () => Application.OpenURL(
                "https://modular-avatar.nadena.dev/" + (CurrentLocale == "ja" ? "ja/" : "") + "docs/reference/reaction/shape-changer");
            root.schedule.Execute(() =>
            {
                if (this == null || target == null || root.panel == null) return;
                RefreshPreviewShortfalls(root);
                RefreshBudgetGuidance(root);
            }).Every(500);

            void ApplyProtectionPreset(AvatarProtectionLevel level)
            {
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
                var summary = AvatarProtectionPreset.Apply(Target, level);
                EditorUtility.SetDirty(Target);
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

                serializedObject.Update();
                Undo.SetCurrentGroupName(Tr("Change algorithm for all meshes"));
                for (var index = 0; index < EntriesProperty.arraySize; index++)
                {
                    EntriesProperty.GetArrayElementAtIndex(index)
                        .FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.Algorithm))
                        .intValue = (int)algorithms[algorithmIndex];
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
                RefreshPreviewShortfalls(root);
                RefreshBudgetGuidance(root);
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
                expandedEntries.Clear();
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
                serializedObject.ApplyModifiedProperties();
                var originalTriangleCount = GetTotalOriginalTriangleCount();
                var resetTargetTriangleCount = Target.TargetTriangleCount;
                var excludedTriangleCount = 0;
                foreach (var entry in Target.Entries)
                {
                    var renderer = entry.GetTargetRenderer(Target);
                    if (renderer != null && entry.IsValid(Target) &&
                        !MeshiaCascadingAvatarMeshSimplifierRendererEntry.IsEnabledByDefault(renderer) &&
                        TryGetOriginalTriangleCount(entry, false, out var triangles))
                        excludedTriangleCount += triangles;
                }
                var adjustableTriangleCount = originalTriangleCount - excludedTriangleCount;
                var quality = adjustableTriangleCount > 0
                    ? Mathf.Clamp01((resetTargetTriangleCount - excludedTriangleCount) / (float)adjustableTriangleCount)
                    : 1f;

                Undo.IncrementCurrentGroup();
                var undoGroup = Undo.GetCurrentGroup();
                Undo.RecordObject(Target, Tr("Reset"));
                Target.BuildTriangleReserve = 0;
                foreach (var entry in Target.Entries)
                {
                    var renderer = entry.GetTargetRenderer(Target);
                    entry.Enabled = MeshiaCascadingAvatarMeshSimplifierRendererEntry.IsEnabledByDefault(renderer);
                    entry.Fixed = false;
                    if (entry.IsValid(Target) && entry.Enabled && TryGetOriginalTriangleCount(entry, false, out var entryOriginal))
                        entry.TargetTriangleCount = Mathf.Clamp((int)(entryOriginal * quality), 0, entryOriginal);
                }
                AvatarProtectionPreset.Apply(Target, AvatarProtectionLevel.Aggressive);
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
                RefreshPreviewShortfalls(root);
                RefreshBudgetGuidance(root);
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
