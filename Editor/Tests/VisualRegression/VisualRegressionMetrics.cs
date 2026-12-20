#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.VisualRegression
{
    public struct ImageDiffMetrics
    {
        public float MeanPixelError;
        public float ForegroundMeanPixelError;
        public float P99PixelError;
        public int ChangedPixelCount;
        public int ForegroundPixelCount;
        public int PokeThroughPixelCount;
    }

    public struct GeometryMetrics
    {
        public float SurfaceRms;
        public float SurfaceHausdorff;
        public float UvMappingRms;
        public float UvMappingP95;
        public float UncoveredSourceAreaRatio;
        public float PoseRms;
        public float BlendShapeRms;
    }

    /// <summary>
    /// Deterministic geometric and rendered-image diff metrics used to evaluate simplification quality.
    /// </summary>
    public static class VisualRegressionMetrics
    {
        public static readonly Color32 BackgroundColor = new Color32(18, 22, 30, 255);
        private const int ChangedChannelThreshold = 2;

        public static ImageDiffMetrics ComputeImageDiff(Color32[] referencePixels, Color32[] simplifiedPixels, RenderPassMode mode)
        {
            if (referencePixels.Length != simplifiedPixels.Length)
            {
                throw new ArgumentException("Reference and simplified buffers must have identical dimensions.");
            }

            var totalCount = referencePixels.Length;
            if (totalCount == 0)
            {
                return default;
            }

            if (mode == RenderPassMode.ClipCheck)
            {
                var pokeCount = 0;
                var refPokeCount = 0;
                for (var i = 0; i < totalCount; i++)
                {
                    if (IsMagentaPokeThrough(simplifiedPixels[i]))
                    {
                        pokeCount++;
                    }

                    if (IsMagentaPokeThrough(referencePixels[i]))
                    {
                        refPokeCount++;
                    }
                }

                return new ImageDiffMetrics
                {
                    MeanPixelError = 0f,
                    ForegroundMeanPixelError = 0f,
                    P99PixelError = 0f,
                    ChangedPixelCount = Math.Abs(pokeCount - refPokeCount),
                    ForegroundPixelCount = 0,
                    PokeThroughPixelCount = pokeCount,
                };
            }

            double totalErrorSum = 0.0;
            double foregroundErrorSum = 0.0;
            var changedCount = 0;
            var foregroundErrors = new List<float>(totalCount / 2);

            for (var i = 0; i < totalCount; i++)
            {
                var a = referencePixels[i];
                var b = simplifiedPixels[i];
                var dr = Math.Abs(a.r - b.r);
                var dg = Math.Abs(a.g - b.g);
                var db = Math.Abs(a.b - b.b);
                var meanErr = (dr + dg + db) / 3f;
                totalErrorSum += meanErr;

                var maxDiff = Math.Max(dr, Math.Max(dg, db));
                if (maxDiff > ChangedChannelThreshold)
                {
                    changedCount++;
                }

                if (!IsBackground(a) || !IsBackground(b))
                {
                    foregroundErrorSum += meanErr;
                    foregroundErrors.Add(meanErr);
                }
            }

            foregroundErrors.Sort();
            var p99 = 0f;
            if (foregroundErrors.Count > 0)
            {
                var p99Index = Math.Min(foregroundErrors.Count - 1, (int)Math.Floor(0.99 * (foregroundErrors.Count - 1)));
                p99 = foregroundErrors[p99Index];
            }

            return new ImageDiffMetrics
            {
                MeanPixelError = (float)(totalErrorSum / totalCount),
                ForegroundMeanPixelError = foregroundErrors.Count > 0 ? (float)(foregroundErrorSum / foregroundErrors.Count) : 0f,
                P99PixelError = p99,
                ChangedPixelCount = changedCount,
                ForegroundPixelCount = foregroundErrors.Count,
                PokeThroughPixelCount = 0,
            };
        }

        public static GeometryMetrics ComputeGeometryMetrics(
            Mesh source,
            Mesh output,
            Matrix4x4[]? bentBoneMatrices = null,
            string? activeBlendShapeName = null,
            float activeBlendShapeWeight = 0f)
        {
            var srcVerts = source.vertices;
            var srcUvs = source.uv;
            var srcTris = source.triangles;
            var outVerts = output.vertices;
            var outUvs = output.uv;
            var outTris = output.triangles;

            var diag = Math.Max(source.bounds.size.magnitude, 1e-5f);
            if (srcTris.Length < 3 || outTris.Length < 3)
            {
                return new GeometryMetrics
                {
                    SurfaceRms = 1f,
                    SurfaceHausdorff = 1f,
                    UvMappingRms = 1f,
                    UvMappingP95 = 1f,
                    UncoveredSourceAreaRatio = 1f,
                    PoseRms = bentBoneMatrices != null ? 1f : 0f,
                    BlendShapeRms = !string.IsNullOrEmpty(activeBlendShapeName) ? 1f : 0f,
                };
            }

            var hasUv = srcUvs.Length == srcVerts.Length && outUvs.Length == outVerts.Length && srcUvs.Length > 0;
            var uncoveredThreshold = 0.015f * diag;
            var srcTriBounds = BuildTriangleBounds(srcVerts, srcTris);
            var outTriBounds = BuildTriangleBounds(outVerts, outTris);

            // Source -> Output sampled on triangle centroids (area weighted)
            double weightedSqDistSum = 0.0;
            double totalArea = 0.0;
            double uncoveredArea = 0.0;
            var maxDist = 0f;
            var uvErrors = new List<float>(srcTris.Length / 3);
            double uvSqSum = 0.0;

            var srcTriCount = srcTris.Length / 3;
            for (var t = 0; t < srcTriCount; t++)
            {
                var i0 = srcTris[t * 3];
                var i1 = srcTris[t * 3 + 1];
                var i2 = srcTris[t * 3 + 2];
                var a = srcVerts[i0];
                var b = srcVerts[i1];
                var c = srcVerts[i2];
                var area = 0.5f * Vector3.Cross(b - a, c - a).magnitude;
                if (area <= 1e-12f)
                {
                    continue;
                }

                var centroid = (a + b + c) / 3f;
                var dist = ClosestPointOnMesh(centroid, outVerts, outTris, outTriBounds, out var bestTri, out var bestBary);
                totalArea += area;
                weightedSqDistSum += area * dist * dist;
                if (dist > maxDist)
                {
                    maxDist = dist;
                }

                if (dist > uncoveredThreshold)
                {
                    uncoveredArea += area;
                }

                if (hasUv)
                {
                    var srcUv = (srcUvs[i0] + srcUvs[i1] + srcUvs[i2]) / 3f;
                    var bestUvErr = BestUvErrorNearPoint(centroid, srcUv, dist, outVerts, outUvs, outTris, outTriBounds, bestTri, bestBary);
                    uvErrors.Add(bestUvErr);
                    uvSqSum += bestUvErr * bestUvErr;
                }
            }

            // Output -> Source sampled on output vertices
            double outSqDistSum = 0.0;
            var outSampleCount = 0;
            for (var i = 0; i < outVerts.Length; i++)
            {
                var dist = ClosestPointOnMesh(outVerts[i], srcVerts, srcTris, srcTriBounds, out _, out _);
                outSqDistSum += dist * dist;
                outSampleCount++;
                if (dist > maxDist)
                {
                    maxDist = dist;
                }
            }

            var srcRms = totalArea > 0.0 ? Math.Sqrt(weightedSqDistSum / totalArea) : 0.0;
            var outRms = outSampleCount > 0 ? Math.Sqrt(outSqDistSum / outSampleCount) : 0.0;
            var combinedRms = Math.Sqrt(0.5 * (srcRms * srcRms + outRms * outRms)) / diag;

            var uvRms = 0f;
            var uvP95 = 0f;
            if (uvErrors.Count > 0)
            {
                uvRms = (float)Math.Sqrt(uvSqSum / uvErrors.Count);
                uvErrors.Sort();
                var p95Idx = Math.Min(uvErrors.Count - 1, (int)Math.Floor(0.95 * (uvErrors.Count - 1)));
                uvP95 = uvErrors[p95Idx];
            }

            var poseRms = 0f;
            if (bentBoneMatrices != null && source.boneWeights.Length == srcVerts.Length && output.boneWeights.Length == outVerts.Length)
            {
                poseRms = ComputeBentPoseRms(source, output, bentBoneMatrices) / diag;
            }

            var blendShapeRms = 0f;
            if (!string.IsNullOrEmpty(activeBlendShapeName) && Mathf.Abs(activeBlendShapeWeight) > 1e-4f)
            {
                var srcShaped = ApplyBlendShapePositions(source, activeBlendShapeName!, activeBlendShapeWeight);
                var outShaped = ApplyBlendShapePositions(output, activeBlendShapeName!, activeBlendShapeWeight);
                if (srcShaped != null && outShaped != null)
                {
                    blendShapeRms = ComputeSurfaceVertexRms(srcShaped, srcTris, outShaped, outTris) / diag;
                }
            }

            return new GeometryMetrics
            {
                SurfaceRms = (float)combinedRms,
                SurfaceHausdorff = maxDist / diag,
                UvMappingRms = uvRms,
                UvMappingP95 = uvP95,
                UncoveredSourceAreaRatio = totalArea > 0.0 ? (float)(uncoveredArea / totalArea) : 0f,
                PoseRms = poseRms,
                BlendShapeRms = blendShapeRms,
            };
        }

        public static Vector3[] SkinPositions(Mesh mesh, Matrix4x4[] boneMatrices)
        {
            var vertices = mesh.vertices;
            var weights = mesh.boneWeights;
            var bindposes = mesh.bindposes;
            var result = new Vector3[vertices.Length];
            var skinMatrices = new Matrix4x4[boneMatrices.Length];
            for (var i = 0; i < boneMatrices.Length; i++)
            {
                skinMatrices[i] = i < bindposes.Length ? boneMatrices[i] * bindposes[i] : boneMatrices[i];
            }

            for (var i = 0; i < vertices.Length; i++)
            {
                var p = vertices[i];
                var w = weights[i];
                var acc = Vector3.zero;
                if (w.weight0 > 0f && w.boneIndex0 < skinMatrices.Length)
                {
                    acc += skinMatrices[w.boneIndex0].MultiplyPoint3x4(p) * w.weight0;
                }

                if (w.weight1 > 0f && w.boneIndex1 < skinMatrices.Length)
                {
                    acc += skinMatrices[w.boneIndex1].MultiplyPoint3x4(p) * w.weight1;
                }

                if (w.weight2 > 0f && w.boneIndex2 < skinMatrices.Length)
                {
                    acc += skinMatrices[w.boneIndex2].MultiplyPoint3x4(p) * w.weight2;
                }

                if (w.weight3 > 0f && w.boneIndex3 < skinMatrices.Length)
                {
                    acc += skinMatrices[w.boneIndex3].MultiplyPoint3x4(p) * w.weight3;
                }

                result[i] = acc;
            }

            return result;
        }

        public static Vector3[]? ApplyBlendShapePositions(Mesh mesh, string shapeName, float weight)
        {
            var shapeIndex = mesh.GetBlendShapeIndex(shapeName);
            if (shapeIndex < 0)
            {
                return null;
            }

            var frameCount = mesh.GetBlendShapeFrameCount(shapeIndex);
            if (frameCount <= 0)
            {
                return null;
            }

            var vertices = mesh.vertices;
            var deltas = new Vector3[vertices.Length];
            var frameWeight = mesh.GetBlendShapeFrameWeight(shapeIndex, frameCount - 1);
            mesh.GetBlendShapeFrameVertices(shapeIndex, frameCount - 1, deltas, null, null);
            var scale = Mathf.Abs(frameWeight) > 1e-6f ? weight / frameWeight : 0f;
            var shaped = new Vector3[vertices.Length];
            for (var i = 0; i < vertices.Length; i++)
            {
                shaped[i] = vertices[i] + deltas[i] * scale;
            }

            return shaped;
        }

        private struct TriBounds
        {
            public float MinX, MinY, MinZ;
            public float MaxX, MaxY, MaxZ;

            public float SqrDistToPoint(Vector3 p)
            {
                var dx = p.x < MinX ? MinX - p.x : (p.x > MaxX ? p.x - MaxX : 0f);
                var dy = p.y < MinY ? MinY - p.y : (p.y > MaxY ? p.y - MaxY : 0f);
                var dz = p.z < MinZ ? MinZ - p.z : (p.z > MaxZ ? p.z - MaxZ : 0f);
                return dx * dx + dy * dy + dz * dz;
            }
        }

        private static TriBounds[] BuildTriangleBounds(Vector3[] vertices, int[] triangles)
        {
            var triCount = triangles.Length / 3;
            var bounds = new TriBounds[triCount];
            for (var t = 0; t < triCount; t++)
            {
                var o = t * 3;
                var a = vertices[triangles[o]];
                var b = vertices[triangles[o + 1]];
                var c = vertices[triangles[o + 2]];
                bounds[t] = new TriBounds
                {
                    MinX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)),
                    MinY = Mathf.Min(a.y, Mathf.Min(b.y, c.y)),
                    MinZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)),
                    MaxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x)),
                    MaxY = Mathf.Max(a.y, Mathf.Max(b.y, c.y)),
                    MaxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z)),
                };
            }

            return bounds;
        }

        private static float ComputeBentPoseRms(Mesh source, Mesh output, Matrix4x4[] bentBoneMatrices)
        {
            var srcRest = source.vertices;
            var srcTris = source.triangles;
            var srcBounds = BuildTriangleBounds(srcRest, srcTris);
            var srcBent = SkinPositions(source, bentBoneMatrices);
            var outRest = output.vertices;
            var outBent = SkinPositions(output, bentBoneMatrices);
            double sum = 0.0;
            for (var i = 0; i < outRest.Length; i++)
            {
                ClosestPointOnMesh(outRest[i], srcRest, srcTris, srcBounds, out var tri, out var bary);
                var o = tri * 3;
                var refRest = srcRest[srcTris[o]] * bary.x + srcRest[srcTris[o + 1]] * bary.y + srcRest[srcTris[o + 2]] * bary.z;
                var refBent = srcBent[srcTris[o]] * bary.x + srcBent[srcTris[o + 1]] * bary.y + srcBent[srcTris[o + 2]] * bary.z;
                var actualDisp = outBent[i] - outRest[i];
                var refDisp = refBent - refRest;
                sum += (actualDisp - refDisp).sqrMagnitude;
            }

            return Mathf.Sqrt((float)(sum / Math.Max(1, outRest.Length)));
        }

        private static float ComputeSurfaceVertexRms(Vector3[] srcVerts, int[] srcTris, Vector3[] outVerts, int[] outTris)
        {
            var srcBounds = BuildTriangleBounds(srcVerts, srcTris);
            var outBounds = BuildTriangleBounds(outVerts, outTris);
            double sum = 0.0;
            var count = 0;
            for (var i = 0; i < outVerts.Length; i++)
            {
                var d = ClosestPointOnMesh(outVerts[i], srcVerts, srcTris, srcBounds, out _, out _);
                sum += d * d;
                count++;
            }

            for (var i = 0; i < srcVerts.Length; i++)
            {
                var d = ClosestPointOnMesh(srcVerts[i], outVerts, outTris, outBounds, out _, out _);
                sum += d * d;
                count++;
            }

            return Mathf.Sqrt((float)(sum / Math.Max(1, count)));
        }

        private static float BestUvErrorNearPoint(
            Vector3 point,
            Vector2 srcUv,
            float minDist,
            Vector3[] outVerts,
            Vector2[] outUvs,
            int[] outTris,
            TriBounds[] outBounds,
            int bestTri,
            Vector3 bestBary)
        {
            var bo = bestTri * 3;
            var uvAtBest = outUvs[outTris[bo]] * bestBary.x + outUvs[outTris[bo + 1]] * bestBary.y + outUvs[outTris[bo + 2]] * bestBary.z;
            var bestUvErr = Vector2.Distance(srcUv, uvAtBest);
            if (bestUvErr < 0.05f)
            {
                return bestUvErr;
            }

            // On coincident UV seams, a neighboring triangle at essentially the same 3D distance may belong to the matching island.
            var distEps = minDist + 1e-4f;
            var distEpsSq = distEps * distEps;
            var triCount = outTris.Length / 3;
            for (var t = 0; t < triCount; t++)
            {
                if (t == bestTri || outBounds[t].SqrDistToPoint(point) > distEpsSq)
                {
                    continue;
                }

                var o = t * 3;
                var bary = ClosestBarycentric(point, outVerts[outTris[o]], outVerts[outTris[o + 1]], outVerts[outTris[o + 2]]);
                var q = outVerts[outTris[o]] * bary.x + outVerts[outTris[o + 1]] * bary.y + outVerts[outTris[o + 2]] * bary.z;
                if ((q - point).sqrMagnitude <= distEpsSq)
                {
                    var uv = outUvs[outTris[o]] * bary.x + outUvs[outTris[o + 1]] * bary.y + outUvs[outTris[o + 2]] * bary.z;
                    var err = Vector2.Distance(srcUv, uv);
                    if (err < bestUvErr)
                    {
                        bestUvErr = err;
                    }
                }
            }

            return bestUvErr;
        }

        private static float ClosestPointOnMesh(
            Vector3 point,
            Vector3[] vertices,
            int[] triangles,
            TriBounds[] triBounds,
            out int bestTri,
            out Vector3 bestBary)
        {
            bestTri = 0;
            bestBary = new Vector3(1f, 0f, 0f);
            var bestSq = float.PositiveInfinity;
            var triCount = triangles.Length / 3;
            for (var t = 0; t < triCount; t++)
            {
                if (triBounds[t].SqrDistToPoint(point) >= bestSq)
                {
                    continue;
                }

                var o = t * 3;
                var a = vertices[triangles[o]];
                var b = vertices[triangles[o + 1]];
                var c = vertices[triangles[o + 2]];
                var bary = ClosestBarycentric(point, a, b, c);
                var q = a * bary.x + b * bary.y + c * bary.z;
                var sq = (q - point).sqrMagnitude;
                if (sq < bestSq)
                {
                    bestSq = sq;
                    bestTri = t;
                    bestBary = bary;
                }
            }

            return Mathf.Sqrt(bestSq);
        }

        // Ericson's Real-Time Collision Detection closest-point-on-triangle barycentric solver.
        private static Vector3 ClosestBarycentric(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            var ab = b - a;
            var ac = c - a;
            var ap = p - a;
            var d1 = Vector3.Dot(ab, ap);
            var d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f)
            {
                return new Vector3(1f, 0f, 0f);
            }

            var bp = p - b;
            var d3 = Vector3.Dot(ab, bp);
            var d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3)
            {
                return new Vector3(0f, 1f, 0f);
            }

            var vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f)
            {
                var v = d1 / (d1 - d3);
                return new Vector3(1f - v, v, 0f);
            }

            var cp = p - c;
            var d5 = Vector3.Dot(ab, cp);
            var d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6)
            {
                return new Vector3(0f, 0f, 1f);
            }

            var vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f)
            {
                var w = d2 / (d2 - d6);
                return new Vector3(1f - w, 0f, w);
            }

            var va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
            {
                var w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                return new Vector3(0f, 1f - w, w);
            }

            var denom = 1f / (va + vb + vc);
            var vCoord = vb * denom;
            var wCoord = vc * denom;
            return new Vector3(1f - vCoord - wCoord, vCoord, wCoord);
        }

        private static bool IsBackground(Color32 c)
        {
            return Math.Abs(c.r - BackgroundColor.r) <= 1
                && Math.Abs(c.g - BackgroundColor.g) <= 1
                && Math.Abs(c.b - BackgroundColor.b) <= 1;
        }

        private static bool IsMagentaPokeThrough(Color32 c)
        {
            return c.r >= 200 && c.g <= 60 && c.b >= 200;
        }
    }
}
