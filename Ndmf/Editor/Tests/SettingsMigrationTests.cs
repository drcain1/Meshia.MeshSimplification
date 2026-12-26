#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using nadena.dev.modular_avatar.core;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public sealed class SettingsMigrationTests
    {
        // Simulated legacy Meshia Kai 1.3.8 cascading component (includes [HideInInspector] fields & ProtectedAreas).
        private sealed class SimulatedLegacyKai138Cascading : MonoBehaviour
        {
            public List<MeshiaCascadingAvatarMeshSimplifierRendererEntry> Entries = new();
            public int TargetTriangleCount = 54321;
            public bool AutoAdjustEnabled = false;
            [HideInInspector] public int BuildTriangleReserve = -420;
        }

        // Simulated legacy Meshia Kai 1.3.8 per-renderer component.
        private sealed class SimulatedLegacyKai138PerRenderer : MonoBehaviour
        {
            public MeshSimplificationTarget target = new()
            {
                Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                Value = 1234f,
            };
            public List<DecimationMask> ProtectedAreas = new();
            public MeshSimplifierOptions options = MeshSimplifierOptions.Default;
        }

        // Simulated Ram.Type-0 upstream cascading component (no ProtectedAreas, no Algorithm, no FaQem, no BuildTriangleReserve).
        [Serializable]
        private struct UpstreamLegacyOptions
        {
            public bool PreserveBorderEdges;
            public bool PreserveSurfaceCurvature;
            public bool EnableSmartLink;
        }

        [Serializable]
        private sealed class UpstreamLegacyEntry
        {
            public AvatarObjectReference RendererObjectReference = new();
            public int TargetTriangleCount;
            public UpstreamLegacyOptions Options;
            public ulong PreserveBorderEdgesBones;
            public bool Enabled = true;
            public bool Fixed;
        }

        private sealed class SimulatedUpstreamCascading : MonoBehaviour
        {
            public List<UpstreamLegacyEntry> Entries = new();
            public int TargetTriangleCount = 48000;
            public bool AutoAdjustEnabled = false;
        }

        private sealed class SimulatedUpstreamPerRenderer : MonoBehaviour
        {
            public MeshSimplificationTarget target = new()
            {
                Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount,
                Value = 2500f,
            };
            public UpstreamLegacyOptions options = new() { PreserveBorderEdges = false, EnableSmartLink = true };
        }

        [Test]
        public void ShouldLosslesslyMigrateMeshiaKai138CascadingIncludingHiddenFieldsProtectedAreasAndUndo()
        {
            var avatar = new GameObject("MigrationAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("Jacket");
            meshGo.transform.SetParent(avatar.transform, false);
            var mf = meshGo.AddComponent<MeshFilter>();
            var mr = meshGo.AddComponent<MeshRenderer>();
            var mesh = CreateQuadMesh("JacketMesh");
            mf.sharedMesh = mesh;

            var maskTex = new Texture2D(4, 4);
            var holder = new GameObject("Meshia Cascading Avatar Mesh Simplifier");
            holder.transform.SetParent(avatar.transform, false);
            var strayHolder = new GameObject("ExtraHolder");
            strayHolder.transform.SetParent(avatar.transform, false);
            var strayComp = strayHolder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            strayComp.TargetTriangleCount = 54321;

            try
            {
                var legacy = holder.AddComponent<SimulatedLegacyKai138Cascading>();
                legacy.TargetTriangleCount = 61234;
                legacy.AutoAdjustEnabled = false;
                legacy.BuildTriangleReserve = -375;

                var entry = new MeshiaCascadingAvatarMeshSimplifierRendererEntry(mr)
                {
                    TargetTriangleCount = 4321,
                    CutBudgetVersion = 2,
                    Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem,
                    DisableProtections = true,
                    Enabled = true,
                    Fixed = true,
                    // Include high bits (> 32) to verify 64-bit ulong bone mask copy never truncates!
                    PreserveBorderEdgesBones = (1ul << (int)HumanBodyBones.LeftHand) | (1ul << (int)HumanBodyBones.RightLittleDistal),
                    PreserveJointTransitionsBones = (1ul << (int)HumanBodyBones.LeftLowerLeg) | (1ul << (int)HumanBodyBones.RightRingDistal),
                };
                var opts = MeshSimplifierOptions.ConservativeAvatar;
                opts.FaQem.MaxSurfaceDeviation = 0.0025f;
                opts.FaQem.ExperimentalUvWeight = 8500f;
                opts.FaQem.ExperimentalUvEnabled = false;
                opts.SkinningProtection.MaxWeightDistance = 0.17f;
                opts.SkinningProtection.PreserveJointTransitions = true;
                entry.Options = opts;

                // All 4 ProtectedAreas modes + hidden SourceMesh
                entry.ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.PaintedTexture,
                    MaterialSlot = 1,
                    Texture = maskTex,
                    SourceMesh = mesh,
                });
                entry.ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BlendShape,
                    BlendShapeMode = BlendShapeProtectionMode.Selected,
                    BlendShapeNames = new List<string> { "Smile", "Blink" },
                    BlendShapeDeltaThreshold = 0.0002f,
                    BlendShapeExpandRadius = 0.01f,
                });
                entry.ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = false,
                    Kind = DecimationMaskKind.MaterialSlots,
                    MaterialSlotIndices = new List<int> { 0, 2 },
                });
                entry.ProtectedAreas.Add(new DecimationMask
                {
                    Enabled = true,
                    Kind = DecimationMaskKind.BoneWeights,
                    BoneWeightMode = BoneWeightProtectionMode.NameFilter,
                    BoneNameFilter = "Ribbon_*",
                    IncludeChildBones = true,
                    BoneWeightThreshold = 0.12f,
                    BoneWeightExpandRadius = 0.02f,
                });
                legacy.Entries.Add(entry);

                Assert.That(SettingsMigrationTool.IsMeshiaKai1xSerialized(new SerializedObject(legacy), isCascading: true), Is.True);

                Undo.IncrementCurrentGroup();
                var undoGroup = Undo.GetCurrentGroup();
                var summary = new SettingsMigrationTool.MigrationSummary();
                var ok = SettingsMigrationTool.MigrateComponentCore(legacy, SettingsMigrationTool.LegacyComponentKind.Cascading, summary);
                Undo.CollapseUndoOperations(undoGroup);

                Assert.That(ok, Is.True);
                Assert.That(summary.MigratedCount, Is.EqualTo(1));
                Assert.That(summary.ConflictCount, Is.EqualTo(1));
                Assert.That(holder.name, Is.EqualTo("Meshia Kai Avatar Mesh Simplifier"));
                Assert.That(strayHolder != null, Is.True, "Independently existing sibling Meshia Kai component must be preserved and reported as a conflict rather than deleted.");
                var preservedSibling = strayHolder!.GetComponent<MeshiaCascadingAvatarMeshSimplifier>();
                Assert.That(preservedSibling, Is.Not.Null, "Preserved sibling holder must retain its Meshia Kai component.");
                Assert.That(preservedSibling.TargetTriangleCount, Is.EqualTo(54321), "Preserved sibling settings must remain unmodified.");

                var migrated = holder.GetComponent<MeshiaCascadingAvatarMeshSimplifier>();
                Assert.That(migrated, Is.Not.Null);
                Assert.That(migrated.TargetTriangleCount, Is.EqualTo(61234));
                Assert.That(migrated.AutoAdjustEnabled, Is.False);
                Assert.That(migrated.BuildTriangleReserve, Is.EqualTo(-375), "Hidden BuildTriangleReserve must copy losslessly.");
                Assert.That(migrated.Entries.Count, Is.EqualTo(1));

                var dst = migrated.Entries[0];
                Assert.That(dst.RendererObjectReference.Get(migrated), Is.EqualTo(meshGo));
                Assert.That(dst.TargetTriangleCount, Is.EqualTo(4321));
                Assert.That(dst.CutBudgetVersion, Is.EqualTo(2), "Hidden CutBudgetVersion must copy losslessly.");
                Assert.That(dst.Algorithm, Is.EqualTo(MeshiaCascadingSimplificationAlgorithm.FaQem));
                Assert.That(dst.DisableProtections, Is.True);
                Assert.That(dst.Enabled, Is.True);
                Assert.That(dst.Fixed, Is.True);
                Assert.That(dst.PreserveBorderEdgesBones, Is.EqualTo((1ul << (int)HumanBodyBones.LeftHand) | (1ul << (int)HumanBodyBones.RightLittleDistal)));
                Assert.That(dst.PreserveJointTransitionsBones, Is.EqualTo((1ul << (int)HumanBodyBones.LeftLowerLeg) | (1ul << (int)HumanBodyBones.RightRingDistal)));

                // Verify hidden FaQem.version & SkinningProtection.version preserved (Effective matches saved opt-out!).
                Assert.That(dst.Options.FaQem.Effective.ExperimentalUvEnabled, Is.False);
                Assert.That(dst.Options.FaQem.Effective.ExperimentalUvWeight, Is.EqualTo(8500f));
                Assert.That(dst.Options.FaQem.Effective.MaxSurfaceDeviation, Is.EqualTo(0.0025f));
                Assert.That(dst.Options.SkinningProtection.MaxWeightDistance, Is.EqualTo(0.17f));
                Assert.That(dst.Options.SkinningProtection.PreserveJointTransitions, Is.True);

                // Verify all 4 ProtectedAreas modes + hidden SourceMesh
                Assert.That(dst.ProtectedAreas.Count, Is.EqualTo(4));
                Assert.That(dst.ProtectedAreas[0].Kind, Is.EqualTo(DecimationMaskKind.PaintedTexture));
                Assert.That(dst.ProtectedAreas[0].Texture, Is.EqualTo(maskTex));
                Assert.That(dst.ProtectedAreas[0].SourceMesh, Is.EqualTo(mesh), "Hidden DecimationMask.SourceMesh must copy losslessly.");
                Assert.That(dst.ProtectedAreas[1].BlendShapeNames, Is.EqualTo(new[] { "Smile", "Blink" }));
                Assert.That(dst.ProtectedAreas[2].Enabled, Is.False);
                Assert.That(dst.ProtectedAreas[2].MaterialSlotIndices, Is.EqualTo(new[] { 0, 2 }));
                Assert.That(dst.ProtectedAreas[3].BoneNameFilter, Is.EqualTo("Ribbon_*"));
                Assert.That(dst.ProtectedAreas[3].IncludeChildBones, Is.True);
                Assert.That(dst.ProtectedAreas[3].BoneWeightThreshold, Is.EqualTo(0.12f));

                // Undo / Redo round-trip
                Undo.PerformUndo();
                Assert.That(holder.GetComponent<MeshiaCascadingAvatarMeshSimplifier>(), Is.Null);
                Assert.That(holder.GetComponent<SimulatedLegacyKai138Cascading>(), Is.Not.Null);
                Assert.That(holder.name, Is.EqualTo("Meshia Cascading Avatar Mesh Simplifier"));

                Undo.PerformRedo();
                var remigrated = holder.GetComponent<MeshiaCascadingAvatarMeshSimplifier>();
                Assert.That(remigrated, Is.Not.Null);
                Assert.That(remigrated.BuildTriangleReserve, Is.EqualTo(-375));
                Assert.That(remigrated.Entries[0].ProtectedAreas[0].SourceMesh, Is.EqualTo(mesh));
            }
            finally
            {
                if (avatar != null) Object.DestroyImmediate(avatar);
                if (mesh != null) Object.DestroyImmediate(mesh);
                if (maskTex != null) Object.DestroyImmediate(maskTex);
            }
        }

        [Test]
        public void ShouldMigrateUpstreamRamType0CascadingWithMeshiaKaiFaQemDefaultsAndUserCounts()
        {
            var avatar = new GameObject("UpstreamAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("Coat");
            meshGo.transform.SetParent(avatar.transform, false);
            var mf = meshGo.AddComponent<MeshFilter>();
            var mr = meshGo.AddComponent<MeshRenderer>();
            var mesh = CreateQuadMesh("CoatMesh");
            mf.sharedMesh = mesh;

            var holder = new GameObject("Meshia Cascading Avatar Mesh Simplifier");
            holder.transform.SetParent(avatar.transform, false);

            try
            {
                var upstream = holder.AddComponent<SimulatedUpstreamCascading>();
                upstream.TargetTriangleCount = 45000;
                upstream.AutoAdjustEnabled = false;
                var entry = new UpstreamLegacyEntry
                {
                    TargetTriangleCount = 3210,
                    Enabled = true,
                    Fixed = true,
                    PreserveBorderEdgesBones = 1ul << (int)HumanBodyBones.RightHand,
                    Options = new UpstreamLegacyOptions { PreserveBorderEdges = false, PreserveSurfaceCurvature = true },
                };
                entry.RendererObjectReference.Set(meshGo);
                upstream.Entries.Add(entry);

                Assert.That(SettingsMigrationTool.IsMeshiaKai1xSerialized(new SerializedObject(upstream), isCascading: true), Is.False);

                var summary = new SettingsMigrationTool.MigrationSummary();
                var ok = SettingsMigrationTool.MigrateComponentCore(upstream, SettingsMigrationTool.LegacyComponentKind.Cascading, summary);
                Assert.That(ok, Is.True);

                var migrated = holder.GetComponent<MeshiaCascadingAvatarMeshSimplifier>();
                Assert.That(migrated, Is.Not.Null);
                Assert.That(migrated.TargetTriangleCount, Is.EqualTo(45000));
                Assert.That(migrated.AutoAdjustEnabled, Is.False);
                Assert.That(migrated.Entries.Count, Is.EqualTo(1));

                var dst = migrated.Entries[0];
                Assert.That(dst.RendererObjectReference.Get(migrated), Is.EqualTo(meshGo));
                Assert.That(dst.Algorithm, Is.EqualTo(MeshiaCascadingSimplificationAlgorithm.FaQem));
                Assert.That(dst.TargetTriangleCount, Is.EqualTo(3210));
                Assert.That(dst.Enabled, Is.True);
                Assert.That(dst.Fixed, Is.True);
                Assert.That(dst.Options.PreserveBorderEdges, Is.False, "User PreserveBorderEdges choice must carry over from upstream.");
                Assert.That(dst.PreserveBorderEdgesBones, Is.EqualTo(1ul << (int)HumanBodyBones.RightHand));
                Assert.That(dst.Options.FaQem.Effective.ExperimentalUvEnabled, Is.True, "Migrated upstream entry should initialize Meshia Kai FA-QEM defaults.");
            }
            finally
            {
                if (avatar != null) Object.DestroyImmediate(avatar);
                if (mesh != null) Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ShouldMigratePerRendererComponentsFromBothMeshiaKai138AndUpstream()
        {
            var go1 = new GameObject("Kai138Renderer");
            var go2 = new GameObject("UpstreamRenderer");
            var mesh = CreateQuadMesh("TestMesh");
            try
            {
                go1.AddComponent<MeshFilter>().sharedMesh = mesh;
                go1.AddComponent<MeshRenderer>();
                var legacyKai = go1.AddComponent<SimulatedLegacyKai138PerRenderer>();
                legacyKai.target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 777f };
                legacyKai.options = MeshSimplifierOptions.ExtremeAvatar;
                legacyKai.options.FaQem.MaxSurfaceDeviation = 0.0033f;
                legacyKai.ProtectedAreas.Add(new DecimationMask { Kind = DecimationMaskKind.MaterialSlots, MaterialSlotIndices = new List<int> { 1 } });

                var s1 = new SettingsMigrationTool.MigrationSummary();
                Assert.That(SettingsMigrationTool.MigrateComponentCore(legacyKai, SettingsMigrationTool.LegacyComponentKind.PerRenderer, s1), Is.True);
                var dst1 = go1.GetComponent<MeshiaMeshSimplifier>();
                Assert.That(dst1, Is.Not.Null);
                Assert.That(dst1.target.Kind, Is.EqualTo(MeshSimplificationTargetKind.FaQemTriangleCount));
                Assert.That(dst1.target.Value, Is.EqualTo(777f));
                Assert.That(dst1.options.FaQem.Effective.MaxSurfaceDeviation, Is.EqualTo(0.0033f));
                Assert.That(dst1.ProtectedAreas.Count, Is.EqualTo(1));
                Assert.That(dst1.ProtectedAreas[0].MaterialSlotIndices, Is.EqualTo(new[] { 1 }));

                go2.AddComponent<MeshFilter>().sharedMesh = mesh;
                go2.AddComponent<MeshRenderer>();
                var legacyUp = go2.AddComponent<SimulatedUpstreamPerRenderer>();
                legacyUp.target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.AbsoluteTriangleCount, Value = 1500f };
                legacyUp.options = new UpstreamLegacyOptions { PreserveBorderEdges = false };

                var s2 = new SettingsMigrationTool.MigrationSummary();
                Assert.That(SettingsMigrationTool.MigrateComponentCore(legacyUp, SettingsMigrationTool.LegacyComponentKind.PerRenderer, s2), Is.True);
                var dst2 = go2.GetComponent<MeshiaMeshSimplifier>();
                Assert.That(dst2, Is.Not.Null);
                Assert.That(dst2.target.Kind, Is.EqualTo(MeshSimplificationTargetKind.FaQemTriangleCount));
                Assert.That(dst2.target.Value, Is.EqualTo(1500f));
                Assert.That(dst2.options.PreserveBorderEdges, Is.False);
                Assert.That(dst2.options.FaQem.Effective.ExperimentalUvEnabled, Is.True);
            }
            finally
            {
                if (go1 != null) Object.DestroyImmediate(go1);
                if (go2 != null) Object.DestroyImmediate(go2);
                if (mesh != null) Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ShouldMigrateLiveSideBySideLegacyAssemblyComponentsWhenInstalled()
        {
            var legacyCascadingType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType(SettingsMigrationTool.LegacyCascadingFullName))
                .FirstOrDefault(t => t != null);

            if (legacyCascadingType == null)
            {
                Assert.Pass("Legacy Meshia.MeshSimplification.Ndmf assembly is not installed side-by-side in this project.");
                return;
            }

            var avatar = new GameObject("SideBySideAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("Outfit");
            meshGo.transform.SetParent(avatar.transform, false);
            var mesh = CreateQuadMesh("OutfitMesh");
            meshGo.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = meshGo.AddComponent<MeshRenderer>();
            var holder = new GameObject("Meshia Cascading Avatar Mesh Simplifier");
            holder.transform.SetParent(avatar.transform, false);

            try
            {
                var oldComp = (MonoBehaviour)holder.AddComponent(legacyCascadingType);
                Assert.That(SettingsMigrationTool.IsLegacyComponent(oldComp), Is.True);
                Assert.That(SettingsMigrationTool.FindEnabledLegacyComponents(avatar).Count, Is.EqualTo(1));

                var so = new SerializedObject(oldComp);
                so.FindProperty("TargetTriangleCount").intValue = 58000;
                so.FindProperty("AutoAdjustEnabled").boolValue = false;
                var reserveProp = so.FindProperty("BuildTriangleReserve");
                if (reserveProp != null)
                {
                    reserveProp.intValue = -125;
                }

                so.ApplyModifiedPropertiesWithoutUndo();

                // Disabled legacy component must not trigger coexistence conflict warning
                oldComp.enabled = false;
                Assert.That(SettingsMigrationTool.FindEnabledLegacyComponents(avatar).Count, Is.EqualTo(0));
                oldComp.enabled = true;
                Assert.That(SettingsMigrationTool.FindEnabledLegacyComponents(avatar).Count, Is.EqualTo(1));

                var summary = SettingsMigrationTool.MigrateHierarchy(avatar);
                Assert.That(summary.MigratedCount, Is.EqualTo(1));
                Assert.That(SettingsMigrationTool.FindEnabledLegacyComponents(avatar).Count, Is.EqualTo(0));
                Assert.That(holder.name, Is.EqualTo("Meshia Kai Avatar Mesh Simplifier"));

                var migrated = holder.GetComponent<MeshiaCascadingAvatarMeshSimplifier>();
                Assert.That(migrated, Is.Not.Null);
                Assert.That(migrated.TargetTriangleCount, Is.EqualTo(58000));
                Assert.That(migrated.AutoAdjustEnabled, Is.False);
                if (reserveProp != null)
                {
                    Assert.That(migrated.BuildTriangleReserve, Is.EqualTo(-125));
                }
            }
            finally
            {
                if (avatar != null) Object.DestroyImmediate(avatar);
                if (mesh != null) Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ShouldSkipAlreadyMigratedDisabledLegacyAndPreserveExistingDestinationOnConflict()
        {
            var avatar = new GameObject("RepeatMigrationAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var holder = new GameObject("Settings");
            holder.transform.SetParent(avatar.transform, false);
            try
            {
                var legacy = holder.AddComponent<SimulatedLegacyKai138Cascading>();
                legacy.TargetTriangleCount = 50000;
                legacy.enabled = false;

                var existingKai = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                existingKai.TargetTriangleCount = 65432;
                existingKai.enabled = true;

                // Disabled legacy alongside existing Meshia Kai must be skipped without overwriting or disabling existingKai.
                var repeatSummary = new SettingsMigrationTool.MigrationSummary();
                var repeatMigrated = SettingsMigrationTool.MigrateComponentCore(
                    legacy, SettingsMigrationTool.LegacyComponentKind.Cascading, repeatSummary);
                Assert.That(repeatMigrated, Is.False);
                Assert.That(repeatSummary.MigratedCount, Is.EqualTo(0));
                Assert.That(repeatSummary.SkippedCount, Is.EqualTo(1));
                Assert.That(existingKai.enabled, Is.True);
                Assert.That(existingKai.TargetTriangleCount, Is.EqualTo(65432));

                // Enabled legacy alongside existing Meshia Kai must record a conflict instead of overwriting existingKai.
                legacy.enabled = true;
                var conflictSummary = new SettingsMigrationTool.MigrationSummary();
                var conflictMigrated = SettingsMigrationTool.MigrateComponentCore(
                    legacy, SettingsMigrationTool.LegacyComponentKind.Cascading, conflictSummary);
                Assert.That(conflictMigrated, Is.False);
                Assert.That(conflictSummary.MigratedCount, Is.EqualTo(0));
                Assert.That(conflictSummary.ConflictCount, Is.EqualTo(1));
                Assert.That(existingKai.TargetTriangleCount, Is.EqualTo(65432));
            }
            finally
            {
                Object.DestroyImmediate(avatar);
            }
        }

        [Test]
        public void ShouldNotModifyPersistentPrefabAssetOutsidePrefabMode()
        {
            var tempGo = new GameObject("PersistentPrefabMigrationTest");
            var prefabPath = $"Assets/__TempMeshiaMigrationTest_{Guid.NewGuid():N}.prefab";
            try
            {
                tempGo.AddComponent<nadena.dev.ndmf.runtime.components.NDMFAvatarRoot>();
                var child = new GameObject("RendererWithKai");
                child.transform.SetParent(tempGo.transform, false);
                child.AddComponent<MeshiaMeshSimplifier>();

                PrefabUtility.SaveAsPrefabAsset(tempGo, prefabPath);
                Object.DestroyImmediate(tempGo);
                tempGo = null!;

                var prefabAsset = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                Assert.That(prefabAsset, Is.Not.Null);
                Assert.That(EditorUtility.IsPersistent(prefabAsset), Is.True);

                var legacyComp = prefabAsset.GetComponent<nadena.dev.ndmf.runtime.components.NDMFAvatarRoot>();
                Assert.That(legacyComp, Is.Not.Null);
                Assert.That(EditorUtility.IsPersistent(legacyComp), Is.True);
                Assert.That(legacyComp.enabled, Is.True);

                SettingsMigrationTool.LegacyClassifierOverrideForTests =
                    c => c is nadena.dev.ndmf.runtime.components.NDMFAvatarRoot
                        ? SettingsMigrationTool.LegacyComponentKind.PerRenderer
                        : SettingsMigrationTool.LegacyComponentKind.None;

                // Header banner and inspector conflict banner must stay hidden for persistent prefab assets.
                Assert.That(SettingsMigrationTool.HasLegacyComponent(prefabAsset), Is.False);
                var uiRoot = new VisualElement();
                SettingsMigrationTool.AddLegacyConflictBannerIfNeeded(uiRoot, prefabAsset.GetComponentInChildren<MeshiaMeshSimplifier>());
                Assert.That(uiRoot.Q("LegacyConflictBanner"), Is.Null);

                // Migration entry points must all refuse persistent prefab assets without mutating them.
                var hierarchySummary = SettingsMigrationTool.MigrateHierarchy(prefabAsset);
                Assert.That(hierarchySummary.MigratedCount, Is.EqualTo(0));
                Assert.That(hierarchySummary.ConflictCount, Is.EqualTo(0));
                Assert.That(hierarchySummary.PrefabDisabledCount, Is.EqualTo(0));

                var objectsSummary = SettingsMigrationTool.MigrateGameObjects(new[] { prefabAsset });
                Assert.That(objectsSummary.MigratedCount, Is.EqualTo(0));

                var directSummary = new SettingsMigrationTool.MigrationSummary();
                Assert.That(SettingsMigrationTool.MigrateComponentCore(legacyComp, SettingsMigrationTool.LegacyComponentKind.PerRenderer, directSummary), Is.False);
                Assert.That(directSummary.MigratedCount, Is.EqualTo(0));

                var (removed, prefabDisabled) = SettingsMigrationTool.RemoveLegacyComponentsInHierarchy(prefabAsset);
                Assert.That(removed, Is.EqualTo(0));
                Assert.That(prefabDisabled, Is.EqualTo(0));

                Assert.That(prefabAsset.GetComponent<MeshiaMeshSimplifier>(), Is.Null);
                Assert.That(legacyComp != null && legacyComp.enabled, Is.True,
                    "Persistent prefab asset component must neither be destroyed nor disabled outside Prefab Mode.");
            }
            finally
            {
                SettingsMigrationTool.LegacyClassifierOverrideForTests = null;
                if (tempGo != null) Object.DestroyImmediate(tempGo);
                if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(prefabPath)))
                {
                    AssetDatabase.DeleteAsset(prefabPath);
                }
            }
        }

        [Test]
        public void ShouldKeepConflictBannerAfterPartiallySuccessfulMigration()
        {
            var avatar = new GameObject("PartialMigrationAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var rendererA = new GameObject("RendererA");
            var rendererB = new GameObject("RendererB");
            rendererA.transform.SetParent(avatar.transform, false);
            rendererB.transform.SetParent(avatar.transform, false);
            var mesh = CreateQuadMesh("PartialMesh");
            try
            {
                rendererA.AddComponent<MeshFilter>().sharedMesh = mesh;
                rendererA.AddComponent<MeshRenderer>();
                var legacyA = rendererA.AddComponent<SimulatedLegacyKai138PerRenderer>();
                legacyA.target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 111f };

                rendererB.AddComponent<MeshFilter>().sharedMesh = mesh;
                rendererB.AddComponent<MeshRenderer>();
                var legacyB = rendererB.AddComponent<SimulatedLegacyKai138PerRenderer>();
                legacyB.target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 222f };
                var existingKaiB = rendererB.AddComponent<MeshiaMeshSimplifier>();
                existingKaiB.target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 999f };

                SettingsMigrationTool.MigrationSummary? shownSummary = null;
                SettingsMigrationTool.LegacyClassifierOverrideForTests =
                    c => c is SimulatedLegacyKai138PerRenderer
                        ? SettingsMigrationTool.LegacyComponentKind.PerRenderer
                        : SettingsMigrationTool.LegacyComponentKind.None;
                SettingsMigrationTool.ShowMigrationDialogOverrideForTests = s => shownSummary = s;

                var root = new VisualElement();
                SettingsMigrationTool.AddLegacyConflictBannerIfNeeded(root, existingKaiB);

                var conflictBox = root.Q<VisualElement>("LegacyConflictBanner");
                var helpBox = conflictBox?.Q<HelpBox>();
                var migrateBtn = conflictBox?.Q<Button>("MigrateLegacyComponentsButton");
                Assert.That(conflictBox, Is.Not.Null);
                Assert.That(helpBox, Is.Not.Null);
                Assert.That(migrateBtn, Is.Not.Null);
                Assert.That(helpBox!.text, Does.Contain("2"));

                // Run the banner migration: A migrates, B has an existing Kai destination and stays an unresolved conflict.
                SettingsMigrationTool.RunConflictBannerMigration(avatar, conflictBox!, helpBox);

                Assert.That(shownSummary, Is.Not.Null, "Inspector migration must show the migration summary dialog.");
                Assert.That(shownSummary!.MigratedCount, Is.EqualTo(1));
                Assert.That(shownSummary.ConflictCount, Is.EqualTo(1));
                Assert.That(rendererA.GetComponent<MeshiaMeshSimplifier>(), Is.Not.Null);
                Assert.That(rendererA.GetComponent<SimulatedLegacyKai138PerRenderer>(), Is.Null);
                Assert.That(existingKaiB.target.Value, Is.EqualTo(999f), "Existing destination on B must not be overwritten.");
                Assert.That(legacyB != null && legacyB.enabled, Is.True);

                Assert.That(conflictBox!.style.display.value, Is.Not.EqualTo(DisplayStyle.None),
                    "Conflict banner must remain visible while enabled legacy components remain.");
                Assert.That(helpBox.text, Does.Contain("1"), "Conflict banner count must update to reflect remaining enabled legacy components.");

                // Once the remaining conflict is resolved (legacy component disabled), re-running hides the banner.
                legacyB!.enabled = false;
                SettingsMigrationTool.RunConflictBannerMigration(avatar, conflictBox, helpBox);
                Assert.That(conflictBox.style.display.value, Is.EqualTo(DisplayStyle.None));
            }
            finally
            {
                SettingsMigrationTool.LegacyClassifierOverrideForTests = null;
                SettingsMigrationTool.ShowMigrationDialogOverrideForTests = null;
                if (avatar != null) Object.DestroyImmediate(avatar);
                if (mesh != null) Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ShouldCollapsePrefabOwnedLegacyComponentAndExpandMigratedDestination()
        {
            var tempRoot = new GameObject("PrefabMigrationAvatar");
            var prefabPath = $"Assets/__TempMeshiaPrefabInstanceMigration_{Guid.NewGuid():N}.prefab";
            GameObject? instance = null;
            try
            {
                var holder = new GameObject("Meshia Cascading Avatar Mesh Simplifier");
                holder.transform.SetParent(tempRoot.transform, false);
                holder.AddComponent<nadena.dev.ndmf.runtime.components.NDMFAvatarRoot>();

                PrefabUtility.SaveAsPrefabAsset(tempRoot, prefabPath);
                Object.DestroyImmediate(tempRoot);
                tempRoot = null!;

                var prefabAsset = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                Assert.That(prefabAsset, Is.Not.Null);
                instance = (GameObject)PrefabUtility.InstantiatePrefab(prefabAsset);
                var instanceLegacy = instance.GetComponentInChildren<nadena.dev.ndmf.runtime.components.NDMFAvatarRoot>(true);
                Assert.That(instanceLegacy, Is.Not.Null);

                InternalEditorUtility.SetIsInspectorExpanded(instanceLegacy, true);
                SettingsMigrationTool.LegacyClassifierOverrideForTests =
                    c => c is nadena.dev.ndmf.runtime.components.NDMFAvatarRoot
                        ? SettingsMigrationTool.LegacyComponentKind.Cascading
                        : SettingsMigrationTool.LegacyComponentKind.None;

                var summary = SettingsMigrationTool.MigrateHierarchy(instance);

                Assert.That(summary.MigratedCount, Is.EqualTo(1));
                Assert.That(summary.PrefabDisabledCount, Is.EqualTo(1));
                Assert.That(instanceLegacy != null && !instanceLegacy.enabled, Is.True,
                    "Prefab-owned legacy component must be disabled when migrating a scene Prefab instance.");
                Assert.That(InternalEditorUtility.GetIsInspectorExpanded(instanceLegacy), Is.False,
                    "Disabled prefab-owned legacy component should be collapsed in the Inspector.");

                var dst = instance.GetComponentInChildren<MeshiaCascadingAvatarMeshSimplifier>(true);
                Assert.That(dst, Is.Not.Null);
                Assert.That(dst!.enabled, Is.True);
                Assert.That(InternalEditorUtility.GetIsInspectorExpanded(dst), Is.True,
                    "Migrated Meshia Kai component should stay expanded in the Inspector.");
                Assert.That(SettingsMigrationTool.HasLegacyComponent(dst.gameObject), Is.False);
                Assert.That(SettingsMigrationTool.FindEnabledLegacyComponents(instance), Is.Empty);
            }
            finally
            {
                SettingsMigrationTool.LegacyClassifierOverrideForTests = null;
                if (instance != null) Object.DestroyImmediate(instance);
                if (tempRoot != null) Object.DestroyImmediate(tempRoot);
                if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(prefabPath)))
                {
                    AssetDatabase.DeleteAsset(prefabPath);
                }
            }
        }

        [Test]
        public void ShouldExposeEnabledCheckboxAndSkipPreviewWhenCascadingComponentIsDisabled()
        {
            var startMethod = typeof(MeshiaCascadingAvatarMeshSimplifier).GetMethod(
                "Start", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.That(startMethod, Is.Not.Null,
                "MeshiaCascadingAvatarMeshSimplifier must declare Start() so Unity renders the enabled checkbox.");

            var avatar = new GameObject("DisabledCascadingAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("Jacket");
            meshGo.transform.SetParent(avatar.transform, false);
            var mesh = CreateQuadMesh("DisabledCascadingMesh");
            meshGo.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = meshGo.AddComponent<MeshRenderer>();
            var holder = new GameObject("Meshia Kai Avatar Mesh Simplifier");
            holder.transform.SetParent(avatar.transform, false);
            UnityEditor.Editor? inspector = null;
            var previousPreviewEnabled = MeshiaKai.MeshSimplification.Ndmf.Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.Value;
            try
            {
                var component = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                component.Entries.Add(new MeshiaCascadingAvatarMeshSimplifierRendererEntry(renderer));
                MeshiaKai.MeshSimplification.Ndmf.Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.SetWithoutNotify(true);

                inspector = UnityEditor.Editor.CreateEditor(component);
                var canRequestPreview = inspector.GetType().GetMethod(
                    "CanRequestPreviewOutput", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(canRequestPreview, Is.Not.Null);

                Assert.That((bool)canRequestPreview!.Invoke(inspector, new object[] { 0 }), Is.True);
                component.enabled = false;
                Assert.That((bool)canRequestPreview.Invoke(inspector, new object[] { 0 }), Is.False,
                    "Disabled cascading component must not request preview output or spin forever on '...'.");
            }
            finally
            {
                MeshiaKai.MeshSimplification.Ndmf.Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.SetWithoutNotify(previousPreviewEnabled);
                if (inspector != null) Object.DestroyImmediate(inspector);
                if (avatar != null) Object.DestroyImmediate(avatar);
                if (mesh != null) Object.DestroyImmediate(mesh);
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ShouldHandleDisabledSiblingAndNestedCascadingOwnershipLifecycle()
        {
            var avatar = new GameObject("CascadingOwnershipAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var outfit = new GameObject("Outfit");
            outfit.transform.SetParent(avatar.transform, false);
            var dressGo = new GameObject("Dress");
            dressGo.transform.SetParent(outfit.transform, false);
            var mesh = CreateQuadMesh("DressMesh");
            dressGo.AddComponent<MeshFilter>().sharedMesh = mesh;
            var dressRenderer = dressGo.AddComponent<MeshRenderer>();

            var parentHolder = new GameObject("ParentCascading");
            parentHolder.transform.SetParent(avatar.transform, false);
            parentHolder.transform.SetAsFirstSibling();
            var disabledSiblingHolder = new GameObject("DisabledSiblingCascading");
            disabledSiblingHolder.transform.SetParent(avatar.transform, false);
            var nestedHolder = new GameObject("NestedCascading");
            nestedHolder.transform.SetParent(outfit.transform, false);
            var previewCtx = new nadena.dev.ndmf.preview.ComputeContext("CascadingOwnershipPreview");

            try
            {
                Undo.RegisterCreatedObjectUndo(avatar, "Create cascading ownership test avatar");
                var parent = parentHolder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                var disabledSibling = disabledSiblingHolder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                disabledSibling.enabled = false;
                var nested = nestedHolder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();

                // 1. Same-scope disabled sibling must not throw when refreshing either component.
                Assert.DoesNotThrow(() => parent.RefreshEntries());
                Assert.DoesNotThrow(() => disabledSibling.RefreshEntries());
                Assert.That(disabledSibling.Entries.Count, Is.EqualTo(0),
                    "Disabled sibling at the same scope as an enabled cascading component must not claim renderers.");
                Assert.That(parent.Entries.Count, Is.EqualTo(0),
                    "Parent cascading component must not claim Dress while enabled nested cascading owns Outfit.");

                nested.RefreshEntries();
                Assert.That(nested.Entries.Count, Is.EqualTo(1));
                nested.Entries[0].Options = MeshSimplifierOptions.ExtremeAvatar;
                nested.Entries[0].Options.PreserveBorderEdges = false;

                // 2. Disabling nested allows parent to claim Dress on refresh.
                nested.enabled = false;
                parent.RefreshEntries();
                Assert.That(parent.Entries.Count, Is.EqualTo(1));
                parent.Entries[0].Options = MeshSimplifierOptions.ConservativeAvatar;
                parent.Entries[0].Options.PreserveBorderEdges = true;
                parent.Entries[0].DisableProtections = true;

                var disabledCfg = CutMeshPreparation.ResolveEffectiveSiblingConfig(avatar, dressRenderer, mesh);
                Assert.That(disabledCfg.Options.PreserveBorderEdges, Is.True,
                    "While nested cascading is disabled, parent cascading config must take effect.");
                Assert.That(LayerProximityProtection.CollectUnsafeObstacleRenderers(avatar).Contains(dressRenderer), Is.True,
                    "While nested cascading is disabled, parent's DisableProtections entry must govern obstacle exclusion.");

                // 3. Re-enabling nested gives deepest-scope precedence even though parent still holds a stale entry first in hierarchy order.
                nested.enabled = true;
                nested.Entries[0].DisableProtections = false;
                var reenabledCfg = CutMeshPreparation.ResolveEffectiveSiblingConfig(avatar, dressRenderer, mesh);
                Assert.That(reenabledCfg.Options.PreserveBorderEdges, Is.False,
                    "Once nested cascading is re-enabled, deepest-scope nested config must take precedence over parent's stale entry.");
                Assert.That(LayerProximityProtection.CollectUnsafeObstacleRenderers(avatar).Contains(dressRenderer), Is.False,
                    "LayerProximityProtection must honor deepest-scope nested ownership over a stale parent entry.");

                var preview = new MeshiaKai.MeshSimplification.Ndmf.Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview();
                var deadline = EditorApplication.timeSinceStartup + 1.5;
                nadena.dev.ndmf.preview.RenderGroup[] dressGroups = Array.Empty<nadena.dev.ndmf.preview.RenderGroup>();
                while (EditorApplication.timeSinceStartup < deadline)
                {
                    yield return null;
                    nadena.dev.ndmf.preview.ComputeContext.FlushInvalidates();
                    previewCtx.Invalidate();
                    previewCtx = new nadena.dev.ndmf.preview.ComputeContext("CascadingOwnershipPreview");
                    dressGroups = preview.GetTargetGroups(previewCtx)
                        .Where(g => g.Renderers.Contains(dressRenderer))
                        .ToArray();
                    if (dressGroups.Length > 0) break;
                }
                Assert.That(dressGroups.Length, Is.EqualTo(1),
                    "Ungrouped cascading preview must emit exactly one RenderGroup for Dress when a stale parent entry overlaps a re-enabled nested entry.");
                Assert.That(dressGroups[0].GetData<(MeshiaCascadingAvatarMeshSimplifier, int)>().Item1, Is.SameAs(nested),
                    "The sole RenderGroup for Dress must belong to the deepest-scope nested cascading component.");
            }
            finally
            {
                previewCtx.Invalidate();
                if (avatar != null) Object.DestroyImmediate(avatar);
                if (mesh != null) Object.DestroyImmediate(mesh);
            }
        }

        private static Mesh CreateQuadMesh(string name)
        {
            var mesh = new Mesh
            {
                name = name,
                vertices = new[]
                {
                    new Vector3(0, 0, 0),
                    new Vector3(1, 0, 0),
                    new Vector3(1, 1, 0),
                    new Vector3(0, 1, 0),
                },
                triangles = new[] { 0, 1, 2, 0, 2, 3 },
            };
            mesh.RecalculateNormals();
            return mesh;
        }
    }
}
#endif
