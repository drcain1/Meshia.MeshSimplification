#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using static MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    [CustomPropertyDrawer(typeof(DecimationMask))]
    internal sealed class DecimationMaskDrawer : PropertyDrawer
    {
        private const float Row = 21;
        private static readonly Regex EntryIndexRegex = new(@"Entries\.Array\.data\[(\d+)\]", RegexOptions.Compiled);
        private static readonly Type? PainterType = Type.GetType("net.nekobako.MaskTextureEditor.Editor.Window, net.nekobako.MaskTextureEditor.Editor");
        private static readonly MethodInfo? TryOpenMethod = PainterType?.GetMethod(
            "TryOpen",
            new[] { typeof(Texture2D), typeof(Renderer), typeof(int?), typeof(string) });
        private static readonly Type? PainterUtilityType = Type.GetType("net.nekobako.MaskTextureEditor.Editor.Utility, net.nekobako.MaskTextureEditor.Editor");
        private static readonly MethodInfo? CreateTextureMethod = PainterUtilityType?.GetMethod(
            "CreateTexture",
            BindingFlags.Public | BindingFlags.Static,
            null,
            new[] { typeof(Vector2Int), typeof(Color) },
            null);

        private sealed class ProtectedAreasBindingState
        {
            internal Func<SerializedProperty?>? ResolveProperty;
            internal ListView? BoundListView;
        }

        private static readonly ConditionalWeakTable<PropertyField, ProtectedAreasBindingState> ProtectedAreasBindings = new();

        /// <summary>
        /// Ensures newly added entries in a bound ProtectedAreas PropertyField receive
        /// DecimationMask's C# defaults instead of Unity's zero-initialized or duplicated values.
        /// </summary>
        internal static void BindProtectedAreasDefaults(PropertyField? field, Func<SerializedProperty?> resolveProperty)
        {
            if (field == null) return;
            if (!ProtectedAreasBindings.TryGetValue(field, out var state))
            {
                state = new ProtectedAreasBindingState();
                ProtectedAreasBindings.Add(field, state);
                field.RegisterCallback<AttachToPanelEvent>(_ => HookProtectedAreasListView(field, state));
                field.RegisterCallback<GeometryChangedEvent>(_ => HookProtectedAreasListView(field, state));
                field.RegisterCallback<PointerDownEvent>(_ => HookProtectedAreasListView(field, state), TrickleDown.TrickleDown);
                field.RegisterCallback<FocusInEvent>(_ => HookProtectedAreasListView(field, state), TrickleDown.TrickleDown);
            }
            state.ResolveProperty = resolveProperty;
            HookProtectedAreasListView(field, state);
        }

        private static void HookProtectedAreasListView(PropertyField field, ProtectedAreasBindingState state)
        {
            var listView = field.Q<ListView>();
            if (listView == null)
                return;
            if (listView.showFoldoutHeader && !string.IsNullOrEmpty(field.label) && listView.headerTitle != field.label)
                listView.headerTitle = field.label;
            if (ReferenceEquals(state.BoundListView, listView))
                return;
            state.BoundListView = listView;
            listView.itemsAdded += indices =>
            {
                CloseActiveBonePickers();
                InitializeAddedMasks(state.ResolveProperty?.Invoke(), indices);
            };
            listView.itemsRemoved += _ => CloseActiveBonePickers();
            listView.itemIndexChanged += (_, _) => CloseActiveBonePickers();
        }

        internal static bool HasNonSingularScale(Transform transform)
        {
            var s = transform.lossyScale;
            return Mathf.Abs(s.x) >= 1e-6f && Mathf.Abs(s.y) >= 1e-6f && Mathf.Abs(s.z) >= 1e-6f;
        }

        internal static void CloseActiveBonePickers()
        {
            BoneWeightMaskPickerWindow.CloseActive();
            BoneWeightScenePicker.Stop();
        }

        internal static string GetParentArrayPath(string maskPropertyPath)
        {
            const string marker = ".Array.data[";
            var idx = maskPropertyPath.LastIndexOf(marker, StringComparison.Ordinal);
            return idx > 0 ? maskPropertyPath.Substring(0, idx) : string.Empty;
        }

        internal static string ComputeMaskIdentityFingerprint(SerializedProperty maskProp)
        {
            var sb = new StringBuilder();
            void AppendStr(string? s)
            {
                if (string.IsNullOrEmpty(s)) sb.Append("0:,");
                else sb.Append(s!.Length).Append(':').Append(s).Append(',');
            }
            var enabled = maskProp.FindPropertyRelative(nameof(DecimationMask.Enabled));
            var kind = maskProp.FindPropertyRelative(nameof(DecimationMask.Kind));
            var mode = maskProp.FindPropertyRelative(nameof(DecimationMask.BoneWeightMode));
            var names = maskProp.FindPropertyRelative(nameof(DecimationMask.BoneNames));
            var filter = maskProp.FindPropertyRelative(nameof(DecimationMask.BoneNameFilter));
            var includeChildren = maskProp.FindPropertyRelative(nameof(DecimationMask.IncludeChildBones));
            var threshold = maskProp.FindPropertyRelative(nameof(DecimationMask.BoneWeightThreshold));
            var expand = maskProp.FindPropertyRelative(nameof(DecimationMask.BoneWeightExpandRadius));
            sb.Append(enabled != null && enabled.boolValue ? '1' : '0').Append('|');
            sb.Append(kind != null ? kind.enumValueIndex : -1).Append('|');
            sb.Append(mode != null ? mode.enumValueIndex : -1).Append('|');
            sb.Append(includeChildren != null && includeChildren.boolValue ? '1' : '0').Append('|');
            sb.Append((threshold != null ? threshold.floatValue : 0f).ToString("R", CultureInfo.InvariantCulture)).Append('|');
            sb.Append((expand != null ? expand.floatValue : 0f).ToString("R", CultureInfo.InvariantCulture)).Append('|');
            AppendStr(filter != null ? filter.stringValue : null);
            sb.Append('|');
            if (names != null)
            {
                sb.Append(names.arraySize).Append(':');
                for (var i = 0; i < names.arraySize; i++)
                    AppendStr(names.GetArrayElementAtIndex(i).stringValue);
            }
            return sb.ToString();
        }

        internal static void InitializeAddedMasks(SerializedProperty? arrayProperty, IEnumerable<int> addedIndices)
        {
            if (arrayProperty == null || !arrayProperty.isArray || arrayProperty.serializedObject.targetObject == null)
                return;
            var addedCount = 0;
            foreach (var _ in addedIndices) addedCount++;
            if (addedCount <= 0)
                return;

            var serializedObject = arrayProperty.serializedObject;
            serializedObject.Update();
            if (arrayProperty.hasMultipleDifferentValues)
                return;
            var size = arrayProperty.arraySize;
            if (size <= 0)
                return;

            var start = Math.Max(0, size - addedCount);
            for (var i = start; i < size; i++)
                InitializeMaskDefaults(arrayProperty.GetArrayElementAtIndex(i));

            serializedObject.ApplyModifiedProperties();
            DecimationMasks.Clear();
            SceneView.RepaintAll();
        }

        internal static void InitializeMaskDefaults(SerializedProperty maskProperty)
        {
            var enabled = maskProperty.FindPropertyRelative(nameof(DecimationMask.Enabled));
            if (enabled != null) enabled.boolValue = true;
            var kind = maskProperty.FindPropertyRelative(nameof(DecimationMask.Kind));
            if (kind != null) kind.enumValueIndex = (int)DecimationMaskKind.PaintedTexture;
            var slot = maskProperty.FindPropertyRelative(nameof(DecimationMask.MaterialSlot));
            if (slot != null) slot.intValue = 0;
            var texture = maskProperty.FindPropertyRelative(nameof(DecimationMask.Texture));
            if (texture != null) texture.objectReferenceValue = null;
            var sourceMesh = maskProperty.FindPropertyRelative(nameof(DecimationMask.SourceMesh));
            if (sourceMesh != null) sourceMesh.objectReferenceValue = null;
            var blendShapeMode = maskProperty.FindPropertyRelative(nameof(DecimationMask.BlendShapeMode));
            if (blendShapeMode != null) blendShapeMode.enumValueIndex = (int)BlendShapeProtectionMode.Selected;
            var blendShapeNames = maskProperty.FindPropertyRelative(nameof(DecimationMask.BlendShapeNames));
            if (blendShapeNames != null) blendShapeNames.ClearArray();
            var blendShapeFilter = maskProperty.FindPropertyRelative(nameof(DecimationMask.BlendShapeFilter));
            if (blendShapeFilter != null) blendShapeFilter.stringValue = string.Empty;
            var threshold = maskProperty.FindPropertyRelative(nameof(DecimationMask.BlendShapeDeltaThreshold));
            if (threshold != null) threshold.floatValue = DecimationMask.DefaultBlendShapeDeltaThreshold;
            var expand = maskProperty.FindPropertyRelative(nameof(DecimationMask.BlendShapeExpandRadius));
            if (expand != null) expand.floatValue = 0f;
            var slotIndices = maskProperty.FindPropertyRelative(nameof(DecimationMask.MaterialSlotIndices));
            if (slotIndices != null) slotIndices.ClearArray();
            var boneMode = maskProperty.FindPropertyRelative(nameof(DecimationMask.BoneWeightMode));
            if (boneMode != null) boneMode.enumValueIndex = (int)BoneWeightProtectionMode.Selected;
            var boneNames = maskProperty.FindPropertyRelative(nameof(DecimationMask.BoneNames));
            if (boneNames != null) boneNames.ClearArray();
            var boneFilter = maskProperty.FindPropertyRelative(nameof(DecimationMask.BoneNameFilter));
            if (boneFilter != null) boneFilter.stringValue = string.Empty;
            var includeChildBones = maskProperty.FindPropertyRelative(nameof(DecimationMask.IncludeChildBones));
            if (includeChildBones != null) includeChildBones.boolValue = false;
            var boneThreshold = maskProperty.FindPropertyRelative(nameof(DecimationMask.BoneWeightThreshold));
            if (boneThreshold != null) boneThreshold.floatValue = DecimationMask.DefaultBoneWeightThreshold;
            var boneExpand = maskProperty.FindPropertyRelative(nameof(DecimationMask.BoneWeightExpandRadius));
            if (boneExpand != null) boneExpand.floatValue = 0f;
        }

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            var kindProp = property.FindPropertyRelative(nameof(DecimationMask.Kind));
            if (kindProp != null && kindProp.hasMultipleDifferentValues)
                return Row * 3 + 6;
            var kind = kindProp != null ? (DecimationMaskKind)kindProp.enumValueIndex : DecimationMaskKind.PaintedTexture;
            var rows = kind switch
            {
                DecimationMaskKind.BlendShape => 9,
                DecimationMaskKind.MaterialSlots => 6,
                DecimationMaskKind.BoneWeights => 11,
                _ => 8,
            };
            return Row * rows + 6;
        }
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var serializedObject = property.serializedObject;
            var propertyPath = property.propertyPath;
            return new IMGUIContainer(() =>
            {
                try
                {
                    if (serializedObject == null || serializedObject.targetObject == null)
                        return;
                    serializedObject.UpdateIfRequiredOrScript();
                    var current = serializedObject.FindProperty(propertyPath);
                    if (current == null)
                        return;
                    OnGUI(EditorGUILayout.GetControlRect(false, GetPropertyHeight(current, GUIContent.none)), current, GUIContent.none);
                }
                catch (ObjectDisposedException)
                {
                }
                catch (InvalidOperationException)
                {
                } // The virtualized row was removed during this repaint or Undo shrank the array.
            });
        }

        public override void OnGUI(Rect rect, SerializedProperty property, GUIContent label)
        {
            property.serializedObject.UpdateIfRequiredOrScript();
            EditorGUI.BeginProperty(rect, label, property);
            try
            {
                var enabled = property.FindPropertyRelative(nameof(DecimationMask.Enabled));
                var kindProp = property.FindPropertyRelative(nameof(DecimationMask.Kind));
                var hasMixedKind = kindProp.hasMultipleDifferentValues;
                var kind = (DecimationMaskKind)kindProp.enumValueIndex;
                var isMulti = property.serializedObject.isEditingMultipleObjects;
                var renderer = isMulti ? null : FindRenderer(property);
                var mesh = renderer == null ? null : RendererUtility.GetMesh(renderer);
                var line = new Rect(rect.x, rect.y, rect.width, Row - 2);

                EditorGUI.BeginChangeCheck();
                var enabledLabel = hasMixedKind
                    ? Tr("Protect area")
                    : kind switch
                    {
                        DecimationMaskKind.BlendShape => Tr("Protect blendshape area"),
                        DecimationMaskKind.MaterialSlots => Tr("Protect material slots"),
                        DecimationMaskKind.BoneWeights => Tr("Protect bone weights"),
                        _ => Tr("Protect painted area"),
                    };
                EditorGUI.PropertyField(line, enabled, new GUIContent(enabledLabel));
                if (EditorGUI.EndChangeCheck())
                {
                    // IMGUIContainer does not apply SerializedProperty edits for us.
                    // Commit the toggle independently of the fields below.
                    property.serializedObject.ApplyModifiedProperties();
                    BoneWeightScenePicker.NotifyInPlaceMaskEdit(property);
                    DecimationMasks.Clear();
                    SceneView.RepaintAll();
                }

                line.y += Row;
                var prevMixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = hasMixedKind;
                DecimationMaskKind nextKind;
                bool kindChanged;
                try
                {
                    EditorGUI.BeginChangeCheck();
                    var kindLabels = new[] { Tr("Painted texture"), Tr("BlendShape"), Tr("Material slots"), Tr("Bone weights") };
                    nextKind = (DecimationMaskKind)EditorGUI.Popup(line, Tr("Mode"), (int)kind, kindLabels);
                    kindChanged = EditorGUI.EndChangeCheck();
                }
                finally
                {
                    EditorGUI.showMixedValue = prevMixed;
                }
                if (kindChanged && (hasMixedKind || nextKind != kind))
                {
                    if (hasMixedKind || kind == DecimationMaskKind.BoneWeights)
                        BoneWeightScenePicker.StopIfMatching(property.serializedObject.targetObject, property.propertyPath);
                    kindProp.enumValueIndex = (int)nextKind;
                    property.serializedObject.ApplyModifiedProperties();
                    DecimationMasks.Clear();
                    SceneView.RepaintAll();
                    kind = nextKind;
                    hasMixedKind = false;
                }

                line.y += Row;
                if (isMulti && hasMixedKind)
                {
                    EditorGUI.LabelField(
                        line,
                        new GUIContent(Tr("Multiple mask modes selected. Choose a Mode above to edit shared settings.")),
                        EditorStyles.miniLabel);
                    return;
                }
                if (kind == DecimationMaskKind.BlendShape)
                {
                    DrawBlendShapeGUI(line, property, enabled, renderer, mesh, isMulti);
                }
                else if (kind == DecimationMaskKind.MaterialSlots)
                {
                    DrawMaterialSlotsGUI(line, property, enabled, renderer, mesh, isMulti);
                }
                else if (kind == DecimationMaskKind.BoneWeights)
                {
                    DrawBoneWeightsGUI(line, property, enabled, renderer, mesh, isMulti);
                }
                else
                {
                    DrawPaintedTextureGUI(line, property, enabled, renderer, mesh, isMulti);
                }
            }
            finally
            {
                EditorGUI.EndProperty();
            }
        }

        private static void DrawPaintedTextureGUI(
            Rect line,
            SerializedProperty property,
            SerializedProperty enabled,
            Renderer? renderer,
            Mesh? mesh,
            bool isMulti)
        {
            var slot = property.FindPropertyRelative(nameof(DecimationMask.MaterialSlot));
            var texture = property.FindPropertyRelative(nameof(DecimationMask.Texture));

            EditorGUI.BeginChangeCheck();
            if (renderer != null && renderer.sharedMaterials.Length > 0)
            {
                var missingLabel = Tr("Missing material");
                var names = renderer.sharedMaterials.Select((m, i) => $"{i}: {(m == null ? missingLabel : m.name)}").ToArray();
                slot.intValue = EditorGUI.Popup(line, Tr("Material slot"), slot.intValue, names);
            }
            else
            {
                EditorGUI.PropertyField(line, slot, new GUIContent(Tr("Material slot")));
            }
            line.y += Row;
            EditorGUI.PropertyField(line, texture, new GUIContent(Tr("Mask texture")));
            line.y += Row;
            if (EditorGUI.EndChangeCheck())
            {
                if (!isMulti)
                {
                    property.FindPropertyRelative(nameof(DecimationMask.SourceMesh)).objectReferenceValue =
                        renderer == null ? null : RendererUtility.GetMesh(renderer);
                }
                property.serializedObject.ApplyModifiedProperties();
                DecimationMasks.Clear();
            }

            using (new EditorGUI.DisabledScope(renderer == null || isMulti))
            {
                var third = (line.width - 8) / 3;
                using (new EditorGUI.DisabledScope(PainterType == null))
                {
                    if (GUI.Button(new Rect(line.x, line.y, third, line.height), Tr("Create")))
                    {
                        var created = CreateTextureMethod?.Invoke(null, new object[] { new Vector2Int(1024, 1024), Color.black }) as Texture2D;
                        if (created != null)
                        {
                            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(created)) as TextureImporter;
                            if (importer != null)
                            {
                                importer.sRGBTexture = false;
                                importer.mipmapEnabled = false;
                                importer.textureCompression = TextureImporterCompression.Uncompressed;
                                importer.wrapMode = TextureWrapMode.Clamp;
                                importer.SaveAndReimport();
                            }

                            texture.objectReferenceValue = created;
                            enabled.boolValue = true;
                            property.FindPropertyRelative(nameof(DecimationMask.SourceMesh)).objectReferenceValue = RendererUtility.GetMesh(renderer!);
                            property.serializedObject.ApplyModifiedProperties();
                            DecimationMasks.Clear();
                            Open(created, renderer!, slot.intValue);
                        }
                    }

                    using (new EditorGUI.DisabledScope(texture.objectReferenceValue == null))
                        if (GUI.Button(new Rect(line.x + third + 4, line.y, third, line.height), Tr("Edit")) &&
                            texture.objectReferenceValue is Texture2D existingTexture)
                            Open(existingTexture, renderer!, slot.intValue);
                }

                if (GUI.Button(new Rect(line.x + 2 * (third + 4), line.y, third, line.height), Tr("Show area")))
                    DecimationMaskOverlay.Toggle(renderer!);
            }

            line.y += Row;
            var statsSummary = Tr("White: keep unchanged. Black: allow reduction.");
            if (mesh != null && !isMulti && texture.objectReferenceValue is Texture2D assignedTexture && assignedTexture != null)
            {
                var probe = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.PaintedTexture,
                    MaterialSlot = slot.intValue,
                    Texture = assignedTexture,
                    SourceMesh = mesh,
                };
                if (DecimationMasks.TryMeasureMaskStats(mesh, probe, out var lockedVerts, out var lockedTris))
                    statsSummary = Format("{0:N0} verts · {1:N0} tris locked", lockedVerts, lockedTris);
            }
            EditorGUI.LabelField(line, new GUIContent(statsSummary, statsSummary));
            line.y += Row;
            var message = enabled.boolValue && texture.objectReferenceValue == null
                ? "Assign a mask or remove this entry. This mesh is kept unchanged."
                : PainterType == null
                    ? "Install MaskTextureEditor for painting, or assign a texture."
                    : "Save the mask in the painter to update Meshia.";
            EditorGUI.LabelField(line, new GUIContent(Tr(message), Tr(message)), EditorStyles.miniLabel);
            line.y += Row;
            EditorGUI.LabelField(line, new GUIContent(Tr("FA-QEM only. Other algorithms keep this mesh unchanged.")), EditorStyles.miniLabel);
        }

        private static void DrawBlendShapeGUI(
            Rect line,
            SerializedProperty property,
            SerializedProperty enabled,
            Renderer? renderer,
            Mesh? mesh,
            bool isMulti)
        {
            var modeProp = property.FindPropertyRelative(nameof(DecimationMask.BlendShapeMode));
            var namesProp = property.FindPropertyRelative(nameof(DecimationMask.BlendShapeNames));
            var filterProp = property.FindPropertyRelative(nameof(DecimationMask.BlendShapeFilter));
            var thresholdProp = property.FindPropertyRelative(nameof(DecimationMask.BlendShapeDeltaThreshold));
            var expandProp = property.FindPropertyRelative(nameof(DecimationMask.BlendShapeExpandRadius));

            var mode = (BlendShapeProtectionMode)modeProp.enumValueIndex;
            EditorGUI.BeginChangeCheck();
            var modeLabels = new[] { Tr("All blendshapes"), Tr("Selected blendshapes"), Tr("Name filter") };
            var nextMode = (BlendShapeProtectionMode)EditorGUI.Popup(line, Tr("Selection"), (int)mode, modeLabels);
            if (EditorGUI.EndChangeCheck() && nextMode != mode)
            {
                modeProp.enumValueIndex = (int)nextMode;
                property.serializedObject.ApplyModifiedProperties();
                DecimationMasks.Clear();
                SceneView.RepaintAll();
                mode = nextMode;
            }

            line.y += Row;
            var selectedNames = ReadStringList(namesProp);
            var selectedCount = selectedNames.Count;
            if (mode == BlendShapeProtectionMode.All)
            {
                var summary = mesh == null
                    ? Tr("No mesh found.")
                    : mesh.blendShapeCount == 0
                        ? Tr("This mesh has no blendshapes.")
                        : Format("All {0:N0} blendshapes on this mesh", mesh.blendShapeCount);
                EditorGUI.LabelField(line, summary);
            }
            else if (mode == BlendShapeProtectionMode.Selected)
            {
                const float clearWidth = 54f;
                var pickRect = new Rect(line.x, line.y, Mathf.Max(40f, line.width - clearWidth - 4f), line.height);
                var clearRect = new Rect(pickRect.xMax + 4f, line.y, clearWidth, line.height);
                var pickLabel = selectedCount == 0
                    ? Tr("Select blendshapes...")
                    : Format("Select blendshapes ({0:N0})...", selectedCount);
                using (new EditorGUI.DisabledScope(mesh == null || isMulti))
                {
                    if (GUI.Button(pickRect, pickLabel))
                    {
                        var screenRect = new Rect(GUIUtility.GUIToScreenPoint(pickRect.position), pickRect.size);
                        BlendShapeMaskPickerWindow.Open(
                            screenRect,
                            property.serializedObject.targetObject,
                            property.propertyPath,
                            mesh!,
                            thresholdProp.floatValue);
                    }
                }
                using (new EditorGUI.DisabledScope(selectedCount == 0 || isMulti))
                {
                    if (GUI.Button(clearRect, Tr("Clear")))
                    {
                        namesProp.ClearArray();
                        property.serializedObject.ApplyModifiedProperties();
                        DecimationMasks.Clear();
                        SceneView.RepaintAll();
                        selectedNames.Clear();
                        selectedCount = 0;
                    }
                }
            }
            else
            {
                EditorGUI.BeginChangeCheck();
                var nextFilter = EditorGUI.TextField(
                    line,
                    new GUIContent(Tr("Name filter"), Tr("Comma-separated names or wildcards (*, ?), e.g. vrc.v_*, Eye*")),
                    filterProp.stringValue);
                if (EditorGUI.EndChangeCheck())
                {
                    filterProp.stringValue = nextFilter;
                    property.serializedObject.ApplyModifiedProperties();
                    DecimationMasks.Clear();
                    SceneView.RepaintAll();
                }
            }

            line.y += Row;
            var currentMm = float.IsNaN(thresholdProp.floatValue) || float.IsInfinity(thresholdProp.floatValue)
                ? DecimationMask.DefaultBlendShapeDeltaThreshold * 1000f
                : (float)Math.Round(Mathf.Max(0f, thresholdProp.floatValue) * 1000.0, 4);
            EditorGUI.BeginChangeCheck();
            var nextMm = EditorGUI.FloatField(
                line,
                new GUIContent(
                    Tr("Move threshold (mm)"),
                    Tr("Minimum vertex movement in millimeters (at 1x mesh scale) to protect a vertex. 0 protects any moved vertex.")),
                currentMm);
            if (EditorGUI.EndChangeCheck())
            {
                thresholdProp.floatValue = float.IsNaN(nextMm) || float.IsInfinity(nextMm)
                    ? DecimationMask.DefaultBlendShapeDeltaThreshold
                    : Mathf.Max(0f, nextMm) * 0.001f;
                property.serializedObject.ApplyModifiedProperties();
                DecimationMasks.Clear();
                SceneView.RepaintAll();
            }

            line.y += Row;
            var currentExpandMm = float.IsNaN(expandProp.floatValue) || float.IsInfinity(expandProp.floatValue)
                ? 0f
                : (float)Math.Round(Mathf.Max(0f, expandProp.floatValue) * 1000.0, 4);
            EditorGUI.BeginChangeCheck();
            var nextExpandMm = EditorGUI.FloatField(
                line,
                new GUIContent(
                    Tr("Expand area (mm)"),
                    Tr("Expands protection along the mesh surface around moved vertices by this distance in millimeters (at 1x mesh scale). 0 disables expansion.")),
                currentExpandMm);
            if (EditorGUI.EndChangeCheck())
            {
                expandProp.floatValue = float.IsNaN(nextExpandMm) || float.IsInfinity(nextExpandMm)
                    ? 0f
                    : Mathf.Max(0f, nextExpandMm) * 0.001f;
                property.serializedObject.ApplyModifiedProperties();
                DecimationMasks.Clear();
                SceneView.RepaintAll();
            }

            var matchedCount = 0;
            var missingCount = 0;
            var hasStats = false;
            var lockedVerts = 0;
            var lockedTris = 0;
            if (mesh != null && !isMulti)
            {
                var probe = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BlendShape,
                    BlendShapeMode = mode,
                    BlendShapeNames = selectedNames,
                    BlendShapeFilter = filterProp.stringValue,
                    BlendShapeDeltaThreshold = thresholdProp.floatValue,
                    BlendShapeExpandRadius = expandProp.floatValue,
                };
                matchedCount = DecimationMasks.ResolveBlendShapeIndices(mesh, probe, out var missingNames).Length;
                missingCount = missingNames?.Count ?? 0;
                hasStats = DecimationMasks.TryMeasureMaskStats(mesh, probe, out lockedVerts, out lockedTris);
            }

            line.y += Row;
            var third = (line.width - 8) / 3;
            using (new EditorGUI.DisabledScope(renderer == null || isMulti))
            {
                if (GUI.Button(new Rect(line.x, line.y, third, line.height), Tr("Show area")))
                    DecimationMaskOverlay.Toggle(renderer!);
            }
            if (mesh != null && !isMulti)
            {
                var infoRect = new Rect(line.x + third + 6, line.y, Mathf.Max(0f, line.width - third - 6), line.height);
                var matchText = mode switch
                {
                    BlendShapeProtectionMode.All => Format("{0:N0} shapes", mesh.blendShapeCount),
                    BlendShapeProtectionMode.Selected => missingCount > 0
                        ? Format("{0:N0} matched · {1:N0} missing", matchedCount, missingCount)
                        : Format("{0:N0} / {1:N0} shapes", matchedCount, mesh.blendShapeCount),
                    _ => Format("{0:N0} / {1:N0} shapes matched", matchedCount, mesh.blendShapeCount),
                };
                if (hasStats)
                    matchText += " · " + Format("{0:N0} verts · {1:N0} tris", lockedVerts, lockedTris);
                EditorGUI.LabelField(infoRect, new GUIContent(matchText, matchText), EditorStyles.miniLabel);
            }

            line.y += Row;
            string statusMessage;
            if (mesh != null && mesh.blendShapeCount == 0)
                statusMessage = Tr("This mesh has no blendshapes.");
            else if (enabled.boolValue && mode == BlendShapeProtectionMode.Selected && selectedCount == 0)
                statusMessage = Tr("Select blendshapes or remove this entry. This mesh is kept unchanged.");
            else if (enabled.boolValue && mode == BlendShapeProtectionMode.Selected && missingCount > 0)
                statusMessage = Tr("Some selected blendshapes are missing. This mesh is kept unchanged.");
            else if (enabled.boolValue && mode == BlendShapeProtectionMode.NameFilter && !DecimationMasks.HasFilterTokens(filterProp.stringValue))
                statusMessage = Tr("Enter a name filter or remove this entry. This mesh is kept unchanged.");
            else if (enabled.boolValue && mode == BlendShapeProtectionMode.NameFilter && mesh != null && matchedCount == 0)
                statusMessage = Tr("No blendshapes matched the filter. This mesh is kept unchanged.");
            else
                statusMessage = Tr("Protects vertices moved by the selected blendshapes.");
            EditorGUI.LabelField(line, new GUIContent(statusMessage, statusMessage), EditorStyles.miniLabel);

            line.y += Row;
            EditorGUI.LabelField(line, new GUIContent(Tr("FA-QEM only. Other algorithms keep this mesh unchanged.")), EditorStyles.miniLabel);
        }

        private static void DrawMaterialSlotsGUI(
            Rect line,
            SerializedProperty property,
            SerializedProperty enabled,
            Renderer? renderer,
            Mesh? mesh,
            bool isMulti)
        {
            var slotsProp = property.FindPropertyRelative(nameof(DecimationMask.MaterialSlotIndices));
            var selectedSlots = ReadIntList(slotsProp);
            var selectedCount = selectedSlots.Count;

            const float clearWidth = 54f;
            var pickRect = new Rect(line.x, line.y, Mathf.Max(40f, line.width - clearWidth - 4f), line.height);
            var clearRect = new Rect(pickRect.xMax + 4f, line.y, clearWidth, line.height);
            var pickLabel = selectedCount == 0
                ? Tr("Select material slots...")
                : Format("Select material slots ({0:N0})...", selectedCount);
            using (new EditorGUI.DisabledScope(mesh == null || isMulti))
            {
                if (GUI.Button(pickRect, pickLabel))
                {
                    var screenRect = new Rect(GUIUtility.GUIToScreenPoint(pickRect.position), pickRect.size);
                    MaterialSlotMaskPickerWindow.Open(
                        screenRect,
                        property.serializedObject.targetObject,
                        property.propertyPath,
                        renderer,
                        mesh!);
                }
            }
            using (new EditorGUI.DisabledScope(selectedCount == 0 || isMulti))
            {
                if (GUI.Button(clearRect, Tr("Clear")))
                {
                    slotsProp.ClearArray();
                    property.serializedObject.ApplyModifiedProperties();
                    DecimationMasks.Clear();
                    SceneView.RepaintAll();
                    selectedSlots.Clear();
                    selectedCount = 0;
                }
            }

            var matchedCount = 0;
            var missingCount = 0;
            var hasStats = false;
            var lockedVerts = 0;
            var lockedTris = 0;
            if (mesh != null && !isMulti)
            {
                var probe = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.MaterialSlots,
                    MaterialSlotIndices = selectedSlots,
                };
                matchedCount = DecimationMasks.ResolveMaterialSlotIndices(mesh, probe, out var missingSlots).Length;
                missingCount = missingSlots?.Count ?? 0;
                hasStats = DecimationMasks.TryMeasureMaskStats(mesh, probe, out lockedVerts, out lockedTris);
            }

            line.y += Row;
            var third = (line.width - 8) / 3;
            using (new EditorGUI.DisabledScope(renderer == null || isMulti))
            {
                if (GUI.Button(new Rect(line.x, line.y, third, line.height), Tr("Show area")))
                    DecimationMaskOverlay.Toggle(renderer!);
            }
            if (mesh != null && !isMulti)
            {
                var infoRect = new Rect(line.x + third + 6, line.y, Mathf.Max(0f, line.width - third - 6), line.height);
                var infoText = missingCount > 0
                    ? Format("{0:N0} matched · {1:N0} missing", matchedCount, missingCount)
                    : Format("{0:N0} / {1:N0} slots", matchedCount, mesh.subMeshCount);
                if (hasStats)
                    infoText += " · " + Format("{0:N0} verts · {1:N0} tris", lockedVerts, lockedTris);
                EditorGUI.LabelField(infoRect, new GUIContent(infoText, infoText), EditorStyles.miniLabel);
            }

            line.y += Row;
            string statusMessage;
            if (mesh != null && mesh.subMeshCount == 0)
                statusMessage = Tr("This mesh has no material slots.");
            else if (enabled.boolValue && selectedCount == 0)
                statusMessage = Tr("Select material slots or remove this entry. This mesh is kept unchanged.");
            else if (enabled.boolValue && missingCount > 0)
                statusMessage = Tr("Some selected material slots are missing. This mesh is kept unchanged.");
            else
                statusMessage = Tr("Protects all vertices in the selected material slots.");
            EditorGUI.LabelField(line, new GUIContent(statusMessage, statusMessage), EditorStyles.miniLabel);

            line.y += Row;
            EditorGUI.LabelField(line, new GUIContent(Tr("FA-QEM only. Other algorithms keep this mesh unchanged.")), EditorStyles.miniLabel);
        }

        private static void DrawBoneWeightsGUI(
            Rect line,
            SerializedProperty property,
            SerializedProperty enabled,
            Renderer? renderer,
            Mesh? mesh,
            bool isMulti)
        {
            var modeProp = property.FindPropertyRelative(nameof(DecimationMask.BoneWeightMode));
            var namesProp = property.FindPropertyRelative(nameof(DecimationMask.BoneNames));
            var filterProp = property.FindPropertyRelative(nameof(DecimationMask.BoneNameFilter));
            var includeChildrenProp = property.FindPropertyRelative(nameof(DecimationMask.IncludeChildBones));
            var thresholdProp = property.FindPropertyRelative(nameof(DecimationMask.BoneWeightThreshold));
            var expandProp = property.FindPropertyRelative(nameof(DecimationMask.BoneWeightExpandRadius));
            var skin = renderer as SkinnedMeshRenderer;
            var hasBoneWeights = skin != null && mesh != null && skin.bones != null && skin.bones.Length > 0 && HasMeshBoneWeights(mesh);

            var hasMixedMode = modeProp.hasMultipleDifferentValues;
            var mode = (BoneWeightProtectionMode)modeProp.enumValueIndex;
            var prevMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = hasMixedMode;
            BoneWeightProtectionMode nextMode;
            bool modeChanged;
            try
            {
                EditorGUI.BeginChangeCheck();
                var modeLabels = new[] { Tr("Selected bones"), Tr("Name filter") };
                nextMode = (BoneWeightProtectionMode)EditorGUI.Popup(line, Tr("Selection"), (int)mode, modeLabels);
                modeChanged = EditorGUI.EndChangeCheck();
            }
            finally
            {
                EditorGUI.showMixedValue = prevMixed;
            }
            if (modeChanged && (hasMixedMode || nextMode != mode))
            {
                if (nextMode != BoneWeightProtectionMode.Selected)
                    BoneWeightScenePicker.StopIfMatching(property.serializedObject.targetObject, property.propertyPath);
                modeProp.enumValueIndex = (int)nextMode;
                property.serializedObject.ApplyModifiedProperties();
                DecimationMasks.Clear();
                SceneView.RepaintAll();
                mode = nextMode;
                hasMixedMode = false;
            }

            line.y += Row;
            var selectedNames = ReadStringList(namesProp);
            var selectedCount = selectedNames.Count;
            if (isMulti && hasMixedMode)
            {
                EditorGUI.LabelField(line, Tr("Multiple selection modes."), EditorStyles.miniLabel);
            }
            else if (mode == BoneWeightProtectionMode.Selected)
            {
                const float clearWidth = 54f;
                var pickRect = new Rect(line.x, line.y, Mathf.Max(40f, line.width - clearWidth - 4f), line.height);
                var clearRect = new Rect(pickRect.xMax + 4f, line.y, clearWidth, line.height);
                var pickLabel = selectedCount == 0
                    ? Tr("Select bones (or drop here)...")
                    : Format("Select bones ({0:N0})...", selectedCount);
                using (new EditorGUI.DisabledScope(!hasBoneWeights || isMulti))
                {
                    if (GUI.Button(pickRect, new GUIContent(pickLabel, Tr("Click to pick bones, or drag bone GameObjects/Transforms here from the Hierarchy."))))
                    {
                        var screenRect = new Rect(GUIUtility.GUIToScreenPoint(pickRect.position), pickRect.size);
                        BoneWeightMaskPickerWindow.Open(
                            screenRect,
                            property.serializedObject.targetObject,
                            property.propertyPath,
                            skin!,
                            mesh!,
                            thresholdProp.floatValue);
                    }
                }
                if (hasBoneWeights && !isMulti)
                    HandleBoneDrop(pickRect, property, namesProp, includeChildrenProp, skin!, selectedNames);

                using (new EditorGUI.DisabledScope(selectedCount == 0 || isMulti))
                {
                    if (GUI.Button(clearRect, Tr("Clear")))
                    {
                        namesProp.ClearArray();
                        property.serializedObject.ApplyModifiedProperties();
                        BoneWeightScenePicker.NotifyInPlaceMaskEdit(property);
                        DecimationMasks.Clear();
                        SceneView.RepaintAll();
                        selectedNames.Clear();
                        selectedCount = 0;
                    }
                }
            }
            else
            {
                EditorGUI.showMixedValue = filterProp.hasMultipleDifferentValues;
                string nextFilter;
                bool filterChanged;
                try
                {
                    EditorGUI.BeginChangeCheck();
                    nextFilter = EditorGUI.TextField(
                        line,
                        new GUIContent(Tr("Name filter"), Tr("Comma-separated bone names or wildcards (*, ?), e.g. *Finger*, Hair_*")),
                        filterProp.stringValue);
                    filterChanged = EditorGUI.EndChangeCheck();
                }
                finally
                {
                    EditorGUI.showMixedValue = prevMixed;
                }
                if (filterChanged)
                {
                    filterProp.stringValue = nextFilter;
                    property.serializedObject.ApplyModifiedProperties();
                    DecimationMasks.Clear();
                    SceneView.RepaintAll();
                }
            }

            line.y += Row;
            EditorGUI.showMixedValue = includeChildrenProp.hasMultipleDifferentValues;
            bool nextIncludeChildren;
            bool includeChildrenChanged;
            try
            {
                EditorGUI.BeginChangeCheck();
                nextIncludeChildren = EditorGUI.Toggle(
                    line,
                    new GUIContent(
                        Tr("Include child bones"),
                        Tr("Also protect vertices weighted to descendant bones under each selected or matched bone.")),
                    includeChildrenProp.boolValue);
                includeChildrenChanged = EditorGUI.EndChangeCheck();
            }
            finally
            {
                EditorGUI.showMixedValue = prevMixed;
            }
            if (includeChildrenChanged)
            {
                includeChildrenProp.boolValue = nextIncludeChildren;
                property.serializedObject.ApplyModifiedProperties();
                BoneWeightScenePicker.NotifyInPlaceMaskEdit(property);
                DecimationMasks.Clear();
                SceneView.RepaintAll();
            }

            line.y += Row;
            var currentThreshold = float.IsNaN(thresholdProp.floatValue) || float.IsInfinity(thresholdProp.floatValue)
                ? DecimationMask.DefaultBoneWeightThreshold
                : Mathf.Clamp01(thresholdProp.floatValue);
            EditorGUI.showMixedValue = thresholdProp.hasMultipleDifferentValues;
            float nextThreshold;
            bool thresholdChanged;
            try
            {
                EditorGUI.BeginChangeCheck();
                nextThreshold = EditorGUI.Slider(
                    line,
                    new GUIContent(
                        Tr("Min weight"),
                        Tr("Minimum combined bone weight (0 to 1) across the matched bones to protect a vertex. 0 protects any vertex with weight > 0.")),
                    currentThreshold,
                    0f,
                    1f);
                thresholdChanged = EditorGUI.EndChangeCheck();
            }
            finally
            {
                EditorGUI.showMixedValue = prevMixed;
            }
            if (thresholdChanged)
            {
                thresholdProp.floatValue = float.IsNaN(nextThreshold) || float.IsInfinity(nextThreshold)
                    ? DecimationMask.DefaultBoneWeightThreshold
                    : Mathf.Clamp01(nextThreshold);
                property.serializedObject.ApplyModifiedProperties();
                BoneWeightScenePicker.NotifyInPlaceMaskEdit(property);
                DecimationMasks.Clear();
                SceneView.RepaintAll();
            }

            line.y += Row;
            var currentExpandMm = float.IsNaN(expandProp.floatValue) || float.IsInfinity(expandProp.floatValue)
                ? 0f
                : (float)Math.Round(Mathf.Max(0f, expandProp.floatValue) * 1000.0, 4);
            EditorGUI.showMixedValue = expandProp.hasMultipleDifferentValues;
            float nextExpandMm;
            bool expandChanged;
            try
            {
                EditorGUI.BeginChangeCheck();
                nextExpandMm = EditorGUI.FloatField(
                    line,
                    new GUIContent(
                        Tr("Expand area (mm)"),
                        Tr("Expands protection along the mesh surface around matched bone vertices by this distance in millimeters (at 1x mesh scale). 0 disables expansion.")),
                    currentExpandMm);
                expandChanged = EditorGUI.EndChangeCheck();
            }
            finally
            {
                EditorGUI.showMixedValue = prevMixed;
            }
            if (expandChanged)
            {
                expandProp.floatValue = float.IsNaN(nextExpandMm) || float.IsInfinity(nextExpandMm)
                    ? 0f
                    : Mathf.Max(0f, nextExpandMm) * 0.001f;
                property.serializedObject.ApplyModifiedProperties();
                BoneWeightScenePicker.NotifyInPlaceMaskEdit(property);
                DecimationMasks.Clear();
                SceneView.RepaintAll();
            }

            var matchedBoneCount = 0;
            var totalBoneCount = 0;
            var missingCount = 0;
            var hasStats = false;
            var rigError = false;
            var lockedVerts = 0;
            var lockedTris = 0;
            if (hasBoneWeights && !isMulti)
            {
                var probe = new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = mode,
                    BoneNames = selectedNames,
                    BoneNameFilter = filterProp.stringValue,
                    IncludeChildBones = includeChildrenProp.boolValue,
                    BoneWeightThreshold = thresholdProp.floatValue,
                    BoneWeightExpandRadius = expandProp.floatValue,
                };
                try
                {
                    DecimationMasks.ResolveBoneSlotMask(skin!, probe, out matchedBoneCount, out totalBoneCount, out var missingNames);
                    missingCount = missingNames?.Count ?? 0;
                    hasStats = DecimationMasks.TryMeasureMaskStats(skin!, mesh!, probe, out lockedVerts, out lockedTris);
                }
                catch
                {
                    rigError = true;
                }
            }

            line.y += Row;
            var half = (line.width - 4f) * 0.5f;
            using (new EditorGUI.DisabledScope(renderer == null || isMulti))
            {
                if (GUI.Button(new Rect(line.x, line.y, half, line.height), Tr("Show area")))
                    DecimationMaskOverlay.Toggle(renderer!);
            }
            var isPicking = BoneWeightScenePicker.IsActiveFor(property.serializedObject.targetObject, property.propertyPath, skin);
            using (new EditorGUI.DisabledScope(!hasBoneWeights || isMulti || mode != BoneWeightProtectionMode.Selected))
            {
                var previousBg = GUI.backgroundColor;
                if (isPicking) GUI.backgroundColor = new Color(0.45f, 0.85f, 1f, 1f);
                var pickSceneLabel = isPicking ? Tr("Stop picking") : Tr("Pick in Scene");
                var pickSceneTooltip = Tr("Click on the mesh in Scene view to add or remove its dominant bone. Press Esc to finish.");
                if (GUI.Button(new Rect(line.x + half + 4f, line.y, half, line.height), new GUIContent(pickSceneLabel, pickSceneTooltip)))
                    BoneWeightScenePicker.Toggle(property.serializedObject.targetObject, property.propertyPath, skin!);
                GUI.backgroundColor = previousBg;
            }

            line.y += Row;
            var statsSummary = string.Empty;
            if (hasBoneWeights && !isMulti)
            {
                statsSummary = mode == BoneWeightProtectionMode.Selected
                    ? missingCount > 0
                        ? Format("{0:N0} matched · {1:N0} missing", matchedBoneCount, missingCount)
                        : Format("{0:N0} / {1:N0} bones", matchedBoneCount, totalBoneCount)
                    : Format("{0:N0} / {1:N0} bones matched", matchedBoneCount, totalBoneCount);
                if (hasStats)
                    statsSummary += " · " + Format("{0:N0} verts · {1:N0} tris", lockedVerts, lockedTris);
            }
            else if (renderer != null && skin == null)
            {
                statsSummary = Tr("SkinnedMeshRenderer required.");
            }
            EditorGUI.LabelField(line, new GUIContent(statsSummary, statsSummary), EditorStyles.miniLabel);

            line.y += Row;
            string statusMessage;
            if (renderer != null && skin == null)
                statusMessage = Tr("Bone weight protection requires a SkinnedMeshRenderer.");
            else if (skin != null && !hasBoneWeights)
                statusMessage = Tr("This mesh has no bone weights.");
            else if (rigError)
                statusMessage = Tr("Bone hierarchy cannot be resolved. This mesh is kept unchanged.");
            else if (enabled.boolValue && mode == BoneWeightProtectionMode.Selected && selectedCount == 0)
                statusMessage = Tr("Select bones or remove this entry. This mesh is kept unchanged.");
            else if (enabled.boolValue && mode == BoneWeightProtectionMode.Selected && missingCount > 0)
                statusMessage = Tr("Some selected bones are missing. This mesh is kept unchanged.");
            else if (enabled.boolValue && mode == BoneWeightProtectionMode.NameFilter && !DecimationMasks.HasFilterTokens(filterProp.stringValue))
                statusMessage = Tr("Enter a bone name filter or remove this entry. This mesh is kept unchanged.");
            else if (enabled.boolValue && mode == BoneWeightProtectionMode.NameFilter && hasBoneWeights && matchedBoneCount == 0)
                statusMessage = Tr("No bones matched the filter. This mesh is kept unchanged.");
            else
                statusMessage = Tr("Protects vertices weighted to the selected bones.");
            EditorGUI.LabelField(line, new GUIContent(statusMessage, statusMessage), EditorStyles.miniLabel);

            line.y += Row;
            EditorGUI.LabelField(line, new GUIContent(Tr("FA-QEM only. Other algorithms keep this mesh unchanged.")), EditorStyles.miniLabel);
        }

        private static bool HasMeshBoneWeights(Mesh mesh)
        {
            if (mesh == null || mesh.vertexCount == 0) return false;
            using var bpv = mesh.GetBonesPerVertex();
            return bpv.Length == mesh.vertexCount;
        }

        private static void HandleBoneDrop(
            Rect dropRect,
            SerializedProperty property,
            SerializedProperty namesProp,
            SerializedProperty includeChildrenProp,
            SkinnedMeshRenderer skin,
            List<string> selectedNames)
        {
            if (!GUI.enabled)
                return;
            var evt = Event.current;
            if ((evt.type != EventType.DragUpdated && evt.type != EventType.DragPerform) || !dropRect.Contains(evt.mousePosition))
                return;

            var refs = DragAndDrop.objectReferences;
            if (refs == null || refs.Length == 0)
                return;

            var draggedTransforms = new List<Transform>(refs.Length);
            for (var i = 0; i < refs.Length; i++)
            {
                var t = refs[i] as Transform ?? (refs[i] as GameObject)?.transform;
                if (t == null)
                {
                    DragAndDrop.visualMode = DragAndDropVisualMode.Rejected;
                    evt.Use();
                    return;
                }
                draggedTransforms.Add(t);
            }

            var resolved = new List<(Transform dragged, string name, bool needsChildren)>(draggedTransforms.Count);
            for (var i = 0; i < draggedTransforms.Count; i++)
            {
                if (!DecimationMasks.TryResolveDroppedBone(skin, draggedTransforms[i], out var canonicalName, out var needsChildren))
                {
                    DragAndDrop.visualMode = DragAndDropVisualMode.Rejected;
                    evt.Use();
                    return;
                }
                resolved.Add((draggedTransforms[i], canonicalName, needsChildren));
            }

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (evt.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                var set = new HashSet<string>(selectedNames, StringComparer.Ordinal);
                var hadExistingSelections = set.Count > 0 && !includeChildrenProp.boolValue;
                var enableChildren = false;
                for (var i = 0; i < resolved.Count; i++)
                {
                    if (resolved[i].needsChildren && hadExistingSelections)
                    {
                        // Avoid silently broadening previously selected bones by enabling mask-wide IncludeChildBones.
                        var descendants = DecimationMasks.ResolveDroppedBoneDescendantNames(skin, resolved[i].dragged);
                        for (var d = 0; d < descendants.Count; d++)
                            set.Add(descendants[d]);
                    }
                    else
                    {
                        set.Add(resolved[i].name);
                        if (resolved[i].needsChildren) enableChildren = true;
                    }
                }
                var ordered = set.OrderBy(n => n, StringComparer.Ordinal).ToList();
                namesProp.arraySize = ordered.Count;
                for (var i = 0; i < ordered.Count; i++)
                    namesProp.GetArrayElementAtIndex(i).stringValue = ordered[i];
                if (enableChildren)
                    includeChildrenProp.boolValue = true;
                property.serializedObject.ApplyModifiedProperties();
                BoneWeightScenePicker.NotifyInPlaceMaskEdit(property);
                DecimationMasks.Clear();
                SceneView.RepaintAll();
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
            evt.Use();
        }

        private static List<int> ReadIntList(SerializedProperty listProp)
        {
            var result = new List<int>(listProp.arraySize);
            var seen = new HashSet<int>();
            for (var i = 0; i < listProp.arraySize; i++)
            {
                var value = listProp.GetArrayElementAtIndex(i).intValue;
                if (seen.Add(value))
                    result.Add(value);
            }
            return result;
        }

        private static List<string> ReadStringList(SerializedProperty listProp)
        {
            var result = new List<string>(listProp.arraySize);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < listProp.arraySize; i++)
            {
                var value = listProp.GetArrayElementAtIndex(i).stringValue;
                if (!string.IsNullOrWhiteSpace(value) && seen.Add(value))
                    result.Add(value);
            }
            return result;
        }

        private static void Open(Texture2D texture, Renderer renderer, int slot)
        {
            if (TryOpenMethod == null)
                throw new InvalidOperationException("This MaskTextureEditor version does not expose the supported painting API.");
            TryOpenMethod.Invoke(null, new object?[] { texture, renderer, (int?)slot, "meshia.protected-areas" });
        }

        internal static Renderer? FindRenderer(SerializedProperty property)
        {
            if (property.serializedObject.targetObject is MeshiaMeshSimplifier single)
                return single.GetComponent<Renderer>();
#if ENABLE_MODULAR_AVATAR
            if (property.serializedObject.targetObject is MeshiaCascadingAvatarMeshSimplifier cascade)
            {
                var match = EntryIndexRegex.Match(property.propertyPath);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var index) && index >= 0 && index < cascade.Entries.Count)
                    return cascade.Entries[index].GetTargetRenderer(cascade);
            }
#endif
            return null;
        }
    }

    internal sealed class BlendShapeMaskPickerWindow : EditorWindow
    {
        private const float ItemHeight = 20f;
        private UnityEngine.Object? targetObject;
        private string propertyPath = string.Empty;
        private Mesh? mesh;
        private float threshold = DecimationMask.DefaultBlendShapeDeltaThreshold;
        private string[] shapeNames = Array.Empty<string>();
        private int[] movedVertexCounts = Array.Empty<int>();
        private string search = string.Empty;
        private bool selectedOnly;
        private Vector2 scrollPosition;
        private bool focusSearch;

        internal static void Open(
            Rect activatorScreenRect,
            UnityEngine.Object targetObject,
            string maskPropertyPath,
            Mesh mesh,
            float threshold)
        {
            var window = CreateInstance<BlendShapeMaskPickerWindow>();
            window.titleContent = new GUIContent(Tr("Select BlendShapes"));
            window.targetObject = targetObject;
            window.propertyPath = maskPropertyPath;
            window.mesh = mesh;
            window.threshold = threshold;
            window.shapeNames = new string[mesh.blendShapeCount];
            for (var i = 0; i < window.shapeNames.Length; i++)
                window.shapeNames[i] = mesh.GetBlendShapeName(i);
            window.movedVertexCounts = DecimationMasks.GetBlendShapeMovedVertexCounts(mesh, threshold);
            window.focusSearch = true;
            window.ShowAsDropDown(activatorScreenRect, new Vector2(Mathf.Max(340f, activatorScreenRect.width), 380f));
        }

        private void OnGUI()
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Close();
                return;
            }

            if (targetObject == null || mesh == null)
            {
                Close();
                return;
            }

            using var serialized = new SerializedObject(targetObject);
            serialized.UpdateIfRequiredOrScript();
            var maskProp = serialized.FindProperty(propertyPath);
            if (maskProp == null)
            {
                Close();
                return;
            }
            var namesProp = maskProp.FindPropertyRelative(nameof(DecimationMask.BlendShapeNames));
            if (namesProp == null)
            {
                Close();
                return;
            }

            var selected = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < namesProp.arraySize; i++)
            {
                var name = namesProp.GetArrayElementAtIndex(i).stringValue;
                if (!string.IsNullOrWhiteSpace(name))
                    selected.Add(name);
            }

            var meshNameSet = new HashSet<string>(shapeNames, StringComparer.Ordinal);
            var missingNames = selected.Where(n => !meshNameSet.Contains(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUI.SetNextControlName("MeshiaBlendShapeSearch");
            search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField);
            if (focusSearch)
            {
                EditorGUI.FocusTextInControl("MeshiaBlendShapeSearch");
                focusSearch = false;
            }
            if (!string.IsNullOrEmpty(search) && GUILayout.Button("×", EditorStyles.toolbarButton, GUILayout.Width(20)))
            {
                search = string.Empty;
                GUI.FocusControl(null);
            }
            EditorGUILayout.EndHorizontal();

            var filtered = new List<int>(shapeNames.Length);
            for (var i = 0; i < shapeNames.Length; i++)
            {
                var name = shapeNames[i];
                if (selectedOnly && !selected.Contains(name))
                    continue;
                if (!string.IsNullOrWhiteSpace(search) && !DecimationMasks.MatchesBlendShapeFilter(name, search))
                    continue;
                filtered.Add(i);
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(Tr("Select shown"), EditorStyles.miniButton))
            {
                foreach (var idx in filtered) selected.Add(shapeNames[idx]);
                WriteSelection(serialized, namesProp, selected);
            }
            if (GUILayout.Button(Tr("Clear shown"), EditorStyles.miniButton))
            {
                foreach (var idx in filtered) selected.Remove(shapeNames[idx]);
                WriteSelection(serialized, namesProp, selected);
            }
            if (GUILayout.Button(Tr("Clear all"), EditorStyles.miniButton))
            {
                selected.Clear();
                WriteSelection(serialized, namesProp, selected);
            }
            selectedOnly = GUILayout.Toggle(selectedOnly, Tr("Selected only"), EditorStyles.miniButton);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.LabelField(
                Format("{0:N0} selected · {1:N0} shown", selected.Count, filtered.Count),
                EditorStyles.miniLabel);

            if (missingNames.Count > 0)
            {
                EditorGUILayout.LabelField(Tr("Missing on mesh"), EditorStyles.boldLabel);
                foreach (var missing in missingNames)
                {
                    EditorGUILayout.BeginHorizontal();
                    if (!EditorGUILayout.ToggleLeft(missing, true))
                    {
                        selected.Remove(missing);
                        WriteSelection(serialized, namesProp, selected);
                    }
                    EditorGUILayout.EndHorizontal();
                }
            }

            if (shapeNames.Length == 0)
            {
                EditorGUILayout.HelpBox(Tr("This mesh has no blendshapes."), MessageType.Info);
                return;
            }

            var scrollRect = GUILayoutUtility.GetRect(0f, 10000f, 0f, 10000f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            var contentHeight = filtered.Count * ItemHeight;
            var viewWidth = Mathf.Max(0f, scrollRect.width - (contentHeight > scrollRect.height ? 16f : 0f));
            scrollPosition = GUI.BeginScrollView(scrollRect, scrollPosition, new Rect(0f, 0f, viewWidth, contentHeight));

            var firstVisible = Mathf.Clamp(Mathf.FloorToInt(scrollPosition.y / ItemHeight), 0, filtered.Count);
            var lastVisible = Mathf.Clamp(Mathf.CeilToInt((scrollPosition.y + scrollRect.height) / ItemHeight), 0, filtered.Count);
            const float countWidth = 76f;

            for (var row = firstVisible; row < lastVisible; row++)
            {
                var shapeIndex = filtered[row];
                var shapeName = shapeNames[shapeIndex];
                var rowRect = new Rect(4f, row * ItemHeight, Mathf.Max(40f, viewWidth - 8f), ItemHeight);
                var toggleRect = new Rect(rowRect.x, rowRect.y, Mathf.Max(40f, rowRect.width - countWidth), rowRect.height);
                var countRect = new Rect(toggleRect.xMax, rowRect.y, countWidth, rowRect.height);

                var wasSelected = selected.Contains(shapeName);
                var isSelected = EditorGUI.ToggleLeft(toggleRect, new GUIContent(shapeName, shapeName), wasSelected);
                if (isSelected != wasSelected)
                {
                    if (isSelected) selected.Add(shapeName);
                    else selected.Remove(shapeName);
                    WriteSelection(serialized, namesProp, selected);
                }

                var verts = shapeIndex < movedVertexCounts.Length ? movedVertexCounts[shapeIndex] : 0;
                EditorGUI.LabelField(countRect, Format("{0:N0} verts", verts), EditorStyles.miniLabel);
            }

            GUI.EndScrollView();
        }

        private static void WriteSelection(SerializedObject serialized, SerializedProperty namesProp, HashSet<string> selected)
        {
            var ordered = selected.OrderBy(n => n, StringComparer.Ordinal).ToList();
            namesProp.arraySize = ordered.Count;
            for (var i = 0; i < ordered.Count; i++)
                namesProp.GetArrayElementAtIndex(i).stringValue = ordered[i];
            serialized.ApplyModifiedProperties();
            DecimationMasks.Clear();
            SceneView.RepaintAll();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }
    }

    internal sealed class MaterialSlotMaskPickerWindow : EditorWindow
    {
        private const float ItemHeight = 20f;
        private UnityEngine.Object? targetObject;
        private string propertyPath = string.Empty;
        private Mesh? mesh;
        private string[] slotLabels = Array.Empty<string>();
        private int[] slotTriangleCounts = Array.Empty<int>();
        private Vector2 scrollPosition;

        internal static void Open(
            Rect activatorScreenRect,
            UnityEngine.Object targetObject,
            string maskPropertyPath,
            Renderer? renderer,
            Mesh mesh)
        {
            var window = CreateInstance<MaterialSlotMaskPickerWindow>();
            window.titleContent = new GUIContent(Tr("Select Material Slots"));
            window.targetObject = targetObject;
            window.propertyPath = maskPropertyPath;
            window.mesh = mesh;
            var subMeshCount = mesh.subMeshCount;
            var materials = renderer != null ? renderer.sharedMaterials : Array.Empty<Material>();
            var missingLabel = Tr("Missing material");
            window.slotLabels = new string[subMeshCount];
            for (var i = 0; i < subMeshCount; i++)
            {
                var matName = i < materials.Length && materials[i] != null ? materials[i].name : missingLabel;
                window.slotLabels[i] = $"{i}: {matName}";
            }
            window.slotTriangleCounts = DecimationMasks.GetSubMeshTriangleCounts(mesh);
            var height = Mathf.Clamp(subMeshCount * ItemHeight + 84f, 140f, 340f);
            window.ShowAsDropDown(activatorScreenRect, new Vector2(Mathf.Max(320f, activatorScreenRect.width), height));
        }

        private void OnGUI()
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Close();
                return;
            }

            if (targetObject == null || mesh == null)
            {
                Close();
                return;
            }

            using var serialized = new SerializedObject(targetObject);
            serialized.UpdateIfRequiredOrScript();
            var maskProp = serialized.FindProperty(propertyPath);
            if (maskProp == null)
            {
                Close();
                return;
            }
            var slotsProp = maskProp.FindPropertyRelative(nameof(DecimationMask.MaterialSlotIndices));
            if (slotsProp == null)
            {
                Close();
                return;
            }

            var selected = new HashSet<int>();
            for (var i = 0; i < slotsProp.arraySize; i++)
                selected.Add(slotsProp.GetArrayElementAtIndex(i).intValue);

            var missingSlots = selected.Where(s => s < 0 || s >= slotLabels.Length).OrderBy(s => s).ToList();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(Tr("Select all"), EditorStyles.miniButton))
            {
                for (var i = 0; i < slotLabels.Length; i++) selected.Add(i);
                WriteSelection(serialized, slotsProp, selected);
            }
            if (GUILayout.Button(Tr("Clear all"), EditorStyles.miniButton))
            {
                selected.Clear();
                WriteSelection(serialized, slotsProp, selected);
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.LabelField(
                Format("{0:N0} / {1:N0} slots", selected.Count(s => s >= 0 && s < slotLabels.Length), slotLabels.Length),
                EditorStyles.miniLabel);

            if (missingSlots.Count > 0)
            {
                EditorGUILayout.LabelField(Tr("Missing on mesh"), EditorStyles.boldLabel);
                foreach (var missing in missingSlots)
                {
                    EditorGUILayout.BeginHorizontal();
                    if (!EditorGUILayout.ToggleLeft(Format("Slot {0}", missing), true))
                    {
                        selected.Remove(missing);
                        WriteSelection(serialized, slotsProp, selected);
                    }
                    EditorGUILayout.EndHorizontal();
                }
            }

            if (slotLabels.Length == 0)
            {
                EditorGUILayout.HelpBox(Tr("This mesh has no material slots."), MessageType.Info);
                return;
            }

            var scrollRect = GUILayoutUtility.GetRect(0f, 10000f, 0f, 10000f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            var contentHeight = slotLabels.Length * ItemHeight;
            var viewWidth = Mathf.Max(0f, scrollRect.width - (contentHeight > scrollRect.height ? 16f : 0f));
            scrollPosition = GUI.BeginScrollView(scrollRect, scrollPosition, new Rect(0f, 0f, viewWidth, contentHeight));

            const float countWidth = 88f;
            for (var slot = 0; slot < slotLabels.Length; slot++)
            {
                var rowRect = new Rect(4f, slot * ItemHeight, Mathf.Max(40f, viewWidth - 8f), ItemHeight);
                var toggleRect = new Rect(rowRect.x, rowRect.y, Mathf.Max(40f, rowRect.width - countWidth), rowRect.height);
                var countRect = new Rect(toggleRect.xMax, rowRect.y, countWidth, rowRect.height);

                var wasSelected = selected.Contains(slot);
                var isSelected = EditorGUI.ToggleLeft(toggleRect, new GUIContent(slotLabels[slot], slotLabels[slot]), wasSelected);
                if (isSelected != wasSelected)
                {
                    if (isSelected) selected.Add(slot);
                    else selected.Remove(slot);
                    WriteSelection(serialized, slotsProp, selected);
                }

                var tris = slot < slotTriangleCounts.Length ? slotTriangleCounts[slot] : 0;
                EditorGUI.LabelField(countRect, Format("{0:N0} tris", tris), EditorStyles.miniLabel);
            }

            GUI.EndScrollView();
        }

        private static void WriteSelection(SerializedObject serialized, SerializedProperty slotsProp, HashSet<int> selected)
        {
            var ordered = selected.OrderBy(s => s).ToList();
            slotsProp.arraySize = ordered.Count;
            for (var i = 0; i < ordered.Count; i++)
                slotsProp.GetArrayElementAtIndex(i).intValue = ordered[i];
            serialized.ApplyModifiedProperties();
            DecimationMasks.Clear();
            SceneView.RepaintAll();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }
    }

    [InitializeOnLoad]
    internal static class DecimationMaskOverlay
    {
        private static Renderer? renderer;
        private static bool hasRenderer;
        private static Mesh? cachedSource;
        private static MeshContentFingerprint cachedSourceFingerprint;
        private static ProtectedVertexSelection? cachedSelection;
        private static Mesh? cachedOverlayMesh;
        private static Mesh? cachedBakedMesh;
        private static Material? overlayMaterial;
        private static readonly Color OverlayColor = new(1f, .25f, .6f, .35f);

        static DecimationMaskOverlay()
        {
            SceneView.duringSceneGui += Draw;
            AssemblyReloadEvents.beforeAssemblyReload += Cleanup;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode || change == PlayModeStateChange.EnteredEditMode)
            {
                renderer = null;
                hasRenderer = false;
                CleanupCache();
            }
        }

        internal static void Toggle(Renderer target)
        {
            renderer = renderer == target ? null : target;
            hasRenderer = renderer != null;
            if (!hasRenderer) CleanupCache();
            SceneView.RepaintAll();
        }

        internal static void Show(Renderer target)
        {
            if (renderer == target) return;
            renderer = target;
            hasRenderer = renderer != null;
            CleanupCache();
            SceneView.RepaintAll();
        }

        private static void Cleanup()
        {
            renderer = null;
            hasRenderer = false;
            CleanupCache();
            if (overlayMaterial != null)
            {
                UnityEngine.Object.DestroyImmediate(overlayMaterial);
                overlayMaterial = null;
            }
        }

        private static void CleanupCache()
        {
            cachedSource = null;
            cachedSourceFingerprint = default;
            cachedSelection = null;
            if (cachedOverlayMesh != null)
            {
                UnityEngine.Object.DestroyImmediate(cachedOverlayMesh);
                cachedOverlayMesh = null;
            }
            if (cachedBakedMesh != null)
            {
                UnityEngine.Object.DestroyImmediate(cachedBakedMesh);
                cachedBakedMesh = null;
            }
        }

        private static Material? GetOverlayMaterial()
        {
            if (overlayMaterial != null) return overlayMaterial;
            var shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null) return null;
            overlayMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            overlayMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            overlayMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            overlayMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            overlayMaterial.SetInt("_ZWrite", 0);
            overlayMaterial.SetColor("_Color", OverlayColor);
            return overlayMaterial;
        }

        private static Mesh? EnsureOverlayMesh(Mesh source, ProtectedVertexSelection selection)
        {
            var fp = MeshContentFingerprint.Compute(source, useMeshUtility: true);
            if (cachedOverlayMesh != null && ReferenceEquals(cachedSource, source) &&
                cachedSourceFingerprint == fp && Equals(cachedSelection, selection))
                return cachedOverlayMesh;

            CleanupCache();
            var protectedIndices = new List<int>();
            var touchedIndices = new List<int>();
            for (var sub = 0; sub < source.subMeshCount; sub++)
            {
                if (source.GetTopology(sub) != MeshTopology.Triangles) continue;
                var tris = MeshDataHelpers.ReadSubMeshTrianglesEditor(source, sub);
                for (var i = 0; i < tris.Length; i += 3)
                {
                    var a = tris[i];
                    var b = tris[i + 1];
                    var c = tris[i + 2];
                    if (selection[a] && selection[b] && selection[c])
                    {
                        protectedIndices.Add(a);
                        protectedIndices.Add(b);
                        protectedIndices.Add(c);
                    }
                    else if (selection[a] || selection[b] || selection[c])
                    {
                        touchedIndices.Add(a);
                        touchedIndices.Add(b);
                        touchedIndices.Add(c);
                    }
                }
            }
            var drawIndices = protectedIndices.Count > 0 ? protectedIndices : touchedIndices;
            if (drawIndices.Count == 0)
            {
                cachedSource = source;
                cachedSourceFingerprint = fp;
                cachedSelection = selection;
                return null;
            }

            cachedOverlayMesh = new Mesh
            {
                name = "MeshiaProtectedAreaOverlay",
                hideFlags = HideFlags.HideAndDontSave,
                indexFormat = source.vertexCount > ushort.MaxValue
                    ? UnityEngine.Rendering.IndexFormat.UInt32
                    : UnityEngine.Rendering.IndexFormat.UInt16,
            };
            cachedOverlayMesh.vertices = MeshDataHelpers.ReadVerticesEditor(source);
            cachedOverlayMesh.SetTriangles(drawIndices, 0, false);
            cachedSource = source;
            cachedSourceFingerprint = fp;
            cachedSelection = selection;
            return cachedOverlayMesh;
        }

        private static void Draw(SceneView view)
        {
            if (renderer == null)
            {
                if (hasRenderer)
                {
                    hasRenderer = false;
                    CleanupCache();
                }
                return;
            }
            if (Event.current.type != EventType.Repaint)
                return;
            var source = RendererUtility.GetMesh(renderer);
            if (source == null)
                return;
            var selection = DecimationMasks.Resolve(renderer, source);
            if (selection == null || selection.Count == 0)
                return;
            var overlay = EnsureOverlayMesh(source, selection);
            if (overlay == null)
                return;

            if (renderer is SkinnedMeshRenderer skin)
            {
                if (!DecimationMaskDrawer.HasNonSingularScale(skin.transform))
                    return;
                cachedBakedMesh ??= new Mesh { name = "MeshiaProtectedAreaBaked", hideFlags = HideFlags.HideAndDontSave };
                // useScale: true keeps vertices in renderer-local space so localToWorldMatrix does not double-scale.
                skin.BakeMesh(cachedBakedMesh, true);
                var bakedVertices = cachedBakedMesh.vertices;
                if (bakedVertices.Length == overlay.vertexCount)
                    overlay.vertices = bakedVertices;
            }

            var material = GetOverlayMaterial();
            if (material == null)
                return;
            material.SetPass(0);
            Graphics.DrawMeshNow(overlay, renderer.localToWorldMatrix, 0);
        }
    }

    internal sealed class BoneWeightMaskPickerWindow : EditorWindow
    {
        private const float ItemHeight = 20f;
        private static BoneWeightMaskPickerWindow? activeWindow;

        private UnityEngine.Object? targetObject;
        private string propertyPath = string.Empty;
        private string expectedArrayPath = string.Empty;
        private int expectedArraySize = -1;
        private string expectedMaskFingerprint = string.Empty;
        private SkinnedMeshRenderer? skin;
        private Mesh? mesh;
        private float threshold = DecimationMask.DefaultBoneWeightThreshold;
        private string lastRigPaletteKey = string.Empty;
        private DecimationMasks.BonePickerItem[] items = Array.Empty<DecimationMasks.BonePickerItem>();
        private string search = string.Empty;
        private bool weightedOnly = true;
        private bool selectedOnly;
        private Vector2 scrollPosition;
        private Vector2 missingScrollPosition;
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

        internal static bool ValidateBoundMask(
            SerializedObject serialized,
            string maskPropertyPath,
            string arrayPath,
            int expectedCount,
            string expectedFingerprint,
            SkinnedMeshRenderer expectedSkin,
            Mesh? expectedMesh,
            out SerializedProperty? maskProp)
        {
            maskProp = serialized.FindProperty(maskPropertyPath);
            if (maskProp == null || DecimationMaskDrawer.FindRenderer(maskProp) != expectedSkin)
                return false;
            if (expectedMesh != null && RendererUtility.GetMesh(expectedSkin) != expectedMesh)
                return false;
            if (!string.IsNullOrEmpty(arrayPath))
            {
                var arrayProp = serialized.FindProperty(arrayPath);
                if (arrayProp == null || !arrayProp.isArray || arrayProp.arraySize != expectedCount)
                    return false;
            }
            if (!string.IsNullOrEmpty(expectedFingerprint) &&
                !string.Equals(DecimationMaskDrawer.ComputeMaskIdentityFingerprint(maskProp), expectedFingerprint, StringComparison.Ordinal))
                return false;
            var kindProp = maskProp.FindPropertyRelative(nameof(DecimationMask.Kind));
            var modeProp = maskProp.FindPropertyRelative(nameof(DecimationMask.BoneWeightMode));
            if (kindProp == null || (DecimationMaskKind)kindProp.enumValueIndex != DecimationMaskKind.BoneWeights ||
                modeProp == null || (BoneWeightProtectionMode)modeProp.enumValueIndex != BoneWeightProtectionMode.Selected)
                return false;
            return true;
        }

        internal static void Open(
            Rect activatorScreenRect,
            UnityEngine.Object targetObject,
            string maskPropertyPath,
            SkinnedMeshRenderer skin,
            Mesh mesh,
            float threshold)
        {
            CloseActive();
            var arrayPath = DecimationMaskDrawer.GetParentArrayPath(maskPropertyPath);
            var arraySize = -1;
            var fingerprint = string.Empty;
            using (var so = new SerializedObject(targetObject))
            {
                so.UpdateIfRequiredOrScript();
                var arr = string.IsNullOrEmpty(arrayPath) ? null : so.FindProperty(arrayPath);
                if (arr != null && arr.isArray) arraySize = arr.arraySize;
                var mp = so.FindProperty(maskPropertyPath);
                if (mp != null) fingerprint = DecimationMaskDrawer.ComputeMaskIdentityFingerprint(mp);
            }

            var window = CreateInstance<BoneWeightMaskPickerWindow>();
            activeWindow = window;
            window.titleContent = new GUIContent(Tr("Select Bones"));
            window.targetObject = targetObject;
            window.propertyPath = maskPropertyPath;
            window.expectedArrayPath = arrayPath;
            window.expectedArraySize = arraySize;
            window.expectedMaskFingerprint = fingerprint;
            window.skin = skin;
            window.mesh = mesh;
            window.threshold = threshold;
            window.lastRigPaletteKey = DecimationMasks.CaptureBoneRig(skin, null, strict: false).PaletteKey;
            window.items = DecimationMasks.GetBonePickerItems(skin, mesh, threshold);
            window.focusSearch = true;
            window.ShowAsDropDown(activatorScreenRect, new Vector2(Mathf.Max(360f, activatorScreenRect.width), 420f));
        }

        private void OnGUI()
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Close();
                return;
            }

            if (targetObject == null || skin == null || mesh == null)
            {
                Close();
                return;
            }

            using var serialized = new SerializedObject(targetObject);
            serialized.UpdateIfRequiredOrScript();
            if (!ValidateBoundMask(serialized, propertyPath, expectedArrayPath, expectedArraySize, expectedMaskFingerprint, skin, mesh, out var maskProp) ||
                maskProp == null)
            {
                Close();
                return;
            }
            var namesProp = maskProp.FindPropertyRelative(nameof(DecimationMask.BoneNames));
            var includeChildrenProp = maskProp.FindPropertyRelative(nameof(DecimationMask.IncludeChildBones));
            var thresholdProp = maskProp.FindPropertyRelative(nameof(DecimationMask.BoneWeightThreshold));
            if (namesProp == null)
            {
                Close();
                return;
            }
            var includeChildren = includeChildrenProp != null && includeChildrenProp.boolValue;
            var currentThreshold = thresholdProp != null ? thresholdProp.floatValue : threshold;
            var currentRigKey = DecimationMasks.CaptureBoneRig(skin, null, strict: false).PaletteKey;
            if (!currentThreshold.Equals(threshold) || !string.Equals(currentRigKey, lastRigPaletteKey, StringComparison.Ordinal))
            {
                threshold = currentThreshold;
                lastRigPaletteKey = currentRigKey;
                items = DecimationMasks.GetBonePickerItems(skin, mesh, threshold);
            }

            var selected = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < namesProp.arraySize; i++)
            {
                var name = namesProp.GetArrayElementAtIndex(i).stringValue;
                if (!string.IsNullOrWhiteSpace(name))
                    selected.Add(name);
            }

            var itemNameSet = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < items.Length; i++)
                itemNameSet.Add(items[i].CanonicalName);
            var missingNames = selected.Where(n => !itemNameSet.Contains(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();

            var coveredByParent = new bool[items.Length];
            var coveredChildNames = new HashSet<string>(StringComparer.Ordinal);
            if (includeChildren && selected.Count > 0)
            {
                for (var i = 0; i < items.Length; i++)
                {
                    var p = items[i].ParentIndex;
                    var guard = 0;
                    while (p >= 0 && guard++ < items.Length)
                    {
                        if (selected.Contains(items[p].CanonicalName))
                        {
                            coveredByParent[i] = true;
                            if (!selected.Contains(items[i].CanonicalName))
                                coveredChildNames.Add(items[i].CanonicalName);
                            break;
                        }
                        p = items[p].ParentIndex;
                    }
                }
            }
            var coveredChildCount = coveredChildNames.Count;

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUI.SetNextControlName("MeshiaBoneWeightSearch");
            search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField);
            if (focusSearch)
            {
                EditorGUI.FocusTextInControl("MeshiaBoneWeightSearch");
                focusSearch = false;
            }
            if (!string.IsNullOrEmpty(search) && GUILayout.Button("×", EditorStyles.toolbarButton, GUILayout.Width(20)))
            {
                search = string.Empty;
                GUI.FocusControl(null);
            }
            EditorGUILayout.EndHorizontal();

            var filtered = new List<int>(items.Length);
            var visibleSet = new HashSet<int>();
            for (var i = 0; i < items.Length; i++)
            {
                var item = items[i];
                var isSelected = selected.Contains(item.CanonicalName);
                if (weightedOnly && item.AnyWeightVertexCount == 0 && !isSelected)
                    continue;
                if (selectedOnly && !isSelected)
                    continue;
                if (!string.IsNullOrWhiteSpace(search) &&
                    !DecimationMasks.MatchesNameFilter(item.CanonicalName, search) &&
                    (item.RawName == item.CanonicalName || !DecimationMasks.MatchesNameFilter(item.RawName, search)))
                    continue;
                filtered.Add(i);
                visibleSet.Add(i);
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(Tr("Select shown"), EditorStyles.miniButton))
            {
                foreach (var idx in filtered) selected.Add(items[idx].CanonicalName);
                WriteSelection(serialized, maskProp, namesProp, selected);
            }
            if (GUILayout.Button(Tr("Clear shown"), EditorStyles.miniButton))
            {
                foreach (var idx in filtered) selected.Remove(items[idx].CanonicalName);
                WriteSelection(serialized, maskProp, namesProp, selected);
            }
            if (GUILayout.Button(Tr("Clear all"), EditorStyles.miniButton))
            {
                selected.Clear();
                WriteSelection(serialized, maskProp, namesProp, selected);
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            weightedOnly = GUILayout.Toggle(weightedOnly, Tr("Weighted only"), EditorStyles.miniButton);
            selectedOnly = GUILayout.Toggle(selectedOnly, Tr("Selected only"), EditorStyles.miniButton);
            EditorGUILayout.EndHorizontal();

            var summaryText = coveredChildCount > 0
                ? Format("{0:N0} selected (+{1:N0} child) · {2:N0} shown", selected.Count, coveredChildCount, filtered.Count)
                : Format("{0:N0} selected · {1:N0} shown", selected.Count, filtered.Count);
            EditorGUILayout.LabelField(summaryText, EditorStyles.miniLabel);

            if (missingNames.Count > 0)
            {
                EditorGUILayout.LabelField(Tr("Missing on mesh"), EditorStyles.boldLabel);
                var useMissingScroll = missingNames.Count > 3;
                if (useMissingScroll)
                    missingScrollPosition = EditorGUILayout.BeginScrollView(missingScrollPosition, GUILayout.MaxHeight(96f));
                foreach (var missing in missingNames)
                {
                    EditorGUILayout.BeginHorizontal();
                    if (!EditorGUILayout.ToggleLeft(missing, true))
                    {
                        selected.Remove(missing);
                        WriteSelection(serialized, maskProp, namesProp, selected);
                    }
                    EditorGUILayout.EndHorizontal();
                }
                if (useMissingScroll)
                    EditorGUILayout.EndScrollView();
            }

            if (items.Length == 0)
            {
                EditorGUILayout.HelpBox(Tr("This mesh has no bone weights."), MessageType.Info);
                return;
            }

            var useIndent = string.IsNullOrWhiteSpace(search) && !selectedOnly;
            var scrollRect = GUILayoutUtility.GetRect(0f, 10000f, 0f, 10000f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            var contentHeight = filtered.Count * ItemHeight;
            var viewWidth = Mathf.Max(0f, scrollRect.width - (contentHeight > scrollRect.height ? 16f : 0f));
            scrollPosition = GUI.BeginScrollView(scrollRect, scrollPosition, new Rect(0f, 0f, viewWidth, contentHeight));

            var firstVisible = Mathf.Clamp(Mathf.FloorToInt(scrollPosition.y / ItemHeight), 0, filtered.Count);
            var lastVisible = Mathf.Clamp(Mathf.CeilToInt((scrollPosition.y + scrollRect.height) / ItemHeight), 0, filtered.Count);
            const float countWidth = 112f;

            for (var row = firstVisible; row < lastVisible; row++)
            {
                var itemIndex = filtered[row];
                var item = items[itemIndex];
                var indent = 0f;
                if (useIndent)
                {
                    var visibleDepth = 0;
                    var p = item.ParentIndex;
                    var depthGuard = 0;
                    while (p >= 0 && depthGuard++ < items.Length)
                    {
                        if (visibleSet.Contains(p)) visibleDepth++;
                        p = items[p].ParentIndex;
                    }
                    indent = Mathf.Min(visibleDepth, 8) * 12f;
                }

                var rowRect = new Rect(4f + indent, row * ItemHeight, Mathf.Max(40f, viewWidth - 8f - indent), ItemHeight);
                var toggleRect = new Rect(rowRect.x, rowRect.y, Mathf.Max(40f, rowRect.width - countWidth), rowRect.height);
                var countRect = new Rect(toggleRect.xMax, rowRect.y, countWidth, rowRect.height);

                var tooltip = item.FullPath;
                if (item.RawName != item.CanonicalName)
                    tooltip += $"\n({item.RawName})";
                if (item.DuplicateNameCount > 1)
                    tooltip += "\n" + Format("Matches all {0:N0} bones named '{1}'.", item.DuplicateNameCount, item.CanonicalName);
                var displayLabel = item.DuplicateNameCount > 1
                    ? Format("{0} (×{1})", item.CanonicalName, item.DuplicateNameCount)
                    : item.CanonicalName;
                var wasSelected = selected.Contains(item.CanonicalName);
                var isSelected = EditorGUI.ToggleLeft(toggleRect, new GUIContent(displayLabel, tooltip), wasSelected);
                if (isSelected != wasSelected)
                {
                    if (isSelected) selected.Add(item.CanonicalName);
                    else selected.Remove(item.CanonicalName);
                    WriteSelection(serialized, maskProp, namesProp, selected);
                }

                var countLabel = coveredByParent[itemIndex] && !wasSelected
                    ? Format("(+parent) {0:N0} verts", item.VertexCount)
                    : Format("{0:N0} verts", item.VertexCount);
                EditorGUI.LabelField(countRect, countLabel, EditorStyles.miniLabel);
            }

            GUI.EndScrollView();
        }

        private void WriteSelection(SerializedObject serialized, SerializedProperty maskProp, SerializedProperty namesProp, HashSet<string> selected)
        {
            var ordered = selected.OrderBy(n => n, StringComparer.Ordinal).ToList();
            namesProp.arraySize = ordered.Count;
            for (var i = 0; i < ordered.Count; i++)
                namesProp.GetArrayElementAtIndex(i).stringValue = ordered[i];
            serialized.ApplyModifiedProperties();
            expectedMaskFingerprint = DecimationMaskDrawer.ComputeMaskIdentityFingerprint(maskProp);
            BoneWeightScenePicker.NotifyInPlaceMaskEdit(maskProp);
            DecimationMasks.Clear();
            SceneView.RepaintAll();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }
    }

    [InitializeOnLoad]
    internal static class BoneWeightScenePicker
    {
        private static readonly int PickerControlHint = "MeshiaBoneWeightScenePicker".GetHashCode();
        private static bool isActive;
        private static UnityEngine.Object? targetObject;
        private static string propertyPath = string.Empty;
        private static string expectedArrayPath = string.Empty;
        private static int expectedArraySize = -1;
        private static string expectedMaskFingerprint = string.Empty;
        private static SkinnedMeshRenderer? renderer;

        private static Mesh? cachedSourceMesh;
        private static MeshContentFingerprint cachedSourceFingerprint;
        private static int[] cachedTriangles = Array.Empty<int>();
        private static byte[] cachedBonesPerVertex = Array.Empty<byte>();
        private static BoneWeight1[] cachedAllWeights = Array.Empty<BoneWeight1>();
        private static int[] cachedWeightOffsets = Array.Empty<int>();

        private static Mesh? cachedBakedMesh;
        private static Mesh? cachedHoverMesh;
        private static string? cachedHoverKey;
        private static Material? hoverAddMaterial;
        private static Material? hoverRemoveMaterial;
        private static GUIStyle? cachedTagStyle;

        private static SceneView? hoveredSceneView;
        private static string? hoveredBoneName;
        private static Vector2 lastMousePosition;
        private static readonly Dictionary<SceneView, bool> SavedWantsMouseMove = new();

        private static readonly Color HoverAddColor = new(0.15f, 0.85f, 1f, 0.42f);
        private static readonly Color HoverRemoveColor = new(1f, 0.42f, 0.15f, 0.45f);

        static BoneWeightScenePicker()
        {
            SceneView.duringSceneGui += OnSceneGUI;
            AssemblyReloadEvents.beforeAssemblyReload += Cleanup;
            Undo.undoRedoPerformed += OnUndoRedo;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private static void OnUndoRedo()
        {
            if (isActive) Stop();
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode || change == PlayModeStateChange.EnteredEditMode)
                Stop();
        }

        internal static bool IsActiveFor(UnityEngine.Object? target, string path, Renderer? targetRenderer)
            => isActive &&
               target != null &&
               renderer != null &&
               targetObject == target &&
               renderer == targetRenderer &&
               string.Equals(propertyPath, path, StringComparison.Ordinal);

        internal static void NotifyInPlaceMaskEdit(SerializedProperty maskProp)
        {
            if (!isActive || maskProp == null || targetObject == null) return;
            if (maskProp.serializedObject.isEditingMultipleObjects) return;
            if (maskProp.serializedObject.targetObject != targetObject ||
                !string.Equals(maskProp.propertyPath, propertyPath, StringComparison.Ordinal))
                return;
            expectedMaskFingerprint = DecimationMaskDrawer.ComputeMaskIdentityFingerprint(maskProp);
            ClearHoverMesh();
        }

        internal static bool ValidateActiveBinding(SerializedObject serialized, out SerializedProperty? maskProp)
        {
            maskProp = null;
            if (!isActive || renderer == null) return false;
            return BoneWeightMaskPickerWindow.ValidateBoundMask(
                serialized,
                propertyPath,
                expectedArrayPath,
                expectedArraySize,
                expectedMaskFingerprint,
                renderer,
                expectedMesh: null,
                out maskProp);
        }

        internal static void Toggle(UnityEngine.Object target, string path, SkinnedMeshRenderer targetRenderer)
        {
            if (IsActiveFor(target, path, targetRenderer))
            {
                Stop();
                return;
            }
            RestoreWantsMouseMove();
            var arrayPath = DecimationMaskDrawer.GetParentArrayPath(path);
            var arraySize = -1;
            var fingerprint = string.Empty;
            using (var so = new SerializedObject(target))
            {
                so.UpdateIfRequiredOrScript();
                var arr = string.IsNullOrEmpty(arrayPath) ? null : so.FindProperty(arrayPath);
                if (arr != null && arr.isArray) arraySize = arr.arraySize;
                var mp = so.FindProperty(path);
                if (mp == null) return;
                fingerprint = DecimationMaskDrawer.ComputeMaskIdentityFingerprint(mp);
            }
            isActive = true;
            targetObject = target;
            propertyPath = path;
            expectedArrayPath = arrayPath;
            expectedArraySize = arraySize;
            expectedMaskFingerprint = fingerprint;
            renderer = targetRenderer;
            hoveredSceneView = null;
            hoveredBoneName = null;
            ClearHoverMesh();
            DecimationMaskOverlay.Show(targetRenderer);
            SceneView.RepaintAll();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }

        internal static void StopIfMatching(UnityEngine.Object? target, string path)
        {
            if (isActive && target != null && targetObject == target && string.Equals(propertyPath, path, StringComparison.Ordinal))
                Stop();
        }

        internal static void Stop()
        {
            var wasActive = isActive || cachedSourceMesh != null || cachedBakedMesh != null || cachedHoverMesh != null;
            isActive = false;
            targetObject = null;
            propertyPath = string.Empty;
            expectedArrayPath = string.Empty;
            expectedArraySize = -1;
            expectedMaskFingerprint = string.Empty;
            renderer = null;
            hoveredSceneView = null;
            hoveredBoneName = null;
            RestoreWantsMouseMove();
            ClearMeshCaches();
            if (wasActive)
            {
                SceneView.RepaintAll();
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
        }

        private static void RestoreWantsMouseMove()
        {
            if (SavedWantsMouseMove.Count == 0) return;
            foreach (var kv in SavedWantsMouseMove)
            {
                if (kv.Key != null)
                    kv.Key.wantsMouseMove = kv.Value;
            }
            SavedWantsMouseMove.Clear();
        }

        private static void Cleanup()
        {
            Stop();
            if (hoverAddMaterial != null)
            {
                UnityEngine.Object.DestroyImmediate(hoverAddMaterial);
                hoverAddMaterial = null;
            }
            if (hoverRemoveMaterial != null)
            {
                UnityEngine.Object.DestroyImmediate(hoverRemoveMaterial);
                hoverRemoveMaterial = null;
            }
        }

        private static void ClearMeshCaches()
        {
            cachedSourceMesh = null;
            cachedSourceFingerprint = default;
            cachedTriangles = Array.Empty<int>();
            cachedBonesPerVertex = Array.Empty<byte>();
            cachedAllWeights = Array.Empty<BoneWeight1>();
            cachedWeightOffsets = Array.Empty<int>();
            if (cachedBakedMesh != null)
            {
                UnityEngine.Object.DestroyImmediate(cachedBakedMesh);
                cachedBakedMesh = null;
            }
            ClearHoverMesh();
        }

        internal static void ClearHoverCache() => ClearHoverMesh();

        private static void ClearHoverMesh()
        {
            cachedHoverKey = null;
            if (cachedHoverMesh != null)
            {
                UnityEngine.Object.DestroyImmediate(cachedHoverMesh);
                cachedHoverMesh = null;
            }
        }

        private static Material? GetHoverMaterial(bool removing)
        {
            ref var mat = ref (removing ? ref hoverRemoveMaterial : ref hoverAddMaterial);
            if (mat != null) return mat;
            var shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null) return null;
            mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            mat.SetInt("_ZWrite", 0);
            mat.SetColor("_Color", removing ? HoverRemoveColor : HoverAddColor);
            return mat;
        }

        private static void EnsureSourceCache(Mesh source)
        {
            var fp = MeshContentFingerprint.Compute(source, useMeshUtility: true);
            if (ReferenceEquals(cachedSourceMesh, source) && cachedSourceFingerprint == fp)
                return;
            cachedSourceMesh = source;
            cachedSourceFingerprint = fp;
            var tris = new List<int>();
            for (var sub = 0; sub < source.subMeshCount; sub++)
            {
                if (source.GetTopology(sub) != MeshTopology.Triangles) continue;
                tris.AddRange(MeshDataHelpers.ReadSubMeshTrianglesEditor(source, sub));
            }
            cachedTriangles = tris.ToArray();

            using var bpv = source.GetBonesPerVertex();
            using var bw = source.GetAllBoneWeights();
            cachedBonesPerVertex = bpv.ToArray();
            cachedAllWeights = bw.ToArray();
            cachedWeightOffsets = new int[cachedBonesPerVertex.Length];
            var offset = 0;
            for (var i = 0; i < cachedBonesPerVertex.Length; i++)
            {
                cachedWeightOffsets[i] = offset;
                offset += cachedBonesPerVertex[i];
            }
            ClearHoverMesh();
        }

        private static bool IntersectTriangle(
            Vector3 orig,
            Vector3 dir,
            Vector3 v0,
            Vector3 v1,
            Vector3 v2,
            out float t,
            out float u,
            out float v)
        {
            t = 0f;
            u = 0f;
            v = 0f;
            const float eps = 1e-8f;
            var e1 = v1 - v0;
            var e2 = v2 - v0;
            var pvec = Vector3.Cross(dir, e2);
            var det = Vector3.Dot(e1, pvec);
            if (Mathf.Abs(det) < eps) return false;
            var invDet = 1f / det;
            var tvec = orig - v0;
            u = Vector3.Dot(tvec, pvec) * invDet;
            if (u < 0f || u > 1f) return false;
            var qvec = Vector3.Cross(tvec, e1);
            v = Vector3.Dot(dir, qvec) * invDet;
            if (v < 0f || u + v > 1f) return false;
            t = Vector3.Dot(e2, qvec) * invDet;
            return t > eps;
        }

        internal static bool TryPickBoneAtRay(
            SkinnedMeshRenderer skin,
            Mesh source,
            Ray worldRay,
            out string boneName,
            out Vector3 worldHit)
        {
            boneName = string.Empty;
            worldHit = default;
            if (skin == null || source == null || source.vertexCount == 0)
                return false;

            if (!DecimationMaskDrawer.HasNonSingularScale(skin.transform))
                return false;

            EnsureSourceCache(source);
            if (cachedTriangles.Length < 3 || cachedBonesPerVertex.Length != source.vertexCount)
                return false;

            cachedBakedMesh ??= new Mesh { name = "MeshiaBonePickerBaked", hideFlags = HideFlags.HideAndDontSave };
            skin.BakeMesh(cachedBakedMesh, true);
            var bakedVertices = cachedBakedMesh.vertices;
            if (bakedVertices.Length != source.vertexCount)
                return false;

            var worldToLocal = skin.transform.worldToLocalMatrix;
            var localOrigin = worldToLocal.MultiplyPoint3x4(worldRay.origin);
            var localDir = worldToLocal.MultiplyVector(worldRay.direction);
            var dirLen = localDir.magnitude;
            if (dirLen < 1e-8f) return false;
            localDir /= dirLen;

            var bounds = cachedBakedMesh.bounds;
            bounds.Expand(0.002f);
            if (!bounds.IntersectRay(new Ray(localOrigin, localDir)))
                return false;

            var bestT = float.PositiveInfinity;
            var bestTri = -1;
            var bestU = 0f;
            var bestV = 0f;
            for (var i = 0; i < cachedTriangles.Length; i += 3)
            {
                var a = cachedTriangles[i];
                var b = cachedTriangles[i + 1];
                var c = cachedTriangles[i + 2];
                if (IntersectTriangle(localOrigin, localDir, bakedVertices[a], bakedVertices[b], bakedVertices[c], out var t, out var u, out var v) && t < bestT)
                {
                    bestT = t;
                    bestTri = i;
                    bestU = u;
                    bestV = v;
                }
            }

            if (bestTri < 0)
                return false;

            var rig = DecimationMasks.CaptureBoneRig(skin, null, strict: false);
            var slotCount = rig.RawBones.Length;
            if (slotCount == 0)
                return false;

            var va = cachedTriangles[bestTri];
            var vb = cachedTriangles[bestTri + 1];
            var vc = cachedTriangles[bestTri + 2];
            var wa = 1f - bestU - bestV;
            var wb = bestU;
            var wc = bestV;

            var boneWeightsByName = new Dictionary<string, float>(StringComparer.Ordinal);
            void AccumulateVertex(int vert, float bary)
            {
                if (bary <= 0f || (uint)vert >= (uint)cachedBonesPerVertex.Length) return;
                var count = cachedBonesPerVertex[vert];
                var offset = cachedWeightOffsets[vert];
                for (var j = 0; j < count; j++)
                {
                    var bw = cachedAllWeights[offset + j];
                    if (bw.weight <= 0f || (uint)bw.boneIndex >= (uint)slotCount) continue;
                    var mapped = rig.MappedBones[bw.boneIndex] ?? rig.RawBones[bw.boneIndex];
                    if (mapped == null) continue;
                    var name = DecimationMasks.GetBoneCanonicalName(rig, mapped);
                    boneWeightsByName[name] = boneWeightsByName.TryGetValue(name, out var prev)
                        ? prev + bw.weight * bary
                        : bw.weight * bary;
                }
            }

            AccumulateVertex(va, wa);
            AccumulateVertex(vb, wb);
            AccumulateVertex(vc, wc);

            var bestWeight = 0f;
            foreach (var kv in boneWeightsByName)
            {
                if (kv.Value > bestWeight)
                {
                    bestWeight = kv.Value;
                    boneName = kv.Key;
                }
            }

            if (string.IsNullOrEmpty(boneName))
                return false;

            worldHit = skin.transform.localToWorldMatrix.MultiplyPoint3x4(localOrigin + localDir * bestT);
            return true;
        }

        private static Mesh? EnsureHoverOverlayMesh(
            SkinnedMeshRenderer skin,
            Mesh source,
            string boneName,
            bool includeChildren,
            float threshold,
            float expandRadius)
        {
            var fp = MeshContentFingerprint.Compute(source, useMeshUtility: true);
            var rigKey = DecimationMasks.CaptureBoneRig(skin, null, strict: false).PaletteKey;
            var hoverKey = $"{source.GetInstanceID()}|{fp.H1:x16}{fp.H2:x16}|{rigKey}|{boneName}|{includeChildren}|{threshold:R}|{expandRadius:R}";
            if (cachedHoverMesh != null && string.Equals(cachedHoverKey, hoverKey, StringComparison.Ordinal))
                return cachedHoverMesh;

            ClearHoverMesh();
            var probe = new DecimationMask
            {
                Enabled = true,
                Kind = DecimationMaskKind.BoneWeights,
                BoneWeightMode = BoneWeightProtectionMode.Selected,
                BoneNames = new List<string> { boneName },
                IncludeChildBones = includeChildren,
                BoneWeightThreshold = threshold,
                BoneWeightExpandRadius = expandRadius,
            };
            ProtectedVertexSelection selection;
            try
            {
                selection = DecimationMasks.Select(skin, source, new[] { probe });
            }
            catch
            {
                cachedHoverKey = hoverKey;
                return null;
            }
            if (selection.Count == 0)
            {
                cachedHoverKey = hoverKey;
                return null;
            }

            var protectedIndices = new List<int>();
            var touchedIndices = new List<int>();
            for (var sub = 0; sub < source.subMeshCount; sub++)
            {
                if (source.GetTopology(sub) != MeshTopology.Triangles) continue;
                var tris = MeshDataHelpers.ReadSubMeshTrianglesEditor(source, sub);
                for (var i = 0; i < tris.Length; i += 3)
                {
                    var a = tris[i];
                    var b = tris[i + 1];
                    var c = tris[i + 2];
                    if (selection[a] && selection[b] && selection[c])
                    {
                        protectedIndices.Add(a);
                        protectedIndices.Add(b);
                        protectedIndices.Add(c);
                    }
                    else if (selection[a] || selection[b] || selection[c])
                    {
                        touchedIndices.Add(a);
                        touchedIndices.Add(b);
                        touchedIndices.Add(c);
                    }
                }
            }

            var drawIndices = protectedIndices.Count > 0 ? protectedIndices : touchedIndices;
            if (drawIndices.Count == 0)
            {
                cachedHoverKey = hoverKey;
                return null;
            }

            cachedHoverMesh = new Mesh
            {
                name = "MeshiaBonePickerHover",
                hideFlags = HideFlags.HideAndDontSave,
                indexFormat = source.vertexCount > ushort.MaxValue
                    ? UnityEngine.Rendering.IndexFormat.UInt32
                    : UnityEngine.Rendering.IndexFormat.UInt16,
            };
            cachedHoverMesh.vertices = MeshDataHelpers.ReadVerticesEditor(source);
            cachedHoverMesh.SetTriangles(drawIndices, 0, false);
            cachedHoverKey = hoverKey;
            return cachedHoverMesh;
        }

        private static void OnSceneGUI(SceneView view)
        {
            if (!isActive)
                return;
            if (targetObject == null || renderer == null)
            {
                Stop();
                return;
            }

            var source = RendererUtility.GetMesh(renderer);
            if (source == null)
            {
                Stop();
                return;
            }

            if (!SavedWantsMouseMove.ContainsKey(view))
                SavedWantsMouseMove[view] = view.wantsMouseMove;
            view.wantsMouseMove = true;

            var evt = Event.current;
            if (evt.type == EventType.KeyDown && evt.keyCode == KeyCode.Escape)
            {
                Stop();
                evt.Use();
                return;
            }

            using var serialized = new SerializedObject(targetObject);
            serialized.UpdateIfRequiredOrScript();
            if (!ValidateActiveBinding(serialized, out var maskProp) || maskProp == null)
            {
                Stop();
                return;
            }

            var namesProp = maskProp.FindPropertyRelative(nameof(DecimationMask.BoneNames));
            var includeChildrenProp = maskProp.FindPropertyRelative(nameof(DecimationMask.IncludeChildBones));
            var thresholdProp = maskProp.FindPropertyRelative(nameof(DecimationMask.BoneWeightThreshold));
            var expandProp = maskProp.FindPropertyRelative(nameof(DecimationMask.BoneWeightExpandRadius));
            if (namesProp == null)
            {
                Stop();
                return;
            }

            var selected = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < namesProp.arraySize; i++)
            {
                var name = namesProp.GetArrayElementAtIndex(i).stringValue;
                if (!string.IsNullOrWhiteSpace(name))
                    selected.Add(name);
            }

            var includeChildren = includeChildrenProp != null && includeChildrenProp.boolValue;
            var threshold = thresholdProp != null ? thresholdProp.floatValue : DecimationMask.DefaultBoneWeightThreshold;
            var expandRadius = expandProp != null ? expandProp.floatValue : 0f;
            var controlId = GUIUtility.GetControlID(PickerControlHint, FocusType.Passive);

            if (evt.type == EventType.Layout && !evt.alt)
            {
                HandleUtility.AddDefaultControl(controlId);
                return;
            }

            if (evt.type == EventType.MouseLeaveWindow)
            {
                if (hoveredSceneView == view && hoveredBoneName != null)
                {
                    hoveredSceneView = null;
                    hoveredBoneName = null;
                    SceneView.RepaintAll();
                }
                return;
            }

            if (evt.alt || (evt.type == EventType.MouseDown && evt.button != 0))
            {
                if (hoveredSceneView == view && hoveredBoneName != null)
                {
                    hoveredSceneView = null;
                    hoveredBoneName = null;
                    SceneView.RepaintAll();
                }
            }

            if (evt.type == EventType.MouseMove && !evt.alt)
            {
                lastMousePosition = evt.mousePosition;
                var ray = HandleUtility.GUIPointToWorldRay(evt.mousePosition);
                if (TryPickBoneAtRay(renderer, source, ray, out var pickedBone, out _))
                {
                    hoveredSceneView = view;
                    hoveredBoneName = pickedBone;
                }
                else if (hoveredSceneView == view)
                {
                    hoveredSceneView = null;
                    hoveredBoneName = null;
                }
                SceneView.RepaintAll();
                return;
            }

            if (evt.type == EventType.MouseDown && evt.button == 0 && !evt.alt &&
                GUIUtility.hotControl == 0 && (HandleUtility.nearestControl == controlId || HandleUtility.nearestControl == 0))
            {
                lastMousePosition = evt.mousePosition;
                var ray = HandleUtility.GUIPointToWorldRay(evt.mousePosition);
                if (TryPickBoneAtRay(renderer, source, ray, out var pickedBone, out _))
                {
                    if (!selected.Remove(pickedBone))
                        selected.Add(pickedBone);
                    var ordered = selected.OrderBy(n => n, StringComparer.Ordinal).ToList();
                    namesProp.arraySize = ordered.Count;
                    for (var i = 0; i < ordered.Count; i++)
                        namesProp.GetArrayElementAtIndex(i).stringValue = ordered[i];
                    serialized.ApplyModifiedProperties();
                    expectedMaskFingerprint = DecimationMaskDrawer.ComputeMaskIdentityFingerprint(maskProp);
                    DecimationMasks.Clear();
                    hoveredSceneView = view;
                    hoveredBoneName = pickedBone;
                    SceneView.RepaintAll();
                    UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
                }
                evt.Use();
                return;
            }

            if (evt.type == EventType.Repaint)
            {
                var showHoverHere = hoveredSceneView == view && !evt.alt && !string.IsNullOrEmpty(hoveredBoneName);
                var hoverIsSelected = showHoverHere && selected.Contains(hoveredBoneName!);
                if (showHoverHere && DecimationMaskDrawer.HasNonSingularScale(renderer.transform))
                {
                    var hoverOverlay = EnsureHoverOverlayMesh(renderer, source, hoveredBoneName!, includeChildren, threshold, expandRadius);
                    if (hoverOverlay != null)
                    {
                        cachedBakedMesh ??= new Mesh { name = "MeshiaBonePickerBaked", hideFlags = HideFlags.HideAndDontSave };
                        renderer.BakeMesh(cachedBakedMesh, true);
                        var bakedVertices = cachedBakedMesh.vertices;
                        if (bakedVertices.Length == hoverOverlay.vertexCount)
                            hoverOverlay.vertices = bakedVertices;
                        var mat = GetHoverMaterial(hoverIsSelected);
                        if (mat != null)
                        {
                            mat.SetPass(0);
                            Graphics.DrawMeshNow(hoverOverlay, renderer.localToWorldMatrix, 0);
                        }
                    }
                }

                Handles.BeginGUI();
                try
                {
                    var viewWidth = Mathf.Max(120f, view.position.width);
                    var viewHeight = Mathf.Max(80f, view.position.height - 22f);
                    var banner = Tr("Meshia: Click mesh to add/remove bone weights (Esc to finish)");
                    var bannerStyle = EditorStyles.helpBox;
                    var bannerSize = bannerStyle.CalcSize(new GUIContent(banner));
                    var bannerWidth = Mathf.Min(bannerSize.x + 12f, Mathf.Max(80f, viewWidth - 24f));
                    var bannerHeight = bannerSize.y + 4f;
                    var bannerRect = new Rect(12f, Mathf.Max(8f, viewHeight - bannerHeight - 12f), bannerWidth, bannerHeight);
                    GUI.Box(bannerRect, banner, bannerStyle);

                    if (showHoverHere)
                    {
                        var tagText = hoverIsSelected
                            ? Format("− {0} (Remove)", hoveredBoneName!)
                            : Format("+ {0} (Add)", hoveredBoneName!);
                        var tagContent = new GUIContent(tagText);
                        cachedTagStyle ??= new GUIStyle(EditorStyles.helpBox) { fontStyle = FontStyle.Bold };
                        var tagSize = cachedTagStyle.CalcSize(tagContent);
                        var tagWidth = Mathf.Min(tagSize.x + 10f, Mathf.Max(60f, viewWidth - 16f));
                        var tagHeight = tagSize.y + 4f;
                        var tagX = lastMousePosition.x + 16f;
                        if (tagX + tagWidth > viewWidth - 8f)
                            tagX = lastMousePosition.x - tagWidth - 12f;
                        tagX = Mathf.Clamp(tagX, 8f, Mathf.Max(8f, viewWidth - tagWidth - 8f));
                        var tagY = lastMousePosition.y - tagHeight - 6f;
                        if (tagY < 8f)
                            tagY = lastMousePosition.y + 18f;
                        tagY = Mathf.Clamp(tagY, 8f, Mathf.Max(8f, viewHeight - tagHeight - 8f));
                        var tagRect = new Rect(tagX, tagY, tagWidth, tagHeight);
                        if (tagRect.Overlaps(bannerRect))
                            tagRect.y = Mathf.Max(8f, bannerRect.y - tagHeight - 6f);
                        GUI.Box(tagRect, tagContent, cachedTagStyle);
                    }
                }
                finally
                {
                    Handles.EndGUI();
                }
            }
        }
    }
}
