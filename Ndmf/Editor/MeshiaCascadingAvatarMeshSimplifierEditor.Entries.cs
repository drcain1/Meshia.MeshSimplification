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
using nadena.dev.ndmf.runtime;
using UnityEngine.UIElements;
using UnityEditor.UIElements;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    internal partial class MeshiaCascadingAvatarMeshSimplifierEditor
    {
        private void ConfigureEntriesListView(VisualElement root, ListView entriesListView)
        {
            entriesListView.itemIndexChanged += (_, _) =>
            {
                DecimationMaskDrawer.CloseActiveBonePickers();
                HumanoidBoneMaskPickerWindow.CloseActive();
                if (this == null || target == null) return;
                serializedObject.Update();
                InvalidateStructuralEditorState(clearExpanded: true);
                RefreshEntryRows(root);
                RefreshBudgetGuidance(root);
            };

            entriesListView.bindItem = (itemElement, index) =>
            {
                if (target == null || index < 0 || index >= Target.Entries.Count) return;
                var entry = Target.Entries[index];
                var entryProperty = EntriesProperty.GetArrayElementAtIndex(index);
                var itemRoot = (TemplateContainer)itemElement;
                var algorithmField = itemRoot.Q<DropdownField>("AlgorithmField");
                var targetObjectField = itemRoot.Q<ObjectField>("TargetObjectField");
                var targetPathField = itemRoot.Q<TextField>("TargetPathField");
                var optionsToggle = itemRoot.Q<Toggle>("OptionsToggle");
                var previewUvsButton = itemRoot.Q<Button>("PreviewUvsButton");

                bindingEntryItem = true;
                try
                {
                    itemRoot.BindProperty(entryProperty);
                    var protectedAreasField = itemRoot.Q<PropertyField>("ProtectedAreasField");
                    DecimationMaskDrawer.BindProtectedAreasDefaults(protectedAreasField, () =>
                    {
                        if (this == null || target == null || itemRoot.userData is not int itemIndex) return null;
                        serializedObject.Update();
                        if (itemIndex < 0 || itemIndex >= EntriesProperty.arraySize) return null;
                        return EntriesProperty.GetArrayElementAtIndex(itemIndex)
                            .FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.ProtectedAreas));
                    });
                    LocalizationProvider.BindEnum(algorithmField,
                        entryProperty.FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.Algorithm)));
                    itemRoot.userData = index;
                    RefreshAllocationFields(itemRoot);

                    var expanded = expandedEntries.Contains(index);
                    if (pendingBudgetEntry == index)
                    {
                        pendingBudgetEntry = -1;
                        expanded = true;
                        expandedEntries.Add(index);
                    }
                    optionsToggle.SetValueWithoutNotify(expanded);
                    ApplyEntryExpansionVisibility(itemRoot, expanded);

                    var targetRenderer = entry.GetTargetRenderer(Target);
                    if (targetRenderer != null)
                    {
                        targetObjectField.style.display = DisplayStyle.Flex;
                        targetObjectField.SetValueWithoutNotify(targetRenderer);
                        targetObjectField.EnableInClassList("editor-only", RendererUtility.IsEditorOnlyInHierarchy(targetRenderer.gameObject));

                        targetPathField.style.display = DisplayStyle.None;
                        previewUvsButton.SetEnabled(entry.Enabled && RendererUtility.GetMesh(targetRenderer) != null);
                    }
                    else
                    {
                        targetPathField.style.display = DisplayStyle.Flex;
                        targetPathField.SetValueWithoutNotify(entry.RendererObjectReference.referencePath);
                        targetObjectField.style.display = DisplayStyle.None;
                        previewUvsButton.SetEnabled(false);
                    }

                    RefreshJointBoneSelection(itemRoot);
                    RefreshBorderEdgeBoneSelection(itemRoot);
                }
                finally
                {
                    bindingEntryItem = false;
                }
            };

            entriesListView.makeItem = () =>
            {
                var itemRoot = entryEditorVisualTreeAsset.CloneTree();
                var enabledToggle = itemRoot.Q<Toggle>("EnabledToggle");
                var targetObjectField = itemRoot.Q<ObjectField>("TargetObjectField");
                var targetTriangleCountSlider = itemRoot.Q<SliderInt>("TargetTriangleCountSlider");
                var targetTriangleCountField = itemRoot.Q<IntegerField>("TargetTriangleCountField");
                targetTriangleCountField.isDelayed = true;
                var triangleCountDivider = itemRoot.Q<Label>("TriangleCountDivider");
                var outputSlot = itemRoot.Q<VisualElement>("OutputStatusSlot");
                outputSlot.RegisterCallback<ClickEvent>(evt =>
                {
                    if (target == null || itemRoot.userData is not int i || i < 0 || i >= Target.Entries.Count || !Target.Entries[i].Enabled) return;
                    UnityEditor.PopupWindow.Show(outputSlot.worldBound, new MeshOutputPopup(this, i, root));
                    evt.StopPropagation();
                });
                var optionsToggle = itemRoot.Q<Toggle>("OptionsToggle");
                var deformationToggle = itemRoot.Q<Toggle>("DeformationProtectionToggle");
                deformationToggle.Q("unity-checkmark").style.backgroundImage =
                    new StyleBackground((Texture2D)EditorGUIUtility.IconContent("Avatar Icon").image);
                deformationToggle.RegisterValueChangedCallback(evt =>
                {
                    if (evt.target != deformationToggle || target == null || itemRoot.userData is not int itemIndex ||
                        itemIndex < 0 || itemIndex >= Target.Entries.Count) return;
                    CycleMeshProtection(itemIndex);
                    UpdateAlgorithmOptionAvailability(itemRoot);
                    RefreshDeformationProtection(itemRoot);
                });
                var algorithmField = itemRoot.Q<DropdownField>("AlgorithmField");
                var optionsField = itemRoot.Q<PropertyField>("OptionsField");
                var previewUvsButton = itemRoot.Q<Button>("PreviewUvsButton");
                HelpBox blenderOptionsHelpBox = new(
                    "Blender Decimate supports skinning protection. Meshia-specific geometry options are not used.",
                    HelpBoxMessageType.Info)
                {
                    name = "BlenderOptionsHelpBox",
                };
                blenderOptionsHelpBox.style.display = DisplayStyle.None;
                optionsField.parent.Insert(optionsField.parent.IndexOf(optionsField), blenderOptionsHelpBox);
                HelpBox uvLoopDissolveHelpBox = new(
                    "Reconstructs conservative quad loops, protects UV seams and boundaries, then uses Blender Decimate to reach the remaining target. Meshia options are not used.",
                    HelpBoxMessageType.Info)
                {
                    name = "UvLoopDissolveHelpBox",
                };
                uvLoopDissolveHelpBox.style.display = DisplayStyle.None;
                optionsField.parent.Insert(optionsField.parent.IndexOf(optionsField), uvLoopDissolveHelpBox);
                HelpBox faQemHelpBox = new(
                    "FA-QEM simplifies geometry while retaining the existing UV layout, materials, and textures.",
                    HelpBoxMessageType.Info)
                {
                    name = "FaQemHelpBox",
                };
                faQemHelpBox.style.display = DisplayStyle.None;
                optionsField.parent.Insert(optionsField.parent.IndexOf(optionsField), faQemHelpBox);
                enabledToggle.RegisterValueChangedCallback(changeEvent =>
                {
                    if (changeEvent.target != enabledToggle || target == null) return;
                    var enabled = changeEvent.newValue;

                    targetTriangleCountSlider.visible = enabled;
                    targetTriangleCountField.visible = enabled;
                    triangleCountDivider.visible = enabled;
                    var hasValidIndex = itemRoot.userData is int itemIndex &&
                        itemIndex >= 0 && itemIndex < Target.Entries.Count;
                    var canPreviewUvs = enabled && hasValidIndex &&
                        Target.Entries[(int)itemRoot.userData].GetTargetRenderer(Target) is { } renderer &&
                        RendererUtility.GetMesh(renderer) != null;
                    previewUvsButton.SetEnabled(canPreviewUvs);

                    if (!bindingEntryItem && hasValidIndex)
                    {
                        var idx = (int)itemRoot.userData;
                        var enabledProp = EntriesProperty.GetArrayElementAtIndex(idx)
                            .FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.Enabled));
                        if (enabledProp != null && enabledProp.boolValue != enabled)
                        {
                            enabledProp.boolValue = enabled;
                            serializedObject.ApplyModifiedProperties();
                        }
                        if (AutoAdjustEnabledProperty.boolValue)
                        {
                            if (enabled && !Target.Entries[idx].Fixed)
                                RebalanceOnEntryEnabled(idx);
                            else
                                AdjustQuality();
                            serializedObject.ApplyModifiedProperties();
                        }
                        UpdateAlgorithmOptionAvailability(itemRoot);
                        RefreshAllocationFields(itemRoot);
                    }
                });

                if (itemRoot.Q<Button>("ProtectFaceSlotsButton") is { } protectFaceSlotsButton)
                {
                    protectFaceSlotsButton.clicked += () =>
                    {
                        if (target == null || itemRoot.userData is not int idx ||
                            idx < 0 || idx >= Target.Entries.Count) return;
                        serializedObject.ApplyModifiedProperties();
                        var entry = Target.Entries[idx];
                        var renderer = entry.GetTargetRenderer(Target);
                        if (renderer == null) return;
                        var roleContext = AvatarProtectionPreset.CreateContext(Target);
                        var analysis = FaceSubmeshDetector.Analyze(roleContext, renderer);
                        if (!analysis.IsMixedMesh || FaceSubmeshDetector.AreAllFaceSubmeshesProtected(entry, in analysis))
                            return;

                        CancelPendingOutputEdit();
                        Undo.IncrementCurrentGroup();
                        var undoGroup = Undo.GetCurrentGroup();
                        Undo.RecordObject(Target, Tr("Protect face material slots"));
                        FaceSubmeshDetector.ApplyFaceMaterialSlotProtection(entry, analysis.FaceSubmeshIndices);
                        if (FaceSubmeshDetector.AreAllFaceSubmeshesProtected(entry, in analysis))
                        {
                            var faQem = entry.Options.FaQem.Effective;
                            if (faQem.PreserveFacialBlendShapes)
                            {
                                faQem.PreserveFacialBlendShapes = false;
                                entry.Options.FaQem = faQem;
                            }
                        }
                        EditorUtility.SetDirty(Target);
                        Undo.FlushUndoRecordObjects();
                        Undo.CollapseUndoOperations(undoGroup);
                        reversibleEditUndoGroups.Add(undoGroup);
                        Undo.IncrementCurrentGroup();
                        serializedObject.Update();
                        inspectorStateVersion++;
                        InvalidateComponentSettingsOnly();
                        InvalidateTriangleAnalysis();
                        UpdateAlgorithmOptionAvailability(itemRoot);
                        RefreshBudgetGuidance(root);
                    };
                }

                targetObjectField.SetEnabled(false);

                void ChangeAllocation(int value)
                {
                    if (target == null || itemRoot.userData is not int itemIndex || itemIndex < 0 ||
                        itemIndex >= Target.Entries.Count) return;
                    QueueOutputEdit(root, itemIndex, value);
                }
                targetTriangleCountSlider.RegisterValueChangedCallback(evt =>
                {
                    if (evt.target == targetTriangleCountSlider) ChangeAllocation(evt.newValue);
                });
                targetTriangleCountField.RegisterValueChangedCallback(evt =>
                {
                    if (evt.target == targetTriangleCountField) ChangeAllocation(evt.newValue);
                });

                optionsToggle.RegisterValueChangedCallback(changeEvent =>
                {
                    if (changeEvent.target != optionsToggle) return;
                    if (itemRoot.userData is int itemIndex && itemIndex >= 0)
                    {
                        if (changeEvent.newValue) expandedEntries.Add(itemIndex);
                        else expandedEntries.Remove(itemIndex);
                    }
                    ApplyEntryExpansionVisibility(itemRoot, changeEvent.newValue);
                });

                previewUvsButton.clicked += () => PreviewUvs(itemRoot);

                algorithmField.RegisterValueChangedCallback(evt =>
                {
                    if (evt.target != algorithmField) return;
                    if (target != null && !bindingEntryItem &&
                        itemRoot.userData is int itemIndex && itemIndex >= 0 && itemIndex < Target.Entries.Count)
                    {
                        serializedObject.Update();
                        var entryProp = EntriesProperty.GetArrayElementAtIndex(itemIndex);
                        var algProp = entryProp.FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.Algorithm));
                        if (algProp != null && (MeshiaCascadingSimplificationAlgorithm)algProp.intValue != MeshiaCascadingSimplificationAlgorithm.FaQem)
                        {
                            var allowProp = entryProp.FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.AllowBelowProtectionFloor));
                            var backupHasProp = entryProp.FindPropertyRelative(
                                nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.ProtectionCycleBackup) + "." +
                                nameof(ProtectionCycleBackupState.HasBackup));
                            var changed = false;
                            if (allowProp != null && allowProp.boolValue) { allowProp.boolValue = false; changed = true; }
                            if (backupHasProp != null && backupHasProp.boolValue) { backupHasProp.boolValue = false; changed = true; }
                            if (changed) serializedObject.ApplyModifiedProperties();
                        }
                    }
                    itemRoot.schedule.Execute(() => UpdateAlgorithmOptionAvailability(itemRoot));
                });

                WireHumanoidBonePickerRow(
                    itemRoot,
                    "PreserveBorderEdgesBonesButton",
                    "PreserveBorderEdgesBonesClearButton",
                    nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.PreserveBorderEdgesBones),
                    "Preserve Border Edges Bones",
                    () => RefreshBorderEdgeBoneSelection(itemRoot));
                WireHumanoidBonePickerRow(
                    itemRoot,
                    "PreserveJointTransitionsBonesButton",
                    "PreserveJointTransitionsBonesClearButton",
                    nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.PreserveJointTransitionsBones),
                    "Joint Protection Bones",
                    () => RefreshJointBoneSelection(itemRoot));
                LocalizationProvider.Bind(itemRoot, () =>
                {
                    RefreshBorderEdgeBoneSelection(itemRoot);
                    RefreshJointBoneSelection(itemRoot);
                    UpdateAlgorithmOptionAvailability(itemRoot);
                });
                return itemRoot;
            };
        }

        private void WireHumanoidBonePickerRow(
            VisualElement itemRoot,
            string buttonName,
            string clearButtonName,
            string propertyName,
            string titleKey,
            Action refresh)
        {
            var pickButton = itemRoot.Q<Button>(buttonName);
            var clearButton = itemRoot.Q<Button>(clearButtonName);
            if (pickButton != null)
            {
                pickButton.clicked += () =>
                {
                    if (target == null || itemRoot.userData is not int itemIndex) return;
                    serializedObject.Update();
                    if (itemIndex < 0 || itemIndex >= EntriesProperty.arraySize) return;
                    var prop = EntriesProperty.GetArrayElementAtIndex(itemIndex).FindPropertyRelative(propertyName);
                    var entry = itemIndex < Target.Entries.Count ? Target.Entries[itemIndex] : null;
                    var expectedRenderer = entry?.GetTargetRenderer(Target);
                    var expectedRendererPath = expectedRenderer == null ? entry?.RendererObjectReference.referencePath : null;
                    var bound = pickButton.worldBound;
                    var screenPos = Event.current != null
                        ? GUIUtility.GUIToScreenPoint(bound.position)
                        : (EditorWindow.focusedWindow != null
                            ? EditorWindow.focusedWindow.position.position + bound.position
                            : bound.position);
                    var screenRect = new Rect(screenPos, bound.size);
                    HumanoidBoneMaskPickerWindow.Open(
                        screenRect,
                        target,
                        prop.propertyPath,
                        Tr(titleKey),
                        () =>
                        {
                            if (this == null || target == null) return;
                            serializedObject.Update();
                            refresh();
                        },
                        expectedRenderer,
                        expectedRendererPath,
                        checkEntry: true);
                };
            }
            if (clearButton != null)
            {
                clearButton.clicked += () =>
                {
                    if (target == null || itemRoot.userData is not int itemIndex) return;
                    serializedObject.Update();
                    if (itemIndex < 0 || itemIndex >= EntriesProperty.arraySize) return;
                    var prop = EntriesProperty.GetArrayElementAtIndex(itemIndex).FindPropertyRelative(propertyName);
                    if (prop.ulongValue == 0ul) return;
                    prop.ulongValue = 0ul;
                    serializedObject.ApplyModifiedProperties();
                    refresh();
                };
            }
        }

        private void ApplyEntryExpansionVisibility(TemplateContainer itemRoot, bool expanded)
        {
            var display = expanded ? DisplayStyle.Flex : DisplayStyle.None;
            if (itemRoot.Q<DropdownField>("AlgorithmField") is { } algorithmField)
                algorithmField.style.display = display;
            if (itemRoot.Q<Button>("PreviewUvsButton") is { } previewUvsButton)
                previewUvsButton.style.display = display;
            if (itemRoot.Q<PropertyField>("OptionsField") is { } optionsField)
                optionsField.style.display = display;
            var protectedAreasField = itemRoot.Q<PropertyField>("ProtectedAreasField");
            if (protectedAreasField != null)
            {
                protectedAreasField.style.display = display;
                if (expanded)
                {
                    DecimationMaskDrawer.BindProtectedAreasDefaults(protectedAreasField, () =>
                    {
                        if (this == null || target == null || itemRoot.userData is not int itemIndex) return null;
                        serializedObject.Update();
                        if (itemIndex < 0 || itemIndex >= EntriesProperty.arraySize) return null;
                        return EntriesProperty.GetArrayElementAtIndex(itemIndex)
                            .FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.ProtectedAreas));
                    });
                }
            }
            if (itemRoot.Q<VisualElement>("PreserveBorderEdgesBonesRow") is { } borderRow)
                borderRow.style.display = display;
            UpdateAlgorithmOptionAvailability(itemRoot);
        }

        private void RefreshEntryRows(VisualElement root)
        {
            root.Query<TemplateContainer>().ForEach(row =>
            {
                if (target != null && row.userData is int index && index >= 0 && index < Target.Entries.Count)
                {
                    var optionsToggle = row.Q<Toggle>("OptionsToggle");
                    if (optionsToggle != null)
                    {
                        var expanded = expandedEntries.Contains(index);
                        if (optionsToggle.value != expanded) optionsToggle.SetValueWithoutNotify(expanded);
                        ApplyEntryExpansionVisibility(row, expanded);
                    }
                }
                RefreshJointBoneSelection(row);
                RefreshBorderEdgeBoneSelection(row);
                UpdateAlgorithmOptionAvailability(row);
            });
        }

        private void RefreshJointBoneSelection(VisualElement itemRoot)
        {
            if (target == null || itemRoot.userData is not int index || index < 0 || index >= Target.Entries.Count) return;
            var entry = Target.Entries[index];
            RefreshHumanoidBoneSelection(
                itemRoot,
                "PreserveJointTransitionsBonesButton",
                "PreserveJointTransitionsBonesClearButton",
                entry.PreserveJointTransitionsBones,
                !entry.DisableProtections,
                "No manual joint bones selected.");
        }

        private void RefreshBorderEdgeBoneSelection(VisualElement itemRoot)
        {
            if (target == null || itemRoot.userData is not int index || index < 0 || index >= Target.Entries.Count) return;
            var entry = Target.Entries[index];
            var supportsSelectedBorderBones = entry.Algorithm != MeshiaCascadingSimplificationAlgorithm.BlenderDecimate &&
                entry.Algorithm != MeshiaCascadingSimplificationAlgorithm.UvLoopDissolve;
            RefreshHumanoidBoneSelection(
                itemRoot,
                "PreserveBorderEdgesBonesButton",
                "PreserveBorderEdgesBonesClearButton",
                entry.PreserveBorderEdgesBones,
                supportsSelectedBorderBones && !entry.DisableProtections,
                "No border-edge bones selected.");
        }

        private static void RefreshHumanoidBoneSelection(
            VisualElement itemRoot,
            string buttonName,
            string clearButtonName,
            ulong rawMask,
            bool editable,
            string emptyTooltipKey)
        {
            var mask = rawMask & HumanoidBoneMaskPickerWindow.AllValidBonesMask;
            var pickButton = itemRoot.Q<Button>(buttonName);
            if (pickButton != null)
            {
                pickButton.text = HumanoidBoneMaskPickerWindow.FormatSummary(mask);
                pickButton.tooltip = HumanoidBoneMaskPickerWindow.FormatTooltip(mask, emptyTooltipKey);
            }
            var clearButton = itemRoot.Q<Button>(clearButtonName);
            if (clearButton != null)
                clearButton.SetEnabled(editable && mask != 0ul);
        }

        private static bool HasFullProtection(MeshiaCascadingAvatarMeshSimplifierRendererEntry entry)
        {
            var skin = entry.Options.SkinningProtection;
            var weights = skin.Policy is SkinningProtectionPolicy.Auto or SkinningProtectionPolicy.AutoDeforming or SkinningProtectionPolicy.On ||
                (skin.Policy == SkinningProtectionPolicy.Legacy && skin.Enabled);
            var faQem = entry.Options.FaQem.Effective;
            var geometry = entry.Options.PreserveBorderEdges &&
                (entry.Algorithm != MeshiaCascadingSimplificationAlgorithm.FaQem ||
                 (faQem.PreserveAttributeSeams &&
                  faQem.MinNormalDot >= MeshSimplifierOptions.ConservativeAvatar.FaQem.MinNormalDot - 1e-6f));
            return weights && geometry && (entry.Algorithm != MeshiaCascadingSimplificationAlgorithm.FaQem || skin.PreserveJointTransitions);
        }

        private static int ComputeProtectionFieldsHash(MeshiaCascadingAvatarMeshSimplifierRendererEntry entry)
        {
            // Deterministic 32-bit FNV-1a hash so serialized ExpectedStateHash survives
            // Unity domain reloads and editor restarts (unlike randomized System.HashCode).
            var opts = entry.Options;
            var skin = opts.SkinningProtection;
            var faQem = opts.FaQem.Effective;
            unchecked
            {
                uint hash = 2166136261u;
                void MixInt(int value)
                {
                    hash ^= (uint)value;
                    hash *= 16777619u;
                }
                void MixFloat(float value)
                {
                    // Canonicalize -0f to +0f.
                    MixInt(value == 0f ? 0 : BitConverter.SingleToInt32Bits(value));
                }
                MixInt((int)entry.Algorithm);
                MixInt(entry.DisableProtections ? 1 : 0);
                MixInt(opts.AllowUnsafeGeometry ? 1 : 0);
                MixInt(opts.PreserveBorderEdges ? 1 : 0);
                MixInt((int)skin.Policy);
                MixInt(skin.Enabled ? 1 : 0);
                MixInt(skin.PreserveJointTransitions ? 1 : 0);
                MixFloat(skin.Strength);
                MixFloat(skin.MaxWeightDistance);
                MixFloat(skin.MaxDiscardedWeight);
                MixInt(faQem.PreserveAttributeSeams ? 1 : 0);
                MixFloat(faQem.MinNormalDot);
                MixFloat(faQem.MaxSurfaceDeviation);
                MixInt((int)(entry.PreserveJointTransitionsBones & 0xFFFFFFFFul));
                MixInt((int)(entry.PreserveJointTransitionsBones >> 32));
                return (int)hash;
            }
        }

        private static ProtectionCycleBackupState CaptureProtectionBackup(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            bool backupIsGreen)
        {
            var opts = entry.Options;
            var skin = opts.SkinningProtection;
            var rawFaQem = opts.FaQem;
            var effectiveFaQem = rawFaQem.Effective;
            var faQemVersion = rawFaQem.Equals(FaQemOptions.Default) &&
                rawFaQem.PlaneAreaWeight == 0f ? 0 : 1;
            return new ProtectionCycleBackupState
            {
                HasBackup = true,
                BackupIsGreen = backupIsGreen,
                PreserveBorderEdges = opts.PreserveBorderEdges,
                SkinningPolicy = skin.Policy,
                SkinningEnabled = skin.Enabled,
                PreserveJointTransitions = skin.PreserveJointTransitions,
                SkinningStrength = skin.Strength,
                MaxWeightDistance = skin.MaxWeightDistance,
                MaxDiscardedWeight = skin.MaxDiscardedWeight,
                FaQemVersion = faQemVersion,
                PreserveAttributeSeams = effectiveFaQem.PreserveAttributeSeams,
                MinNormalDot = effectiveFaQem.MinNormalDot,
                MaxSurfaceDeviation = effectiveFaQem.MaxSurfaceDeviation,
                PreserveJointTransitionsBones = entry.PreserveJointTransitionsBones,
            };
        }

        private static void RestoreProtectionBackup(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            in ProtectionCycleBackupState backup)
        {
            var opts = entry.Options;
            opts.PreserveBorderEdges = backup.PreserveBorderEdges;
            opts.SkinningProtection.Policy = backup.SkinningPolicy;
            opts.SkinningProtection.Enabled = backup.SkinningEnabled;
            opts.SkinningProtection.PreserveJointTransitions = backup.PreserveJointTransitions;
            opts.SkinningProtection.Strength = backup.SkinningStrength;
            opts.SkinningProtection.MaxWeightDistance = backup.MaxWeightDistance;
            opts.SkinningProtection.MaxDiscardedWeight = backup.MaxDiscardedWeight;
            var faQem = opts.FaQem.Effective;
            faQem.PreserveAttributeSeams = backup.PreserveAttributeSeams;
            faQem.MinNormalDot = backup.MinNormalDot;
            faQem.MaxSurfaceDeviation = backup.MaxSurfaceDeviation;
            opts.FaQem = backup.FaQemVersion == 0 && faQem.Equals(FaQemOptions.Default)
                ? default
                : faQem;
            entry.Options = opts;
            entry.PreserveJointTransitionsBones = backup.PreserveJointTransitionsBones;
            entry.DisableProtections = false;
            entry.AllowBelowProtectionFloor = false;
            entry.ProtectionCycleBackup = default;
        }

        private void CycleMeshProtection(int index)
        {
            if (index < 0 || index >= Target.Entries.Count || !Target.Entries[index].Enabled) return;
            serializedObject.Update();
            var entry = Target.Entries[index];
            var currentHash = ComputeProtectionFieldsHash(entry);
            var backup = entry.ProtectionCycleBackup;
            var backupValid = backup.HasBackup && backup.ExpectedStateHash == currentHash;

            Undo.IncrementCurrentGroup();
            var undoGroup = Undo.GetCurrentGroup();
            var undoName = Tr("Change mesh protection");
            Undo.SetCurrentGroupName(undoName);
            Undo.RecordObject(Target, undoName);

            if (entry.DisableProtections)
            {
                if (backupValid && !backup.BackupIsGreen)
                {
                    // Yellow -> Green -> Gray -> Yellow: restore the exact pre-cycle Yellow tolerances.
                    RestoreProtectionBackup(entry, in backup);
                }
                else
                {
                    // Gray -> yellow: restore saved geometry protection only.
                    // If a legacy Gray entry already carries full Green settings without a backup,
                    // capture them now so continuing Yellow -> Green restores them losslessly.
                    if (!backupValid)
                    {
                        backup = HasFullProtection(entry)
                            ? CaptureProtectionBackup(entry, backupIsGreen: true)
                            : default;
                    }
                    entry.DisableProtections = false;
                    entry.AllowBelowProtectionFloor = false;
                    var opts = entry.Options;
                    opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                    opts.SkinningProtection.Enabled = false;
                    opts.SkinningProtection.PreserveJointTransitions = false;
                    entry.Options = opts;
                    if (backup.HasBackup)
                    {
                        backup.ExpectedStateHash = ComputeProtectionFieldsHash(entry);
                        entry.ProtectionCycleBackup = backup;
                    }
                    else
                    {
                        entry.ProtectionCycleBackup = default;
                    }
                }
            }
            else if (!HasFullProtection(entry))
            {
                if (backupValid && backup.BackupIsGreen)
                {
                    // Green -> Gray -> Yellow -> Green: restore the exact pre-cycle Green tolerances
                    // (e.g. Extreme/Aggressive or custom limits) instead of clamping to Conservative.
                    RestoreProtectionBackup(entry, in backup);
                }
                else
                {
                    // Yellow -> green (1 click): snapshot the starting Yellow state so a full
                    // Yellow -> Green -> Gray -> Yellow cycle returns losslessly, then promote to
                    // at least Conservative geometry + deformation protection while preserving any
                    // tighter user-customized limits (including explicit zero skinning tolerances).
                    var nextBackup = CaptureProtectionBackup(entry, backupIsGreen: false);
                    var conservative = MeshSimplifierOptions.ConservativeAvatar;
                    var skinDefault = conservative.SkinningProtection;
                    var opts = entry.Options;
                    var skin = opts.SkinningProtection;
                    var isLegacyUninitializedSkin = skin.Policy == SkinningProtectionPolicy.Legacy &&
                        skin.Strength <= 0f && skin.MaxWeightDistance == 0f && skin.MaxDiscardedWeight == 0f;

                    entry.DisableProtections = false;
                    entry.AllowBelowProtectionFloor = false;
                    opts.PreserveBorderEdges = true;
                    skin.Policy = SkinningProtectionPolicy.AutoDeforming;
                    skin.Enabled = false;
                    skin.PreserveJointTransitions = true;

                    if (isLegacyUninitializedSkin)
                    {
                        skin.Strength = skinDefault.Strength;
                        skin.MaxWeightDistance = skinDefault.MaxWeightDistance;
                        skin.MaxDiscardedWeight = skinDefault.MaxDiscardedWeight;
                    }
                    else
                    {
                        if (skin.Strength < skinDefault.Strength)
                            skin.Strength = skinDefault.Strength;
                        if (skin.MaxWeightDistance < 0f || skin.MaxWeightDistance > skinDefault.MaxWeightDistance)
                            skin.MaxWeightDistance = skinDefault.MaxWeightDistance;
                        if (skin.MaxDiscardedWeight < 0f || skin.MaxDiscardedWeight > skinDefault.MaxDiscardedWeight)
                            skin.MaxDiscardedWeight = skinDefault.MaxDiscardedWeight;
                    }
                    opts.SkinningProtection = skin;

                    var faQem = opts.FaQem.Effective;
                    faQem.PreserveAttributeSeams = true;
                    if (faQem.MinNormalDot < conservative.FaQem.MinNormalDot)
                        faQem.MinNormalDot = conservative.FaQem.MinNormalDot;
                    if (faQem.MaxSurfaceDeviation <= 0f || faQem.MaxSurfaceDeviation > conservative.FaQem.MaxSurfaceDeviation)
                        faQem.MaxSurfaceDeviation = conservative.FaQem.MaxSurfaceDeviation;
                    opts.FaQem = faQem;

                    entry.Options = opts;
                    entry.PreserveJointTransitionsBones |= MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultJointBones;
                    nextBackup.ExpectedStateHash = ComputeProtectionFieldsHash(entry);
                    entry.ProtectionCycleBackup = nextBackup;
                }
            }
            else
            {
                // Green -> gray: disable all protections while preserving saved tolerances for round-trip.
                if (!backupValid)
                    backup = CaptureProtectionBackup(entry, backupIsGreen: true);
                entry.DisableProtections = true;
                entry.AllowBelowProtectionFloor = false;
                backup.ExpectedStateHash = ComputeProtectionFieldsHash(entry);
                entry.ProtectionCycleBackup = backup;
            }

            EditorUtility.SetDirty(Target);
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(undoGroup);
            reversibleEditUndoGroups.Add(undoGroup);
            Undo.IncrementCurrentGroup();
            serializedObject.Update();
            inspectorStateVersion++;
            InvalidateComponentSettingsOnly();
            InvalidateTriangleAnalysis();
        }

        private void RefreshDeformationProtection(VisualElement itemRoot)
        {
            var toggle = itemRoot.Q<Toggle>("DeformationProtectionToggle");
            if (toggle == null || target == null || itemRoot.userData is not int index ||
                index < 0 || index >= Target.Entries.Count) return;
            var entry = Target.Entries[index];
            var renderer = entry.GetTargetRenderer(Target);
            var applicable = renderer != null && RendererUtility.GetMesh(renderer) != null;
            toggle.style.display = DisplayStyle.Flex;
            toggle.SetEnabled(applicable && entry.Enabled);
            var full = !entry.DisableProtections && HasFullProtection(entry);
            toggle.SetValueWithoutNotify(!entry.DisableProtections);
            toggle.EnableInClassList("partial-protection", !entry.DisableProtections && !full);
            toggle.EnableInClassList("no-protection", entry.DisableProtections);
            toggle.tooltip = !applicable ? Tr("Protection: not applicable") :
                !entry.Enabled ? Tr("Protection: mesh excluded") :
                entry.DisableProtections ? Tr("No protection. Shape, seams and deformation may break. Basic mesh validity checks still apply.") :
                full ? Tr("Protection: geometry and deformation") : Tr("Protection: geometry only or partial");
            if (applicable && entry.Enabled)
            {
                toggle.tooltip += "\n" + (entry.DisableProtections ? Tr("Click to enable geometry protection only.") :
                    full ? Tr("Click to turn off all protections for this mesh.") : Tr("Click to enable conservative geometry and deformation protection."));
                if (!entry.DisableProtections && entry.Options.SkinningProtection.Policy is SkinningProtectionPolicy.Auto or SkinningProtectionPolicy.AutoDeforming)
                    toggle.tooltip += "\n" + Tr("Automatic bone-weight selection is enabled.");
                if (!entry.DisableProtections && entry.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem)
                {
                    var dev = entry.Options.FaQem.Effective.MaxSurfaceDeviation;
                    if (dev > 0f)
                    {
                        toggle.tooltip += "\n" + (AvatarProtectionPreset.TryGetWorldBoundsDiagonal(renderer, out var worldDiag)
                            ? Format("Surface deviation limit: {0:0.####} (~{1:0.##} mm)", dev, dev * worldDiag * 1000f)
                            : Format("Surface deviation limit: {0:0.####}", dev));
                    }
                    if (entry.Options.FaQem.Effective.PreserveFacialBlendShapes)
                    {
                        toggle.tooltip += "\n" + Tr("Facial blendshape protection (Experimental) is enabled.");
                    }
                }
                if (!entry.DisableProtections && full && renderer is not SkinnedMeshRenderer)
                    toggle.tooltip += "\n" + Tr("Static mesh (no bone weights); deformation protection does not apply.");
                if (entry.DisableProtections && entry.ProtectedAreas != null && entry.ProtectedAreas.Any(m => m != null && m.Enabled))
                    toggle.tooltip += "\n" + Tr("Protected areas remain active; disable them in Protected areas.");
                if (!entry.DisableProtections && !entry.Options.AllowUnsafeGeometry &&
                    entry.AllowBelowProtectionFloor && entry.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem)
                    toggle.tooltip += "\n" + Tr("Manual override: target may relax below protection floor.");
                toggle.tooltip += "\n" + Tr("Shows your settings. Individual options are in the cog menu.");
            }
        }

        private void PreviewUvs(VisualElement itemRoot)
        {
            if (target == null || itemRoot.userData is not int itemIndex || itemIndex < 0 || itemIndex >= EntriesProperty.arraySize)
            {
                return;
            }

            serializedObject.ApplyModifiedProperties();
            var entry = Target.Entries[itemIndex];
            if (!entry.Enabled || entry.GetTargetRenderer(Target) is not { } targetRenderer ||
                RendererUtility.GetMesh(targetRenderer) is not { } sourceMesh)
            {
                return;
            }

            var simplifiedMesh = CreateUvPreviewMesh(entry, targetRenderer, sourceMesh, out var report);
            MeshUvPreviewWindow.ShowComparison(sourceMesh, simplifiedMesh);
            MeshUvPreviewWindow.ShowFallbackNotification(sourceMesh, report);
        }

        private void RefreshOpenUvPreview()
        {
            if (this == null || target == null || !MeshUvPreviewWindow.HasOpenWindow()) return;
            serializedObject.ApplyModifiedProperties();
            foreach (var entry in Target.Entries)
            {
                if (!entry.Enabled || entry.GetTargetRenderer(Target) is not { } targetRenderer ||
                    RendererUtility.GetMesh(targetRenderer) is not { } sourceMesh ||
                    !MeshUvPreviewWindow.IsShowingComparison(sourceMesh))
                {
                    continue;
                }

                var simplifiedMesh = CreateUvPreviewMesh(entry, targetRenderer, sourceMesh, out var report);
                if (!MeshUvPreviewWindow.UpdateComparison(sourceMesh, simplifiedMesh))
                {
                    DestroyImmediate(simplifiedMesh);
                }
                else
                {
                    MeshUvPreviewWindow.ShowFallbackNotification(sourceMesh, report);
                }
                return;
            }
        }

        private Mesh CreateUvPreviewMesh(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            Renderer targetRenderer,
            Mesh sourceMesh,
            out MeshSimplificationReport report)
        {
            var simplifiedMesh = new Mesh { name = $"{sourceMesh.name}-UV-Preview" };
            try
            {
                var protection = DecimationMasks.Resolve(targetRenderer, sourceMesh, entry.ProtectedAreas);
                var simplificationTarget = DecimationMasks.SupportedTarget(entry.CreateTarget(sourceMesh.GetTriangleCount()), sourceMesh, protection);
                var avatarRoot = RuntimeUtil.FindAvatarInParents(Target.transform)?.gameObject
                    ?? (Target.transform.parent != null ? Target.transform.parent.gameObject : Target.gameObject);
                var (resolvedOptions, preserveBorderEdgesBoneIndices) = NdmfPlugin.ResolveCascadingEntryOptions(
                    avatarRoot, Target, entry, visibilityRenderer: targetRenderer);
                report = MeshSimplifier.SimplifyWithReport(
                    sourceMesh,
                    simplificationTarget,
                    resolvedOptions,
                    preserveBorderEdgesBoneIndices,
                    simplifiedMesh,
                    protection);
                return simplifiedMesh;
            }
            catch
            {
                DestroyImmediate(simplifiedMesh);
                throw;
            }
        }

        private void UpdateAlgorithmOptionAvailability(VisualElement itemRoot)
        {
            RefreshDeformationProtection(itemRoot);
            if (target == null || itemRoot.userData is not int itemIndex || itemIndex < 0 || itemIndex >= EntriesProperty.arraySize)
            {
                return;
            }

            var entryProperty = EntriesProperty.GetArrayElementAtIndex(itemIndex);
            var algorithmProperty = entryProperty.FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.Algorithm));
            var usesBlenderDecimate = algorithmProperty.enumValueIndex ==
                (int)MeshiaCascadingSimplificationAlgorithm.BlenderDecimate;
            var usesUvLoopDissolve = algorithmProperty.enumValueIndex ==
                (int)MeshiaCascadingSimplificationAlgorithm.UvLoopDissolve;
            var usesFaQem = algorithmProperty.enumValueIndex ==
                (int)MeshiaCascadingSimplificationAlgorithm.FaQem;
            var supportsSelectedBorderBones = !usesBlenderDecimate && !usesUvLoopDissolve;

            var optionsField = itemRoot.Q<PropertyField>("OptionsField");
            var preserveBorderEdgesBonesRow = itemRoot.Q<VisualElement>("PreserveBorderEdgesBonesRow");
            var blenderOptionsHelpBox = itemRoot.Q<HelpBox>("BlenderOptionsHelpBox");
            var uvLoopDissolveHelpBox = itemRoot.Q<HelpBox>("UvLoopDissolveHelpBox");
            var faQemHelpBox = itemRoot.Q<HelpBox>("FaQemHelpBox");
            var optionsToggle = itemRoot.Q<Toggle>("OptionsToggle");
            MeshSimplifierOptionsDrawer.SetAlgorithmVisibility(optionsField,
                usesFaQem ? MeshSimplificationTargetKind.FaQemTriangleCount :
                usesBlenderDecimate ? MeshSimplificationTargetKind.BlenderDecimateRatio :
                usesUvLoopDissolve ? MeshSimplificationTargetKind.UvLoopDissolveTriangleCount :
                MeshSimplificationTargetKind.AbsoluteTriangleCount);

            var jointRow = itemRoot.Q<VisualElement>("PreserveJointTransitionsBonesRow");
            if (jointRow != null)
                jointRow.style.display = usesFaQem && optionsToggle.value ? DisplayStyle.Flex : DisplayStyle.None;
            var protectedAreasField = itemRoot.Q<PropertyField>("ProtectedAreasField");
            if (protectedAreasField != null)
                protectedAreasField.style.display = optionsToggle.value ? DisplayStyle.Flex : DisplayStyle.None;
            var protectionsEnabled = !Target.Entries[itemIndex].DisableProtections;
            optionsField.SetEnabled(protectionsEnabled);
            jointRow?.SetEnabled(protectionsEnabled);
            RefreshJointBoneSelection(itemRoot);
            if (preserveBorderEdgesBonesRow != null)
            {
                preserveBorderEdgesBonesRow.SetEnabled(supportsSelectedBorderBones && protectionsEnabled);
                preserveBorderEdgesBonesRow.style.display = supportsSelectedBorderBones && optionsToggle.value
                    ? DisplayStyle.Flex
                    : DisplayStyle.None;
            }
            RefreshBorderEdgeBoneSelection(itemRoot);
            blenderOptionsHelpBox.style.display = usesBlenderDecimate && optionsToggle.value
                ? DisplayStyle.Flex
                : DisplayStyle.None;
            uvLoopDissolveHelpBox.style.display = usesUvLoopDissolve && optionsToggle.value
                ? DisplayStyle.Flex
                : DisplayStyle.None;
            faQemHelpBox.style.display = usesFaQem && optionsToggle.value
                ? DisplayStyle.Flex
                : DisplayStyle.None;

            var protectFaceSlotsRow = itemRoot.Q<VisualElement>("ProtectFaceSlotsRow");
            var pureFaceExperimentalHelpBox = itemRoot.Q<HelpBox>("PureFaceExperimentalHelpBox");
            if (protectFaceSlotsRow != null || pureFaceExperimentalHelpBox != null)
            {
                var showProtectFaceSlots = false;
                var showPureFaceExperimental = false;
                if (optionsToggle.value)
                {
                    var entry = Target.Entries[itemIndex];
                    var renderer = entry.GetTargetRenderer(Target);
                    if (renderer != null)
                    {
                        var roleContext = AvatarProtectionPreset.CreateContext(Target);
                        var analysis = FaceSubmeshDetector.Analyze(roleContext, renderer);
                        if (analysis.IsFaceRenderer)
                        {
                            var allFaceMasked = FaceSubmeshDetector.AreAllFaceSubmeshesProtected(entry, in analysis);
                            showProtectFaceSlots = analysis.IsMixedMesh && !allFaceMasked;
                            showPureFaceExperimental = !allFaceMasked && entry.Enabled && usesFaQem && !entry.DisableProtections;
                        }
                    }
                }
                if (protectFaceSlotsRow != null)
                    protectFaceSlotsRow.style.display = showProtectFaceSlots ? DisplayStyle.Flex : DisplayStyle.None;
                if (pureFaceExperimentalHelpBox != null)
                    pureFaceExperimentalHelpBox.style.display = showPureFaceExperimental ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        private void RefreshAllocationFields(TemplateContainer itemRoot)
        {
            if (target == null || itemRoot.userData is not int index || index < 0 || index >= Target.Entries.Count) return;
            RefreshAllocationFieldsFromSnapshot(itemRoot, CaptureAllocations());
        }

        private void RefreshAllocationRows(VisualElement root, AllocationSnapshot current)
        {
            root.Query<TemplateContainer>().ForEach(row => RefreshAllocationFieldsFromSnapshot(row, current));
        }

        private static bool TryGetAvailableTriangleCount(
            MeshiaCascadingAvatarMeshSimplifier container,
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            out int count,
            out int[]? subMeshCounts,
            (ulong H1, ulong H2)? contentFingerprint = null)
        {
            count = -1;
            subMeshCounts = null;
            if (entry.GetTargetRenderer(container) is not { } renderer || RendererUtility.GetMesh(renderer) is not { } source)
                return false;
            count = CutMeshPreparation.PreparedTriangleCount(renderer, source,
                entry.CreateTarget(source.GetTriangleCount()), entry.Options, out subMeshCounts, contentFingerprint);
            return true;
        }

        private static bool TryGetAvailableTriangleCount(
            MeshiaCascadingAvatarMeshSimplifier container,
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            out int count,
            (ulong H1, ulong H2)? contentFingerprint = null)
            => TryGetAvailableTriangleCount(container, entry, out count, out _, contentFingerprint);

        private bool TryGetAvailableTriangleCount(
            MeshiaCascadingAvatarMeshSimplifierRendererEntry entry,
            out int count,
            (ulong H1, ulong H2)? contentFingerprint = null)
            => TryGetAvailableTriangleCount(Target, entry, out count, out _, contentFingerprint);

        private bool TryGetEffectiveSourceTriangleCount(
            int index,
            AllocationSnapshot current,
            out int count,
            out Mesh? sourceMesh,
            out int[]? subMeshCounts,
            bool verifyContentFingerprint = false)
        {
            count = -1;
            sourceMesh = null;
            subMeshCounts = null;
            if (index < 0 || index >= Target.Entries.Count) return false;
            var entry = Target.Entries[index];
            var renderer = entry.GetTargetRenderer(Target);
            var rawMesh = renderer != null ? RendererUtility.GetMesh(renderer) : null;
            if (renderer == null || rawMesh == null) return false;

            (ulong H1, ulong H2)? precomputedFingerprint = verifyContentFingerprint
                ? SourceMeshRevision.ComputeContentFingerprint(rawMesh)
                : null;

            if (entry.Enabled)
            {
                // 1. Exact current build measurement first (matches TryGetExistingEditableMesh / QueueOutputEdit
                //    precedence; Settings already covers AvatarState, options, and cut support).
                if (HasMeasuredInputs(current.Settings) &&
                    TryGetOriginalIndexBuildMesh(index, out var exactBuildMesh, verifyContentFingerprint, precomputedFingerprint))
                {
                    count = exactBuildMesh.SourceCount;
                    sourceMesh = exactBuildMesh.SourceMesh;
                    subMeshCounts = exactBuildMesh.SourceSubMeshCounts ??
                        (sourceMesh != null ? DecimationMasks.GetSubMeshTriangleCounts(sourceMesh) : null);
                    return true;
                }

                // 2. Live NDMF preview measurement (independently tracks hierarchy/cutter invalidation
                //    and publishes prepared per-submesh counts without retaining the preview mesh).
                if (MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(
                        Target, index, out var previewResponse, verifyContentFingerprint, precomputedFingerprint))
                {
                    count = previewResponse.SourceCount;
                    sourceMesh = previewResponse.SourceMesh;
                    subMeshCounts = previewResponse.SourceSubMeshCounts ??
                        (sourceMesh != null ? DecimationMasks.GetSubMeshTriangleCounts(sourceMesh) : null);
                    return true;
                }

                // 3. Cross-option build reuse (e.g. after switching presets) only when AvatarState,
                //    external revision, identity/content, and CutPrepared support all still match.
                if (measuredMeshes != null &&
                    !measuredMeshes.HasStaleSourceContent &&
                    !string.IsNullOrEmpty(measuredMeshes.AvatarState) &&
                    measuredMeshes.AvatarState == current.AvatarState &&
                    HasCurrentBuildMesh(index, out var buildMesh, verifyContentFingerprint, precomputedFingerprint) &&
                    buildMesh.CutPrepared == CutMeshPreparation.Supports(entry.CreateTarget(rawMesh.GetTriangleCount()), entry.Options))
                {
                    count = buildMesh.SourceCount;
                    sourceMesh = buildMesh.SourceMesh;
                    subMeshCounts = buildMesh.SourceSubMeshCounts ??
                        (sourceMesh != null ? DecimationMasks.GetSubMeshTriangleCounts(sourceMesh) : null);
                    return true;
                }
            }
            return TryGetAvailableTriangleCount(Target, entry, out count, out subMeshCounts, precomputedFingerprint);
        }

        private void RefreshSourceTriangleCount(TemplateContainer row, int index, AllocationSnapshot current)
        {
            var entry = Target.Entries[index];
            // Use the same validated input stage as output editing and budget adjustment.
            // An unvalidated proxy count can belong to another pipeline stage or an obsolete preview node.
            var known = TryGetEffectiveSourceTriangleCount(index, current, out var maximum, out _, out _, verifyContentFingerprint: false);
            var original = row.Q<IntegerField>("OriginalTriangleCountField");
            var unknown = row.Q<TextField>("UnknownOriginalTriangleCountField");
            var slider = row.Q<SliderInt>("TargetTriangleCountSlider");
            if (original != null)
            {
                original.style.display = known ? DisplayStyle.Flex : DisplayStyle.None;
                original.tooltip = Tr("Triangles available before Meshia simplification, after supported cuts. Later build tools may change the final count.");
                if (known) original.SetValueWithoutNotify(maximum);
            }
            if (unknown != null) unknown.style.display = known ? DisplayStyle.None : DisplayStyle.Flex;
            if (slider == null) return;
            slider.visible = entry.Enabled && known;
            if (!known || slider.highValue == maximum) return;
            // highValue can clamp through Slider.value and dispatch a user edit.
            // Clamp silently first so a cutter toggle cannot change allocations.
            slider.SetValueWithoutNotify(Math.Min(slider.value, maximum));
            slider.highValue = maximum;
        }

        private void RefreshAllocationFieldsFromSnapshot(TemplateContainer itemRoot, AllocationSnapshot current)
        {
            if (target == null || itemRoot.userData is not int index || index < 0 || index >= Target.Entries.Count) return;
            RefreshSourceTriangleCount(itemRoot, index, current);
            var entry = Target.Entries[index];
            var targetObjectField = itemRoot.Q<ObjectField>("TargetObjectField");
            var targetRenderer = entry.GetTargetRenderer(Target);
            if (targetObjectField != null && targetRenderer != null)
                targetObjectField.EnableInClassList("editor-only", RendererUtility.IsEditorOnlyInHierarchy(targetRenderer.gameObject));
            var count = entry.TargetTriangleCount;
            var slider = itemRoot.Q<SliderInt>("TargetTriangleCountSlider");
            var field = itemRoot.Q<IntegerField>("TargetTriangleCountField");
            var unknown = itemRoot.Q<TextField>("UnknownOutputField");
            var hint = itemRoot.Q<Label>("MeasuredOutputHint");
            var output = -1;
            var measured = false;
            var canEdit = false;
            var pending = IsPendingOutputFor(index, targetRenderer);
            var tooltip = Tr("Analyze Build to measure this mesh before editing its output.");
            var markerColor = EditorGUIUtility.isProSkin ? new Color(.35f, .68f, 1f) : new Color(.08f, .35f, .65f);
            var hasBuildMesh = HasCurrentBuildMesh(index, out var buildMesh);
            var entryUnchanged = hasBuildMesh && IsBuildEntryUnchanged(index, current);
            var usePreview = CanRequestPreviewOutput(index);
            BuildAnalysisResult result = default;
            AllocationSnapshot? baseline = null;
            var hasAnalysisBaseline = entry.Enabled && TryGetBuildAnalysisResult(Target, out result) &&
                string.IsNullOrEmpty(result.Error) && result.Allocations != null;
            if (hasAnalysisBaseline) baseline = result.Allocations;
            var baselineIndex = -1;
            if (baseline != null)
            {
                if (index < baseline.Outputs.Length && index < baseline.Counts.Length && baseline.Outputs[index] >= 0 &&
                    (baseline.Settings == current.Settings ||
                     (index < baseline.EntrySettings.Length && index < current.EntrySettings.Length &&
                      HasSameRendererReference(baseline.EntrySettings[index], current.EntrySettings[index]))))
                {
                    baselineIndex = index;
                }
                else if (index < current.EntrySettings.Length)
                {
                    var currentRefPath = ExtractReferencePathFromEntrySettings(current.EntrySettings[index]);
                    if (baseline.TryGetFirstValidBaselineIndex(currentRefPath, out var matchedIndex))
                    {
                        baselineIndex = matchedIndex;
                    }
                }
            }
            if (entry.Enabled && (baselineIndex >= 0 || hasBuildMesh))
            {
                var compatible = baseline != null && baselineIndex == index && baseline.Settings == current.Settings;
                var hasInputs = compatible && HasMeasuredInputs(current.Settings);
                if (baseline != null && baselineIndex >= 0)
                {
                    // Never replace stale output with a raw simplifier request.
                    output = baseline.Outputs[baselineIndex];
                }
                if ((hasInputs || entryUnchanged) && hasBuildMesh)
                {
                    canEdit = true;
                    if (buildMesh.TryGetOutput(count, out var cached)) { output = cached; measured = true; }
                }
                else if (hasBuildMesh && !usePreview)
                {
                    canEdit = true;
                    if (TryGetCachedOnDemandMesh(index, current, out var onDemand) &&
                        onDemand.TryGetOutput(count, out var cached))
                    {
                        output = cached;
                        measured = true;
                    }
                }
                if (!measured && compatible && baseline != null && IsAnalysisCurrent(result, current) && baseline.Counts[index] == count)
                    measured = true;
                pending |= hasInputs && baseline != null && baselineIndex == index && count != baseline.Counts[index] && !measured &&
                    failedEstimate != string.Join(",", current.Counts);
                tooltip = measured
                    ? Format("Output: {0:N0}\nBefore other build tools run.", output)
                    : output >= 0
                        ? Tr("This measurement is out of date. Analyze Build to update it.")
                        : tooltip;
                if (measured && baseline != null && baselineIndex >= 0 && output != baseline.Outputs[baselineIndex])
                    tooltip += "\n" + Format("Change since last build: {0:N0} → {1:N0}", baseline.Outputs[baselineIndex], output);
                if (measured && !canEdit)
                    tooltip += "\n" + Tr("Analyze Build to refresh measurements before editing output.");
            }
            if (!canEdit && usePreview)
            {
                canEdit = true;
                if (TryGetExistingEditableMesh(index, current, out var live) && live.TryGetOutput(count, out var liveOutput))
                {
                    output = liveOutput;
                    measured = true;
                    pending = IsPendingOutputFor(index, targetRenderer);
                    tooltip = Format("Output: {0:N0}\nBefore other build tools run.", output);
                }
                else if (!measured)
                {
                    pending = true;
                    if (output < 0 && entry.GetTargetRenderer(Target) is { } renderer &&
                        !PreviewActivity.IsPending(renderer) &&
                        MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(renderer, out var preview))
                        output = preview.simplified;
                }
            }
            var displayed = IsPendingOutputFor(index, targetRenderer) ? pendingOutputCount : output;
            var protectedFloor = -1;
            var belowProtectionFloor = false;
            if (entry.Enabled && !entry.DisableProtections && !entry.Options.AllowUnsafeGeometry &&
                entry.AllowBelowProtectionFloor && entry.Algorithm == MeshiaCascadingSimplificationAlgorithm.FaQem)
            {
                if (TryGetMatchingProtectionFloorProfile(index, current, out var activeProfile) &&
                    activeProfile.MinimumTarget == 0 && activeProfile.ProtectedFloorCount > 0)
                {
                    protectedFloor = activeProfile.ProtectedFloorCount;
                    belowProtectionFloor = displayed < 0 || displayed < protectedFloor;
                }
                else
                {
                    belowProtectionFloor = true;
                }
            }
            var feedback = measured && !pending && outputFeedbackIndex == index && outputFeedbackValue == output &&
                EditorApplication.timeSinceStartup < outputFeedbackUntil;
            var showHint = entry.Enabled && (pending || !measured || belowProtectionFloor || feedback);
            if (hint != null)
            {
                hint.style.display = showHint ? DisplayStyle.Flex : DisplayStyle.None;
                hint.text = !showHint ? string.Empty : pending ? "…" : (belowProtectionFloor || feedback) ? "!" : "?";
                hint.EnableInClassList("below-protection-floor", belowProtectionFloor && !pending);
            }
            if (showHint && hint != null)
            {
                if (pending) tooltip = Tr("Measuring the requested output. The count will update when ready.");
                else
                {
                    if (belowProtectionFloor)
                    {
                        tooltip += "\n" + (protectedFloor > 0
                            ? Format("Warning: Below protection floor ({0:N0}). Shape, seams, or deformation may degrade. Drag to {0:N0} or higher to restore full protection.", protectedFloor)
                            : Tr("Warning: Below protection floor. Shape, seams, or deformation may degrade."));
                        markerColor = EditorGUIUtility.isProSkin ? new Color(1f, .72f, .3f) : new Color(.6f, .32f, .02f);
                    }
                    if (feedback)
                    {
                        tooltip += "\n" + outputFeedback;
                        markerColor = EditorGUIUtility.isProSkin ? new Color(1f, .72f, .3f) : new Color(.6f, .32f, .02f);
                    }
                    if (!belowProtectionFloor && !feedback)
                        markerColor = EditorGUIUtility.isProSkin ? new Color(.7f, .7f, .7f) : new Color(.4f, .4f, .4f);
                }
            }
            if (hint != null) SetMarkerColor(hint, markerColor);
            if (displayed >= 0)
            {
                slider?.SetValueWithoutNotify(displayed);
                if (field != null && field.value != displayed) field.SetValueWithoutNotify(displayed);
            }
            else if (slider != null)
            {
                slider.SetValueWithoutNotify(slider.highValue);
            }
            slider?.SetEnabled(entry.Enabled && canEdit && displayed >= 0 && !s_analysisInProgress);
            field?.SetEnabled(entry.Enabled && canEdit && displayed >= 0 && !s_analysisInProgress);
            if (field != null) field.style.display = entry.Enabled && displayed >= 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (unknown != null) unknown.style.display = entry.Enabled && displayed < 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (entry.Enabled) tooltip += "\n" + Tr("Click the separator for output details and fine-tuning.");
            var slot = itemRoot.Q<VisualElement>("OutputStatusSlot");
            if (slot != null) slot.tooltip = tooltip;
            if (slider != null) slider.tooltip = tooltip;
            if (field != null) field.tooltip = tooltip;
            if (unknown != null) unknown.tooltip = tooltip;
            if (hint != null) hint.tooltip = tooltip;
            var divider = itemRoot.Q<Label>("TriangleCountDivider");
            if (divider != null)
            {
                divider.visible = entry.Enabled;
                divider.style.display = hint != null && hint.style.display.value == DisplayStyle.Flex
                    ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }

        private static void SetMarkerColor(Label hint, Color color)
        {
            hint.style.color = color;
            hint.style.borderLeftColor = hint.style.borderRightColor = color;
            hint.style.borderTopColor = hint.style.borderBottomColor = color;
        }
    }

    internal sealed class HumanoidBoneMaskPickerWindow : EditorWindow
    {
        internal sealed class BoneGroup
        {
            internal readonly string Label;
            internal readonly HumanBodyBones[] Bones;
            internal readonly ulong Mask;

            internal BoneGroup(string label, params HumanBodyBones[] bones)
            {
                Label = label;
                Bones = bones;
                var mask = 0ul;
                for (var i = 0; i < bones.Length; i++)
                    mask |= 1ul << (int)bones[i];
                Mask = mask;
            }
        }

        internal const ulong AllValidBonesMask = (1ul << (int)HumanBodyBones.LastBone) - 1ul;
        internal const ulong LimbBonesMask =
            MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultJointBones &
            ~MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones;

        internal static readonly BoneGroup[] Groups =
        {
            new("Torso & Head",
                HumanBodyBones.Hips,
                HumanBodyBones.Spine,
                HumanBodyBones.Chest,
                HumanBodyBones.UpperChest,
                HumanBodyBones.Neck,
                HumanBodyBones.Head,
                HumanBodyBones.Jaw,
                HumanBodyBones.LeftEye,
                HumanBodyBones.RightEye),
            new("Arms",
                HumanBodyBones.LeftShoulder,
                HumanBodyBones.LeftUpperArm,
                HumanBodyBones.LeftLowerArm,
                HumanBodyBones.LeftHand,
                HumanBodyBones.RightShoulder,
                HumanBodyBones.RightUpperArm,
                HumanBodyBones.RightLowerArm,
                HumanBodyBones.RightHand),
            new("Legs",
                HumanBodyBones.LeftUpperLeg,
                HumanBodyBones.LeftLowerLeg,
                HumanBodyBones.LeftFoot,
                HumanBodyBones.LeftToes,
                HumanBodyBones.RightUpperLeg,
                HumanBodyBones.RightLowerLeg,
                HumanBodyBones.RightFoot,
                HumanBodyBones.RightToes),
            new("Left Fingers",
                HumanBodyBones.LeftThumbProximal,
                HumanBodyBones.LeftThumbIntermediate,
                HumanBodyBones.LeftThumbDistal,
                HumanBodyBones.LeftIndexProximal,
                HumanBodyBones.LeftIndexIntermediate,
                HumanBodyBones.LeftIndexDistal,
                HumanBodyBones.LeftMiddleProximal,
                HumanBodyBones.LeftMiddleIntermediate,
                HumanBodyBones.LeftMiddleDistal,
                HumanBodyBones.LeftRingProximal,
                HumanBodyBones.LeftRingIntermediate,
                HumanBodyBones.LeftRingDistal,
                HumanBodyBones.LeftLittleProximal,
                HumanBodyBones.LeftLittleIntermediate,
                HumanBodyBones.LeftLittleDistal),
            new("Right Fingers",
                HumanBodyBones.RightThumbProximal,
                HumanBodyBones.RightThumbIntermediate,
                HumanBodyBones.RightThumbDistal,
                HumanBodyBones.RightIndexProximal,
                HumanBodyBones.RightIndexIntermediate,
                HumanBodyBones.RightIndexDistal,
                HumanBodyBones.RightMiddleProximal,
                HumanBodyBones.RightMiddleIntermediate,
                HumanBodyBones.RightMiddleDistal,
                HumanBodyBones.RightRingProximal,
                HumanBodyBones.RightRingIntermediate,
                HumanBodyBones.RightRingDistal,
                HumanBodyBones.RightLittleProximal,
                HumanBodyBones.RightLittleIntermediate,
                HumanBodyBones.RightLittleDistal),
        };

        private static readonly System.Text.RegularExpressions.Regex EntryIndexRegex =
            new(@"Entries\.Array\.data\[(\d+)\]", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static HumanoidBoneMaskPickerWindow? activeWindow;

        private UnityEngine.Object? targetObject;
        private string propertyPath = string.Empty;
        private Renderer? expectedRenderer;
        private string? expectedRendererPath;
        private bool hasExpectedEntry;
        private Action? onChanged;
        private string search = string.Empty;
        private bool selectedOnly;
        private Vector2 scrollPosition;
        private bool focusSearch;

        internal static void CloseActive()
        {
            if (activeWindow != null)
            {
                activeWindow.Close();
                activeWindow = null;
            }
        }

        private void OnEnable()
        {
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            if (activeWindow == this)
                activeWindow = null;
        }

        private void OnUndoRedo()
        {
            Close();
        }

        internal static int CountBits(ulong mask)
        {
            var m = mask & AllValidBonesMask;
            var count = 0;
            while (m != 0ul)
            {
                m &= m - 1ul;
                count++;
            }
            return count;
        }

        internal static string FormatSummary(ulong mask)
        {
            var clean = mask & AllValidBonesMask;
            var count = CountBits(clean);
            if (count == 0)
                return Tr("None (select bones...)");
            if (clean == MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultJointBones)
                return Format("Default joints ({0:N0})...", count);
            if (clean == MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones)
                return Format("Hands & fingers ({0:N0})...", count);
            if (clean == LimbBonesMask)
                return Format("Limbs ({0:N0})...", count);
            if (clean == AllValidBonesMask)
                return Format("All humanoid bones ({0:N0})...", count);
            return Format("Select bones ({0:N0})...", count);
        }

        internal static string FormatTooltip(ulong mask, string emptyMessageKey = "No manual joint bones selected.")
        {
            var clean = mask & AllValidBonesMask;
            if (clean == 0ul)
                return Tr(emptyMessageKey);
            var names = new List<string>(13);
            var total = 0;
            for (var i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                if ((clean & (1ul << i)) == 0ul) continue;
                total++;
                if (names.Count < 12)
                    names.Add(((HumanBodyBones)i).ToString());
            }
            var text = string.Join(", ", names);
            if (total > names.Count)
                text += Format(" (+{0:N0} more)", total - names.Count);
            return text;
        }

        internal static void Open(
            Rect activatorScreenRect,
            UnityEngine.Object targetObject,
            string maskPropertyPath,
            string? title = null,
            Action? onChanged = null,
            Renderer? expectedRenderer = null,
            string? expectedRendererPath = null,
            bool checkEntry = false)
        {
            CloseActive();
            var window = CreateInstance<HumanoidBoneMaskPickerWindow>();
            activeWindow = window;
            window.titleContent = new GUIContent(string.IsNullOrEmpty(title) ? Tr("Joint Protection Bones") : title);
            window.targetObject = targetObject;
            window.propertyPath = maskPropertyPath;
            window.expectedRenderer = expectedRenderer;
            window.expectedRendererPath = expectedRendererPath;
            window.hasExpectedEntry = checkEntry || expectedRenderer != null || expectedRendererPath != null;
            window.onChanged = onChanged;
            window.focusSearch = true;
            window.ShowAsDropDown(activatorScreenRect, new Vector2(Mathf.Max(360f, activatorScreenRect.width), 440f));
        }

        private static bool MatchesBoundEntry(
            SerializedProperty prop,
            bool checkEntry,
            Renderer? expectedRenderer,
            string? expectedRendererPath)
        {
            if (!checkEntry) return true;
            if (prop.serializedObject.targetObject is not MeshiaCascadingAvatarMeshSimplifier cascade)
                return true;
            var match = EntryIndexRegex.Match(prop.propertyPath);
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var index) ||
                index < 0 || index >= cascade.Entries.Count)
                return false;
            var entry = cascade.Entries[index];
            var currentRenderer = entry.GetTargetRenderer(cascade);
            if (expectedRenderer != null)
                return currentRenderer == expectedRenderer;
            if (currentRenderer != null || string.IsNullOrEmpty(expectedRendererPath))
                return false;
            if (!string.Equals(entry.RendererObjectReference.referencePath, expectedRendererPath, StringComparison.Ordinal))
                return false;
            // Reject ambiguous duplicate missing-renderer paths that cannot be distinguished after reordering.
            var matchCount = 0;
            for (var i = 0; i < cascade.Entries.Count; i++)
            {
                if (cascade.Entries[i].GetTargetRenderer(cascade) == null &&
                    string.Equals(cascade.Entries[i].RendererObjectReference.referencePath, expectedRendererPath, StringComparison.Ordinal))
                {
                    if (++matchCount > 1) return false;
                }
            }
            return true;
        }

        private static bool ApplyMaskCore(SerializedObject serialized, SerializedProperty prop, ulong nextMask, Action? onChanged)
        {
            var clean = nextMask & AllValidBonesMask;
            if (prop.ulongValue == clean) return false;
            prop.ulongValue = clean;
            serialized.ApplyModifiedProperties();
            onChanged?.Invoke();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            return true;
        }

        internal static bool WriteMask(
            UnityEngine.Object targetObject,
            string propertyPath,
            ulong nextMask,
            Action? onChanged = null,
            Renderer? expectedRenderer = null,
            string? expectedRendererPath = null,
            bool checkEntry = false)
        {
            if (targetObject == null) return false;
            using var serialized = new SerializedObject(targetObject);
            serialized.UpdateIfRequiredOrScript();
            var prop = serialized.FindProperty(propertyPath);
            if (prop == null) return false;
            var shouldCheck = checkEntry || expectedRenderer != null || expectedRendererPath != null;
            if (!MatchesBoundEntry(prop, shouldCheck, expectedRenderer, expectedRendererPath))
                return false;
            return ApplyMaskCore(serialized, prop, nextMask, onChanged);
        }

        private void OnGUI()
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Close();
                return;
            }

            if (targetObject == null)
            {
                Close();
                return;
            }

            using var serialized = new SerializedObject(targetObject);
            serialized.UpdateIfRequiredOrScript();
            var prop = serialized.FindProperty(propertyPath);
            if (prop == null || !MatchesBoundEntry(prop, hasExpectedEntry, expectedRenderer, expectedRendererPath))
            {
                Close();
                return;
            }

            var currentMask = prop.ulongValue & AllValidBonesMask;

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUI.SetNextControlName("MeshiaHumanoidBoneSearch");
            search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField);
            if (focusSearch)
            {
                EditorGUI.FocusTextInControl("MeshiaHumanoidBoneSearch");
                focusSearch = false;
            }
            if (!string.IsNullOrEmpty(search) && GUILayout.Button("×", EditorStyles.toolbarButton, GUILayout.Width(20)))
            {
                search = string.Empty;
                GUI.FocusControl(null);
            }
            EditorGUILayout.EndHorizontal();

            // Quick anatomical presets
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(Tr("Default joints"), EditorStyles.miniButton))
                ApplyMask(serialized, prop, MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultJointBones);
            if (GUILayout.Button(Tr("Hands & fingers"), EditorStyles.miniButton))
                ApplyMask(serialized, prop, MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones);
            if (GUILayout.Button(Tr("Limbs"), EditorStyles.miniButton))
                ApplyMask(serialized, prop, LimbBonesMask);
            EditorGUILayout.EndHorizontal();

            // Filter & batch selection actions
            var shownMask = 0ul;
            var shownCount = 0;
            for (var g = 0; g < Groups.Length; g++)
            {
                var bones = Groups[g].Bones;
                for (var b = 0; b < bones.Length; b++)
                {
                    if (MatchesFilter(bones[b], currentMask))
                    {
                        shownMask |= 1ul << (int)bones[b];
                        shownCount++;
                    }
                }
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(Tr("Select shown"), EditorStyles.miniButton))
                ApplyMask(serialized, prop, currentMask | shownMask);
            if (GUILayout.Button(Tr("Clear shown"), EditorStyles.miniButton))
                ApplyMask(serialized, prop, currentMask & ~shownMask);
            if (GUILayout.Button(Tr("Clear all"), EditorStyles.miniButton))
                ApplyMask(serialized, prop, 0ul);
            selectedOnly = GUILayout.Toggle(selectedOnly, Tr("Selected only"), EditorStyles.miniButton);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.LabelField(
                Format("{0:N0} / {1:N0} selected · {2:N0} shown", CountBits(currentMask), (int)HumanBodyBones.LastBone, shownCount),
                EditorStyles.miniLabel);

            var allLabel = Tr("All");
            var noneLabel = Tr("None");
            var allWidth = Mathf.Max(36f, EditorStyles.miniButton.CalcSize(new GUIContent(allLabel)).x + 6f);
            var noneWidth = Mathf.Max(44f, EditorStyles.miniButton.CalcSize(new GUIContent(noneLabel)).x + 6f);

            scrollPosition = EditorGUILayout.BeginScrollView(scrollPosition);
            for (var g = 0; g < Groups.Length; g++)
            {
                var group = Groups[g];
                var visibleBones = new List<HumanBodyBones>(group.Bones.Length);
                for (var b = 0; b < group.Bones.Length; b++)
                {
                    if (MatchesFilter(group.Bones[b], currentMask))
                        visibleBones.Add(group.Bones[b]);
                }
                if (visibleBones.Count == 0) continue;

                var selectedInGroup = CountBits(currentMask & group.Mask);
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(
                    $"{Tr(group.Label)} ({selectedInGroup}/{group.Bones.Length})",
                    EditorStyles.boldLabel);
                if (GUILayout.Button(allLabel, EditorStyles.miniButton, GUILayout.Width(allWidth)))
                    ApplyMask(serialized, prop, currentMask | group.Mask);
                if (GUILayout.Button(noneLabel, EditorStyles.miniButton, GUILayout.Width(noneWidth)))
                    ApplyMask(serialized, prop, currentMask & ~group.Mask);
                EditorGUILayout.EndHorizontal();

                EditorGUI.indentLevel++;
                for (var i = 0; i < visibleBones.Count; i++)
                {
                    var bone = visibleBones[i];
                    var bit = 1ul << (int)bone;
                    var wasSelected = (currentMask & bit) != 0ul;
                    var boneName = bone.ToString();
                    var isSelected = EditorGUILayout.ToggleLeft(new GUIContent(boneName, boneName), wasSelected);
                    if (isSelected != wasSelected)
                    {
                        currentMask = isSelected ? currentMask | bit : currentMask & ~bit;
                        ApplyMask(serialized, prop, currentMask);
                    }
                }
                EditorGUI.indentLevel--;
                EditorGUILayout.Space(4f);
            }
            EditorGUILayout.EndScrollView();
        }

        private bool MatchesFilter(HumanBodyBones bone, ulong currentMask)
        {
            if (selectedOnly && (currentMask & (1ul << (int)bone)) == 0ul)
                return false;
            if (!string.IsNullOrWhiteSpace(search) && !DecimationMasks.MatchesNameFilter(bone.ToString(), search))
                return false;
            return true;
        }

        private void ApplyMask(SerializedObject serialized, SerializedProperty prop, ulong nextMask)
            => ApplyMaskCore(serialized, prop, nextMask, onChanged);
    }
}

#endif
