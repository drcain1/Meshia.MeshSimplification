#nullable enable
using System.Diagnostics.CodeAnalysis;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Meshia.MeshSimplification.Editor;
using Meshia.MeshSimplification.Editor.Localization;
using nadena.dev.ndmf.runtime;

namespace Meshia.MeshSimplification.Ndmf.Editor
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
                    AssetDatabase.GUIDToAssetPath("8132ade07e7e2b14dba6ea4ee4ef0867"));
            }
            if (visualTreeAsset == null)
            {
                return new HelpBox(LocalizationProvider.Tr("Meshia inspector UI asset could not be loaded."), HelpBoxMessageType.Error);
            }

            VisualElement root = new();
            visualTreeAsset.CloneTree(root);
            LegacyUpgradeNotice.AddIfNeeded(root);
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

    internal static class LegacyUpgradeNotice
    {
        private const string NewMeshiaKaiPerRendererType = "MeshiaKai.MeshSimplification.Ndmf.MeshiaMeshSimplifier";
        private const string NewMeshiaKaiCascadingType = "MeshiaKai.MeshSimplification.Ndmf.MeshiaCascadingAvatarMeshSimplifier";

        internal const string NoticeText =
            "Meshia Kai 1.4.0+ moved to a new package (io.github.drcain1.meshia-kai) so it can be installed side-by-side. " +
            "Keep this legacy package installed, install the new 'Meshia Kai' package in ALCOM/VCC, click 'Migrate to Meshia Kai' " +
            "(or Tools > Meshia Kai > Migrate old settings), save your scenes and prefabs, then remove 'Meshia Kai (Legacy 1.3.x)'.";

        private static bool? cachedIsNewPackageInstalled;

        internal static bool IsNewMeshiaKaiInstalled()
        {
            if (cachedIsNewPackageInstalled.HasValue)
            {
                return cachedIsNewPackageInstalled.Value;
            }

            var installed = false;
            foreach (var assembly in System.AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (assembly.GetType(NewMeshiaKaiPerRendererType, throwOnError: false) != null ||
                        assembly.GetType(NewMeshiaKaiCascadingType, throwOnError: false) != null)
                    {
                        installed = true;
                        break;
                    }
                }
                catch
                {
                    // Ignore dynamic or reflection-only assemblies that fail type lookup.
                }
            }

            cachedIsNewPackageInstalled = installed;
            return installed;
        }

        internal static void AddIfNeeded(VisualElement root)
        {
            if (root == null || IsNewMeshiaKaiInstalled())
            {
                return;
            }

            var notice = new HelpBox(NoticeText, HelpBoxMessageType.Info)
            {
                name = "LegacyUpgradeNotice",
            };
            notice.style.marginTop = 2;
            notice.style.marginBottom = 4;

            var languagePicker = root.Q("LanguagePicker");
            var insertIndex = languagePicker != null ? root.IndexOf(languagePicker) + 1 : 0;
            if (insertIndex >= 0 && insertIndex <= root.childCount)
            {
                root.Insert(insertIndex, notice);
            }
            else
            {
                root.Add(notice);
            }
        }
    }
}
