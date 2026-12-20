#nullable enable
#if ENABLE_MODULAR_AVATAR
using System.Collections.Generic;
using System.Reflection;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using nadena.dev.ndmf.runtime.components;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public sealed class RoleWeightedBudgetTests
    {
        [Test]
        public void SpareBudgetShouldFlowToBodyAndClothingAheadOfRigidAccessories()
        {
            // Models the SariaWear_Medium scenario: ~6.8k spare triangles below 70k budget.
            var body = new MeasuredMeshResponse(0, 20000, 12000, 12000, t => Mathf.Clamp(t, 0, 20000));
            var jacket = new MeasuredMeshResponse(1, 15000, 10000, 10000, t => Mathf.Clamp(t, 0, 15000));
            var inner = new MeasuredMeshResponse(2, 12000, 8000, 8000, t => Mathf.Clamp(t, 0, 12000));
            var halo = new MeasuredMeshResponse(3, 14000, 4000, 4000, t => Mathf.Clamp(t, 0, 14000));

            var targets = new[] { 12000, 10000, 8000, 4000 };
            var roles = new Dictionary<int, AvatarMeshRole>
            {
                [0] = AvatarMeshRole.Body,
                [1] = AvatarMeshRole.Clothing,
                [2] = AvatarMeshRole.Clothing,
                [3] = AvatarMeshRole.Rigid,
            };

            var blindPlan = MeasuredMeshBudget.Plan(new[] { body, jacket, inner, halo }, targets, 6800);
            var weightedPlan = MeasuredMeshBudget.Plan(new[] { body, jacket, inner, halo }, targets, 6800, roles: roles);

            var bodyGain = weightedPlan[0] - targets[0];
            var jacketGain = weightedPlan[1] - targets[1];
            var innerGain = weightedPlan[2] - targets[2];
            var haloGain = weightedPlan[3] - targets[3];
            var blindHaloGain = blindPlan[3] - targets[3];

            Assert.That(bodyGain, Is.GreaterThan(jacketGain), "Body should receive a higher share than standard Clothing.");
            Assert.That(jacketGain, Is.GreaterThan(haloGain), "Jacket should receive more spare budget than Rigid halo.");
            Assert.That(innerGain, Is.GreaterThan(haloGain), "Inner should receive more spare budget than Rigid halo.");
            Assert.That(haloGain, Is.LessThan(blindHaloGain / 4), "Rigid halo should absorb far less spare budget than role-blind distribution.");
            Assert.That(bodyGain + jacketGain + innerGain, Is.GreaterThan((int)(6800 * 0.90f)),
                "Body + Jacket + Inner together should absorb over 90% of spare budget.");
            Assert.That(bodyGain + jacketGain + innerGain + haloGain, Is.LessThanOrEqualTo(6800),
                "Strict non-overshoot invariant must hold.");
        }

        [Test]
        public void ReductionsShouldDrawFromRigidBeforeBodyHandsAndHair()
        {
            var body = new MeasuredMeshResponse(0, 10000, 10000, 10000, t => Mathf.Clamp(t, 0, 10000));
            var hair = new MeasuredMeshResponse(1, 10000, 10000, 10000, t => Mathf.Clamp(t, 0, 10000));
            var clothing = new MeasuredMeshResponse(2, 10000, 10000, 10000, t => Mathf.Clamp(t, 0, 10000));
            var halo = new MeasuredMeshResponse(3, 10000, 10000, 10000, t => Mathf.Clamp(t, 0, 10000));

            var targets = new[] { 10000, 10000, 10000, 10000 };
            var roles = new Dictionary<int, AvatarMeshRole>
            {
                [0] = AvatarMeshRole.Body,
                [1] = AvatarMeshRole.Hair,
                [2] = AvatarMeshRole.Clothing,
                [3] = AvatarMeshRole.Rigid,
            };

            var plan = MeasuredMeshBudget.Plan(new[] { body, hair, clothing, halo }, targets, -4000, roles: roles);

            var bodyCut = targets[0] - plan[0];
            var hairCut = targets[1] - plan[1];
            var clothingCut = targets[2] - plan[2];
            var haloCut = targets[3] - plan[3];

            Assert.That(haloCut, Is.GreaterThan(clothingCut), "Rigid accessory should yield more triangles than Clothing.");
            Assert.That(clothingCut, Is.GreaterThan(hairCut), "Clothing should yield more triangles than Hair.");
            Assert.That(hairCut, Is.GreaterThan(bodyCut), "Hair should yield more triangles than Body.");
        }

        [Test]
        public void EqualRoleMeshesShouldMatchRoleBlindProportionalDistributionExactly()
        {
            var a = new MeasuredMeshResponse(0, 10000, 6000, 6000, t => Mathf.Clamp(t, 0, 10000));
            var b = new MeasuredMeshResponse(1, 8000, 4000, 4000, t => Mathf.Clamp(t, 0, 8000));
            var targets = new[] { 6000, 4000 };
            var sameRoles = new Dictionary<int, AvatarMeshRole>
            {
                [0] = AvatarMeshRole.Clothing,
                [1] = AvatarMeshRole.Clothing,
            };

            CollectionAssert.AreEquivalent(
                MeasuredMeshBudget.Plan(new[] { a, b }, targets, 2000),
                MeasuredMeshBudget.Plan(new[] { a, b }, targets, 2000, roles: sameRoles),
                "Equal-role increase must match exact proportional distribution.");

            CollectionAssert.AreEquivalent(
                MeasuredMeshBudget.Plan(new[] { a, b }, targets, -1500),
                MeasuredMeshBudget.Plan(new[] { a, b }, targets, -1500, roles: sameRoles),
                "Equal-role reduction must match exact proportional distribution.");
        }

        [Test]
        public void ClassifyBudgetRoleShouldPromoteSingleBoneShoesToClothingWhileKeepingHaloRigid()
        {
            var avatar = new GameObject("BudgetRoleAvatar", typeof(NDMFAvatarRoot), typeof(Animator));
            var shoesGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            shoesGo.name = "Boots_L";
            shoesGo.transform.SetParent(avatar.transform, false);

            var haloGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            haloGo.name = "Tonite Halo";
            haloGo.transform.SetParent(avatar.transform, false);

            var hairGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            hairGo.name = "FrontHair";
            hairGo.transform.SetParent(avatar.transform, false);

            var holder = new GameObject("Simplifier");
            holder.transform.SetParent(avatar.transform, false);

            try
            {
                var comp = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                comp.RefreshEntries();
                var ctx = AvatarProtectionPreset.CreateContext(comp);

                Assert.That(AvatarProtectionPreset.ClassifyBudgetRole(ctx, shoesGo.GetComponent<Renderer>()), Is.EqualTo(AvatarMeshRole.Clothing));
                Assert.That(AvatarProtectionPreset.ClassifyBudgetRole(ctx, haloGo.GetComponent<Renderer>()), Is.EqualTo(AvatarMeshRole.Rigid));
                Assert.That(AvatarProtectionPreset.ClassifyBudgetRole(ctx, hairGo.GetComponent<Renderer>()), Is.EqualTo(AvatarMeshRole.Hair));
            }
            finally
            {
                Object.DestroyImmediate(avatar);
            }
        }

        [Test]
        public void AdjustQualityShouldFavorHairOverRigidAccessoryAndRespectLocks()
        {
            var avatar = new GameObject("AdjustQualityRoleAvatar", typeof(NDMFAvatarRoot), typeof(Animator));
            var hairGo = CreateGridMeshObject("Hair", avatar.transform, 10, 10); // 200 tris
            var haloGo = CreateGridMeshObject("Tonite Halo", avatar.transform, 10, 10); // 200 tris
            var lockedGo = CreateGridMeshObject("LockedProp", avatar.transform, 10, 10); // 200 tris
            var holder = new GameObject("Simplifier");
            holder.transform.SetParent(avatar.transform, false);
            UnityEditor.Editor? inspector = null;

            try
            {
                var comp = holder.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                comp.RefreshEntries();
                comp.AutoAdjustEnabled = true;

                // Start at 100 each (300 total), lock LockedProp at 100, then raise budget to 380 (+80 spare).
                foreach (var e in comp.Entries) e.TargetTriangleCount = 100;
                comp.Entries[2].Fixed = true;
                comp.TargetTriangleCount = 380;

                inspector = UnityEditor.Editor.CreateEditor(comp);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                inspector.GetType().GetMethod("AdjustQuality", flags)!.Invoke(inspector, new object[] { -1 });

                Assert.That(comp.Entries[2].TargetTriangleCount, Is.EqualTo(100), "Fixed entry must remain untouched.");
                Assert.That(comp.Entries[0].TargetTriangleCount, Is.GreaterThan(comp.Entries[1].TargetTriangleCount),
                    "Hair should absorb significantly more spare budget than Tonite Halo.");
                Assert.That(comp.Entries[0].TargetTriangleCount + comp.Entries[1].TargetTriangleCount + comp.Entries[2].TargetTriangleCount,
                    Is.EqualTo(380));
            }
            finally
            {
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
            }
        }

        private static GameObject CreateGridMeshObject(string name, Transform parent, int cols, int rows)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var verts = new Vector3[(cols + 1) * (rows + 1)];
            var tris = new int[cols * rows * 6];
            for (var r = 0; r <= rows; r++)
                for (var c = 0; c <= cols; c++)
                    verts[r * (cols + 1) + c] = new Vector3(c * 0.1f, r * 0.1f, 0f);
            var t = 0;
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    var a = r * (cols + 1) + c;
                    var b = a + 1;
                    var d = a + cols + 1;
                    var e = d + 1;
                    tris[t++] = a; tris[t++] = b; tris[t++] = e;
                    tris[t++] = a; tris[t++] = e; tris[t++] = d;
                }
            }

            var mesh = new Mesh { name = name + "_Mesh", vertices = verts, triangles = tris };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>();
            return go;
        }
    }
}
#endif
