#nullable enable
#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using System.Linq;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using nadena.dev.modular_avatar.core;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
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
            strayHolder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();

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
                Assert.That(summary.StraysRemoved, Is.EqualTo(1));
                Assert.That(holder.name, Is.EqualTo("Meshia Kai Avatar Mesh Simplifier"));
                Assert.That(strayHolder == null, Is.True, "Dedicated duplicate empty holder should be removed.");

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
