#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.VisualRegression
{
    [Serializable]
    public sealed class VisualRegressionBaseline
    {
        public string BaselineVersion = "1.3.8";
        public int Resolution = VisualRegressionRenderer.DefaultResolution;
        public List<FixtureRunRecord> Runs = new List<FixtureRunRecord>();
    }

    [Serializable]
    public sealed class FixtureRunRecord
    {
        public string FixtureName = "";
        public float TargetRatio;
        public int SourceTriangles;
        public int RequestedTriangles;
        public int AchievedTriangles;
        public int OutputVertices;
        public string StopReason = "";
        public float SurfaceRms;
        public float SurfaceHausdorff;
        public float UvMappingRms;
        public float UvMappingP95;
        public float UncoveredSourceAreaRatio;
        public float PoseRms;
        public float BlendShapeRms;
        public List<ViewMetricRecord> Views = new List<ViewMetricRecord>();
    }

    [Serializable]
    public sealed class ViewMetricRecord
    {
        public string ViewName = "";
        public string PassMode = "";
        public float MeanPixelError;
        public float ForegroundMeanPixelError;
        public float P99PixelError;
        public int ChangedPixelCount;
        public int PokeThroughPixelCount;
        public string ReportImageFile = "";
    }

    public sealed class RegressionComparisonResult
    {
        public List<string> Regressions { get; } = new List<string>();
        public List<string> Improvements { get; } = new List<string>();
        public bool Passed => Regressions.Count == 0;
    }

    /// <summary>
    /// Executes synthetic visual regression fixtures, compares against recorded baselines,
    /// and optionally writes local diff heatmaps + an HTML report.
    /// </summary>
    public static class VisualRegressionRunner
    {
        public const string BaselineFileName = "baseline-1.3.8.json";

        public static string GetBaselineAssetPath()
        {
            var packageInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(VisualRegressionRunner).Assembly);
            if (packageInfo != null && !string.IsNullOrEmpty(packageInfo.resolvedPath))
            {
                return Path.Combine(packageInfo.resolvedPath, "Editor", "Tests", "VisualRegression", "Baselines", BaselineFileName);
            }

            return Path.Combine(Application.dataPath, "..", "Temp", BaselineFileName);
        }

        public static string GetDefaultReportDirectory()
        {
            var projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;
            return Path.Combine(projectRoot, "Temp", "MeshiaVisualRegression");
        }

        public static VisualRegressionBaseline RunAllSyntheticFixtures(bool writeReport = false, string? reportDir = null)
        {
            var result = new VisualRegressionBaseline
            {
                BaselineVersion = GetPackageVersion(),
                Resolution = VisualRegressionRenderer.DefaultResolution,
            };

            var targetReportDir = writeReport ? (reportDir ?? GetDefaultReportDirectory()) : null;
            if (!string.IsNullOrEmpty(targetReportDir))
            {
                Directory.CreateDirectory(targetReportDir);
            }

            var fixtures = VisualRegressionFixtures.CreateAll();
            using var renderer = new VisualRegressionRenderer(VisualRegressionRenderer.DefaultResolution);
            try
            {
                foreach (var fixture in fixtures)
                {
                    foreach (var ratio in fixture.TargetRatios)
                    {
                        var record = EvaluateFixtureAtRatio(renderer, fixture, ratio, fixture.DefaultOptions, targetReportDir);
                        result.Runs.Add(record);
                    }
                }
            }
            finally
            {
                foreach (var fixture in fixtures)
                {
                    fixture.Dispose();
                }
            }

            if (!string.IsNullOrEmpty(targetReportDir))
            {
                WriteHtmlReport(result, targetReportDir!);
            }

            return result;
        }

        public static FixtureRunRecord EvaluateFixtureAtRatio(
            VisualRegressionRenderer renderer,
            FixtureCase fixture,
            float targetRatio,
            MeshSimplifierOptions options,
            string? reportDir = null,
            FaQemInputs? faQemInputs = null)
        {
            var sourceTriCount = fixture.PrimaryMesh.triangles.Length / 3;
            var requestedTris = Math.Max(4, Mathf.RoundToInt(sourceTriCount * targetRatio));
            var target = new MeshSimplificationTarget
            {
                Kind = MeshSimplificationTargetKind.FaQemTriangleCount,
                Value = requestedTris,
            };

            var output = new Mesh { name = fixture.Name + "_Simplified", hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var report = MeshSimplifier.SimplifyWithReport(fixture.PrimaryMesh, target, options, null, output, null, faQemInputs);

                var geom = VisualRegressionMetrics.ComputeGeometryMetrics(
                    fixture.PrimaryMesh,
                    output,
                    fixture.BentBoneMatrices,
                    fixture.ActiveBlendShapeName,
                    fixture.ActiveBlendShapeWeight);

                var record = new FixtureRunRecord
                {
                    FixtureName = fixture.Name,
                    TargetRatio = targetRatio,
                    SourceTriangles = sourceTriCount,
                    RequestedTriangles = requestedTris,
                    AchievedTriangles = output.triangles.Length / 3,
                    OutputVertices = output.vertexCount,
                    StopReason = report.FaQemTermination.ToString(),
                    SurfaceRms = RoundMetric(geom.SurfaceRms),
                    SurfaceHausdorff = RoundMetric(geom.SurfaceHausdorff),
                    UvMappingRms = RoundMetric(geom.UvMappingRms),
                    UvMappingP95 = RoundMetric(geom.UvMappingP95),
                    UncoveredSourceAreaRatio = RoundMetric(geom.UncoveredSourceAreaRatio),
                    PoseRms = RoundMetric(geom.PoseRms),
                    BlendShapeRms = RoundMetric(geom.BlendShapeRms),
                };

                foreach (var view in fixture.Views)
                {
                    var refFrame = renderer.RenderMesh(fixture.PrimaryMesh, view, fixture.DoubleSided, fixture.InnerLayerMesh);
                    var simpFrame = renderer.RenderMesh(output, view, fixture.DoubleSided, fixture.InnerLayerMesh);
                    record.Views.Add(BuildViewRecord(fixture.Name, targetRatio, view.Name, view.PassMode, refFrame, simpFrame, reportDir));
                }

                if (fixture.BentBoneMatrices != null)
                {
                    var bentView = new CameraViewSpec("BentPoseNormal", new Vector3(0f, 0.15f, 1.35f), new Vector3(0f, 0.10f, 0f), 42f, RenderPassMode.WorldNormal);
                    var refBent = VisualRegressionRenderer.CreateDeformedMeshCopy(fixture.PrimaryMesh, fixture.BentBoneMatrices, null, 0f);
                    var simpBent = VisualRegressionRenderer.CreateDeformedMeshCopy(output, fixture.BentBoneMatrices, null, 0f);
                    try
                    {
                        var refFrame = renderer.RenderMesh(refBent, bentView, fixture.DoubleSided);
                        var simpFrame = renderer.RenderMesh(simpBent, bentView, fixture.DoubleSided);
                        record.Views.Add(BuildViewRecord(fixture.Name, targetRatio, bentView.Name, bentView.PassMode, refFrame, simpFrame, reportDir));
                    }
                    finally
                    {
                        Object.DestroyImmediate(refBent);
                        Object.DestroyImmediate(simpBent);
                    }
                }

                if (!string.IsNullOrEmpty(fixture.ActiveBlendShapeName) && Mathf.Abs(fixture.ActiveBlendShapeWeight) > 1e-4f)
                {
                    var bsView = new CameraViewSpec("ActiveBlendShapeNormal", new Vector3(0f, 0f, 1.35f), Vector3.zero, 38f, RenderPassMode.WorldNormal);
                    var refShaped = VisualRegressionRenderer.CreateDeformedMeshCopy(fixture.PrimaryMesh, null, fixture.ActiveBlendShapeName, fixture.ActiveBlendShapeWeight);
                    var simpShaped = VisualRegressionRenderer.CreateDeformedMeshCopy(output, null, fixture.ActiveBlendShapeName, fixture.ActiveBlendShapeWeight);
                    try
                    {
                        var refFrame = renderer.RenderMesh(refShaped, bsView, fixture.DoubleSided);
                        var simpFrame = renderer.RenderMesh(simpShaped, bsView, fixture.DoubleSided);
                        record.Views.Add(BuildViewRecord(fixture.Name, targetRatio, bsView.Name, bsView.PassMode, refFrame, simpFrame, reportDir));
                    }
                    finally
                    {
                        Object.DestroyImmediate(refShaped);
                        Object.DestroyImmediate(simpShaped);
                    }
                }

                return record;
            }
            finally
            {
                Object.DestroyImmediate(output);
            }
        }

        public static VisualRegressionBaseline LoadBaseline(string? path = null)
        {
            var resolved = path ?? GetBaselineAssetPath();
            if (!File.Exists(resolved))
            {
                throw new FileNotFoundException($"Visual regression baseline not found at {resolved}");
            }

            var json = File.ReadAllText(resolved, Encoding.UTF8);
            return JsonUtility.FromJson<VisualRegressionBaseline>(json);
        }

        public static string SaveBaseline(VisualRegressionBaseline baseline, string? path = null)
        {
            var resolved = path ?? GetBaselineAssetPath();
            var dir = Path.GetDirectoryName(resolved);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            // Clear ephemeral report file paths before recording canonical baseline JSON.
            foreach (var run in baseline.Runs)
            {
                foreach (var view in run.Views)
                {
                    view.ReportImageFile = "";
                }
            }

            var json = JsonUtility.ToJson(baseline, prettyPrint: true) + "\n";
            File.WriteAllText(resolved, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return resolved;
        }

        public static string RecordCurrentBaselineAndWriteReport()
        {
            var reportDir = GetDefaultReportDirectory();
            var current = RunAllSyntheticFixtures(writeReport: true, reportDir: reportDir);
            var saved = SaveBaseline(current);
            return $"Saved baseline ({current.Runs.Count} runs) to {saved} and report to {reportDir}";
        }

        public static RegressionComparisonResult CompareAgainstBaseline(
            VisualRegressionBaseline current,
            VisualRegressionBaseline baseline)
        {
            var result = new RegressionComparisonResult();
            var baseLookup = baseline.Runs.ToDictionary(r => MakeRunKey(r.FixtureName, r.TargetRatio));

            foreach (var run in current.Runs)
            {
                var key = MakeRunKey(run.FixtureName, run.TargetRatio);
                if (!baseLookup.TryGetValue(key, out var expected))
                {
                    result.Regressions.Add($"[{key}] Missing from baseline.");
                    continue;
                }

                // Geometry metrics are CPU-deterministic: tight relative + absolute tolerances.
                CheckMetric(result, key, "SurfaceRms", run.SurfaceRms, expected.SurfaceRms, absTol: 0.00015f, relTol: 0.03f);
                CheckMetric(result, key, "SurfaceHausdorff", run.SurfaceHausdorff, expected.SurfaceHausdorff, absTol: 0.0005f, relTol: 0.05f);
                CheckMetric(result, key, "UvMappingRms", run.UvMappingRms, expected.UvMappingRms, absTol: 0.0003f, relTol: 0.05f);
                CheckMetric(result, key, "UvMappingP95", run.UvMappingP95, expected.UvMappingP95, absTol: 0.0005f, relTol: 0.05f);
                CheckMetric(result, key, "UncoveredSourceAreaRatio", run.UncoveredSourceAreaRatio, expected.UncoveredSourceAreaRatio, absTol: 0.002f, relTol: 0.05f);
                CheckMetric(result, key, "PoseRms", run.PoseRms, expected.PoseRms, absTol: 0.0002f, relTol: 0.04f);
                CheckMetric(result, key, "BlendShapeRms", run.BlendShapeRms, expected.BlendShapeRms, absTol: 0.0002f, relTol: 0.04f);

                // Rendered pixel metrics allow slight GPU/driver rasterization tolerance.
                var expectedViews = expected.Views.ToDictionary(v => v.ViewName);
                foreach (var view in run.Views)
                {
                    if (!expectedViews.TryGetValue(view.ViewName, out var expView))
                    {
                        result.Regressions.Add($"[{key}/{view.ViewName}] View missing from baseline.");
                        continue;
                    }

                    if (view.PassMode == nameof(RenderPassMode.ClipCheck))
                    {
                        var allowedPoke = Math.Max(expView.PokeThroughPixelCount + 12, Mathf.CeilToInt(expView.PokeThroughPixelCount * 1.05f));
                        if (view.PokeThroughPixelCount > allowedPoke)
                        {
                            result.Regressions.Add($"[{key}/{view.ViewName}] PokeThroughPixelCount regressed: {expView.PokeThroughPixelCount} -> {view.PokeThroughPixelCount} (max {allowedPoke})");
                        }
                        else if (view.PokeThroughPixelCount + 12 < expView.PokeThroughPixelCount)
                        {
                            result.Improvements.Add($"[{key}/{view.ViewName}] PokeThroughPixelCount improved: {expView.PokeThroughPixelCount} -> {view.PokeThroughPixelCount}");
                        }
                    }
                    else
                    {
                        CheckMetric(result, $"{key}/{view.ViewName}", "MeanPixelError", view.MeanPixelError, expView.MeanPixelError, absTol: 0.25f, relTol: 0.08f);
                        CheckMetric(result, $"{key}/{view.ViewName}", "P99PixelError", view.P99PixelError, expView.P99PixelError, absTol: 2.0f, relTol: 0.10f);
                    }
                }
            }

            return result;
        }

        public static string FormatSummaryTable(VisualRegressionBaseline baseline)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Fixture | Target | Tris (Src->Out) | SurfRMS | Hausd | UvRMS | Uncov | PoseRMS | BsRMS | MaxMeanPx | MaxP99Px | MaxPokePx");
            foreach (var r in baseline.Runs)
            {
                var maxMeanPx = r.Views.Count > 0 ? r.Views.Max(v => v.MeanPixelError) : 0f;
                var maxP99Px = r.Views.Count > 0 ? r.Views.Max(v => v.P99PixelError) : 0f;
                var maxPokePx = r.Views.Count > 0 ? r.Views.Max(v => v.PokeThroughPixelCount) : 0;
                sb.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} | {1:P0} | {2}->{3} | {4:F5} | {5:F5} | {6:F5} | {7:F4} | {8:F5} | {9:F5} | {10:F2} | {11:F1} | {12}",
                    r.FixtureName,
                    r.TargetRatio,
                    r.SourceTriangles,
                    r.AchievedTriangles,
                    r.SurfaceRms,
                    r.SurfaceHausdorff,
                    r.UvMappingRms,
                    r.UncoveredSourceAreaRatio,
                    r.PoseRms,
                    r.BlendShapeRms,
                    maxMeanPx,
                    maxP99Px,
                    maxPokePx));
            }

            return sb.ToString();
        }

        private static ViewMetricRecord BuildViewRecord(
            string fixtureName,
            float targetRatio,
            string viewName,
            RenderPassMode mode,
            RenderedFrame refFrame,
            RenderedFrame simpFrame,
            string? reportDir)
        {
            var diff = VisualRegressionMetrics.ComputeImageDiff(refFrame.Pixels, simpFrame.Pixels, mode);
            var imageFile = "";
            if (!string.IsNullOrEmpty(reportDir))
            {
                imageFile = $"{fixtureName}_{Mathf.RoundToInt(targetRatio * 100f)}pct_{viewName}.png";
                var png = VisualRegressionRenderer.BuildSideBySideDiffPng(refFrame, simpFrame, mode);
                File.WriteAllBytes(Path.Combine(reportDir, imageFile), png);
            }

            return new ViewMetricRecord
            {
                ViewName = viewName,
                PassMode = mode.ToString(),
                MeanPixelError = RoundMetric(diff.MeanPixelError),
                ForegroundMeanPixelError = RoundMetric(diff.ForegroundMeanPixelError),
                P99PixelError = RoundMetric(diff.P99PixelError),
                ChangedPixelCount = diff.ChangedPixelCount,
                PokeThroughPixelCount = diff.PokeThroughPixelCount,
                ReportImageFile = imageFile,
            };
        }

        private static void CheckMetric(
            RegressionComparisonResult result,
            string scope,
            string metricName,
            float actual,
            float expected,
            float absTol,
            float relTol)
        {
            var limit = expected + Math.Max(absTol, expected * relTol);
            if (actual > limit)
            {
                result.Regressions.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "[{0}] {1} regressed: {2:F5} -> {3:F5} (limit {4:F5})",
                    scope,
                    metricName,
                    expected,
                    actual,
                    limit));
            }
            else if (actual + Math.Max(absTol, expected * relTol) < expected)
            {
                result.Improvements.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "[{0}] {1} improved: {2:F5} -> {3:F5}",
                    scope,
                    metricName,
                    expected,
                    actual));
            }
        }

        private static void WriteHtmlReport(VisualRegressionBaseline baseline, string reportDir)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>Meshia Visual Regression Report</title>");
            sb.AppendLine("<style>body{font:14px/1.5 system-ui,sans-serif;background:#131126;color:#f4f3fc;margin:24px}table{border-collapse:collapse;width:100%;margin-bottom:24px}th,td{border:1px solid #39316b;padding:6px 10px;text-align:left}th{background:#1c1938}img{max-width:540px;border:1px solid #39316b;border-radius:6px;display:block;margin-top:4px}.views{display:flex;flex-wrap:wrap;gap:14px;margin-bottom:24px}.card{background:#1c1938;border:1px solid #39316b;border-radius:8px;padding:10px}</style>");
            sb.AppendLine($"<h1>Meshia Visual Regression Report (v{baseline.BaselineVersion}, {baseline.Resolution}px)</h1>");
            sb.AppendLine("<table><thead><tr><th>Fixture</th><th>Target</th><th>Tris</th><th>Stop</th><th>SurfRMS</th><th>Hausdorff</th><th>UvRMS</th><th>UvP95</th><th>Uncov</th><th>PoseRMS</th><th>BsRMS</th></tr></thead><tbody>");
            foreach (var r in baseline.Runs)
            {
                sb.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "<tr><td>{0}</td><td>{1:P0}</td><td>{2} &rarr; {3} (req {4})</td><td>{5}</td><td>{6:F5}</td><td>{7:F5}</td><td>{8:F5}</td><td>{9:F5}</td><td>{10:F4}</td><td>{11:F5}</td><td>{12:F5}</td></tr>",
                    r.FixtureName,
                    r.TargetRatio,
                    r.SourceTriangles,
                    r.AchievedTriangles,
                    r.RequestedTriangles,
                    r.StopReason,
                    r.SurfaceRms,
                    r.SurfaceHausdorff,
                    r.UvMappingRms,
                    r.UvMappingP95,
                    r.UncoveredSourceAreaRatio,
                    r.PoseRms,
                    r.BlendShapeRms));
            }

            sb.AppendLine("</tbody></table>");
            foreach (var r in baseline.Runs)
            {
                sb.AppendLine($"<h2>{r.FixtureName} — {Mathf.RoundToInt(r.TargetRatio * 100f)}% ({r.SourceTriangles} &rarr; {r.AchievedTriangles} tris)</h2><div class=\"views\">");
                foreach (var v in r.Views)
                {
                    sb.AppendLine("<div class=\"card\">");
                    sb.AppendLine(string.Format(
                        CultureInfo.InvariantCulture,
                        "<div><strong>{0}</strong> ({1}) — mean {2:F2}, fgMean {3:F2}, p99 {4:F1}, changed {5}, poke {6}</div>",
                        v.ViewName,
                        v.PassMode,
                        v.MeanPixelError,
                        v.ForegroundMeanPixelError,
                        v.P99PixelError,
                        v.ChangedPixelCount,
                        v.PokeThroughPixelCount));
                    if (!string.IsNullOrEmpty(v.ReportImageFile))
                    {
                        sb.AppendLine($"<img src=\"{v.ReportImageFile}\" alt=\"{r.FixtureName} {v.ViewName}\">");
                    }

                    sb.AppendLine("</div>");
                }

                sb.AppendLine("</div>");
            }

            sb.AppendLine("</html>");
            File.WriteAllText(Path.Combine(reportDir, "index.html"), sb.ToString(), Encoding.UTF8);
            File.WriteAllText(Path.Combine(reportDir, "metrics.json"), JsonUtility.ToJson(baseline, prettyPrint: true) + "\n", Encoding.UTF8);
        }

        private static string MakeRunKey(string fixtureName, float targetRatio) =>
            $"{fixtureName}@{Mathf.RoundToInt(targetRatio * 100f)}%";

        private static float RoundMetric(float value) =>
            (float)Math.Round(value, 6, MidpointRounding.AwayFromZero);

        private static string GetPackageVersion()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(VisualRegressionRunner).Assembly);
            return pkg != null && !string.IsNullOrEmpty(pkg.version) ? pkg.version : "dev";
        }
    }
}
