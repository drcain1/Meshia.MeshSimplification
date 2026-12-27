// Multi-view visibility, local geodesic strand width, and tuned constants adapted for FA-QEM from
// touma-tw/Meshia.MeshSimplification (HairConstraints.cs, StrandWidths.cs) at commit
// 4e8e251a2e8845e9987eb6285eecf5a3606924e6 (4.2.7).
// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// Original MIT license and copyright notice retained in Licenses/TOUMA-MIT.txt.
#nullable enable
using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    /// <summary>
    /// Computes per-vertex importance weights for FA-QEM hair-strand preservation by combining
    /// multi-view depth visibility (against the mesh itself and intersecting active avatar renderers)
    /// with local geodesic strand width. Reuses direct buffer skinning so no temporary GameObjects
    /// are created and non-Read/Write imported meshes work identically in preview and build.
    /// </summary>
    internal static class HairStrandProtection
    {
        internal const float HiddenWeight = 0.005f;
        internal const float FullyVisible = 0.4f;
        internal const float DepthBias = 0.0007f;
        internal const int Directions = 64;
        internal const int Resolution = 512;
        internal const float WideStrand = 0.01f;
        internal const float MaxThinWeight = 30f;
        internal const float WidthRadius = 0.006f;
        internal const float GuardThreshold = PerVertexImportanceWeights.DefaultGuardThreshold;
        /// <summary>
        /// Spatial padding (5 cm) applied to target AABBs when selecting nearby external occluders so
        /// parallel adjacent hair shells, hats, heads, and torsos that cover the target in projection
        /// without overlapping its strict 3D AABB are still rasterized.
        /// </summary>
        internal const float OccluderBoundsPaddingMeters = 0.05f;
        private const float MaxOccluderTriangleExtentMeters = 2.0f;

        private sealed class SurfaceData
        {
            internal readonly Vector3[] Positions;
            internal readonly int[] Triangles;
            internal readonly int[] SelfOccluderTriangles;
            internal readonly int[] ExternalOccluderTriangles;
            internal readonly Vector3 Min;
            internal readonly Vector3 Max;
            internal readonly bool HasValidBounds;
            internal readonly Vector3 ExternalMin;
            internal readonly Vector3 ExternalMax;
            internal readonly bool HasExternalBounds;

            internal SurfaceData(
                Vector3[] positions,
                int[] triangles,
                int[] selfOccluderTriangles,
                int[] externalOccluderTriangles)
            {
                Positions = positions;
                Triangles = triangles;
                SelfOccluderTriangles = selfOccluderTriangles;
                ExternalOccluderTriangles = externalOccluderTriangles;
                HasValidBounds = ComputeTriangleBounds(positions, triangles, out Min, out Max);
                HasExternalBounds = ReferenceEquals(externalOccluderTriangles, triangles)
                    ? HasValidBounds
                    : ComputeTriangleBounds(positions, externalOccluderTriangles, out ExternalMin, out ExternalMax);
                if (ReferenceEquals(externalOccluderTriangles, triangles))
                {
                    ExternalMin = Min;
                    ExternalMax = Max;
                }
            }

            private static bool ComputeTriangleBounds(Vector3[] positions, int[] tris, out Vector3 min, out Vector3 max)
            {
                min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
                var any = false;
                for (var i = 0; i + 2 < tris.Length; i += 3)
                {
                    int i0 = tris[i], i1 = tris[i + 1], i2 = tris[i + 2];
                    if ((uint)i0 >= (uint)positions.Length || (uint)i1 >= (uint)positions.Length || (uint)i2 >= (uint)positions.Length)
                        continue;
                    var p0 = positions[i0];
                    var p1 = positions[i1];
                    var p2 = positions[i2];
                    if (!IsFinite(p0) || !IsFinite(p1) || !IsFinite(p2)) continue;
                    any = true;
                    ExpandBounds(p0, ref min, ref max);
                    ExpandBounds(p1, ref min, ref max);
                    ExpandBounds(p2, ref min, ref max);
                }
                return any;
            }

            private static bool IsFinite(Vector3 p)
                => float.IsFinite(p.x) && float.IsFinite(p.y) && float.IsFinite(p.z);

            private static void ExpandBounds(Vector3 p, ref Vector3 min, ref Vector3 max)
            {
                if (p.x < min.x) min.x = p.x;
                if (p.y < min.y) min.y = p.y;
                if (p.z < min.z) min.z = p.z;
                if (p.x > max.x) max.x = p.x;
                if (p.y > max.y) max.y = p.y;
                if (p.z > max.z) max.z = p.z;
            }

            internal bool BoundsOverlapOccluder(SurfaceData other, float paddingMeters = OccluderBoundsPaddingMeters)
                => HasValidBounds && other.HasExternalBounds &&
                   Min.x - paddingMeters <= other.ExternalMax.x && Max.x + paddingMeters >= other.ExternalMin.x &&
                   Min.y - paddingMeters <= other.ExternalMax.y && Max.y + paddingMeters >= other.ExternalMin.y &&
                   Min.z - paddingMeters <= other.ExternalMax.z && Max.z + paddingMeters >= other.ExternalMin.z;
        }

        internal static bool IsFrontFaceCulledMaterial(Material? material)
        {
            if (material == null) return false;
            return TryGetCullMode(material, "_Cull", out var cull) && cull == (int)CullMode.Front ||
                   TryGetCullMode(material, "_CullMode", out var cullMode) && cullMode == (int)CullMode.Front;
        }

        internal static bool IsOpaqueOccluderMaterial(Material? material)
        {
            if (material == null) return true;
            if (IsFrontFaceCulledMaterial(material)) return false;
            if (material.renderQueue >= (int)RenderQueue.Transparent) return false;
            var renderType = material.GetTag("RenderType", false, string.Empty);
            if (!string.IsNullOrEmpty(renderType) &&
                !string.Equals(renderType, "TransparentCutout", StringComparison.OrdinalIgnoreCase) &&
                (renderType.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 renderType.IndexOf("Overlay", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 renderType.IndexOf("Fade", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return false;
            }
            return true;
        }

        internal static bool HasOpaqueOccluderSubMesh(Renderer? renderer, Mesh? mesh)
        {
            if (renderer == null || mesh == null) return false;
            if (renderer is not MeshRenderer && renderer is not SkinnedMeshRenderer) return false;
            var subMeshCount = mesh.subMeshCount;
            if (subMeshCount <= 0) return false;
            var materials = renderer.sharedMaterials;
            for (var s = 0; s < subMeshCount; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles || mesh.GetIndexCount(s) < 3) continue;
                var mat = materials != null && s < materials.Length ? materials[s] : null;
                if (IsOpaqueOccluderMaterial(mat)) return true;
            }
            return false;
        }

        internal static string ComputeOccluderDependencySignature(
            GameObject? avatarRoot,
            Func<Renderer, bool>? siblingCutSupported = null,
            ISet<Renderer>? targetHairRenderers = null)
        {
            if (avatarRoot == null) return "none";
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
            void AddQuantizedMatrix(in Matrix4x4 m)
            {
                AddInt(Mathf.RoundToInt(m.m00 * 1000f)); AddInt(Mathf.RoundToInt(m.m01 * 1000f)); AddInt(Mathf.RoundToInt(m.m02 * 1000f)); AddInt(Mathf.RoundToInt(m.m03 * 1000f));
                AddInt(Mathf.RoundToInt(m.m10 * 1000f)); AddInt(Mathf.RoundToInt(m.m11 * 1000f)); AddInt(Mathf.RoundToInt(m.m12 * 1000f)); AddInt(Mathf.RoundToInt(m.m13 * 1000f));
                AddInt(Mathf.RoundToInt(m.m20 * 1000f)); AddInt(Mathf.RoundToInt(m.m21 * 1000f)); AddInt(Mathf.RoundToInt(m.m22 * 1000f)); AddInt(Mathf.RoundToInt(m.m23 * 1000f));
            }
            var avatarWorldToLocal = avatarRoot.transform.worldToLocalMatrix;
            var renderers = avatarRoot.GetComponentsInChildren<Renderer>(true);
            AddInt(renderers.Length);
            for (var i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || r is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                var isEditorOnly = RendererUtility.IsEditorOnlyInHierarchy(r.gameObject);
                var isActive = !isEditorOnly && RendererUtility.IsActiveRelativeToRoot(r.gameObject, avatarRoot) && r.enabled;
                var isHairTarget = !isEditorOnly && targetHairRenderers != null && targetHairRenderers.Contains(r);
                AddInt(r.GetInstanceID());
                AddInt((isEditorOnly ? 2 : 0) | (isActive ? 1 : 0) | (isHairTarget ? 4 : 0));
                if (isEditorOnly) continue;

                // Always hash material flags for non-EditorOnly renderers (including inactive hair
                // targets whose self-occlusion depends on IsFrontFaceCulledMaterial).
                var mats = r.sharedMaterials;
                var matCount = mats != null ? mats.Length : 0;
                AddInt(matCount);
                for (var m = 0; m < matCount; m++)
                {
                    var mat = mats![m];
                    var flags = (IsOpaqueOccluderMaterial(mat) ? 1 : 0) | (IsFrontFaceCulledMaterial(mat) ? 2 : 0);
                    AddInt(flags);
                }

                if (!isActive && !isHairTarget) continue;

                var mesh = RendererUtility.GetMesh(r);
                var rev = SourceMeshRevision.Capture(mesh);
                AddInt(rev.InstanceId);
                AddInt(rev.DirtyCount);
                AddInt(rev.VertexCount);
                AddInt(rev.TriangleCount);
                AddInt(rev.BoundsHash);
                if (isActive && siblingCutSupported != null) AddInt(siblingCutSupported(r) ? 1 : 0);

                // Include avatar-relative transforms, full skinning bone matrices (rotation + scale +
                // translation), and active blendshape weights for active occluders and inactive hair targets.
                AddQuantizedMatrix(avatarWorldToLocal * r.transform.localToWorldMatrix);
                if (r is SkinnedMeshRenderer skin && mesh != null)
                {
                    AddInt((int)skin.quality);
                    var shapeCount = mesh.blendShapeCount;
                    for (var s = 0; s < shapeCount; s++)
                    {
                        var w = skin.GetBlendShapeWeight(s);
                        if (Mathf.Abs(w) > 1e-4f)
                        {
                            AddInt(s);
                            AddInt(Mathf.RoundToInt(w * 100f));
                        }
                    }
                    var bones = skin.bones;
                    if (bones != null)
                    {
                        AddInt(bones.Length);
                        for (var b = 0; b < bones.Length; b++)
                        {
                            var bone = bones[b];
                            if (bone == null) { AddInt(0); continue; }
                            AddQuantizedMatrix(avatarWorldToLocal * bone.localToWorldMatrix);
                        }
                    }
                }
            }
            return $"{hash1:x16}{hash2:x16}";
        }

        private static bool TryGetCullMode(Material material, string propertyName, out int cullMode)
        {
            if (material.HasFloat(propertyName))
            {
                cullMode = Mathf.RoundToInt(material.GetFloat(propertyName));
                return true;
            }
            if (material.HasInt(propertyName))
            {
                cullMode = material.GetInteger(propertyName);
                return true;
            }
            cullMode = -1;
            return false;
        }

        internal static PerVertexImportanceWeights?[] Calculate(
            IReadOnlyList<Renderer> renderers,
            IReadOnlyList<Mesh> inputs,
            IReadOnlyList<bool> computeForIndex,
            IReadOnlyList<bool>? isActiveOccluder = null)
        {
            var count = inputs.Count;
            var results = new PerVertexImportanceWeights?[count];
            if (count == 0) return results;

            var anyRequested = false;
            for (var i = 0; i < count; i++)
            {
                if (computeForIndex[i]) { anyRequested = true; break; }
            }
            if (!anyRequested) return results;

            var surfaces = new SurfaceData?[count];
            var anyValidTarget = false;

            for (var i = 0; i < count; i++)
            {
                if (!computeForIndex[i]) continue;
                var surface = ExtractSurface(renderers[i], inputs[i], isTarget: true);
                if (surface == null || !surface.HasValidBounds) continue;
                surfaces[i] = surface;
                anyValidTarget = true;
            }
            if (!anyValidTarget) return results;

            // Only extract active opaque sibling occluders; transparent, VFX, and Cull-Front
            // inverted-hull meshes are skipped before skinning.
            for (var i = 0; i < count; i++)
            {
                if (surfaces[i] != null) continue;
                var active = isActiveOccluder != null
                    ? isActiveOccluder[i]
                    : (renderers[i] != null && renderers[i].gameObject.activeInHierarchy && renderers[i].enabled &&
                       !RendererUtility.IsEditorOnlyInHierarchy(renderers[i].gameObject));
                if (!active) continue;
                surfaces[i] = ExtractSurface(renderers[i], inputs[i], isTarget: false);
            }

            var viewDirections = BuildViewDirections();
            using var directions = new NativeArray<float3>(viewDirections, Allocator.TempJob);

            for (var i = 0; i < count; i++)
            {
                if (!computeForIndex[i]) continue;
                var target = surfaces[i];
                if (target == null || target.Positions.Length == 0 || target.Triangles.Length < 3) continue;

                var occluderList = new NativeList<float3x3>(Math.Max(64, target.SelfOccluderTriangles.Length / 3), Allocator.TempJob);
                try
                {
                    AppendOccluderTriangles(target.Positions, target.SelfOccluderTriangles, ref occluderList);
                    for (var j = 0; j < count; j++)
                    {
                        if (j == i) continue;
                        var active = isActiveOccluder != null
                            ? isActiveOccluder[j]
                            : (renderers[j] != null && renderers[j].gameObject.activeInHierarchy && renderers[j].enabled &&
                               !RendererUtility.IsEditorOnlyInHierarchy(renderers[j].gameObject));
                        if (!active) continue;
                        var other = surfaces[j];
                        if (other != null && other.ExternalOccluderTriangles.Length >= 3 && target.BoundsOverlapOccluder(other))
                            AppendOccluderTriangles(other.Positions, other.ExternalOccluderTriangles, ref occluderList);
                    }

                    var center = (target.Min + target.Max) * 0.5f;
                    var extent = target.Max - target.Min;
                    var radius = math.max(1e-4f, extent.magnitude * 0.5f * 1.01f);
                    if (!float.IsFinite(center.x) || !float.IsFinite(center.y) || !float.IsFinite(center.z) ||
                        !float.IsFinite(radius) || !(radius > 0f))
                        continue;

                    var vertexCount = target.Positions.Length;
                    using var nativeVerts = new NativeArray<Vector3>(target.Positions, Allocator.TempJob);
                    using var nativeTris = new NativeArray<int>(target.Triangles, Allocator.TempJob);
                    using var seen = new NativeArray<byte>(vertexCount * directions.Length, Allocator.TempJob);
                    using var widths = new NativeArray<float>(vertexCount, Allocator.TempJob);
                    using var points = new NativeArray<int>(vertexCount, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                    using var firsts = new NativeArray<int>(vertexCount + 1, Allocator.TempJob);
                    using var incident = new NativeArray<int>(nativeTris.Length, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);

                    JobHandle visHandle = default;
                    JobHandle widthHandle = default;
                    try
                    {
                        visHandle = new VisibilityJob
                        {
                            Vertices = nativeVerts.Reinterpret<float3>(),
                            VertexTriangles = nativeTris,
                            Occluders = occluderList.AsArray(),
                            Directions = directions,
                            Center = center,
                            Radius = radius,
                            Resolution = Resolution,
                            Bias = DepthBias,
                            Seen = seen,
                        }.Schedule(directions.Length, 1);

                        // Chain into widthHandle immediately so if StrandWidthJob.Schedule throws,
                        // finally still completes StrandWidthConnectJob before disposing NativeArrays.
                        widthHandle = new StrandWidthConnectJob
                        {
                            Vertices = nativeVerts.Reinterpret<float3>(),
                            Triangles = nativeTris,
                            Points = points,
                            Firsts = firsts,
                            Incident = incident,
                        }.Schedule();
                        widthHandle = new StrandWidthJob
                        {
                            Vertices = nativeVerts.Reinterpret<float3>(),
                            Triangles = nativeTris,
                            Points = points,
                            Firsts = firsts,
                            Incident = incident,
                            Radius = WidthRadius,
                            Widths = widths,
                        }.Schedule(vertexCount, 64, widthHandle);

                        JobHandle.ScheduleBatchedJobs();
                    }
                    finally
                    {
                        JobHandle.CombineDependencies(visHandle, widthHandle).Complete();
                    }

                    var weights = new float[vertexCount];
                    var invDirCount = 1f / directions.Length;
                    for (var v = 0; v < vertexCount; v++)
                    {
                        var seenSum = 0;
                        for (var d = 0; d < directions.Length; d++)
                            seenSum += seen[d * vertexCount + v];
                        var vis = seenSum * invDirCount;
                        var visWeight = Mathf.Lerp(HiddenWeight, 1f, Mathf.Clamp01(vis / FullyVisible));
                        var width = float.IsFinite(widths[v]) && widths[v] >= 0f ? widths[v] : WideStrand;
                        var thin = Mathf.Clamp(WideStrand / Mathf.Max(width, 1e-6f), 1f, MaxThinWeight);
                        weights[v] = visWeight * thin;
                    }

                    results[i] = PerVertexImportanceWeights.FromWeights(weights, GuardThreshold);
                }
                finally
                {
                    occluderList.Dispose();
                }
            }

            return results;
        }

        private static SurfaceData? ExtractSurface(Renderer? renderer, Mesh? mesh, bool isTarget)
        {
            if (renderer == null || mesh == null || mesh.vertexCount == 0) return null;
            if (!isTarget && !HasOpaqueOccluderSubMesh(renderer, mesh)) return null;

            var positions = LayerProximityProtection.ComputeWorldPositions(renderer, mesh);
            if (positions.Length == 0) return null;

            var subMeshCount = mesh.subMeshCount;
            if (subMeshCount <= 0) return null;
            var materials = renderer.sharedMaterials;
            var vertexCount = positions.Length;

            var allTris = new List<int>(Math.Max(0, mesh.GetTriangleCount() * 3));
            List<int>? selfOccluderTris = null;
            List<int>? externalOccluderTris = null;
            var allSameForSelf = true;
            var allSameForExternal = true;

            for (var s = 0; s < subMeshCount; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles || mesh.GetIndexCount(s) < 3) continue;
                var mat = materials != null && s < materials.Length ? materials[s] : null;
                var isOpaque = IsOpaqueOccluderMaterial(mat);
                var isFrontCulled = IsFrontFaceCulledMaterial(mat);
                if (!isTarget && !isOpaque) continue;

                var raw = MeshDataHelpers.ReadSubMeshTrianglesEditor(mesh, s);
                if (raw.Length < 3) continue;

                if (isTarget)
                {
                    if (isFrontCulled && allSameForSelf)
                    {
                        selfOccluderTris = new List<int>(allTris);
                        allSameForSelf = false;
                    }
                    if (!isOpaque && allSameForExternal)
                    {
                        externalOccluderTris = new List<int>(allTris);
                        allSameForExternal = false;
                    }
                }

                for (var t = 0; t + 2 < raw.Length; t += 3)
                {
                    int i0 = raw[t], i1 = raw[t + 1], i2 = raw[t + 2];
                    if ((uint)i0 >= (uint)vertexCount || (uint)i1 >= (uint)vertexCount || (uint)i2 >= (uint)vertexCount)
                        continue;
                    if (i0 == i1 || i1 == i2 || i2 == i0) continue;

                    allTris.Add(i0); allTris.Add(i1); allTris.Add(i2);
                    if (selfOccluderTris != null && !isFrontCulled)
                    {
                        selfOccluderTris.Add(i0); selfOccluderTris.Add(i1); selfOccluderTris.Add(i2);
                    }
                    if (externalOccluderTris != null && isOpaque)
                    {
                        externalOccluderTris.Add(i0); externalOccluderTris.Add(i1); externalOccluderTris.Add(i2);
                    }
                }
            }

            if (allTris.Count < 3) return null;
            var allArray = allTris.ToArray();
            var selfArray = !isTarget ? allArray : (allSameForSelf ? allArray : selfOccluderTris!.ToArray());
            var externalArray = !isTarget ? allArray : (allSameForExternal ? allArray : externalOccluderTris!.ToArray());
            return new SurfaceData(positions, allArray, selfArray, externalArray);
        }

        private static void AppendOccluderTriangles(Vector3[] pos, int[] tris, ref NativeList<float3x3> occluders)
        {
            for (var i = 0; i + 2 < tris.Length; i += 3)
            {
                int i0 = tris[i], i1 = tris[i + 1], i2 = tris[i + 2];
                if ((uint)i0 >= (uint)pos.Length || (uint)i1 >= (uint)pos.Length || (uint)i2 >= (uint)pos.Length)
                    continue;
                var a = (float3)pos[i0];
                var b = (float3)pos[i1];
                var c = (float3)pos[i2];
                if (!math.all(math.isfinite(a)) || !math.all(math.isfinite(b)) || !math.all(math.isfinite(c)))
                    continue;
                var min = math.min(a, math.min(b, c));
                var max = math.max(a, math.max(b, c));
                if (math.any(max - min > MaxOccluderTriangleExtentMeters)) continue;
                if (math.lengthsq(math.cross(b - a, c - a)) <= 1e-16f) continue;
                occluders.Add(new float3x3(a, b, c));
            }
        }

        private static float3[] BuildViewDirections()
        {
            var list = new List<float3>(Directions);
            for (var i = 0; i < Directions; i++)
            {
                var y = 1f - (2f * i + 1f) / Directions;
                if (y < -0.75f) continue;
                math.sincos((i + 0.5f) * 2.3999632f, out var sin, out var cos);
                var radius = math.sqrt(math.max(0f, 1f - y * y));
                list.Add(new float3(radius * cos, y, radius * sin));
            }
            return list.ToArray();
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private struct VisibilityJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float3> Vertices;
            [ReadOnly] public NativeArray<int> VertexTriangles;
            [ReadOnly] public NativeArray<float3x3> Occluders;
            [ReadOnly] public NativeArray<float3> Directions;
            public float3 Center;
            public float Radius;
            public int Resolution;
            public float Bias;
            [NativeDisableParallelForRestriction] public NativeArray<byte> Seen;

            public void Execute(int view)
            {
                var direction = Directions[view];
                var up = math.abs(direction.y) < 0.95f ? new float3(0f, 1f, 0f) : new float3(1f, 0f, 0f);
                var right = math.normalize(math.cross(up, direction));
                var scale = Resolution / (2f * Radius);
                var toView = math.transpose(new float3x3(right * scale, math.cross(direction, right) * scale, -direction));
                var offset = new float3(Resolution * 0.5f, Resolution * 0.5f, 0f);
                var depth = new NativeArray<float>(Resolution * Resolution, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                for (var i = 0; i < depth.Length; i++) depth[i] = float.MaxValue;

                for (var t = 0; t < Occluders.Length; t++)
                {
                    var tri = Occluders[t];
                    Draw(depth,
                        math.mul(toView, tri.c0 - Center) + offset,
                        math.mul(toView, tri.c1 - Center) + offset,
                        math.mul(toView, tri.c2 - Center) + offset);
                }

                var first = view * Vertices.Length;
                for (var v = 0; v < Vertices.Length; v++)
                {
                    var pos = Vertices[v];
                    if (!math.all(math.isfinite(pos))) continue;
                    if (IsSeen(depth, math.mul(toView, pos - Center) + offset))
                        Seen[first + v] = 1;
                }
                for (var i = 0; i + 2 < VertexTriangles.Length; i += 3)
                {
                    int a = VertexTriangles[i], b = VertexTriangles[i + 1], c = VertexTriangles[i + 2];
                    if ((Seen[first + a] & Seen[first + b] & Seen[first + c]) != 0) continue;
                    var va = Vertices[a];
                    var vb = Vertices[b];
                    var vc = Vertices[c];
                    if (!math.all(math.isfinite(va)) || !math.all(math.isfinite(vb)) || !math.all(math.isfinite(vc)))
                        continue;
                    var centroid = (va + vb + vc) * (1f / 3f);
                    if (IsSeen(depth, math.mul(toView, centroid - Center) + offset))
                    {
                        Seen[first + a] = 1;
                        Seen[first + b] = 1;
                        Seen[first + c] = 1;
                    }
                }
                depth.Dispose();
            }

            readonly bool IsSeen(NativeArray<float> depth, float3 point)
            {
                if (!math.all(math.isfinite(point))) return false;
                var pxy = math.floor(point.xy);
                if (pxy.x < -1f || pxy.y < -1f || pxy.x > Resolution || pxy.y > Resolution)
                    return false;
                var pixel = math.clamp((int2)pxy, -1, Resolution);
                var yMin = math.max(pixel.y - 1, 0);
                var yMax = math.min(pixel.y + 1, Resolution - 1);
                var xMin = math.max(pixel.x - 1, 0);
                var xMax = math.min(pixel.x + 1, Resolution - 1);
                var zLimit = point.z - Bias;
                for (var y = yMin; y <= yMax; y++)
                {
                    var row = y * Resolution;
                    for (var x = xMin; x <= xMax; x++)
                    {
                        if (depth[row + x] >= zLimit) return true;
                    }
                }
                return false;
            }

            readonly void Draw(NativeArray<float> depth, float3 a, float3 b, float3 c)
            {
                if (!math.all(math.isfinite(a)) || !math.all(math.isfinite(b)) || !math.all(math.isfinite(c)))
                    return;
                var triMin = math.min(a.xy, math.min(b.xy, c.xy));
                var triMax = math.max(a.xy, math.max(b.xy, c.xy));
                var maxPixelF = (float)(Resolution - 1);
                if (triMax.x < 0f || triMax.y < 0f || triMin.x > maxPixelF || triMin.y > maxPixelF)
                    return;
                var minF = math.clamp(math.floor(triMin), 0f, maxPixelF);
                var maxF = math.clamp(math.ceil(triMax), 0f, maxPixelF);
                if (minF.x > maxF.x || minF.y > maxF.y) return;
                var min = math.clamp((int2)minF, 0, Resolution - 1);
                var max = math.clamp((int2)maxF, 0, Resolution - 1);
                var area = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                if (!math.isfinite(area) || math.abs(area) <= 1e-12f) return;
                var invArea = 1f / area;
                for (var y = min.y; y <= max.y; y++)
                {
                    var py = y + 0.5f;
                    var row = y * Resolution;
                    for (var x = min.x; x <= max.x; x++)
                    {
                        var px = x + 0.5f;
                        var u = ((b.x - px) * (c.y - py) - (b.y - py) * (c.x - px)) * invArea;
                        var v = ((c.x - px) * (a.y - py) - (c.y - py) * (a.x - px)) * invArea;
                        var w = 1f - u - v;
                        if (u < 0f || v < 0f || w < 0f) continue;
                        var z = u * a.z + v * b.z + w * c.z;
                        var idx = row + x;
                        if (z < depth[idx]) depth[idx] = z;
                    }
                }
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private struct StrandWidthConnectJob : IJob
        {
            [ReadOnly] public NativeArray<float3> Vertices;
            [ReadOnly] public NativeArray<int> Triangles;
            public NativeArray<int> Points;
            public NativeArray<int> Firsts;
            public NativeArray<int> Incident;

            public void Execute()
            {
                using var ids = new NativeHashMap<int3, int>(math.max(1, Vertices.Length), Allocator.Temp);
                var nextId = 0;
                for (var i = 0; i < Vertices.Length; i++)
                {
                    var v = Vertices[i];
                    if (!math.all(math.isfinite(v)))
                    {
                        Points[i] = nextId++;
                        continue;
                    }
                    var scaled = math.clamp(math.round(v * 1e5f), -2e9f, 2e9f);
                    var key = (int3)scaled;
                    if (!ids.TryGetValue(key, out var id))
                    {
                        id = nextId++;
                        ids.Add(key, id);
                    }
                    Points[i] = id;
                }
                for (var i = 0; i < Triangles.Length; i++)
                    Firsts[Points[Triangles[i]] + 1]++;
                for (var i = 1; i < Firsts.Length; i++)
                    Firsts[i] += Firsts[i - 1];
                var next = new NativeArray<int>(Firsts, Allocator.Temp);
                for (var i = 0; i < Triangles.Length; i++)
                {
                    var p = Points[Triangles[i]];
                    Incident[next[p]++] = i / 3;
                }
                next.Dispose();
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private struct StrandWidthJob : IJobParallelFor
        {
            private const int MaxTriangles = 256;

            [ReadOnly] public NativeArray<float3> Vertices;
            [ReadOnly] public NativeArray<int> Triangles;
            [ReadOnly] public NativeArray<int> Points;
            [ReadOnly] public NativeArray<int> Firsts;
            [ReadOnly] public NativeArray<int> Incident;
            public float Radius;
            [WriteOnly] public NativeArray<float> Widths;

            public void Execute(int vertex)
            {
                var center = Vertices[vertex];
                if (!math.all(math.isfinite(center)))
                {
                    Widths[vertex] = WideStrand;
                    return;
                }
                var radiusSq = Radius * Radius;
                var visited = new NativeHashSet<int>(MaxTriangles, Allocator.Temp);
                var queue = new NativeList<int>(MaxTriangles, Allocator.Temp);
                Enqueue(Points[vertex], visited, ref queue);
                var area = 0f;
                for (var i = 0; i < queue.Length; i++)
                {
                    var tri = queue[i];
                    var inside = AreaInside(tri, center, radiusSq);
                    area += inside;
                    if (inside <= 0f) continue;
                    var baseIdx = tri * 3;
                    for (var corner = 0; corner < 3; corner++)
                        Enqueue(Points[Triangles[baseIdx + corner]], visited, ref queue);
                }
                Widths[vertex] = math.isfinite(area) ? area / (2f * Radius) : WideStrand;
                visited.Dispose();
                queue.Dispose();
            }

            readonly void Enqueue(int point, NativeHashSet<int> visited, ref NativeList<int> queue)
            {
                for (var i = Firsts[point]; i < Firsts[point + 1] && queue.Length < MaxTriangles; i++)
                {
                    if (visited.Add(Incident[i])) queue.Add(Incident[i]);
                }
            }

            readonly float AreaInside(int triangle, float3 center, float radiusSq)
            {
                var baseIdx = triangle * 3;
                var a = Vertices[Triangles[baseIdx]];
                var b = Vertices[Triangles[baseIdx + 1]];
                var c = Vertices[Triangles[baseIdx + 2]];
                if (!math.all(math.isfinite(a)) || !math.all(math.isfinite(b)) || !math.all(math.isfinite(c)))
                    return 0f;
                var da = (double3)a;
                var db = (double3)b;
                var dc = (double3)c;
                var dCenter = (double3)center;
                var ab = db - da;
                var ac = dc - da;
                var cross = math.cross(ab, ac);
                var crossLenSq = math.lengthsq(cross);
                if (!math.isfinite(crossLenSq) || !(crossLenSq > 1e-24d)) return 0f;
                var crossLen = math.sqrt(crossLenSq);
                var triArea = crossLen * 0.5d;
                var normal = cross / crossLen;

                // Intersect the 3D sphere (center, Radius) with the triangle plane -> 2D disk of radius r.
                var planeDist = math.dot(dCenter - da, normal);
                var diskRadiusSq = (double)radiusSq - planeDist * planeDist;
                if (!math.isfinite(diskRadiusSq) || !(diskRadiusSq > 1e-18d)) return 0f;
                var projCenter = dCenter - normal * planeDist;

                var abLenSq = math.lengthsq(ab);
                if (!math.isfinite(abLenSq) || !(abLenSq > 1e-24d)) return 0f;
                var uAxis = ab * math.rsqrt(abLenSq);
                var vAxis = math.cross(normal, uAxis);

                var relA = da - projCenter;
                var relB = db - projCenter;
                var relC = dc - projCenter;
                var p0 = new double2(math.dot(relA, uAxis), math.dot(relA, vAxis));
                var p1 = new double2(math.dot(relB, uAxis), math.dot(relB, vAxis));
                var p2 = new double2(math.dot(relC, uAxis), math.dot(relC, vAxis));

                // Fast geometric rejection for triangles completely outside the 2D disk so floating-point
                // cancellation noise across disjoint circular sectors can never trigger BFS traversal.
                var diskRadius = math.sqrt(diskRadiusSq);
                var triMin = math.min(p0, math.min(p1, p2));
                var triMax = math.max(p0, math.max(p1, p2));
                if (triMax.x < -diskRadius || triMin.x > diskRadius ||
                    triMax.y < -diskRadius || triMin.y > diskRadius)
                    return 0f;

                var signedArea =
                    SignedEdgeDiskArea(p0, p1, diskRadiusSq) +
                    SignedEdgeDiskArea(p1, p2, diskRadiusSq) +
                    SignedEdgeDiskArea(p2, p0, diskRadiusSq);
                var area = math.abs(signedArea);
                if (!math.isfinite(area) || area <= diskRadiusSq * 1e-12d) return 0f;
                return (float)math.min(area, triArea);
            }

            static double SignedEdgeDiskArea(double2 u, double2 v, double rSq)
            {
                var d = v - u;
                var a = math.dot(d, d);
                if (!(a > 1e-24d)) return 0d;
                var b = 2d * math.dot(u, d);
                var c = math.dot(u, u) - rSq;
                var disc = b * b - 4d * a * c;
                if (disc <= 0d)
                    return SignedSectorArea(u, v, rSq);

                var sqrtDisc = math.sqrt(disc);
                var inv2a = 0.5d / a;
                var t1 = math.clamp((-b - sqrtDisc) * inv2a, 0d, 1d);
                var t2 = math.clamp((-b + sqrtDisc) * inv2a, 0d, 1d);
                var area = 0d;
                if (t1 > 0d)
                    area += SignedSubSegmentArea(u, u + d * t1, rSq);
                if (t2 > t1)
                    area += SignedSubSegmentArea(u + d * t1, u + d * t2, rSq);
                if (t2 < 1d)
                    area += SignedSubSegmentArea(u + d * t2, v, rSq);
                return area;
            }

            static double SignedSubSegmentArea(double2 p, double2 q, double rSq)
            {
                var mid = (p + q) * 0.5d;
                if (math.dot(mid, mid) <= rSq)
                    return 0.5d * (p.x * q.y - p.y * q.x);
                return SignedSectorArea(p, q, rSq);
            }

            static double SignedSectorArea(double2 p, double2 q, double rSq)
            {
                var cross = p.x * q.y - p.y * q.x;
                var dot = p.x * q.x + p.y * q.y;
                if (cross == 0d && dot == 0d) return 0d;
                return 0.5d * rSq * math.atan2(cross, dot);
            }
        }
    }
}
