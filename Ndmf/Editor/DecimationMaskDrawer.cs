#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using static Meshia.MeshSimplification.Editor.Localization.LocalizationProvider;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Meshia.MeshSimplification.Ndmf.Editor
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

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            var kindProp = property.FindPropertyRelative(nameof(DecimationMask.Kind));
            var rows = kindProp != null && (DecimationMaskKind)kindProp.enumValueIndex == DecimationMaskKind.BlendShape ? 9 : 8;
            return Row * rows + 6;
        }
        public override VisualElement CreatePropertyGUI(SerializedProperty property) => new IMGUIContainer(() =>
        {
            try
            {
                if (property.serializedObject.targetObject == null)
                    return;
                OnGUI(EditorGUILayout.GetControlRect(false, GetPropertyHeight(property, GUIContent.none)), property, GUIContent.none);
            }
            catch (ObjectDisposedException)
            {
            } // The virtualized row was removed during this repaint.
        });

        public override void OnGUI(Rect rect, SerializedProperty property, GUIContent label)
        {
            property.serializedObject.UpdateIfRequiredOrScript();
            EditorGUI.BeginProperty(rect, label, property);
            try
            {
                var enabled = property.FindPropertyRelative(nameof(DecimationMask.Enabled));
                var kindProp = property.FindPropertyRelative(nameof(DecimationMask.Kind));
                var kind = (DecimationMaskKind)kindProp.enumValueIndex;
                var isMulti = property.serializedObject.isEditingMultipleObjects;
                var renderer = isMulti ? null : FindRenderer(property);
                var mesh = renderer == null ? null : RendererUtility.GetMesh(renderer);
                var line = new Rect(rect.x, rect.y, rect.width, Row - 2);

                EditorGUI.BeginChangeCheck();
                var enabledLabel = kind == DecimationMaskKind.BlendShape
                    ? Tr("Protect blendshape area")
                    : Tr("Protect painted area");
                EditorGUI.PropertyField(line, enabled, new GUIContent(enabledLabel));
                if (EditorGUI.EndChangeCheck())
                {
                    // IMGUIContainer does not apply SerializedProperty edits for us.
                    // Commit the toggle independently of the fields below.
                    property.serializedObject.ApplyModifiedProperties();
                    DecimationMasks.Clear();
                    SceneView.RepaintAll();
                }

                line.y += Row;
                EditorGUI.BeginChangeCheck();
                var kindLabels = new[] { Tr("Painted texture"), Tr("BlendShape") };
                var nextKind = (DecimationMaskKind)EditorGUI.Popup(line, Tr("Mode"), (int)kind, kindLabels);
                if (EditorGUI.EndChangeCheck() && nextKind != kind)
                {
                    kindProp.enumValueIndex = (int)nextKind;
                    property.serializedObject.ApplyModifiedProperties();
                    DecimationMasks.Clear();
                    SceneView.RepaintAll();
                    kind = nextKind;
                }

                line.y += Row;
                if (kind == DecimationMaskKind.BlendShape)
                {
                    DrawBlendShapeGUI(line, property, enabled, renderer, mesh, isMulti);
                }
                else
                {
                    DrawPaintedTextureGUI(line, property, enabled, renderer, isMulti);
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
            EditorGUI.LabelField(line, Tr("White: keep unchanged. Black: allow reduction."));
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
                };
                matchedCount = DecimationMasks.ResolveBlendShapeIndices(mesh, probe, out var missingNames).Length;
                missingCount = missingNames?.Count ?? 0;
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

        private static Renderer? FindRenderer(SerializedProperty property)
        {
            if (property.serializedObject.targetObject is MeshiaMeshSimplifier single)
                return single.GetComponent<Renderer>();
#if ENABLE_MODULAR_AVATAR
            if (property.serializedObject.targetObject is MeshiaCascadingAvatarMeshSimplifier cascade)
            {
                var match = EntryIndexRegex.Match(property.propertyPath);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var index) && index < cascade.Entries.Count)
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

    [InitializeOnLoad]
    internal static class DecimationMaskOverlay
    {
        private static Renderer? renderer;
        private static Mesh? cachedSource;
        private static ProtectedVertexSelection? cachedSelection;
        private static Mesh? cachedOverlayMesh;
        private static Mesh? cachedBakedMesh;
        private static Material? overlayMaterial;
        private static readonly Color OverlayColor = new(1f, .25f, .6f, .35f);

        static DecimationMaskOverlay()
        {
            SceneView.duringSceneGui += Draw;
            AssemblyReloadEvents.beforeAssemblyReload += Cleanup;
        }

        internal static void Toggle(Renderer target)
        {
            renderer = renderer == target ? null : target;
            if (renderer == null) CleanupCache();
            SceneView.RepaintAll();
        }

        private static void Cleanup()
        {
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
            if (cachedOverlayMesh != null && ReferenceEquals(cachedSource, source) && Equals(cachedSelection, selection))
                return cachedOverlayMesh;

            CleanupCache();
            var protectedIndices = new List<int>();
            var touchedIndices = new List<int>();
            for (var sub = 0; sub < source.subMeshCount; sub++)
            {
                if (source.GetTopology(sub) != MeshTopology.Triangles) continue;
                var tris = source.GetTriangles(sub);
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
            cachedOverlayMesh.vertices = source.vertices;
            cachedOverlayMesh.SetTriangles(drawIndices, 0, false);
            cachedSource = source;
            cachedSelection = selection;
            return cachedOverlayMesh;
        }

        private static void Draw(SceneView view)
        {
            if (renderer == null || Event.current.type != EventType.Repaint)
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
}
