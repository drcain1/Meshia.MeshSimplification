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
            root.Add(LegacyUpgradeNotice.CreateMigratedDisabledNotice());
            var activeBody = new VisualElement { name = "LegacyActiveBody" };
            root.Add(activeBody);
            visualTreeAsset.CloneTree(activeBody);
            LegacyUpgradeNotice.AddIfNeeded(activeBody);
            var protectedAreasField = new PropertyField(serializedObject.FindProperty("ProtectedAreas"), "Protected areas")
            {
                name = "ProtectedAreasField",
            };
            activeBody.Add(protectedAreasField);
            LegacyUpgradeNotice.SyncMigratedDisabledState(root, targets);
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
            root.TrackSerializedObjectValue(serializedObject, _ =>
            {
                LegacyUpgradeNotice.SyncMigratedDisabledState(root, targets);
                RefreshActionButtons();
            });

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
            "Meshia Kai 1.4.0+ moved to the independent 'Meshia Kai' package (io.github.drcain1.meshia-kai). " +
            "Install 'Meshia Kai' in ALCOM/VCC (if not already installed), then click 'Migrate to Meshia Kai' " +
            "(or Tools > Meshia Kai > Migrate old settings). Keeping this 1.3.x compatibility bridge installed is safe for other scenes and prefabs.";

        internal const string MigratedDisabledNoticeText =
            "Disabled — migrated to Meshia Kai. This legacy 1.3.x component is inactive; open Prefab Mode to remove it permanently.";

        private static bool? cachedIsNewPackageInstalled;

        internal static HelpBox CreateMigratedDisabledNotice()
        {
            var notice = new HelpBox(MigratedDisabledNoticeText, HelpBoxMessageType.Info)
            {
                name = "LegacyMigratedDisabledNotice",
            };
            notice.style.marginTop = 2;
            notice.style.marginBottom = 4;
            notice.style.display = DisplayStyle.None;
            return notice;
        }

        internal static bool HasMatchingNewComponent(Component? component)
        {
            if (component == null)
            {
                return false;
            }

            var expectedTypeName = component is MeshiaMeshSimplifier
                ? NewMeshiaKaiPerRendererType
                : NewMeshiaKaiCascadingType;
            var components = component.gameObject.GetComponents<Component>();
            for (var i = 0; i < components.Length; i++)
            {
                var candidate = components[i];
                if (candidate != null && string.Equals(candidate.GetType().FullName, expectedTypeName, System.StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool IsDisabledAndMigrated(MonoBehaviour? component)
            => component != null && !component.enabled && HasMatchingNewComponent(component);

        internal static void SyncMigratedDisabledState(VisualElement? root, UnityEngine.Object[]? targets)
        {
            if (root == null)
            {
                return;
            }

            var notice = root.Q<HelpBox>("LegacyMigratedDisabledNotice");
            var body = root.Q<VisualElement>("LegacyActiveBody");
            if (notice == null || body == null)
            {
                return;
            }

            var hideBody = targets != null && targets.Length > 0;
            if (hideBody)
            {
                for (var i = 0; i < targets!.Length; i++)
                {
                    if (targets[i] is not MonoBehaviour mb || !IsDisabledAndMigrated(mb))
                    {
                        hideBody = false;
                        break;
                    }
                }
            }

            notice.style.display = hideBody ? DisplayStyle.Flex : DisplayStyle.None;
            body.style.display = hideBody ? DisplayStyle.None : DisplayStyle.Flex;
        }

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
