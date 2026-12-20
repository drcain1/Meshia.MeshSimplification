#nullable enable
using System.Diagnostics.CodeAnalysis;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using MeshiaKai.MeshSimplification.Editor;
using MeshiaKai.MeshSimplification.Editor.Localization;
using nadena.dev.ndmf.runtime;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    [CustomEditor(typeof(MeshiaMeshSimplifier))]
    [CanEditMultipleObjects]
    public class MeshiaMeshSimplifierEditor : UnityEditor.Editor
    {
        [SerializeField]
        VisualTreeAsset visualTreeAsset = null!;

        public override VisualElement CreateInspectorGUI()
        {
            if (visualTreeAsset == null)
            {
                visualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(
                    AssetDatabase.GUIDToAssetPath("60089fab465f9555b83693628a90b16b"));
            }
            if (visualTreeAsset == null)
            {
                return new HelpBox(LocalizationProvider.Tr("Meshia inspector UI asset could not be loaded."), HelpBoxMessageType.Error);
            }

            VisualElement root = new();
            if (target is Component targetComp)
            {
                var avatarRoot = SettingsMigrationTool.FindAvatarRoot(targetComp);
                var legacyConflicts = SettingsMigrationTool.FindEnabledLegacyComponents(avatarRoot);
                if (legacyConflicts.Count > 0 && avatarRoot != null)
                {
                    var conflictBox = new VisualElement { name = "LegacyConflictBanner" };
                    conflictBox.Add(new HelpBox(
                        LocalizationProvider.Format(
                            "Found {0} enabled legacy Meshia component(s) on this avatar. Both plugins may run on the same renderers until the legacy component is migrated or removed.",
                            legacyConflicts.Count),
                        HelpBoxMessageType.Warning));
                    var migrateBtn = new Button(() =>
                    {
                        var summary = SettingsMigrationTool.MigrateHierarchy(avatarRoot);
                        if (summary.MigratedCount > 0)
                        {
                            conflictBox.style.display = DisplayStyle.None;
                        }
                    })
                    {
                        text = LocalizationProvider.Tr("Migrate legacy components on avatar"),
                    };
                    conflictBox.Add(migrateBtn);
                    root.Add(conflictBox);
                }
            }
            visualTreeAsset.CloneTree(root);
            var protectedAreasField = new PropertyField(serializedObject.FindProperty("ProtectedAreas"), "Protected areas")
            {
                name = "ProtectedAreasField",
            };
            root.Add(protectedAreasField);
            LocalizationProvider.Bind(root, Repaint);
            LocalizationProvider.SetMinimum(root.Q<FloatField>("TargetValueField"), 0f);
            LocalizationProvider.BindEnum(root.Q<DropdownField>("TargetKindField"), serializedObject.FindProperty("target.Kind"));
            root.Bind(serializedObject);
            DecimationMaskDrawer.BindProtectedAreasDefaults(protectedAreasField, () =>
                this == null || target == null ? null : serializedObject.FindProperty("ProtectedAreas"));
            var targetKind = serializedObject.FindProperty("target.Kind");
            void RefreshAlgorithmOptions()
            {
                MeshSimplifierOptionsDrawer.SetAlgorithmVisibility(root,
                    targetKind.hasMultipleDifferentValues ? null : (MeshSimplificationTargetKind?)targetKind.intValue);
            }
            root.TrackPropertyValue(targetKind, _ => RefreshAlgorithmOptions());
            RefreshAlgorithmOptions();

            var ndmfNotImportedWarning = root.Q<HelpBox>("NdmfNotImportedWarning");
            DisplayStyle warningDisplayStyle;
#if ENABLE_NDMF
            warningDisplayStyle = DisplayStyle.None;
#else
            warningDisplayStyle = DisplayStyle.Flex;
#endif
            ndmfNotImportedWarning.style.display = warningDisplayStyle;

            var previewUvsButton = root.Q<Button>("PreviewUvsButton");
            var bakeMeshButton = root.Q<Button>("BakeMeshButton");
            void RefreshActionButtons()
            {
                var hasSingleMesh = targets.Length == 1 && target is MeshiaMeshSimplifier component &&
                    component != null && TryGetTargetMesh(component, out _, out _);
                previewUvsButton.SetEnabled(hasSingleMesh);
                if (bakeMeshButton != null)
                {
                    bakeMeshButton.SetEnabled(hasSingleMesh);
                    bakeMeshButton.style.display = hasSingleMesh ? DisplayStyle.Flex : DisplayStyle.None;
                }
            }
            RefreshActionButtons();
            root.TrackSerializedObjectValue(serializedObject, _ => RefreshActionButtons());

            previewUvsButton.clicked += () =>
            {
                if (targets.Length != 1)
                {
                    return;
                }

                var component = (MeshiaMeshSimplifier)target;
                if (!TryGetTargetMesh(component, out var renderer, out var sourceMesh))
                {
                    return;
                }

                serializedObject.ApplyModifiedProperties();
                var avatarRoot = RuntimeUtil.FindAvatarInParents(component.transform)?.gameObject ?? component.gameObject;
                var resolvedOptions = NdmfPlugin.ResolveOptions(avatarRoot, renderer, component.options, includeVisibilityCut: true);
                var simplifiedMesh = new Mesh { name = $"{sourceMesh.name}-UV-Preview" };
                try
                {
                    var protection = DecimationMasks.Resolve(renderer, sourceMesh, component.ProtectedAreas);
                    var report = MeshSimplifier.SimplifyWithReport(
                        sourceMesh,
                        DecimationMasks.SupportedTarget(component.target, sourceMesh, protection),
                        resolvedOptions,
                        null,
                        simplifiedMesh,
                        protection);
                    MeshUvPreviewWindow.ShowComparison(sourceMesh, simplifiedMesh);
                    MeshUvPreviewWindow.ShowFallbackNotification(sourceMesh, report);
                }
                catch
                {
                    DestroyImmediate(simplifiedMesh);
                    throw;
                }
            };

            if (bakeMeshButton != null)
            {
                bakeMeshButton.clicked += () =>
                {
                    if (targets.Length != 1)
                    {
                        return;
                    }

                    var component = (MeshiaMeshSimplifier)target;
                    if (!TryGetTargetMesh(component, out var renderer, out var targetMesh))
                    {
                        return;
                    }

                    var assetPath = EditorUtility.SaveFilePanelInProject(
                        LocalizationProvider.Tr("Save baked mesh"),
                        $"{targetMesh.name}-Simplified",
                        "asset",
                        LocalizationProvider.Tr("Save baked mesh"));
                    if (string.IsNullOrEmpty(assetPath))
                    {
                        return;
                    }

                    serializedObject.ApplyModifiedProperties();
                    var avatarRoot = RuntimeUtil.FindAvatarInParents(component.transform)?.gameObject ?? component.gameObject;
                    var resolvedOptions = NdmfPlugin.ResolveOptions(avatarRoot, renderer, component.options, includeVisibilityCut: true);
                    var simplifiedMesh = new Mesh { name = $"{targetMesh.name}-Simplified" };
                    try
                    {
                        var protection = DecimationMasks.Resolve(renderer, targetMesh, component.ProtectedAreas);
                        MeshSimplifier.SimplifyWithReport(
                            targetMesh,
                            DecimationMasks.SupportedTarget(component.target, targetMesh, protection),
                            resolvedOptions,
                            null,
                            simplifiedMesh,
                            protection);
                        AssetDatabase.CreateAsset(simplifiedMesh, assetPath);
                        AssetDatabase.SaveAssets();
                    }
                    catch
                    {
                        DestroyImmediate(simplifiedMesh);
                        throw;
                    }
                };
            }

            return root;
        }

        private static bool TryGetTargetMesh(MeshiaMeshSimplifier ndmfMeshSimplifier,
            [NotNullWhen(true)] out Renderer? renderer, [NotNullWhen(true)] out Mesh? targetMesh)
        {
            renderer = null;
            targetMesh = null;
            if (!ndmfMeshSimplifier.TryGetComponent<Renderer>(out var found) ||
                found is not (MeshRenderer or SkinnedMeshRenderer))
            {
                return false;
            }
            targetMesh = RendererUtility.GetMesh(found);
            if (targetMesh == null)
            {
                return false;
            }
            renderer = found;
            return true;
        }
    }
}
