#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace MeshiaKai.MeshSimplification
{
    /// <summary>
    /// Compact 8-byte quantized blendshape vertex delta entry for Burst-compatible FA-QEM
    /// blendshape deformation protection.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct BlendShapeSparseDelta : IEquatable<BlendShapeSparseDelta>
    {
        /// <summary>Deduplicated guarded blendshape frame index.</summary>
        public readonly ushort ShapeId;
        /// <summary>Quantized local X displacement (multiply by <see cref="BlendShapeDeformationData.DeltaScale"/>).</summary>
        public readonly short Dx;
        /// <summary>Quantized local Y displacement (multiply by <see cref="BlendShapeDeformationData.DeltaScale"/>).</summary>
        public readonly short Dy;
        /// <summary>Quantized local Z displacement (multiply by <see cref="BlendShapeDeformationData.DeltaScale"/>).</summary>
        public readonly short Dz;

        /// <summary>Creates a quantized sparse blendshape delta entry.</summary>
        public BlendShapeSparseDelta(ushort shapeId, short dx, short dy, short dz)
        {
            ShapeId = shapeId;
            Dx = dx;
            Dy = dy;
            Dz = dz;
        }

        /// <inheritdoc/>
        public bool Equals(BlendShapeSparseDelta other)
            => ShapeId == other.ShapeId && Dx == other.Dx && Dy == other.Dy && Dz == other.Dz;

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is BlendShapeSparseDelta other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => HashCode.Combine(ShapeId, Dx, Dy, Dz);
    }

    /// <summary>
    /// Lightweight content-addressed cache key for <see cref="BlendShapeDeformationData"/>,
    /// allowing <see cref="FaQemReplayCache"/> to distinguish guarded blendshape sets without
    /// retaining multi-megabyte sparse delta buffers in the LRU cache.
    /// </summary>
    internal readonly struct BlendShapeDeformationKey : IEquatable<BlendShapeDeformationKey>
    {
        internal readonly ulong H1;
        internal readonly ulong H2;
        internal readonly float MaxDeltaDeviation;
        internal readonly float PenaltyStrength;
        internal readonly int VertexCount;
        internal readonly int ShapeCount;
        internal readonly int GuardShapeCount;

        internal bool IsValid => VertexCount > 0 && (ShapeCount > 0 || GuardShapeCount > 0 || H1 != 0UL || H2 != 0UL);

        internal BlendShapeDeformationKey(
            ulong h1,
            ulong h2,
            float maxDeltaDeviation,
            float penaltyStrength,
            int vertexCount,
            int shapeCount,
            int guardShapeCount)
        {
            H1 = h1;
            H2 = h2;
            MaxDeltaDeviation = maxDeltaDeviation;
            PenaltyStrength = penaltyStrength;
            VertexCount = vertexCount;
            ShapeCount = shapeCount;
            GuardShapeCount = guardShapeCount;
        }

        public bool Equals(BlendShapeDeformationKey other)
            => H1 == other.H1 &&
               H2 == other.H2 &&
               MaxDeltaDeviation.Equals(other.MaxDeltaDeviation) &&
               PenaltyStrength.Equals(other.PenaltyStrength) &&
               VertexCount == other.VertexCount &&
               ShapeCount == other.ShapeCount &&
               GuardShapeCount == other.GuardShapeCount;

        public override bool Equals(object? obj) => obj is BlendShapeDeformationKey other && Equals(other);

        public override int GetHashCode()
            => HashCode.Combine(H1, H2, MaxDeltaDeviation, PenaltyStrength, VertexCount, ShapeCount, GuardShapeCount);

        public static bool operator ==(BlendShapeDeformationKey left, BlendShapeDeformationKey right) => left.Equals(right);
        public static bool operator !=(BlendShapeDeformationKey left, BlendShapeDeformationKey right) => !left.Equals(right);
    }

    /// <summary>
    /// Immutable sparse blendshape deformation envelope for Burst-compatible FA-QEM facial and
    /// animated blendshape protection. Encodes deduplicated non-zero vertex deltas in CSR layout,
    /// 64-bit per-vertex bloom masks for O(1) static-edge fast paths, per-vertex expansion ratios
    /// for rest-shrunk overlays, and up to <see cref="MaxGuardShapes"/> representative high-impact
    /// shapes for deformed-surface triangle-flip validation.
    /// </summary>
    public sealed class BlendShapeDeformationData : IEquatable<BlendShapeDeformationData>
    {
        /// <summary>Maximum number of representative deformed shapes checked for surviving-triangle flips.</summary>
        public const int MaxGuardShapes = 8;

        /// <summary>Default quadratic QEM penalty weight for blendshape delta divergence.</summary>
        public const float DefaultPenaltyStrength = 1.0f;

        /// <summary>Default normalized max delta deviation (fraction of mesh bounds diagonal) when surface deviation is disabled.</summary>
        public const float DefaultNormalizedMaxDeltaDeviation = 0.0020f;

        /// <summary>Minimum normalized max delta deviation (~0.20 mm on a 0.25 m head).</summary>
        public const float MinNormalizedMaxDeltaDeviation = 0.0008f;

        /// <summary>Maximum normalized max delta deviation (~0.75 mm on a 0.25 m head).</summary>
        public const float MaxNormalizedMaxDeltaDeviation = 0.0030f;

        /// <summary>Minimum deformed/rest edge-length ratio that triggers rest-pose deviation tightening.</summary>
        public const float ExpansionScaleThreshold = 1.25f;

        private const short MaxQuantizedShort = 32760;

        private readonly int[] vertexOffsets;
        private readonly BlendShapeSparseDelta[] entries;
        private readonly ulong[] vertexShapeMasks;
        private readonly float[] vertexExpansionScales;
        private readonly int[] guardShapeIndices;
        private readonly float3[] guardShapeDeltas;
        private readonly float guardNoiseSq;
        private readonly bool hasExpansion;
        private readonly BlendShapeDeformationKey cacheKey;

        /// <summary>Number of source mesh vertices addressed by this deformation table.</summary>
        public int VertexCount { get; }

        /// <summary>Number of deduplicated non-empty guarded blendshape frames encoded in CSR.</summary>
        public int ShapeCount { get; }

        /// <summary>Local-space displacement scale per quantized <see cref="short"/> unit.</summary>
        public float DeltaScale { get; }

        /// <summary>Maximum allowed cumulative blendshape delta error in local mesh units during Stage 1.</summary>
        public float MaxDeltaDeviation { get; }

        /// <summary>Quadratic QEM cost penalty weight for blendshape delta divergence.</summary>
        public float PenaltyStrength { get; }

        /// <summary>Number of representative guard shapes stored in <see cref="GuardShapeDeltas"/>.</summary>
        public int GuardShapeCount { get; }

        /// <summary>Total number of non-zero sparse delta entries.</summary>
        public int EntryCount => entries.Length;

        /// <summary>True when no guarded blendshape deformations or overlay expansion caps are present.</summary>
        public bool IsEmpty => VertexCount == 0 || (entries.Length == 0 && GuardShapeCount == 0 && !hasExpansion);

        internal BlendShapeDeformationKey CacheKey => cacheKey;

        internal int EstimatedBytes =>
            128 +
            vertexOffsets.Length * sizeof(int) +
            entries.Length * 8 +
            vertexShapeMasks.Length * sizeof(ulong) +
            vertexExpansionScales.Length * sizeof(float) +
            guardShapeIndices.Length * sizeof(int) +
            guardShapeDeltas.Length * 12;

        internal ReadOnlySpan<int> VertexOffsets => vertexOffsets;
        internal ReadOnlySpan<BlendShapeSparseDelta> Entries => entries;
        internal ReadOnlySpan<ulong> VertexShapeMasks => vertexShapeMasks;
        internal ReadOnlySpan<float> VertexExpansionScales => vertexExpansionScales;
        internal ReadOnlySpan<int> GuardShapeIndices => guardShapeIndices;
        internal ReadOnlySpan<float3> GuardShapeDeltas => guardShapeDeltas;

        private BlendShapeDeformationData(
            int vertexCount,
            int shapeCount,
            float deltaScale,
            float maxDeltaDeviation,
            float penaltyStrength,
            int[] vertexOffsets,
            BlendShapeSparseDelta[] entries,
            ulong[] vertexShapeMasks,
            float[] vertexExpansionScales,
            int guardShapeCount,
            int[] guardShapeIndices,
            float3[] guardShapeDeltas,
            float guardNoiseSq)
        {
            VertexCount = vertexCount;
            ShapeCount = shapeCount;
            DeltaScale = deltaScale;
            MaxDeltaDeviation = maxDeltaDeviation;
            PenaltyStrength = penaltyStrength;
            this.vertexOffsets = vertexOffsets;
            this.entries = entries;
            this.vertexShapeMasks = vertexShapeMasks;
            this.vertexExpansionScales = vertexExpansionScales;
            GuardShapeCount = guardShapeCount;
            this.guardShapeIndices = guardShapeIndices;
            this.guardShapeDeltas = guardShapeDeltas;
            this.guardNoiseSq = guardNoiseSq;
            var anyExpansion = false;
            for (var i = 0; i < vertexExpansionScales.Length; i++)
            {
                if (vertexExpansionScales[i] > ExpansionScaleThreshold)
                {
                    anyExpansion = true;
                    break;
                }
            }
            hasExpansion = anyExpansion;
            cacheKey = ComputeKey(
                vertexCount, shapeCount, deltaScale, maxDeltaDeviation, penaltyStrength,
                vertexOffsets, entries, vertexExpansionScales, guardShapeCount, guardShapeIndices, guardShapeDeltas);
        }

        /// <summary>
        /// Resolves a scale-appropriate normalized blendshape delta tolerance from a mesh's
        /// <see cref="FaQemOptions.MaxSurfaceDeviation"/>.
        /// </summary>
        public static float ResolveNormalizedMaxDeltaDeviation(float maxSurfaceDeviation)
        {
            if (!float.IsFinite(maxSurfaceDeviation) || maxSurfaceDeviation <= 0f)
                return DefaultNormalizedMaxDeltaDeviation;
            return math.clamp(maxSurfaceDeviation * 2.0f, MinNormalizedMaxDeltaDeviation, MaxNormalizedMaxDeltaDeviation);
        }

        /// <summary>
        /// Builds a <see cref="BlendShapeDeformationData"/> snapshot from <paramref name="source"/>.
        /// Pass <paramref name="guardedShapeIndices"/> to restrict protection to a specific set of
        /// animated/viseme/eyelid blendshapes, or <see langword="null"/> to guard all non-empty shapes.
        /// </summary>
        public static BlendShapeDeformationData? FromMesh(
            Mesh source,
            IReadOnlyList<int>? guardedShapeIndices = null,
            float normalizedMaxDeltaDeviation = DefaultNormalizedMaxDeltaDeviation,
            float penaltyStrength = DefaultPenaltyStrength,
            IReadOnlyList<int>? priorityGuardShapeIndices = null,
            bool useMeshUtility = false,
            IReadOnlyCollection<int>? excludedShapeIndices = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (!float.IsFinite(normalizedMaxDeltaDeviation) || normalizedMaxDeltaDeviation <= 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(normalizedMaxDeltaDeviation),
                    $"Normalized max delta deviation must be finite and positive (got {normalizedMaxDeltaDeviation}).");
            }
            if (!float.IsFinite(penaltyStrength) || penaltyStrength < 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(penaltyStrength),
                    $"Blendshape penalty strength must be finite and non-negative (got {penaltyStrength}).");
            }

            var vertexCount = source.vertexCount;
            var totalShapes = source.blendShapeCount;
            if (vertexCount == 0 || totalShapes == 0) return null;

            HashSet<int>? excludedSet = null;
            if (excludedShapeIndices != null && excludedShapeIndices.Count > 0)
            {
                excludedSet = new HashSet<int>(excludedShapeIndices);
            }

            List<int> shapeIndices;
            if (guardedShapeIndices != null)
            {
                var seen = new HashSet<int>();
                shapeIndices = new List<int>(guardedShapeIndices.Count);
                for (var i = 0; i < guardedShapeIndices.Count; i++)
                {
                    var si = guardedShapeIndices[i];
                    if ((uint)si >= (uint)totalShapes) continue;
                    if (excludedSet != null && excludedSet.Contains(si)) continue;
                    if (seen.Add(si)) shapeIndices.Add(si);
                }
                shapeIndices.Sort();
            }
            else
            {
                shapeIndices = new List<int>(totalShapes);
                for (var si = 0; si < totalShapes; si++)
                {
                    if (excludedSet != null && excludedSet.Contains(si)) continue;
                    shapeIndices.Add(si);
                }
            }
            if (shapeIndices.Count == 0) return null;

            HashSet<int>? prioritySet = null;
            if (priorityGuardShapeIndices != null && priorityGuardShapeIndices.Count > 0)
            {
                prioritySet = new HashSet<int>(priorityGuardShapeIndices);
            }

            // Read source vertices and unique triangle edges safely on both readable and non-Read/Write meshes.
            Vector3[] vertices;
            int[] edgeA;
            int[] edgeB;
            double[] edgeRestLen;
            float meshDiagonal;
            using (var meshDataArray = MeshDataHelpers.AcquireReadOnlyMeshData(source, useMeshUtility))
            {
                var data = meshDataArray[0];
                using var nativeVerts = new NativeArray<Vector3>(vertexCount, Allocator.Temp);
                data.GetVertices(nativeVerts);
                vertices = nativeVerts.ToArray();

                var edgeKeys = new HashSet<long>();
                var min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                var max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
                var hasAnyVert = false;

                for (var sub = 0; sub < data.subMeshCount; sub++)
                {
                    var desc = data.GetSubMesh(sub);
                    if (desc.topology != MeshTopology.Triangles || desc.indexCount < 3) continue;
                    using var indices = new NativeArray<int>(desc.indexCount, Allocator.Temp);
                    data.GetIndices(indices, sub, applyBaseVertex: true);
                    for (var i = 0; i + 2 < indices.Length; i += 3)
                    {
                        var v0 = indices[i];
                        var v1 = indices[i + 1];
                        var v2 = indices[i + 2];
                        if ((uint)v0 >= (uint)vertexCount || (uint)v1 >= (uint)vertexCount || (uint)v2 >= (uint)vertexCount)
                            continue;
                        if (v0 == v1 || v1 == v2 || v2 == v0) continue;

                        static void AddEdge(HashSet<long> set, int a, int b)
                        {
                            if (a > b) (a, b) = (b, a);
                            set.Add(((long)a << 32) | (uint)b);
                        }
                        AddEdge(edgeKeys, v0, v1);
                        AddEdge(edgeKeys, v1, v2);
                        AddEdge(edgeKeys, v2, v0);

                        for (var c = 0; c < 3; c++)
                        {
                            var p = vertices[c == 0 ? v0 : c == 1 ? v1 : v2];
                            if (!float.IsFinite(p.x) || !float.IsFinite(p.y) || !float.IsFinite(p.z)) continue;
                            hasAnyVert = true;
                            min = Vector3.Min(min, p);
                            max = Vector3.Max(max, p);
                        }
                    }
                }

                if (!hasAnyVert)
                {
                    for (var v = 0; v < vertexCount; v++)
                    {
                        var p = vertices[v];
                        if (!float.IsFinite(p.x) || !float.IsFinite(p.y) || !float.IsFinite(p.z)) continue;
                        hasAnyVert = true;
                        min = Vector3.Min(min, p);
                        max = Vector3.Max(max, p);
                    }
                }

                meshDiagonal = hasAnyVert ? Vector3.Distance(min, max) : 0f;
                if (!float.IsFinite(meshDiagonal) || meshDiagonal <= 1e-6f) return null;

                edgeA = new int[edgeKeys.Count];
                edgeB = new int[edgeKeys.Count];
                edgeRestLen = new double[edgeKeys.Count];
                var eIdx = 0;
                foreach (var key in edgeKeys)
                {
                    var a = (int)(key >> 32);
                    var b = (int)(key & 0xFFFFFFFFL);
                    edgeA[eIdx] = a;
                    edgeB[eIdx] = b;
                    var pa = vertices[a];
                    var pb = vertices[b];
                    var rx = (double)pa.x - (double)pb.x;
                    var ry = (double)pa.y - (double)pb.y;
                    var rz = (double)pa.z - (double)pb.z;
                    edgeRestLen[eIdx] = math.sqrt(rx * rx + ry * ry + rz * rz);
                    eIdx++;
                }
            }

            var maxDeltaDeviation = math.max(1e-6f, normalizedMaxDeltaDeviation * meshDiagonal);
            var deltaNoise = math.max(1e-6f, meshDiagonal * 5e-5f);
            var deltaNoiseSq = deltaNoise * deltaNoise;
            var guardEdgeThreshold = math.min(maxDeltaDeviation * 0.5f, math.max(1e-6f, meshDiagonal * 0.001f));
            var guardEdgeThresholdSq = guardEdgeThreshold * guardEdgeThreshold;

            var deltaBuffer = new Vector3[vertexCount];
            Vector3[]? compareBuffer = null;
            var uniqueByHash = new Dictionary<(ulong H1, ulong H2), List<int>>();
            var uniqueFrames = new List<(int ShapeIndex, int FrameIndex, bool IsPriority, int[] NonZeroVerts, float3[] NonZeroDeltas, int[] HighDivEdges)>();
            var vertexEntryCounts = new int[vertexCount];
            var vertexExpansionScales = new float[vertexCount];
            for (var v = 0; v < vertexCount; v++) vertexExpansionScales[v] = 1f;
            var anyExpansion = false;
            var maxAbsCoord = 0f;

            var edgeCount = edgeA.Length;
            var highDivScratch = new List<int>(Math.Min(edgeCount, 1024));
            var nzVertScratch = new List<int>(Math.Min(vertexCount, 2048));
            var nzDeltaScratch = new List<float3>(Math.Min(vertexCount, 2048));

            for (var idx = 0; idx < shapeIndices.Count; idx++)
            {
                var si = shapeIndices[idx];
                var isPriority = prioritySet != null && prioritySet.Contains(si);
                var frameCount = source.GetBlendShapeFrameCount(si);
                for (var fi = 0; fi < frameCount; fi++)
                {
                    source.GetBlendShapeFrameVertices(si, fi, deltaBuffer, null, null);

                    // Sanitize non-finite deltas and compute the exact full-frame identity hash BEFORE
                    // CSR noise filtering so sub-noise differences still distinguish full-precision guard
                    // frames and tiny rest-shrunk edges record true expansion ratios.
                    var anyFiniteNonZero = false;
                    var fh1 = 14695981039346656037UL;
                    var fh2 = 0x9E3779B97F4A7C15UL;
                    for (var v = 0; v < vertexCount; v++)
                    {
                        var d = deltaBuffer[v];
                        if (!float.IsFinite(d.x) || !float.IsFinite(d.y) || !float.IsFinite(d.z))
                        {
                            deltaBuffer[v] = Vector3.zero;
                        }
                        else if (d.x != 0f || d.y != 0f || d.z != 0f)
                        {
                            anyFiniteNonZero = true;
                            var fx = d.x == 0f ? 0f : d.x;
                            var fy = d.y == 0f ? 0f : d.y;
                            var fz = d.z == 0f ? 0f : d.z;
                            deltaBuffer[v] = new Vector3(fx, fy, fz);
                            Mix(ref fh1, ref fh2, (ulong)(uint)v);
                            Mix(ref fh1, ref fh2, ((ulong)math.asuint(fx)) | ((ulong)math.asuint(fy) << 32));
                            Mix(ref fh1, ref fh2, math.asuint(fz));
                        }
                        else
                        {
                            deltaBuffer[v] = Vector3.zero;
                        }
                    }

                    if (!anyFiniteNonZero) continue;

                    // Compute rest-shrunk edge expansion ratios in double precision from unfiltered
                    // finite frame deltas for every frame (before CSR sparsification and deduplication),
                    // using (pa - pb) + (da - db) to avoid cancellation under large common translations.
                    for (var e = 0; e < edgeCount; e++)
                    {
                        var a = edgeA[e];
                        var b = edgeB[e];
                        var da = deltaBuffer[a];
                        var db = deltaBuffer[b];
                        var ddx = (double)da.x - (double)db.x;
                        var ddy = (double)da.y - (double)db.y;
                        var ddz = (double)da.z - (double)db.z;
                        if (ddx == 0d && ddy == 0d && ddz == 0d) continue;

                        var pa = vertices[a];
                        var pb = vertices[b];
                        var rx = (double)pa.x - (double)pb.x;
                        var ry = (double)pa.y - (double)pb.y;
                        var rz = (double)pa.z - (double)pb.z;
                        var ex = rx + ddx;
                        var ey = ry + ddy;
                        var ez = rz + ddz;
                        var defLen = math.sqrt(ex * ex + ey * ey + ez * ez);
                        if (!math.isfinite(defLen)) continue;

                        var rlen = edgeRestLen[e];
                        if (rlen > 0d)
                        {
                            if (defLen > rlen)
                            {
                                var ratioD = defLen / rlen;
                                var ratio = !math.isfinite(ratioD) || ratioD >= float.MaxValue
                                    ? float.PositiveInfinity
                                    : (float)ratioD;
                                if (ratio > vertexExpansionScales[a]) vertexExpansionScales[a] = ratio;
                                if (ratio > vertexExpansionScales[b]) vertexExpansionScales[b] = ratio;
                                if (ratio > ExpansionScaleThreshold) anyExpansion = true;
                            }
                        }
                        else if (defLen > 0d)
                        {
                            // Genuinely collapsed zero-length rest edge expands under deformation:
                            // enforce strict zero rest deviation cap.
                            vertexExpansionScales[a] = float.PositiveInfinity;
                            vertexExpansionScales[b] = float.PositiveInfinity;
                            anyExpansion = true;
                        }
                    }

                    if (uniqueFrames.Count >= ushort.MaxValue) continue;

                    // Deduplicate only on exact full-precision match across all vertices (before
                    // CSR noise filtering), so guard-frame selection and priority promotion never
                    // merge frames that differ on small facial features.
                    var frameHash = (FinalizeHash(fh1), FinalizeHash(fh2));
                    var duplicateIdx = -1;
                    if (uniqueByHash.TryGetValue(frameHash, out var bucket))
                    {
                        compareBuffer ??= new Vector3[vertexCount];
                        for (var bi = 0; bi < bucket.Count; bi++)
                        {
                            var candIdx = bucket[bi];
                            var cand = uniqueFrames[candIdx];
                            source.GetBlendShapeFrameVertices(cand.ShapeIndex, cand.FrameIndex, compareBuffer, null, null);
                            var exactMatch = true;
                            for (var v = 0; v < vertexCount; v++)
                            {
                                var cd = compareBuffer[v];
                                if (!float.IsFinite(cd.x) || !float.IsFinite(cd.y) || !float.IsFinite(cd.z))
                                    cd = Vector3.zero;
                                else
                                    cd = new Vector3(cd.x == 0f ? 0f : cd.x, cd.y == 0f ? 0f : cd.y, cd.z == 0f ? 0f : cd.z);
                                var cur = deltaBuffer[v];
                                if (math.asuint(cd.x) != math.asuint(cur.x) ||
                                    math.asuint(cd.y) != math.asuint(cur.y) ||
                                    math.asuint(cd.z) != math.asuint(cur.z))
                                {
                                    exactMatch = false;
                                    break;
                                }
                            }
                            if (exactMatch)
                            {
                                duplicateIdx = candIdx;
                                break;
                            }
                        }
                    }

                    if (duplicateIdx >= 0)
                    {
                        // If a priority shape is a bit-exact full-precision duplicate of an
                        // already-recorded non-priority frame, promote that exact frame and adopt
                        // the priority channel's identity.
                        if (isPriority && !uniqueFrames[duplicateIdx].IsPriority)
                        {
                            var promoted = uniqueFrames[duplicateIdx];
                            promoted.IsPriority = true;
                            promoted.ShapeIndex = si;
                            promoted.FrameIndex = fi;
                            uniqueFrames[duplicateIdx] = promoted;
                        }
                        continue;
                    }

                    nzVertScratch.Clear();
                    nzDeltaScratch.Clear();
                    for (var v = 0; v < vertexCount; v++)
                    {
                        var d = deltaBuffer[v];
                        var sq = d.x * d.x + d.y * d.y + d.z * d.z;
                        if (sq <= deltaNoiseSq)
                        {
                            deltaBuffer[v] = Vector3.zero;
                            continue;
                        }

                        var f3 = new float3(d.x, d.y, d.z);
                        nzVertScratch.Add(v);
                        nzDeltaScratch.Add(f3);

                        var ax = math.abs(d.x);
                        var ay = math.abs(d.y);
                        var az = math.abs(d.z);
                        if (ax > maxAbsCoord) maxAbsCoord = ax;
                        if (ay > maxAbsCoord) maxAbsCoord = ay;
                        if (az > maxAbsCoord) maxAbsCoord = az;
                    }

                    if (nzVertScratch.Count == 0) continue;

                    for (var k = 0; k < nzVertScratch.Count; k++)
                        vertexEntryCounts[nzVertScratch[k]]++;

                    highDivScratch.Clear();
                    for (var e = 0; e < edgeCount; e++)
                    {
                        var a = edgeA[e];
                        var b = edgeB[e];
                        var da = deltaBuffer[a];
                        var db = deltaBuffer[b];
                        var dx = da.x - db.x;
                        var dy = da.y - db.y;
                        var dz = da.z - db.z;
                        var diffSq = dx * dx + dy * dy + dz * dz;
                        if (diffSq >= guardEdgeThresholdSq)
                            highDivScratch.Add(e);
                    }

                    var newIdx = uniqueFrames.Count;
                    uniqueFrames.Add((si, fi, isPriority, nzVertScratch.ToArray(), nzDeltaScratch.ToArray(), highDivScratch.ToArray()));
                    if (bucket == null)
                    {
                        bucket = new List<int>(1);
                        uniqueByHash[frameHash] = bucket;
                    }
                    bucket.Add(newIdx);
                }
            }

            if ((uniqueFrames.Count == 0 || maxAbsCoord <= 0f) && !anyExpansion) return null;

            var deltaScale = maxAbsCoord > 0f ? math.max(1e-7f, maxAbsCoord / MaxQuantizedShort) : 0f;
            var invDeltaScale = deltaScale > 0f ? 1.0 / deltaScale : 0.0;

            var vertexOffsets = new int[vertexCount + 1];
            var totalEntries = 0;
            for (var v = 0; v < vertexCount; v++)
            {
                vertexOffsets[v] = totalEntries;
                totalEntries += vertexEntryCounts[v];
            }
            vertexOffsets[vertexCount] = totalEntries;

            var entries = new BlendShapeSparseDelta[totalEntries];
            var vertexShapeMasks = new ulong[vertexCount];
            var writeCursors = new int[vertexCount];
            Array.Copy(vertexOffsets, writeCursors, vertexCount);

            for (var u = 0; u < uniqueFrames.Count; u++)
            {
                var shapeId = (ushort)u;
                var maskBit = 1UL << (u & 63);
                var nzVerts = uniqueFrames[u].NonZeroVerts;
                var nzDeltas = uniqueFrames[u].NonZeroDeltas;
                for (var k = 0; k < nzVerts.Length; k++)
                {
                    var v = nzVerts[k];
                    var d = nzDeltas[k];
                    var qx = (short)math.clamp((int)Math.Round(d.x * invDeltaScale), -MaxQuantizedShort, MaxQuantizedShort);
                    var qy = (short)math.clamp((int)Math.Round(d.y * invDeltaScale), -MaxQuantizedShort, MaxQuantizedShort);
                    var qz = (short)math.clamp((int)Math.Round(d.z * invDeltaScale), -MaxQuantizedShort, MaxQuantizedShort);
                    entries[writeCursors[v]++] = new BlendShapeSparseDelta(shapeId, qx, qy, qz);
                    vertexShapeMasks[v] |= maskBit;
                }
            }

            // Greedy max-coverage selection of up to MaxGuardShapes key deformed shapes for flip guards:
            // prioritize VRC visemes/eyelids first (up to 4 slots), then fill remaining slots by novel
            // high-divergence edge coverage. Populate guard rows from the unfiltered full-precision
            // source frames so flip guards evaluate the exact same expression the output mesh displays;
            // active rest-weight subtraction is applied dynamically in FillEffectiveGuardDeltas so
            // FaQemInputs.WithActiveBlendShapes never stales or double-counts active shapes.
            var selectedGuardIndices = SelectGuardFrames(uniqueFrames, edgeCount);
            var guardShapeCount = selectedGuardIndices.Count;
            var guardShapeIndices = new int[guardShapeCount];
            var guardShapeDeltas = new float3[guardShapeCount * vertexCount];
            for (var g = 0; g < guardShapeCount; g++)
            {
                var frame = uniqueFrames[selectedGuardIndices[g]];
                guardShapeIndices[g] = frame.ShapeIndex;
                var rowOffset = g * vertexCount;
                source.GetBlendShapeFrameVertices(frame.ShapeIndex, frame.FrameIndex, deltaBuffer, null, null);
                for (var v = 0; v < vertexCount; v++)
                {
                    var d = deltaBuffer[v];
                    guardShapeDeltas[rowOffset + v] =
                        float.IsFinite(d.x) && float.IsFinite(d.y) && float.IsFinite(d.z)
                            ? new float3(d.x, d.y, d.z)
                            : float3.zero;
                }
            }

            return new BlendShapeDeformationData(
                vertexCount,
                uniqueFrames.Count,
                deltaScale,
                maxDeltaDeviation,
                penaltyStrength,
                vertexOffsets,
                entries,
                vertexShapeMasks,
                vertexExpansionScales,
                guardShapeCount,
                guardShapeIndices,
                guardShapeDeltas,
                deltaNoiseSq);
        }

        /// <summary>
        /// Populates <paramref name="destination"/> with effective guard-shape deltas relative to the
        /// displayed pose (<c>restPos + ActiveDeltas</c>). Whenever a guarded shape is already active in
        /// <paramref name="activeBlendShapes"/>, subtracts its active contribution so the flip guard tests
        /// the exact frame expression without double-counting (or tests turning the shape off to 0% when
        /// already at that exact frame's weight in the displayed pose).
        /// </summary>
        internal void FillEffectiveGuardDeltas(
            Mesh source,
            ActiveBlendShapeWeights? activeBlendShapes,
            NativeList<float3> destination)
        {
            destination.Clear();
            if (GuardShapeCount <= 0 || guardShapeDeltas.Length == 0 || VertexCount <= 0) return;

            destination.ResizeUninitialized(guardShapeDeltas.Length);
            for (var i = 0; i < guardShapeDeltas.Length; i++)
                destination[i] = guardShapeDeltas[i];

            if (activeBlendShapes == null || activeBlendShapes.IsEmpty || source == null) return;

            Vector3[]? frameScratch = null;
            float3[]? activeContrib = null;
            var totalShapes = source.blendShapeCount;

            for (var g = 0; g < GuardShapeCount; g++)
            {
                var shapeIndex = guardShapeIndices[g];
                if ((uint)shapeIndex >= (uint)totalShapes) continue;

                var foundActive = false;
                var activeWeight = 0f;
                for (var i = 0; i < activeBlendShapes.Count; i++)
                {
                    var aw = activeBlendShapes[i];
                    if (aw.ShapeIndex == shapeIndex)
                    {
                        foundActive = true;
                        activeWeight = aw.Weight;
                        break;
                    }
                    if (aw.ShapeIndex > shapeIndex) break;
                }
                if (!foundActive) continue;

                frameScratch ??= new Vector3[VertexCount];
                activeContrib ??= new float3[VertexCount];
                Array.Clear(activeContrib, 0, VertexCount);

                ActiveBlendShapeWeights.ResolveFrameWeights(
                    source, shapeIndex, activeWeight, out var f0, out var c0, out var f1, out var c1);
                if (f0 >= 0 && MathF.Abs(c0) > 1e-7f)
                {
                    source.GetBlendShapeFrameVertices(shapeIndex, f0, frameScratch, null, null);
                    for (var v = 0; v < VertexCount; v++)
                    {
                        var d = frameScratch[v];
                        if (float.IsFinite(d.x) && float.IsFinite(d.y) && float.IsFinite(d.z))
                            activeContrib[v] += new float3(d.x * c0, d.y * c0, d.z * c0);
                    }
                }
                if (f1 >= 0 && MathF.Abs(c1) > 1e-7f)
                {
                    source.GetBlendShapeFrameVertices(shapeIndex, f1, frameScratch, null, null);
                    for (var v = 0; v < VertexCount; v++)
                    {
                        var d = frameScratch[v];
                        if (float.IsFinite(d.x) && float.IsFinite(d.y) && float.IsFinite(d.z))
                            activeContrib[v] += new float3(d.x * c1, d.y * c1, d.z * c1);
                    }
                }

                var rowOff = g * VertexCount;
                var maxDiffSq = 0f;
                for (var v = 0; v < VertexCount; v++)
                {
                    var diff = destination[rowOff + v] - activeContrib[v];
                    destination[rowOff + v] = diff;
                    var sq = math.lengthsq(diff);
                    if (sq > maxDiffSq) maxDiffSq = sq;
                }
                if (maxDiffSq <= guardNoiseSq)
                {
                    for (var v = 0; v < VertexCount; v++)
                        destination[rowOff + v] = -activeContrib[v];
                }
            }
        }

        /// <summary>
        /// Builds per-vertex normalized surface deviation limits tightening rest-shrunk overlays
        /// proportionally to their maximum blendshape expansion ratio so they obey
        /// <paramref name="baseMaxSurfaceDeviation"/> in their expanded displayed state.
        /// Sub-step tolerances pass directly to <see cref="PerVertexDeviationLimits.FromNormalizedLimits"/>
        /// for conservative zero-cap quantization rather than rounding upward.
        /// </summary>
        public PerVertexDeviationLimits? BuildExpansionDeviationLimits(float baseMaxSurfaceDeviation)
        {
            if (!float.IsFinite(baseMaxSurfaceDeviation) || baseMaxSurfaceDeviation <= 0f || VertexCount == 0)
                return null;

            const float subStepZeroCapRequest = 1e-9f;
            var anyTightened = false;
            var limits = new float[VertexCount];
            for (var v = 0; v < VertexCount; v++)
            {
                var scale = vertexExpansionScales[v];
                if (scale > ExpansionScaleThreshold)
                {
                    var tightened = float.IsPositiveInfinity(scale)
                        ? subStepZeroCapRequest
                        : math.max(subStepZeroCapRequest, baseMaxSurfaceDeviation / scale);
                    if (tightened < baseMaxSurfaceDeviation)
                    {
                        limits[v] = tightened;
                        anyTightened = true;
                        continue;
                    }
                }
                limits[v] = float.PositiveInfinity;
            }
            return anyTightened ? PerVertexDeviationLimits.FromNormalizedLimits(limits) : null;
        }

        private static List<int> SelectGuardFrames(
            List<(int ShapeIndex, int FrameIndex, bool IsPriority, int[] NonZeroVerts, float3[] NonZeroDeltas, int[] HighDivEdges)> frames,
            int edgeCount)
        {
            var selected = new List<int>(MaxGuardShapes);
            if (frames.Count == 0 || edgeCount == 0) return selected;

            var used = new bool[frames.Count];
            var coveredEdge = new bool[edgeCount];

            void PickPass(bool priorityOnly, int limit)
            {
                while (selected.Count < limit)
                {
                    var bestIdx = -1;
                    var bestGain = 0;
                    for (var i = 0; i < frames.Count; i++)
                    {
                        if (used[i]) continue;
                        if (priorityOnly && !frames[i].IsPriority) continue;
                        var highEdges = frames[i].HighDivEdges;
                        if (highEdges.Length == 0) continue;
                        var gain = 0;
                        for (var k = 0; k < highEdges.Length; k++)
                        {
                            if (!coveredEdge[highEdges[k]]) gain++;
                        }
                        if (gain > bestGain)
                        {
                            bestGain = gain;
                            bestIdx = i;
                        }
                    }
                    if (bestIdx < 0) break;
                    used[bestIdx] = true;
                    selected.Add(bestIdx);
                    var chosenEdges = frames[bestIdx].HighDivEdges;
                    for (var k = 0; k < chosenEdges.Length; k++)
                        coveredEdge[chosenEdges[k]] = true;
                }
            }

            // Reserve up to half the guard slots for priority viseme/eyelid shapes, then fill remaining
            // slots from all guarded shapes by novel high-divergence edge coverage.
            PickPass(priorityOnly: true, limit: MaxGuardShapes / 2);
            PickPass(priorityOnly: false, limit: MaxGuardShapes);

            // If no shape exceeded the high-divergence edge threshold (e.g. smooth shear shapes),
            // still pick representative non-empty shapes by affected vertex count so flip guards stay active.
            if (selected.Count == 0)
            {
                while (selected.Count < MaxGuardShapes)
                {
                    var bestIdx = -1;
                    var bestScore = 0;
                    for (var i = 0; i < frames.Count; i++)
                    {
                        if (used[i]) continue;
                        var score = frames[i].NonZeroVerts.Length;
                        if (score <= 0) continue;
                        if (frames[i].IsPriority) score += 1000000;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestIdx = i;
                        }
                    }
                    if (bestIdx < 0) break;
                    used[bestIdx] = true;
                    selected.Add(bestIdx);
                }
            }
            return selected;
        }

        private static BlendShapeDeformationKey ComputeKey(
            int vertexCount,
            int shapeCount,
            float deltaScale,
            float maxDeltaDeviation,
            float penaltyStrength,
            int[] vertexOffsets,
            BlendShapeSparseDelta[] entries,
            float[] vertexExpansionScales,
            int guardShapeCount,
            int[] guardShapeIndices,
            float3[] guardShapeDeltas)
        {
            var h1 = 14695981039346656037UL;
            var h2 = 0x9E3779B97F4A7C15UL;

            Mix(ref h1, ref h2, (ulong)(uint)vertexCount);
            Mix(ref h1, ref h2, (ulong)(uint)shapeCount);
            Mix(ref h1, ref h2, math.asuint(deltaScale));
            Mix(ref h1, ref h2, math.asuint(maxDeltaDeviation));
            Mix(ref h1, ref h2, math.asuint(penaltyStrength));
            Mix(ref h1, ref h2, (ulong)(uint)guardShapeCount);
            Mix(ref h1, ref h2, (ulong)(uint)entries.Length);

            for (var i = 0; i < vertexOffsets.Length; i++)
                Mix(ref h1, ref h2, (ulong)(uint)vertexOffsets[i]);

            for (var i = 0; i < entries.Length; i++)
            {
                var e = entries[i];
                var packed = ((ulong)e.ShapeId)
                    | ((ulong)(ushort)e.Dx << 16)
                    | ((ulong)(ushort)e.Dy << 32)
                    | ((ulong)(ushort)e.Dz << 48);
                Mix(ref h1, ref h2, packed);
            }

            for (var i = 0; i < vertexExpansionScales.Length; i++)
                Mix(ref h1, ref h2, math.asuint(vertexExpansionScales[i]));

            for (var i = 0; i < guardShapeIndices.Length; i++)
                Mix(ref h1, ref h2, (ulong)(uint)guardShapeIndices[i]);

            for (var i = 0; i < guardShapeDeltas.Length; i++)
            {
                var d = guardShapeDeltas[i];
                Mix(ref h1, ref h2, ((ulong)math.asuint(d.x)) | ((ulong)math.asuint(d.y) << 32));
                Mix(ref h1, ref h2, math.asuint(d.z));
            }

            return new BlendShapeDeformationKey(
                FinalizeHash(h1),
                FinalizeHash(h2),
                maxDeltaDeviation,
                penaltyStrength,
                vertexCount,
                shapeCount,
                guardShapeCount);
        }

        private static void Mix(ref ulong h1, ref ulong h2, ulong value)
        {
            unchecked
            {
                // Propagate high bits (including bit 63) into low bits on every word so
                // sign-bit differences across even vertex counts can never cancel.
                h1 ^= value + 0x9E3779B97F4A7C15UL + (h1 << 6) + (h1 >> 2);
                h1 ^= h1 >> 30;
                h1 *= 0xBF58476D1CE4E5B9UL;
                h1 ^= h1 >> 27;

                h2 ^= value;
                h2 = (h2 << 31) | (h2 >> 33);
                h2 *= 0x94D049BB133111EBUL;
                h2 ^= h2 >> 31;
            }
        }

        private static ulong FinalizeHash(ulong h)
        {
            unchecked
            {
                h ^= h >> 33;
                h *= 0xFF51AFD7ED558CCDUL;
                h ^= h >> 33;
                h *= 0xC4CEB9FE1A85EC53UL;
                h ^= h >> 33;
                return h;
            }
        }

        internal void Validate(int meshVertexCount)
        {
            if (VertexCount != meshVertexCount)
            {
                throw new ArgumentException(
                    $"BlendShapeDeformationData vertex count ({VertexCount}) does not match the source mesh vertex count ({meshVertexCount}).",
                    nameof(BlendShapeDeformationData));
            }
        }

        /// <inheritdoc/>
        public bool Equals(BlendShapeDeformationData? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null ||
                cacheKey != other.cacheKey ||
                DeltaScale != other.DeltaScale ||
                entries.Length != other.entries.Length ||
                vertexOffsets.Length != other.vertexOffsets.Length ||
                guardShapeIndices.Length != other.guardShapeIndices.Length ||
                guardShapeDeltas.Length != other.guardShapeDeltas.Length)
            {
                return false;
            }
            for (var i = 0; i < vertexOffsets.Length; i++)
                if (vertexOffsets[i] != other.vertexOffsets[i]) return false;
            for (var i = 0; i < entries.Length; i++)
                if (!entries[i].Equals(other.entries[i])) return false;
            for (var i = 0; i < vertexExpansionScales.Length; i++)
                if (!vertexExpansionScales[i].Equals(other.vertexExpansionScales[i])) return false;
            for (var i = 0; i < guardShapeIndices.Length; i++)
                if (guardShapeIndices[i] != other.guardShapeIndices[i]) return false;
            for (var i = 0; i < guardShapeDeltas.Length; i++)
                if (!guardShapeDeltas[i].Equals(other.guardShapeDeltas[i])) return false;
            return true;
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is BlendShapeDeformationData other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => cacheKey.GetHashCode();
    }
}
