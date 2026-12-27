#nullable enable
/*
 * SettingsMigrationTool for Meshia Kai.
 * Modeled on SettingsMigrationTool.cs from touma-tw/Meshia.MeshSimplification at commit
 * 7bb60c27286298e3b96251cb87dd497a3fcdfda2 (4.2.3), adapted for Meshia Kai's FA-QEM, Protected Areas,
 * hidden-field preservation, dual legacy/upstream migration policy, Prefab safety, and EN/JA localization.
 * Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
 * Original MIT license and copyright notice retained in Licenses/TOUMA-MIT.txt.
 */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MeshiaKai.MeshSimplification.Editor.Localization;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Migrates legacy Meshia components (Ram.Type-0 upstream Meshia or Meshia Kai 1.0–1.3.x)
    /// into independent Meshia Kai 1.4+ components without compile-time references to old assemblies.
    /// </summary>
    [InitializeOnLoad]
    internal static class SettingsMigrationTool
    {
        private const string MenuRoot = "Tools/Meshia Kai/";
        private const string MigrateMenuPath = MenuRoot + "Migrate old settings (selected hierarchy)";
        private const string CleanupMenuPath = MenuRoot + "Remove old components (selected hierarchy)";

        internal const string LegacyCascadingFullName = "Meshia.MeshSimplification.Ndmf.MeshiaCascadingAvatarMeshSimplifier";
        internal const string LegacyPerRendererFullName = "Meshia.MeshSimplification.Ndmf.MeshiaMeshSimplifier";

        private static readonly HashSet<string> SkippedRootProperties = new(StringComparer.Ordinal)
        {
            "m_Script",
            "m_ObjectHideFlags",
            "m_CorrespondingSourceObject",
            "m_PrefabInstance",
            "m_PrefabAsset",
            "m_GameObject",
            "m_Enabled",
            "m_EditorHideFlags",
            "m_EditorClassIdentifier",
        };

        internal enum LegacyComponentKind
        {
            None = 0,
            PerRenderer = 1,
            Cascading = 2,
        }

        internal sealed class MigrationSummary
        {
            public int MigratedCount;
            public int SkippedCount;
            public int ConflictCount;
            public int PrefabDisabledCount;
            public readonly StringBuilder Report = new();
        }

        internal static Func<Component, LegacyComponentKind>? LegacyClassifierOverrideForTests;
        internal static Action<MigrationSummary>? ShowMigrationDialogOverrideForTests;

        static SettingsMigrationTool()
        {
            UnityEditor.Editor.finishedDefaultHeaderGUI -= OnHeaderGUI;
            UnityEditor.Editor.finishedDefaultHeaderGUI += OnHeaderGUI;
        }

        private static string Tr(string text) => LocalizationProvider.Tr(text);
        private static string Format(string text, params object[] args) => LocalizationProvider.Format(text, args);

        internal static LegacyComponentKind ClassifyLegacyComponent(Component? component)
        {
            if (component == null)
            {
                return LegacyComponentKind.None;
            }

            if (component is MeshiaMeshSimplifier)
            {
                return LegacyComponentKind.None;
            }
#if ENABLE_MODULAR_AVATAR
            if (component is MeshiaCascadingAvatarMeshSimplifier)
            {
                return LegacyComponentKind.None;
            }
#endif
            if (LegacyClassifierOverrideForTests != null)
            {
                var overridden = LegacyClassifierOverrideForTests(component);
                if (overridden != LegacyComponentKind.None)
                {
                    return overridden;
                }
            }

            var fullName = component.GetType().FullName;
            if (string.Equals(fullName, LegacyCascadingFullName, StringComparison.Ordinal))
            {
                return LegacyComponentKind.Cascading;
            }

            if (string.Equals(fullName, LegacyPerRendererFullName, StringComparison.Ordinal))
            {
                return LegacyComponentKind.PerRenderer;
            }

            return LegacyComponentKind.None;
        }

        internal static bool IsLegacyComponent(Component? component) =>
            ClassifyLegacyComponent(component) != LegacyComponentKind.None;

        internal static List<MonoBehaviour> FindEnabledLegacyComponents(GameObject? root)
        {
            var result = new List<MonoBehaviour>();
            if (root == null)
            {
                return result;
            }

            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb != null && mb.enabled && IsLegacyComponent(mb))
                {
                    result.Add(mb);
                }
            }

            return result;
        }

        internal static GameObject? FindAvatarRoot(Component? component)
        {
            if (component == null)
            {
                return null;
            }

            var avatarRoot = nadena.dev.ndmf.runtime.RuntimeUtil.FindAvatarInParents(component.transform);
            return avatarRoot != null ? avatarRoot.gameObject : component.transform.root.gameObject;
        }

        // ---------- Inspector Header Banner ----------

        private static void OnHeaderGUI(UnityEditor.Editor editor)
        {
            if (editor == null || editor.targets == null || editor.targets.Length == 0)
            {
                return;
            }

            var targets = editor.targets
                .OfType<GameObject>()
                .Where(go => go != null && !EditorUtility.IsPersistent(go) && HasLegacyComponent(go))
                .ToArray();
            if (targets.Length == 0)
            {
                return;
            }

            EditorGUILayout.Space();
            EditorGUILayout.HelpBox(
                Tr("This object uses an older Meshia component (original Meshia or Meshia Kai 1.0–1.3.x). Migrate it to Meshia Kai to keep your settings and avoid duplicate simplification."),
                MessageType.Info);

            if (GUILayout.Button(Tr("Migrate to Meshia Kai")))
            {
                EditorApplication.delayCall += () =>
                {
                    var summary = MigrateGameObjects(targets);
                    ShowMigrationDialog(summary);
                };
            }
        }

        internal static bool HasLegacyComponent(GameObject go)
        {
            if (go == null || EditorUtility.IsPersistent(go))
            {
                return false;
            }

            foreach (var mb in go.GetComponents<MonoBehaviour>())
            {
                var kind = ClassifyLegacyComponent(mb);
                if (kind == LegacyComponentKind.None)
                {
                    continue;
                }

                // A disabled legacy component on a GameObject that already holds the migrated Meshia Kai
                // component (e.g. prefab-owned legacy component disabled by migration) needs no banner.
                if (!mb.enabled && HasMatchingDestinationComponent(go, kind))
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        private static bool HasMatchingDestinationComponent(GameObject go, LegacyComponentKind kind)
        {
            if (kind == LegacyComponentKind.PerRenderer)
            {
                return go.GetComponent<MeshiaMeshSimplifier>() != null;
            }
#if ENABLE_MODULAR_AVATAR
            if (kind == LegacyComponentKind.Cascading)
            {
                return go.GetComponent<MeshiaCascadingAvatarMeshSimplifier>() != null;
            }
#endif
            return false;
        }

        private static void RecordPrefabModificationsIfNeeded(Object obj)
        {
            if (obj != null && PrefabUtility.IsPartOfPrefabInstance(obj))
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(obj);
            }
        }

        // ---------- Tools Menu ----------

        [MenuItem(MigrateMenuPath, true)]
        [MenuItem(CleanupMenuPath, true)]
        private static bool ValidateSelection() =>
            Selection.activeGameObject != null && !EditorUtility.IsPersistent(Selection.activeGameObject);

        [MenuItem(MigrateMenuPath, false, 100)]
        private static void MigrateSelectedHierarchyMenu()
        {
            var root = Selection.activeGameObject;
            if (root == null || EditorUtility.IsPersistent(root))
            {
                return;
            }

            var summary = MigrateHierarchy(root);
            ShowMigrationDialog(summary);
        }

        [MenuItem(CleanupMenuPath, false, 101)]
        private static void RemoveOldSelectedHierarchyMenu()
        {
            var root = Selection.activeGameObject;
            if (root == null || EditorUtility.IsPersistent(root))
            {
                return;
            }

            var (removed, prefabSkipped) = RemoveLegacyComponentsInHierarchy(root);
            if (removed == 0 && prefabSkipped == 0)
            {
                EditorUtility.DisplayDialog(
                    Tr("Meshia Kai Migration"),
                    Tr("No old Meshia components found under the selection."),
                    "OK");
            }
            else if (prefabSkipped > 0)
            {
                EditorUtility.DisplayDialog(
                    Tr("Meshia Kai Migration"),
                    Format("Removed {0} old component(s). {1} component(s) belong to a Prefab asset and were disabled instead; open Prefab Mode to remove them permanently.", removed, prefabSkipped),
                    "OK");
            }
            else
            {
                EditorUtility.DisplayDialog(
                    Tr("Meshia Kai Migration"),
                    Format("Removed {0} old component(s).", removed),
                    "OK");
            }
        }

        // ---------- Core Migration Entry Points ----------

        internal static MigrationSummary MigrateGameObjects(IEnumerable<GameObject> gameObjects)
        {
            var summary = new MigrationSummary();
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(Tr("Migrate settings to Meshia Kai"));
            var undoGroup = Undo.GetCurrentGroup();

            foreach (var go in gameObjects)
            {
                if (go == null || EditorUtility.IsPersistent(go))
                {
                    continue;
                }

                var components = go.GetComponents<MonoBehaviour>();
                foreach (var old in components)
                {
                    var kind = ClassifyLegacyComponent(old);
                    if (kind != LegacyComponentKind.None)
                    {
                        MigrateComponentCore(old, kind, summary);
                    }
                }
            }

            Undo.CollapseUndoOperations(undoGroup);
            return summary;
        }

        internal static MigrationSummary MigrateHierarchy(GameObject root)
        {
            var summary = new MigrationSummary();
            if (root == null || EditorUtility.IsPersistent(root))
            {
                return summary;
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(Tr("Migrate settings to Meshia Kai"));
            var undoGroup = Undo.GetCurrentGroup();

            var components = root.GetComponentsInChildren<MonoBehaviour>(true);
            foreach (var old in components)
            {
                var kind = ClassifyLegacyComponent(old);
                if (kind != LegacyComponentKind.None)
                {
                    MigrateComponentCore(old, kind, summary);
                }
            }

            Undo.CollapseUndoOperations(undoGroup);
            return summary;
        }

        internal static (int removed, int prefabDisabled) RemoveLegacyComponentsInHierarchy(GameObject root)
        {
            var removed = 0;
            var prefabDisabled = 0;
            if (root == null || EditorUtility.IsPersistent(root))
            {
                return (0, 0);
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(Tr("Remove old Meshia components"));
            var undoGroup = Undo.GetCurrentGroup();

            foreach (var old in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!IsLegacyComponent(old) || EditorUtility.IsPersistent(old))
                {
                    continue;
                }

                if (CanDestroyComponentInCurrentContext(old))
                {
                    Undo.DestroyObjectImmediate(old);
                    removed++;
                }
                else
                {
                    Undo.RecordObject(old, Tr("Disable prefab-owned legacy Meshia component"));
                    old.enabled = false;
                    InternalEditorUtility.SetIsInspectorExpanded(old, false);
                    RecordPrefabModificationsIfNeeded(old);
                    EditorUtility.SetDirty(old);
                    prefabDisabled++;
                }
            }

            if (prefabDisabled > 0)
            {
                ActiveEditorTracker.sharedTracker?.ForceRebuild();
            }

            Undo.CollapseUndoOperations(undoGroup);
            return (removed, prefabDisabled);
        }

        internal static bool MigrateComponentCore(MonoBehaviour old, LegacyComponentKind kind, MigrationSummary summary)
        {
            if (old == null || kind == LegacyComponentKind.None || EditorUtility.IsPersistent(old))
            {
                return false;
            }

            var go = old.gameObject;
            var srcSo = new SerializedObject(old);
            var isMeshiaKai1x = IsMeshiaKai1xSerialized(srcSo, kind == LegacyComponentKind.Cascading);
            var wasEnabled = old.enabled;

            if (kind == LegacyComponentKind.PerRenderer)
            {
                var existingDst = go.GetComponent<MeshiaMeshSimplifier>();
                if (existingDst != null)
                {
                    if (!wasEnabled)
                    {
                        summary.SkippedCount++;
                        return false;
                    }

                    summary.ConflictCount++;
                    var conflictNote = Tr("[Conflict: Meshia Kai component already exists on this object; skipped to avoid overwriting]");
                    summary.Report.AppendLine($"  • {GetHierarchyPath(go)} {conflictNote}");
                    return false;
                }

                var dst = Undo.AddComponent<MeshiaMeshSimplifier>(go);
                Undo.RecordObject(dst, Tr("Migrate settings to Meshia Kai"));
                dst.enabled = wasEnabled;

                if (isMeshiaKai1x)
                {
                    var dstSo = new SerializedObject(dst);
                    CopyRootPropertiesByName(srcSo, dstSo);
                    dstSo.ApplyModifiedPropertiesWithoutUndo();
                    RecordPrefabModificationsIfNeeded(dst);
                    EditorUtility.SetDirty(dst);
                }
                else
                {
                    MigrateUpstreamPerRenderer(srcSo, dst);
                }

                var destroyedOld = FinalizeLegacyComponentRemoval(old, summary, GetHierarchyPath(go), "Meshia Kai Mesh Simplifier", isMeshiaKai1x);
                if (!destroyedOld)
                {
                    InternalEditorUtility.SetIsInspectorExpanded(dst, true);
                    ActiveEditorTracker.sharedTracker?.ForceRebuild();
                }
                summary.MigratedCount++;
                return true;
            }

#if ENABLE_MODULAR_AVATAR
            if (kind == LegacyComponentKind.Cascading)
            {
                var existingDst = go.GetComponent<MeshiaCascadingAvatarMeshSimplifier>();
                if (existingDst != null)
                {
                    if (!wasEnabled)
                    {
                        summary.SkippedCount++;
                        return false;
                    }

                    summary.ConflictCount++;
                    var conflictNote = Tr("[Conflict: Meshia Kai component already exists on this object; skipped to avoid overwriting]");
                    summary.Report.AppendLine($"  • {GetHierarchyPath(go)} {conflictNote}");
                    return false;
                }

                var scope = old.transform.parent;
                var existingSiblings = FindCascadingInScope(scope);
                var dst = Undo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>(go);
                Undo.RecordObject(dst, Tr("Migrate settings to Meshia Kai"));
                dst.enabled = wasEnabled;

                if (isMeshiaKai1x)
                {
                    var dstSo = new SerializedObject(dst);
                    CopyRootPropertiesByName(srcSo, dstSo);
                    dstSo.ApplyModifiedPropertiesWithoutUndo();
                    RecordPrefabModificationsIfNeeded(dst);
                    EditorUtility.SetDirty(dst);
                }
                else
                {
                    MigrateUpstreamCascading(srcSo, dst);
                }

                var destroyedOld = FinalizeLegacyComponentRemoval(
                    old,
                    summary,
                    GetHierarchyPath(go),
                    "Meshia Kai Cascading Avatar Mesh Simplifier",
                    isMeshiaKai1x);

                if (!destroyedOld)
                {
                    InternalEditorUtility.SetIsInspectorExpanded(dst, true);
                    ActiveEditorTracker.sharedTracker?.ForceRebuild();
                }

                // Never destructively delete independently configured sibling Meshia Kai components;
                // report a conflict so the user can review and decide which component to keep.
                if (existingSiblings.Count > 0)
                {
                    summary.ConflictCount += existingSiblings.Count;
                    var siblingNote = Format("[Warning: {0} other Meshia Kai cascading component(s) already exist under the same parent and were kept; remove extras manually]", existingSiblings.Count);
                    summary.Report.AppendLine($"    {siblingNote}");
                }

                // Rename old default holder GameObject if it has not been customized.
                if (destroyedOld && (go.name == "Meshia Cascading Avatar Mesh Simplifier" || go.name == "Cascading Avatar Mesh Simplifier"))
                {
                    Undo.RecordObject(go, Tr("Rename Meshia Kai holder object"));
                    go.name = "Meshia Kai Avatar Mesh Simplifier";
                    RecordPrefabModificationsIfNeeded(go);
                    EditorUtility.SetDirty(go);
                }

                summary.MigratedCount++;
                return true;
            }
#endif
            return false;
        }

        private static bool FinalizeLegacyComponentRemoval(
            MonoBehaviour old,
            MigrationSummary summary,
            string hierarchyPath,
            string destinationLabel,
            bool isMeshiaKai1x)
        {
            var sourceTag = isMeshiaKai1x ? "Meshia Kai 1.x" : Tr("Original Meshia");
            if (CanDestroyComponentInCurrentContext(old))
            {
                Undo.DestroyObjectImmediate(old);
                summary.Report.AppendLine($"  • {hierarchyPath} ({sourceTag}) → {destinationLabel}");
                return true;
            }

            Undo.RecordObject(old, Tr("Disable prefab-owned legacy Meshia component"));
            old.enabled = false;
            InternalEditorUtility.SetIsInspectorExpanded(old, false);
            RecordPrefabModificationsIfNeeded(old);
            EditorUtility.SetDirty(old);
            summary.PrefabDisabledCount++;
            var prefabPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(old);
            var prefabNote = Format("[Prefab-owned: old component disabled; open '{0}' to remove]", prefabPath);
            summary.Report.AppendLine($"  • {hierarchyPath} ({sourceTag}) → {destinationLabel} {prefabNote}");
            return false;
        }

        private static bool CanDestroyComponentInCurrentContext(Component component)
        {
            if (component == null || EditorUtility.IsPersistent(component))
            {
                return false;
            }

            // Even inside Prefab Mode, nested prefab instances belong to another prefab asset
            // and must only be destroyed if the component is an added override in the current context.
            return !PrefabUtility.IsPartOfPrefabInstance(component) || PrefabUtility.IsAddedComponentOverride(component);
        }

        internal static bool IsMeshiaKai1xSerialized(SerializedObject srcSo, bool isCascading)
        {
            if (isCascading)
            {
                if (srcSo.FindProperty("BuildTriangleReserve") != null)
                {
                    return true;
                }

                var entries = srcSo.FindProperty("Entries");
                if (entries != null && entries.isArray && entries.arraySize > 0)
                {
                    var first = entries.GetArrayElementAtIndex(0);
                    if (first.FindPropertyRelative("ProtectedAreas") != null
                        || first.FindPropertyRelative("Algorithm") != null
                        || first.FindPropertyRelative("CutBudgetVersion") != null
                        || first.FindPropertyRelative("Options.FaQem") != null)
                    {
                        return true;
                    }
                }

                return false;
            }

            return srcSo.FindProperty("ProtectedAreas") != null
                || srcSo.FindProperty("options.FaQem") != null
                || srcSo.FindProperty("Options.FaQem") != null;
        }

        private static void MigrateUpstreamPerRenderer(SerializedObject srcSo, MeshiaMeshSimplifier dst)
        {
            var dstSo = new SerializedObject(dst);

            // Initialize from Meshia Kai's FA-QEM defaults.
            dst.options = MeshSimplifierOptions.AvatarInitial;
            dst.ProtectedAreas.Clear();

            var srcPreserveBorder = srcSo.FindProperty("options.PreserveBorderEdges")
                ?? srcSo.FindProperty("Options.PreserveBorderEdges");
            if (srcPreserveBorder != null && srcPreserveBorder.propertyType == SerializedPropertyType.Boolean)
            {
                dst.options.PreserveBorderEdges = srcPreserveBorder.boolValue;
            }

            var srcTarget = srcSo.FindProperty("target") ?? srcSo.FindProperty("Target");
            if (srcTarget != null)
            {
                var kindProp = srcTarget.FindPropertyRelative("Kind");
                var valueProp = srcTarget.FindPropertyRelative("Value");
                if (kindProp != null && valueProp != null)
                {
                    var rawKind = kindProp.intValue;
                    var rawValue = valueProp.floatValue;
                    var renderer = dst.GetComponent<Renderer>();
                    var sourceTris = renderer != null ? (RendererUtility.GetMesh(renderer)?.GetTriangleCount() ?? 0) : 0;

                    if (rawKind == (int)MeshSimplificationTargetKind.AbsoluteTriangleCount)
                    {
                        dst.target = new MeshSimplificationTarget
                        {
                            Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                            Value = Mathf.Max(1f, rawValue),
                        };
                    }
                    else if ((rawKind == (int)MeshSimplificationTargetKind.RelativeTriangleCount
                              || rawKind == (int)MeshSimplificationTargetKind.RelativeVertexCount)
                             && sourceTris > 0)
                    {
                        dst.target = new MeshSimplificationTarget
                        {
                            Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                            Value = Mathf.Max(1, Mathf.RoundToInt(sourceTris * Mathf.Clamp01(rawValue))),
                        };
                    }
                    else
                    {
                        dst.target = new MeshSimplificationTarget
                        {
                            Kind = (MeshSimplificationTargetKind)rawKind,
                            Value = rawValue,
                        };
                    }
                }
            }

            dstSo.Update();
            RecordPrefabModificationsIfNeeded(dst);
            EditorUtility.SetDirty(dst);
        }

#if ENABLE_MODULAR_AVATAR
        private static void MigrateUpstreamCascading(SerializedObject srcSo, MeshiaCascadingAvatarMeshSimplifier dst)
        {
            var dstSo = new SerializedObject(dst);
            CopySinglePropertyIfPresent(srcSo, dstSo, "TargetTriangleCount");
            CopySinglePropertyIfPresent(srcSo, dstSo, "AutoAdjustEnabled");
            CopySinglePropertyIfPresent(srcSo, dstSo, "AvoidLayerClipping");
            CopySinglePropertyIfPresent(srcSo, dstSo, "PoseAwareJointSimplification");

            var srcEntries = srcSo.FindProperty("Entries");
            var dstEntries = dstSo.FindProperty("Entries");
            var preservedBorderChoices = new List<bool?>();
            var preservedTargetCounts = new List<int?>();
            var preservedEnabled = new List<bool?>();
            var preservedFixed = new List<bool?>();
            var preservedBorderBones = new List<ulong?>();

            if (srcEntries != null && srcEntries.isArray && dstEntries != null && dstEntries.isArray)
            {
                dstEntries.arraySize = srcEntries.arraySize;
                for (var i = 0; i < srcEntries.arraySize; i++)
                {
                    var srcEntry = srcEntries.GetArrayElementAtIndex(i);
                    var dstEntry = dstEntries.GetArrayElementAtIndex(i);

                    CopyRelativeIfPresent(srcEntry, dstEntry, "RendererObjectReference");
                    CopyRelativeIfPresent(srcEntry, dstEntry, "TargetTriangleCount");
                    CopyRelativeIfPresent(srcEntry, dstEntry, "Enabled");
                    CopyRelativeIfPresent(srcEntry, dstEntry, "Fixed");
                    CopyRelativeIfPresent(srcEntry, dstEntry, "PreserveBorderEdgesBones");

                    var borderProp = srcEntry.FindPropertyRelative("Options.PreserveBorderEdges");
                    preservedBorderChoices.Add(borderProp != null && borderProp.propertyType == SerializedPropertyType.Boolean
                        ? borderProp.boolValue
                        : null);

                    var triProp = srcEntry.FindPropertyRelative("TargetTriangleCount");
                    preservedTargetCounts.Add(triProp != null ? triProp.intValue : null);

                    var enProp = srcEntry.FindPropertyRelative("Enabled");
                    preservedEnabled.Add(enProp != null ? enProp.boolValue : null);

                    var fixProp = srcEntry.FindPropertyRelative("Fixed");
                    preservedFixed.Add(fixProp != null ? fixProp.boolValue : null);

                    var bonesProp = srcEntry.FindPropertyRelative("PreserveBorderEdgesBones");
                    preservedBorderBones.Add(bonesProp != null ? ReadUInt64(bonesProp) : null);
                }
            }

            dstSo.ApplyModifiedPropertiesWithoutUndo();

            // Apply Meshia Kai's FA-QEM + role-aware Aggressive defaults to each migrated upstream entry,
            // while preserving the user's tuned counts, locks, enabled flags, and PreserveBorderEdges choice.
            var context = AvatarProtectionPreset.CreateContext(dst);
            for (var i = 0; i < dst.Entries.Count; i++)
            {
                var entry = dst.Entries[i];
                entry.Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                entry.Options = MeshSimplifierOptions.AvatarInitial;
                entry.PreserveJointTransitionsBones = MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultJointBones;
                AvatarProtectionPreset.ApplyToEntry(context, dst, entry, AvatarProtectionLevel.Aggressive);

                if (i < preservedTargetCounts.Count && preservedTargetCounts[i].HasValue)
                {
                    entry.TargetTriangleCount = preservedTargetCounts[i]!.Value;
                }

                if (i < preservedEnabled.Count && preservedEnabled[i].HasValue)
                {
                    entry.Enabled = preservedEnabled[i]!.Value;
                }

                if (i < preservedFixed.Count && preservedFixed[i].HasValue)
                {
                    entry.Fixed = preservedFixed[i]!.Value;
                }

                if (i < preservedBorderChoices.Count && preservedBorderChoices[i].HasValue)
                {
                    entry.Options.PreserveBorderEdges = preservedBorderChoices[i]!.Value;
                }

                if (i < preservedBorderBones.Count && preservedBorderBones[i].HasValue)
                {
                    entry.PreserveBorderEdgesBones = preservedBorderBones[i]!.Value;
                }
            }

            RecordPrefabModificationsIfNeeded(dst);
            EditorUtility.SetDirty(dst);
        }

        private static List<MeshiaCascadingAvatarMeshSimplifier> FindCascadingInScope(Transform? scope)
        {
            var result = new List<MeshiaCascadingAvatarMeshSimplifier>();
            if (scope == null)
            {
                return result;
            }

            foreach (var c in scope.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(true))
            {
                if (c != null && c.transform.parent == scope)
                {
                    result.Add(c);
                }
            }

            return result;
        }
#endif

        // ---------- Lossless Recursive CopyByName (including [HideInInspector] fields) ----------

        internal static void CopyRootPropertiesByName(SerializedObject src, SerializedObject dst)
        {
            var iter = src.GetIterator();
            if (!iter.Next(true))
            {
                return;
            }

            do
            {
                if (SkippedRootProperties.Contains(iter.name))
                {
                    continue;
                }

                var dstProp = dst.FindProperty(iter.name);
                if (dstProp != null)
                {
                    CopyPropertyByName(iter, dstProp);
                }
            }
            while (iter.Next(false));
        }

        private static void CopySinglePropertyIfPresent(SerializedObject src, SerializedObject dst, string name)
        {
            var sp = src.FindProperty(name);
            var dp = dst.FindProperty(name);
            if (sp != null && dp != null)
            {
                CopyPropertyByName(sp, dp);
            }
        }

        private static void CopyRelativeIfPresent(SerializedProperty src, SerializedProperty dst, string name)
        {
            var sp = src.FindPropertyRelative(name);
            var dp = dst.FindPropertyRelative(name);
            if (sp != null && dp != null)
            {
                CopyPropertyByName(sp, dp);
            }
        }

        internal static void CopyPropertyByName(SerializedProperty src, SerializedProperty dst)
        {
            if (src.propertyType != dst.propertyType)
            {
                return;
            }

            switch (src.propertyType)
            {
                case SerializedPropertyType.Integer:
                    CopyIntegerValue(src, dst);
                    return;
                case SerializedPropertyType.Boolean:
                    dst.boolValue = src.boolValue;
                    return;
                case SerializedPropertyType.Float:
                    if (src.type == "double")
                    {
                        dst.doubleValue = src.doubleValue;
                    }
                    else
                    {
                        dst.floatValue = src.floatValue;
                    }

                    return;
                case SerializedPropertyType.String:
                    dst.stringValue = src.stringValue;
                    return;
                case SerializedPropertyType.Color:
                    dst.colorValue = src.colorValue;
                    return;
                case SerializedPropertyType.ObjectReference:
                    dst.objectReferenceValue = src.objectReferenceValue;
                    return;
                case SerializedPropertyType.LayerMask:
                    dst.intValue = src.intValue;
                    return;
                case SerializedPropertyType.Enum:
                    dst.intValue = src.intValue;
                    return;
                case SerializedPropertyType.Vector2:
                    dst.vector2Value = src.vector2Value;
                    return;
                case SerializedPropertyType.Vector3:
                    dst.vector3Value = src.vector3Value;
                    return;
                case SerializedPropertyType.Vector4:
                    dst.vector4Value = src.vector4Value;
                    return;
                case SerializedPropertyType.Rect:
                    dst.rectValue = src.rectValue;
                    return;
                case SerializedPropertyType.ArraySize:
                    dst.intValue = src.intValue;
                    return;
                case SerializedPropertyType.Character:
                    dst.intValue = src.intValue;
                    return;
                case SerializedPropertyType.AnimationCurve:
                    dst.animationCurveValue = src.animationCurveValue;
                    return;
                case SerializedPropertyType.Bounds:
                    dst.boundsValue = src.boundsValue;
                    return;
                case SerializedPropertyType.Quaternion:
                    dst.quaternionValue = src.quaternionValue;
                    return;
                case SerializedPropertyType.Vector2Int:
                    dst.vector2IntValue = src.vector2IntValue;
                    return;
                case SerializedPropertyType.Vector3Int:
                    dst.vector3IntValue = src.vector3IntValue;
                    return;
                case SerializedPropertyType.RectInt:
                    dst.rectIntValue = src.rectIntValue;
                    return;
                case SerializedPropertyType.BoundsInt:
                    dst.boundsIntValue = src.boundsIntValue;
                    return;
                case SerializedPropertyType.Hash128:
                    dst.hash128Value = src.hash128Value;
                    return;
                case SerializedPropertyType.Generic:
                    if (src.isArray)
                    {
                        if (!dst.isArray)
                        {
                            return;
                        }

                        dst.arraySize = src.arraySize;
                        for (var i = 0; i < src.arraySize; i++)
                        {
                            CopyPropertyByName(src.GetArrayElementAtIndex(i), dst.GetArrayElementAtIndex(i));
                        }

                        return;
                    }

                    var child = src.Copy();
                    var end = src.GetEndProperty();
                    if (!child.Next(true))
                    {
                        return;
                    }

                    while (!SerializedProperty.EqualContents(child, end))
                    {
                        var dstChild = dst.FindPropertyRelative(child.name);
                        if (dstChild != null)
                        {
                            CopyPropertyByName(child, dstChild);
                        }

                        if (!child.Next(false))
                        {
                            break;
                        }
                    }

                    return;
            }
        }

        private static void CopyIntegerValue(SerializedProperty src, SerializedProperty dst)
        {
            switch (src.numericType)
            {
                case SerializedPropertyNumericType.UInt64:
                    dst.ulongValue = src.ulongValue;
                    break;
                case SerializedPropertyNumericType.Int64:
                    dst.longValue = src.longValue;
                    break;
                case SerializedPropertyNumericType.UInt32:
                    dst.uintValue = src.uintValue;
                    break;
                default:
                    dst.intValue = src.intValue;
                    break;
            }
        }

        private static ulong ReadUInt64(SerializedProperty prop)
        {
            return prop.numericType == SerializedPropertyNumericType.UInt64
                ? prop.ulongValue
                : unchecked((ulong)prop.longValue);
        }

        internal static void AddLegacyConflictBannerIfNeeded(VisualElement root, Component targetComp)
        {
            var avatarRoot = FindAvatarRoot(targetComp);
            if (avatarRoot == null || EditorUtility.IsPersistent(avatarRoot))
            {
                return;
            }

            var legacyConflicts = FindEnabledLegacyComponents(avatarRoot);
            if (legacyConflicts.Count == 0)
            {
                return;
            }

            var conflictBox = new VisualElement { name = "LegacyConflictBanner" };
            var helpBox = new HelpBox(
                Format(
                    "Found {0} enabled legacy Meshia component(s) on this avatar. Both plugins may run on the same renderers until the legacy component is migrated or removed.",
                    legacyConflicts.Count),
                HelpBoxMessageType.Warning);
            conflictBox.Add(helpBox);
            var migrateBtn = new Button(() => RunConflictBannerMigration(avatarRoot, conflictBox, helpBox))
            {
                name = "MigrateLegacyComponentsButton",
                text = Tr("Migrate legacy components on avatar"),
            };
            conflictBox.Add(migrateBtn);
            root.Add(conflictBox);
        }

        internal static void RunConflictBannerMigration(GameObject avatarRoot, VisualElement conflictBox, HelpBox helpBox)
        {
            var summary = MigrateHierarchy(avatarRoot);
            ShowMigrationDialog(summary);

            var remaining = FindEnabledLegacyComponents(avatarRoot);
            if (remaining.Count == 0)
            {
                conflictBox.style.display = DisplayStyle.None;
            }
            else
            {
                helpBox.text = Format(
                    "Found {0} enabled legacy Meshia component(s) on this avatar. Both plugins may run on the same renderers until the legacy component is migrated or removed.",
                    remaining.Count);
                conflictBox.style.display = DisplayStyle.Flex;
            }
        }

        internal static void ShowMigrationDialog(MigrationSummary summary)
        {
            if (ShowMigrationDialogOverrideForTests != null)
            {
                ShowMigrationDialogOverrideForTests(summary);
                return;
            }
            if (summary.MigratedCount == 0)
            {
                if (summary.ConflictCount > 0)
                {
                    EditorUtility.DisplayDialog(
                        Tr("Meshia Kai Migration"),
                        Format("No components were overwritten because {0} object(s) already have a Meshia Kai component:\n\n{1}",
                            summary.ConflictCount,
                            summary.Report.ToString().TrimEnd()),
                        "OK");
                    return;
                }

                if (summary.SkippedCount > 0)
                {
                    EditorUtility.DisplayDialog(
                        Tr("Meshia Kai Migration"),
                        Format("{0} legacy component(s) are already migrated and disabled; no changes were made.", summary.SkippedCount),
                        "OK");
                    return;
                }

                EditorUtility.DisplayDialog(
                    Tr("Meshia Kai Migration"),
                    Tr("No old Meshia components found.\n\nThe old package must remain installed while migrating so Unity can read the old component settings."),
                    "OK");
                return;
            }

            var extra = new StringBuilder();
            if (summary.ConflictCount > 0)
            {
                extra.AppendLine();
                extra.Append(Format("Detected {0} conflict(s) with existing Meshia Kai component(s); existing settings were preserved.", summary.ConflictCount));
            }

            if (summary.SkippedCount > 0)
            {
                extra.AppendLine();
                extra.Append(Format("Skipped {0} already-migrated disabled legacy component(s).", summary.SkippedCount));
            }

            if (summary.PrefabDisabledCount > 0)
            {
                extra.AppendLine();
                extra.Append(Format("{0} prefab-owned legacy component(s) were disabled instead of destroyed. Open Prefab Mode to remove them permanently.", summary.PrefabDisabledCount));
            }

            EditorUtility.DisplayDialog(
                Tr("Meshia Kai Migration"),
                Format("Migrated {0} component(s) to Meshia Kai:\n\n{1}{2}\n\nVerify your preview and build, and save your scene. You can keep the old package installed for any other unmigrated scenes or prefabs.",
                    summary.MigratedCount,
                    summary.Report.ToString().TrimEnd(),
                    extra.ToString()),
                "OK");
        }

        internal static string GetHierarchyPath(GameObject go)
        {
            var t = go.transform;
            var path = go.name;
            while (t.parent != null)
            {
                t = t.parent;
                path = t.name + "/" + path;
            }

            return path;
        }
    }
}
