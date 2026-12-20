#nullable enable
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.VisualRegression
{
    [Category("VisualRegression")]
    public sealed class VisualRegressionTests
    {
        [Test]
        public void ShouldMatchRecordedBaselineMetrics()
        {
            var baselinePath = VisualRegressionRunner.GetBaselineAssetPath();
            Assert.That(File.Exists(baselinePath), Is.True, $"Baseline JSON missing at {baselinePath}");

            var baseline = VisualRegressionRunner.LoadBaseline(baselinePath);
            var current = VisualRegressionRunner.RunAllSyntheticFixtures(writeReport: false);
            var comparison = VisualRegressionRunner.CompareAgainstBaseline(current, baseline);

            TestContext.WriteLine(VisualRegressionRunner.FormatSummaryTable(current));
            if (comparison.Improvements.Count > 0)
            {
                TestContext.WriteLine("Improvements over baseline:\n" + string.Join("\n", comparison.Improvements));
            }

            Assert.That(
                comparison.Passed,
                Is.True,
                "Visual regression detected:\n" + string.Join("\n", comparison.Regressions));
        }

        [Test]
        public void ShouldReproduceKnownHistoricalRegressions()
        {
            using var renderer = new VisualRegressionRenderer(VisualRegressionRenderer.DefaultResolution);

            // 1. OpenStrapTip: PreserveBorderEdges OFF should visibly open/retract the strap tip vs ON.
            using (var strap = VisualRegressionFixtures.CreateOpenStrapTip())
            {
                var safeOptions = strap.DefaultOptions;
                safeOptions.PreserveBorderEdges = true;
                var brokenOptions = strap.DefaultOptions;
                brokenOptions.PreserveBorderEdges = false;

                var safeRun = VisualRegressionRunner.EvaluateFixtureAtRatio(renderer, strap, 0.30f, safeOptions);
                var brokenRun = VisualRegressionRunner.EvaluateFixtureAtRatio(renderer, strap, 0.30f, brokenOptions);
                var safeTipPx = safeRun.Views.First(v => v.ViewName == "TipCloseUp").MeanPixelError;
                var brokenTipPx = brokenRun.Views.First(v => v.ViewName == "TipCloseUp").MeanPixelError;

                TestContext.WriteLine($"OpenStrapTip 30%: border ON (uncov={safeRun.UncoveredSourceAreaRatio:F4}, hausd={safeRun.SurfaceHausdorff:F5}, tipPx={safeTipPx:F2}) vs " +
                                      $"OFF (uncov={brokenRun.UncoveredSourceAreaRatio:F4}, hausd={brokenRun.SurfaceHausdorff:F5}, tipPx={brokenTipPx:F2})");
                Assert.That(
                    brokenRun.SurfaceHausdorff > safeRun.SurfaceHausdorff * 1.5f || brokenTipPx > safeTipPx + 0.5f,
                    Is.True,
                    "Disabling PreserveBorderEdges on OpenStrapTip must produce a measurable regression.");
            }

            // 2. MirroredTiledUvPatch: disabling ExperimentalUvEnabled should worsen UV mapping / UV-checker error.
            using (var uvPatch = VisualRegressionFixtures.CreateMirroredTiledUvPatch())
            {
                var uvOn = uvPatch.DefaultOptions;
                uvOn.FaQem.ExperimentalUvEnabled = true;
                var uvOff = uvPatch.DefaultOptions;
                uvOff.FaQem.ExperimentalUvEnabled = false;

                var onRun = VisualRegressionRunner.EvaluateFixtureAtRatio(renderer, uvPatch, 0.30f, uvOn);
                var offRun = VisualRegressionRunner.EvaluateFixtureAtRatio(renderer, uvPatch, 0.30f, uvOff);
                var onUvPx = onRun.Views.First(v => v.ViewName == "FrontUv").MeanPixelError;
                var offUvPx = offRun.Views.First(v => v.ViewName == "FrontUv").MeanPixelError;

                TestContext.WriteLine($"MirroredTiledUvPatch 30%: UV ON (uvRms={onRun.UvMappingRms:F5}, px={onUvPx:F2}) vs " +
                                      $"UV OFF (uvRms={offRun.UvMappingRms:F5}, px={offUvPx:F2})");
                Assert.That(
                    offRun.UvMappingRms > onRun.UvMappingRms * 1.15f || offUvPx > onUvPx + 0.5f,
                    Is.True,
                    "Disabling ExperimentalUvEnabled on MirroredTiledUvPatch must produce measurable UV drift.");
            }

            // 3. Disabling the surface envelope (MaxSurfaceDeviation = 0) at aggressive target must fail the regression comparator.
            using (var cylinder = VisualRegressionFixtures.CreateSplitSeamCylinder())
            {
                var guardedOptions = cylinder.DefaultOptions;
                guardedOptions.FaQem.MaxSurfaceDeviation = 0.002f;
                var unguardedOptions = cylinder.DefaultOptions;
                unguardedOptions.FaQem.MaxSurfaceDeviation = 0f;
                unguardedOptions.FaQem.PreserveAttributeSeams = false;
                unguardedOptions.PreserveBorderEdges = false;

                var guardedRun = VisualRegressionRunner.EvaluateFixtureAtRatio(renderer, cylinder, 0.15f, guardedOptions);
                var unguardedRun = VisualRegressionRunner.EvaluateFixtureAtRatio(renderer, cylinder, 0.15f, unguardedOptions);
                var fakeBaseline = new VisualRegressionBaseline { Runs = { guardedRun } };
                var brokenCurrent = new VisualRegressionBaseline { Runs = { unguardedRun } };
                var comparison = VisualRegressionRunner.CompareAgainstBaseline(brokenCurrent, fakeBaseline);

                TestContext.WriteLine($"Envelope check 15%: guarded (tris={guardedRun.AchievedTriangles}, rms={guardedRun.SurfaceRms:F5}, hausd={guardedRun.SurfaceHausdorff:F5}) vs " +
                                      $"unguarded (tris={unguardedRun.AchievedTriangles}, rms={unguardedRun.SurfaceRms:F5}, hausd={unguardedRun.SurfaceHausdorff:F5})");
                Assert.That(comparison.Passed, Is.False, "Disabling surface envelope protection must trigger regression failure.");
            }
        }

        [Test]
        public void ShouldBeDeterministicAcrossConsecutiveRuns()
        {
            using var renderer = new VisualRegressionRenderer(VisualRegressionRenderer.DefaultResolution);
            using var fixture = VisualRegressionFixtures.CreateSplitSeamCylinder();

            var first = VisualRegressionRunner.EvaluateFixtureAtRatio(renderer, fixture, 0.50f, fixture.DefaultOptions);
            var second = VisualRegressionRunner.EvaluateFixtureAtRatio(renderer, fixture, 0.50f, fixture.DefaultOptions);

            Assert.That(second.AchievedTriangles, Is.EqualTo(first.AchievedTriangles));
            Assert.That(second.SurfaceRms, Is.EqualTo(first.SurfaceRms));
            Assert.That(second.SurfaceHausdorff, Is.EqualTo(first.SurfaceHausdorff));
            Assert.That(second.UvMappingRms, Is.EqualTo(first.UvMappingRms));
            Assert.That(second.UncoveredSourceAreaRatio, Is.EqualTo(first.UncoveredSourceAreaRatio));
            Assert.That(second.Views.Count, Is.EqualTo(first.Views.Count));
            for (var i = 0; i < first.Views.Count; i++)
            {
                Assert.That(second.Views[i].MeanPixelError, Is.EqualTo(first.Views[i].MeanPixelError).Within(0.01f));
                Assert.That(second.Views[i].P99PixelError, Is.EqualTo(first.Views[i].P99PixelError).Within(0.01f));
                Assert.That(second.Views[i].ChangedPixelCount, Is.EqualTo(first.Views[i].ChangedPixelCount));
            }
        }
    }
}
