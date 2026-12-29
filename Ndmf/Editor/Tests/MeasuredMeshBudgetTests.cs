#if ENABLE_MODULAR_AVATAR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using MeshiaKai.MeshSimplification.Ndmf.Editor;
using MeshiaKai.MeshSimplification.Editor.Localization;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.Ndmf.Tests
{
    public class MeasuredMeshBudgetTests
    {
        private class TestWindow : EditorWindow { }

        [Test]
        public async Task ConcurrentRequestsShareOneCountProfileAndRetainSourceUntilComplete()
        {
            var source = CutMeshPreparationTests.Grid();
            var completion = new TaskCompletionSource<FaQemCountProfile>();
            var calls = 0;
            var profile = MeshSimplifier.MeasureFaQemCounts(source, 0, MeshSimplifierOptions.Default);
            var response = new MeasuredMeshResponse(0, source.triangles.Length / 3, 300, 300,
                _ => throw new Exception("Must not use blocking measurement"), source,
                measureProfileAsync: () => { calls++; return completion.Task; });
            try
            {
                var first = response.MeasureAsync(100);
                var second = response.MeasureAsync(150);
                Assert.AreEqual(1, calls);
                response.Dispose();
                Assert.IsTrue(source != null);
                completion.SetResult(profile);
                var outputs = await Task.WhenAll(first, second);
                profile.TryGetOutput(100, out var expectedFirst);
                profile.TryGetOutput(150, out var expectedSecond);
                CollectionAssert.AreEqual(new[] { expectedFirst, expectedSecond }, outputs);
                Assert.IsTrue(source == null);
                Assert.IsFalse(response.Outputs.ContainsKey(100));
            }
            finally { response.Dispose(); }
        }

        [Test]
        public void CutMigrationUsesSurvivingOutputWithoutLoweringOtherMeshesBaseline()
        {
            var targets = new[] { 8550, 1000 };
            var outputs = new[] { 8550, 1000 };
            MeasuredMeshBudget.RebaseCutBudgets(targets, outputs,
                new System.Collections.Generic.Dictionary<int, int> { [0] = 4944 });
            CollectionAssert.AreEqual(new[] { 4944, 1000 }, targets);
            CollectionAssert.AreEqual(new[] { 4944, 1000 }, outputs);
            using var body = new MeasuredMeshResponse(0, 9258, 8550, 8550, x => Math.Max(5274, x));
            using var other = new MeasuredMeshResponse(1, 2000, 1000, 1000, x => x);
            var plan = MeasuredMeshBudget.Plan(new[] { body, other }, new[] { 8550, 1000 }, -3400,
                startingTargets: targets, startingOutputs: outputs);
            Assert.LessOrEqual(body.Measure(plan[0]), 5500);
            Assert.GreaterOrEqual(plan[1], 750, "Uncut meshes retain the normal 25% per-run limit.");
        }

        [TestCase(115, true)]
        [TestCase(0, false)]
        [TestCase(-1, false)]
        [TestCase(10000, false)]
        public void LearnsOnlyBoundedPositiveFinalResponseFromIsolatedVerifiedChanges(int finalDelta, bool expected)
        {
            var learned = MeasuredMeshBudget.TryLearnFinalScale(new[] { 1000, 200 }, new[] { 1292, 200 },
                new[] { 1000, 300 }, new[] { 1292, 300 }, 69672, 69672 + finalDelta, out var index, out var scale);
            Assert.AreEqual(expected, learned);
            Assert.AreEqual(0, index);
            if (expected) Assert.AreEqual(115d / 292, scale);
            Assert.False(MeasuredMeshBudget.TryLearnFinalScale(new[] { 1000, 200 }, new[] { 1292, 210 },
                new[] { 1000, 300 }, new[] { 1292, 300 }, 69672, 69787, out _, out _));
        }

        [TestCase(100, 1250)]
        [TestCase(-100, 750)]
        [TestCase(-150, 750)]
        public void UsesLearnedFinalResponseWithoutExceedingReductionFloor(int change, int expectedTarget)
        {
            using var mesh = new MeasuredMeshResponse(0, 2000, 1000, 1000, x => x);
            var plan = MeasuredMeshBudget.Plan(new[] { mesh }, new[] { 1000 }, change,
                finalScales: new System.Collections.Generic.Dictionary<int, double> { [0] = .4 });
            Assert.AreEqual(expectedTarget, plan[0]);
        }

        [Test]
        public void LearnsDownstreamLossDuringFittingInsteadOfRepeatedlyUnderfilling()
        {
            using var mesh = new MeasuredMeshResponse(0, 2000, 1000, 1000, x => x);
            var scales = new System.Collections.Generic.Dictionary<int, double>();
            var target = 1000;
            var beforeTarget = target;
            var beforeFinal = 700;
            var final = beforeFinal;
            var builds = 0;
            var stop = MeshiaCascadingAvatarMeshSimplifierEditor.RunBoundedBuildFit(true, 800,
                _ => false,
                () =>
                {
                    builds++;
                    final = 300 + (int)(target * .4);
                    if (MeasuredMeshBudget.TryLearnFinalScale(new[] { beforeTarget }, new[] { target },
                        new[] { beforeTarget }, new[] { target }, beforeFinal, final, out var index, out var scale)) scales[index] = scale;
                    beforeTarget = target; beforeFinal = final;
                    return final;
                },
                () =>
                {
                    var plan = MeasuredMeshBudget.Plan(new[] { mesh }, new[] { target }, 800 - final, finalScales: scales);
                    if (!plan.TryGetValue(0, out var next)) return false;
                    target = next; return true;
                }, initialEstimate: 700);
            Assert.AreEqual(MeshiaCascadingAvatarMeshSimplifierEditor.BuildFitStop.WithinBudget, stop);
            Assert.AreEqual(2, builds);
            Assert.AreEqual(800, final);
        }
        [TestCase(false)]
        [TestCase(true)]
        public void CountProfilesServeNewRequestsWithoutRepeatedSimplification(bool asynchronous)
        {
            var source = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 }
            };
            try
            {
                var partial = MeshSimplifier.MeasureFaQemCounts(source, 1, MeshSimplifierOptions.Default);
                var complete = MeshSimplifier.MeasureFaQemCounts(source, 0, MeshSimplifierOptions.Default);
                var calls = 0;
                using var response = new MeasuredMeshResponse(0, 1, 1, 1,
                    _ => throw new Exception("Legacy evaluator must not run"),
                    countProfile: partial,
                    measureProfile: () => { calls++; return complete; },
                    measureProfileAsync: () => { calls++; return Task.FromResult(complete); });
                Assert.AreEqual(1, response.Measure(2), "Higher targets are already covered by the build profile.");
                Assert.AreEqual(0, calls);
                if (asynchronous) response.MeasureAsync(0).GetAwaiter().GetResult();
                else response.Measure(0);
                Assert.AreEqual(1, calls);
                Assert.True(response.TryGetOutput(3, out var output));
                Assert.AreEqual(1, output);
                response.Measure(0);
                Assert.AreEqual(1, calls, "The complete count sequence is reusable.");
            }
            finally { Object.DestroyImmediate(source); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PreplanningAlwaysRunsARealVerificationEvenWhenNoCorrectionIsAvailable(bool capacity)
        {
            var corrected = false;
            var builds = 0;
            var stop = MeshiaCascadingAvatarMeshSimplifierEditor.RunBoundedBuildFit(true, 70000,
                _ => false,
                () => { builds++; Assert.AreEqual(capacity, corrected); return 70000; },
                () => { corrected = capacity; return capacity; },
                initialEstimate: 70700);
            Assert.AreEqual(MeshiaCascadingAvatarMeshSimplifierEditor.BuildFitStop.WithinBudget, stop);
            Assert.AreEqual(1, builds);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FailedVerificationRestoresAllocationsChangedBeforeFirstBuild(bool throws)
        {
            var allocation = 100;
            void Run() => MeshiaCascadingAvatarMeshSimplifierEditor.RunBoundedBuildFit(true, 70000,
                _ => false, () => throws ? throw new InvalidOperationException("Failed") : (int?)null,
                () => { allocation = 90; return true; }, () => allocation = 100, 70700);
            if (throws) Assert.Throws<InvalidOperationException>(Run);
            else Run();
            Assert.AreEqual(100, allocation);
        }

        [TestCase(false, 70700)]
        [TestCase(true, 69960)]
        public void PreplanningPreservesManualModeAndVerifiesPredictedSuccess(bool automatic, int estimate)
        {
            var builds = 0;
            var corrections = 0;
            MeshiaCascadingAvatarMeshSimplifierEditor.RunBoundedBuildFit(automatic, 70000,
                _ => false, () => { builds++; return 69990; }, () => { corrections++; return true; }, initialEstimate: estimate);
            Assert.AreEqual(1, builds);
            Assert.AreEqual(0, corrections);
        }
        [UnityTest]
        public System.Collections.IEnumerator AsyncMeasurementYieldsCachesAndRetainsItsSourceUntilFinished()
        {
            var source = new Mesh();
            var completion = new TaskCompletionSource<int>();
            var calls = 0;
            var mesh = new MeasuredMeshResponse(0, 100, 50, 60,
                _ => throw new Exception("Blocking evaluator must not run"), source,
                _ => { calls++; return completion.Task; });
            try
            {
                var pending = mesh.MeasureAsync(40);
                Assert.IsFalse(pending.IsCompleted, "Return control while work is pending.");
                yield return null;
                Assert.IsFalse(pending.IsCompleted);
                completion.SetResult(55);
                while (!pending.IsCompleted) yield return null;
                Assert.AreEqual(55, pending.Result);
                Assert.AreEqual(55, mesh.MeasureAsync(40).Result);
                Assert.AreEqual(1, calls, "Reuse measured output.");
            }
            finally { mesh.Dispose(); }
            Assert.IsTrue(source == null);

            source = new Mesh();
            completion = new TaskCompletionSource<int>();
            mesh = new MeasuredMeshResponse(0, 100, 50, 60,
                _ => throw new Exception("Blocking evaluator must not run"), source, _ => completion.Task);
            var outstanding = mesh.MeasureAsync(30);
            mesh.Dispose();
            Assert.IsTrue(source != null, "Do not destroy a source still used by a Unity job.");
            completion.SetResult(40);
            while (!outstanding.IsCompleted) yield return null;
            Assert.AreEqual(40, outstanding.Result);
            Assert.IsFalse(mesh.Outputs.ContainsKey(30), "A disposed cache must not publish late results.");
            Assert.IsTrue(source == null);
        }

        [UnityTest]
        public System.Collections.IEnumerator InspectorSkipsSupersededMeasurementsWithoutBlocking()
        {
            var avatar = new GameObject("Async budget fixture", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            for (var i = 0; i < 4; i++) GameObject.CreatePrimitive(PrimitiveType.Cube).transform.SetParent(avatar.transform);
            var settings = new GameObject("Settings"); settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.RefreshEntries();
            foreach (var entry in component.Entries) entry.TargetTriangleCount = 6;
            var inspector = UnityEditor.Editor.CreateEditor(component);
            var completion = new TaskCompletionSource<int>();
            var type = inspector.GetType();
            var key = (string)type.GetMethod("GetBuildAnalysisResultKey", Stat).Invoke(null, new object[] { component });
            try
            {
                Seed(inspector, 24, x => x);
                var inputs = (MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector);
                inputs.Meshes[0] = new MeasuredMeshResponse(0, 12, 6, 6,
                    _ => throw new Exception("Must not block"), evaluateAsync: _ => completion.Task);
                var secondCalls = 0;
                inputs.Meshes[1] = new MeasuredMeshResponse(1, 12, 6, 6,
                    _ => throw new Exception("Must not block"), evaluateAsync: x => { secondCalls++; return Task.FromResult(x); });
                component.Entries[0].TargetTriangleCount = 4;
                component.Entries[1].TargetTriangleCount = 4;
                var snapshot = type.GetMethod("CaptureAllocations", Inst).Invoke(inspector, null);
                var method = type.GetMethod("MeasureAllocationProjectionAsync", Inst);
                var task = (Task)method.Invoke(inspector, new object[] { new VisualElement(), snapshot, new[] { 0, 1 }, "first" });
                Assert.IsFalse(task.IsCompleted);
                component.Entries[1].TargetTriangleCount = 3;
                yield return null;
                Assert.IsFalse(task.IsCompleted, "Editor updates continue while the first mesh runs.");
                completion.SetResult(4);
                while (!task.IsCompleted) yield return null;
                Assert.IsFalse(task.IsFaulted);
                Assert.AreEqual(0, secondCalls, "Skip the superseded target instead of queueing every slider value.");
                snapshot = type.GetMethod("CaptureAllocations", Inst).Invoke(inspector, null);
                task = (Task)method.Invoke(inspector, new object[] { new VisualElement(), snapshot, new[] { 1 }, "latest" });
                while (!task.IsCompleted) yield return null;
                Assert.IsFalse(task.IsFaulted);
                Assert.AreEqual(1, secondCalls);
                Assert.AreEqual(3, inputs.Meshes[1].Outputs[3]);
            }
            finally
            {
                completion.TrySetResult(4);
                ((System.Collections.IDictionary)type.GetField("BuildAnalysisCache", Stat).GetValue(null)).Remove(key);
                SessionState.EraseString(key); Undo.ClearUndo(component);
                Object.DestroyImmediate(inspector); Object.DestroyImmediate(avatar);
            }
        }

        [TestCase(-200)]
        [TestCase(200)]
        public void OnlyMeasuredResponsesEarnBudget(int change)
        {
            var flat = new MeasuredMeshResponse(0, 2000, 1000, 1000, _ => 1000);
            var responsive = new MeasuredMeshResponse(1, 2000, 1000, 1000, x => x);
            var plan = MeasuredMeshBudget.Plan(new[] { flat, responsive }, new[] { 1000, 1000 }, change);
            Assert.IsFalse(plan.ContainsKey(0));
            Assert.That(Math.Abs(responsive.Measure(plan[1]) - 1000 - change), Is.LessThan(40));
        }

        [TestCase(-200)]
        [TestCase(200)]
        public void ReversedResponseIsRejected(int change)
        {
            var mesh = new MeasuredMeshResponse(0, 2000, 1000, 1000, x => 2000 - x);
            Assert.IsEmpty(MeasuredMeshBudget.Plan(new[] { mesh }, new[] { 1000 }, change));
        }

        [Test]
        public void TrialsAreCachedAndBounded()
        {
            var calls = 0;
            var mesh = new MeasuredMeshResponse(0, 2000, 1000, 1000, x => { calls++; return x; });
            var first = MeasuredMeshBudget.Plan(new[] { mesh }, new[] { 1000 }, -100);
            Assert.That(calls, Is.InRange(1, 4));
            var measured = calls;
            CollectionAssert.AreEquivalent(first, MeasuredMeshBudget.Plan(new[] { mesh }, new[] { 1000 }, -100));
            Assert.AreEqual(measured, calls);
        }

        [Test]
        public void DiscontinuousOvershootAndZeroAllocationsAreRejected()
        {
            var mesh = new MeasuredMeshResponse(0, 1000, 100, 900, _ => 1);
            Assert.IsEmpty(MeasuredMeshBudget.Plan(new[] { mesh }, new[] { 100 }, -100));
            var linear = new MeasuredMeshResponse(0, 100, 50, 50, x => x);
            var plan = MeasuredMeshBudget.Plan(new[] { linear }, new[] { 50 }, -1000);
            Assert.AreEqual(38, plan[0], "Automatic fitting preserves at least 75% of the starting target.");
            Assert.Throws<OperationCanceledException>(() =>
                MeasuredMeshBudget.Plan(new[] { linear }, new[] { 50 }, -10, () => true));
        }

        [Test]
        public void LargeProtectedOverrunIsSharedWithoutSacrificingTheHalo()
        {
            var halo = new MeasuredMeshResponse(0, 8340, 1988, 1988, x => x);
            var body = new MeasuredMeshResponse(1, 22160, 15183, 15183, x => x);
            var shoes = new MeasuredMeshResponse(2, 8892, 3086, 6066, _ => 6066);
            var targets = new[] { 1988, 15183, 3086 };
            var plan = MeasuredMeshBudget.Plan(new[] { halo, body, shoes }, targets, -2980);
            Assert.That(plan[0], Is.InRange(1491, 1987));
            Assert.That(plan[1], Is.InRange(11388, 15182));
            Assert.IsFalse(plan.ContainsKey(2));
            Assert.That((1988 - plan[0]) / 1988.0,
                Is.EqualTo((15183 - plan[1]) / 15183.0).Within(.002));
            Assert.That((1988 - plan[0]) + (15183 - plan[1]), Is.InRange(2978, 2980));
        }

        [Test]
        public void VerificationPassesCannotErodeTheStartingSafetyFloor()
        {
            var mesh = new MeasuredMeshResponse(0, 2000, 1000, 1000, x => x);
            var start = new[] { 1000 };
            var first = MeasuredMeshBudget.Plan(new[] { mesh }, start, -900, startingTargets: start, startingOutputs: start);
            Assert.AreEqual(750, first[0]);
            Assert.IsEmpty(MeasuredMeshBudget.Plan(new[] { mesh }, new[] { 750 }, -650,
                startingTargets: start, startingOutputs: start));
        }

        [Test]
        public void NonlinearOutputCannotLoseMoreThanQuarterEvenAboveTargetFloor()
        {
            var mesh = new MeasuredMeshResponse(0, 2000, 1000, 1000, x => x < 999 ? 100 : 1000);
            Assert.IsEmpty(MeasuredMeshBudget.Plan(new[] { mesh }, new[] { 1000 }, -900));
        }

        [Test]
        public void IncreaseChoosesMeasuredUndershootInsteadOfCrossingBudget()
        {
            var mesh = new MeasuredMeshResponse(0, 2000, 1000, 1000, x => x);
            var plan = MeasuredMeshBudget.Plan(new[] { mesh }, new[] { 1000 }, 200);
            Assert.That(mesh.Measure(plan[0]) - 1000, Is.InRange(170, 200));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MeasuredPlansAreVerifiedAndRollbackWhenDownstreamSavingsDisappear(bool removeSavings)
        {
            var targets = new[] { 1000 };
            var builds = 0;
            var mesh = new MeasuredMeshResponse(0, 2000, 1000, 1000, x => x);
            var stop = MeshiaCascadingAvatarMeshSimplifierEditor.RunBoundedBuildFit(true, 800,
                _ => false,
                () => { builds++; return removeSavings ? 1000 : mesh.Measure(targets[0]); },
                () =>
                {
                    var plan = MeasuredMeshBudget.Plan(new[] { mesh }, targets, 800L - mesh.Measure(targets[0]));
                    foreach (var pair in plan) targets[pair.Key] = pair.Value;
                    return plan.Count > 0;
                },
                () => targets[0] = 1000);
            if (removeSavings)
            {
                Assert.AreEqual(MeshiaCascadingAvatarMeshSimplifierEditor.BuildFitStop.NoProgress, stop);
                Assert.AreEqual(1000, targets[0]);
            }
            else
            {
                Assert.AreEqual(MeshiaCascadingAvatarMeshSimplifierEditor.BuildFitStop.WithinBudget, stop);
                Assert.That(mesh.Measure(targets[0]), Is.InRange(799, 800));
            }
            Assert.That(builds, Is.InRange(2, 4));
        }

        [TestCase("linear", 20)]
        [TestCase("plateau", 0)]
        [TestCase("cliff", 0)]
        [TestCase("floor", 10)]
        [TestCase("reversed", 0)]
        public void ManualReductionOnlyOffersMeasuredSavingsWithinRequestedAmount(string scenario, int expected)
        {
            var calls = 0;
            int Output(int n) => scenario switch
            {
                "plateau" => 100,
                "cliff" => n < 90 ? 20 : 100,
                "floor" => Math.Max(90, n),
                "reversed" => 200 - n,
                _ => n
            };
            using var mesh = new MeasuredMeshResponse(0, 200, 100, 100,
                _ => throw new Exception("Must use asynchronous measurement"), evaluateAsync: n =>
                { calls++; return Task.FromResult(Output(n)); });
            var target = MeasuredMeshBudget.FindReductionAsync(mesh, 100, 20, () => true).GetAwaiter().GetResult();
            Assert.AreEqual(expected, 100 - mesh.Outputs[target]);
            Assert.That(target, Is.InRange(1, 100));
            Assert.That(calls, Is.LessThanOrEqualTo(8));
        }

        [UnityTest]
        public System.Collections.IEnumerator ManualReductionRejectsResultsAfterSettingsChange()
        {
            var completion = new TaskCompletionSource<int>();
            var valid = true;
            using var mesh = new MeasuredMeshResponse(0, 100, 100, 100, _ => 0,
                evaluateAsync: _ => completion.Task);
            var task = MeasuredMeshBudget.FindReductionAsync(mesh, 100, 20, () => valid);
            Assert.IsFalse(task.IsCompleted);
            valid = false;
            completion.SetResult(80);
            while (!task.IsCompleted) yield return null;
            Assert.IsTrue(task.IsCanceled);
        }

        [Test]
        public void ExplicitReductionKeepsOtherMeshesAndReservesSavingsWithUndo()
        {
            WithInspector((component, inspector) =>
            {
                component.BuildTriangleReserve = -8;
                component.AutoAdjustEnabled = true;
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                inspector.GetType().GetMethod("ApplyMeshReduction", Inst).Invoke(inspector, new object[] { 0, 4 });
                Assert.AreEqual(4, component.Entries[0].TargetTriangleCount);
                Assert.IsTrue(component.Entries.Skip(1).All(x => x.TargetTriangleCount == 6));
                Assert.AreEqual(-6, component.BuildTriangleReserve);
                Assert.IsTrue(component.AutoAdjustEnabled);
                Undo.PerformUndo();
                Assert.IsTrue(component.Entries.All(x => x.TargetTriangleCount == 6));
                Assert.AreEqual(-8, component.BuildTriangleReserve);
            });
        }

        [Test]
        public void MeshPopupUsesRemainingMeasuredGapAndRejectsChangedBudget()
        {
            WithInspector((component, inspector) =>
            {
                Seed(inspector, 24, x => x);
                component.Entries[0].TargetTriangleCount = 3;
                var set = (MeasuredMeshSet)inspector.GetType().GetField("measuredMeshes", Inst).GetValue(inspector);
                set.Meshes[0].Measure(3);
                var type = inspector.GetType().GetNestedType("MeshOutputPopup", BindingFlags.NonPublic);
                var popup = Activator.CreateInstance(type, Inst, null, new object[] { inspector, 0 }, null);
                Assert.AreEqual(3, type.GetField("reduction", Inst).GetValue(popup));
                Assert.IsTrue((bool)type.GetMethod("Current", Inst).Invoke(popup, null));
                component.TargetTriangleCount++;
                Assert.IsFalse((bool)type.GetMethod("Current", Inst).Invoke(popup, null));
            });
        }

        [TestCase(0)]
        [TestCase(6)]
        [TestCase(9)]
        public void ExplicitReductionRejectsInvalidOrNonReducingTargets(int target)
        {
            WithInspector((component, inspector) =>
            {
                inspector.GetType().GetMethod("ApplyMeshReduction", Inst).Invoke(inspector, new object[] { 0, target });
                Assert.AreEqual(6, component.Entries[0].TargetTriangleCount);
                Assert.AreEqual(0, component.BuildTriangleReserve);
            });
        }

        [Test]
        public void ExplicitReductionHonorsLocks()
        {
            WithInspector((component, inspector) =>
            {
                component.Entries[0].Fixed = true;
                inspector.GetType().GetMethod("ApplyMeshReduction", Inst).Invoke(inspector, new object[] { 0, 3 });
                Assert.AreEqual(6, component.Entries[0].TargetTriangleCount);
                Assert.AreEqual(0, component.BuildTriangleReserve);
            });
        }

        [TestCase(60, 60)]
        [TestCase(100, 100)]
        [TestCase(150, 150)]
        public void OutputEditsSearchMeasuredCountsInBothDirections(int desired, int expected)
        {
            using var mesh = new MeasuredMeshResponse(0, 200, 60, 100, x => x + 40,
                evaluateAsync: x => Task.FromResult(Math.Min(200, x + 40)));
            var target = MeasuredMeshBudget.FindOutputTargetAsync(mesh, 60, desired, () => true).GetAwaiter().GetResult();
            Assert.AreEqual(expected, mesh.Outputs[target]);
            if (desired == 100) Assert.AreEqual(60, target, "Displaying 100 must not rewrite the request to 100.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UndoRedoRestoresMeasuredSliderValuesAndKeepsThemEditable(bool autoAdjust)
        {
            WithInspector((component, inspector) =>
            {
                component.AutoAdjustEnabled = autoAdjust;
                Seed(inspector, 32, x => x + 2);
                var type = inspector.GetType();
                var inputs = (MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector);
                var row = new TemplateContainer { userData = 0 };
                row.Add(new SliderInt(0, 12) { name = "TargetTriangleCountSlider" });
                row.Add(new IntegerField { name = "TargetTriangleCountField" });
                row.Add(new Label { name = "MeasuredOutputHint" });
                var root = new VisualElement();
                root.Add(row);
                void Refresh()
                {
                    var snapshot = type.GetMethod("CaptureAllocations", Inst).Invoke(inspector, null);
                    type.GetMethod("RefreshAllocationRows", Inst).Invoke(inspector, new[] { root, snapshot });
                }
                type.GetMethod("SetManualAllocation", Inst).Invoke(inspector, new object[] { 0, 3 });
                var edited = component.Entries.Select(e => e.TargetTriangleCount).ToArray();
                inputs.Meshes[0].Measure(3);
                Refresh();
                Assert.AreEqual(5, row.Q<SliderInt>().value);
                UndoRedoInfo undone = default;
                Undo.UndoRedoEventCallback capture = (in UndoRedoInfo info) => undone = info;
                Undo.undoRedoEvent += capture;
                try { Undo.PerformUndo(); }
                finally { Undo.undoRedoEvent -= capture; }
                Refresh();
                Assert.AreEqual(6, component.Entries[0].TargetTriangleCount);
                Assert.IsTrue(component.Entries.All(e => e.TargetTriangleCount == 6), "Restore automatic redistribution too.");
                Assert.AreEqual(8, row.Q<SliderInt>().value);
                Assert.IsTrue(row.Q<SliderInt>().enabledSelf, "Undo of only an allocation must retain measured inputs. " +
                    undone.undoGroup + ":" + undone.undoName + "; groups=" + string.Join(",", (System.Collections.Generic.Dictionary<int, string>)
                        type.GetField("allocationUndoGroups", Stat).GetValue(null)) + "; revisions=" + inputs.InputRevision + "/" + type.GetField("meshInputRevision", Stat).GetValue(null));
                Undo.PerformRedo();
                Refresh();
                Assert.AreEqual(3, component.Entries[0].TargetTriangleCount);
                CollectionAssert.AreEqual(edited, component.Entries.Select(e => e.TargetTriangleCount).ToArray());
                Assert.AreEqual(5, row.Q<SliderInt>().value, "Redo must show the restored output, not the last full build.");
                Assert.AreEqual(5, row.Q<IntegerField>().value);
                Assert.IsTrue(row.Q<SliderInt>().enabledSelf);
            });
        }

        [Test]
        public void SharedRowRefreshSeesNewMeasurementsAndProtectionChanges()
        {
            WithInspector((component, inspector) =>
            {
                component.AutoAdjustEnabled = false;
                Seed(inspector, 32, x => x + 2);
                var type = inspector.GetType();
                var inputs = (MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector);
                var root = new VisualElement();
                var rows = Enumerable.Range(0, component.Entries.Count).Select(index =>
                {
                    var row = new TemplateContainer { userData = index };
                    row.Add(new SliderInt(0, 12) { name = "TargetTriangleCountSlider" });
                    row.Add(new IntegerField { name = "TargetTriangleCountField" });
                    row.Add(new Label { name = "MeasuredOutputHint" });
                    root.Add(row);
                    return row;
                }).ToArray();
                void Refresh()
                {
                    var snapshot = type.GetMethod("CaptureAllocations", Inst).Invoke(inspector, null);
                    type.GetMethod("RefreshAllocationRows", Inst).Invoke(inspector, new[] { root, snapshot });
                }
                Refresh();
                Assert.IsTrue(rows.All(row => row.Q<SliderInt>().value == 8 && row.Q<SliderInt>().enabledSelf));
                for (var index = 0; index < rows.Length; index++)
                {
                    type.GetMethod("SetManualAllocation", Inst).Invoke(inspector, new object[] { index, index + 1 });
                    inputs.Meshes[index].Measure(index + 1);
                }
                Refresh();
                for (var index = 0; index < rows.Length; index++)
                {
                    Assert.AreEqual(index + 3, rows[index].Q<SliderInt>().value);
                    Assert.AreEqual(index + 3, rows[index].Q<IntegerField>().value);
                    Assert.IsTrue(rows[index].Q<SliderInt>().enabledSelf);
                }
                component.Entries[0].Options.PreserveBorderEdges = !component.Entries[0].Options.PreserveBorderEdges;
                Refresh();
                Assert.IsTrue(rows.All(row => row.Q<SliderInt>().enabledSelf),
                    "Toggling protection must keep sliders available while marking only the changed mesh out of date.");
                Assert.AreEqual("?", rows[0].Q<Label>("MeasuredOutputHint").text);
                Assert.AreEqual(DisplayStyle.Flex, rows[0].Q<Label>("MeasuredOutputHint").style.display.value);
                Assert.IsTrue(rows.Skip(1).All(row => row.Q<Label>("MeasuredOutputHint").style.display.value == DisplayStyle.None),
                    "Unchanged meshes retain their measured outputs.");
                type.GetMethod("InvalidateMeshInputs", Stat).Invoke(null, null);
                Refresh();
                Assert.IsTrue(rows.All(row => !row.Q<SliderInt>().enabledSelf),
                    "External geometry invalidation must still require a fresh analysis.");
            });
        }

        [Test]
        public async Task TogglingProtectionWithoutPreviewKeepsSlidersAvailableAndRemeasuresOnDemand()
        {
            await WithInspectorAsync(async (component, inspector) =>
            {
                component.AutoAdjustEnabled = false;
                var source = CutMeshPreparationTests.Grid();
                var renderer = component.transform.parent.GetComponentsInChildren<Renderer>(true)[0];
                renderer.GetComponent<MeshFilter>().sharedMesh = source;
                var sourceTris = source.triangles.Length / 3;
                component.Entries[0].TargetTriangleCount = 120;
                Seed(inspector, sourceTris, x => x);
                var type = inspector.GetType();
                var root = new VisualElement();
                var rows = Enumerable.Range(0, component.Entries.Count).Select(index =>
                {
                    var row = new TemplateContainer { userData = index };
                    row.Add(new SliderInt(0, sourceTris) { name = "TargetTriangleCountSlider" });
                    row.Add(new IntegerField { name = "TargetTriangleCountField" });
                    row.Add(new Label { name = "MeasuredOutputHint" });
                    root.Add(row);
                    return row;
                }).ToArray();
                void Refresh()
                {
                    var snapshot = type.GetMethod("CaptureAllocations", Inst).Invoke(inspector, null);
                    type.GetMethod("RefreshAllocationRows", Inst).Invoke(inspector, new[] { root, snapshot });
                }
                try
                {
                    Refresh();
                    Assert.IsTrue(rows.All(r => r.Q<SliderInt>().enabledSelf));

                    // Cycle yellow -> green -> gray with NDMF Preview disabled.
                    for (var cycle = 0; cycle < 2; cycle++)
                    {
                        type.GetMethod("CycleMeshProtection", Inst).Invoke(inspector, new object[] { 0 });
                        Refresh();
                        Assert.IsTrue(rows.All(r => r.Q<SliderInt>().enabledSelf && r.Q<IntegerField>().enabledSelf),
                            "Toggling protection must not disable sliders even when NDMF Preview is off.");
                        Assert.AreEqual("?", rows[0].Q<Label>("MeasuredOutputHint").text);
                    }

                    // Drag slider on the toggled mesh and confirm on-demand measurement updates it.
                    // Request 81 (an exact achievable count for Grid() under unprotected Gray settings).
                    type.GetMethod("QueueOutputEdit", Inst).Invoke(inspector, new object[] { root, 0, 81 });
                    var serial = (int)type.GetField("outputEditSerial", Inst).GetValue(inspector);
                    await (Task)type.GetMethod("ApplyOutputEditAsync", Inst).Invoke(inspector, new object[] { root, 0, 81, serial });
                    Refresh();
                    Assert.IsTrue(rows[0].Q<SliderInt>().enabledSelf);
                    Assert.Less(component.Entries[0].TargetTriangleCount, 120);
                    Assert.AreEqual(DisplayStyle.None, rows[0].Q<Label>("MeasuredOutputHint").style.display.value);

                    // Undo allocation + Undo protection toggle must keep sliders available.
                    Undo.PerformUndo();
                    Undo.PerformUndo();
                    Refresh();
                    Assert.IsTrue(rows.All(r => r.Q<SliderInt>().enabledSelf));
                }
                finally
                {
                    Object.DestroyImmediate(source);
                }
            });
        }

        [Test]
        public async Task UndoRedoCancelsAnInFlightSliderEditEvenWhenRedoRestoresItsStartingCount()
        {
            await WithInspectorAsync(async (component, inspector) =>
            {
                component.AutoAdjustEnabled = false;
                Seed(inspector, 32, x => x + 2);
                var type = inspector.GetType();
                var inputs = (MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector);
                var completion = new TaskCompletionSource<int>();
                inputs.Meshes[0] = new MeasuredMeshResponse(0, 12, 6, 8, x => x + 2,
                    evaluateAsync: _ => completion.Task);
                type.GetMethod("SetManualAllocation", Inst).Invoke(inspector, new object[] { 0, 3 });
                inputs.Meshes[0].Measure(3);
                type.GetField("pendingOutputIndex", Inst).SetValue(inspector, 0);
                type.GetField("pendingOutputCount", Inst).SetValue(inspector, 7);
                var serial = (int)type.GetField("outputEditSerial", Inst).GetValue(inspector);
                var pending = (Task)type.GetMethod("ApplyOutputEditAsync", Inst).Invoke(inspector,
                    new object[] { new VisualElement(), 0, 7, serial });
                Assert.IsFalse(pending.IsCompleted);
                Undo.PerformUndo();
                Assert.AreEqual(-1, type.GetField("pendingOutputIndex", Inst).GetValue(inspector));
                Assert.AreEqual(6, component.Entries[0].TargetTriangleCount);
                Undo.PerformRedo();
                Assert.AreEqual(3, component.Entries[0].TargetTriangleCount);
                completion.SetResult(7);
                await pending;
                Assert.AreEqual(3, component.Entries[0].TargetTriangleCount, "An obsolete request must not overwrite Redo.");
                Assert.IsFalse((bool)type.GetField("estimateRunning", Inst).GetValue(inspector));
            });
        }

        [Test]
        public async Task ProtectionCyclesKeepSlidersEditableAndApplyTheLatestRequestUsingFreshPreviewCounts()
        {
            await WithInspectorAsync(async (component, inspector) =>
            {
                var previewScene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(component.transform.parent.gameObject, previewScene);
                component.AutoAdjustEnabled = false;
                var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
                preview.SetWithoutNotify(true);
                var source = CutMeshPreparationTests.Grid();
                var renderer = component.transform.parent.GetComponentsInChildren<Renderer>(true)[0];
                renderer.GetComponent<MeshFilter>().sharedMesh = source;
                component.Entries[0].TargetTriangleCount = 120;
                var type = inspector.GetType();
                var row = new TemplateContainer { userData = 0 };
                row.Add(new SliderInt(0, source.triangles.Length / 3) { name = "TargetTriangleCountSlider" });
                row.Add(new IntegerField { name = "TargetTriangleCountField" });
                row.Add(new Label { name = "MeasuredOutputHint" });
                var root = new VisualElement(); root.Add(row);
                var filter = new Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview();
                var nodes = new System.Collections.Generic.List<nadena.dev.ndmf.preview.IRenderFilterNode>();
                var pairs = new[] { (renderer, renderer) };
                void Refresh() => type.GetMethod("RefreshAllocationFields", Inst).Invoke(inspector, new object[] { row });
                try
                {
                    var node = await ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                        Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.CreateRenderGroup(renderer, component, 0),
                        pairs, new nadena.dev.ndmf.preview.ComputeContext("First slider preview"));
                    nodes.Add(node); node.OnFrameGroup();
                    Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out _));
                    for (var cycle = 0; cycle < 3; cycle++)
                    {
                        type.GetMethod("CycleMeshProtection", Inst).Invoke(inspector, new object[] { 0 });
                        Undo.FlushUndoRecordObjects();
                        Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out _),
                            "The old protection curve must become unusable immediately.");
                        Refresh();
                        Assert.IsTrue(row.Q<SliderInt>().enabledSelf);
                        Assert.IsTrue(row.Q<IntegerField>().enabledSelf);
                        type.GetMethod("QueueOutputEdit", Inst).Invoke(inspector, new object[] { root, 0, 90 });
                        type.GetMethod("QueueOutputEdit", Inst).Invoke(inspector, new object[] { root, 0, 100 });
                        var serial = (int)type.GetField("outputEditSerial", Inst).GetValue(inspector);
                        await (Task)type.GetMethod("ApplyOutputEditAsync", Inst).Invoke(inspector, new object[] { root, 0, 100, serial });
                        Assert.AreEqual(0, type.GetField("pendingOutputIndex", Inst).GetValue(inspector));
                        Assert.AreEqual(100, row.Q<SliderInt>().value, "Show the latest request while waiting.");
                        var nextContext = new nadena.dev.ndmf.preview.ComputeContext("Changed protection preview");
                        var next = await node.Refresh(pairs, nextContext, 0);
                        nodes.Add(next); next.OnFrameGroup();
                        node.Dispose(); node = next;
                        Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out var response),
                            "Disposing an older node must not remove its successor's measurement.");
                        await (Task)type.GetMethod("ApplyOutputEditAsync", Inst).Invoke(inspector, new object[] { root, 0, 100, serial });
                        Assert.AreEqual(-1, type.GetField("pendingOutputIndex", Inst).GetValue(inspector));
                        Assert.IsTrue(response.TryGetOutput(component.Entries[0].TargetTriangleCount, out var expected));
                        Refresh();
                        Assert.AreEqual(expected, row.Q<SliderInt>().value);
                        Assert.IsTrue(row.Q<SliderInt>().enabledSelf);
                    }
                    node.Dispose();
                    Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out _));
                }
                finally
                {
                    foreach (var node in nodes) node.Dispose();
                    Object.DestroyImmediate(source);
                    Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache.Remove(renderer);
                    UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(previewScene);
                }
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task FullDetailPreviewDefersItsCurveAndRetainsInputsDuringMeasurement(bool disposeWhileMeasuring)
        {
            await WithInspectorAsync(async (component, inspector) =>
            {
                var previewScene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
                var avatarRoot = component.transform.parent.gameObject;
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatarRoot, previewScene);
                Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.SetWithoutNotify(true);
                var source = CutMeshPreparationTests.Grid();
                var renderer = component.transform.parent.GetComponentsInChildren<Renderer>(true)[0];
                renderer.GetComponent<MeshFilter>().sharedMesh = source;
                var originalCount = source.triangles.Length / 3;
                component.Entries[0].TargetTriangleCount = originalCount;
                var filter = new Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview();
                nadena.dev.ndmf.preview.IRenderFilterNode node = null;
                Task<int[]> pending = null;
                try
                {
                    node = await ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                        Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.CreateRenderGroup(renderer, component, 0),
                        new[] { (renderer, renderer) }, new nadena.dev.ndmf.preview.ComputeContext("Full detail"));
                    node.OnFrameGroup();
                    var inputs = node.GetType().GetField("Inputs", Inst).GetValue(node);
                    var replays = (System.Collections.IDictionary)inputs.GetType().GetField("replays", Inst).GetValue(inputs);
                    Assert.AreEqual(0, replays.Count, "Displaying full detail must not calculate a reduction sequence.");
                    Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out var response));
                    Assert.IsTrue(response.TryGetOutput(originalCount, out var output));
                    Assert.AreEqual(originalCount, output);
                    var row = new TemplateContainer { userData = 0 };
                    row.Add(new SliderInt(0, originalCount) { name = "TargetTriangleCountSlider" });
                    inspector.GetType().GetMethod("RefreshAllocationFields", Inst).Invoke(inspector, new object[] { row });
                    Assert.IsTrue(row.Q<SliderInt>().enabledSelf);
                    Assert.AreEqual(originalCount, row.Q<SliderInt>().value);
                    pending = Task.WhenAll(response.MeasureAsync(100), response.MeasureAsync(120));
                    Assert.AreEqual(1, replays.Count, "Concurrent requests must share one deferred sequence.");
                    if (disposeWhileMeasuring) node.Dispose();
                    var outputs = await pending;
                    var replay = replays.Values.Cast<object>().Single();
                    var replayTask = (Task)replay.GetType().GetField("Item2").GetValue(replay);
                    await replayTask;
                    var plan = replayTask.GetType().GetProperty("Result").GetValue(replayTask);
                    var profile = (FaQemCountProfile)plan.GetType().GetField("Counts", Inst).GetValue(plan);
                    Assert.IsTrue(profile.TryGetOutput(100, out var first));
                    Assert.IsTrue(profile.TryGetOutput(120, out var second));
                    CollectionAssert.AreEqual(new[] { first, second }, outputs);
                    if (disposeWhileMeasuring)
                        Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out _));
                }
                finally
                {
                    node?.Dispose();
                    if (pending != null) await pending;
                    Object.DestroyImmediate(source);
                    Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache.Remove(renderer);
                    UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(previewScene);
                }
            });
        }

        [Test]
        public void UndoOfProtectionOrGeometryStillInvalidatesMeasuredInputs()
        {
            WithInspector((component, inspector) =>
            {
                component.AutoAdjustEnabled = false;
                Seed(inspector, 32, x => x + 2);
                var type = inspector.GetType();
                type.GetMethod("SetManualAllocation", Inst).Invoke(inspector, new object[] { 0, 3 });
                Undo.RecordObject(component, "Change protection");
                component.Entries[0].Options.PreserveBorderEdges = !component.Entries[0].Options.PreserveBorderEdges;
                Undo.FlushUndoRecordObjects();
                Seed(inspector, 32, x => x + 2);
                var revision = (int)type.GetField("meshInputRevision", Stat).GetValue(null);
                Undo.PerformUndo();
                Assert.Greater((int)type.GetField("meshInputRevision", Stat).GetValue(null), revision);
            });
        }

        [Test]
        public void OutputEditPlateauKeepsOriginalRequest()
        {
            using var mesh = new MeasuredMeshResponse(0, 200, 60, 100, _ => 100,
                evaluateAsync: _ => Task.FromResult(100));
            Assert.AreEqual(60, MeasuredMeshBudget.FindOutputTargetAsync(mesh, 60, 80, () => true).GetAwaiter().GetResult());
            Assert.AreEqual(60, MeasuredMeshBudget.FindOutputTargetAsync(mesh, 60, 120, () => true).GetAwaiter().GetResult());
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OutputEditAppliesMeasuredRequestAndReportsPlateaus(bool plateau)
        {
            WithInspector((component, inspector) =>
            {
                component.AutoAdjustEnabled = false;
                Seed(inspector, 32, _ => 8);
                var inputs = (MeasuredMeshSet)inspector.GetType().GetField("measuredMeshes", Inst).GetValue(inspector);
                inputs.Meshes[0] = new MeasuredMeshResponse(0, 12, 6, 8, x => plateau ? 8 : x + 2,
                    evaluateAsync: x => Task.FromResult(plateau ? 8 : x + 2));
                var apply = inspector.GetType().GetMethod("ApplyOutputEditAsync", Inst);
                var task = (Task)apply.Invoke(inspector, new object[] { new VisualElement(), 0, 5, 0 });
                task.GetAwaiter().GetResult();
                Assert.AreEqual(plateau ? 6 : 3, component.Entries[0].TargetTriangleCount);
                Assert.IsTrue(component.Entries.Skip(1).All(x => x.TargetTriangleCount == 6));
                if (plateau)
                {
                    Assert.AreEqual(0, inspector.GetType().GetField("outputFeedbackIndex", Inst).GetValue(inspector));
                    StringAssert.Contains("No output change", (string)inspector.GetType().GetField("outputFeedback", Inst).GetValue(inspector));
                }
                else
                {
                    Assert.AreEqual(5, inputs.Meshes[0].Outputs[3]);
                    Undo.PerformUndo();
                    Assert.AreEqual(6, component.Entries[0].TargetTriangleCount);
                }
            });
        }

        [UnityTest]
        public System.Collections.IEnumerator SupersededOutputEditsNeverChangeAllocations()
        {
            // The first evaluation yields; a newer edit supersedes it before completion.
            Task pending = null;
            var completion = new TaskCompletionSource<int>();
            WithInspector((component, inspector) =>
            {
                Seed(inspector, 32, _ => 8);
                var type = inspector.GetType();
                var inputs = (MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector);
                inputs.Meshes[0] = new MeasuredMeshResponse(0, 12, 6, 8, _ => 5,
                    evaluateAsync: _ => completion.Task);
                pending = (Task)type.GetMethod("ApplyOutputEditAsync", Inst).Invoke(inspector,
                    new object[] { new VisualElement(), 0, 5, 0 });
                Assert.IsFalse(pending.IsCompleted);
                type.GetField("outputEditSerial", Inst).SetValue(inspector, 1);
                completion.SetResult(5);
                // Completed tasks resume on a later editor update; destroying the inspector
                // also exercises ownership/cancellation without modifying the avatar.
                Assert.IsTrue(component.Entries.All(x => x.TargetTriangleCount == 6));
            });
            while (!pending.IsCompleted) yield return null;
            Assert.IsFalse(pending.IsFaulted);
        }

        [Test]
        public void UnmeasuredOutputIsUnknownInsteadOfAnAllocation()
        {
            WithInspector((component, inspector) =>
            {
                var row = new TemplateContainer { userData = 0 };
                row.Add(new SliderInt { name = "TargetTriangleCountSlider" });
                row.Add(new IntegerField { name = "TargetTriangleCountField" });
                row.Add(new TextField { name = "UnknownOutputField", value = "—" });
                row.Add(new Label { name = "MeasuredOutputHint" });
                inspector.GetType().GetMethod("RefreshAllocationFields", Inst).Invoke(inspector, new object[] { row });
                Assert.AreEqual(DisplayStyle.None, row.Q<IntegerField>("TargetTriangleCountField").style.display.value);
                Assert.AreEqual(DisplayStyle.Flex, row.Q<TextField>("UnknownOutputField").style.display.value);
                Assert.IsFalse(row.Q<SliderInt>("TargetTriangleCountSlider").enabledSelf);
                Assert.AreEqual("?", row.Q<Label>("MeasuredOutputHint").text);
            });
        }

        private const BindingFlags Inst = BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags Stat = BindingFlags.NonPublic | BindingFlags.Static;

        [TestCase("match", "", false)]
        [TestCase("rounding", "", false)]
        [TestCase("different", "", false)]
        [TestCase("unchanged", "", false)]
        [TestCase("saving", "", false)]
        [TestCase("pending", "…", true)]
        [TestCase("stale", "?", true)]
        [TestCase("excluded", "", false)]
        public void OutputHintOnlyShowsUsefulCurrentMeasurements(string scenario, string expected, bool visible)
        {
            WithInspector((component, inspector) =>
            {
                var type = inspector.GetType();
                Seed(inspector, 24, x => scenario == "match" || scenario == "saving" ? x : scenario == "rounding" ? x + 1 : 12);
                var inputs = (MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector);
                if (scenario == "unchanged" || scenario == "pending" || scenario == "saving") component.Entries[0].TargetTriangleCount = 3;
                if (scenario == "unchanged" || scenario == "saving") inputs.Meshes[0].Measure(3);
                if (scenario == "excluded") component.Entries[0].Enabled = false;
                if (scenario == "stale")
                {
                    type.GetMethod("InvalidateMeshInputs", Stat).Invoke(null, null);
                    type.GetMethod("InvalidateTriangleAnalysis", Stat).Invoke(null, null);
                }
                var row = new TemplateContainer { userData = 0 };
                row.Add(new SliderInt { name = "TargetTriangleCountSlider" });
                row.Add(new IntegerField { name = "TargetTriangleCountField" });
                row.Add(new Label { name = "MeasuredOutputHint" });
                row.Add(new Label { name = "TriangleCountDivider", text = "/" });
                var refresh = type.GetMethod("RefreshAllocationFields", Inst);
                refresh.Invoke(inspector, new object[] { row });
                var hint = row.Q<Label>("MeasuredOutputHint");
                Assert.AreEqual(expected, hint.text);
                Assert.AreEqual(visible ? DisplayStyle.None : DisplayStyle.Flex, row.Q<Label>("TriangleCountDivider").style.display.value);
                Assert.AreEqual(visible, hint.style.display.value == DisplayStyle.Flex);
                if (scenario == "different" || scenario == "unchanged" || scenario == "pending" || scenario == "stale")
                    Assert.AreEqual(12, row.Q<IntegerField>("TargetTriangleCountField").value, "Show actual or last measured output, never the internal request.");
                if (scenario == "pending") StringAssert.Contains("Measuring", hint.tooltip);
                if (scenario == "stale") StringAssert.Contains("out of date", hint.tooltip);
                if (scenario == "stale") Assert.IsFalse(row.Q<IntegerField>("TargetTriangleCountField").enabledSelf);
                if (scenario == "saving")
                {
                    Assert.AreEqual(3, row.Q<IntegerField>("TargetTriangleCountField").value);
                    StringAssert.Contains("6 → 3", hint.tooltip);
                }
                if (scenario == "stale")
                    Assert.AreEqual(hint.style.color.value.r, hint.style.color.value.b, "Stale results are neutral.");
                if (scenario == "different")
                {
                    LocalizationProvider.CurrentLocale = "ja";
                    refresh.Invoke(inspector, new object[] { row });
                    StringAssert.Contains("出力", hint.tooltip);
                }
                component.Entries[0].Enabled = false;
                refresh.Invoke(inspector, new object[] { row });
                Assert.AreEqual(DisplayStyle.None, hint.style.display.value, "Clear hints when a recycled row becomes excluded.");
            });
        }

        [Test]
        public void BudgetMarginExplainsToleranceWithoutAnotherVisibleLine()
        {
            WithInspector((component, inspector) =>
            {
                component.TargetTriangleCount = 70000;
                Seed(inspector, 69956, x => x);
                var root = inspector.CreateInspectorGUI();
                inspector.GetType().GetMethod("RefreshBudgetGuidance", Inst).Invoke(inspector, new object[] { root });
                var summary = root.Q<Label>("BudgetSummary");
                Assert.AreEqual("Within budget · 44 below limit", summary.text);
                StringAssert.Contains("70 triangles below", summary.tooltip);
                Assert.AreEqual("Auto Adjust", root.Q<Toggle>("AutoAdjustEnabledToggle").label);
            });
        }

        [TestCase(true, false)]
        [TestCase(false, true)]
        public void HiddenCalculationDetailsWaitUntilOpenedAndThenRefreshImmediately(bool budgetOpen, bool detailsOpen)
        {
            WithInspector((component, inspector) =>
            {
                var window = ScriptableObject.CreateInstance<TestWindow>();
                var root = inspector.CreateInspectorGUI();
                var budget = root.Q<Foldout>("EstimatesAndBuildDetails");
                var details = root.Q<Foldout>("CalculationDetails");
                budget.SetValueWithoutNotify(budgetOpen);
                details.SetValueWithoutNotify(detailsOpen);
                var totals = root.Q<Label>("TriangleCountLabel");
                var shortfalls = root.Q<HelpBox>("PreviewShortfallSummary");
                var reserve = root.Q<Label>("BuildReserveSummary");
                totals.text = shortfalls.text = reserve.text = "not refreshed";
                component.BuildTriangleReserve = 5;
                var cache = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache;
                var renderers = component.transform.parent.GetComponentsInChildren<Renderer>(true);
                try
                {
                    window.rootVisualElement.Add(root);
                    window.Show();
                    foreach (var renderer in renderers) cache[renderer] = (12, 10);
                    var type = inspector.GetType();
                    type.GetMethod("RefreshPreviewShortfalls", Inst).Invoke(inspector, new object[] { root });
                    type.GetMethod("RefreshBudgetGuidance", Inst).Invoke(inspector, new object[] { root });
                    Assert.AreEqual("not refreshed", totals.text);
                    Assert.AreEqual("not refreshed", shortfalls.text);
                    Assert.AreEqual("not refreshed", reserve.text);
                    // Exercise the foldout callback, without waiting for the periodic refresh.
                    var opened = budgetOpen ? details : budget;
                    opened.value = true;
                    StringAssert.Contains("Original triangles: 48", totals.text);
                    StringAssert.Contains("4 meshes exceeded", shortfalls.text);
                    StringAssert.Contains("5 triangles", reserve.text);
                    Assert.AreEqual(DisplayStyle.Flex, root.Q<VisualElement>("PreviewShortfalls").style.display.value);
                }
                finally
                {
                    window.Close();
                    foreach (var renderer in renderers) cache.Remove(renderer);
                }
            });
        }

        [TestCase(false, false, false)]
        [TestCase(true, false, false)]
        [TestCase(false, true, false)]
        [TestCase(false, false, true)]
        public void ProjectionUsesOutputChangesAndRequiresCompatibleInputs(bool invalidate, bool recreate, bool plateau)
        {
            WithInspector((component, inspector) =>
            {
                var type = inspector.GetType();
                Seed(inspector, 20, plateau ? _ => 8 : x => x + 2);
                component.Entries[0].TargetTriangleCount = 3;
                var set = (MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector);
                set.Meshes[0].Measure(3);
                if (invalidate) type.GetMethod("InvalidateMeshInputs", Stat).Invoke(null, null);
                if (recreate) { set.Dispose(); type.GetField("measuredMeshes", Inst).SetValue(inspector, null); }
                type.GetMethod("InvalidateTriangleAnalysis", Stat).Invoke(null, null);
                var root = inspector.CreateInspectorGUI();
                type.GetMethod("RefreshBudgetGuidance", Inst).Invoke(inspector, new object[] { root });
                var text = root.Q<Label>("AllocationSummary").text;
                if (invalidate || recreate) StringAssert.Contains("analyze to update", text);
                else StringAssert.Contains(plateau ? "~20" : "~17", text);
            });
        }

        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(true, true)]
        public void CorrectionHonorsAutoAdjustLocksExclusionsAndUndo(bool auto, bool stale)
        {
            WithInspector((component, inspector) =>
            {
                component.AutoAdjustEnabled = auto;
                component.TargetTriangleCount = 26;
                component.Entries[0].Enabled = false;
                component.Entries[1].Fixed = true;
                var type = inspector.GetType();
                Seed(inspector, 30, x => x);
                if (stale) type.GetMethod("InvalidateTriangleAnalysis", Stat).Invoke(null, null);
                Undo.IncrementCurrentGroup();
                var before = EditorJsonUtility.ToJson(component);
                var changed = (bool)type.GetMethod("ApplyAnalyzedBudgetCorrection", Inst).Invoke(inspector, new object[] { 30, null });
                Assert.AreEqual(auto && !stale, changed);
                Assert.AreEqual(6, component.Entries[0].TargetTriangleCount);
                Assert.AreEqual(6, component.Entries[1].TargetTriangleCount);
                Assert.AreEqual(26, component.TargetTriangleCount);
                if (!changed) { Assert.AreEqual(before, EditorJsonUtility.ToJson(component)); return; }
                Assert.That(component.Entries.Skip(2).Sum(e => e.TargetTriangleCount), Is.LessThan(12));
                Assert.IsTrue(component.Entries.All(e => e.TargetTriangleCount > 0));
                Undo.PerformUndo();
                Assert.AreEqual(before, EditorJsonUtility.ToJson(component));
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task DisabledRendererDoesNotStickInPreviewMeasuringAndFallsBackCleanly(bool disableGameObject)
        {
            await WithInspectorAsync(async (component, inspector) =>
            {
                component.AutoAdjustEnabled = false;
                Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.SetWithoutNotify(true);
                var source = CutMeshPreparationTests.Grid();
                var renderer = component.transform.parent.GetComponentsInChildren<Renderer>(true)[0];
                renderer.GetComponent<MeshFilter>().sharedMesh = source;
                var sourceTris = source.triangles.Length / 3;
                component.Entries[0].TargetTriangleCount = 120;
                var type = inspector.GetType();
                var row = new TemplateContainer { userData = 0 };
                row.Add(new SliderInt(0, sourceTris) { name = "TargetTriangleCountSlider" });
                row.Add(new IntegerField { name = "TargetTriangleCountField" });
                row.Add(new TextField { name = "UnknownOutputField", value = "—" });
                row.Add(new Label { name = "MeasuredOutputHint" });
                var root = new VisualElement();
                root.Add(row);
                void SetEnabled(bool enabled)
                {
                    if (disableGameObject) renderer.gameObject.SetActive(enabled);
                    else renderer.enabled = enabled;
                }
                void Refresh()
                {
                    var snapshot = type.GetMethod("CaptureAllocations", Inst).Invoke(inspector, null);
                    type.GetMethod("RefreshAllocationRows", Inst).Invoke(inspector, new[] { root, snapshot });
                }
                try
                {
                    // Before Analyze Build: disabled renderer is skipped by NDMF preview and must never stick on "…".
                    SetEnabled(false);
                    Assert.IsFalse((bool)type.GetMethod("CanRequestPreviewOutput", Inst).Invoke(inspector, new object[] { 0 }));
                    Refresh();
                    var hint = row.Q<Label>("MeasuredOutputHint");
                    Assert.AreEqual("?", hint.text);
                    StringAssert.DoesNotContain("Measuring", hint.tooltip);
                    Assert.IsFalse(row.Q<SliderInt>().enabledSelf);
                    type.GetMethod("QueueOutputEdit", Inst).Invoke(inspector, new object[] { root, 0, 80 });
                    Assert.AreEqual(-1, type.GetField("pendingOutputIndex", Inst).GetValue(inspector));

                    // After Analyze Build: disabled renderer uses build/on-demand measurements cleanly without sticking.
                    Seed(inspector, sourceTris, x => x);
                    Refresh();
                    Assert.IsTrue(row.Q<SliderInt>().enabledSelf);
                    Assert.AreEqual(DisplayStyle.None, hint.style.display.value);

                    type.GetMethod("CycleMeshProtection", Inst).Invoke(inspector, new object[] { 0 });
                    Refresh();
                    Assert.IsTrue(row.Q<SliderInt>().enabledSelf);
                    Assert.AreEqual("?", hint.text);
                    Assert.IsTrue((bool)type.GetMethod("CanCreateOnDemandMesh", Inst).Invoke(inspector, new object[] { 0 }));

                    type.GetMethod("QueueOutputEdit", Inst).Invoke(inspector, new object[] { root, 0, 80 });
                    var serial = (int)type.GetField("outputEditSerial", Inst).GetValue(inspector);
                    await (Task)type.GetMethod("ApplyOutputEditAsync", Inst).Invoke(inspector, new object[] { root, 0, 80, serial });
                    Assert.AreEqual(-1, type.GetField("pendingOutputIndex", Inst).GetValue(inspector));
                    Assert.Less(component.Entries[0].TargetTriangleCount, 120);

                    // Disabling a renderer while a preview edit is pending must cancel the pending state instead of spinning forever.
                    ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                    type.GetField("measuredMeshes", Inst).SetValue(inspector, null);
                    SetEnabled(true);
                    type.GetMethod("QueueOutputEdit", Inst).Invoke(inspector, new object[] { root, 0, 60 });
                    Assert.AreEqual(0, type.GetField("pendingOutputIndex", Inst).GetValue(inspector));
                    serial = (int)type.GetField("outputEditSerial", Inst).GetValue(inspector);
                    SetEnabled(false);
                    await (Task)type.GetMethod("ApplyOutputEditAsync", Inst).Invoke(inspector, new object[] { root, 0, 60, serial });
                    Assert.AreEqual(-1, type.GetField("pendingOutputIndex", Inst).GetValue(inspector));
                }
                finally
                {
                    Object.DestroyImmediate(source);
                }
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TogglingMeshGameObjectOffAndOnRestoresEstimatedOutputAndLastBuild(bool useUndo)
        {
            WithInspector((component, inspector) =>
            {
                component.AutoAdjustEnabled = false;
                component.TargetTriangleCount = 26;
                var particles = new GameObject("Particles", typeof(ParticleSystem));
                particles.transform.SetParent(component.transform.parent);
                Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.SetWithoutNotify(true);
                Seed(inspector, 24, x => x);
                var type = inspector.GetType();
                var root = inspector.CreateInspectorGUI();
                var renderer = component.transform.parent.GetComponentsInChildren<Renderer>(true)[0];
                var unrelated = new GameObject("Unrelated Scene Object");
                void Refresh() => type.GetMethod("RefreshBudgetGuidance", Inst).Invoke(inspector, new object[] { root });
                void SetActiveWithUndo(GameObject go, bool active)
                {
                    Undo.IncrementCurrentGroup();
                    var so = new SerializedObject(go);
                    so.FindProperty("m_IsActive").boolValue = active;
                    so.ApplyModifiedProperties();
                    Undo.FlushUndoRecordObjects();
                    Undo.IncrementCurrentGroup();
                }
                try
                {
                    Refresh();
                    var allocation = root.Q<Label>("AllocationSummary");
                    var buildResult = root.Q<Label>("BuildResultSummary");
                    var budgetSummary = root.Q<Label>("BudgetSummary");
                    StringAssert.Contains("Measured output: 24", allocation.text);
                    Assert.AreEqual(DisplayStyle.None, buildResult.style.display.value);
                    StringAssert.Contains("Within budget", budgetSummary.text);

                    // Toggling an unrelated object outside the avatar must not invalidate the avatar analysis.
                    SetActiveWithUndo(unrelated, false);
                    Refresh();
                    StringAssert.Contains("Measured output: 24", allocation.text);
                    Assert.AreEqual(DisplayStyle.None, buildResult.style.display.value);

                    // Turning an avatar mesh GameObject off marks the build out of date while off.
                    SetActiveWithUndo(renderer.gameObject, false);
                    Refresh();
                    StringAssert.Contains("analyze to update", allocation.text);
                    StringAssert.Contains("Out of date", buildResult.text);
                    Assert.AreEqual(DisplayStyle.Flex, buildResult.style.display.value);
                    Assert.IsFalse((bool)type.GetMethod("CanRequestPreviewOutput", Inst).Invoke(inspector, new object[] { 0 }));

                    // Turning it back on (or Undoing) immediately restores the measured output and build freshness.
                    if (useUndo) Undo.PerformUndo();
                    else SetActiveWithUndo(renderer.gameObject, true);
                    Refresh();
                    StringAssert.Contains("Measured output: 24", allocation.text);
                    Assert.AreEqual(DisplayStyle.None, buildResult.style.display.value);
                    StringAssert.Contains("Within budget", budgetSummary.text);

                    // Also restore live estimated output when allocations were changed before toggling off and on.
                    var inputs = (MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector);
                    type.GetMethod("SetManualAllocation", Inst).Invoke(inspector, new object[] { 0, 3 });
                    inputs.Meshes[0].Measure(3);
                    Refresh();
                    StringAssert.Contains("~21", allocation.text);

                    SetActiveWithUndo(renderer.gameObject, false);
                    Refresh();
                    StringAssert.Contains("analyze to update", allocation.text);

                    if (useUndo) Undo.PerformUndo();
                    else SetActiveWithUndo(renderer.gameObject, true);
                    Refresh();
                    StringAssert.Contains("~21", allocation.text);

                    // Genuine non-visibility external edits must still permanently invalidate measured inputs.
                    Undo.IncrementCurrentGroup();
                    var transformSo = new SerializedObject(renderer.transform);
                    transformSo.FindProperty("m_LocalPosition").vector3Value = Vector3.one;
                    transformSo.ApplyModifiedProperties();
                    Undo.FlushUndoRecordObjects();
                    Undo.IncrementCurrentGroup();
                    var restoreSo = new SerializedObject(renderer.transform);
                    restoreSo.FindProperty("m_LocalPosition").vector3Value = Vector3.zero;
                    restoreSo.ApplyModifiedProperties();
                    Undo.FlushUndoRecordObjects();
                    Refresh();
                    StringAssert.Contains("analyze to update", allocation.text);
                }
                finally
                {
                    Undo.ClearUndo(renderer.gameObject);
                    Undo.ClearUndo(renderer.transform);
                    Undo.ClearUndo(unrelated);
                    Object.DestroyImmediate(unrelated);
                }
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TogglingEntryEnabledOffAndOnRestoresEstimatedOutputAndLastBuild(bool useUndo)
        {
            WithInspector((component, inspector) =>
            {
                component.AutoAdjustEnabled = false;
                component.TargetTriangleCount = 26;
                Seed(inspector, 24, x => x);
                var type = inspector.GetType();
                var root = inspector.CreateInspectorGUI();
                void Refresh() => type.GetMethod("RefreshBudgetGuidance", Inst).Invoke(inspector, new object[] { root });
                void SetEntryEnabled(bool enabled)
                {
                    Undo.IncrementCurrentGroup();
                    var so = new SerializedObject(component);
                    so.FindProperty(nameof(MeshiaCascadingAvatarMeshSimplifier.Entries))
                        .GetArrayElementAtIndex(0)
                        .FindPropertyRelative(nameof(MeshiaCascadingAvatarMeshSimplifierRendererEntry.Enabled))
                        .boolValue = enabled;
                    so.ApplyModifiedProperties();
                    Undo.FlushUndoRecordObjects();
                    Undo.IncrementCurrentGroup();
                }

                Refresh();
                var allocation = root.Q<Label>("AllocationSummary");
                var buildResult = root.Q<Label>("BuildResultSummary");
                StringAssert.Contains("Measured output: 24", allocation.text);
                Assert.AreEqual(DisplayStyle.None, buildResult.style.display.value);

                SetEntryEnabled(false);
                Refresh();
                StringAssert.Contains("analyze to update", allocation.text);
                StringAssert.Contains("Out of date", buildResult.text);

                if (useUndo) Undo.PerformUndo();
                else SetEntryEnabled(true);
                Refresh();
                StringAssert.Contains("Measured output: 24", allocation.text);
                Assert.AreEqual(DisplayStyle.None, buildResult.style.display.value);
            });
        }

        [Test]
        public void ReductionWithCountProfileAvoidsFloorPlateauTargetDrift()
        {
            var source = CutMeshPreparationTests.Grid();
            try
            {
                var options = MeshSimplifierOptions.ConservativeAvatar;
                var profile = MeshSimplifier.MeasureFaQemCounts(source, 0, options);
                var sourceTris = source.triangles.Length / 3;
                var startTarget = Math.Min(sourceTris, profile.FinalCount + Math.Max(4, profile.FinalCount / 6));
                profile.TryGetOutput(startTarget, out var startOut);
                Assert.Greater(startOut, profile.FinalCount, "Fixture must have reducible triangles above its floor.");
                var runFloor = Math.Max(1, (int)Math.Ceiling(startTarget * .75));
                Assert.Less(runFloor, profile.FinalCount, "Run safety floor must lie strictly below protection floor to test plateau.");

                using var mesh = new MeasuredMeshResponse(0, sourceTris, startTarget, startOut,
                    _ => throw new Exception("Should use count profile directly"), countProfile: profile);
                var plan = MeasuredMeshBudget.Plan(new[] { mesh }, new[] { startTarget }, -500);
                Assert.IsTrue(plan.TryGetValue(0, out var chosenTarget));
                Assert.AreEqual(profile.FinalCount, mesh.Measure(chosenTarget));
                Assert.AreEqual(profile.FinalCount, chosenTarget,
                    "Target must sit at the protection floor output rather than drifting down to the 25% safety floor.");
            }
            finally { Object.DestroyImmediate(source); }
        }

        [Test]
        public void IncreaseDistributesProportionallyAcrossFlooredAndUnflooredMeshes()
        {
            // Mesh 0 is unfloored (target 1000, produced 1000, source 3000 -> 2000 headroom).
            // Mesh 1 hit its protection floor (target 600, produced 1000, source 3000 -> 2000 headroom).
            using var unfloored = new MeasuredMeshResponse(0, 3000, 1000, 1000, x => x);
            using var floored = new MeasuredMeshResponse(1, 3000, 600, 1000, x => Math.Max(1000, x));
            var targets = new[] { 1000, 600 };

            var plan = MeasuredMeshBudget.Plan(new[] { unfloored, floored }, targets, 1000);
            Assert.IsTrue(plan.ContainsKey(0), "Unfloored mesh must receive its proportional share.");
            Assert.IsTrue(plan.ContainsKey(1), "Floored mesh must not be blind-spotted below its floor.");

            var gain0 = unfloored.Measure(plan[0]) - 1000;
            var gain1 = floored.Measure(plan[1]) - 1000;
            Assert.That(gain0, Is.InRange(450, 500));
            Assert.That(gain1, Is.InRange(450, 500));
            Assert.LessOrEqual(gain0 + gain1, 1000, "Increases must never overshoot the surplus.");
        }

        [TestCase(true, false, false, false)]
        [TestCase(false, true, false, false)]
        [TestCase(false, false, true, false)]
        [TestCase(false, false, false, true)]
        public void DoomedBuildShortCircuitSkipsFutileBuildsAndRespectsAmplificationGuards(
            bool blockedByProtections, bool blockedBySafetyLimit, bool downstreamInflation, bool observedAmplification)
        {
            WithInspector((component, inspector) =>
            {
                var source = CutMeshPreparationTests.Grid();
                try
                {
                    var renderer = component.transform.parent.GetComponentsInChildren<Renderer>(true)[0];
                    renderer.GetComponent<MeshFilter>().sharedMesh = source;

                    var options = MeshSimplifierOptions.ConservativeAvatar;
                    var profile = MeshSimplifier.MeasureFaQemCounts(source, 0, options);
                    var sourceTris = source.triangles.Length / 3;
                    var startTarget = blockedByProtections
                        ? Math.Min(sourceTris, profile.FinalCount + 4)
                        : sourceTris;
                    profile.TryGetOutput(startTarget, out var startOut);

                    component.AutoAdjustEnabled = true;
                    foreach (var entry in component.Entries) entry.Enabled = false;
                    component.Entries[0].Enabled = true;
                    component.Entries[0].TargetTriangleCount = startTarget;

                    var type = inspector.GetType();
                    var totalBuilt = startOut + 1000;
                    // For blockedByProtections, even profile.FinalCount + 1000 > budget.
                    // For blockedBySafetyLimit / guard tests, profile.FinalCount + 1000 <= budget while 25% cap alone cannot reach budget.
                    var budget = blockedByProtections
                        ? profile.FinalCount + 900
                        : Math.Max(profile.FinalCount + 1000, totalBuilt - (int)(startOut * 0.4));
                    component.TargetTriangleCount = budget;

                    Seed(inspector, totalBuilt, x =>
                    {
                        profile.TryGetOutput(x, out var o);
                        return o;
                    });
                    var set = (MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector);
                    set.Meshes[0] = new MeasuredMeshResponse(0, sourceTris, startTarget, startOut,
                        x => { profile.TryGetOutput(x, out var o); return o; }, countProfile: profile);

                    var key = (string)type.GetMethod("GetBuildAnalysisResultKey", Stat).Invoke(null, new object[] { component });
                    var cache = (System.Collections.IDictionary)type.GetField("BuildAnalysisCache", Stat).GetValue(null);
                    var cachedResult = cache[key];
                    var allocs = cachedResult.GetType().GetField("Allocations", Inst).GetValue(cachedResult);
                    allocs.GetType().GetField("HasPreDownstreamTriangleCount").SetValue(allocs, true);
                    allocs.GetType().GetField("PreDownstreamTriangleCount").SetValue(allocs,
                        downstreamInflation ? totalBuilt - 2000 : totalBuilt);

                    if (observedAmplification)
                    {
                        type.GetMethod("EnsureFinalResponseSettings", Inst).Invoke(inspector, new object[] { set.Settings });
                        var scales = (System.Collections.Generic.Dictionary<int, double>)type.GetField("finalResponseScales", Inst).GetValue(inspector);
                        scales[0] = 2.0;
                    }

                    var allocated = (int)type.GetMethod("GetTotalSimplifiedTriangleCount", Inst).Invoke(inspector, new object[] { false });
                    var changed = (bool)type.GetMethod("ApplyAnalyzedBudgetCorrection", Inst).Invoke(inspector, new object[] { allocated, null });

                    var expectShortCircuit = blockedByProtections || blockedBySafetyLimit;
                    Assert.AreEqual(!expectShortCircuit, changed);

                    var diag = type.GetField("lastNoCapacityDiagnostic", Inst).GetValue(inspector);
                    var diagType = diag.GetType();
                    if (blockedByProtections)
                    {
                        Assert.IsTrue((bool)diagType.GetField("Valid", Inst).GetValue(diag));
                        Assert.IsTrue((bool)diagType.GetField("BlockedByProtections", Inst).GetValue(diag));
                        Assert.AreEqual(totalBuilt - (startOut - profile.FinalCount), (long)diagType.GetField("LowestReachable", Inst).GetValue(diag));
                    }
                    else if (blockedBySafetyLimit)
                    {
                        Assert.IsTrue((bool)diagType.GetField("Valid", Inst).GetValue(diag));
                        Assert.IsFalse((bool)diagType.GetField("BlockedByProtections", Inst).GetValue(diag));
                        Assert.IsTrue((bool)diagType.GetField("BlockedBySafetyLimit", Inst).GetValue(diag));
                    }
                }
                finally { Object.DestroyImmediate(source); }
            });
        }

        [Test]
        public void ProtectedFaQemMeshesCanReducePast25PercentToFloorWhileUnprotectedStayCapped()
        {
            var source = CutMeshPreparationTests.Grid();
            try
            {
                var options = MeshSimplifierOptions.ExtremeAvatar;
                options.FaQem.MaxSurfaceDeviation = 0.005f;
                var profile = MeshSimplifier.MeasureFaQemCounts(source, 0, options);
                var sourceTris = source.triangles.Length / 3;
                profile.TryGetOutput(sourceTris, out var startOut);
                Assert.Less(profile.FinalCount, (int)(startOut * 0.5),
                    "Fixture must be able to simplify past 50% under Extreme deviation.");

                // 1. Guarded FA-QEM mesh can go beyond 25% all the way down to its protection floor.
                using var guarded = new MeasuredMeshResponse(0, sourceTris, sourceTris, startOut,
                    x => { profile.TryGetOutput(x, out var o); return o; },
                    countProfile: profile, allowsProtectedFloorFitting: true);
                var needed = startOut - profile.FinalCount;
                var guardedResult = MeasuredMeshBudget.PlanDetailed(new[] { guarded }, new[] { sourceTris }, -needed);
                Assert.IsTrue(guardedResult.Targets.TryGetValue(0, out var guardedTarget));
                Assert.AreEqual(profile.FinalCount, guarded.Measure(guardedTarget),
                    "Protected FA-QEM mesh must reach its protection floor when required to meet budget.");
                Assert.IsFalse(guardedResult.ExhaustedRunCapacity);

                // 2. Same mesh without allowsProtectedFloorFitting stays strictly capped at 25%.
                using var uncappedCheck = new MeasuredMeshResponse(0, sourceTris, sourceTris, startOut,
                    x => { profile.TryGetOutput(x, out var o); return o; },
                    countProfile: profile, allowsProtectedFloorFitting: false);
                var cappedResult = MeasuredMeshBudget.PlanDetailed(new[] { uncappedCheck }, new[] { sourceTris }, -needed);
                Assert.IsTrue(cappedResult.Targets.TryGetValue(0, out var cappedTarget));
                Assert.GreaterOrEqual(cappedTarget, (int)Math.Ceiling(sourceTris * 0.75),
                    "Unprotected / non-FA-QEM meshes must retain the 25% per-run safety cap.");
                Assert.IsTrue(cappedResult.ExhaustedRunCapacity);
            }
            finally { Object.DestroyImmediate(source); }
        }

        [UnityTest]
        public System.Collections.IEnumerator FirstTimeAddDoesNotAutoSlashAllocationsOrShowBogusPreviewTotal()
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            preview.SetWithoutNotify(false);
            var locale = LocalizationProvider.CurrentLocale;
            LocalizationProvider.CurrentLocale = "en";
            var avatar = new GameObject("First add fixture", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var renderers = new Renderer[4];
            for (var i = 0; i < renderers.Length; i++)
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = "Mesh " + i;
                cube.transform.SetParent(avatar.transform);
                renderers[i] = cube.GetComponent<Renderer>();
            }
            var settings = new GameObject("Meshia");
            settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.TargetTriangleCount = 20;
            Assert.IsTrue(component.AutoAdjustEnabled, "New components default to Auto Adjust enabled.");
            var window = ScriptableObject.CreateInstance<TestWindow>();
            UnityEditor.Editor inspector = null;
            var cache = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(component);
                var root = inspector.CreateInspectorGUI();
                window.rootVisualElement.Add(root);
                window.Show();
                for (var i = 0; i < 10; i++) yield return null;

                Assert.AreEqual(4, component.Entries.Count);
                Assert.IsTrue(component.Entries.All(e => e.TargetTriangleCount == 12),
                    "Opening a newly added component with Auto Adjust on must not silently slash targets before calculation.");
                Assert.AreEqual("Build result: not analyzed", root.Q<Label>("BuildResultSummary").text);
                Assert.AreEqual("Analyze to check the final triangle count.", root.Q<Label>("BudgetSummary").text);
                Assert.AreEqual("Estimated output: analyze to update", root.Q<Label>("AllocationSummary").text);

                var rows = root.Q<ListView>("EntriesListView").Query<TemplateContainer>().ToList()
                    .Where(item => item.userData is int).ToArray();
                Assert.IsNotEmpty(rows);
                foreach (var row in rows)
                {
                    Assert.AreEqual(DisplayStyle.None, row.Q<IntegerField>("TargetTriangleCountField").style.display.value);
                    Assert.AreEqual(DisplayStyle.Flex, row.Q<TextField>("UnknownOutputField").style.display.value);
                    var slider = row.Q<SliderInt>("TargetTriangleCountSlider");
                    Assert.IsFalse(slider.enabledSelf, "Unmeasured sliders must stay disabled until a measurement is available.");
                    Assert.AreEqual(12, slider.value, "Unmeasured sliders must sit at original count, not 0.");
                }

                // Even if NDMF Preview is active or has partial cached counts, never show a bogus avatar total before Analyze Build.
                preview.SetWithoutNotify(true);
                var pendingToken = Editor.Preview.PreviewActivity.Begin(renderers);
                try
                {
                    foreach (var r in renderers) cache[r] = (12, 5);
                    var type = inspector.GetType();
                    type.GetMethod("RefreshBudgetGuidance", Inst).Invoke(inspector, new object[] { root });
                    Assert.AreEqual("Build result: not analyzed", root.Q<Label>("BuildResultSummary").text);
                    Assert.AreEqual("Analyze to check the final triangle count.", root.Q<Label>("BudgetSummary").text);
                    Assert.IsFalse(root.Q<Label>("BudgetSummary").ClassListContains("budget-warning"));
                    foreach (var row in rows)
                    {
                        Assert.AreEqual(DisplayStyle.None, row.Q<IntegerField>("TargetTriangleCountField").style.display.value,
                            "Pending preview rows must not display stale cached counts.");
                        Assert.AreEqual(DisplayStyle.Flex, row.Q<TextField>("UnknownOutputField").style.display.value);
                        Assert.IsFalse(row.Q<SliderInt>("TargetTriangleCountSlider").enabledSelf);
                    }
                }
                finally
                {
                    Editor.Preview.PreviewActivity.Finish(renderers, pendingToken);
                }

                // Explicitly toggling Auto Adjust off and back on still redistributes allocations.
                var autoToggle = root.Q<Toggle>("AutoAdjustEnabledToggle");
                autoToggle.value = false;
                yield return null;
                autoToggle.value = true;
                yield return null;
                Assert.AreEqual(20, component.Entries.Sum(e => e.TargetTriangleCount),
                    "Manually enabling Auto Adjust must still trigger AdjustQuality.");
            }
            finally
            {
                foreach (var r in renderers) cache.Remove(r);
                window.Close();
                if (component != null) Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                LocalizationProvider.CurrentLocale = locale;
                preview.SetWithoutNotify(previewEnabled);
            }
        }

        [Test]
        public async Task DisposingLastPreviewNodeClearsTriangleCountCacheWithoutRemovingSuccessor()
        {
            await WithInspectorAsync(async (component, inspector) =>
            {
                var previewScene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(component.transform.parent.gameObject, previewScene);
                Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled.SetWithoutNotify(true);
                var source = CutMeshPreparationTests.Grid();
                var renderer = component.transform.parent.GetComponentsInChildren<Renderer>(true)[0];
                renderer.GetComponent<MeshFilter>().sharedMesh = source;
                var originalCount = source.triangles.Length / 3;
                component.Entries[0].TargetTriangleCount = originalCount;
                var filter = new Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview();
                var cache = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache;
                nadena.dev.ndmf.preview.IRenderFilterNode first = null;
                nadena.dev.ndmf.preview.IRenderFilterNode second = null;
                try
                {
                    var group = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.CreateRenderGroup(renderer, component, 0);
                    var pairs = new[] { (renderer, renderer) };
                    first = await ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                        group, pairs, new nadena.dev.ndmf.preview.ComputeContext("First cache owner"));
                    first.OnFrameGroup();
                    Assert.IsTrue(cache.ContainsKey(renderer));

                    second = await first.Refresh(pairs, new nadena.dev.ndmf.preview.ComputeContext("Second cache owner"), 0);
                    second.OnFrameGroup();
                    first.Dispose();
                    first = null;
                    Assert.IsTrue(cache.ContainsKey(renderer),
                        "Disposing an older preview node must not remove the newer node's TriangleCountCache entry.");

                    second.Dispose();
                    second = null;
                    Assert.IsFalse(cache.ContainsKey(renderer),
                        "Disposing the active preview node must clear stale TriangleCountCache entries.");
                }
                finally
                {
                    first?.Dispose();
                    second?.Dispose();
                    cache.Remove(renderer);
                    Object.DestroyImmediate(source);
                    UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(previewScene);
                }
            });
        }

        [Test]
        public async Task MeasuredMeshCacheStaysBoundToCorrectRendererAcrossRemovalReorderUndoRedoAndAsyncEdits()
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            preview.SetWithoutNotify(false);
            var locale = LocalizationProvider.CurrentLocale;
            LocalizationProvider.CurrentLocale = "en";
            var previewScene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();

            static int CountLiveFixtureMeshes() => Resources.FindObjectsOfTypeAll<Mesh>().Count(m =>
                m != null && (m.name.StartsWith("Source1", StringComparison.Ordinal) ||
                              m.name.StartsWith("Source2", StringComparison.Ordinal) ||
                              m.name.StartsWith("EditorOnlySource", StringComparison.Ordinal)));
            var liveMeshesBefore = CountLiveFixtureMeshes();

            static Mesh MakeTriangleMesh(string name, int triangleCount)
            {
                var verts = new Vector3[triangleCount * 3];
                var tris = new int[triangleCount * 3];
                for (var t = 0; t < triangleCount; t++)
                {
                    var x = t * 2f;
                    verts[t * 3] = new Vector3(x, 0f, 0f);
                    verts[t * 3 + 1] = new Vector3(x + 1f, 0f, 0f);
                    verts[t * 3 + 2] = new Vector3(x, 1f, 0f);
                    tris[t * 3] = t * 3;
                    tris[t * 3 + 1] = t * 3 + 1;
                    tris[t * 3 + 2] = t * 3 + 2;
                }
                var m = new Mesh { name = name, vertices = verts, triangles = tris };
                m.RecalculateNormals();
                m.RecalculateBounds();
                return m;
            }

            var avatar = new GameObject("Cache identity avatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, previewScene);

            var editorOnlyMesh = MakeTriangleMesh("EditorOnlySource", 1);
            var source1 = MakeTriangleMesh("Source1", 1);
            var source2 = MakeTriangleMesh("Source2", 2);

            GameObject MakeRenderer(string name, Mesh mesh)
            {
                var go = new GameObject(name);
                go.transform.SetParent(avatar.transform);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>();
                return go;
            }

            var editorOnlyGo = MakeRenderer("EditorOnlyRenderer", editorOnlyMesh);
            var go1 = MakeRenderer("Renderer1", source1);
            var go2 = MakeRenderer("Renderer2", source2);
            var renderer1 = go1.GetComponent<Renderer>();
            var renderer2 = go2.GetComponent<Renderer>();

            var settings = new GameObject("Settings");
            settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.RefreshEntries();
            component.Entries[0].TargetTriangleCount = 1;
            component.Entries[1].TargetTriangleCount = 1;
            component.Entries[2].TargetTriangleCount = 2;

            // Mark entry 0 EditorOnly AFTER RefreshEntries so it sits at index 0 as an invalid entry,
            // and disable the valid renderers so NDMF preview is unavailable.
            editorOnlyGo.tag = "EditorOnly";
            renderer1.enabled = false;
            renderer2.enabled = false;
            component.TargetTriangleCount = 2;

            UnityEditor.Editor inspector = null;
            string analysisKey = null;
            Type inspectorType = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(component);
                var root = inspector.CreateInspectorGUI();
                var type = inspectorType = inspector.GetType();
                analysisKey = (string)type.GetMethod("GetBuildAnalysisResultKey", Stat).Invoke(null, new object[] { component });
                var captureMethod = type.GetMethod("CaptureAllocations", Inst);
                var tryGetEditableMethod = type.GetMethod("TryGetOrCreateEditableMesh", Inst);
                var refreshRowMethod = type.GetMethod("RefreshAllocationFieldsFromSnapshot", Inst);
                var projectionMethod = type.GetMethod("GetAllocationProjectionText", Inst);
                var simulateClick = typeof(Clickable).GetMethod("SimulateSingleClick", Inst);
                var popupType = type.GetNestedType("MeshOutputPopup", BindingFlags.NonPublic);
                var popupCurrent = popupType.GetMethod("Current", Inst);
                var popupTryGetMesh = popupType.GetMethod("TryGetMesh", Inst);

                TemplateContainer MakeAllocationRow(int idx)
                {
                    var row = new TemplateContainer { userData = idx };
                    row.Add(new SliderInt(0, 10) { name = "TargetTriangleCountSlider" });
                    row.Add(new IntegerField { name = "TargetTriangleCountField" });
                    row.Add(new TextField { name = "UnknownOutputField", value = "—" });
                    row.Add(new Label { name = "MeasuredOutputHint" });
                    return row;
                }

                void PopulateBuildCache(bool includeIdentityKeys, bool seedAnalysis = false)
                {
                    var snap = captureMethod.Invoke(inspector, null);
                    var entrySettings = (string[])snap.GetType().GetField("EntrySettings").GetValue(snap);
                    var outputs = new int[component.Entries.Count];
                    var set = new MeasuredMeshSet
                    {
                        Settings = (string)snap.GetType().GetField("Settings").GetValue(snap),
                        InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                        ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                        EntrySettings = entrySettings,
                    };
                    if (includeIdentityKeys)
                    {
                        set.EntryRendererIds = new int[component.Entries.Count];
                        set.EntryRendererPaths = new string[component.Entries.Count];
                    }
                    var totalBuilt = 0;
                    for (var i = 0; i < component.Entries.Count; i++)
                    {
                        outputs[i] = -1;
                        var r = component.Entries[i].RendererObjectReference.Get(component)?.GetComponent<Renderer>();
                        if (r == null || r.gameObject.CompareTag("EditorOnly")) continue;
                        var uncut = RendererUtility.GetMesh(r);
                        var ownedCopy = Object.Instantiate(uncut);
                        ownedCopy.name = uncut.name;
                        ownedCopy.hideFlags = HideFlags.HideAndDontSave;
                        var triCount = ownedCopy.triangles.Length / 3;
                        var refPath = component.Entries[i].RendererObjectReference.referencePath ?? string.Empty;
                        var response = new MeasuredMeshResponse(
                            i, triCount, component.Entries[i].TargetTriangleCount, triCount,
                            x => Math.Min(triCount, x),
                            ownedSource: ownedCopy,
                            evaluateAsync: x => Task.FromResult(Math.Min(triCount, x)),
                            cutPrepared: true,
                            rendererInstanceId: includeIdentityKeys ? r.GetInstanceID() : 0,
                            sourceMeshInstanceId: includeIdentityKeys ? uncut.GetInstanceID() : 0,
                            rendererReferencePath: includeIdentityKeys ? refPath : null,
                            sourceMeshRevision: includeIdentityKeys ? SourceMeshRevision.Capture(uncut) : default);
                        if (triCount > 1) response.Measure(1); // pre-cache lower target output for projection tests
                        outputs[i] = triCount;
                        totalBuilt += triCount;
                        set.Meshes[i] = response;
                        if (includeIdentityKeys)
                        {
                            set.EntryRendererIds[i] = r.GetInstanceID();
                            set.EntryRendererPaths[i] = refPath;
                            set.ByRendererId[r.GetInstanceID()] = (response, entrySettings[i]);
                        }
                    }
                    ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                    type.GetField("measuredMeshes", Inst).SetValue(inspector, set);
                    if (seedAnalysis)
                    {
                        snap.GetType().GetField("Outputs").SetValue(snap, outputs);
                        var revision = (int)type.GetProperty("CurrentAnalysisRevision", Stat).GetValue(null);
                        var result = Activator.CreateInstance(type.GetNestedType("BuildAnalysisResult", BindingFlags.NonPublic),
                            Inst, null, new[] { (object)totalBuilt, totalBuilt, revision, null, snap }, null);
                        type.GetMethod("StoreBuildAnalysisResult", Stat).Invoke(null, new object[] { component, result });
                    }
                }

                bool TryGetEditable(int idx, out MeasuredMeshResponse mesh)
                {
                    var snap = captureMethod.Invoke(inspector, null);
                    var args = new object[] { idx, snap, null };
                    var ok = (bool)tryGetEditableMethod.Invoke(inspector, args);
                    mesh = (MeasuredMeshResponse)args[2];
                    return ok;
                }

                string GetProjectionText()
                {
                    var analysis = ((System.Collections.IDictionary)type.GetField("BuildAnalysisCache", Stat).GetValue(null))[analysisKey];
                    var snap = captureMethod.Invoke(inspector, null);
                    return (string)projectionMethod.Invoke(inspector, new[] { root, analysis, snap });
                }

                // 1. Identity-keyed build cache + seeded analysis: RemoveInvalidEntries keeps shifted row controls active.
                PopulateBuildCache(includeIdentityKeys: true, seedAnalysis: true);

                simulateClick.Invoke(root.Q<Button>("RemoveInvalidEntriesButton").clickable, new object[] { null, 0 });
                Assert.AreEqual(2, component.Entries.Count);
                Assert.AreSame(renderer1, component.Entries[0].RendererObjectReference.Get(component)?.GetComponent<Renderer>());
                Assert.AreSame(renderer2, component.Entries[1].RendererObjectReference.Get(component)?.GetComponent<Renderer>());

                var shiftedRow = MakeAllocationRow(1);
                refreshRowMethod.Invoke(inspector, new object[] { shiftedRow, captureMethod.Invoke(inspector, null) });
                Assert.AreEqual(2, shiftedRow.Q<IntegerField>("TargetTriangleCountField").value,
                    "Shifted row (Source2) must display its measured 2-triangle count.");
                Assert.AreEqual(DisplayStyle.Flex, shiftedRow.Q<IntegerField>("TargetTriangleCountField").style.display.value,
                    "Shifted row output field must remain visible when preview is unavailable.");
                Assert.AreEqual(DisplayStyle.None, shiftedRow.Q<TextField>("UnknownOutputField").style.display.value);
                Assert.IsTrue(shiftedRow.Q<IntegerField>("TargetTriangleCountField").enabledSelf);
                Assert.AreEqual(2, shiftedRow.Q<SliderInt>("TargetTriangleCountSlider").value);
                Assert.IsTrue(shiftedRow.Q<SliderInt>("TargetTriangleCountSlider").enabledSelf,
                    "Shifted row slider must remain enabled when its identity-matched measurement is valid.");

                Assert.IsTrue(TryGetEditable(0, out var row0AfterRemove));
                Assert.AreEqual(1, row0AfterRemove.SourceCount);
                Assert.AreEqual(1, row0AfterRemove.SourceMesh.triangles.Length / 3);

                Assert.IsTrue(TryGetEditable(1, out var row1AfterRemove));
                Assert.AreEqual(2, row1AfterRemove.SourceCount, "Row 1 (Source2) must never clone Source1 after removing index 0.");
                Assert.AreEqual(2, row1AfterRemove.SourceMesh.triangles.Length / 3);
                StringAssert.Contains("Source2", row1AfterRemove.SourceMesh.name);

                // 2. Undo restores [EditorOnly, Source1, Source2]: projections and MeshOutputPopup must work again.
                Undo.PerformUndo();
                Assert.AreEqual(3, component.Entries.Count);
                Assert.IsTrue(TryGetEditable(1, out var undoRow1));
                Assert.AreEqual(1, undoRow1.SourceCount);
                Assert.IsTrue(TryGetEditable(2, out var undoRow2));
                Assert.AreEqual(2, undoRow2.SourceCount);

                component.Entries[2].TargetTriangleCount = 1;
                var projectionAfterUndo = GetProjectionText();
                Assert.IsNotNull(projectionAfterUndo, "Budget projection must remain available after Undo restores the original list.");
                StringAssert.Contains("~2", projectionAfterUndo);

                var popupAfterUndo = Activator.CreateInstance(popupType, Inst, null, new object[] { inspector, 2 }, null);
                Assert.IsTrue((bool)popupCurrent.Invoke(popupAfterUndo, null), "MeshOutputPopup must stay current after Undo.");
                var undoPopupArgs = new object[] { null };
                Assert.IsTrue((bool)popupTryGetMesh.Invoke(popupAfterUndo, undoPopupArgs),
                    "MeshOutputPopup must resolve Source2's validated measurement after Undo.");
                Assert.AreEqual(2, ((MeasuredMeshResponse)undoPopupArgs[0]).SourceCount);
                component.Entries[2].TargetTriangleCount = 2;

                // 3. Redo removes EditorOnly again -> [Source1, Source2]: no cross-row projection/popup reuse,
                //    while shifted row controls and on-demand cloning remain bound to Source2.
                Undo.PerformRedo();
                Assert.AreEqual(2, component.Entries.Count);
                component.Entries[1].TargetTriangleCount = 1;
                Assert.IsNull(GetProjectionText(), "Budget projection must not reuse historical indices after Redo.");
                var popupAfterRedo = Activator.CreateInstance(popupType, Inst, null, new object[] { inspector, 1 }, null);
                Assert.IsFalse((bool)popupCurrent.Invoke(popupAfterRedo, null));
                var redoPopupArgs = new object[] { null };
                Assert.IsFalse((bool)popupTryGetMesh.Invoke(popupAfterRedo, redoPopupArgs),
                    "MeshOutputPopup must not cross-reuse historical indices after Redo.");
                component.Entries[1].TargetTriangleCount = 2;

                // Mutate an option on Renderer2 after Redo so TryGetOrCreateEditableMesh takes the on-demand clone path.
                component.Entries[1].Options.PreserveBorderEdges = !component.Entries[1].Options.PreserveBorderEdges;
                Assert.IsTrue(TryGetEditable(1, out var redoRow1));
                Assert.AreEqual(2, redoRow1.SourceCount);
                Assert.AreEqual(2, redoRow1.SourceMesh.triangles.Length / 3);
                StringAssert.Contains("Source2", redoRow1.SourceMesh.name);

                // Reorder [Source1, Source2] -> [Source2, Source1] and invalidate structural state.
                (component.Entries[0], component.Entries[1]) = (component.Entries[1], component.Entries[0]);
                type.GetMethod("InvalidateStructuralEditorState", Inst).Invoke(inspector, new object[] { false });
                Assert.IsTrue(TryGetEditable(0, out var swappedRow0));
                Assert.AreEqual(2, swappedRow0.SourceCount);
                Assert.AreEqual(2, swappedRow0.SourceMesh.triangles.Length / 3);
                Assert.IsTrue(TryGetEditable(1, out var swappedRow1));
                Assert.AreEqual(1, swappedRow1.SourceCount);
                Assert.AreEqual(1, swappedRow1.SourceMesh.triangles.Length / 3);

                // 4. Direct legacy index-only cache probe (no ByRendererId): removing index 0 must never hand Source1 to row 1.
                Undo.PerformUndo(); // back to [EditorOnly, Source1, Source2]
                Assert.AreEqual(3, component.Entries.Count);
                PopulateBuildCache(includeIdentityKeys: false);
                component.Entries.RemoveAt(0); // shift without calling RemoveInvalidEntries
                if (TryGetEditable(1, out var legacyRow1))
                {
                    Assert.AreEqual(2, legacyRow1.SourceCount, "Legacy index cache must never return Source1 for row 1.");
                }

                // 5. In-flight async output edit must never land on a different renderer after a structural change.
                PopulateBuildCache(includeIdentityKeys: true);
                var setForAsync = (MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector);
                var gate = new TaskCompletionSource<int>();
                var asyncTarget = component.Entries[1].RendererObjectReference.Get(component)?.GetComponent<Renderer>();
                var asyncSource = RendererUtility.GetMesh(asyncTarget);
                var asyncResponse = new MeasuredMeshResponse(
                    1, 2, 2, 2, _ => 1,
                    evaluateAsync: _ => gate.Task,
                    rendererInstanceId: asyncTarget.GetInstanceID(),
                    sourceMeshInstanceId: asyncSource.GetInstanceID(),
                    rendererReferencePath: component.Entries[1].RendererObjectReference.referencePath);
                if (setForAsync.Meshes.TryGetValue(1, out var replacedAsync)) replacedAsync.Dispose();
                if (setForAsync.ByRendererId.TryGetValue(asyncTarget.GetInstanceID(), out var replacedById)) replacedById.Response.Dispose();
                setForAsync.Meshes[1] = asyncResponse;
                setForAsync.ByRendererId[asyncTarget.GetInstanceID()] = (asyncResponse, setForAsync.EntrySettings[1]);

                component.Entries[0].TargetTriangleCount = 1;
                component.Entries[1].TargetTriangleCount = 2;
                var serial = (int)type.GetField("outputEditSerial", Inst).GetValue(inspector);
                var editTask = (Task)type.GetMethod("ApplyOutputEditAsync", Inst).Invoke(inspector,
                    new object[] { root, 1, 1, serial });
                Assert.IsFalse(editTask.IsCompleted, "In-flight edit on index 1 (Source2) must suspend awaiting MeasureAsync(1).");

                // Swap entries while edit is in flight — even without manual serial bump, targetRenderer check must reject it.
                (component.Entries[0], component.Entries[1]) = (component.Entries[1], component.Entries[0]);
                gate.SetResult(1);
                await editTask;

                Assert.AreEqual(2, component.Entries[0].TargetTriangleCount, "Swapped-out original renderer (Source2) must not be modified.");
                Assert.AreEqual(1, component.Entries[1].TargetTriangleCount, "Renderer swapped into index 1 (Source1) must never receive Source2's edit.");
            }
            finally
            {
                if (inspectorType != null && !string.IsNullOrEmpty(analysisKey))
                {
                    ((System.Collections.IDictionary)inspectorType.GetField("BuildAnalysisCache", Stat).GetValue(null)).Remove(analysisKey);
                    SessionState.EraseString(analysisKey);
                }
                if (component != null) Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(editorOnlyMesh);
                Object.DestroyImmediate(source1);
                Object.DestroyImmediate(source2);
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(previewScene);
                LocalizationProvider.CurrentLocale = locale;
                preview.SetWithoutNotify(previewEnabled);
            }

            Assert.AreEqual(liveMeshesBefore, CountLiveFixtureMeshes(),
                "Cache test must dispose all owned temporary mesh copies without leaking native meshes.");
        }

        [Test]
        public void YellowToGreenProtectionPreservesExplicitZeroSkinningLimitsAndHandlesLegacyAndUndo()
        {
            WithInspector((component, inspector) =>
            {
                var type = inspector.GetType();
                var cycle = type.GetMethod("CycleMeshProtection", Inst);
                var conservative = MeshSimplifierOptions.ConservativeAvatar;

                // 1. Both skinning limits explicitly set to 0 with positive strength, plus MaxSurfaceDeviation == 0 (disabled).
                var entry = component.Entries[0];
                entry.DisableProtections = false;
                entry.Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                var opts = MeshSimplifierOptions.Default;
                opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                opts.SkinningProtection.Enabled = false;
                opts.SkinningProtection.PreserveJointTransitions = false;
                opts.SkinningProtection.Strength = 2.5f;
                opts.SkinningProtection.MaxWeightDistance = 0f;
                opts.SkinningProtection.MaxDiscardedWeight = 0f;
                opts.FaQem.MaxSurfaceDeviation = 0f;
                entry.Options = opts;

                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                var before = EditorJsonUtility.ToJson(component);

                cycle.Invoke(inspector, new object[] { 0 });

                var promoted = component.Entries[0].Options;
                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, promoted.SkinningProtection.Policy);
                Assert.IsTrue(promoted.SkinningProtection.PreserveJointTransitions);
                Assert.AreEqual(2.5f, promoted.SkinningProtection.Strength, 1e-6f, "Stricter custom strength must be preserved.");
                Assert.AreEqual(0f, promoted.SkinningProtection.MaxWeightDistance, 1e-6f, "Explicit zero MaxWeightDistance must be preserved.");
                Assert.AreEqual(0f, promoted.SkinningProtection.MaxDiscardedWeight, 1e-6f, "Explicit zero MaxDiscardedWeight must be preserved.");
                Assert.AreEqual(conservative.FaQem.MaxSurfaceDeviation, promoted.FaQem.MaxSurfaceDeviation, 1e-6f,
                    "Zero MaxSurfaceDeviation disables the guard and must tighten to Conservative.");

                Undo.PerformUndo();
                Assert.AreEqual(before, EditorJsonUtility.ToJson(component), "Undo must restore exact pre-promotion settings.");

                // 2. Single explicit zero limit alongside looser settings: preserve the zero, tighten the loose ones.
                opts = component.Entries[0].Options;
                opts.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                opts.SkinningProtection.Strength = 0.5f;
                opts.SkinningProtection.MaxWeightDistance = 0f;
                opts.SkinningProtection.MaxDiscardedWeight = 0.25f;
                opts.FaQem.MaxSurfaceDeviation = 0.002f;
                component.Entries[0].Options = opts;
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();

                cycle.Invoke(inspector, new object[] { 0 });

                promoted = component.Entries[0].Options;
                Assert.AreEqual(conservative.SkinningProtection.Strength, promoted.SkinningProtection.Strength, 1e-6f);
                Assert.AreEqual(0f, promoted.SkinningProtection.MaxWeightDistance, 1e-6f);
                Assert.AreEqual(conservative.SkinningProtection.MaxDiscardedWeight, promoted.SkinningProtection.MaxDiscardedWeight, 1e-6f);
                Assert.AreEqual(conservative.FaQem.MaxSurfaceDeviation, promoted.FaQem.MaxSurfaceDeviation, 1e-6f);

                // 3. Legacy uninitialized all-zero skinning struct must still initialize to Conservative defaults.
                opts = MeshSimplifierOptions.Default;
                opts.SkinningProtection = default; // Legacy, Enabled=false, Strength=0, MaxWeightDistance=0, MaxDiscardedWeight=0
                component.Entries[0].Options = opts;
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();

                cycle.Invoke(inspector, new object[] { 0 });

                promoted = component.Entries[0].Options;
                Assert.AreEqual(conservative.SkinningProtection.Strength, promoted.SkinningProtection.Strength, 1e-6f);
                Assert.AreEqual(conservative.SkinningProtection.MaxWeightDistance, promoted.SkinningProtection.MaxWeightDistance, 1e-6f);
                Assert.AreEqual(conservative.SkinningProtection.MaxDiscardedWeight, promoted.SkinningProtection.MaxDiscardedWeight, 1e-6f);
            });
        }

        [Test]
        public void YellowToGreenProtectionRestoresDocumentedGeometryGuardsAndPreservesStricterNormalLimit()
        {
            WithInspector((component, inspector) =>
            {
                var type = inspector.GetType();
                var cycle = type.GetMethod("CycleMeshProtection", Inst);
                var refreshToggle = type.GetMethod("RefreshDeformationProtection", Inst);
                var conservative = MeshSimplifierOptions.ConservativeAvatar;

                var itemRoot = new VisualElement { userData = 0 };
                var toggle = new Toggle { name = "DeformationProtectionToggle" };
                itemRoot.Add(toggle);

                // 1. Disabled border & seam guards and relaxed normal limit (even with skinning active) -> yellow, promotes to green.
                var opts = MeshSimplifierOptions.ConservativeAvatar;
                opts.PreserveBorderEdges = false;
                opts.FaQem.PreserveAttributeSeams = false;
                opts.FaQem.MinNormalDot = 0.05f;
                opts.FaQem.MaxSurfaceDeviation = 0.002f;
                component.Entries[0].DisableProtections = false;
                component.Entries[0].Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                component.Entries[0].Options = opts;

                refreshToggle.Invoke(inspector, new object[] { itemRoot });
                Assert.IsTrue(toggle.ClassListContains("partial-protection"),
                    "Missing border/seam/normal guards must display as partial (yellow), not green.");
                Assert.IsFalse(toggle.ClassListContains("no-protection"));
                StringAssert.Contains("geometry only or partial", toggle.tooltip);

                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                var before = EditorJsonUtility.ToJson(component);

                cycle.Invoke(inspector, new object[] { 0 });

                var promoted = component.Entries[0].Options;
                Assert.IsTrue(promoted.PreserveBorderEdges, "Green promotion must restore PreserveBorderEdges.");
                Assert.IsTrue(promoted.FaQem.PreserveAttributeSeams, "Green promotion must restore FaQem.PreserveAttributeSeams.");
                Assert.AreEqual(conservative.FaQem.MinNormalDot, promoted.FaQem.MinNormalDot, 1e-6f,
                    "Green promotion must raise relaxed MinNormalDot to at least Conservative.");
                Assert.AreEqual(conservative.FaQem.MaxSurfaceDeviation, promoted.FaQem.MaxSurfaceDeviation, 1e-6f);

                refreshToggle.Invoke(inspector, new object[] { itemRoot });
                Assert.IsFalse(toggle.ClassListContains("partial-protection"), "Promoted entry must display as green.");
                Assert.IsFalse(toggle.ClassListContains("no-protection"));
                StringAssert.Contains("Protection: geometry and deformation", toggle.tooltip);

                Undo.PerformUndo();
                Assert.AreEqual(before, EditorJsonUtility.ToJson(component));
                refreshToggle.Invoke(inspector, new object[] { itemRoot });
                Assert.IsTrue(toggle.ClassListContains("partial-protection"), "Undo must return icon to yellow.");

                // 2. Stricter custom MinNormalDot and MaxSurfaceDeviation must be preserved while disabled guards restore.
                opts = MeshSimplifierOptions.ConservativeAvatar;
                opts.PreserveBorderEdges = false;
                opts.FaQem.PreserveAttributeSeams = false;
                opts.FaQem.MinNormalDot = 0.65f;
                opts.FaQem.MaxSurfaceDeviation = 0.0002f;
                component.Entries[0].Options = opts;
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();

                cycle.Invoke(inspector, new object[] { 0 });

                promoted = component.Entries[0].Options;
                Assert.IsTrue(promoted.PreserveBorderEdges);
                Assert.IsTrue(promoted.FaQem.PreserveAttributeSeams);
                Assert.AreEqual(0.65f, promoted.FaQem.MinNormalDot, 1e-6f, "Stricter custom MinNormalDot must be preserved.");
                Assert.AreEqual(0.0002f, promoted.FaQem.MaxSurfaceDeviation, 1e-6f, "Stricter custom MaxSurfaceDeviation must be preserved.");
            });
        }

        [Test]
        public void AnalysisBuildSessionReusesBlendShapeFingerprintOnWarmCacheMissAndRejectsChangedInputs()
        {
            static Mesh MakeGeneratedBlendShapeMesh(float deltaOffset, float frameWeight, Matrix4x4 bindpose)
            {
                var mesh = CutMeshPreparationTests.Grid();
                mesh.name = "GeneratedBlendShapeMesh";
                var n = mesh.vertexCount;
                var dv = new Vector3[n];
                var dn = new Vector3[n];
                var dt = new Vector3[n];
                for (var i = 0; i < n; i++) dv[i] = new Vector3(0f, deltaOffset * ((i % 5) + 1), 0f);
                mesh.AddBlendShapeFrame("Smile", frameWeight, dv, dn, dt);
                var bws = new BoneWeight[n];
                for (var i = 0; i < n; i++) bws[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                mesh.boneWeights = bws;
                mesh.bindposes = new[] { bindpose };
                return mesh;
            }

            var source = MakeGeneratedBlendShapeMesh(0.01f, 100f, Matrix4x4.identity);
            var simplified1 = Object.Instantiate(source);
            var simplified2 = Object.Instantiate(source);
            var mutatedDelta = MakeGeneratedBlendShapeMesh(0.02f, 100f, Matrix4x4.identity);
            var mutatedWeight = MakeGeneratedBlendShapeMesh(0.01f, 50f, Matrix4x4.identity);
            var mutatedBindpose = MakeGeneratedBlendShapeMesh(0.01f, 100f, Matrix4x4.Translate(new Vector3(0f, 0.25f, 0f)));
            var reusable = new List<Mesh>();

            try
            {
                Assert.IsFalse(EditorUtility.IsPersistent(source), "Fixture mesh must be an in-memory generated mesh.");
                using var session = new NdmfPlugin.AnalysisBuildSession(recordFullProfilesForFullDetail: false, cacheOutputs: true);
                var options = MeshSimplifierOptions.ConservativeAvatar;
                var target1 = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 180 };
                var target2 = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 150 };

                // Warm the cache with target1 (cold miss -> StoreOutput computes fingerprint once).
                Assert.IsFalse(session.TryReuseOutput(source, target1, options, null, null, out var coldKey, out _, out _));
                Assert.IsNull(coldKey);
                session.StoreOutput(source, target1, options, null, null, simplified1, null, coldKey);
                var callsAfterWarmup = session.FullOutputFingerprintCallCount;
                Assert.AreEqual(1, callsAfterWarmup);

                // Warm-cache miss for target2: TryReuseOutput computes full key once; StoreOutput reuses it without a second pass.
                Assert.IsFalse(session.TryReuseOutput(source, target2, options, null, null, out var warmMissKey, out _, out _));
                Assert.IsNotNull(warmMissKey);
                session.StoreOutput(source, target2, options, null, null, simplified2, null, warmMissKey);
                Assert.AreEqual(callsAfterWarmup + 1, session.FullOutputFingerprintCallCount,
                    "Warm-cache miss must compute the blendshape fingerprint exactly once across lookup and store.");

                // Subsequent lookup for identical unchanged source hits the cache.
                Assert.IsTrue(session.TryReuseOutput(source, target2, options, null, null, out _, out var reused, out _));
                reusable.Add(reused);

                // Changing a blendshape delta, frame weight, or bindpose must miss and never reuse stale output.
                Assert.IsFalse(session.TryReuseOutput(mutatedDelta, target2, options, null, null, out _, out var stale1, out _),
                    "Mutating blendshape vertex deltas must invalidate output cache reuse.");
                if (stale1 != null) reusable.Add(stale1);

                Assert.IsFalse(session.TryReuseOutput(mutatedWeight, target2, options, null, null, out _, out var stale2, out _),
                    "Mutating blendshape frame weights must invalidate output cache reuse.");
                if (stale2 != null) reusable.Add(stale2);

                Assert.IsFalse(session.TryReuseOutput(mutatedBindpose, target2, options, null, null, out _, out var stale3, out _),
                    "Mutating mesh bindposes must invalidate output cache reuse.");
                if (stale3 != null) reusable.Add(stale3);
            }
            finally
            {
                foreach (var m in reusable) if (m != null) Object.DestroyImmediate(m);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(simplified1);
                Object.DestroyImmediate(simplified2);
                Object.DestroyImmediate(mutatedDelta);
                Object.DestroyImmediate(mutatedWeight);
                Object.DestroyImmediate(mutatedBindpose);
            }
        }

        [Test]
        public void InspectorPollRefreshSharesAllocationSnapshotSkipsIdleTicksAndReactsToEditsVisibilityAndMasks()
        {
            WithInspector((component, inspector) =>
            {
                component.AutoAdjustEnabled = false;
                component.TargetTriangleCount = 26;
                Seed(inspector, 24, x => x);
                var type = inspector.GetType();
                var window = ScriptableObject.CreateInstance<TestWindow>();
                var maskTex = new Texture2D(4, 4, TextureFormat.RGBA32, mipChain: false);
                try
                {
                    var root = inspector.CreateInspectorGUI();
                    window.rootVisualElement.Add(root);
                    window.Show();
                    root.Q<Foldout>("EstimatesAndBuildDetails").SetValueWithoutNotify(true);
                    root.Q<Foldout>("CalculationDetails").SetValueWithoutNotify(true);

                    var editor = (MeshiaCascadingAvatarMeshSimplifierEditor)inspector;
                    var sharedRefresh = type.GetMethod("RefreshPanelsWithSharedSnapshot", Inst);
                    var pollTick = type.GetMethod("RefreshInspectorOnPollTick", Inst);

                    // 1. Combined shortfall + guidance refresh captures allocations exactly once even with Calculation Details open.
                    var baselineCount = editor.CaptureAllocationsCallCount;
                    sharedRefresh.Invoke(inspector, new object[] { root, null });
                    Assert.AreEqual(baselineCount + 1, editor.CaptureAllocationsCallCount,
                        "Paired shortfall and guidance refresh must share one AllocationSnapshot.");

                    // 2. Repeated idle poll ticks do zero allocation captures.
                    for (var i = 0; i < 5; i++)
                        pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(baselineCount + 1, editor.CaptureAllocationsCallCount,
                        "Idle poll ticks must skip expensive CaptureAllocations work when nothing changed.");

                    // 3. Renderer visibility change immediately triggers a fresh capture and updates build freshness.
                    var renderer = component.Entries[0].RendererObjectReference.Get(component)?.GetComponent<Renderer>();
                    renderer.gameObject.SetActive(false);
                    pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(baselineCount + 2, editor.CaptureAllocationsCallCount);
                    StringAssert.Contains("Out of date", root.Q<Label>("BuildResultSummary").text);

                    renderer.gameObject.SetActive(true);
                    pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(baselineCount + 3, editor.CaptureAllocationsCallCount);
                    StringAssert.Contains("Within budget", root.Q<Label>("BudgetSummary").text);

                    // 4. Mask texture content edits trigger a fresh capture on the next poll tick.
                    maskTex.SetPixels(Enumerable.Repeat(Color.black, 16).ToArray());
                    maskTex.Apply();
                    component.Entries[0].ProtectedAreas.Add(new DecimationMask
                    {
                        Enabled = true,
                        Kind = DecimationMaskKind.PaintedTexture,
                        Texture = maskTex,
                    });
                    Seed(inspector, 24, x => x);
                    sharedRefresh.Invoke(inspector, new object[] { root, null });
                    var countAfterMaskSeed = editor.CaptureAllocationsCallCount;

                    pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countAfterMaskSeed, editor.CaptureAllocationsCallCount,
                        "Idle tick with unchanged mask texture must still skip recapture.");

                    maskTex.SetPixels(Enumerable.Repeat(Color.white, 16).ToArray());
                    maskTex.Apply();
                    pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countAfterMaskSeed + 1, editor.CaptureAllocationsCallCount,
                        "Painted mask texture updates must invalidate the idle poll fingerprint.");
                    StringAssert.Contains("Out of date", root.Q<Label>("BuildResultSummary").text);

                    // 5. Allocation target edit triggers a fresh capture on the next poll tick.
                    var countBeforeTargetEdit = editor.CaptureAllocationsCallCount;
                    component.Entries[0].TargetTriangleCount = 4;
                    pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countBeforeTargetEdit + 1, editor.CaptureAllocationsCallCount,
                        "Target allocation edits must trigger a fresh poll refresh.");

                    // 6. Unlisted renderer added under the avatar root: script toggle without Undo must refresh build status,
                    //    while steady-state idle ticks remain free of recaptures.
                    var unlistedGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    unlistedGo.name = "UnlistedExtraRenderer";
                    unlistedGo.transform.SetParent(component.transform.parent);
                    var unlistedRenderer = unlistedGo.GetComponent<Renderer>();
                    Seed(inspector, 24, x => x);
                    sharedRefresh.Invoke(inspector, new object[] { root, null });
                    var countAfterUnlistedSeed = editor.CaptureAllocationsCallCount;
                    StringAssert.Contains("Within budget", root.Q<Label>("BudgetSummary").text);

                    for (var i = 0; i < 3; i++)
                        pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countAfterUnlistedSeed, editor.CaptureAllocationsCallCount,
                        "Idle poll ticks with a stable unlisted renderer must not recapture allocations.");

                    unlistedRenderer.enabled = false; // script mutation without Undo
                    pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countAfterUnlistedSeed + 1, editor.CaptureAllocationsCallCount,
                        "Toggling an unlisted renderer's enabled flag without Undo must invalidate the quick poll fingerprint.");
                    StringAssert.Contains("Out of date", root.Q<Label>("BuildResultSummary").text);

                    unlistedRenderer.enabled = true;
                    pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countAfterUnlistedSeed + 2, editor.CaptureAllocationsCallCount);
                    StringAssert.Contains("Within budget", root.Q<Label>("BudgetSummary").text);

                    for (var i = 0; i < 3; i++)
                        pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countAfterUnlistedSeed + 2, editor.CaptureAllocationsCallCount,
                        "Returning to idle after unlisted renderer toggle must skip recaptures again.");
                }
                finally
                {
                    window.Close();
                    Object.DestroyImmediate(maskTex);
                }
            });
        }

        [UnityTest]
        public System.Collections.IEnumerator QueuedOutputEditHonorsNormalDispatchAndCancelsOnScriptReorderDuringDebounceOrDelayedDispatch()
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            preview.SetWithoutNotify(false);
            var previousDisablePreviewDepth = nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth;
            nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth + 1;
            var locale = LocalizationProvider.CurrentLocale;
            LocalizationProvider.CurrentLocale = "en";

            static Mesh MakeEightTriMesh(string name)
            {
                const int triCount = 8;
                var verts = new Vector3[triCount * 3];
                var tris = new int[triCount * 3];
                for (var t = 0; t < triCount; t++)
                {
                    var x = t * 2f;
                    verts[t * 3] = new Vector3(x, 0f, 0f);
                    verts[t * 3 + 1] = new Vector3(x + 1f, 0f, 0f);
                    verts[t * 3 + 2] = new Vector3(x, 1f, 0f);
                    tris[t * 3] = t * 3;
                    tris[t * 3 + 1] = t * 3 + 1;
                    tris[t * 3 + 2] = t * 3 + 2;
                }
                var m = new Mesh { name = name, vertices = verts, triangles = tris };
                m.RecalculateNormals();
                m.RecalculateBounds();
                return m;
            }

            try
            {
            foreach (var scenario in new[]
            {
                (name: "NormalDispatch", reverse: false, delayWithEstimate: false),
                (name: "ScriptReorderDuringDebounce", reverse: true, delayWithEstimate: false),
                (name: "ScriptReorderWhileEstimateDelaysDispatch", reverse: true, delayWithEstimate: true),
            })
            {
                var avatar = new GameObject("QueuedEdit_" + scenario.name, typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
                var meshFirst = MakeEightTriMesh("QueuedFirst_" + scenario.name);
                var meshSecond = MakeEightTriMesh("QueuedSecond_" + scenario.name);
                var firstGo = new GameObject("First"); firstGo.transform.SetParent(avatar.transform);
                firstGo.AddComponent<MeshFilter>().sharedMesh = meshFirst;
                var firstRenderer = firstGo.AddComponent<MeshRenderer>();
                var secondGo = new GameObject("Second"); secondGo.transform.SetParent(avatar.transform);
                secondGo.AddComponent<MeshFilter>().sharedMesh = meshSecond;
                var secondRenderer = secondGo.AddComponent<MeshRenderer>();

                var settings = new GameObject("Settings"); settings.transform.SetParent(avatar.transform);
                var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
                component.AutoAdjustEnabled = false;
                component.RefreshEntries();
                component.Entries[0].TargetTriangleCount = 8;
                component.Entries[1].TargetTriangleCount = 8;

                var window = ScriptableObject.CreateInstance<TestWindow>();
                UnityEditor.Editor inspector = null;
                Type inspectorType = null;
                string analysisKey = null;
                try
                {
                    inspector = UnityEditor.Editor.CreateEditor(component);
                    inspectorType = inspector.GetType();
                    analysisKey = (string)inspectorType.GetMethod("GetBuildAnalysisResultKey", Stat).Invoke(null, new object[] { component });
                    var root = inspector.CreateInspectorGUI();
                    window.rootVisualElement.Add(root);
                    window.Show();

                    // Populate identity-keyed build cache for both renderers with cached responses x => x.
                    var captureMethod = inspectorType.GetMethod("CaptureAllocations", Inst);
                    var snap = captureMethod.Invoke(inspector, null);
                    var entrySettings = (string[])snap.GetType().GetField("EntrySettings").GetValue(snap);
                    var set = new MeasuredMeshSet
                    {
                        Settings = (string)snap.GetType().GetField("Settings").GetValue(snap),
                        InputRevision = (int)inspectorType.GetField("meshInputRevision", Stat).GetValue(null),
                        ExternalInputRevision = (int)inspectorType.GetField("externalInputRevision", Stat).GetValue(null),
                        EntrySettings = entrySettings,
                        EntryRendererIds = new[] { firstRenderer.GetInstanceID(), secondRenderer.GetInstanceID() },
                        EntryRendererPaths = new[]
                        {
                            component.Entries[0].RendererObjectReference.referencePath ?? string.Empty,
                            component.Entries[1].RendererObjectReference.referencePath ?? string.Empty,
                        },
                    };
                    var resp0 = new MeasuredMeshResponse(0, 8, 8, 8, x => x,
                        evaluateAsync: x => Task.FromResult(x),
                        rendererInstanceId: firstRenderer.GetInstanceID(),
                        sourceMeshInstanceId: meshFirst.GetInstanceID(),
                        rendererReferencePath: set.EntryRendererPaths[0]);
                    var resp1 = new MeasuredMeshResponse(1, 8, 8, 8, x => x,
                        evaluateAsync: x => Task.FromResult(x),
                        rendererInstanceId: secondRenderer.GetInstanceID(),
                        sourceMeshInstanceId: meshSecond.GetInstanceID(),
                        rendererReferencePath: set.EntryRendererPaths[1]);
                    set.Meshes[0] = resp0;
                    set.Meshes[1] = resp1;
                    set.ByRendererId[firstRenderer.GetInstanceID()] = (resp0, entrySettings[0]);
                    set.ByRendererId[secondRenderer.GetInstanceID()] = (resp1, entrySettings[1]);
                    ((MeasuredMeshSet)inspectorType.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                    inspectorType.GetField("measuredMeshes", Inst).SetValue(inspector, set);

                    var queueMethod = inspectorType.GetMethod("QueueOutputEdit", Inst);
                    var pendingIndexField = inspectorType.GetField("pendingOutputIndex", Inst);
                    var scheduledField = inspectorType.GetField("outputEditScheduled", Inst);
                    var estimateRunningField = inspectorType.GetField("estimateRunning", Inst);

                    if (scenario.delayWithEstimate) estimateRunningField.SetValue(inspector, true);
                    queueMethod.Invoke(inspector, new object[] { root, 0, 4 });
                    Assert.AreEqual(0, (int)pendingIndexField.GetValue(inspector), scenario.name);

                    if (scenario.delayWithEstimate)
                    {
                        // Wait past the initial 33 ms timer while estimateRunning delays dispatch, then reverse.
                        var delayDeadline = EditorApplication.timeSinceStartup + 0.08;
                        while (EditorApplication.timeSinceStartup < delayDeadline)
                        {
                            window.Repaint();
                            yield return null;
                        }
                        Assert.AreEqual(0, (int)pendingIndexField.GetValue(inspector),
                            "Edit should still be queued while estimateRunning delays dispatch.");
                        component.Entries.Reverse();
                        estimateRunningField.SetValue(inspector, false);
                    }
                    else if (scenario.reverse)
                    {
                        // Script mutates Entries directly before the 33 ms scheduled callback fires.
                        component.Entries.Reverse();
                    }

                    // Wait for the real UIElements scheduled callback (and async edit, if any) to settle.
                    var deadline = EditorApplication.timeSinceStartup + 2.0;
                    while (((int)pendingIndexField.GetValue(inspector) >= 0 || (bool)scheduledField.GetValue(inspector)) &&
                           EditorApplication.timeSinceStartup < deadline)
                    {
                        window.Repaint();
                        yield return null;
                    }
                    // Give one extra frame for any in-flight continuation to settle.
                    yield return null;

                    Assert.AreEqual(-1, (int)pendingIndexField.GetValue(inspector),
                        $"[{scenario.name}] Pending edit must be cleared after dispatch or cancellation.");
                    var firstEntry = component.Entries.Single(e => e.RendererObjectReference.Get(component) == firstGo);
                    var secondEntry = component.Entries.Single(e => e.RendererObjectReference.Get(component) == secondGo);

                    if (!scenario.reverse)
                    {
                        Assert.AreEqual(4, firstEntry.TargetTriangleCount, "[NormalDispatch] First must update to 4.");
                        Assert.AreEqual(8, secondEntry.TargetTriangleCount, "[NormalDispatch] Second must remain at 8.");
                    }
                    else
                    {
                        Assert.AreEqual(8, firstEntry.TargetTriangleCount,
                            $"[{scenario.name}] First must stay at 8 when Entries was reversed before dispatch.");
                        Assert.AreEqual(8, secondEntry.TargetTriangleCount,
                            $"[{scenario.name}] Second must NEVER be mutated by an edit queued for First.");
                    }
                }
                finally
                {
                    if (inspectorType != null && !string.IsNullOrEmpty(analysisKey))
                    {
                        ((System.Collections.IDictionary)inspectorType.GetField("BuildAnalysisCache", Stat).GetValue(null)).Remove(analysisKey);
                        SessionState.EraseString(analysisKey);
                    }
                    window.Close();
                    if (component != null) Undo.ClearUndo(component);
                    if (inspector != null) Object.DestroyImmediate(inspector);
                    Object.DestroyImmediate(avatar);
                    Object.DestroyImmediate(meshFirst);
                    Object.DestroyImmediate(meshSecond);
                }
            }
            }
            finally
            {
                nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth;
                LocalizationProvider.CurrentLocale = locale;
                preview.SetWithoutNotify(previewEnabled);
            }
        }

        [Test]
        public void IdlePollDetectsRendererAddedToExistingChildAndSubsequentDisable()
        {
            WithInspector((component, inspector) =>
            {
                component.AutoAdjustEnabled = false;
                component.TargetTriangleCount = 26;
                // Add an unlisted child that ALREADY has a MeshFilter + mesh, but NO MeshRenderer yet.
                var existingChild = new GameObject("ExistingMeshFilterChild");
                existingChild.transform.SetParent(component.transform.parent);
                var mesh = CutMeshPreparationTests.Grid();
                existingChild.AddComponent<MeshFilter>().sharedMesh = mesh;

                Seed(inspector, 24, x => x);
                var type = inspector.GetType();
                var window = ScriptableObject.CreateInstance<TestWindow>();
                try
                {
                    var root = inspector.CreateInspectorGUI();
                    window.rootVisualElement.Add(root);
                    window.Show();
                    var editor = (MeshiaCascadingAvatarMeshSimplifierEditor)inspector;
                    var sharedRefresh = type.GetMethod("RefreshPanelsWithSharedSnapshot", Inst);
                    var pollTick = type.GetMethod("RefreshInspectorOnPollTick", Inst);

                    sharedRefresh.Invoke(inspector, new object[] { root, null });
                    var countAfterWarmup = editor.CaptureAllocationsCallCount;
                    StringAssert.Contains("Within budget", root.Q<Label>("BudgetSummary").text);

                    // Steady-state idle polls skip CaptureAllocations.
                    for (var i = 0; i < 3; i++) pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countAfterWarmup, editor.CaptureAllocationsCallCount);

                    // Add a MeshRenderer component to the EXISTING child (no transform childCount change, no Undo).
                    var addedRenderer = existingChild.AddComponent<MeshRenderer>();
                    pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countAfterWarmup + 1, editor.CaptureAllocationsCallCount,
                        "Adding a MeshRenderer to an existing child without Undo must be detected on the next poll tick.");
                    StringAssert.Contains("Out of date", root.Q<Label>("BuildResultSummary").text);

                    // Re-seed with the new renderer active, stabilize, then disable it without Undo.
                    Seed(inspector, 24, x => x);
                    sharedRefresh.Invoke(inspector, new object[] { root, null });
                    var countAfterReseed = editor.CaptureAllocationsCallCount;
                    StringAssert.Contains("Within budget", root.Q<Label>("BudgetSummary").text);

                    for (var i = 0; i < 3; i++) pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countAfterReseed, editor.CaptureAllocationsCallCount);

                    addedRenderer.enabled = false;
                    pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countAfterReseed + 1, editor.CaptureAllocationsCallCount,
                        "Disabling the newly added renderer without Undo must invalidate the poll fingerprint.");
                    StringAssert.Contains("Out of date", root.Q<Label>("BuildResultSummary").text);

                    for (var i = 0; i < 3; i++) pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countAfterReseed + 1, editor.CaptureAllocationsCallCount);
                }
                finally
                {
                    window.Close();
                    Object.DestroyImmediate(mesh);
                }
            });
        }

        [TestCase("UseBarycentricCoordinateInterpolation")]
        [TestCase("EnableSmartLink")]
        [TestCase("VertexLinkDistance")]
        [TestCase("VertexLinkMinNormalDot")]
        [TestCase("VertexLinkColorDistance")]
        [TestCase("VertexLinkUvDistance")]
        public void IdlePollDetectsAllSimplifierOptionChangesAndSkipsSubsequentIdleTicks(string optionName)
        {
            WithInspector((component, inspector) =>
            {
                component.AutoAdjustEnabled = false;
                component.TargetTriangleCount = 26;
                Seed(inspector, 24, x => x);
                var type = inspector.GetType();
                var window = ScriptableObject.CreateInstance<TestWindow>();
                try
                {
                    var root = inspector.CreateInspectorGUI();
                    window.rootVisualElement.Add(root);
                    window.Show();
                    var editor = (MeshiaCascadingAvatarMeshSimplifierEditor)inspector;
                    var sharedRefresh = type.GetMethod("RefreshPanelsWithSharedSnapshot", Inst);
                    var pollTick = type.GetMethod("RefreshInspectorOnPollTick", Inst);

                    sharedRefresh.Invoke(inspector, new object[] { root, null });
                    var countBefore = editor.CaptureAllocationsCallCount;
                    StringAssert.Contains("Within budget", root.Q<Label>("BudgetSummary").text);

                    pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countBefore, editor.CaptureAllocationsCallCount);

                    var beforeOpts = component.Entries[0].Options;
                    var opts = beforeOpts;
                    switch (optionName)
                    {
                        case "UseBarycentricCoordinateInterpolation": opts.UseBarycentricCoordinateInterpolation = !opts.UseBarycentricCoordinateInterpolation; break;
                        case "EnableSmartLink": opts.EnableSmartLink = !opts.EnableSmartLink; break;
                        case "VertexLinkDistance": opts.VertexLinkDistance += 0.005f; break;
                        case "VertexLinkMinNormalDot": opts.VertexLinkMinNormalDot -= 0.1f; break;
                        case "VertexLinkColorDistance": opts.VertexLinkColorDistance += 0.05f; break;
                        case "VertexLinkUvDistance": opts.VertexLinkUvDistance += 0.01f; break;
                        default: Assert.Fail("Unknown option: " + optionName); break;
                    }
                    Assert.AreNotEqual(beforeOpts.GetHashCode(), opts.GetHashCode(),
                        $"MeshSimplifierOptions.GetHashCode() must reflect changes to {optionName}.");
                    component.Entries[0].Options = opts;

                    pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countBefore + 1, editor.CaptureAllocationsCallCount,
                        $"Changing {optionName} by script without Undo must trigger a poll refresh.");
                    StringAssert.Contains("Out of date", root.Q<Label>("BuildResultSummary").text);

                    for (var i = 0; i < 3; i++) pollTick.Invoke(inspector, new object[] { root });
                    Assert.AreEqual(countBefore + 1, editor.CaptureAllocationsCallCount,
                        $"Subsequent idle ticks after {optionName} change must skip CaptureAllocations.");
                }
                finally
                {
                    window.Close();
                }
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ManualAnalysisSessionSkipsOutputKeyArrayAllocationWhenCacheOutputsDisabled(bool cacheOutputs)
        {
            static int CountLiveManualMeshes() => Resources.FindObjectsOfTypeAll<Mesh>().Count(m =>
                m != null && !EditorUtility.IsPersistent(m) && m.name.StartsWith("ManualSessionGrid", StringComparison.Ordinal));
            var liveBefore = CountLiveManualMeshes();

            var avatar = new GameObject("ManualSessionTest", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("Cloth"); meshGo.transform.SetParent(avatar.transform);
            var source = CutMeshPreparationTests.Grid();
            source.name = "ManualSessionGrid";
            var meshFilter = meshGo.AddComponent<MeshFilter>();
            meshFilter.sharedMesh = source;
            meshGo.AddComponent<MeshRenderer>();
            var settings = new GameObject("Settings"); settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = cacheOutputs;
            component.RefreshEntries();
            component.Entries[0].TargetTriangleCount = source.triangles.Length / 3; // full detail to also verify profile recording

            var prevSession = NdmfPlugin.ActiveAnalysisSession;
            FaQemCountProfile recordedProfile = null;
            Mesh generatedOutput = null;
            Action<GameObject, Renderer, Mesh, MeshSimplificationTarget, MeshSimplifierOptions, System.Collections.BitArray, Mesh, FaQemCountProfile, ProtectedVertexSelection, FaQemInputs> onMeasured =
                (_, _, _, _, _, _, simplified, profile, _, _) =>
                {
                    generatedOutput = simplified;
                    recordedProfile = profile;
                };
            try
            {
                using var session = new NdmfPlugin.AnalysisBuildSession(recordFullProfilesForFullDetail: true, cacheOutputs: cacheOutputs);
                NdmfPlugin.ActiveAnalysisSession = session;
                NdmfPlugin.MeshMeasured += onMeasured;
                var context = new nadena.dev.ndmf.BuildContext(avatar, null, false);
                typeof(NdmfPlugin).GetMethod("Simplify", BindingFlags.NonPublic | BindingFlags.Static)!
                    .Invoke(null, new object[] { context });

                Assert.IsNotNull(recordedProfile, "RecordFullProfilesForFullDetail must still record profiles regardless of CacheOutputs.");
                if (!cacheOutputs)
                {
                    Assert.AreEqual(0, session.OutputKeyArrayAllocations,
                        "Manual analysis with CacheOutputs=false must not allocate OutputKey?[] arrays.");
                    Assert.AreEqual(0, session.FullOutputFingerprintCallCount,
                        "Manual analysis with CacheOutputs=false must not compute output cache fingerprints.");
                }
                else
                {
                    Assert.AreEqual(1, session.OutputKeyArrayAllocations);
                    Assert.AreEqual(1, session.FullOutputFingerprintCallCount);
                }
            }
            finally
            {
                NdmfPlugin.MeshMeasured -= onMeasured;
                NdmfPlugin.ActiveAnalysisSession = prevSession;
                var committedMesh = meshFilter != null ? meshFilter.sharedMesh : null;
                Object.DestroyImmediate(avatar);
                if (generatedOutput != null && generatedOutput != source && !EditorUtility.IsPersistent(generatedOutput))
                    Object.DestroyImmediate(generatedOutput);
                if (committedMesh != null && committedMesh != source && committedMesh != generatedOutput && !EditorUtility.IsPersistent(committedMesh))
                    Object.DestroyImmediate(committedMesh);
                Object.DestroyImmediate(source);
            }

            Assert.AreEqual(liveBefore, CountLiveManualMeshes(),
                "ManualAnalysisSession test must destroy the nonpersistent output mesh committed during Simplify.");
        }

        [UnityTest]
        public System.Collections.IEnumerator InPlaceMeshEditsAndReplacementInvalidateMeasurementsWhileLegitimateBuildCutsStayValid()
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            preview.SetWithoutNotify(false);
            var previousDisablePreviewDepth = nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth;
            nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth + 1;
            var locale = LocalizationProvider.CurrentLocale;
            LocalizationProvider.CurrentLocale = "en";

            static int CountLiveInPlaceMeshes() => Resources.FindObjectsOfTypeAll<Mesh>().Count(m =>
                m != null && !EditorUtility.IsPersistent(m) && m.name.StartsWith("InPlaceTestMesh", StringComparison.Ordinal));
            var liveBefore = CountLiveInPlaceMeshes();

            static Mesh MakeTriangleStripMesh(string name, int triCount)
            {
                var verts = new Vector3[triCount * 3];
                var tris = new int[triCount * 3];
                for (var t = 0; t < triCount; t++)
                {
                    var x = t * 2f;
                    verts[t * 3] = new Vector3(x, 0f, 0f);
                    verts[t * 3 + 1] = new Vector3(x + 1f, 0f, 0f);
                    verts[t * 3 + 2] = new Vector3(x, 1f, 0f);
                    tris[t * 3] = t * 3;
                    tris[t * 3 + 1] = t * 3 + 1;
                    tris[t * 3 + 2] = t * 3 + 2;
                }
                var m = new Mesh { name = name, vertices = verts, triangles = tris };
                m.RecalculateNormals();
                m.RecalculateBounds();
                return m;
            }

            static TemplateContainer MakeRowUi(int idx)
            {
                var row = new TemplateContainer { userData = idx };
                row.Add(new IntegerField { name = "OriginalTriangleCountField" });
                row.Add(new TextField { name = "UnknownOriginalTriangleCountField", value = "—" });
                row.Add(new SliderInt(0, 20) { name = "TargetTriangleCountSlider" });
                row.Add(new IntegerField { name = "TargetTriangleCountField" });
                row.Add(new TextField { name = "UnknownOutputField", value = "—" });
                row.Add(new Label { name = "MeasuredOutputHint" });
                return row;
            }

            var avatar = new GameObject("InPlaceEditAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("TargetCloth");
            meshGo.transform.SetParent(avatar.transform);
            var source = MakeTriangleStripMesh("InPlaceTestMesh_Primary", 8);
            var replacement = MakeTriangleStripMesh("InPlaceTestMesh_Replacement", 8);
            var meshFilter = meshGo.AddComponent<MeshFilter>();
            meshFilter.sharedMesh = source;
            var renderer = meshGo.AddComponent<MeshRenderer>();

            var settings = new GameObject("Settings");
            settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.TargetTriangleCount = 10;
            component.RefreshEntries();
            component.Entries[0].TargetTriangleCount = 8;

            var window = ScriptableObject.CreateInstance<TestWindow>();
            UnityEditor.Editor inspector = null;
            Type type = null;
            string analysisKey = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(component);
                type = inspector.GetType();
                analysisKey = (string)type.GetMethod("GetBuildAnalysisResultKey", Stat).Invoke(null, new object[] { component });
                var root = inspector.CreateInspectorGUI();
                window.rootVisualElement.Add(root);
                window.Show();

                var editor = (MeshiaCascadingAvatarMeshSimplifierEditor)inspector;
                var captureMethod = type.GetMethod("CaptureAllocations", Inst);
                var sharedRefresh = type.GetMethod("RefreshPanelsWithSharedSnapshot", Inst);
                var pollTick = type.GetMethod("RefreshInspectorOnPollTick", Inst);
                var refreshRowMethod = type.GetMethod("RefreshAllocationFieldsFromSnapshot", Inst);
                var queueMethod = type.GetMethod("QueueOutputEdit", Inst);
                var pendingIndexField = type.GetField("pendingOutputIndex", Inst);
                var scheduledField = type.GetField("outputEditScheduled", Inst);

                void SeedRevisionCache(Mesh liveUncut, int preparedTriCount)
                {
                    var snap = captureMethod.Invoke(inspector, null);
                    var entrySettings = (string[])snap.GetType().GetField("EntrySettings").GetValue(snap);
                    var refPath = component.Entries[0].RendererObjectReference.referencePath ?? string.Empty;
                    var ownedCutCopy = MakeTriangleStripMesh("InPlaceTestMesh_CutCopy", preparedTriCount);
                    ownedCutCopy.hideFlags = HideFlags.HideAndDontSave;
                    var set = new MeasuredMeshSet
                    {
                        Settings = (string)snap.GetType().GetField("Settings").GetValue(snap),
                        InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                        ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                        EntrySettings = entrySettings,
                        EntryRendererIds = new[] { renderer.GetInstanceID() },
                        EntryRendererPaths = new[] { refPath },
                    };
                    var response = new MeasuredMeshResponse(
                        0, preparedTriCount, component.Entries[0].TargetTriangleCount, Math.Min(preparedTriCount, component.Entries[0].TargetTriangleCount),
                        x => Math.Min(preparedTriCount, x),
                        ownedSource: ownedCutCopy,
                        evaluateAsync: x => Task.FromResult(Math.Min(preparedTriCount, x)),
                        cutPrepared: true,
                        rendererInstanceId: renderer.GetInstanceID(),
                        sourceMeshInstanceId: liveUncut.GetInstanceID(),
                        rendererReferencePath: refPath,
                        sourceMeshRevision: SourceMeshRevision.Capture(liveUncut),
                        sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(liveUncut));
                    set.Meshes[0] = response;
                    set.ByRendererId[renderer.GetInstanceID()] = (response, entrySettings[0]);
                    ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                    type.GetField("measuredMeshes", Inst).SetValue(inspector, set);

                    snap.GetType().GetField("Outputs").SetValue(snap, new[] { Math.Min(preparedTriCount, component.Entries[0].TargetTriangleCount) });
                    var revision = (int)type.GetProperty("CurrentAnalysisRevision", Stat).GetValue(null);
                    var result = Activator.CreateInstance(type.GetNestedType("BuildAnalysisResult", BindingFlags.NonPublic),
                        Inst, null, new[] { (object)preparedTriCount, preparedTriCount, revision, null, snap }, null);
                    type.GetMethod("StoreBuildAnalysisResult", Stat).Invoke(null, new object[] { component, result });
                    sharedRefresh.Invoke(inspector, new object[] { root, null });
                }

                // 1. Move a vertex in place (same 8 triangles) + EditorUtility.SetDirty(source):
                //    poll must detect it, build must be stale, and row editing must disable.
                SeedRevisionCache(source, 8);
                StringAssert.Contains("Within budget", root.Q<Label>("BudgetSummary").text);
                var countBeforeMove = editor.CaptureAllocationsCallCount;

                var verts = source.vertices;
                verts[0] += new Vector3(0.01f, 0.02f, 0.03f);
                source.vertices = verts;
                EditorUtility.SetDirty(source);

                pollTick.Invoke(inspector, new object[] { root });
                Assert.AreEqual(countBeforeMove + 1, editor.CaptureAllocationsCallCount,
                    "In-place vertex move + SetDirty must invalidate the quick poll fingerprint.");
                StringAssert.Contains("Out of date", root.Q<Label>("BuildResultSummary").text);

                var rowAfterMove = MakeRowUi(0);
                refreshRowMethod.Invoke(inspector, new object[] { rowAfterMove, captureMethod.Invoke(inspector, null) });
                Assert.IsFalse(rowAfterMove.Q<SliderInt>("TargetTriangleCountSlider").enabledSelf,
                    "Stale in-place edited mesh must disable row slider editing.");
                Assert.AreEqual("?", rowAfterMove.Q<Label>("MeasuredOutputHint").text);
                StringAssert.Contains("out of date", rowAfterMove.Q<Label>("MeasuredOutputHint").tooltip);

                // 2. Reduce the same mesh in place from 8 triangles to 2 + EditorUtility.SetDirty(source):
                //    row must show 2 for input and slider max, disable editing, and mark out of date.
                SeedRevisionCache(source, 8);
                var reducedVerts = new Vector3[6];
                var reducedTris = new[] { 0, 1, 2, 3, 4, 5 };
                Array.Copy(source.vertices, reducedVerts, 6);
                source.triangles = reducedTris;
                source.vertices = reducedVerts;
                source.RecalculateNormals();
                source.RecalculateBounds();
                EditorUtility.SetDirty(source);

                pollTick.Invoke(inspector, new object[] { root });
                StringAssert.Contains("Out of date", root.Q<Label>("BuildResultSummary").text);

                var rowAfterReduce = MakeRowUi(0);
                refreshRowMethod.Invoke(inspector, new object[] { rowAfterReduce, captureMethod.Invoke(inspector, null) });
                Assert.AreEqual(2, rowAfterReduce.Q<IntegerField>("OriginalTriangleCountField").value,
                    "In-place topology reduction must update input triangle count to live 2, not stale 8.");
                Assert.AreEqual(2, rowAfterReduce.Q<SliderInt>("TargetTriangleCountSlider").highValue);
                Assert.IsFalse(rowAfterReduce.Q<SliderInt>("TargetTriangleCountSlider").enabledSelf);
                Assert.IsFalse(rowAfterReduce.Q<IntegerField>("TargetTriangleCountField").enabledSelf);
                Assert.AreEqual("?", rowAfterReduce.Q<Label>("MeasuredOutputHint").text);

                // 3. Queue target 4 on an 8-triangle mesh, then move a vertex before dispatch
                //    BOTH with SetDirty AND without SetDirty/RecalculateBounds (content fingerprint check).
                var freshSource = MakeTriangleStripMesh("InPlaceTestMesh_QueueMove", 8);
                try
                {
                    meshFilter.sharedMesh = freshSource;
                    foreach (var callSetDirty in new[] { true, false })
                    {
                        component.Entries[0].TargetTriangleCount = 8;
                        SeedRevisionCache(freshSource, 8);
                        queueMethod.Invoke(inspector, new object[] { root, 0, 4 });
                        Assert.AreEqual(0, (int)pendingIndexField.GetValue(inspector));

                        // Move an interior vertex (keeps bounds unchanged when !callSetDirty, testing exact fingerprint guard).
                        var mv = freshSource.vertices;
                        mv[3] += new Vector3(0.05f, 0.05f, 0f);
                        freshSource.vertices = mv;
                        if (callSetDirty) EditorUtility.SetDirty(freshSource);

                        var deadline = EditorApplication.timeSinceStartup + 2.0;
                        while (((int)pendingIndexField.GetValue(inspector) >= 0 || (bool)scheduledField.GetValue(inspector)) &&
                               EditorApplication.timeSinceStartup < deadline)
                        {
                            window.Repaint();
                            yield return null;
                        }
                        yield return null;

                        Assert.AreEqual(-1, (int)pendingIndexField.GetValue(inspector));
                        Assert.AreEqual(8, component.Entries[0].TargetTriangleCount,
                            $"Queued edit must cancel when vertex moved in place (callSetDirty={callSetDirty}).");
                    }

                    // 4. Queue target 4, then replace mesh object before dispatch -> cancelled, stays at 8.
                    component.Entries[0].TargetTriangleCount = 8;
                    SeedRevisionCache(freshSource, 8);
                    queueMethod.Invoke(inspector, new object[] { root, 0, 4 });
                    meshFilter.sharedMesh = replacement;

                    var replaceDeadline = EditorApplication.timeSinceStartup + 2.0;
                    while (((int)pendingIndexField.GetValue(inspector) >= 0 || (bool)scheduledField.GetValue(inspector)) &&
                           EditorApplication.timeSinceStartup < replaceDeadline)
                    {
                        window.Repaint();
                        yield return null;
                    }
                    yield return null;

                    Assert.AreEqual(-1, (int)pendingIndexField.GetValue(inspector));
                    Assert.AreEqual(8, component.Entries[0].TargetTriangleCount,
                        "Queued edit must cancel when a different Mesh object is assigned.");

                    // 5. Legitimate build cut: uncut scene mesh has 8 triangles, build cut copy has 4 triangles.
                    //    Because uncut source did not change, measurement remains valid and editable with cut max = 4.
                    component.Entries[0].TargetTriangleCount = 4;
                    SeedRevisionCache(replacement, preparedTriCount: 4);
                    var cutRow = MakeRowUi(0);
                    refreshRowMethod.Invoke(inspector, new object[] { cutRow, captureMethod.Invoke(inspector, null) });
                    Assert.AreEqual(4, cutRow.Q<IntegerField>("OriginalTriangleCountField").value,
                        "Legitimate build cuts must preserve the cut-prepared triangle count.");
                    Assert.AreEqual(4, cutRow.Q<SliderInt>("TargetTriangleCountSlider").highValue);
                    Assert.AreEqual(4, cutRow.Q<IntegerField>("TargetTriangleCountField").value);
                    Assert.IsTrue(cutRow.Q<SliderInt>("TargetTriangleCountSlider").enabledSelf,
                        "Legitimate build cuts must stay editable when uncut source is unchanged.");
                }
                finally
                {
                    Object.DestroyImmediate(freshSource);
                }
            }
            finally
            {
                if (type != null && !string.IsNullOrEmpty(analysisKey))
                {
                    ((System.Collections.IDictionary)type.GetField("BuildAnalysisCache", Stat).GetValue(null)).Remove(analysisKey);
                    SessionState.EraseString(analysisKey);
                }
                window.Close();
                if (component != null) Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(replacement);
                nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth;
                LocalizationProvider.CurrentLocale = locale;
                preview.SetWithoutNotify(previewEnabled);
            }

            Assert.AreEqual(liveBefore, CountLiveInPlaceMeshes(),
                "In-place mesh edit test must clean up all temporary meshes.");
        }

        [UnityTest]
        public System.Collections.IEnumerator StaleLivePreviewRejectsInPlaceSourceEditUntilFreshNodeArrives()
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            preview.SetWithoutNotify(true);
            var locale = LocalizationProvider.CurrentLocale;
            LocalizationProvider.CurrentLocale = "en";
            var previousDisablePreviewDepth = nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth;
            nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth + 1;

            static int CountLivePreviewMeshes()
                => Resources.FindObjectsOfTypeAll<Mesh>().Count(m => m != null && m.name.StartsWith("StalePreviewTestMesh_", StringComparison.Ordinal));
            var liveBefore = CountLivePreviewMeshes();

            static TemplateContainer MakeRowUi(int idx)
            {
                var row = new TemplateContainer { userData = idx };
                row.Add(new IntegerField { name = "OriginalTriangleCountField" });
                row.Add(new TextField { name = "UnknownOriginalTriangleCountField", value = "—" });
                row.Add(new SliderInt(0, 400) { name = "TargetTriangleCountSlider" });
                row.Add(new IntegerField { name = "TargetTriangleCountField" });
                row.Add(new TextField { name = "UnknownOutputField", value = "—" });
                row.Add(new Label { name = "MeasuredOutputHint" });
                return row;
            }

            var avatar = new GameObject("StalePreviewAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("TargetCloth");
            meshGo.transform.SetParent(avatar.transform);
            var source = CutMeshPreparationTests.Grid();
            source.name = "StalePreviewTestMesh_Source";
            var meshFilter = meshGo.AddComponent<MeshFilter>();
            meshFilter.sharedMesh = source;
            Renderer renderer = meshGo.AddComponent<MeshRenderer>();

            var proxyGo = new GameObject("TargetClothProxy");
            var proxyFilter = proxyGo.AddComponent<MeshFilter>();
            var staleProxyMesh = Object.Instantiate(source);
            staleProxyMesh.name = "StalePreviewTestMesh_ProxyInitial";
            proxyFilter.sharedMesh = staleProxyMesh;
            Renderer proxyRenderer = proxyGo.AddComponent<MeshRenderer>();

            var settings = new GameObject("Settings");
            settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.TargetTriangleCount = 400;
            component.RefreshEntries();
            Assert.IsTrue(component.Entries[0].Enabled);
            component.Entries[0].TargetTriangleCount = 120;

            var window = ScriptableObject.CreateInstance<TestWindow>();
            UnityEditor.Editor inspector = null;
            var nodes = new System.Collections.Generic.List<nadena.dev.ndmf.preview.IRenderFilterNode>();
            Mesh freshProxyMesh = null;
            Mesh silentSource = null;
            Mesh silentProxy = null;
            Mesh cutOrig = null;
            Mesh cutProxy = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(component);
                var type = inspector.GetType();
                var root = inspector.CreateInspectorGUI();
                window.rootVisualElement.Add(root);
                window.Show();

                var captureMethod = type.GetMethod("CaptureAllocations", Inst);
                var refreshRowMethod = type.GetMethod("RefreshAllocationFieldsFromSnapshot", Inst);
                var queueMethod = type.GetMethod("QueueOutputEdit", Inst);
                var applyMethod = type.GetMethod("ApplyOutputEditAsync", Inst);
                var cancelMethod = type.GetMethod("CancelPendingOutputEdit", Inst);
                var serialField = type.GetField("outputEditSerial", Inst);

                var filter = new Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview();
                var group = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.CreateRenderGroup(renderer, component, 0);

                // 1. Instantiate a live preview node for the 338-triangle mesh.
                var initTask = ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                    group, new[] { (renderer, proxyRenderer) }, new nadena.dev.ndmf.preview.ComputeContext("StalePreviewInitial"));
                while (!initTask.IsCompleted) yield return null;
                var node = initTask.GetAwaiter().GetResult();
                nodes.Add(node);
                node.OnFrameGroup();

                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out var initialResp, verifyContentFingerprint: true));
                Assert.AreEqual(338, initialResp.SourceCount);
                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(renderer, out var initialCounts));
                Assert.AreEqual(338, initialCounts.proxy);

                var initialRow = MakeRowUi(0);
                refreshRowMethod.Invoke(inspector, new object[] { initialRow, captureMethod.Invoke(inspector, null) });
                Assert.AreEqual(338, initialRow.Q<IntegerField>("OriginalTriangleCountField").value);
                Assert.IsTrue(initialRow.Q<SliderInt>("TargetTriangleCountSlider").enabledSelf);

                // 2. Replace source.triangles in place (338 -> 2 triangles) + SetDirty while keeping the old preview node alive.
                source.triangles = source.triangles.Take(6).ToArray();
                EditorUtility.SetDirty(source);

                Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out _, verifyContentFingerprint: true),
                    "Live preview slider measurement must become unusable immediately after an in-place source edit.");
                Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(renderer, out _),
                    "TriangleCountCache must reject and clear stale counts after an in-place source edit.");
                Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache.ContainsKey(renderer),
                    "Stale TriangleCountCache entry must be removed upon detection.");

                var staleRow = MakeRowUi(0);
                refreshRowMethod.Invoke(inspector, new object[] { staleRow, captureMethod.Invoke(inspector, null) });
                Assert.AreEqual(2, staleRow.Q<IntegerField>("OriginalTriangleCountField").value,
                    "Row input count must reflect live 2 triangles, not stale 338.");
                Assert.AreEqual(2, staleRow.Q<SliderInt>("TargetTriangleCountSlider").highValue);
                Assert.IsFalse(staleRow.Q<SliderInt>("TargetTriangleCountSlider").enabledSelf,
                    "Stale live preview row must disable editing until a fresh preview node arrives.");
                Assert.AreEqual(DisplayStyle.None, staleRow.Q<IntegerField>("TargetTriangleCountField").style.display.value);
                Assert.AreEqual(DisplayStyle.Flex, staleRow.Q<TextField>("UnknownOutputField").style.display.value);

                // Queue 100 while holding the old node; TargetTriangleCount must remain 120 (not overwritten using stale curve).
                queueMethod.Invoke(inspector, new object[] { root, 0, 100 });
                var waitUntil = EditorApplication.timeSinceStartup + 0.12;
                while (EditorApplication.timeSinceStartup < waitUntil)
                {
                    window.Repaint();
                    yield return null;
                }
                var staleSerial = (int)serialField.GetValue(inspector);
                var staleApplyTask = (Task)applyMethod.Invoke(inspector, new object[] { root, 0, 100, staleSerial });
                while (!staleApplyTask.IsCompleted) yield return null;
                staleApplyTask.GetAwaiter().GetResult();
                Assert.AreEqual(120, component.Entries[0].TargetTriangleCount,
                    "Stale live preview node must not invert or overwrite TargetTriangleCount.");

                // 3. Refresh with a fresh preview node (even with changes == 0) -> Prepared rebuilds and editing is restored.
                cancelMethod.Invoke(inspector, null);
                freshProxyMesh = Object.Instantiate(source);
                freshProxyMesh.name = "StalePreviewTestMesh_ProxyFresh";
                proxyFilter.sharedMesh = freshProxyMesh;
                var refreshTask = node.Refresh(new[] { (renderer, proxyRenderer) }, new nadena.dev.ndmf.preview.ComputeContext("StalePreviewFresh"), 0);
                while (!refreshTask.IsCompleted) yield return null;
                var freshNode = refreshTask.GetAwaiter().GetResult();
                nodes.Add(freshNode);
                freshNode.OnFrameGroup();
                node.Dispose();
                node = freshNode;

                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out var freshResp, verifyContentFingerprint: true),
                    "Fresh preview node must restore slider measurement for the edited mesh.");
                Assert.AreEqual(2, freshResp.SourceCount);
                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(renderer, out var freshCounts));
                Assert.AreEqual(2, freshCounts.proxy);

                // 4. Silent vertex mutation WITHOUT SetDirty/RecalculateBounds must still be caught by preview fingerprint check.
                silentSource = CutMeshPreparationTests.Grid();
                silentSource.name = "StalePreviewTestMesh_SilentSource";
                silentSource.RecalculateBounds();
                EditorUtility.ClearDirty(silentSource);
                silentProxy = Object.Instantiate(silentSource);
                silentProxy.name = "StalePreviewTestMesh_SilentProxy";
                meshFilter.sharedMesh = silentSource;
                proxyFilter.sharedMesh = silentProxy;
                component.Entries[0].TargetTriangleCount = 120;

                var silentInitTask = ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                    group, new[] { (renderer, proxyRenderer) }, new nadena.dev.ndmf.preview.ComputeContext("StalePreviewSilent"));
                while (!silentInitTask.IsCompleted) yield return null;
                var silentNode = silentInitTask.GetAwaiter().GetResult();
                nodes.Add(silentNode);
                silentNode.OnFrameGroup();
                node.Dispose();
                node = silentNode;

                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out _, verifyContentFingerprint: true));
                var silentRevBefore = SourceMeshRevision.Capture(silentSource);
                var silentVerts = silentSource.vertices;
                silentVerts[7 * 14 + 7] += new Vector3(0.01f, 0.01f, 0f);
                silentSource.vertices = silentVerts;
                EditorUtility.ClearDirty(silentSource);
                Assert.AreEqual(silentRevBefore, SourceMeshRevision.Capture(silentSource),
                    "Silent interior vertex edit without SetDirty must keep SourceMeshRevision unchanged.");

                Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out _, verifyContentFingerprint: true),
                    "Preview fingerprint check must catch silent in-place vertex edits without SetDirty.");
                Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache.ContainsKey(renderer));

                // 5. Valid upstream proxy cut: uncut original mesh stays at 338 while proxy has 150 cut triangles.
                //    Measurement must stay valid and report the proxy's cut-prepared triangle count (150).
                cutOrig = CutMeshPreparationTests.Grid();
                cutOrig.name = "StalePreviewTestMesh_CutOrig";
                cutProxy = Object.Instantiate(cutOrig);
                cutProxy.name = "StalePreviewTestMesh_CutProxy";
                cutProxy.triangles = cutProxy.triangles.Take(150 * 3).ToArray();
                meshFilter.sharedMesh = cutOrig;
                proxyFilter.sharedMesh = cutProxy;
                component.Entries[0].TargetTriangleCount = 100;

                var cutInitTask = ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                    group, new[] { (renderer, proxyRenderer) }, new nadena.dev.ndmf.preview.ComputeContext("StalePreviewCut"));
                while (!cutInitTask.IsCompleted) yield return null;
                var cutNode = cutInitTask.GetAwaiter().GetResult();
                nodes.Add(cutNode);
                cutNode.OnFrameGroup();
                node.Dispose();
                node = cutNode;

                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out var cutResp, verifyContentFingerprint: true),
                    "Valid upstream proxy cuts must remain editable when the uncut original mesh has not changed.");
                Assert.AreEqual(150, cutResp.SourceCount);
                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetCurrentTriangleCount(renderer, out var cutCounts));
                Assert.AreEqual(150, cutCounts.proxy);

                var cutRow = MakeRowUi(0);
                refreshRowMethod.Invoke(inspector, new object[] { cutRow, captureMethod.Invoke(inspector, null) });
                Assert.AreEqual(150, cutRow.Q<IntegerField>("OriginalTriangleCountField").value);
                Assert.AreEqual(150, cutRow.Q<SliderInt>("TargetTriangleCountSlider").highValue);
                Assert.IsTrue(cutRow.Q<SliderInt>("TargetTriangleCountSlider").enabledSelf);
            }
            finally
            {
                foreach (var n in nodes) n.Dispose();
                Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.InvalidateTriangleCount(renderer);
                window.Close();
                if (component != null) Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(proxyGo);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(staleProxyMesh);
                if (freshProxyMesh != null) Object.DestroyImmediate(freshProxyMesh);
                if (silentSource != null) Object.DestroyImmediate(silentSource);
                if (silentProxy != null) Object.DestroyImmediate(silentProxy);
                if (cutOrig != null) Object.DestroyImmediate(cutOrig);
                if (cutProxy != null) Object.DestroyImmediate(cutProxy);
                nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth;
                LocalizationProvider.CurrentLocale = locale;
                preview.SetWithoutNotify(previewEnabled);
            }

            Assert.AreEqual(liveBefore, CountLivePreviewMeshes(),
                "Stale live preview test must clean up all temporary meshes.");
        }

        [UnityTest]
        public System.Collections.IEnumerator SliderEditDeduplicatesGeometryFingerprintsAcrossSyncAndAsyncSearches()
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            preview.SetWithoutNotify(false);
            var locale = LocalizationProvider.CurrentLocale;
            LocalizationProvider.CurrentLocale = "en";
            var previousDisablePreviewDepth = nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth;
            nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth + 1;

            static int CountLiveDedupMeshes()
                => Resources.FindObjectsOfTypeAll<Mesh>().Count(m => m != null && m.name.StartsWith("FingerprintDedupTestMesh_", StringComparison.Ordinal));
            var liveBefore = CountLiveDedupMeshes();

            var avatar = new GameObject("FingerprintDedupAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("LargeMesh");
            meshGo.transform.SetParent(avatar.transform);
            var source = CutMeshPreparationTests.Grid();
            source.name = "FingerprintDedupTestMesh_Source";
            var meshFilter = meshGo.AddComponent<MeshFilter>();
            meshFilter.sharedMesh = source;
            var renderer = meshGo.AddComponent<MeshRenderer>();

            var settings = new GameObject("Settings");
            settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.TargetTriangleCount = 400;
            component.RefreshEntries();
            component.Entries[0].TargetTriangleCount = 200;

            var window = ScriptableObject.CreateInstance<TestWindow>();
            UnityEditor.Editor inspector = null;
            Type type = null;
            string analysisKey = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(component);
                type = inspector.GetType();
                analysisKey = (string)type.GetMethod("GetBuildAnalysisResultKey", Stat).Invoke(null, new object[] { component });
                var root = inspector.CreateInspectorGUI();
                window.rootVisualElement.Add(root);
                window.Show();

                var captureMethod = type.GetMethod("CaptureAllocations", Inst);
                var queueMethod = type.GetMethod("QueueOutputEdit", Inst);
                var applyMethod = type.GetMethod("ApplyOutputEditAsync", Inst);
                var cancelMethod = type.GetMethod("CancelPendingOutputEdit", Inst);
                var serialField = type.GetField("outputEditSerial", Inst);
                var pendingIndexField = type.GetField("pendingOutputIndex", Inst);
                var estimateRunningField = type.GetField("estimateRunning", Inst);

                void SeedCustomResponse(Func<int, int> syncEval, Func<int, Task<int>> asyncEval)
                {
                    Undo.FlushUndoRecordObjects();
                    var snap = captureMethod.Invoke(inspector, null);
                    var entrySettings = (string[])snap.GetType().GetField("EntrySettings").GetValue(snap);
                    var refPath = component.Entries[0].RendererObjectReference.referencePath ?? string.Empty;
                    var sourceCount = source.triangles.Length / 3;
                    var requested = component.Entries[0].TargetTriangleCount;
                    var set = new MeasuredMeshSet
                    {
                        Settings = (string)snap.GetType().GetField("Settings").GetValue(snap),
                        InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                        ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                        EntrySettings = entrySettings,
                        EntryRendererIds = new[] { renderer.GetInstanceID() },
                        EntryRendererPaths = new[] { refPath },
                    };
                    var response = new MeasuredMeshResponse(
                        0, sourceCount, requested, requested,
                        syncEval,
                        ownedSource: null,
                        evaluateAsync: asyncEval,
                        cutPrepared: false,
                        rendererInstanceId: renderer.GetInstanceID(),
                        sourceMeshInstanceId: source.GetInstanceID(),
                        rendererReferencePath: refPath,
                        sourceMeshRevision: SourceMeshRevision.Capture(source),
                        sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(source));
                    set.Meshes[0] = response;
                    set.ByRendererId[renderer.GetInstanceID()] = (response, entrySettings[0]);
                    ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                    type.GetField("measuredMeshes", Inst).SetValue(inspector, set);

                    snap.GetType().GetField("Outputs").SetValue(snap, new[] { requested });
                    var revision = (int)type.GetProperty("CurrentAnalysisRevision", Stat).GetValue(null);
                    var result = Activator.CreateInstance(type.GetNestedType("BuildAnalysisResult", BindingFlags.NonPublic),
                        Inst, null, new[] { (object)requested, requested, revision, null, snap }, null);
                    type.GetMethod("StoreBuildAnalysisResult", Stat).Invoke(null, new object[] { component, result });
                }

                // 1. QueueOutputEdit hashes geometry once, and ScheduleOutputEdit retries while estimateRunning == true hash 0 times.
                SeedCustomResponse(_ => 200, _ => Task.FromResult(200));
                SourceMeshRevision.ContentFingerprintCallCount = 0;
                queueMethod.Invoke(inspector, new object[] { root, 0, 100 });
                Assert.AreEqual(1, SourceMeshRevision.ContentFingerprintCallCount,
                    "QueueOutputEdit must compute the geometry fingerprint at most once.");

                estimateRunningField.SetValue(inspector, true);
                SourceMeshRevision.ContentFingerprintCallCount = 0;
                var retryUntil = EditorApplication.timeSinceStartup + 0.12;
                while (EditorApplication.timeSinceStartup < retryUntil)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.AreEqual(0, SourceMeshRevision.ContentFingerprintCallCount,
                    "ScheduleOutputEdit retries while estimateRunning is true must not re-hash geometry.");
                Assert.AreEqual(0, (int)pendingIndexField.GetValue(inspector));
                estimateRunningField.SetValue(inspector, false);
                cancelMethod.Invoke(inspector, null);

                // 2. Synchronous 8-trial plateau search hashes geometry once total (not per trial).
                var syncTrials = 0;
                SeedCustomResponse(_ => 200, _ => { syncTrials++; return Task.FromResult(200); });
                var syncSerial = (int)serialField.GetValue(inspector);
                SourceMeshRevision.ContentFingerprintCallCount = 0;
                var syncTask = (Task)applyMethod.Invoke(inspector, new object[] { root, 0, 100, syncSerial });
                while (!syncTask.IsCompleted) yield return null;
                syncTask.GetAwaiter().GetResult();
                Assert.AreEqual(8, syncTrials, "Expected all 8 plateau binary-search trials to run.");
                Assert.AreEqual(1, SourceMeshRevision.ContentFingerprintCallCount,
                    "Synchronous multi-trial search must reuse a single geometry fingerprint.");

                // 3a. Genuine multi-trial async search on unchanged mesh hashes twice total (entry + pre-commit).
                var tcs1 = new TaskCompletionSource<int>();
                var tcs2 = new TaskCompletionSource<int>();
                SeedCustomResponse(x => x, x => x == 100 ? tcs1.Task : x == 50 ? tcs2.Task : Task.FromResult(x));
                var asyncSerial = (int)serialField.GetValue(inspector);
                SourceMeshRevision.ContentFingerprintCallCount = 0;
                var asyncTask = (Task)applyMethod.Invoke(inspector, new object[] { root, 0, 100, asyncSerial });
                Assert.IsFalse(asyncTask.IsCompleted, "Search must suspend while waiting for first async trial.");
                Assert.AreEqual(1, SourceMeshRevision.ContentFingerprintCallCount,
                    "Async search entry must compute one geometry fingerprint.");

                tcs1.SetResult(150);
                yield return null;
                Assert.IsFalse(asyncTask.IsCompleted, "Search must suspend while waiting for second async trial.");
                Assert.AreEqual(1, SourceMeshRevision.ContentFingerprintCallCount,
                    "Intermediate async trials must use O(1) checks without re-hashing geometry.");

                tcs2.SetResult(100);
                while (!asyncTask.IsCompleted) yield return null;
                asyncTask.GetAwaiter().GetResult();
                Assert.AreEqual(2, SourceMeshRevision.ContentFingerprintCallCount,
                    "Async search must hash once on entry and once before commit.");
                Assert.AreEqual(50, component.Entries[0].TargetTriangleCount,
                    "Unchanged mesh must commit the matched async search target.");

                // 3b. Silent in-place vertex mutation (no SetDirty, no RecalculateBounds) during async wait is caught pre-commit.
                component.Entries[0].TargetTriangleCount = 200;
                source.RecalculateBounds();
                EditorUtility.ClearDirty(source);
                var tcsMut = new TaskCompletionSource<int>();
                SeedCustomResponse(x => x, x => x == 100 ? tcsMut.Task : Task.FromResult(x));
                var mutSerial = (int)serialField.GetValue(inspector);
                SourceMeshRevision.ContentFingerprintCallCount = 0;
                var mutTask = (Task)applyMethod.Invoke(inspector, new object[] { root, 0, 100, mutSerial });
                Assert.IsFalse(mutTask.IsCompleted);
                Assert.AreEqual(1, SourceMeshRevision.ContentFingerprintCallCount);

                var mutRevBefore = SourceMeshRevision.Capture(source);
                var verts = source.vertices;
                verts[7 * 14 + 7] += new Vector3(0.02f, 0.02f, 0f);
                source.vertices = verts;
                EditorUtility.ClearDirty(source);
                Assert.AreEqual(mutRevBefore, SourceMeshRevision.Capture(source),
                    "Silent interior vertex edit without SetDirty must keep SourceMeshRevision unchanged.");

                tcsMut.SetResult(100);
                while (!mutTask.IsCompleted) yield return null;
                mutTask.GetAwaiter().GetResult();
                Assert.AreEqual(2, SourceMeshRevision.ContentFingerprintCallCount,
                    "Async commit must compute one final fingerprint to verify unchanged geometry.");
                Assert.AreEqual(200, component.Entries[0].TargetTriangleCount,
                    "Silent in-place vertex mutation during async search must cancel before committing.");
            }
            finally
            {
                if (type != null && !string.IsNullOrEmpty(analysisKey))
                {
                    ((System.Collections.IDictionary)type.GetField("BuildAnalysisCache", Stat).GetValue(null)).Remove(analysisKey);
                    SessionState.EraseString(analysisKey);
                }
                window.Close();
                if (component != null) Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(source);
                nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth;
                LocalizationProvider.CurrentLocale = locale;
                preview.SetWithoutNotify(previewEnabled);
            }

            Assert.AreEqual(liveBefore, CountLiveDedupMeshes(),
                "Fingerprint deduplication test must clean up all temporary meshes.");
        }

        [UnityTest]
        public System.Collections.IEnumerator PreviewRefreshRebuildsOnSilentEditAndStrictEvictionRespectsOwnership()
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            preview.SetWithoutNotify(true);
            var previousDisablePreviewDepth = nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth;
            nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth + 1;

            static int CountLiveTestMeshes()
                => Resources.FindObjectsOfTypeAll<Mesh>().Count(m => m != null && m.name.StartsWith("AstraPreviewTestMesh_", StringComparison.Ordinal));
            var liveBefore = CountLiveTestMeshes();

            var avatar = new GameObject("AstraPreviewAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGoA = new GameObject("MeshA");
            meshGoA.transform.SetParent(avatar.transform);
            var sourceA = CutMeshPreparationTests.Grid();
            sourceA.name = "AstraPreviewTestMesh_SourceA";
            sourceA.RecalculateBounds();
            EditorUtility.ClearDirty(sourceA);
            var filterA = meshGoA.AddComponent<MeshFilter>();
            filterA.sharedMesh = sourceA;
            Renderer rendererA = meshGoA.AddComponent<MeshRenderer>();

            var meshGoB = new GameObject("MeshB");
            meshGoB.transform.SetParent(avatar.transform);
            var sourceB = CutMeshPreparationTests.Grid();
            sourceB.name = "AstraPreviewTestMesh_SourceB";
            sourceB.RecalculateBounds();
            EditorUtility.ClearDirty(sourceB);
            var filterB = meshGoB.AddComponent<MeshFilter>();
            filterB.sharedMesh = sourceB;
            Renderer rendererB = meshGoB.AddComponent<MeshRenderer>();

            var proxyGoA = new GameObject("ProxyA");
            var proxyFilterA = proxyGoA.AddComponent<MeshFilter>();
            var proxyMeshA = Object.Instantiate(sourceA);
            proxyMeshA.name = "AstraPreviewTestMesh_ProxyA";
            proxyFilterA.sharedMesh = proxyMeshA;
            Renderer proxyRendererA = proxyGoA.AddComponent<MeshRenderer>();

            var settings = new GameObject("Settings");
            settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.TargetTriangleCount = 800;
            component.RefreshEntries();
            component.Entries[0].TargetTriangleCount = 120;
            component.Entries[1].TargetTriangleCount = 120;

            var nodes = new System.Collections.Generic.List<nadena.dev.ndmf.preview.IRenderFilterNode>();
            try
            {
                var filter = new Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview();
                var groupA = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.CreateRenderGroup(rendererA, component, 0);
                var groupB = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.CreateRenderGroup(rendererB, component, 1);

                // 1. S1-1: Silent interior vertex edit on sourceA followed by Refresh(changes == 0) must NOT reuse stale Prepared/Output.
                var initATask = ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                    groupA, new[] { (rendererA, rendererA) }, new nadena.dev.ndmf.preview.ComputeContext("AstraS1_1_Init"));
                while (!initATask.IsCompleted) yield return null;
                var nodeA1 = initATask.GetAwaiter().GetResult();
                nodes.Add(nodeA1);
                nodeA1.OnFrameGroup();
                var fpBefore = SourceMeshRevision.ComputeContentFingerprint(sourceA);
                var revBefore = SourceMeshRevision.Capture(sourceA);

                var vertsA = sourceA.vertices;
                vertsA[7 * 14 + 7] += new Vector3(0.015f, 0.015f, 0f);
                sourceA.vertices = vertsA;
                EditorUtility.ClearDirty(sourceA);
                Assert.AreEqual(revBefore, SourceMeshRevision.Capture(sourceA), "Silent edit must leave lightweight SourceMeshRevision unchanged.");
                var fpAfter = SourceMeshRevision.ComputeContentFingerprint(sourceA);
                Assert.AreNotEqual(fpBefore, fpAfter);

                var refreshATask = nodeA1.Refresh(new[] { (rendererA, rendererA) }, new nadena.dev.ndmf.preview.ComputeContext("AstraS1_1_Refresh"), 0);
                while (!refreshATask.IsCompleted) yield return null;
                var nodeA2 = refreshATask.GetAwaiter().GetResult();
                nodes.Add(nodeA2);
                Assert.AreEqual(1, (int)nodeA2.GetType().GetField("RecomputedMeshes", Inst).GetValue(nodeA2),
                    "Refresh with changes == 0 must rebuild Prepared and recompute mesh when content fingerprint changed.");
                Assert.AreNotSame(
                    nodeA1.GetType().GetField("Inputs", Inst).GetValue(nodeA1),
                    nodeA2.GetType().GetField("Inputs", Inst).GetValue(nodeA2),
                    "Refresh must not retain stale Prepared inputs after a silent edit.");
                nodeA2.OnFrameGroup();
                nodeA1.Dispose();
                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out var freshRespA, verifyContentFingerprint: true));
                Assert.AreEqual(fpAfter, freshRespA.SourceFingerprint);

                // 2. S1-2: Strict fingerprint mismatch must evict and dispose stale SliderMeasurement so default lookup cannot resurrect it.
                vertsA = sourceA.vertices;
                vertsA[6 * 14 + 6] += new Vector3(0.015f, -0.015f, 0f);
                sourceA.vertices = vertsA;
                EditorUtility.ClearDirty(sourceA);
                Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out _, verifyContentFingerprint: true));
                Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out _),
                    "Default lookup must not resurrect a SliderMeasurement after strict fingerprint verification rejected it.");

                // 3. S1-3: Mutating proxyMesh in place before OnFrameGroup must suppress publishing stale proxy counts and slider measurements.
                var proxyTask = ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                    groupA, new[] { (rendererA, proxyRendererA) }, new nadena.dev.ndmf.preview.ComputeContext("AstraS1_3_Proxy"));
                while (!proxyTask.IsCompleted) yield return null;
                var proxyNode = proxyTask.GetAwaiter().GetResult();
                nodes.Add(proxyNode);
                Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.InvalidateTriangleCount(rendererA);

                proxyMeshA.triangles = proxyMeshA.triangles.Take(6).ToArray();
                EditorUtility.SetDirty(proxyMeshA);
                proxyNode.OnFrameGroup();
                Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache.ContainsKey(rendererA),
                    "OnFrameGroup must not publish TriangleCountCache when the proxy mesh mutated before publication.");
                Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out _),
                    "OnFrameGroup must not publish SliderMeasurement when the proxy mesh mutated before publication.");

                // 4. S1-4: Reordering entries and looking up stale measurement at index 0 must NOT evict rendererB's valid TriangleCountCache.
                var freshATask = ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                    groupA, new[] { (rendererA, rendererA) }, new nadena.dev.ndmf.preview.ComputeContext("AstraS1_4_A"));
                while (!freshATask.IsCompleted) yield return null;
                var freshNodeA = freshATask.GetAwaiter().GetResult();
                nodes.Add(freshNodeA);
                freshNodeA.OnFrameGroup();

                var freshBTask = ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                    groupB, new[] { (rendererB, rendererB) }, new nadena.dev.ndmf.preview.ComputeContext("AstraS1_4_B"));
                while (!freshBTask.IsCompleted) yield return null;
                var freshNodeB = freshBTask.GetAwaiter().GetResult();
                nodes.Add(freshNodeB);
                freshNodeB.OnFrameGroup();

                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache.ContainsKey(rendererB));
                (component.Entries[0], component.Entries[1]) = (component.Entries[1], component.Entries[0]);
                Assert.IsFalse(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TryGetSliderMeasurement(component, 0, out _, verifyContentFingerprint: true));
                Assert.IsTrue(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.TriangleCountCache.ContainsKey(rendererB),
                    "Identity mismatch for stale entry A must not evict renderer B's valid TriangleCountCache.");
            }
            finally
            {
                foreach (var n in nodes) n.Dispose();
                Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.InvalidateTriangleCount(rendererA);
                Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.InvalidateTriangleCount(rendererB);
                if (component != null) Undo.ClearUndo(component);
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(proxyGoA);
                Object.DestroyImmediate(sourceA);
                Object.DestroyImmediate(sourceB);
                Object.DestroyImmediate(proxyMeshA);
                nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth;
                preview.SetWithoutNotify(previewEnabled);
            }

            Assert.AreEqual(liveBefore, CountLiveTestMeshes(), "Preview regression test must clean up all temporary meshes.");
        }

        [Test]
        public void CutMeshPreparationRecomputesOnFingerprintMismatchAndTargetedInvalidation()
        {
            var prepareField = typeof(CutMeshPreparation).GetField("prepare", BindingFlags.Static | BindingFlags.NonPublic);
            var checkField = typeof(CutMeshPreparation).GetField("checkCuts", BindingFlags.Static | BindingFlags.NonPublic);
            var savedPrepare = (CutMeshPreparation.PrepareCuts)prepareField.GetValue(null);
            var savedCheck = (CutMeshPreparation.CheckCuts)checkField.GetValue(null);

            var go = new GameObject("CutFingerprintTest", typeof(MeshFilter), typeof(MeshRenderer));
            var source = CutMeshPreparationTests.Grid();
            source.RecalculateBounds();
            EditorUtility.ClearDirty(source);
            go.GetComponent<MeshFilter>().sharedMesh = source;
            var renderer = go.GetComponent<Renderer>();
            var target = new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = 100 };
            var options = MeshSimplifierOptions.Default;

            try
            {
                CutMeshPreparation.Register((r, input, _) =>
                {
                    if (r != renderer) return null;
                    var moved = input.vertices[7 * 14 + 7].x > 0.072f;
                    var copy = Object.Instantiate(input);
                    copy.hideFlags = HideFlags.HideAndDontSave;
                    copy.triangles = input.triangles.Take((moved ? 20 : 40) * 3).ToArray();
                    return copy;
                }, null);

                var fp1 = SourceMeshRevision.ComputeContentFingerprint(source);
                var rev1 = SourceMeshRevision.Capture(source);
                Assert.AreEqual(40, CutMeshPreparation.PreparedTriangleCount(renderer, source, target, options, fp1));

                var verts = source.vertices;
                verts[7 * 14 + 7] += new Vector3(0.005f, 0f, 0f);
                source.vertices = verts;
                EditorUtility.ClearDirty(source);
                Assert.AreEqual(rev1, SourceMeshRevision.Capture(source));
                var fp2 = SourceMeshRevision.ComputeContentFingerprint(source);
                Assert.AreNotEqual(fp1, fp2);

                Assert.AreEqual(20, CutMeshPreparation.PreparedTriangleCount(renderer, source, target, options, fp2),
                    "Passing updated content fingerprint must bypass stale cached cut count.");

                // Mutate back silently and verify targeted Invalidate(renderer) clears the cached entry.
                verts[7 * 14 + 7] -= new Vector3(0.005f, 0f, 0f);
                source.vertices = verts;
                EditorUtility.ClearDirty(source);
                CutMeshPreparation.Invalidate(renderer);
                Assert.AreEqual(40, CutMeshPreparation.PreparedTriangleCount(renderer, source, target, options),
                    "Targeted CutMeshPreparation.Invalidate(renderer) must evict the cached cut count.");
            }
            finally
            {
                CutMeshPreparation.Register(savedPrepare, savedCheck);
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(source);
            }
        }

        [UnityTest]
        public System.Collections.IEnumerator ReductionPopupRejectsSilentMutationBeforeMeasureAndApply()
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            preview.SetWithoutNotify(false);
            var locale = LocalizationProvider.CurrentLocale;
            LocalizationProvider.CurrentLocale = "en";

            var avatar = new GameObject("PopupStaleAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("Mesh");
            meshGo.transform.SetParent(avatar.transform);
            var source = CutMeshPreparationTests.Grid();
            source.name = "AstraPopupTestMesh_Source";
            source.RecalculateBounds();
            EditorUtility.ClearDirty(source);
            meshGo.AddComponent<MeshFilter>().sharedMesh = source;
            var renderer = meshGo.AddComponent<MeshRenderer>();

            var settings = new GameObject("Settings");
            settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.TargetTriangleCount = 400;
            component.RefreshEntries();
            component.Entries[0].TargetTriangleCount = 200;
            component.BuildTriangleReserve = 0;

            UnityEditor.Editor inspector = null;
            Type type = null;
            string analysisKey = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(component);
                type = inspector.GetType();
                analysisKey = (string)type.GetMethod("GetBuildAnalysisResultKey", Stat).Invoke(null, new object[] { component });
                var captureMethod = type.GetMethod("CaptureAllocations", Inst);
                var popupType = type.GetNestedType("MeshOutputPopup", BindingFlags.NonPublic);
                var popupTryGetMesh = popupType.GetMethod("TryGetMesh", Inst);
                var popupMeasure = popupType.GetMethod("Measure", Inst);
                var popupTryApply = popupType.GetMethod("TryApplyReduction", Inst);
                var popupReductionField = popupType.GetField("reduction", Inst);
                var popupCandidateField = popupType.GetField("candidate", Inst);

                void SeedPopupBuild()
                {
                    Undo.FlushUndoRecordObjects();
                    var snap = captureMethod.Invoke(inspector, null);
                    var entrySettings = (string[])snap.GetType().GetField("EntrySettings").GetValue(snap);
                    var refPath = component.Entries[0].RendererObjectReference.referencePath ?? string.Empty;
                    var set = new MeasuredMeshSet
                    {
                        Settings = (string)snap.GetType().GetField("Settings").GetValue(snap),
                        InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                        ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                        EntrySettings = entrySettings,
                        EntryRendererIds = new[] { renderer.GetInstanceID() },
                        EntryRendererPaths = new[] { refPath },
                    };
                    var response = new MeasuredMeshResponse(
                        0, source.triangles.Length / 3, 200, 200,
                        x => x,
                        ownedSource: null,
                        evaluateAsync: x => Task.FromResult(x),
                        rendererInstanceId: renderer.GetInstanceID(),
                        sourceMeshInstanceId: source.GetInstanceID(),
                        rendererReferencePath: refPath,
                        sourceMeshRevision: SourceMeshRevision.Capture(source),
                        sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(source));
                    set.Meshes[0] = response;
                    set.ByRendererId[renderer.GetInstanceID()] = (response, entrySettings[0]);
                    ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                    type.GetField("measuredMeshes", Inst).SetValue(inspector, set);
                    snap.GetType().GetField("Outputs").SetValue(snap, new[] { 200 });
                    var revision = (int)type.GetProperty("CurrentAnalysisRevision", Stat).GetValue(null);
                    var result = Activator.CreateInstance(type.GetNestedType("BuildAnalysisResult", BindingFlags.NonPublic),
                        Inst, null, new[] { (object)200, 200, revision, null, snap }, null);
                    type.GetMethod("StoreBuildAnalysisResult", Stat).Invoke(null, new object[] { component, result });
                }

                // Case A: Silent edit before Measure rejects measurement and evicts stale build response.
                SeedPopupBuild();
                var popupA = Activator.CreateInstance(popupType, Inst, null, new object[] { inspector, 0 }, null);
                var meshArgsA = new object[] { null };
                Assert.IsTrue((bool)popupTryGetMesh.Invoke(popupA, meshArgsA));
                popupReductionField.SetValue(popupA, 50);

                var revBefore = SourceMeshRevision.Capture(source);
                var verts = source.vertices;
                verts[7 * 14 + 7] += new Vector3(0.01f, 0.01f, 0f);
                source.vertices = verts;
                EditorUtility.ClearDirty(source);
                Assert.AreEqual(revBefore, SourceMeshRevision.Capture(source));

                var measureTaskA = (Task)popupMeasure.Invoke(popupA, new object[] { meshArgsA[0], 200, 200 });
                while (!measureTaskA.IsCompleted) yield return null;
                measureTaskA.GetAwaiter().GetResult();
                Assert.AreEqual(-1, (int)popupCandidateField.GetValue(popupA),
                    "MeshOutputPopup.Measure must not produce a candidate after a silent mesh edit.");
                Assert.IsFalse((bool)popupTryGetMesh.Invoke(popupA, new object[] { null }),
                    "Stale build response must be evicted after fingerprint mismatch in MeshOutputPopup.");
                Assert.IsFalse((bool)type.GetMethod("HasMeasuredInputs", Inst).Invoke(inspector, new object[] { ((string)captureMethod.Invoke(inspector, null).GetType().GetField("Settings").GetValue(captureMethod.Invoke(inspector, null))) }),
                    "Evicting a stale build response must mark aggregate build measurements stale.");

                // Case B: Measure succeeds on unchanged mesh, then silent edit happens before Apply reduction.
                SeedPopupBuild();
                var popupB = Activator.CreateInstance(popupType, Inst, null, new object[] { inspector, 0 }, null);
                var meshArgsB = new object[] { null };
                Assert.IsTrue((bool)popupTryGetMesh.Invoke(popupB, meshArgsB));
                popupReductionField.SetValue(popupB, 50);
                var measureTaskB = (Task)popupMeasure.Invoke(popupB, new object[] { meshArgsB[0], 200, 200 });
                while (!measureTaskB.IsCompleted) yield return null;
                measureTaskB.GetAwaiter().GetResult();
                Assert.AreEqual(150, (int)popupCandidateField.GetValue(popupB));

                verts = source.vertices;
                verts[6 * 14 + 6] += new Vector3(0.01f, -0.01f, 0f);
                source.vertices = verts;
                EditorUtility.ClearDirty(source);

                Assert.IsFalse((bool)popupTryApply.Invoke(popupB, new object[] { meshArgsB[0] }),
                    "MeshOutputPopup must reject applying a candidate after a silent mesh edit.");
                Assert.AreEqual(200, component.Entries[0].TargetTriangleCount);
                Assert.AreEqual(0, component.BuildTriangleReserve);
            }
            finally
            {
                if (type != null && !string.IsNullOrEmpty(analysisKey))
                {
                    ((System.Collections.IDictionary)type.GetField("BuildAnalysisCache", Stat).GetValue(null)).Remove(analysisKey);
                    SessionState.EraseString(analysisKey);
                }
                if (component != null) Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(source);
                LocalizationProvider.CurrentLocale = locale;
                preview.SetWithoutNotify(previewEnabled);
            }
        }

        [UnityTest]
        public System.Collections.IEnumerator QueuedEditHandlesResetStaleBuildFallbackAndBoundedPreviewWait()
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            preview.SetWithoutNotify(true);
            var locale = LocalizationProvider.CurrentLocale;
            LocalizationProvider.CurrentLocale = "en";
            var previousDisablePreviewDepth = nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth;
            nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth + 1;

            var avatar = new GameObject("AstraOutputEditAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshGo = new GameObject("Mesh");
            meshGo.transform.SetParent(avatar.transform);
            var source = CutMeshPreparationTests.Grid();
            source.name = "AstraOutputEditMesh_Source";
            source.RecalculateBounds();
            EditorUtility.ClearDirty(source);
            meshGo.AddComponent<MeshFilter>().sharedMesh = source;
            Renderer renderer = meshGo.AddComponent<MeshRenderer>();

            var settings = new GameObject("Settings");
            settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.TargetTriangleCount = 400;
            component.RefreshEntries();
            component.Entries[0].TargetTriangleCount = 200;

            var window = ScriptableObject.CreateInstance<TestWindow>();
            UnityEditor.Editor inspector = null;
            Type type = null;
            string analysisKey = null;
            var nodes = new System.Collections.Generic.List<nadena.dev.ndmf.preview.IRenderFilterNode>();
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(component);
                type = inspector.GetType();
                analysisKey = (string)type.GetMethod("GetBuildAnalysisResultKey", Stat).Invoke(null, new object[] { component });
                var root = inspector.CreateInspectorGUI();
                window.rootVisualElement.Add(root);
                window.Show();

                var captureMethod = type.GetMethod("CaptureAllocations", Inst);
                var queueMethod = type.GetMethod("QueueOutputEdit", Inst);
                var applyMethod = type.GetMethod("ApplyOutputEditAsync", Inst);
                var serialField = type.GetField("outputEditSerial", Inst);
                var pendingIndexField = type.GetField("pendingOutputIndex", Inst);
                var waitDeadlineField = type.GetField("pendingOutputWaitDeadline", Inst);
                var filter = new Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview();
                var group = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.CreateRenderGroup(renderer, component, 0);

                // 1. S2-3: Stale build response (silent edit) + fresh preview node -> strict & CurrentFast agree and edit succeeds.
                Undo.FlushUndoRecordObjects();
                var snap = captureMethod.Invoke(inspector, null);
                var entrySettings = (string[])snap.GetType().GetField("EntrySettings").GetValue(snap);
                var refPath = component.Entries[0].RendererObjectReference.referencePath ?? string.Empty;
                var buildSet = new MeasuredMeshSet
                {
                    Settings = (string)snap.GetType().GetField("Settings").GetValue(snap),
                    InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                    ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                    EntrySettings = entrySettings,
                    EntryRendererIds = new[] { renderer.GetInstanceID() },
                    EntryRendererPaths = new[] { refPath },
                };
                var staleBuildResp = new MeasuredMeshResponse(
                    0, source.triangles.Length / 3, 200, 200, x => 200,
                    evaluateAsync: _ => Task.FromResult(200),
                    rendererInstanceId: renderer.GetInstanceID(),
                    sourceMeshInstanceId: source.GetInstanceID(),
                    rendererReferencePath: refPath,
                    sourceMeshRevision: SourceMeshRevision.Capture(source),
                    sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(source));
                buildSet.Meshes[0] = staleBuildResp;
                buildSet.ByRendererId[renderer.GetInstanceID()] = (staleBuildResp, entrySettings[0]);
                ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                type.GetField("measuredMeshes", Inst).SetValue(inspector, buildSet);

                // Silently mutate sourceA, then publish a fresh preview node with the NEW fingerprint.
                var verts = source.vertices;
                verts[7 * 14 + 7] += new Vector3(0.015f, 0.015f, 0f);
                source.vertices = verts;
                EditorUtility.ClearDirty(source);

                var freshNodeTask = ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                    group, new[] { (renderer, renderer) }, new nadena.dev.ndmf.preview.ComputeContext("AstraS2_3_FreshPreview"));
                while (!freshNodeTask.IsCompleted) yield return null;
                var freshNode = freshNodeTask.GetAwaiter().GetResult();
                nodes.Add(freshNode);
                freshNode.OnFrameGroup();

                queueMethod.Invoke(inspector, new object[] { root, 0, 120 });
                var editSerial = (int)serialField.GetValue(inspector);
                var applyTask = (Task)applyMethod.Invoke(inspector, new object[] { root, 0, 120, editSerial });
                while (!applyTask.IsCompleted) yield return null;
                applyTask.GetAwaiter().GetResult();
                Assert.Less(component.Entries[0].TargetTriangleCount, 200,
                    "Slider edit must succeed using the fresh preview measurement after evicting the stale build response.");

                // 2. S2-4: Stale preview wait must not re-hash geometry every 33ms and must time out cleanly.
                verts = source.vertices;
                verts[6 * 14 + 6] += new Vector3(0.015f, -0.015f, 0f);
                source.vertices = verts;
                EditorUtility.ClearDirty(source);

                queueMethod.Invoke(inspector, new object[] { root, 0, 90 });
                var waitSerial = (int)serialField.GetValue(inspector);
                var firstDispatch = (Task)applyMethod.Invoke(inspector, new object[] { root, 0, 90, waitSerial });
                while (!firstDispatch.IsCompleted) yield return null;
                firstDispatch.GetAwaiter().GetResult();
                Assert.AreEqual(0, (int)pendingIndexField.GetValue(inspector));

                var waitVerBefore = (int)type.GetField("pendingOutputWaitPreviewVersion", Inst).GetValue(inspector);
                var pubBefore = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.GetPublicationVersion(component, 0);
                var serialBeforeWait = (int)serialField.GetValue(inspector);
                SourceMeshRevision.ContentFingerprintCallCount = 0;
                var waitUntil = EditorApplication.timeSinceStartup + 0.12;
                while (EditorApplication.timeSinceStartup < waitUntil)
                {
                    window.Repaint();
                    yield return null;
                }
                var waitVerAfter = (int)type.GetField("pendingOutputWaitPreviewVersion", Inst).GetValue(inspector);
                var pubAfter = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.GetPublicationVersion(component, 0);
                var serialAfterWait = (int)serialField.GetValue(inspector);
                Assert.AreEqual(0, SourceMeshRevision.ContentFingerprintCallCount,
                    $"Waiting for a preview publication must not re-hash geometry on every 33ms retry tick (waitVer={waitVerBefore}->{waitVerAfter}, pub={pubBefore}->{pubAfter}, serial={serialBeforeWait}->{serialAfterWait}, pending={pendingIndexField.GetValue(inspector)}).");

                waitDeadlineField.SetValue(inspector, EditorApplication.timeSinceStartup - 1.0);
                var timeoutWait = EditorApplication.timeSinceStartup + 0.08;
                while (EditorApplication.timeSinceStartup < timeoutWait && (int)pendingIndexField.GetValue(inspector) >= 0)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.AreEqual(-1, (int)pendingIndexField.GetValue(inspector),
                    "Bounded preview wait must clear pendingOutputIndex after timeout when no replacement arrives.");

                // 3. S2-2: Reset must cancel queued output edits so delayed dispatch cannot overwrite Reset.
                var freshNode2Task = ((nadena.dev.ndmf.preview.IRenderFilter)filter).Instantiate(
                    group, new[] { (renderer, renderer) }, new nadena.dev.ndmf.preview.ComputeContext("AstraS2_2_Fresh"));
                while (!freshNode2Task.IsCompleted) yield return null;
                var freshNode2 = freshNode2Task.GetAwaiter().GetResult();
                nodes.Add(freshNode2);
                freshNode2.OnFrameGroup();

                component.Entries[0].TargetTriangleCount = 200;
                queueMethod.Invoke(inspector, new object[] { root, 0, 80 });
                Assert.AreEqual(0, (int)pendingIndexField.GetValue(inspector));

                var resetButton = root.Q<Button>("ResetButton");
                using (var click = NavigationSubmitEvent.GetPooled())
                {
                    click.target = resetButton;
                    resetButton.SendEvent(click);
                }
                Assert.AreEqual(-1, (int)pendingIndexField.GetValue(inspector),
                    "ResetButton must immediately cancel pending output edits.");
                var targetAfterReset = component.Entries[0].TargetTriangleCount;

                var postResetWait = EditorApplication.timeSinceStartup + 0.08;
                while (EditorApplication.timeSinceStartup < postResetWait)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.AreEqual(targetAfterReset, component.Entries[0].TargetTriangleCount,
                    "Cancelled queued output edit must never overwrite Reset allocations.");
            }
            finally
            {
                foreach (var n in nodes) n.Dispose();
                Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.InvalidateTriangleCount(renderer);
                if (type != null && !string.IsNullOrEmpty(analysisKey))
                {
                    ((System.Collections.IDictionary)type.GetField("BuildAnalysisCache", Stat).GetValue(null)).Remove(analysisKey);
                    SessionState.EraseString(analysisKey);
                }
                window.Close();
                if (component != null) Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(source);
                nadena.dev.ndmf.preview.NDMFPreview.DisablePreviewDepth = previousDisablePreviewDepth;
                LocalizationProvider.CurrentLocale = locale;
                preview.SetWithoutNotify(previewEnabled);
            }
        }

        [UnityTest]
        public System.Collections.IEnumerator DelayedAllocationEstimateReschedulesAndUndoRemapsExpandedEntries()
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            preview.SetWithoutNotify(false);
            var locale = LocalizationProvider.CurrentLocale;
            LocalizationProvider.CurrentLocale = "en";

            var avatar = new GameObject("AstraPollingAndUndoAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var editorOnlyGo = new GameObject("EditorOnlyPart");
            editorOnlyGo.tag = "EditorOnly";
            editorOnlyGo.transform.SetParent(avatar.transform);
            var sourceE = CutMeshPreparationTests.Grid();
            editorOnlyGo.AddComponent<MeshFilter>().sharedMesh = sourceE;
            editorOnlyGo.AddComponent<MeshRenderer>();

            var bodyGo = new GameObject("BodyPart");
            bodyGo.transform.SetParent(avatar.transform);
            var sourceBody = CutMeshPreparationTests.Grid();
            bodyGo.AddComponent<MeshFilter>().sharedMesh = sourceBody;
            var bodyRenderer = bodyGo.AddComponent<MeshRenderer>();

            var settings = new GameObject("Settings");
            settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = false;
            component.TargetTriangleCount = 400;
            component.Entries.Add(new MeshiaCascadingAvatarMeshSimplifierRendererEntry(editorOnlyGo.GetComponent<Renderer>()) { TargetTriangleCount = 200 });
            component.Entries.Add(new MeshiaCascadingAvatarMeshSimplifierRendererEntry(bodyRenderer) { TargetTriangleCount = 200 });

            var window = ScriptableObject.CreateInstance<TestWindow>();
            UnityEditor.Editor inspector = null;
            Type type = null;
            string analysisKey = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(component);
                type = inspector.GetType();
                analysisKey = (string)type.GetMethod("GetBuildAnalysisResultKey", Stat).Invoke(null, new object[] { component });
                var root = inspector.CreateInspectorGUI();
                window.rootVisualElement.Add(root);
                window.Show();

                // 1. S2-6: Remove Invalid Entries -> expand Body at index 0 -> Undo -> Body stays expanded at index 1, EditorOnly at index 0 is NOT expanded, pendingBudgetEntry cleared.
                var removeButton = root.Q<Button>("RemoveInvalidEntriesButton");
                using (var click = NavigationSubmitEvent.GetPooled())
                {
                    click.target = removeButton;
                    removeButton.SendEvent(click);
                }
                Assert.AreEqual(1, component.Entries.Count);

                var expandedSet = (System.Collections.Generic.HashSet<int>)type.GetField("expandedEntries", Inst).GetValue(inspector);
                var pendingBudgetField = type.GetField("pendingBudgetEntry", Inst);
                expandedSet.Add(0);
                pendingBudgetField.SetValue(inspector, 0);

                Undo.PerformUndo();
                Assert.AreEqual(2, component.Entries.Count);
                Assert.AreEqual(-1, (int)pendingBudgetField.GetValue(inspector),
                    "Undo structural change must clear pendingBudgetEntry.");
                Assert.IsFalse(expandedSet.Contains(0),
                    "Restored EditorOnly entry at index 0 must not inherit Body's expanded state.");
                Assert.IsTrue(expandedSet.Contains(1),
                    "Body's expanded state must remap to its restored index 1 after Undo.");

                // 2. S2-5: Delayed allocation estimate (A replaced by B before 250ms) must not stall permanently.
                var captureMethod = type.GetMethod("CaptureAllocations", Inst);
                var refreshPanelsMethod = type.GetMethod("RefreshPanelsWithSharedSnapshot", Inst);
                var pollMethod = type.GetMethod("RefreshInspectorOnPollTick", Inst);
                var estimateScheduledField = type.GetField("estimateScheduled", Inst);

                Undo.FlushUndoRecordObjects();
                var snap = captureMethod.Invoke(inspector, null);
                var entrySettings = (string[])snap.GetType().GetField("EntrySettings").GetValue(snap);
                var refPath = component.Entries[1].RendererObjectReference.referencePath ?? string.Empty;
                var set = new MeasuredMeshSet
                {
                    Settings = (string)snap.GetType().GetField("Settings").GetValue(snap),
                    InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                    ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                    EntrySettings = entrySettings,
                    EntryRendererIds = new[] { 0, bodyRenderer.GetInstanceID() },
                    EntryRendererPaths = new[] { component.Entries[0].RendererObjectReference.referencePath ?? string.Empty, refPath },
                };
                var response = new MeasuredMeshResponse(
                    1, sourceBody.triangles.Length / 3, 200, 200,
                    x => x,
                    evaluateAsync: x => Task.FromResult(x),
                    rendererInstanceId: bodyRenderer.GetInstanceID(),
                    sourceMeshInstanceId: sourceBody.GetInstanceID(),
                    rendererReferencePath: refPath,
                    sourceMeshRevision: SourceMeshRevision.Capture(sourceBody),
                    sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(sourceBody));
                set.Meshes[1] = response;
                set.ByRendererId[bodyRenderer.GetInstanceID()] = (response, entrySettings[1]);
                ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                type.GetField("measuredMeshes", Inst).SetValue(inspector, set);
                snap.GetType().GetField("Outputs").SetValue(snap, new[] { -1, 200 });
                var revision = (int)type.GetProperty("CurrentAnalysisRevision", Stat).GetValue(null);
                var result = Activator.CreateInstance(type.GetNestedType("BuildAnalysisResult", BindingFlags.NonPublic),
                    Inst, null, new[] { (object)200, 200, revision, null, snap }, null);
                type.GetMethod("StoreBuildAnalysisResult", Stat).Invoke(null, new object[] { component, result });

                // Allocation A (150) schedules the 250ms delayed estimate.
                component.Entries[1].TargetTriangleCount = 150;
                refreshPanelsMethod.Invoke(inspector, new object[] { root, null });
                Assert.IsTrue((bool)estimateScheduledField.GetValue(inspector));

                // Before 250ms, allocation B (120) replaces A and idle poll caches B's hash.
                component.Entries[1].TargetTriangleCount = 120;
                pollMethod.Invoke(inspector, new object[] { root });
                Assert.IsTrue((bool)estimateScheduledField.GetValue(inspector));

                // Drive editor updates past both 250ms delays: B (120) must be measured rather than stalling.
                var deadline = EditorApplication.timeSinceStartup + 1.2;
                while (EditorApplication.timeSinceStartup < deadline && !response.Outputs.ContainsKey(120))
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.IsTrue(response.Outputs.ContainsKey(120),
                    "Delayed allocation estimate must reschedule and measure allocation B after A becomes obsolete.");
                StringAssert.Contains("~120", root.Q<Label>("AllocationSummary").text);
            }
            finally
            {
                if (type != null && !string.IsNullOrEmpty(analysisKey))
                {
                    ((System.Collections.IDictionary)type.GetField("BuildAnalysisCache", Stat).GetValue(null)).Remove(analysisKey);
                    SessionState.EraseString(analysisKey);
                }
                window.Close();
                if (component != null) Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(sourceE);
                Object.DestroyImmediate(sourceBody);
                LocalizationProvider.CurrentLocale = locale;
                preview.SetWithoutNotify(previewEnabled);
            }
        }

        [Test]
        public void BenignDirtyCountBumpOnNonPersistentMeshPreservesRevisionWhileRealEditsInvalidate()
        {
            var mesh = CutMeshPreparationTests.Grid();
            mesh.hideFlags = HideFlags.HideAndDontSave;
            mesh.RecalculateBounds();
            try
            {
                var initial = SourceMeshRevision.Capture(mesh);
                Assert.IsTrue(initial.IsValid);

                // Benign dirty count bumps (e.g. EreMorphVRChat / ExecuteInEditMode during Object.Instantiate)
                // with unchanged geometry and blendshapes must keep SourceMeshRevision identical.
                var rawBefore = EditorUtility.GetDirtyCount(mesh);
                EditorUtility.SetDirty(mesh);
                EditorUtility.SetDirty(mesh);
                Assert.Greater(EditorUtility.GetDirtyCount(mesh), rawBefore);
                Assert.AreEqual(initial, SourceMeshRevision.Capture(mesh),
                    "Benign DirtyCount bump without geometry or blendshape edits must not invalidate SourceMeshRevision.");

                // Real interior vertex edit + SetDirty must still advance SourceMeshRevision.
                var verts = mesh.vertices;
                verts[7 * 14 + 7] += new Vector3(0.005f, 0.005f, 0f);
                mesh.vertices = verts;
                EditorUtility.SetDirty(mesh);
                var afterVertexEdit = SourceMeshRevision.Capture(mesh);
                Assert.AreNotEqual(initial, afterVertexEdit,
                    "In-place vertex edit + SetDirty must advance SourceMeshRevision.");

                // Blendshape-delta-only edit (same frame count) + SetDirty must also advance SourceMeshRevision.
                var shapeName = mesh.GetBlendShapeName(0);
                var frameCount = mesh.GetBlendShapeFrameCount(0);
                var dv = new Vector3[mesh.vertexCount];
                var dn = new Vector3[mesh.vertexCount];
                var dt = new Vector3[mesh.vertexCount];
                var weights = new float[frameCount];
                var deltas = new Vector3[frameCount][];
                for (var f = 0; f < frameCount; f++)
                {
                    weights[f] = mesh.GetBlendShapeFrameWeight(0, f);
                    mesh.GetBlendShapeFrameVertices(0, f, dv, dn, dt);
                    deltas[f] = (Vector3[])dv.Clone();
                }
                deltas[0][7 * 14 + 7] += new Vector3(0f, 0f, 0.01f);
                mesh.ClearBlendShapes();
                for (var f = 0; f < frameCount; f++)
                    mesh.AddBlendShapeFrame(shapeName, weights[f], deltas[f], null, null);
                EditorUtility.SetDirty(mesh);
                var afterBlendShapeEdit = SourceMeshRevision.Capture(mesh);
                Assert.AreNotEqual(afterVertexEdit, afterBlendShapeEdit,
                    "In-place blendshape delta edit + SetDirty must advance SourceMeshRevision.");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ProtectionCycleRoundTripPreservesExtremeGreenAndYellowTolerancesAndInvalidatesOnManualEdit()
        {
            WithInspector((component, inspector) =>
            {
                var type = inspector.GetType();
                var cycle = type.GetMethod("CycleMeshProtection", Inst);
                var conservative = MeshSimplifierOptions.ConservativeAvatar;

                // 1. Green (Extreme-like) -> Gray -> Yellow -> Green must restore exact Extreme tolerances and clear backup.
                var entry = component.Entries[0];
                entry.DisableProtections = false;
                entry.AllowBelowProtectionFloor = true;
                entry.Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                var extremeGreen = MeshSimplifierOptions.ExtremeAvatar;
                extremeGreen.FaQem.MaxSurfaceDeviation = 0.0036f;
                extremeGreen.SkinningProtection.Policy = SkinningProtectionPolicy.AutoDeforming;
                extremeGreen.SkinningProtection.PreserveJointTransitions = true;
                entry.Options = extremeGreen;
                entry.PreserveJointTransitionsBones = MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones;
                entry.AllowBelowProtectionFloor = false;
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                var jsonBeforeGreenCycle = EditorJsonUtility.ToJson(component);

                // Click 1: Green -> Gray
                cycle.Invoke(inspector, new object[] { 0 });
                Assert.IsTrue(component.Entries[0].DisableProtections);
                // Click 2: Gray -> Yellow
                cycle.Invoke(inspector, new object[] { 0 });
                Assert.IsFalse(component.Entries[0].DisableProtections);
                Assert.AreEqual(SkinningProtectionPolicy.Off, component.Entries[0].Options.SkinningProtection.Policy);
                // Click 3: Yellow -> Green (restores exact Extreme tolerances instead of clamping to Conservative!)
                cycle.Invoke(inspector, new object[] { 0 });
                Assert.IsFalse(component.Entries[0].DisableProtections);
                Assert.AreEqual(0.0036f, component.Entries[0].Options.FaQem.MaxSurfaceDeviation, 1e-6f);
                Assert.AreEqual(extremeGreen.SkinningProtection.Strength, component.Entries[0].Options.SkinningProtection.Strength, 1e-6f);
                Assert.AreEqual(extremeGreen.SkinningProtection.MaxWeightDistance, component.Entries[0].Options.SkinningProtection.MaxWeightDistance, 1e-6f);
                Assert.AreEqual(extremeGreen.SkinningProtection.MaxDiscardedWeight, component.Entries[0].Options.SkinningProtection.MaxDiscardedWeight, 1e-6f);
                Assert.AreEqual(MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones, component.Entries[0].PreserveJointTransitionsBones);
                Assert.AreEqual(jsonBeforeGreenCycle, EditorJsonUtility.ToJson(component),
                    "Full Green -> Gray -> Yellow -> Green cycle must return to exact serialized state.");

                // 2. Yellow (Extreme Clothing) -> Green (promotes to Conservative) -> Gray -> Yellow restores Extreme Yellow.
                var extremeYellow = extremeGreen;
                extremeYellow.SkinningProtection.Policy = SkinningProtectionPolicy.Off;
                extremeYellow.SkinningProtection.PreserveJointTransitions = false;
                component.Entries[0].Options = extremeYellow;
                component.Entries[0].PreserveJointTransitionsBones = MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones;
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                var jsonBeforeYellowCycle = EditorJsonUtility.ToJson(component);

                // Click 1: Yellow -> Green (Conservative promotion)
                cycle.Invoke(inspector, new object[] { 0 });
                Assert.AreEqual(conservative.FaQem.MaxSurfaceDeviation, component.Entries[0].Options.FaQem.MaxSurfaceDeviation, 1e-6f);
                Assert.AreEqual(SkinningProtectionPolicy.AutoDeforming, component.Entries[0].Options.SkinningProtection.Policy);
                // Click 2: Green -> Gray
                cycle.Invoke(inspector, new object[] { 0 });
                Assert.IsTrue(component.Entries[0].DisableProtections);
                // Click 3: Gray -> Yellow (restores exact Extreme Yellow tolerances!)
                cycle.Invoke(inspector, new object[] { 0 });
                Assert.IsFalse(component.Entries[0].DisableProtections);
                Assert.AreEqual(SkinningProtectionPolicy.Off, component.Entries[0].Options.SkinningProtection.Policy);
                Assert.AreEqual(0.0036f, component.Entries[0].Options.FaQem.MaxSurfaceDeviation, 1e-6f);
                Assert.AreEqual(jsonBeforeYellowCycle, EditorJsonUtility.ToJson(component),
                    "Full Yellow -> Green -> Gray -> Yellow cycle must return to exact serialized state.");

                // 3. Manual cog-menu edit mid-cycle must invalidate stale backup and honor user edit.
                component.Entries[0].Options = extremeGreen;
                component.Entries[0].PreserveJointTransitionsBones = MeshiaCascadingAvatarMeshSimplifierRendererEntry.DefaultHandBones;
                cycle.Invoke(inspector, new object[] { 0 }); // Green -> Gray
                cycle.Invoke(inspector, new object[] { 0 }); // Gray -> Yellow
                var manualOpts = component.Entries[0].Options;
                manualOpts.FaQem.MaxSurfaceDeviation = 0.0002f;
                component.Entries[0].Options = manualOpts;
                cycle.Invoke(inspector, new object[] { 0 }); // Yellow -> Green (must preserve manual 0.0002f, not overwrite with 0.0036f!)
                Assert.AreEqual(0.0002f, component.Entries[0].Options.FaQem.MaxSurfaceDeviation, 1e-6f,
                    "Manual cog-menu edit mid-cycle must invalidate stale cycle backup.");
            });
        }

        [Test]
        public async Task ManualSliderBelowProtectionFloorRelaxesWithAmberWarningAndAutoAdjustRespectsFloor()
        {
            await WithInspectorAsync(async (component, inspector) =>
            {
                var type = inspector.GetType();
                var applyOutputEdit = type.GetMethod("ApplyOutputEditAsync", Inst);
                var refreshFields = type.GetMethod("RefreshAllocationFieldsFromSnapshot", Inst);
                var captureAllocations = type.GetMethod("CaptureAllocations", Inst);
                var setEntry = component.Entries[0];

                // Build a curved high-density grid with a clear protection floor (> 50 tris) and much lower relaxed floor.
                var grid = CutMeshPreparationTests.Grid();
                var verts = grid.vertices;
                for (var i = 0; i < verts.Length; i++)
                {
                    var p = verts[i];
                    p.z = 0.25f * Mathf.Sin(p.x * Mathf.PI) * Mathf.Cos(p.y * Mathf.PI);
                    verts[i] = p;
                }
                grid.vertices = verts;
                grid.RecalculateNormals();
                var renderer = setEntry.RendererObjectReference.Get(component).GetComponent<Renderer>();
                var mf = renderer.GetComponent<MeshFilter>();
                var originalShared = mf.sharedMesh;
                mf.sharedMesh = grid;
                try
                {
                    var strictOpts = MeshSimplifierOptions.ConservativeAvatar;
                    strictOpts.FaQem.MaxSurfaceDeviation = 0.0005f;
                    setEntry.Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                    setEntry.DisableProtections = false;
                    setEntry.AllowBelowProtectionFloor = false;
                    setEntry.Options = strictOpts;
                    setEntry.TargetTriangleCount = grid.GetTriangleCount();
                    component.AutoAdjustEnabled = false;

                    var strictProfile = MeshSimplifier.MeasureFaQemCounts(grid, 0, strictOpts);
                    var relaxedOpts = strictOpts;
                    relaxedOpts.FaQem.AllowRelaxedFallback = true;
                    var relaxedProfile = MeshSimplifier.MeasureFaQemCounts(grid, 0, relaxedOpts);
                    var floor = strictProfile.ProtectedFloorCount;
                    Assert.AreEqual(floor, relaxedProfile.ProtectedFloorCount);
                    Assert.Greater(floor, 30, "Curved grid must hit a protected floor.");
                    Assert.Less(relaxedProfile.FinalCount, floor / 2, "Relaxed profile must continue well below floor.");

                    // 1. Auto Adjust (MeasuredMeshBudget.PlanDetailed) must NEVER push below ProtectedFloorCount,
                    // even when the mesh response already holds a relaxed CountProfile.
                    using (var autoMesh = new MeasuredMeshResponse(
                        0, grid.GetTriangleCount(), floor, floor,
                        n => relaxedProfile.TryGetOutput(n, out var o) ? o : floor,
                        countProfile: relaxedProfile,
                        allowsProtectedFloorFitting: true,
                        enforcesProtectionFloor: true))
                    {
                        var autoPlan = MeasuredMeshBudget.PlanDetailed(
                            new[] { autoMesh },
                            new[] { floor },
                            -(floor - 10));
                        Assert.AreEqual(0, autoPlan.Targets.Count,
                            "Auto Adjust must never reduce a protected FA-QEM mesh below ProtectedFloorCount.");
                    }

                    // 2. Manual slider edit below floor enables AllowBelowProtectionFloor, achieves lower count,
                    // shows persistent amber '!' warning, supports Undo, and clears automatically when dragged back up.
                    var snapshot = captureAllocations.Invoke(inspector, null);
                    var sourceCopy = Object.Instantiate(grid);
                    sourceCopy.hideFlags = HideFlags.HideAndDontSave;
                    var response = new MeasuredMeshResponse(
                        0, grid.GetTriangleCount(), setEntry.TargetTriangleCount, grid.GetTriangleCount(),
                        n => strictProfile.TryGetOutput(n, out var o) ? o : floor,
                        ownedSource: sourceCopy,
                        evaluateAsync: n => Task.FromResult(strictProfile.TryGetOutput(n, out var o) ? o : floor),
                        countProfile: strictProfile,
                        allowsProtectedFloorFitting: true,
                        rendererInstanceId: renderer.GetInstanceID(),
                        sourceMeshInstanceId: grid.GetInstanceID(),
                        rendererReferencePath: setEntry.RendererObjectReference.referencePath,
                        sourceMeshRevision: SourceMeshRevision.Capture(grid),
                        sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(grid),
                        enforcesProtectionFloor: true,
                        measureRelaxedProfileAsync: () => Task.FromResult(relaxedProfile));
                    var set = new MeasuredMeshSet
                    {
                        Settings = (string)snapshot.GetType().GetField("Settings").GetValue(snapshot),
                        InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                        ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                        EntrySettings = (string[])snapshot.GetType().GetField("EntrySettings").GetValue(snapshot),
                        EntryRendererIds = new[] { renderer.GetInstanceID() },
                        EntryRendererPaths = new[] { setEntry.RendererObjectReference.referencePath ?? string.Empty },
                    };
                    set.Meshes[0] = response;
                    set.ByRendererId[renderer.GetInstanceID()] = (response, set.EntrySettings[0]);
                    ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                    type.GetField("measuredMeshes", Inst).SetValue(inspector, set);

                    var root = new VisualElement();
                    var row = new TemplateContainer { userData = 0 };
                    var slider = new SliderInt { name = "TargetTriangleCountSlider", highValue = grid.GetTriangleCount() };
                    var field = new IntegerField { name = "TargetTriangleCountField" };
                    var hint = new Label { name = "MeasuredOutputHint" };
                    var divider = new Label { name = "TriangleCountDivider" };
                    row.Add(slider); row.Add(field); row.Add(hint); row.Add(divider);
                    root.Add(row);

                    Undo.FlushUndoRecordObjects();
                    Undo.IncrementCurrentGroup();
                    var beforeBelowFloor = EditorJsonUtility.ToJson(component);

                    var desiredBelow = System.Math.Max(relaxedProfile.FinalCount, floor / 2);
                    var serial = (int)type.GetField("outputEditSerial", Inst).GetValue(inspector);
                    await (Task)applyOutputEdit.Invoke(inspector, new object[] { root, 0, desiredBelow, serial });

                    Assert.IsTrue(component.Entries[0].AllowBelowProtectionFloor,
                        "Manual drag below protection floor must enable AllowBelowProtectionFloor.");
                    Assert.Less(component.Entries[0].TargetTriangleCount, floor,
                        "Manual drag below protection floor must commit a target below the protected floor.");

                    // Verify persistent amber warning marker & tooltip on the entry row.
                    var afterSnap = captureAllocations.Invoke(inspector, null);
                    refreshFields.Invoke(inspector, new object[] { row, afterSnap });
                    Assert.AreEqual("!", hint.text);
                    Assert.IsTrue(hint.ClassListContains("below-protection-floor"),
                        "Entry row marker must have below-protection-floor warning class.");
                    StringAssert.Contains("Below protection floor", hint.tooltip);

                    // Preset detection must not claim the avatar still matches an untouched preset while overridden.
                    Assert.IsNull(AvatarProtectionPreset.DetectActiveLevel(component),
                        "DetectActiveLevel must return null when an entry overrides its protection floor.");

                    // Single-step Undo must revert both target and AllowBelowProtectionFloor cleanly.
                    Undo.PerformUndo();
                    Assert.IsFalse(component.Entries[0].AllowBelowProtectionFloor);
                    Assert.AreEqual(beforeBelowFloor, EditorJsonUtility.ToJson(component));

                    // Re-apply below floor via Redo, then drag back up >= floor -> automatically restores strict protection.
                    Undo.PerformRedo();
                    Assert.IsTrue(component.Entries[0].AllowBelowProtectionFloor);
                    serial = (int)type.GetField("outputEditSerial", Inst).GetValue(inspector);
                    await (Task)applyOutputEdit.Invoke(inspector, new object[] { root, 0, floor + 10, serial });
                    Assert.IsFalse(component.Entries[0].AllowBelowProtectionFloor,
                        "Dragging back to or above the protected floor must automatically clear AllowBelowProtectionFloor.");

                    var restoredSnap = captureAllocations.Invoke(inspector, null);
                    refreshFields.Invoke(inspector, new object[] { row, restoredSnap });
                    Assert.IsFalse(hint.ClassListContains("below-protection-floor"),
                        "Warning class must clear once target is back at or above the protected floor.");
                }
                finally
                {
                    mf.sharedMesh = originalShared;
                    Object.DestroyImmediate(grid);
                }
            });
        }

        [Test]
        public void MeshOutputPopupBelowFloorOffersOneClickRestoreAndClampsSafeReductionRoom()
        {
            WithInspector((component, inspector) =>
            {
                var type = inspector.GetType();
                var popupType = type.GetNestedType("MeshOutputPopup", BindingFlags.NonPublic);
                var resolveState = popupType.GetMethod("ResolvePopupState", Inst);
                var tryRestore = popupType.GetMethod("TryRestoreProtectionFloor", Inst);
                var reductionField = popupType.GetField("reduction", Inst);
                var captureAllocations = type.GetMethod("CaptureAllocations", Inst);

                var entry = component.Entries[0];
                entry.Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                entry.DisableProtections = false;
                entry.Options = MeshSimplifierOptions.ConservativeAvatar;
                entry.TargetTriangleCount = 100;
                component.TargetTriangleCount = 10; // huge avatar deficit (90+)

                var renderer = entry.RendererObjectReference.Get(component).GetComponent<Renderer>();
                var source = CutMeshPreparationTests.Grid();
                var mf = renderer.GetComponent<MeshFilter>();
                var originalShared = mf.sharedMesh;
                mf.sharedMesh = source;
                try
                {
                    var relaxedProfile = new FaQemCountProfile(0, new[] { 338, 200, 100, 80, 60, 40 }, protectedFloorCount: 80);

                    void SeedEntryResponse(int currentTarget, bool allowBelow)
                    {
                        entry.TargetTriangleCount = currentTarget;
                        entry.AllowBelowProtectionFloor = allowBelow;
                        Undo.FlushUndoRecordObjects();
                        var snap = captureAllocations.Invoke(inspector, null);
                        var outputs = component.Entries.Select((e, i) => i == 0
                            ? (relaxedProfile.TryGetOutput(e.TargetTriangleCount, out var o) ? o : e.TargetTriangleCount)
                            : e.TargetTriangleCount).ToArray();
                        snap.GetType().GetField("Outputs").SetValue(snap, outputs);
                        var set = new MeasuredMeshSet
                        {
                            Settings = (string)snap.GetType().GetField("Settings").GetValue(snap),
                            InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                            ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                            EntrySettings = (string[])snap.GetType().GetField("EntrySettings").GetValue(snap),
                            EntryRendererIds = new[] { renderer.GetInstanceID() },
                            EntryRendererPaths = new[] { entry.RendererObjectReference.referencePath ?? string.Empty },
                        };
                        set.Meshes[0] = new MeasuredMeshResponse(
                            0, 338, currentTarget, outputs[0],
                            n => relaxedProfile.TryGetOutput(n, out var o) ? o : 80,
                            countProfile: relaxedProfile,
                            enforcesProtectionFloor: true,
                            rendererInstanceId: renderer.GetInstanceID(),
                            sourceMeshInstanceId: source.GetInstanceID(),
                            rendererReferencePath: entry.RendererObjectReference.referencePath,
                            sourceMeshRevision: SourceMeshRevision.Capture(source),
                            sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(source));
                        set.ByRendererId[renderer.GetInstanceID()] = (set.Meshes[0], set.EntrySettings[0]);
                        ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                        type.GetField("measuredMeshes", Inst).SetValue(inspector, set);
                        var revision = (int)type.GetProperty("CurrentAnalysisRevision", Stat).GetValue(null);
                        var result = Activator.CreateInstance(type.GetNestedType("BuildAnalysisResult", BindingFlags.NonPublic),
                            Inst, null, new[] { (object)outputs.Sum(), 338, revision, null, snap }, null);
                        type.GetMethod("StoreBuildAnalysisResult", Stat).Invoke(null, new object[] { component, result });
                    }

                    // 1. Above floor (output 100, floor 80, avatar deficit ~108): default reduction must clamp to safe room (20), not 108.
                    SeedEntryResponse(100, allowBelow: false);
                    var popupAbove = Activator.CreateInstance(popupType, Inst, null, new object[] { inspector, 0 }, null);
                    Assert.AreEqual(20, (int)reductionField.GetValue(popupAbove),
                        "Default reduction must clamp to safe room above the protection floor instead of the whole avatar deficit.");
                    var stateAbove = new object[8];
                    resolveState.Invoke(popupAbove, stateAbove);
                    Assert.IsFalse((bool)stateAbove[5], "Above floor should not flag below-floor state.");
                    Assert.IsFalse((bool)stateAbove[6], "Above floor should not flag at-floor state.");

                    // 2. At floor (output 80, floor 80): flags isAtProtectionFloor cleanly.
                    SeedEntryResponse(80, allowBelow: false);
                    var popupAtFloor = Activator.CreateInstance(popupType, Inst, null, new object[] { inspector, 0 }, null);
                    var stateAtFloor = new object[8];
                    resolveState.Invoke(popupAtFloor, stateAtFloor);
                    Assert.IsFalse((bool)stateAtFloor[5]);
                    Assert.IsTrue((bool)stateAtFloor[6], "At-floor protected mesh must report isAtProtectionFloor.");

                    // 3. Below floor (output 60, floor 80): reports below-floor state, respects lock, restores to 80 with single-step Undo.
                    SeedEntryResponse(60, allowBelow: true);
                    var popupBelow = Activator.CreateInstance(popupType, Inst, null, new object[] { inspector, 0 }, null);
                    var stateBelow = new object[8];
                    resolveState.Invoke(popupBelow, stateBelow);
                    Assert.AreEqual(60, (int)stateBelow[2]);
                    Assert.AreEqual(80, (int)stateBelow[3]);
                    Assert.IsTrue((bool)stateBelow[5], "Below-floor override must show the focused warning/restore state.");

                    // Locked entry refuses restore until unlocked.
                    entry.Fixed = true;
                    Assert.IsFalse((bool)tryRestore.Invoke(popupBelow, new object[] { 80 }));
                    Assert.IsTrue(entry.AllowBelowProtectionFloor);
                    Assert.AreEqual(60, entry.TargetTriangleCount);

                    entry.Fixed = false;
                    Undo.FlushUndoRecordObjects();
                    Undo.IncrementCurrentGroup();
                    var beforeRestore = EditorJsonUtility.ToJson(component);

                    Assert.IsTrue((bool)tryRestore.Invoke(popupBelow, new object[] { 80 }));
                    Assert.IsFalse(entry.AllowBelowProtectionFloor, "Restore button must clear AllowBelowProtectionFloor.");
                    Assert.AreEqual(80, entry.TargetTriangleCount, "Restore button must set TargetTriangleCount back to the protection floor.");

                    Undo.PerformUndo();
                    Assert.AreEqual(beforeRestore, EditorJsonUtility.ToJson(component), "Single-step Undo must revert restore cleanly.");

                    // 4. Stale build mesh from different protection settings must NOT leak its old floor into the popup.
                    SeedEntryResponse(60, allowBelow: true);
                    var modifiedOpts = entry.Options;
                    modifiedOpts.FaQem.MaxSurfaceDeviation = 0.002f; // differs from seeded Conservative build mesh
                    entry.Options = modifiedOpts;
                    var popupStaleSettings = Activator.CreateInstance(popupType, Inst, null, new object[] { inspector, 0 }, null);
                    var stateStale = new object[8];
                    resolveState.Invoke(popupStaleSettings, stateStale);
                    Assert.IsTrue((bool)stateStale[5], "Below-floor warning must still display even when build settings are stale.");
                    Assert.AreEqual(-1, (int)stateStale[3],
                        "Stale build mesh from different protection settings must never supply a wrong protection floor.");

                    // 5. Partial full-detail CountProfile (MinimumTarget > 0) must NOT falsely report AtProtectionFloor.
                    var partialProfile = new FaQemCountProfile(338, new[] { 338 }, protectedFloorCount: 338);
                    Assert.Greater(partialProfile.MinimumTarget, 0);
                    entry.Options = MeshSimplifierOptions.ConservativeAvatar;
                    entry.AllowBelowProtectionFloor = false;
                    entry.TargetTriangleCount = 338;
                    Undo.FlushUndoRecordObjects();
                    var partialSnap = captureAllocations.Invoke(inspector, null);
                    partialSnap.GetType().GetField("Outputs").SetValue(partialSnap, component.Entries.Select((e, i) => i == 0 ? 338 : e.TargetTriangleCount).ToArray());
                    var partialSet = new MeasuredMeshSet
                    {
                        Settings = (string)partialSnap.GetType().GetField("Settings").GetValue(partialSnap),
                        InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                        ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                        EntrySettings = (string[])partialSnap.GetType().GetField("EntrySettings").GetValue(partialSnap),
                        EntryRendererIds = new[] { renderer.GetInstanceID() },
                        EntryRendererPaths = new[] { entry.RendererObjectReference.referencePath ?? string.Empty },
                    };
                    partialSet.Meshes[0] = new MeasuredMeshResponse(
                        0, 338, 338, 338,
                        n => n,
                        countProfile: partialProfile,
                        enforcesProtectionFloor: true,
                        rendererInstanceId: renderer.GetInstanceID(),
                        sourceMeshInstanceId: source.GetInstanceID(),
                        rendererReferencePath: entry.RendererObjectReference.referencePath,
                        sourceMeshRevision: SourceMeshRevision.Capture(source),
                        sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(source));
                    partialSet.ByRendererId[renderer.GetInstanceID()] = (partialSet.Meshes[0], partialSet.EntrySettings[0]);
                    ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                    type.GetField("measuredMeshes", Inst).SetValue(inspector, partialSet);
                    var popupPartial = Activator.CreateInstance(popupType, Inst, null, new object[] { inspector, 0 }, null);
                    var statePartial = new object[8];
                    resolveState.Invoke(popupPartial, statePartial);
                    Assert.AreEqual(-1, (int)statePartial[3], "Partial CountProfile (MinimumTarget > 0) must not be treated as a protection floor.");
                    Assert.IsFalse((bool)statePartial[6], "Full-detail mesh with partial CountProfile must not falsely report isAtProtectionFloor.");

                    // 6. Real manual below-floor edit bumps meshInputRevision; HasMatchingBuildFloorContext must still match build floor.
                    SeedEntryResponse(100, allowBelow: false);
                    var setManualCore = type.GetMethod("SetManualAllocationCore", Inst);
                    setManualCore.Invoke(inspector, new object[] { 0, 60, true });
                    var snapAfterRealEdit = captureAllocations.Invoke(inspector, null);
                    var tryGetFloorProfile = type.GetMethod("TryGetMatchingProtectionFloorProfile", Inst);
                    var floorArgs = new object[] { 0, snapAfterRealEdit, null };
                    Assert.IsTrue((bool)tryGetFloorProfile.Invoke(inspector, floorArgs),
                        "TryGetMatchingProtectionFloorProfile must survive meshInputRevision bumps from AllowBelowProtectionFloor edits.");
                    Assert.AreEqual(80, ((FaQemCountProfile)floorArgs[2]).ProtectedFloorCount);
                }
                finally
                {
                    mf.sharedMesh = originalShared;
                    Object.DestroyImmediate(source);
                }
            });
        }

        [Test]
        public void AdjustQualityProtectsBelowFloorEntriesAndClearsOverrideWhenRaisingAboveFloor()
        {
            WithInspector((component, inspector) =>
            {
                var type = inspector.GetType();
                var adjustQuality = type.GetMethod("AdjustQuality", Inst);
                var captureAllocations = type.GetMethod("CaptureAllocations", Inst);
                var restoreMethod = type.GetMethod("RestoreProtectionFloor", Inst);

                // Use 2 active meshes (indices 0 and 1); disabled cubes 2 and 3 still contribute 12 + 12 = 24 tris.
                component.AutoAdjustEnabled = true;
                component.TargetTriangleCount = 40;
                component.Entries[2].Enabled = false;
                component.Entries[3].Enabled = false;

                var e0 = component.Entries[0];
                var e1 = component.Entries[1];
                e0.Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                e0.DisableProtections = false;
                e0.Options = MeshSimplifierOptions.ConservativeAvatar;
                e0.AllowBelowProtectionFloor = true;
                e0.TargetTriangleCount = 6; // manually pushed below floor of 8
                e1.TargetTriangleCount = 10;

                var renderer0 = e0.RendererObjectReference.Get(component).GetComponent<Renderer>();
                var source0 = renderer0.GetComponent<MeshFilter>().sharedMesh;
                var floorProfile0 = new FaQemCountProfile(0, new[] { 12, 10, 8, 6, 4 }, protectedFloorCount: 8);
                Undo.FlushUndoRecordObjects();
                var snap = captureAllocations.Invoke(inspector, null);
                var set = new MeasuredMeshSet
                {
                    Settings = (string)snap.GetType().GetField("Settings").GetValue(snap),
                    InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                    ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                    EntrySettings = (string[])snap.GetType().GetField("EntrySettings").GetValue(snap),
                    EntryRendererIds = new[] { renderer0.GetInstanceID() },
                    EntryRendererPaths = new[] { e0.RendererObjectReference.referencePath ?? string.Empty },
                };
                set.Meshes[0] = new MeasuredMeshResponse(
                    0, 12, 6, 6,
                    n => floorProfile0.TryGetOutput(n, out var o) ? o : 6,
                    countProfile: floorProfile0,
                    enforcesProtectionFloor: true,
                    rendererInstanceId: renderer0.GetInstanceID(),
                    sourceMeshInstanceId: source0.GetInstanceID(),
                    rendererReferencePath: e0.RendererObjectReference.referencePath,
                    sourceMeshRevision: SourceMeshRevision.Capture(source0),
                    sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(source0));
                set.ByRendererId[renderer0.GetInstanceID()] = (set.Meshes[0], set.EntrySettings[0]);
                ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                type.GetField("measuredMeshes", Inst).SetValue(inspector, set);

                // 1. Reduction (delta < 0): raising e1 to 12 shrinks budget for others, but must NEVER crush e0 below 6.
                e1.TargetTriangleCount = 12;
                adjustQuality.Invoke(inspector, new object[] { 1 });
                Assert.AreEqual(6, e0.TargetTriangleCount, "AdjustQuality reduction must never crush an overridden below-floor mesh further.");
                Assert.IsTrue(e0.AllowBelowProtectionFloor);

                // 2. Increase (delta > 0): lowering e1 to 4 gives spare budget; e0 rises >= 8 and clears AllowBelowProtectionFloor.
                e1.TargetTriangleCount = 4;
                adjustQuality.Invoke(inspector, new object[] { 1 });
                Assert.GreaterOrEqual(e0.TargetTriangleCount, 8, "AdjustQuality increase should restore e0 toward/above its floor.");
                Assert.IsFalse(e0.AllowBelowProtectionFloor, "Raising an overridden entry >= ProtectedFloorCount via AdjustQuality must clear AllowBelowProtectionFloor.");

                // 3. PlanReductionsDetailed must load missing full profile for EnforcesProtectionFloor meshes before computing floor25.
                var fullProfileLoads = 0;
                var lazyPartial = new FaQemCountProfile(1000, new[] { 1000 }, protectedFloorCount: 1000);
                var lazyFull = new FaQemCountProfile(0, new[] { 1000, 900, 850, 750, 500 }, protectedFloorCount: 850);
                using (var lazyMesh = new MeasuredMeshResponse(
                    0, 1000, 1000, 1000,
                    n => lazyFull.TryGetOutput(n, out var o) ? o : 850,
                    countProfile: lazyPartial,
                    measureProfile: () => { fullProfileLoads++; return lazyFull; },
                    enforcesProtectionFloor: true))
                {
                    var plan = MeasuredMeshBudget.PlanDetailed(new[] { lazyMesh }, new[] { 1000 }, -300);
                    Assert.AreEqual(1, fullProfileLoads, "PlanReductionsDetailed must load the full profile before bounding floor25.");
                    Assert.IsTrue(plan.Targets.TryGetValue(0, out var plannedTarget));
                    Assert.GreaterOrEqual(plannedTarget, 850, "Auto Adjust must never cross ProtectedFloorCount even when CountProfile started partial.");
                }

                // 4. RestoreProtectionFloor under AutoAdjustEnabled = true rebalances other unlocked meshes in one Undo step.
                e0.AllowBelowProtectionFloor = true;
                e0.TargetTriangleCount = 6;
                e1.TargetTriangleCount = 10;
                component.TargetTriangleCount = 40;
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                var beforeRestoreAuto = EditorJsonUtility.ToJson(component);
                restoreMethod.Invoke(inspector, new object[] { 0, 8, null });
                Assert.IsFalse(e0.AllowBelowProtectionFloor);
                Assert.AreEqual(8, e0.TargetTriangleCount);
                Assert.AreEqual(8, e1.TargetTriangleCount, "RestoreProtectionFloor under AutoAdjustEnabled must rebalance unlocked siblings.");
                Undo.PerformUndo();
                Assert.AreEqual(beforeRestoreAuto, EditorJsonUtility.ToJson(component));
            });
        }

        [Test]
        public void PlanReductionsDetailedAndFindReductionClampOverSourceTargets()
        {
            // Simulate a heavily cut mesh (e.g. Luchika_Body: raw 22160, post-cut 9455, Tgt 15553)
            // whose startingTarget was never rebased below SourceCount.
            var bodyCounts = new List<int>();
            for (var c = 9455; c >= 5825; c -= 5) bodyCounts.Add(c);
            var bodyProfile = new FaQemCountProfile(0, bodyCounts.ToArray(), protectedFloorCount: 5825);
            var siblingCounts = new List<int>();
            for (var c = 10000; c >= 4000; c -= 5) siblingCounts.Add(c);
            var siblingProfile = new FaQemCountProfile(0, siblingCounts.ToArray(), protectedFloorCount: 4000);

            using var body = new MeasuredMeshResponse(
                0, 9455, 15553, 9455,
                n => bodyProfile.TryGetOutput(n, out var o) ? o : 9455,
                evaluateAsync: n => Task.FromResult(bodyProfile.TryGetOutput(n, out var o) ? o : 9455),
                countProfile: bodyProfile,
                allowsProtectedFloorFitting: true,
                enforcesProtectionFloor: true);
            using var sibling = new MeasuredMeshResponse(
                1, 10000, 10000, 10000,
                n => siblingProfile.TryGetOutput(n, out var o) ? o : 10000,
                countProfile: siblingProfile,
                allowsProtectedFloorFitting: true,
                enforcesProtectionFloor: true);

            var plan = MeasuredMeshBudget.PlanDetailed(
                new[] { body, sibling },
                new[] { 15553, 10000 },
                -3000,
                startingTargets: new[] { 15553, 10000 },
                startingOutputs: new[] { 9455, 10000 });

            Assert.IsTrue(plan.Targets.TryGetValue(0, out var bodyPlanned),
                "An over-source cut mesh must participate in Tier 1 reduction instead of yielding cap25 = 0.");
            Assert.Less(bodyPlanned, 9455, "Cut mesh target must be reduced below its actual post-cut SourceCount.");
            Assert.GreaterOrEqual(bodyPlanned, (int)Math.Ceiling(9455 * 0.75) - 5,
                "Tier 1 floor must be 75% of effective SourceCount (9455), not 75% of phantom target (15553).");
            Assert.IsTrue(plan.Targets.TryGetValue(1, out var siblingPlanned));
            Assert.Greater(siblingPlanned, 7500, "Sibling must not absorb the cut mesh's share of Tier 1 reduction.");

            // FindReductionAsync on a non-profile mesh with a huge over-source target (1,000,000 vs SourceCount 9,455)
            // must bound its search to SourceCount; an unbounded 8-attempt search would exhaust all attempts above 9,455.
            using var nonProfileOverSource = new MeasuredMeshResponse(
                0, 9455, 1000000, 9455,
                n => Math.Min(9455, Math.Max(0, n)),
                evaluateAsync: n => Task.FromResult(Math.Min(9455, Math.Max(0, n))));
            var exactFound = MeasuredMeshBudget.FindReductionAsync(nonProfileOverSource, 1000000, 2000, () => true).GetAwaiter().GetResult();
            Assert.AreEqual(7455, exactFound,
                "Non-profile FindReductionAsync must bound its upper search endpoint to SourceCount to reach exact saving within 8 probes.");

            // FindReductionAsync on a completely flat/locked over-source mesh must return current (no fake saving).
            using var lockedBody = new MeasuredMeshResponse(
                0, 9455, 15553, 9455,
                _ => 9455,
                evaluateAsync: _ => Task.FromResult(9455));
            var noOp = MeasuredMeshBudget.FindReductionAsync(lockedBody, 15553, 2000, () => true).GetAwaiter().GetResult();
            Assert.AreEqual(15553, noOp, "Zero-saving FindReductionAsync must return current unchanged.");

            // Zero-source mesh produces no reduction plan and leaves FindReductionAsync unchanged.
            using var zeroSource = new MeasuredMeshResponse(
                0, 0, 500, 0,
                _ => 0,
                evaluateAsync: _ => Task.FromResult(0));
            var zeroPlan = MeasuredMeshBudget.PlanDetailed(new[] { zeroSource }, new[] { 500 }, -100);
            Assert.AreEqual(0, zeroPlan.Targets.Count);
            Assert.AreEqual(0L, zeroPlan.PlannedFinalDelta);
            Assert.AreEqual(500, MeasuredMeshBudget.FindReductionAsync(zeroSource, 500, 100, () => true).GetAwaiter().GetResult());
        }

        [Test]
        public void AdjustQualityAndAnalyzedCorrectionUseEffectivePostCutCountsWithoutPoisoningReserve()
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            preview.SetWithoutNotify(false);
            var locale = LocalizationProvider.CurrentLocale;
            LocalizationProvider.CurrentLocale = "en";

            var avatar = new GameObject("CutBudgetAvatar", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            var meshA = CutMeshPreparationTests.Grid(); // 338 tris raw
            var meshB = CutMeshPreparationTests.Grid(); // 338 tris raw
            var goA = new GameObject("CutBody");
            goA.transform.SetParent(avatar.transform);
            goA.AddComponent<MeshFilter>().sharedMesh = meshA;
            var rendererA = goA.AddComponent<MeshRenderer>();

            var goB = new GameObject("SiblingCloth");
            goB.transform.SetParent(avatar.transform);
            goB.AddComponent<MeshFilter>().sharedMesh = meshB;
            var rendererB = goB.AddComponent<MeshRenderer>();

            var settingsGo = new GameObject("Settings");
            settingsGo.transform.SetParent(avatar.transform);
            var component = settingsGo.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.AutoAdjustEnabled = true;
            component.TargetTriangleCount = 350;
            component.RefreshEntries();
            Assert.AreEqual(2, component.Entries.Count);

            var inspector = UnityEditor.Editor.CreateEditor(component);
            var type = inspector.GetType();
            var key = (string)type.GetMethod("GetBuildAnalysisResultKey", Stat).Invoke(null, new object[] { component });
            var captureAllocations = type.GetMethod("CaptureAllocations", Inst);
            var adjustQuality = type.GetMethod("AdjustQuality", Inst);
            var applyCorrection = type.GetMethod("ApplyAnalyzedBudgetCorrection", Inst);
            var tryGetEffective = type.GetMethod("TryGetEffectiveSourceTriangleCount", Inst);

            var prepareField = typeof(CutMeshPreparation).GetField("prepare", BindingFlags.Static | BindingFlags.NonPublic);
            var checkField = typeof(CutMeshPreparation).GetField("checkCuts", BindingFlags.Static | BindingFlags.NonPublic);
            var savedPrepare = (CutMeshPreparation.PrepareCuts)prepareField.GetValue(null);
            var savedCheck = (CutMeshPreparation.CheckCuts)checkField.GetValue(null);
            try
            {
                void SeedCutBuild(int targetA, int outputA, int targetB, int outputB, int totalMeasured)
                {
                    component.Entries[0].TargetTriangleCount = targetA;
                    component.Entries[1].TargetTriangleCount = targetB;
                    Undo.FlushUndoRecordObjects();
                    var snap = captureAllocations.Invoke(inspector, null);
                    var entrySettings = (string[])snap.GetType().GetField("EntrySettings").GetValue(snap);
                    var avatarState = (string)snap.GetType().GetField("AvatarState", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(snap);
                    snap.GetType().GetField("Outputs").SetValue(snap, new[] { outputA, outputB });
                    var set = new MeasuredMeshSet
                    {
                        Settings = (string)snap.GetType().GetField("Settings").GetValue(snap),
                        AvatarState = avatarState,
                        InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                        ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                        EntrySettings = entrySettings,
                        EntryRendererIds = new[] { rendererA.GetInstanceID(), rendererB.GetInstanceID() },
                        EntryRendererPaths = new[]
                        {
                            component.Entries[0].RendererObjectReference.referencePath ?? string.Empty,
                            component.Entries[1].RendererObjectReference.referencePath ?? string.Empty,
                        },
                    };
                    var respA = new MeasuredMeshResponse(
                        0, 120, targetA, outputA,
                        n => Math.Min(120, Math.Max(0, n)),
                        cutPrepared: true,
                        rendererInstanceId: rendererA.GetInstanceID(),
                        sourceMeshInstanceId: meshA.GetInstanceID(),
                        rendererReferencePath: component.Entries[0].RendererObjectReference.referencePath,
                        sourceMeshRevision: SourceMeshRevision.Capture(meshA),
                        sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(meshA));
                    var respB = new MeasuredMeshResponse(
                        1, 338, targetB, outputB,
                        n => Math.Min(338, Math.Max(0, n)),
                        cutPrepared: true,
                        rendererInstanceId: rendererB.GetInstanceID(),
                        sourceMeshInstanceId: meshB.GetInstanceID(),
                        rendererReferencePath: component.Entries[1].RendererObjectReference.referencePath,
                        sourceMeshRevision: SourceMeshRevision.Capture(meshB),
                        sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(meshB));
                    set.Meshes[0] = respA;
                    set.Meshes[1] = respB;
                    set.ByRendererId[rendererA.GetInstanceID()] = (respA, entrySettings[0]);
                    set.ByRendererId[rendererB.GetInstanceID()] = (respB, entrySettings[1]);
                    ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                    type.GetField("measuredMeshes", Inst).SetValue(inspector, set);
                    var revision = (int)type.GetProperty("CurrentAnalysisRevision", Stat).GetValue(null);
                    var result = Activator.CreateInstance(type.GetNestedType("BuildAnalysisResult", BindingFlags.NonPublic),
                        Inst, null, new[] { (object)totalMeasured, totalMeasured, revision, null, snap }, null);
                    type.GetMethod("StoreBuildAnalysisResult", Stat).Invoke(null, new object[] { component, result });
                }

                // 1. AdjustQuality reduction: CutBody (raw 338, cut 120) must NOT stay > 120 and starve SiblingCloth.
                component.BuildTriangleReserve = 0;
                component.TargetTriangleCount = 350;
                inspector.serializedObject.Update();
                SeedCutBuild(338, 120, 338, 338, 458);
                inspector.serializedObject.Update();
                adjustQuality.Invoke(inspector, new object[] { -1 });
                Assert.Less(component.Entries[0].TargetTriangleCount, 120,
                    "AdjustQuality must reduce CutBody relative to its 120 post-cut triangles, not raw 338.");
                Assert.AreEqual(350, component.Entries[0].TargetTriangleCount + component.Entries[1].TargetTriangleCount);

                // 2. AdjustQuality increase: CutBody at 90 / 120 must NOT shoot past 120 via phantom raw headroom.
                component.TargetTriangleCount = 400;
                SeedCutBuild(90, 90, 150, 150, 240);
                inspector.serializedObject.Update();
                adjustQuality.Invoke(inspector, new object[] { -1 });
                Assert.LessOrEqual(component.Entries[0].TargetTriangleCount, 120,
                    "AdjustQuality increase must cap CutBody at its 120 post-cut SourceCount.");
                Assert.AreEqual(400, component.Entries[0].TargetTriangleCount + component.Entries[1].TargetTriangleCount);

                // 3a. Toggling sibling visibility (GameObject.SetActive AND Renderer.enabled) with UNCHANGED entry
                //     options must invalidate build SourceCount immediately, and toggling back restores reuse.
                SeedCutBuild(100, 100, 150, 150, 250);
                inspector.serializedObject.Update();
                goB.SetActive(false);
                var snapAfterGoToggle = captureAllocations.Invoke(inspector, null);
                var goToggleArgs = new object[] { 0, snapAfterGoToggle, 0, null, null, false };
                Assert.IsTrue((bool)tryGetEffective.Invoke(inspector, goToggleArgs));
                Assert.AreEqual(338, (int)goToggleArgs[2],
                    "GameObject.SetActive change with unchanged entry options must not bypass AvatarState via IsBuildEntryUnchanged.");
                goB.SetActive(true);

                rendererB.enabled = false;
                var snapAfterRenToggle = captureAllocations.Invoke(inspector, null);
                var renToggleArgs = new object[] { 0, snapAfterRenToggle, 0, null, null, false };
                Assert.IsTrue((bool)tryGetEffective.Invoke(inspector, renToggleArgs));
                Assert.AreEqual(338, (int)renToggleArgs[2],
                    "Renderer.enabled change with unchanged entry options must not reuse stale build SourceCount.");
                rendererB.enabled = true;

                var snapAfterRestore = captureAllocations.Invoke(inspector, null);
                var restoreArgs = new object[] { 0, snapAfterRestore, 0, null, null, false };
                Assert.IsTrue((bool)tryGetEffective.Invoke(inspector, restoreArgs));
                Assert.AreEqual(120, (int)restoreArgs[2],
                    "Restoring sibling visibility must restore validated build SourceCount reuse.");

                // 3b. Changing FA-QEM options (like Extreme preset) keeps build SourceCount 120 when AvatarState and CutPrepared match,
                //     while switching algorithm away from FA-QEM (CutPrepared = false) drops build SourceCount reuse.
                var opts = component.Entries[0].Options;
                var fa = opts.FaQem.Effective;
                fa.MaxSurfaceDeviation = 0.0025f;
                opts.FaQem = fa;
                component.Entries[0].Options = opts;
                inspector.serializedObject.Update();
                var snapAfterPreset = captureAllocations.Invoke(inspector, null);
                var effArgs = new object[] { 0, snapAfterPreset, 0, null, null, false };
                Assert.IsTrue((bool)tryGetEffective.Invoke(inspector, effArgs));
                Assert.AreEqual(120, (int)effArgs[2],
                    "Option-only changes (e.g. Extreme preset) must retain validated build SourceCount when AvatarState and CutPrepared match.");

                component.Entries[0].Algorithm = MeshiaCascadingSimplificationAlgorithm.BlenderDecimate;
                inspector.serializedObject.Update();
                var snapAfterAlgo = captureAllocations.Invoke(inspector, null);
                var algoArgs = new object[] { 0, snapAfterAlgo, 0, null, null, false };
                Assert.IsTrue((bool)tryGetEffective.Invoke(inspector, algoArgs));
                Assert.AreEqual(338, (int)algoArgs[2],
                    "Disabling CutMeshPreparation support must not reuse a CutPrepared=true build SourceCount.");
                component.Entries[0].Algorithm = MeshiaCascadingSimplificationAlgorithm.FaQem;
                inspector.serializedObject.Update();

                // 3c. Silent in-place mesh mutation before AdjustQuality must invalidate BOTH measuredMeshes and CutMeshPreparation caches.
                EditorUtility.ClearDirty(meshA);
                SeedCutBuild(200, 120, 200, 200, 320);
                var cutMutatorCount = 120;
                CutMeshPreparation.Register((r, input, _) =>
                {
                    if (r != rendererA) return null;
                    var cut = Object.Instantiate(input);
                    cut.hideFlags = HideFlags.HideAndDontSave;
                    cut.SetTriangles(input.triangles.Take(cutMutatorCount * 3).ToArray(), 0);
                    return cut;
                }, (r, _, __) => r == rendererA);
                // Populate CutMeshPreparation cache at 120 before silent mutation.
                CutMeshPreparation.PreparedTriangleCount(rendererA, meshA, component.Entries[0].CreateTarget(338), component.Entries[0].Options);
                var revBeforeSilent = SourceMeshRevision.Capture(meshA);
                var vertsA = meshA.vertices;
                vertsA[7 * 14 + 7] += new Vector3(0.01f, 0.01f, 0f);
                meshA.vertices = vertsA;
                EditorUtility.ClearDirty(meshA);
                Assert.AreEqual(revBeforeSilent, SourceMeshRevision.Capture(meshA));
                cutMutatorCount = 220;
                component.TargetTriangleCount = 420;
                component.BuildTriangleReserve = 0;
                inspector.serializedObject.Update();
                adjustQuality.Invoke(inspector, new object[] { -1 });
                Assert.Greater(component.Entries[0].TargetTriangleCount, 120,
                    "AdjustQuality must run strict fingerprint validation and detect silent mutations instead of clamping to stale 120.");
                // Restore meshA vertices and clear custom callback before next subtests.
                vertsA[7 * 14 + 7] -= new Vector3(0.01f, 0.01f, 0f);
                meshA.vertices = vertsA;
                EditorUtility.ClearDirty(meshA);
                CutMeshPreparation.Register(savedPrepare, savedCheck);

                // 3d. Isolated silent mutation with measuredMeshes == null and ONLY CutMeshPreparation cache populated
                //     must still recompute via precomputedFingerprint propagated from AdjustQuality.
                ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                type.GetField("measuredMeshes", Inst).SetValue(inspector, null);
                var isolatedCutCalls = 0;
                cutMutatorCount = 120;
                CutMeshPreparation.Invalidate();
                CutMeshPreparation.Register((r, input, _) =>
                {
                    if (r != rendererA) return null;
                    isolatedCutCalls++;
                    var cut = Object.Instantiate(input);
                    cut.hideFlags = HideFlags.HideAndDontSave;
                    cut.SetTriangles(input.triangles.Take(cutMutatorCount * 3).ToArray(), 0);
                    return cut;
                }, (r, _, __) => r == rendererA);
                EditorUtility.ClearDirty(meshA);
                var fpBeforeIsolated = SourceMeshRevision.ComputeContentFingerprint(meshA);
                Assert.AreEqual(120, CutMeshPreparation.PreparedTriangleCount(
                    rendererA, meshA, component.Entries[0].CreateTarget(338), component.Entries[0].Options, fpBeforeIsolated));
                Assert.AreEqual(1, isolatedCutCalls);
                var revBeforeIsolated = SourceMeshRevision.Capture(meshA);
                vertsA = meshA.vertices;
                vertsA[6 * 14 + 6] += new Vector3(0.01f, -0.01f, 0f);
                meshA.vertices = vertsA;
                EditorUtility.ClearDirty(meshA);
                Assert.AreEqual(revBeforeIsolated, SourceMeshRevision.Capture(meshA));
                cutMutatorCount = 220;
                component.Entries[0].TargetTriangleCount = 200;
                component.Entries[1].TargetTriangleCount = 200;
                component.TargetTriangleCount = 420;
                component.BuildTriangleReserve = 0;
                inspector.serializedObject.Update();
                adjustQuality.Invoke(inspector, new object[] { -1 });
                Assert.AreEqual(2, isolatedCutCalls,
                    "AdjustQuality must pass precomputedFingerprint directly into CutMeshPreparation fallback when measuredMeshes is null.");
                Assert.Greater(component.Entries[0].TargetTriangleCount, 120,
                    "Recomputed 220-triangle post-cut source must not be clamped to stale cached 120.");
                vertsA[6 * 14 + 6] -= new Vector3(0.01f, -0.01f, 0f);
                meshA.vertices = vertsA;
                EditorUtility.ClearDirty(meshA);
                CutMeshPreparation.Register(savedPrepare, savedCheck);

                // 4. ApplyAnalyzedBudgetCorrection in Increase mode (under budget) must clamp over-source CutBody (240 -> 120)
                //    instead of keeping 240 and writing BuildTriangleReserve = -120.
                component.TargetTriangleCount = 360;
                component.BuildTriangleReserve = 0;
                SeedCutBuild(240, 120, 180, 180, 300);
                inspector.serializedObject.Update();
                var allocatedBefore = (int)type.GetMethod("GetTotalSimplifiedTriangleCount", Inst).Invoke(inspector, new object[] { false });
                Assert.AreEqual(420, allocatedBefore);
                var corrected = (bool)applyCorrection.Invoke(inspector, new object[] { allocatedBefore, null });
                Assert.IsTrue(corrected);
                Assert.AreEqual(120, component.Entries[0].TargetTriangleCount,
                    "ApplyAnalyzedBudgetCorrection must clamp over-source unlocked targets to SourceCount.");
                Assert.Greater(component.Entries[1].TargetTriangleCount, 180);
                Assert.GreaterOrEqual(component.BuildTriangleReserve, -2,
                    "BuildTriangleReserve must not absorb 120 phantom cut triangles as negative boost.");

                // 4b. Manual ApplyMeshReductionCore on an over-source target (10000 vs SourceCount 1000 -> 980) must reserve 20, not 9020,
                //     and when a legacy negative reserve (-120) exists alongside over-source target 280 (source 160), reducing to 140
                //     reconciles the 120 phantom excess and preserves the 20 saving (+20) across a subsequent AdjustQuality.
                component.Entries[0].TargetTriangleCount = 10000;
                component.BuildTriangleReserve = 0;
                inspector.serializedObject.Update();
                var applyManualCore = type.GetMethod("ApplyMeshReductionCore", Inst);
                applyManualCore.Invoke(inspector, new object[] { 0, 980, (int?)1000 });
                Assert.AreEqual(980, component.Entries[0].TargetTriangleCount);
                Assert.AreEqual(20, component.BuildTriangleReserve,
                    "Manual reduction on an over-source cut mesh must only reserve effective savings (sourceCount - value), not phantom uncut excess.");

                component.TargetTriangleCount = 400;
                component.BuildTriangleReserve = -120;
                component.Entries[0].TargetTriangleCount = 280;
                component.Entries[1].TargetTriangleCount = 240;
                inspector.serializedObject.Update();
                applyManualCore.Invoke(inspector, new object[] { 0, 140, (int?)160 });
                Assert.AreEqual(140, component.Entries[0].TargetTriangleCount);
                Assert.AreEqual(20, component.BuildTriangleReserve,
                    "Manual reduction removing over-source excess under a legacy negative reserve must reconcile the phantom excess and retain the 20-triangle saving.");
                ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                type.GetField("measuredMeshes", Inst).SetValue(inspector, null);
                inspector.serializedObject.Update();
                adjustQuality.Invoke(inspector, new object[] { -1 });
                Assert.AreEqual(140, component.Entries[0].TargetTriangleCount);
                Assert.AreEqual(240, component.Entries[1].TargetTriangleCount,
                    "Subsequent AdjustQuality must keep the 20-triangle saving instead of restoring phantom headroom.");

                // 5. Without measuredMeshes (Preview OFF, fresh component), AdjustQuality uses CutMeshPreparation count (160)
                //    AND reconciles a legacy negative reserve across inspector reopen without overshooting the budget.
                ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                type.GetField("measuredMeshes", Inst).SetValue(inspector, null);
                CutMeshPreparation.Register((r, input, _) =>
                {
                    if (r != rendererA) return null;
                    var cut = Object.Instantiate(input);
                    cut.hideFlags = HideFlags.HideAndDontSave;
                    cut.SetTriangles(input.triangles.Take(160 * 3).ToArray(), 0);
                    return cut;
                }, (r, _, __) => r == rendererA);

                component.TargetTriangleCount = 400;
                component.BuildTriangleReserve = -120;
                component.Entries[0].TargetTriangleCount = 280; // 120 above effective 160
                component.Entries[1].TargetTriangleCount = 240; // effective total = 160 + 240 = 400
                Object.DestroyImmediate(inspector);
                inspector = UnityEditor.Editor.CreateEditor(component);
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                var beforeLegacyAdjust = EditorJsonUtility.ToJson(component);
                adjustQuality.Invoke(inspector, new object[] { -1 });
                Assert.AreEqual(160, component.Entries[0].TargetTriangleCount);
                Assert.AreEqual(240, component.Entries[1].TargetTriangleCount,
                    "Reconciling legacy negative reserve on over-source clamp must not overshoot budget by inflating siblings.");
                Assert.AreEqual(0, component.BuildTriangleReserve);
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.AreEqual(beforeLegacyAdjust, EditorJsonUtility.ToJson(component));

                // Standard AdjustQuality reduction without measuredMeshes uses CutMeshPreparation count (160).
                component.BuildTriangleReserve = 0;
                component.TargetTriangleCount = 350;
                component.Entries[0].TargetTriangleCount = 338;
                component.Entries[1].TargetTriangleCount = 338;
                inspector.serializedObject.Update();
                adjustQuality.Invoke(inspector, new object[] { -1 });
                Assert.Less(component.Entries[0].TargetTriangleCount, 160,
                    "Without build/preview measurements, AdjustQuality must use CutMeshPreparation count (160), not raw 338.");
                Assert.AreEqual(350, component.Entries[0].TargetTriangleCount + component.Entries[1].TargetTriangleCount);

                // 6. Reset button from a deliberately dirty pre-state uses CutMeshPreparation count (160), computes exact
                //    proportional allocations (112 and 237 for 350 / (160+338)), resets flags/reserve, and supports 1-step Undo.
                component.TargetTriangleCount = 350;
                component.BuildTriangleReserve = 25;
                component.Entries[0].TargetTriangleCount = 338;
                component.Entries[0].Fixed = true;
                component.Entries[0].AllowBelowProtectionFloor = true;
                component.Entries[1].TargetTriangleCount = 50;
                inspector.serializedObject.Update();
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                var beforeResetJson = EditorJsonUtility.ToJson(component);
                var resetButton = inspector.CreateInspectorGUI().Q<Button>("ResetButton");
                typeof(Clickable).GetMethod("SimulateSingleClick", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(resetButton.clickable, new object[] { null, 0 });
                Assert.AreEqual(112, component.Entries[0].TargetTriangleCount,
                    "Reset must allocate floor(160 * 350 / 498) = 112 from cut-prepared count.");
                Assert.AreEqual(237, component.Entries[1].TargetTriangleCount,
                    "Reset must allocate floor(338 * 350 / 498) = 237.");
                Assert.IsFalse(component.Entries[0].Fixed);
                Assert.IsFalse(component.Entries[0].AllowBelowProtectionFloor);
                Assert.AreEqual(0, component.BuildTriangleReserve);
                Undo.PerformUndo();
                Assert.AreEqual(beforeResetJson, EditorJsonUtility.ToJson(component),
                    "Single Undo after Reset must restore targets, flags, and reserve.");

                // 7. Protected MaterialSlot heavily cut by CutMeshPreparation must use post-cut per-submesh counts (50, NOT raw 800).
                var twoSubMesh = new Mesh
                {
                    vertices = new[]
                    {
                        Vector3.zero, Vector3.right, Vector3.up,
                        Vector3.forward, Vector3.forward + Vector3.right, Vector3.forward + Vector3.up,
                    },
                    subMeshCount = 2,
                };
                var slot0Tris = new List<int>(800 * 3);
                for (var t = 0; t < 800; t++) { slot0Tris.Add(0); slot0Tris.Add(1); slot0Tris.Add(2); }
                var slot1Tris = new List<int>(200 * 3);
                for (var t = 0; t < 200; t++) { slot1Tris.Add(3); slot1Tris.Add(4); slot1Tris.Add(5); }
                twoSubMesh.SetTriangles(slot0Tris, 0);
                twoSubMesh.SetTriangles(slot1Tris, 1);
                var savedMeshA = goA.GetComponent<MeshFilter>().sharedMesh;
                try
                {
                    goA.GetComponent<MeshFilter>().sharedMesh = twoSubMesh;
                    CutMeshPreparation.Invalidate();
                    CutMeshPreparation.Register((r, input, _) =>
                    {
                        if (r != rendererA) return null;
                        var cut = Object.Instantiate(input);
                        cut.hideFlags = HideFlags.HideAndDontSave;
                        // Cut protected Slot 0 from 800 -> 50 tris; keep unprotected Slot 1 at 200 tris (total 250).
                        cut.SetTriangles(input.GetTriangles(0).Take(50 * 3).ToArray(), 0);
                        cut.SetTriangles(input.GetTriangles(1), 1);
                        return cut;
                    }, (r, _, __) => r == rendererA);

                    component.Entries[0].Fixed = false;
                    component.Entries[0].AllowBelowProtectionFloor = false;
                    component.Entries[0].ProtectedAreas.Clear();
                    component.Entries[0].ProtectedAreas.Add(new DecimationMask
                    {
                        Enabled = true,
                        Kind = DecimationMaskKind.MaterialSlots,
                        MaterialSlotIndices = new List<int> { 0 },
                    });
                    component.Entries[0].TargetTriangleCount = 250;
                    component.Entries[1].TargetTriangleCount = 338;
                    component.TargetTriangleCount = 300;
                    component.BuildTriangleReserve = 0;
                    inspector.serializedObject.Update();
                    adjustQuality.Invoke(inspector, new object[] { -1 });
                    Assert.Less(component.Entries[0].TargetTriangleCount, 250,
                        "With protected Slot 0 cut 800 -> 50 and unprotected Slot 1 at 200, CutBody must remain reducible below 250.");
                    Assert.GreaterOrEqual(component.Entries[0].TargetTriangleCount, 50,
                        "CutBody must still respect its 50-triangle post-cut MaterialSlots floor.");

                    // Force total budget down to 50 to prove the exact 50-triangle post-cut floor is enforced (not ignored, not raw 250).
                    component.Entries[0].TargetTriangleCount = 250;
                    component.Entries[1].TargetTriangleCount = 338;
                    component.TargetTriangleCount = 50;
                    component.BuildTriangleReserve = 0;
                    inspector.serializedObject.Update();
                    adjustQuality.Invoke(inspector, new object[] { -1 });
                    Assert.AreEqual(50, component.Entries[0].TargetTriangleCount,
                        "Forcing budget to 50 must land CutBody at its exact 50-triangle post-cut MaterialSlots floor.");
                    Assert.AreEqual(0, component.Entries[1].TargetTriangleCount);

                    // 8. Live preview measurement with SourceSubMeshCounts ([50, 200]) and null SourceMesh enforces the exact
                    //    50-triangle post-cut floor AND respects exact-current-build precedence over preview when both are valid.
                    var prevType = typeof(Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview);
                    var sliderMapField = prevType.GetField("SliderMeasurements", BindingFlags.Static | BindingFlags.NonPublic);
                    var sliderMap = (System.Collections.IDictionary)sliderMapField.GetValue(null);
                    var sliderCtor = prevType.GetNestedType("SliderMeasurement", BindingFlags.NonPublic)
                        .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)[0];
                    preview.SetWithoutNotify(true);
                    var prevResp = new MeasuredMeshResponse(
                        0, 250, 250, 250,
                        n => Math.Min(250, Math.Max(0, n)),
                        ownedSource: null,
                        rendererInstanceId: rendererA.GetInstanceID(),
                        sourceMeshInstanceId: twoSubMesh.GetInstanceID(),
                        rendererReferencePath: component.Entries[0].RendererObjectReference.referencePath,
                        sourceMeshRevision: SourceMeshRevision.Capture(twoSubMesh),
                        sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(twoSubMesh),
                        sourceSubMeshCounts: new[] { 50, 200 });
                    var sliderKey = (component, 0);
                    var prevEntry = (IDisposable)sliderCtor.Invoke(new object[] { sliderKey, rendererA, new object(), prevResp, (Func<bool>)(() => true) });
                    sliderMap[sliderKey] = prevEntry;
                    try
                    {
                        CutMeshPreparation.Register(savedPrepare, savedCheck);
                        component.Entries[0].TargetTriangleCount = 250;
                        component.Entries[1].TargetTriangleCount = 338;
                        component.TargetTriangleCount = 50;
                        component.BuildTriangleReserve = 0;
                        inspector.serializedObject.Update();
                        adjustQuality.Invoke(inspector, new object[] { -1 });
                        Assert.AreEqual(50, component.Entries[0].TargetTriangleCount,
                            "Live preview measurement without owned SourceMesh must still enforce exact 50-triangle post-cut floor via SourceSubMeshCounts.");
                        Assert.AreEqual(0, component.Entries[1].TargetTriangleCount);

                        // Simultaneous valid exact build (SourceCount=120) and live preview (SourceCount=250):
                        // exact build must take precedence to stay aligned with QueueOutputEdit and displayed build output.
                        var snapBoth = captureAllocations.Invoke(inspector, null);
                        var entrySettingsBoth = (string[])snapBoth.GetType().GetField("EntrySettings").GetValue(snapBoth);
                        var avatarStateBoth = (string)snapBoth.GetType().GetField("AvatarState", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(snapBoth);
                        var setBoth = new MeasuredMeshSet
                        {
                            Settings = (string)snapBoth.GetType().GetField("Settings").GetValue(snapBoth),
                            AvatarState = avatarStateBoth,
                            InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                            ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                            EntrySettings = entrySettingsBoth,
                            EntryRendererIds = new[] { rendererA.GetInstanceID(), rendererB.GetInstanceID() },
                            EntryRendererPaths = new[]
                            {
                                component.Entries[0].RendererObjectReference.referencePath ?? string.Empty,
                                component.Entries[1].RendererObjectReference.referencePath ?? string.Empty,
                            },
                        };
                        var buildRespBoth = new MeasuredMeshResponse(
                            0, 120, 50, 50,
                            n => Math.Min(120, Math.Max(0, n)),
                            cutPrepared: true,
                            rendererInstanceId: rendererA.GetInstanceID(),
                            sourceMeshInstanceId: twoSubMesh.GetInstanceID(),
                            rendererReferencePath: component.Entries[0].RendererObjectReference.referencePath,
                            sourceMeshRevision: SourceMeshRevision.Capture(twoSubMesh),
                            sourceMeshFingerprint: SourceMeshRevision.ComputeContentFingerprint(twoSubMesh),
                            sourceSubMeshCounts: new[] { 40, 80 });
                        setBoth.Meshes[0] = buildRespBoth;
                        setBoth.ByRendererId[rendererA.GetInstanceID()] = (buildRespBoth, entrySettingsBoth[0]);
                        ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
                        type.GetField("measuredMeshes", Inst).SetValue(inspector, setBoth);

                        var bothArgs = new object[] { 0, snapBoth, 0, null, null, false };
                        Assert.IsTrue((bool)tryGetEffective.Invoke(inspector, bothArgs));
                        Assert.AreEqual(120, (int)bothArgs[2],
                            "Exact current build must take precedence over live preview when both are valid.");
                        CollectionAssert.AreEqual(new[] { 40, 80 }, (int[])bothArgs[4]);
                    }
                    finally
                    {
                        prevEntry.Dispose();
                        preview.SetWithoutNotify(false);
                    }
                }
                finally
                {
                    component.Entries[0].Fixed = false;
                    component.Entries[0].AllowBelowProtectionFloor = false;
                    component.Entries[0].ProtectedAreas.Clear();
                    goA.GetComponent<MeshFilter>().sharedMesh = savedMeshA;
                    Object.DestroyImmediate(twoSubMesh);
                }
            }
            finally
            {
                CutMeshPreparation.Register(savedPrepare, savedCheck);
                ((System.Collections.IDictionary)type.GetField("BuildAnalysisCache", Stat).GetValue(null)).Remove(key);
                SessionState.EraseString(key);
                Undo.ClearUndo(component);
                Object.DestroyImmediate(inspector);
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(meshA);
                Object.DestroyImmediate(meshB);
                LocalizationProvider.CurrentLocale = locale;
                preview.SetWithoutNotify(previewEnabled);
            }
        }

        internal static void Seed(UnityEditor.Editor inspector, int total, Func<int, int> response)
        {
            var type = inspector.GetType();
            var component = (MeshiaCascadingAvatarMeshSimplifier)inspector.target;
            Undo.FlushUndoRecordObjects();
            var snapshot = type.GetMethod("CaptureAllocations", Inst).Invoke(inspector, null);
            snapshot.GetType().GetField("Outputs").SetValue(snapshot, component.Entries.Select(e => response(e.TargetTriangleCount)).ToArray());
            var set = new MeasuredMeshSet
            {
                Settings = (string)snapshot.GetType().GetField("Settings").GetValue(snapshot),
                InputRevision = (int)type.GetField("meshInputRevision", Stat).GetValue(null),
                ExternalInputRevision = (int)type.GetField("externalInputRevision", Stat).GetValue(null),
                EntrySettings = (string[])snapshot.GetType().GetField("EntrySettings").GetValue(snapshot)
            };
            for (var i = 0; i < component.Entries.Count; i++)
            {
                var count = component.Entries[i].TargetTriangleCount;
                set.Meshes[i] = new MeasuredMeshResponse(i, 12, count, response(count), response,
                    evaluateAsync: n => Task.FromResult(response(n)));
            }
            ((MeasuredMeshSet)type.GetField("measuredMeshes", Inst).GetValue(inspector))?.Dispose();
            type.GetField("measuredMeshes", Inst).SetValue(inspector, set);
            var revision = (int)type.GetProperty("CurrentAnalysisRevision", Stat).GetValue(null);
            var result = Activator.CreateInstance(type.GetNestedType("BuildAnalysisResult", BindingFlags.NonPublic),
                Inst, null, new[] { (object)total, 24, revision, null, snapshot }, null);
            type.GetMethod("StoreBuildAnalysisResult", Stat).Invoke(null, new object[] { component, result });
        }

        private static void WithInspector(Action<MeshiaCascadingAvatarMeshSimplifier, UnityEditor.Editor> run)
            => WithInspectorAsync((component, inspector) =>
            {
                run(component, inspector);
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();

        private static async Task WithInspectorAsync(Func<MeshiaCascadingAvatarMeshSimplifier, UnityEditor.Editor, Task> run)
        {
            var preview = Editor.Preview.MeshiaCascadingAvatarMeshSimplifierPreview.PreviewControlNode.IsEnabled;
            var previewEnabled = preview.Value;
            // Use SetWithoutNotify so tests do not fire or clear NDMF's one-shot
            // TogglablePreviewNode.IsEnabled.OnChange handler or persist False into PreviewPrefs.
            preview.SetWithoutNotify(false);
            var locale = LocalizationProvider.CurrentLocale;
            LocalizationProvider.CurrentLocale = "en";
            var avatar = new GameObject("Measured budget fixture", typeof(nadena.dev.ndmf.runtime.components.NDMFAvatarRoot));
            for (var i = 0; i < 4; i++) GameObject.CreatePrimitive(PrimitiveType.Cube).transform.SetParent(avatar.transform);
            var settings = new GameObject("Settings"); settings.transform.SetParent(avatar.transform);
            var component = settings.AddComponent<MeshiaCascadingAvatarMeshSimplifier>();
            component.RefreshEntries(); component.TargetTriangleCount = 18;
            foreach (var entry in component.Entries) entry.TargetTriangleCount = 6;
            var inspector = UnityEditor.Editor.CreateEditor(component);
            var type = inspector.GetType();
            var key = (string)type.GetMethod("GetBuildAnalysisResultKey", Stat).Invoke(null, new object[] { component });
            try { await run(component, inspector); }
            finally
            {
                EditorUtility.ClearProgressBar();
                ((System.Collections.IDictionary)type.GetField("BuildAnalysisCache", Stat).GetValue(null)).Remove(key);
                SessionState.EraseString(key);
                if (component != null) Undo.ClearUndo(component);
                if (inspector != null) Object.DestroyImmediate(inspector);
                if (avatar != null) Object.DestroyImmediate(avatar);
                LocalizationProvider.CurrentLocale = locale;
                preview.SetWithoutNotify(previewEnabled);
            }
        }
    }
}
#endif
