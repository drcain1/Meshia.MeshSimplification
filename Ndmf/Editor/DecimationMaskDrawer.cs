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

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label) => Row * 7 + 6;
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
                var enabled = property.FindPropertyRelative("Enabled");
                var slot = property.FindPropertyRelative("MaterialSlot");
                var texture = property.FindPropertyRelative("Texture");
                var isMulti = property.serializedObject.isEditingMultipleObjects;
                var renderer = isMulti ? null : FindRenderer(property);
                var line = new Rect(rect.x, rect.y, rect.width, Row - 2);
                EditorGUI.BeginChangeCheck();
                EditorGUI.PropertyField(line, enabled, new GUIContent(Tr("Protect painted area")));
                if (EditorGUI.EndChangeCheck())
                {
                    // IMGUIContainer does not apply SerializedProperty edits for us.
                    // Commit the toggle independently of the texture/slot fields below.
                    property.serializedObject.ApplyModifiedProperties();
                    DecimationMasks.Clear();
                }
                line.y += Row;
                EditorGUI.BeginChangeCheck();
                if (renderer != null && renderer.sharedMaterials.Length > 0)
                {
                    var missingLabel = Tr("Missing material");
                    var names = renderer.sharedMaterials.Select((m, i) => $"{i}: {(m == null ? missingLabel : m.name)}").ToArray();
                    slot.intValue = EditorGUI.Popup(line, Tr("Material slot"), slot.intValue, names);
                }
                else
                    EditorGUI.PropertyField(line, slot, new GUIContent(Tr("Material slot")));
                line.y += Row;
                EditorGUI.PropertyField(line, texture, new GUIContent(Tr("Mask texture")));
                line.y += Row;
                if (EditorGUI.EndChangeCheck())
                {
                    if (!isMulti)
                    {
                        property.FindPropertyRelative("SourceMesh").objectReferenceValue = renderer == null ? null : RendererUtility.GetMesh(renderer);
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
                                property.FindPropertyRelative("SourceMesh").objectReferenceValue = RendererUtility.GetMesh(renderer!);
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
            finally
            {
                EditorGUI.EndProperty();
            }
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
                }
            }
            if (protectedIndices.Count == 0)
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
            cachedOverlayMesh.SetTriangles(protectedIndices, 0, false);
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
            material.SetColor("_Color", OverlayColor);
            material.SetPass(0);
            Graphics.DrawMeshNow(overlay, renderer.localToWorldMatrix);
        }
    }
}
