#if ENABLE_MODULAR_AVATAR
using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Meshia.MeshSimplification.Ndmf.Editor;
using Meshia.MeshSimplification.Editor.Localization;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Meshia.MeshSimplification.Ndmf.Tests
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
