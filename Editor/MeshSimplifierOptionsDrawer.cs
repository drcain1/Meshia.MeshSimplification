#nullable enable
using System;
using MeshiaKai.MeshSimplification.Editor.Localization;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
namespace MeshiaKai.MeshSimplification.Editor
{
    [CustomPropertyDrawer(typeof(MeshSimplifierOptions))]
    public class MeshSimplifierOptionsDrawer : PropertyDrawer
    {
        /// <summary>Shows only the settings used by the selected algorithm, including late-bound drawers.</summary>
        public static void SetAlgorithmVisibility(VisualElement root, MeshSimplificationTargetKind? kind)
        {
            var blender = kind == MeshSimplificationTargetKind.BlenderDecimateRatio;
            var uv = kind == MeshSimplificationTargetKind.UvLoopDissolveTriangleCount;
            var fa = kind == MeshSimplificationTargetKind.FaQemTriangleCount;
            root.EnableInClassList("meshia-options-blender", blender);
            root.EnableInClassList("meshia-options-uv", uv);
            root.EnableInClassList("meshia-options-fa", fa);
            root.EnableInClassList("meshia-options-meshia", kind.HasValue && !blender && !uv && !fa);
            root.EnableInClassList("meshia-options-mixed", !kind.HasValue);
        }

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var visualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(AssetDatabase.GUIDToAssetPath("b08a74ee48079e6fe0569bb359437103"));
            if (visualTreeAsset == null)
            {
                return new HelpBox(LocalizationProvider.Tr("Meshia options UI asset could not be loaded."), HelpBoxMessageType.Error);
            }

            var root = visualTreeAsset.CloneTree();

            Action refreshUvLabels = () => { };
            LocalizationProvider.Bind(root, () =>
            {
                LocalizationProvider.LocalizeBindedElements<MeshSimplifierOptions>(root);
                refreshUvLabels();
            });

            foreach (var field in root.Query<FloatField>().ToList())
            {
                if (field.bindingPath.StartsWith("FaQem.", StringComparison.Ordinal))
                {
                    LocalizationProvider.SetMinimum(field, field.bindingPath == "FaQem.PlaneAreaWeight" ? 0.000001f : 0f);
                }
                else if (field.bindingPath == "SkinningProtection.Strength")
                {
                    LocalizationProvider.SetMinimum(field, 0f);
                }
                else if (field.bindingPath == "SkinningProtection.MaxWeightDistance" ||
                         field.bindingPath == "SkinningProtection.MaxDiscardedWeight")
                {
                    LocalizationProvider.SetRange(field, 0f, 1f);
                }
            }

            root.BindProperty(property);

            // Keep the useful small tolerances spread across the track. The separate
            // numeric field retains the full supported range, including saved values
            // above the slider maximum; merely opening the drawer never clamps them.
            var deviation = property.FindPropertyRelative(nameof(MeshSimplifierOptions.FaQem))
                .FindPropertyRelative(nameof(FaQemOptions.MaxSurfaceDeviation));
            var deviationSlider = root.Q<Slider>("SurfaceDeviationSlider");
            var deviationField = root.Q<FloatField>("SurfaceDeviationField");
            void RefreshDeviation()
            {
                deviationSlider.showMixedValue = deviation.hasMultipleDifferentValues;
                deviationField.showMixedValue = deviation.hasMultipleDifferentValues;
                deviationSlider.SetValueWithoutNotify(Mathf.Clamp(deviation.floatValue, 0f, .005f));
                deviationField.SetValueWithoutNotify(deviation.floatValue);
            }
            void SetDeviation(float value)
            {
                if (!float.IsNaN(value) && !float.IsInfinity(value))
                {
                    EnsureFaQemVersionOneInitialized(property);
                    deviation.floatValue = Mathf.Clamp(value, 0f, .1f);
                    property.serializedObject.ApplyModifiedProperties();
                }
                RefreshDeviation();
            }
            deviationSlider.RegisterValueChangedCallback(evt => SetDeviation(Mathf.Round(evt.newValue * 100000f) / 100000f));
            deviationField.RegisterValueChangedCallback(evt => SetDeviation(evt.newValue));
            root.TrackPropertyValue(deviation, _ => RefreshDeviation());
            RefreshDeviation();

            var faQemPropertyForUv = property.FindPropertyRelative(nameof(MeshSimplifierOptions.FaQem));
            var uvEnabled = faQemPropertyForUv.FindPropertyRelative(nameof(FaQemOptions.ExperimentalUvEnabled));
            var uvJoint = faQemPropertyForUv.FindPropertyRelative(nameof(FaQemOptions.ExperimentalJointUv));
            var uvWeight = faQemPropertyForUv.FindPropertyRelative(nameof(FaQemOptions.ExperimentalUvWeight));
            var uvToggle = root.Q<Toggle>("ExperimentalUvToggle");
            var uvControls = root.Q<VisualElement>("UvPreservationControls");
            var uvSlider = root.Q<SliderInt>("UvStrengthSlider");
            var uvPreset = root.Q<DropdownField>("UvStrengthPreset");
            var uvNumber = root.Q<FloatField>("ExperimentalUvWeightField");
            var uvWeights = new[] { 1000f, 5000f, 10000f };
            var uvNames = new[] { "Low", "Medium", "High" };
            void RefreshUvControls()
            {
                uvToggle.showMixedValue = uvEnabled.hasMultipleDifferentValues;
                uvNumber.showMixedValue = uvWeight.hasMultipleDifferentValues;
                uvToggle.SetValueWithoutNotify(uvEnabled.boolValue);
                uvNumber.SetValueWithoutNotify(uvWeight.floatValue);
                uvControls.style.display = uvEnabled.boolValue || uvEnabled.hasMultipleDifferentValues ? DisplayStyle.Flex : DisplayStyle.None;
                var preset = Array.IndexOf(uvWeights, uvWeight.floatValue);
                // A custom value has no exact slider position. Display the nearest
                // preset, but keep its Custom label and never rewrite the saved value.
                var position = preset >= 0 ? preset : uvWeight.floatValue < 3000f ? 0 : uvWeight.floatValue < 7500f ? 1 : 2;
                uvSlider.SetValueWithoutNotify(position);
                uvPreset.choices = preset >= 0
                    ? new System.Collections.Generic.List<string>(uvNames)
                    : new System.Collections.Generic.List<string> { "Low", "Medium", "High", "Custom" };
                uvPreset.SetValueWithoutNotify(preset >= 0 ? uvNames[preset] : "Custom");
            }
            refreshUvLabels = RefreshUvControls;
            uvToggle.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != uvToggle) return;
                EnsureFaQemVersionOneInitialized(property);
                uvEnabled.boolValue = evt.newValue;
                if (evt.newValue)
                {
                    // Explicitly enabling the combined control selects the current
                    // method. Passive binding/localization never migrates legacy data.
                    uvJoint.boolValue = true;
                    if (!(uvWeight.floatValue > 0) || float.IsInfinity(uvWeight.floatValue))
                        uvWeight.floatValue = FaQemOptions.Default.ExperimentalUvWeight;
                }
                property.serializedObject.ApplyModifiedProperties();
                RefreshUvControls();
            });
            uvSlider.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != uvSlider) return;
                EnsureFaQemVersionOneInitialized(property);
                uvWeight.floatValue = uvWeights[Mathf.Clamp(evt.newValue, 0, 2)];
                property.serializedObject.ApplyModifiedProperties();
                RefreshUvControls();
            });
            uvPreset.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != uvPreset) return;
                var preset = Array.IndexOf(uvNames, evt.newValue);
                if (preset < 0) return;
                EnsureFaQemVersionOneInitialized(property);
                uvWeight.floatValue = uvWeights[preset];
                property.serializedObject.ApplyModifiedProperties();
                RefreshUvControls();
            });
            root.TrackPropertyValue(uvEnabled, _ => RefreshUvControls());
            root.TrackPropertyValue(uvJoint, _ => RefreshUvControls());
            root.TrackPropertyValue(uvWeight, _ => RefreshUvControls());
            RefreshUvControls();

            var enableSmartLinkToggle = root.Q<Toggle>("EnableSmartLinkToggle");
            var enableSmartLinkProperty = property.FindPropertyRelative(nameof(MeshSimplifierOptions.EnableSmartLink));
            var smartLinkOptionsGroup = root.Q<GroupBox>("SmartLinkOptionsGroup");
            var faQemOptionsGroup = root.Q<Foldout>("FaQemOptionsGroup");
            var skinningProtectionEnabled = root.Q<Toggle>("SkinningProtectionEnabled");
            var skinningProtectionAuto = root.Q<Toggle>("SkinningProtectionAuto");
            var skinningProtectionProperty = property.FindPropertyRelative(nameof(MeshSimplifierOptions.SkinningProtection));
            var skinningProtectionPolicy = skinningProtectionProperty.FindPropertyRelative(nameof(SkinningProtectionOptions.Policy));
            var resetOptionsButton = root.Q<Button>("ResetOptionsButton");

            void RefreshSmartLinkVisibility()
            {
                smartLinkOptionsGroup.style.display =
                    enableSmartLinkProperty.boolValue || enableSmartLinkProperty.hasMultipleDifferentValues
                        ? DisplayStyle.Flex : DisplayStyle.None;
            }
            RefreshSmartLinkVisibility();
            root.TrackPropertyValue(enableSmartLinkProperty, _ => RefreshSmartLinkVisibility());

            skinningProtectionEnabled.RegisterValueChangedCallback(changeEvent =>
            {
                if (changeEvent.target != skinningProtectionEnabled) return;
                var protection = property.FindPropertyRelative(nameof(MeshSimplifierOptions.SkinningProtection));
                if (changeEvent.newValue &&
                    protection.FindPropertyRelative(nameof(SkinningProtectionOptions.Strength)).floatValue == 0f &&
                    protection.FindPropertyRelative(nameof(SkinningProtectionOptions.MaxWeightDistance)).floatValue == 0f &&
                    protection.FindPropertyRelative(nameof(SkinningProtectionOptions.MaxDiscardedWeight)).floatValue == 0f)
                {
                    WriteSkinningProtectionDefaults(protection, SkinningProtectionOptions.Default);
                }
                skinningProtectionPolicy.enumValueIndex = changeEvent.newValue
                    ? (int)SkinningProtectionPolicy.On
                    : (int)SkinningProtectionPolicy.Off;
                protection.FindPropertyRelative(nameof(SkinningProtectionOptions.Enabled)).boolValue = changeEvent.newValue;
                skinningProtectionAuto.SetValueWithoutNotify(false);
                property.serializedObject.ApplyModifiedProperties();
                RefreshSkinningProtection();
            });

            skinningProtectionAuto.RegisterValueChangedCallback(changeEvent =>
            {
                if (changeEvent.target != skinningProtectionAuto) return;
                var protection = property.FindPropertyRelative(nameof(MeshSimplifierOptions.SkinningProtection));
                var wasLegacy = skinningProtectionPolicy.enumValueIndex == (int)SkinningProtectionPolicy.Legacy;
                if (changeEvent.newValue && wasLegacy &&
                    protection.FindPropertyRelative(nameof(SkinningProtectionOptions.Strength)).floatValue == 0f &&
                    protection.FindPropertyRelative(nameof(SkinningProtectionOptions.MaxWeightDistance)).floatValue == 0f &&
                    protection.FindPropertyRelative(nameof(SkinningProtectionOptions.MaxDiscardedWeight)).floatValue == 0f)
                {
                    WriteSkinningProtectionDefaults(protection, SkinningProtectionOptions.Default);
                }
                skinningProtectionPolicy.enumValueIndex = changeEvent.newValue
                    ? (int)SkinningProtectionPolicy.AutoDeforming
                    : ((skinningProtectionPolicy.enumValueIndex == (int)SkinningProtectionPolicy.Auto || skinningProtectionPolicy.enumValueIndex == (int)SkinningProtectionPolicy.AutoDeforming)
                        ? (int)SkinningProtectionPolicy.Off
                        : (skinningProtectionEnabled.value ? (int)SkinningProtectionPolicy.On : (int)SkinningProtectionPolicy.Off));
                property.serializedObject.ApplyModifiedProperties();
                RefreshSkinningProtection();
            });

            // Binding the legacy Enabled field directly dispatches change
            // events during refresh and can overwrite Auto or explicit On.
            // Display the resolved policy without treating refresh as input.
            void RefreshSkinningProtection()
            {
                var protection = property.FindPropertyRelative(nameof(MeshSimplifierOptions.SkinningProtection));
                var mixedPolicy = skinningProtectionPolicy.hasMultipleDifferentValues;
                var policy = (SkinningProtectionPolicy)skinningProtectionPolicy.enumValueIndex;
                var automatic = !mixedPolicy && (policy == SkinningProtectionPolicy.Auto || policy == SkinningProtectionPolicy.AutoDeforming);
                root.Q<HelpBox>("LegacyAutomaticProtectionHelp").style.display = !mixedPolicy && policy == SkinningProtectionPolicy.Auto ? DisplayStyle.Flex : DisplayStyle.None;
                root.Q<Label>("AutomaticJointProtectionHelp").style.display = !mixedPolicy && policy == SkinningProtectionPolicy.AutoDeforming ? DisplayStyle.Flex : DisplayStyle.None;
                skinningProtectionAuto.showMixedValue = mixedPolicy;
                skinningProtectionAuto.SetValueWithoutNotify(automatic);
                var enabledProp = protection.FindPropertyRelative(nameof(SkinningProtectionOptions.Enabled));
                skinningProtectionEnabled.showMixedValue = mixedPolicy || (policy == SkinningProtectionPolicy.Legacy && enabledProp.hasMultipleDifferentValues);
                skinningProtectionEnabled.SetValueWithoutNotify(policy == SkinningProtectionPolicy.On ||
                    (policy == SkinningProtectionPolicy.Legacy && enabledProp.boolValue));
                skinningProtectionEnabled.SetEnabled(!automatic);
                // Auto resolves against renderer bone data during preview/build.
                // An unchecked manual override is not its effective protection state.
                skinningProtectionEnabled.style.display = automatic ? DisplayStyle.None : DisplayStyle.Flex;
            }
            root.TrackPropertyValue(skinningProtectionPolicy, _ => RefreshSkinningProtection());
            root.TrackPropertyValue(skinningProtectionProperty.FindPropertyRelative(nameof(SkinningProtectionOptions.Enabled)), _ => RefreshSkinningProtection());
            RefreshSkinningProtection();

            void RefreshAfterUndo()
            {
                try
                {
                    if (property?.serializedObject?.targetObject == null) return;
                    property.serializedObject.UpdateIfRequiredOrScript();
                    RefreshDeviation();
                    RefreshUvControls();
                    RefreshSkinningProtection();
                    RefreshSmartLinkVisibility();
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                catch (NullReferenceException) { }
            }
            root.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                Undo.undoRedoPerformed -= RefreshAfterUndo;
                Undo.undoRedoPerformed += RefreshAfterUndo;
            });
            root.RegisterCallback<DetachFromPanelEvent>(_ => Undo.undoRedoPerformed -= RefreshAfterUndo);

            faQemOptionsGroup.RegisterValueChangedCallback(changeEvent =>
            {
                if (changeEvent.target != faQemOptionsGroup || !changeEvent.newValue)
                {
                    return;
                }

                if (EnsureFaQemVersionOneInitialized(property))
                {
                    RefreshDeviation();
                    RefreshUvControls();
                }
            });

            // Also ensure version == 0 targets in a mixed multi-object selection are initialized
            // before any direct FA-QEM child toggle/field writes to them (e.g. PreserveHairStrands).
            faQemOptionsGroup.RegisterCallback<ChangeEvent<bool>>(evt =>
            {
                if (evt.target == faQemOptionsGroup) return;
                if (EnsureFaQemVersionOneInitialized(property))
                {
                    RefreshDeviation();
                    RefreshUvControls();
                }
            }, TrickleDown.TrickleDown);
            faQemOptionsGroup.RegisterCallback<ChangeEvent<float>>(evt =>
            {
                if (EnsureFaQemVersionOneInitialized(property))
                {
                    RefreshDeviation();
                    RefreshUvControls();
                }
            }, TrickleDown.TrickleDown);

            enableSmartLinkToggle.RegisterValueChangedCallback(changeEvent =>
            {
                if (changeEvent.target != enableSmartLinkToggle) return;
                smartLinkOptionsGroup.style.display = changeEvent.newValue ? DisplayStyle.Flex : DisplayStyle.None;
            });

            resetOptionsButton.clicked += () =>
            {
                WriteMeshSimplifierOptions(property, MeshSimplifierOptions.ConservativeAvatar);
                const string optionsSuffix = ".Options";
                if (property.propertyPath.EndsWith(optionsSuffix, StringComparison.Ordinal))
                {
                    var parentPath = property.propertyPath.Substring(0, property.propertyPath.Length - optionsSuffix.Length);
                    var allowBelowProp = property.serializedObject.FindProperty(parentPath + ".AllowBelowProtectionFloor");
                    if (allowBelowProp != null) allowBelowProp.boolValue = false;
                    var backupHasProp = property.serializedObject.FindProperty(parentPath + ".ProtectionCycleBackup.HasBackup");
                    if (backupHasProp != null) backupHasProp.boolValue = false;
                }
                property.serializedObject.ApplyModifiedProperties();
                RefreshDeviation();
                RefreshUvControls();
                RefreshSkinningProtection();
                RefreshSmartLinkVisibility();
            };

            return root;
        }

        private static void WriteSkinningProtectionDefaults(SerializedProperty protection, SkinningProtectionOptions defaults)
        {
            protection.FindPropertyRelative(nameof(SkinningProtectionOptions.Strength)).floatValue = defaults.Strength;
            protection.FindPropertyRelative(nameof(SkinningProtectionOptions.MaxWeightDistance)).floatValue = defaults.MaxWeightDistance;
            protection.FindPropertyRelative(nameof(SkinningProtectionOptions.MaxDiscardedWeight)).floatValue = defaults.MaxDiscardedWeight;
        }

        private static bool EnsureFaQemVersionOneInitialized(SerializedProperty optionsProperty)
        {
            var faQemProperty = optionsProperty.FindPropertyRelative(nameof(MeshSimplifierOptions.FaQem));
            var versionProperty = faQemProperty?.FindPropertyRelative("version");
            if (versionProperty == null) return false;
            if (!versionProperty.hasMultipleDifferentValues)
            {
                if (versionProperty.intValue != 0) return false;
                WriteFaQemOptions(faQemProperty!, FaQemOptions.Default);
                optionsProperty.serializedObject.ApplyModifiedProperties();
                return true;
            }

            // Mixed multi-object selection (some version == 0, some version == 1): initialize only
            // the legacy version == 0 targets individually without overwriting version == 1 targets.
            var anyInitialized = false;
            var targets = optionsProperty.serializedObject.targetObjects;
            var faQemPath = faQemProperty!.propertyPath;
            for (var i = 0; i < targets.Length; i++)
            {
                var target = targets[i];
                if (target == null) continue;
                using var single = new SerializedObject(target);
                var singleFaQem = single.FindProperty(faQemPath);
                var singleVersion = singleFaQem?.FindPropertyRelative("version");
                if (singleVersion != null && singleVersion.intValue == 0)
                {
                    WriteFaQemOptions(singleFaQem!, FaQemOptions.Default);
                    single.ApplyModifiedProperties();
                    anyInitialized = true;
                }
            }
            if (anyInitialized) optionsProperty.serializedObject.Update();
            return anyInitialized;
        }

        private static void WriteFaQemOptions(SerializedProperty faQemProperty, FaQemOptions options)
        {
            var version = faQemProperty.FindPropertyRelative("version");
            if (version != null) version.intValue = 1;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.PlaneAreaWeight)).floatValue = options.PlaneAreaWeight;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.BoundaryWeight)).floatValue = options.BoundaryWeight;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.NormalWeight)).floatValue = options.NormalWeight;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.AreaWeight)).floatValue = options.AreaWeight;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.UseInverseAreaWeighting)).boolValue = options.UseInverseAreaWeighting;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.PreserveAttributeSeams)).boolValue = options.PreserveAttributeSeams;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.AllowWeldedSeamCollapse)).boolValue = options.AllowWeldedSeamCollapse;
            if (faQemProperty.FindPropertyRelative(nameof(FaQemOptions.PreserveHairStrands)) is { } preserveHair)
                preserveHair.boolValue = options.PreserveHairStrands;
            if (faQemProperty.FindPropertyRelative(nameof(FaQemOptions.PreserveFacialBlendShapes)) is { } preserveFacial)
                preserveFacial.boolValue = options.PreserveFacialBlendShapes;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.MinNormalDot)).floatValue = options.MinNormalDot;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.MaxSurfaceDeviation)).floatValue = options.MaxSurfaceDeviation;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.ExperimentalUvEnabled)).boolValue = options.ExperimentalUvEnabled;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.ExperimentalJointUv)).boolValue = options.ExperimentalJointUv;
            faQemProperty.FindPropertyRelative(nameof(FaQemOptions.ExperimentalUvWeight)).floatValue = options.ExperimentalUvWeight;
            if (faQemProperty.FindPropertyRelative(nameof(FaQemOptions.AllowRelaxedFallback)) is { } allowRelaxed)
                allowRelaxed.boolValue = options.AllowRelaxedFallback;
        }

        private static void WriteMeshSimplifierOptions(SerializedProperty property, MeshSimplifierOptions options)
        {
            property.FindPropertyRelative(nameof(MeshSimplifierOptions.AllowUnsafeGeometry)).boolValue = options.AllowUnsafeGeometry;
            property.FindPropertyRelative(nameof(MeshSimplifierOptions.PreserveBorderEdges)).boolValue = options.PreserveBorderEdges;
            property.FindPropertyRelative(nameof(MeshSimplifierOptions.PreserveSurfaceCurvature)).boolValue = options.PreserveSurfaceCurvature;
            property.FindPropertyRelative(nameof(MeshSimplifierOptions.UseBarycentricCoordinateInterpolation)).boolValue = options.UseBarycentricCoordinateInterpolation;
            property.FindPropertyRelative(nameof(MeshSimplifierOptions.EnableSmartLink)).boolValue = options.EnableSmartLink;
            property.FindPropertyRelative(nameof(MeshSimplifierOptions.MinNormalDot)).floatValue = options.MinNormalDot;
            property.FindPropertyRelative(nameof(MeshSimplifierOptions.VertexLinkDistance)).floatValue = options.VertexLinkDistance;
            property.FindPropertyRelative(nameof(MeshSimplifierOptions.VertexLinkMinNormalDot)).floatValue = options.VertexLinkMinNormalDot;
            property.FindPropertyRelative(nameof(MeshSimplifierOptions.VertexLinkColorDistance)).floatValue = options.VertexLinkColorDistance;
            property.FindPropertyRelative(nameof(MeshSimplifierOptions.VertexLinkUvDistance)).floatValue = options.VertexLinkUvDistance;
            var skin = property.FindPropertyRelative(nameof(MeshSimplifierOptions.SkinningProtection));
            skin.FindPropertyRelative(nameof(SkinningProtectionOptions.Enabled)).boolValue = options.SkinningProtection.Enabled;
            skin.FindPropertyRelative(nameof(SkinningProtectionOptions.Policy)).enumValueIndex = (int)options.SkinningProtection.Policy;
            skin.FindPropertyRelative(nameof(SkinningProtectionOptions.PreserveJointTransitions)).boolValue = options.SkinningProtection.PreserveJointTransitions;
            WriteSkinningProtectionDefaults(skin, options.SkinningProtection);
            WriteFaQemOptions(property.FindPropertyRelative(nameof(MeshSimplifierOptions.FaQem)), options.FaQem);
        }
    }
}
