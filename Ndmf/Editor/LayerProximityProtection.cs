// Cross-layer proximity deviation cap design and initial parameters adapted for FA-QEM's surface
// envelope from LayerProximityWeights.cs in touma-tw/Meshia.MeshSimplification at commit
// c39a5f2ce1a6ba8b70e1fb21f743460abc66ce6f (4.2.1).
// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// Original MIT license and copyright notice retained in Licenses/TOUMA-MIT.txt.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using nadena.dev.ndmf.preview;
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

        /// <summary>
        /// Fraction of the inter-layer gap allowed per layer (0.30 leaves a 40% air margin when both layers simplify
        /// above ~0.5 mm; below ~0.5 mm, <see cref="DefaultMinDeviationMeters"/> dominates).
        /// </summary>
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

        /// <summary>
        /// Resolves avatar-wide effective simplifier ownership (matching NDMF build precedence: standalone
        /// <see cref="MeshiaMeshSimplifier"/> first, then <see cref="MeshiaCascadingAvatarMeshSimplifier"/>, first claim wins)
        /// and returns renderers whose winning configuration disables geometry protections (<c>AllowUnsafeGeometry</c> or
        /// <c>DisableProtections</c>) so they are excluded as layer-proximity obstacles.
        /// When <paramref name="observeContext"/> is provided, observes only obstacle-eligibility state so unrelated
        /// triangle-target slider changes do not invalidate preview preparation.
        /// </summary>
        internal static HashSet<Renderer> CollectUnsafeObstacleRenderers(
            GameObject? avatarRoot,
            ComputeContext? observeContext = null)
        {
            var unsafeRenderers = new HashSet<Renderer>();
            if (avatarRoot == null) return unsafeRenderers;

            var resolved = new HashSet<Renderer>();
            var standaloneComponents = observeContext != null
                ? observeContext.GetComponentsInChildren<MeshiaMeshSimplifier>(avatarRoot, true)
                : avatarRoot.GetComponentsInChildren<MeshiaMeshSimplifier>(true);
            for (var i = 0; i < standaloneComponents.Length; i++)
            {
                var component = standaloneComponents[i];
                if (component == null) continue;
                var enabled = observeContext != null
                    ? observeContext.Observe(component, c => c != null && c.enabled)
                    : component.enabled;
                if (!enabled) continue;
                var isEditorOnly = observeContext != null
                    ? Preview.MeshiaMeshSimplifierPreviewBase<Preview.MeshiaMeshSimplifierPreview>.IsEditorOnlyObserved(observeContext, component.gameObject)
                    : RendererUtility.IsEditorOnlyInHierarchy(component.gameObject);
                if (isEditorOnly) continue;
                var renderer = observeContext != null
                    ? observeContext.GetComponent<Renderer>(component.gameObject)
                    : component.GetComponent<Renderer>();
                if (renderer is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                var mesh = RendererUtility.GetMesh(renderer);
                if (mesh == null || mesh.GetTriangleCount() == 0) continue;
                var allowUnsafe = observeContext != null
                    ? observeContext.Observe(component, c => c != null && c.options.AllowUnsafeGeometry)
                    : component.options.AllowUnsafeGeometry;
                if (resolved.Add(renderer) && allowUnsafe)
                {
                    unsafeRenderers.Add(renderer);
                }
            }

#if ENABLE_MODULAR_AVATAR
            var cascadingComponents = (observeContext != null
                ? observeContext.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(avatarRoot, true)
                : avatarRoot.GetComponentsInChildren<MeshiaCascadingAvatarMeshSimplifier>(true))
                .OrderByDescending(c => c != null ? CutMeshPreparation.GetScopeDepth(c.transform.parent) : -1)
                .ToArray();
            for (var i = 0; i < cascadingComponents.Length; i++)
            {
                var component = cascadingComponents[i];
                if (component == null) continue;
                var enabled = observeContext != null
                    ? observeContext.Observe(component, c => c != null && c.enabled)
                    : component.enabled;
                if (!enabled) continue;
                if (observeContext != null)
                {
                    observeContext.Observe(component, CaptureCascadingUnsafeSignature);
                }
                var entries = component.Entries;
                for (var e = 0; e < entries.Count; e++)
                {
                    var entry = entries[e];
                    if (entry == null || !entry.Enabled || !entry.IsValid(component)) continue;
                    var renderer = entry.GetTargetRenderer(component);
                    if (renderer == null) continue;
                    if (resolved.Add(renderer) && (entry.DisableProtections || entry.Options.AllowUnsafeGeometry))
                    {
                        unsafeRenderers.Add(renderer);
                    }
                }
            }
#endif
            return unsafeRenderers;
        }

#if ENABLE_MODULAR_AVATAR
        private static string CaptureCascadingUnsafeSignature(MeshiaCascadingAvatarMeshSimplifier? component)
        {
            if (component == null || !component.enabled) return string.Empty;
            var sb = new StringBuilder();
            var entries = component.Entries;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry == null || !entry.Enabled) continue;
                var renderer = entry.GetTargetRenderer(component);
                var rendererId = renderer != null ? renderer.GetInstanceID() : 0;
                var isUnsafe = entry.DisableProtections || entry.Options.AllowUnsafeGeometry;
                sb.Append(rendererId).Append(':').Append(isUnsafe ? '1' : '0').Append(';');
            }
            return sb.ToString();
        }
#endif

        /// <summary>
        /// Observes renderer/mesh/ancestor/material/bone GameObject naming metadata read by
        /// <see cref="IsExcludedFromLayerProximity"/> directly on the owning Unity objects so live preview
        /// invalidates cleanly if a renderer is reclassified as Hair or non-Hair without repeated array allocations.
        /// </summary>
        internal static void ObserveHairClassification(
            ComputeContext context,
            GameObject? avatarRoot,
            Renderer? renderer)
        {
#if ENABLE_MODULAR_AVATAR
            if (avatarRoot == null || renderer == null) return;
            context.Observe(renderer.gameObject, g => g != null ? g.name : string.Empty);
            var mesh = RendererUtility.GetMesh(renderer);
            if (mesh != null)
            {
                context.Observe(mesh, m => m != null ? m.name : string.Empty);
            }
            var parent = renderer.transform.parent;
            var rootTransform = avatarRoot.transform;
            while (parent != null && parent != rootTransform)
            {
                context.Observe(parent.gameObject, g => g != null ? g.name : string.Empty);
                parent = parent.parent;
            }
            var materials = context.Observe(
                renderer,
                r =>
                {
                    if (r == null) return Array.Empty<Material>();
                    var shared = r.sharedMaterials;
                    return shared ?? Array.Empty<Material>();
                },
                (a, b) => a.SequenceEqual(b));
            for (var i = 0; i < materials.Length; i++)
            {
                var mat = materials[i];
                if (mat != null) context.Observe(mat, m => m != null ? m.name : string.Empty);
            }
            if (renderer is SkinnedMeshRenderer skinned)
            {
                var bones = context.Observe(
                    skinned,
                    s =>
                    {
                        if (s == null) return Array.Empty<Transform>();
                        var b = s.bones;
                        return b ?? Array.Empty<Transform>();
                    },
                    (a, b) => a.SequenceEqual(b));
                if (bones.Length > 0)
                {
                    var observedBones = new HashSet<Transform>();
                    for (var b = 0; b < bones.Length; b++)
                    {
                        var bone = bones[b];
                        if (bone != null && observedBones.Add(bone))
                        {
                            context.Observe(bone.gameObject, g => g != null ? g.name : string.Empty);
                        }
                    }
                }
            }
#endif
        }

        private sealed class HairMaskCacheEntry
        {
            internal string AvatarStateKey = string.Empty;
            internal Dictionary<int, bool> HairByRendererId = new();
        }

        private static readonly Dictionary<int, HairMaskCacheEntry> HairMaskCache = new();
        private const int MaxHairMaskCacheEntries = 16;

        /// <summary>
        /// Computes a compact signature over avatar-wide obstacle eligibility (active/enabled state, Hair exclusion,
        /// effective unsafe-protection ownership, and obstacle source mesh revisions) so inspector build/on-demand caches
        /// invalidate cleanly when sibling protections, obstacle visibility, or obstacle geometry change.
        /// When <paramref name="avatarStateKey"/> is supplied, caches the expensive Hair role classification per avatar
        /// state so repeated row-binding and slider-edit snapshots avoid re-scanning skinning weights.
        /// </summary>
        internal static string ComputeObstacleDependencySignature(GameObject? avatarRoot, string? avatarStateKey = null)
        {
            if (avatarRoot == null) return "none";
            var unsafeObstacles = CollectUnsafeObstacleRenderers(avatarRoot);
            Dictionary<int, bool>? cachedHairMap = null;
            if (!string.IsNullOrEmpty(avatarStateKey))
            {
                var rootId = avatarRoot.GetInstanceID();
                if (HairMaskCache.TryGetValue(rootId, out var existing) &&
                    string.Equals(existing.AvatarStateKey, avatarStateKey, StringComparison.Ordinal))
                {
                    cachedHairMap = existing.HairByRendererId;
                }
                else
                {
                    if (HairMaskCache.Count >= MaxHairMaskCacheEntries) HairMaskCache.Clear();
                    cachedHairMap = new Dictionary<int, bool>();
                    HairMaskCache[rootId] = new HairMaskCacheEntry
                    {
                        AvatarStateKey = avatarStateKey!,
                        HairByRendererId = cachedHairMap,
                    };
                }
            }

            object? layerRoleContext = null;
            ulong hash1 = 14695981039346656037UL;
            ulong hash2 = 1099511628211UL;
            void AddInt(int value)
            {
                unchecked
                {
                    hash1 = (hash1 ^ (uint)value) * 1099511628211UL;
                    hash2 = (hash2 * 6364136223846793005UL) ^ (uint)(value + 0x9e3779b9);
                }
            }
            var renderers = avatarRoot.GetComponentsInChildren<Renderer>(true);
            AddInt(renderers.Length);
            for (var i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || r is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                var rendererId = r.GetInstanceID();
                var isEditorOnly = RendererUtility.IsEditorOnlyInHierarchy(r.gameObject);
                var isActive = !isEditorOnly && RendererUtility.IsActiveRelativeToRoot(r.gameObject, avatarRoot) && r.enabled;
                var isUnsafe = !isEditorOnly && unsafeObstacles.Contains(r);
                var isHair = false;
                if (!isEditorOnly)
                {
                    if (cachedHairMap != null)
                    {
                        if (!cachedHairMap.TryGetValue(rendererId, out isHair))
                        {
                            isHair = IsExcludedFromLayerProximity(avatarRoot, r, ref layerRoleContext);
                            cachedHairMap[rendererId] = isHair;
                        }
                    }
                    else
                    {
                        isHair = IsExcludedFromLayerProximity(avatarRoot, r, ref layerRoleContext);
                    }
                }
                AddInt(rendererId);
                AddInt((isActive ? 1 : 0) | (isUnsafe ? 2 : 0) | (isHair ? 4 : 0));
                if (isActive && !isUnsafe && !isHair)
                {
                    var rev = SourceMeshRevision.Capture(RendererUtility.GetMesh(r));
                    AddInt(rev.InstanceId);
                    AddInt(rev.DirtyCount);
                    AddInt(rev.VertexCount);
                    AddInt(rev.TriangleCount);
                    AddInt(rev.BoundsHash);
                }
            }
            return $"{hash1:x16}{hash2:x16}";
        }

        private static bool IsFinite(Vector3 p)
            => float.IsFinite(p.x) && float.IsFinite(p.y) && float.IsFinite(p.z);
    }
}
