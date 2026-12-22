#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Computes per-vertex world-space proximity caps between tightly layered avatar renderers
    /// (e.g., body under a tight top, tights under boots) and converts them into quantized normalized
    /// <see cref="PerVertexDeviationLimits"/> enforced by FA-QEM's <c>FaQemSurfaceEnvelope</c>.
    /// </summary>
    internal static class LayerProximityProtection
    {
        /// <summary>World-space search radius (meters) within which neighboring layers tighten deviation limits.</summary>
        internal const float DefaultSearchDistance = 0.003f;

        /// <summary>Fraction of the inter-layer gap allowed per layer (0.30 leaves a 40% margin when both layers simplify).</summary>
        internal const float DefaultGapRatio = 0.30f;

        /// <summary>Minimum allowed world-space surface deviation (meters) for touching/nearly-touching vertices.</summary>
        internal const float DefaultMinDeviationMeters = 0.00015f;

        /// <summary>World-space gap quantization bucket (0.05 mm) to avoid floating-point cache churn.</summary>
        internal const float WorldGapQuantizationMeters = 0.00005f;

        /// <summary>Skip huge backdrop/floor triangles whose AABB extent exceeds this length (meters).</summary>
        private const float MaxObstacleTriangleExtentMeters = 2.0f;

        private sealed class LayerSurface
        {
            internal readonly Vector3[] Positions;
            internal readonly float NormalizationScale;
            internal readonly Vector3 TargetMin;
            internal readonly Vector3 TargetMax;
            internal readonly bool HasValidTargetBounds;
            internal readonly bool IsActiveObstacle;
            internal readonly int[] ObstacleTriangles;
            internal readonly Vector3 ObstacleMin;
            internal readonly Vector3 ObstacleMax;
            internal readonly bool HasObstacle;
            private CutOverlapProtection.Tree? tree;

            internal CutOverlapProtection.Tree Tree => tree ??= new CutOverlapProtection.Tree(Positions, ObstacleTriangles);

            internal LayerSurface(Vector3[] positions, float normalizationScale, int[]? rawTriangles, bool isActiveObstacle)
            {
                Positions = positions;
                IsActiveObstacle = isActiveObstacle;

                var tMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                var tMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
                var anyFinite = false;
                for (var i = 0; i < positions.Length; i++)
                {
                    var p = positions[i];
                    if (!IsFinite(p)) continue;
                    anyFinite = true;
                    if (p.x < tMin.x) tMin.x = p.x;
                    if (p.y < tMin.y) tMin.y = p.y;
                    if (p.z < tMin.z) tMin.z = p.z;
                    if (p.x > tMax.x) tMax.x = p.x;
                    if (p.y > tMax.y) tMax.y = p.y;
                    if (p.z > tMax.z) tMax.z = p.z;
                }
                HasValidTargetBounds = anyFinite;
                TargetMin = tMin;
                TargetMax = tMax;
                NormalizationScale = float.IsFinite(normalizationScale) && normalizationScale > 1e-6f
                    ? normalizationScale
                    : (anyFinite ? Vector3.Distance(tMin, tMax) : 0f);

                if (!isActiveObstacle || rawTriangles == null || rawTriangles.Length < 3)
                {
                    ObstacleTriangles = Array.Empty<int>();
                    HasObstacle = false;
                    return;
                }

                var kept = new List<int>(rawTriangles.Length);
                var oMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                var oMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
                for (var i = 0; i + 2 < rawTriangles.Length; i += 3)
                {
                    int i0 = rawTriangles[i], i1 = rawTriangles[i + 1], i2 = rawTriangles[i + 2];
                    if ((uint)i0 >= (uint)positions.Length || (uint)i1 >= (uint)positions.Length || (uint)i2 >= (uint)positions.Length)
                        continue;
                    var a = positions[i0];
                    var b = positions[i1];
                    var c = positions[i2];
                    if (!IsFinite(a) || !IsFinite(b) || !IsFinite(c)) continue;

                    var minX = MathF.Min(a.x, MathF.Min(b.x, c.x));
                    var maxX = MathF.Max(a.x, MathF.Max(b.x, c.x));
                    var minY = MathF.Min(a.y, MathF.Min(b.y, c.y));
                    var maxY = MathF.Max(a.y, MathF.Max(b.y, c.y));
                    var minZ = MathF.Min(a.z, MathF.Min(b.z, c.z));
                    var maxZ = MathF.Max(a.z, MathF.Max(b.z, c.z));
                    if (maxX - minX > MaxObstacleTriangleExtentMeters ||
                        maxY - minY > MaxObstacleTriangleExtentMeters ||
                        maxZ - minZ > MaxObstacleTriangleExtentMeters)
                    {
                        continue;
                    }
                    if (Vector3.Cross(b - a, c - a).sqrMagnitude <= 1e-16f) continue;

                    kept.Add(i0);
                    kept.Add(i1);
                    kept.Add(i2);
                    if (minX < oMin.x) oMin.x = minX;
                    if (minY < oMin.y) oMin.y = minY;
                    if (minZ < oMin.z) oMin.z = minZ;
                    if (maxX > oMax.x) oMax.x = maxX;
                    if (maxY > oMax.y) oMax.y = maxY;
                    if (maxZ > oMax.z) oMax.z = maxZ;
                }

                ObstacleTriangles = kept.Count > 0 ? kept.ToArray() : Array.Empty<int>();
                HasObstacle = ObstacleTriangles.Length >= 3;
                ObstacleMin = oMin;
                ObstacleMax = oMax;
            }

            internal bool ObstacleOverlaps(Vector3 min, Vector3 max, float pad)
            {
                if (!HasObstacle) return false;
                return ObstacleMin.x <= max.x + pad && ObstacleMax.x >= min.x - pad &&
                       ObstacleMin.y <= max.y + pad && ObstacleMax.y >= min.y - pad &&
                       ObstacleMin.z <= max.z + pad && ObstacleMax.z >= min.z - pad;
            }

            internal float ObstacleBoundsSqrDistance(Vector3 p)
            {
                var dx = p.x < ObstacleMin.x ? ObstacleMin.x - p.x : (p.x > ObstacleMax.x ? p.x - ObstacleMax.x : 0f);
                var dy = p.y < ObstacleMin.y ? ObstacleMin.y - p.y : (p.y > ObstacleMax.y ? p.y - ObstacleMax.y : 0f);
                var dz = p.z < ObstacleMin.z ? ObstacleMin.z - p.z : (p.z > ObstacleMax.z ? p.z - ObstacleMax.z : 0f);
                return dx * dx + dy * dy + dz * dz;
            }
        }

        /// <summary>
        /// Computes world-space vertex positions directly from mesh buffers, active blendshapes,
        /// and bone skinning matrices — creating no temporary GameObjects or BakeMesh calls and
        /// triggering no <c>EditorApplication.hierarchyChanged</c> events.
        /// Works identically on non-Read/Write imported meshes.
        /// </summary>
        internal static Vector3[] ComputeWorldPositions(Renderer renderer, Mesh input)
            => ComputeWorldPositions(renderer, input, out _);

        private static Vector3[] ComputeWorldPositions(Renderer renderer, Mesh input, out float worldNormalizationScale)
        {
            worldNormalizationScale = 0f;
            var vertices = MeshDataHelpers.ReadVerticesEditor(input);
            if (vertices.Length == 0) return vertices;

            // Measure FA-QEM's exact mesh-space rest diagonal (rotation-invariant!) so normalized
            // deviation caps never drift when the avatar is rotated in world space.
            var restLocalDiag = ComputeAabbDiagonal(vertices);

            if (renderer is SkinnedMeshRenderer skinned)
            {
                var activeShapes = ActiveBlendShapeWeights.FromRenderer(skinned, input);
                if (activeShapes != null && !activeShapes.IsEmpty)
                {
                    using var deltas = new NativeList<float3>(Allocator.Temp);
                    activeShapes.FillCombinedDeltas(input, deltas);
                    if (deltas.Length == vertices.Length)
                    {
                        for (var i = 0; i < vertices.Length; i++)
                        {
                            var d = deltas[i];
                            vertices[i] += new Vector3(d.x, d.y, d.z);
                        }
                    }
                }

                if (input.bindposeCount > 0)
                {
                    var bones = skinned.bones;
                    var bindposes = input.bindposes;
                    using var bonesPerVertex = input.GetBonesPerVertex();
                    using var boneWeights = input.GetAllBoneWeights();
                    if (bones != null && bones.Length > 0 && bindposes.Length > 0 && bonesPerVertex.Length == vertices.Length)
                    {
                        var skinMatrices = new Matrix4x4[bindposes.Length];
                        var validBone = new bool[bindposes.Length];
                        var maxShared = Math.Min(bones.Length, bindposes.Length);
                        var maxWorldScale = 0f;
                        for (var b = 0; b < maxShared; b++)
                        {
                            var bone = bones[b];
                            if (bone == null) continue;
                            var m = bone.localToWorldMatrix * bindposes[b];
                            skinMatrices[b] = m;
                            validBone[b] = true;
                            maxWorldScale = MathF.Max(maxWorldScale, MaxColumnScale(m));
                        }

                        var maxInfluences = ResolveEffectiveSkinInfluenceLimit(skinned.quality);
                        var fallback = skinned.localToWorldMatrix;
                        if (maxWorldScale <= 1e-6f) maxWorldScale = MaxColumnScale(fallback);
                        worldNormalizationScale = restLocalDiag * maxWorldScale;

                        var world = new Vector3[vertices.Length];
                        var offset = 0;
                        for (var v = 0; v < vertices.Length; v++)
                        {
                            var count = bonesPerVertex[v];
                            var used = Math.Min(count, maxInfluences);
                            var p = vertices[v];
                            var acc = Vector3.zero;
                            var weightSum = 0f;
                            for (var k = 0; k < used; k++)
                            {
                                var bw = boneWeights[offset + k];
                                var w = bw.weight;
                                var bi = bw.boneIndex;
                                if (w <= 0f || (uint)bi >= (uint)validBone.Length || !validBone[bi]) continue;
                                acc += skinMatrices[bi].MultiplyPoint3x4(p) * w;
                                weightSum += w;
                            }
                            offset += count;
                            if (weightSum > 1e-6f)
                            {
                                world[v] = MathF.Abs(weightSum - 1f) > 1e-4f ? acc / weightSum : acc;
                            }
                            else
                            {
                                world[v] = fallback.MultiplyPoint3x4(p);
                            }
                        }
                        return world;
                    }
                }
            }

            var matrix = renderer.localToWorldMatrix;
            worldNormalizationScale = restLocalDiag * MaxColumnScale(matrix);
            for (var i = 0; i < vertices.Length; i++)
                vertices[i] = matrix.MultiplyPoint3x4(vertices[i]);
            return vertices;
        }

        private static float ComputeAabbDiagonal(Vector3[] points)
        {
            var min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            var any = false;
            for (var i = 0; i < points.Length; i++)
            {
                var p = points[i];
                if (!IsFinite(p)) continue;
                any = true;
                if (p.x < min.x) min.x = p.x;
                if (p.y < min.y) min.y = p.y;
                if (p.z < min.z) min.z = p.z;
                if (p.x > max.x) max.x = p.x;
                if (p.y > max.y) max.y = p.y;
                if (p.z > max.z) max.z = p.z;
            }
            return any ? Vector3.Distance(min, max) : 0f;
        }

        private static float MaxColumnScale(in Matrix4x4 m)
        {
            var sx = new Vector3(m.m00, m.m10, m.m20).magnitude;
            var sy = new Vector3(m.m01, m.m11, m.m21).magnitude;
            var sz = new Vector3(m.m02, m.m12, m.m22).magnitude;
            var max = MathF.Max(sx, MathF.Max(sy, sz));
            return float.IsFinite(max) && max > 1e-6f ? max : 1f;
        }

        private static int ResolveEffectiveSkinInfluenceLimit(SkinQuality rendererQuality)
        {
            return rendererQuality switch
            {
                SkinQuality.Bone1 => 1,
                SkinQuality.Bone2 => 2,
                SkinQuality.Bone4 => 4,
                _ => QualitySettings.skinWeights switch
                {
                    SkinWeights.OneBone => 1,
                    SkinWeights.TwoBones => 2,
                    SkinWeights.FourBones => 4,
                    _ => int.MaxValue,
                },
            };
        }

        /// <summary>
        /// Computes quantized per-vertex normalized deviation caps for each requested renderer against all
        /// active enabled non-EditorOnly sibling renderers within <paramref name="searchDistance"/>.
        /// </summary>
        internal static PerVertexDeviationLimits?[] Calculate(
            IReadOnlyList<Renderer> renderers,
            IReadOnlyList<Mesh> inputs,
            IReadOnlyList<bool>? computeForIndex = null,
            IReadOnlyList<bool>? isActiveObstacleOverride = null,
            float searchDistance = DefaultSearchDistance,
            float gapRatio = DefaultGapRatio,
            float minDeviationMeters = DefaultMinDeviationMeters)
        {
            var count = inputs.Count;
            var results = new PerVertexDeviationLimits?[count];
            if (count < 2 || searchDistance <= 0f) return results;

            var anyRequested = false;
            for (var i = 0; i < count; i++)
            {
                if (computeForIndex == null || computeForIndex[i]) { anyRequested = true; break; }
            }
            if (!anyRequested) return results;

            var surfaces = new LayerSurface?[count];
            var activeObstacleCount = 0;
            for (var i = 0; i < count; i++)
            {
                var renderer = renderers[i];
                var input = inputs[i];
                if (renderer == null || input == null || input.vertexCount == 0) continue;
                var wantCompute = computeForIndex == null || computeForIndex[i];
                var isActiveObstacle = isActiveObstacleOverride != null
                    ? isActiveObstacleOverride[i]
                    : renderer.gameObject.activeInHierarchy &&
                      renderer.enabled &&
                      !RendererUtility.IsEditorOnlyInHierarchy(renderer.gameObject);
                if (!wantCompute && !isActiveObstacle) continue;

                var positions = ComputeWorldPositions(renderer, input, out var normScale);
                var tris = isActiveObstacle ? MeshDataHelpers.ReadAllTrianglesEditor(input) : null;
                var surface = new LayerSurface(positions, normScale, tris, isActiveObstacle);
                surfaces[i] = surface;
                if (surface.HasObstacle) activeObstacleCount++;
            }

            if (activeObstacleCount == 0) return results;

            var searchDistanceSq = searchDistance * searchDistance;
            var overlappingObstacles = new List<LayerSurface>(activeObstacleCount);
            for (var i = 0; i < count; i++)
            {
                if (computeForIndex != null && !computeForIndex[i]) continue;
                var target = surfaces[i];
                if (target == null || !target.HasValidTargetBounds || target.NormalizationScale <= 1e-6f) continue;

                overlappingObstacles.Clear();
                for (var j = 0; j < count; j++)
                {
                    if (j == i) continue;
                    var other = surfaces[j];
                    if (other != null && other.ObstacleOverlaps(target.TargetMin, target.TargetMax, searchDistance))
                        overlappingObstacles.Add(other);
                }
                if (overlappingObstacles.Count == 0) continue;

                // Ensure all obstacle BVHs are built on the main thread before parallel read-only queries.
                var obstacles = new LayerSurface[overlappingObstacles.Count];
                var trees = new CutOverlapProtection.Tree[overlappingObstacles.Count];
                for (var k = 0; k < overlappingObstacles.Count; k++)
                {
                    obstacles[k] = overlappingObstacles[k];
                    trees[k] = obstacles[k].Tree;
                }

                var positions = target.Positions;
                var invWorldDiag = 1f / target.NormalizationScale;
                var limits = new float[positions.Length];

                void EvaluateVertex(int v)
                {
                    var p = positions[v];
                    if (!IsFinite(p))
                    {
                        limits[v] = float.PositiveInfinity;
                        return;
                    }
                    var bestSq = searchDistanceSq;
                    var found = false;
                    for (var k = 0; k < obstacles.Length; k++)
                    {
                        if (obstacles[k].ObstacleBoundsSqrDistance(p) > bestSq) continue;
                        var dSq = trees[k].FindMinDistanceSq(p, bestSq);
                        if (dSq < bestSq || (!found && dSq <= bestSq))
                        {
                            bestSq = dSq;
                            found = true;
                        }
                    }
                    if (!found)
                    {
                        limits[v] = float.PositiveInfinity;
                        return;
                    }
                    var gap = MathF.Sqrt(MathF.Max(0f, bestSq));
                    var quantizedGap = MathF.Floor(gap / WorldGapQuantizationMeters) * WorldGapQuantizationMeters;
                    var allowedMeters = MathF.Max(quantizedGap * gapRatio, minDeviationMeters);
                    limits[v] = allowedMeters * invWorldDiag;
                }

                if (positions.Length >= 512)
                {
                    Parallel.For(0, positions.Length, EvaluateVertex);
                }
                else
                {
                    for (var v = 0; v < positions.Length; v++) EvaluateVertex(v);
                }

                results[i] = PerVertexDeviationLimits.FromNormalizedLimits(limits);
            }

            return results;
        }

        /// <summary>
        /// Returns true when <paramref name="renderer"/> represents loose hair/ear/tail cards rather than a tight
        /// layered garment, so swaying hair strands neither lock underlying jackets/coats nor self-lock at the scalp.
        /// </summary>
        internal static bool IsExcludedFromLayerProximity(
            GameObject? avatarRoot,
            Renderer? renderer,
            ref object? cachedPresetContext)
        {
#if ENABLE_MODULAR_AVATAR
            if (avatarRoot == null || renderer == null) return false;
            var presetContext = cachedPresetContext as AvatarProtectionPreset.PresetContext;
            if (presetContext == null)
            {
                presetContext = new AvatarProtectionPreset.PresetContext(avatarRoot);
                cachedPresetContext = presetContext;
            }
            return AvatarProtectionPreset.ClassifyRenderer(presetContext, renderer) == AvatarMeshRole.Hair;
#else
            return false;
#endif
        }

        private static bool IsFinite(Vector3 p)
            => float.IsFinite(p.x) && float.IsFinite(p.y) && float.IsFinite(p.z);
    }
}
