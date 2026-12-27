// Coincident seam-group welding and true open-border separation concepts adapted for FA-QEM from
// CollectSeamPartnersJob.cs in touma-tw/Meshia.MeshSimplification at commit
// 374c3bd17d5f6dddf1db35e8a6db6315a77ae611 (4.2.1).
// Copyright (c) 2026 touma-tw (https://github.com/touma-tw/Meshia.MeshSimplification)
// Original MIT license and copyright notice retained in Licenses/TOUMA-MIT.txt.
using System;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace MeshiaKai.MeshSimplification
{
    /// <summary>
    /// Burst-compatible coincident UV/normal seam grouping and true open-border separation for FA-QEM.
    /// Pairs split vertices only when they share opposite-direction manifold boundary half-edges with
    /// compatible skinning and blendshape deltas, preventing accidental welding of touching disconnected sheets.
    /// </summary>
    internal struct FaQemSeamGroups : IDisposable
    {
        public const int MaxGroupSize = 8;
        public const int RelaxedMaxGroupSize = 15;

        // Require smooth surface continuity (<= 60 deg fold) so 90 deg solidified cloth rims,
        // folded hems, sharp box creases, and double-sided backfaces remain protected.
        private const float MinSeamNormalDot = 0.5f;
        // Antiparallel back-to-back hair-card folds (<= -0.9, i.e. > 154 deg between outward face
        // normals) remain outer silhouette borders when classifying interior seams vs open borders.
        private const float MinInteriorFoldNormalDot = -0.9f;
        // Preserve UV/3D seam corners turning sharper than ~45 degrees as stay-only anchors.
        private const float MinCornerContinuationDot = 0.7f;

        public readonly bool Enabled;
        public readonly bool HasGroups;
        public readonly bool AllowCreaseAndFoldSeams;
        public readonly int MaxAllowedGroupSize;
        public NativeArray<int> GroupId;
        public NativeArray<byte> GroupLocked;
        public NativeArray<byte> GroupStayOnly;
        public NativeArray<byte> IsDoubleSidedInterior;
        public NativeParallelMultiHashMap<int, int> GroupMembers;
        public NativeArray<int> TriangleSubMesh;
        public NativeArray<int> VertexSubMesh;

        private struct BoundaryHalfEdge
        {
            public int A;
            public int B;
            public int SubMesh;
            public float3 Normal;
        }

        public FaQemSeamGroups(
            Mesh.MeshData mesh,
            NativeArray<float3> positions,
            NativeArray<float4> normals,
            NativeArray<float4> texCoords,
            NativeArray<int3> triangles,
            NativeBitArray discardedVertex,
            NativeBitArray discardedTriangle,
            NativeParallelMultiHashMap<int, int> vertexContainingTriangles,
            NativeArray<uint> blendIndices,
            NativeArray<float> blendWeights,
            NativeList<BlendShapeData> blendShapes,
            in FaQemThinShellPairs thinShell,
            NativeArray<byte> seamFlags,
            double3 center,
            double scale,
            bool enabled,
            bool allowCreaseAndFoldSeams = false,
            bool allowThinShellVertices = false)
        {
            Enabled = enabled;
            HasGroups = false;
            AllowCreaseAndFoldSeams = allowCreaseAndFoldSeams;
            MaxAllowedGroupSize = allowCreaseAndFoldSeams ? RelaxedMaxGroupSize : MaxGroupSize;
            var vertexCount = positions.Length;
            if (!enabled || vertexCount < 4)
            {
                GroupId = new NativeArray<int>(0, Allocator.Temp);
                GroupLocked = new NativeArray<byte>(0, Allocator.Temp);
                GroupStayOnly = new NativeArray<byte>(0, Allocator.Temp);
                IsDoubleSidedInterior = new NativeArray<byte>(0, Allocator.Temp);
                GroupMembers = new NativeParallelMultiHashMap<int, int>(0, Allocator.Temp);
                TriangleSubMesh = new NativeArray<int>(0, Allocator.Temp);
                VertexSubMesh = new NativeArray<int>(0, Allocator.Temp);
                return;
            }

            TriangleSubMesh = BuildTriangleSubMeshMap(mesh, triangles.Length);
            VertexSubMesh = BuildVertexSubMeshMap(vertexCount, triangles, discardedTriangle, TriangleSubMesh);
            GroupId = new NativeArray<int>(vertexCount, Allocator.Temp);
            for (var i = 0; i < vertexCount; i++) GroupId[i] = -1;
            IsDoubleSidedInterior = new NativeArray<byte>(allowCreaseAndFoldSeams ? vertexCount : 0, Allocator.Temp, NativeArrayOptions.ClearMemory);

            var tolerance = math.max(1e-7d, scale * 1e-6d);
            var tolSq = tolerance * tolerance;
            var blendShapeTol = math.max(1e-5f, (float)(scale * 1e-4d));
            var blendShapeTolSq = blendShapeTol * blendShapeTol;
            var boneDim = blendIndices.Length > 0 && blendWeights.Length == blendIndices.Length
                ? blendIndices.Length / vertexCount
                : 0;

            using var buckets = new NativeParallelMultiHashMap<int3, int>(math.max(1, vertexCount), Allocator.Temp);
            for (var v = 0; v < vertexCount; v++)
            {
                if (discardedVertex.IsSet(v)) continue;
                buckets.Add((int3)math.floor(((double3)positions[v] - center) / tolerance), v);
            }

            using var clusterParent = new NativeArray<int>(vertexCount, Allocator.Temp);
            using var seamParent = new NativeArray<int>(vertexCount, Allocator.Temp);
            using var incompatibleCoincident = new NativeArray<byte>(vertexCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (var v = 0; v < vertexCount; v++)
            {
                clusterParent.ElementAt(v) = v;
                seamParent.ElementAt(v) = v;
            }

            var anyCoincident = false;
            for (var v = 0; v < vertexCount; v++)
            {
                if (discardedVertex.IsSet(v)) continue;
                var p = (double3)positions[v];
                var key = (int3)math.floor((p - center) / tolerance);
                for (var dx = -1; dx <= 1; dx++)
                for (var dy = -1; dy <= 1; dy++)
                for (var dz = -1; dz <= 1; dz++)
                {
                    foreach (var other in buckets.GetValuesForKey(key + new int3(dx, dy, dz)))
                    {
                        if (other <= v || discardedVertex.IsSet(other)) continue;
                        if (math.lengthsq((double3)positions[other] - p) > tolSq) continue;
                        anyCoincident = true;
                        if (AreSkinningAndBlendShapesCompatible(
                                v, other, boneDim, blendIndices, blendWeights, blendShapes, blendShapeTolSq))
                        {
                            Union(clusterParent, v, other);
                        }
                        else
                        {
                            incompatibleCoincident.ElementAt(v) = 1;
                            incompatibleCoincident.ElementAt(other) = 1;
                        }
                    }
                }
            }

            if (!anyCoincident)
            {
                GroupLocked = new NativeArray<byte>(0, Allocator.Temp);
                GroupStayOnly = new NativeArray<byte>(0, Allocator.Temp);
                GroupMembers = new NativeParallelMultiHashMap<int, int>(0, Allocator.Temp);
                return;
            }

            using var clusterCounts = new NativeArray<int>(vertexCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (var v = 0; v < vertexCount; v++)
            {
                if (discardedVertex.IsSet(v)) continue;
                clusterCounts.ElementAt(Find(clusterParent, v))++;
            }

            // Collect directed 1-face boundary half-edges keyed by (cluster[a], cluster[b]).
            using var halfEdgeMap = new NativeParallelMultiHashMap<int2, BoundaryHalfEdge>(math.max(16, triangles.Length), Allocator.Temp);
            using var halfEdges = new NativeList<BoundaryHalfEdge>(math.max(16, triangles.Length / 4), Allocator.Temp);
            for (var ti = 0; ti < triangles.Length; ti++)
            {
                if (discardedTriangle.IsSet(ti)) continue;
                var t = triangles[ti];
                var pa = positions[t.x];
                var pb = positions[t.y];
                var pc = positions[t.z];
                var cross = math.cross(pb - pa, pc - pa);
                var lenSq = math.lengthsq(cross);
                if (!math.isfinite(lenSq) || lenSq <= 1e-24f) continue;
                var normal = cross * math.rsqrt(lenSq);

                for (var e = 0; e < 3; e++)
                {
                    var a = t[e];
                    var b = t[(e + 1) % 3];
                    var canonical = FaQemTopology.CanonicalEdge(a, b);
                    if (FaQemTopology.CountIncidentFacesLocal(canonical, triangles, discardedTriangle, vertexContainingTriangles) != 1)
                        continue;
                    var ca = Find(clusterParent, a);
                    var cb = Find(clusterParent, b);
                    if (ca == cb) continue;
                    var he = new BoundaryHalfEdge { A = a, B = b, SubMesh = TriangleSubMesh[ti], Normal = normal };
                    halfEdgeMap.Add(new int2(ca, cb), he);
                    halfEdges.Add(he);
                }
            }

            var hasNormals = normals.Length == vertexCount;
            var hasTexCoords = texCoords.Length == vertexCount;

            // Link coincident vertices when they share opposite-direction seam half-edges on the same submesh.
            // In strict mode, require smooth surface continuity (rejecting 90-degree rims and sharp creases);
            // in crease/fold mode (hair strands & relaxed fallback), also weld sharp ridges and back-to-back folds.
            using var matchedSeamEdges = new NativeList<int2>(math.max(16, halfEdges.Length), Allocator.Temp);
            for (var i = 0; i < halfEdges.Length; i++)
            {
                var he = halfEdges[i];
                var ca = Find(clusterParent, he.A);
                var cb = Find(clusterParent, he.B);
                var reverseKey = new int2(cb, ca);
                var matched = false;
                foreach (var twin in halfEdgeMap.GetValuesForKey(reverseKey))
                {
                    if (twin.A == he.B || twin.B == he.A) continue;
                    if (he.SubMesh != twin.SubMesh) continue;
                    if (!allowCreaseAndFoldSeams)
                    {
                        if (math.dot(he.Normal, twin.Normal) <= MinSeamNormalDot) continue;
                        if (hasNormals &&
                            (!AreVertexNormalsCompatible(normals[he.A].xyz, normals[twin.B].xyz) ||
                             !AreVertexNormalsCompatible(normals[he.B].xyz, normals[twin.A].xyz)))
                            continue;
                    }
                    Union(seamParent, he.A, twin.B);
                    Union(seamParent, he.B, twin.A);
                    matched = true;
                }
                if (matched)
                {
                    matchedSeamEdges.Add(new int2(he.A, he.B));
                }
            }

            // In crease/fold mode, also pair coincident interior vertices on back-to-back duplicated cards
            // (exact opposite-facing triangles sharing the same 3 coincident vertex clusters on the same submesh).
            if (allowCreaseAndFoldSeams)
            {
                using var triByClusters = new NativeParallelMultiHashMap<int3, int>(math.max(16, triangles.Length / 4), Allocator.Temp);
                using var triNormals = new NativeArray<float3>(triangles.Length, Allocator.Temp, NativeArrayOptions.ClearMemory);
                for (var ti = 0; ti < triangles.Length; ti++)
                {
                    if (discardedTriangle.IsSet(ti)) continue;
                    var t = triangles[ti];
                    var c0 = Find(clusterParent, t.x);
                    var c1 = Find(clusterParent, t.y);
                    var c2 = Find(clusterParent, t.z);
                    if (c0 == c1 || c1 == c2 || c2 == c0) continue;
                    if (clusterCounts[c0] < 2 || clusterCounts[c1] < 2 || clusterCounts[c2] < 2) continue;
                    var cross = math.cross(positions[t.y] - positions[t.x], positions[t.z] - positions[t.x]);
                    var lenSq = math.lengthsq(cross);
                    if (!math.isfinite(lenSq) || lenSq <= 1e-24f) continue;
                    var n = cross * math.rsqrt(lenSq);
                    triNormals.ElementAt(ti) = n;
                    var key = SortTriple(c0, c1, c2);
                    foreach (var otherTi in triByClusters.GetValuesForKey(key))
                    {
                        if (TriangleSubMesh[otherTi] != TriangleSubMesh[ti]) continue;
                        if (math.dot(n, triNormals[otherTi]) > -0.5f) continue;
                        var ot = triangles[otherTi];
                        PairMatchingClusterCorners(t, ot, clusterParent, seamParent, IsDoubleSidedInterior);
                    }
                    triByClusters.Add(key, ti);
                }
            }

            // Count component sizes and assign dense group IDs for valid seam groups (2..MaxAllowedGroupSize).
            using var rootCounts = new NativeArray<int>(vertexCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (var v = 0; v < vertexCount; v++)
            {
                if (discardedVertex.IsSet(v)) continue;
                rootCounts.ElementAt(Find(seamParent, v))++;
            }

            using var rootToGroup = new NativeArray<int>(vertexCount, Allocator.Temp);
            for (var v = 0; v < vertexCount; v++) rootToGroup.ElementAt(v) = -1;

            var groupCount = 0;
            for (var v = 0; v < vertexCount; v++)
            {
                if (discardedVertex.IsSet(v)) continue;
                var root = Find(seamParent, v);
                if (root != v) continue;
                var size = rootCounts[root];
                if (size >= 2 && size <= MaxAllowedGroupSize)
                {
                    rootToGroup.ElementAt(root) = groupCount++;
                }
            }

            GroupLocked = new NativeArray<byte>(math.max(0, groupCount), Allocator.Temp, NativeArrayOptions.ClearMemory);
            GroupStayOnly = new NativeArray<byte>(math.max(0, groupCount), Allocator.Temp, NativeArrayOptions.ClearMemory);
            GroupMembers = new NativeParallelMultiHashMap<int, int>(math.max(1, groupCount * 3), Allocator.Temp);
            using var groupSubMesh = new NativeArray<int>(math.max(1, groupCount), Allocator.Temp);
            for (var g = 0; g < groupSubMesh.Length; g++) groupSubMesh.ElementAt(g) = -1;

            for (var v = 0; v < vertexCount; v++)
            {
                if (discardedVertex.IsSet(v)) continue;
                var root = Find(seamParent, v);
                var g = rootToGroup[root];
                if (g >= 0)
                {
                    GroupId[v] = g;
                    GroupMembers.Add(g, v);
                    var cRoot = Find(clusterParent, v);
                    // Require COMPLETE coincident cluster membership: if any coincident vertex at this
                    // 3D position (e.g., a backface lining, different submesh, or touching sheet) was not
                    // linked into this seam group, keep the group locked so collapsing it cannot tear a crack.
                    if (incompatibleCoincident[v] != 0 ||
                        rootCounts[root] != clusterCounts[cRoot] ||
                        (!allowThinShellVertices && thinShell.HasPairs && thinShell.Side[v] >= 0))
                    {
                        GroupLocked[g] = 1;
                    }
                    var vSubMesh = VertexSubMesh[v];
                    if (vSubMesh < 0)
                    {
                        GroupLocked[g] = 1;
                    }
                    else if (groupSubMesh[g] < 0)
                    {
                        groupSubMesh.ElementAt(g) = vSubMesh;
                    }
                    else if (groupSubMesh[g] != vSubMesh)
                    {
                        GroupLocked[g] = 1;
                    }
                }
            }

            // Detect seam endpoints, T-junctions, and sharp 3D/UV corners (>~45 deg) on unlocked groups.
            // Those groups stay pinned as valid stay anchors so adjacent straight seam vertices can slide
            // into them without chopping off painted UV island corners or seam endpoints.
            using var seamNeighbors = new NativeParallelMultiHashMap<int, int>(math.max(1, matchedSeamEdges.Length * 2), Allocator.Temp);
            for (var i = 0; i < matchedSeamEdges.Length; i++)
            {
                var e = matchedSeamEdges[i];
                var ga = GroupId[e.x];
                var gb = GroupId[e.y];
                if (ga < 0 || gb < 0 || ga == gb || GroupLocked[ga] != 0 || GroupLocked[gb] != 0)
                    continue;
                seamNeighbors.Add(e.x, e.y);
                seamNeighbors.Add(e.y, e.x);
            }

            var minUvContinuationDot = allowCreaseAndFoldSeams ? 0.0d : (double)MinCornerContinuationDot;
            for (var v = 0; v < vertexCount; v++)
            {
                var g = GroupId[v];
                if (g < 0 || GroupLocked[g] != 0 || GroupStayOnly[g] != 0) continue;
                var n0 = -1;
                var n1 = -1;
                var degree = 0;
                foreach (var nb in seamNeighbors.GetValuesForKey(v))
                {
                    if (nb == n0 || nb == n1) continue;
                    if (degree == 0) n0 = nb;
                    else if (degree == 1) n1 = nb;
                    degree++;
                    if (degree > 2) break;
                }
                if (degree == 0 && allowCreaseAndFoldSeams && IsDoubleSidedInterior.Length > 0 && IsDoubleSidedInterior[v] != 0)
                {
                    // Interior vertex of a back-to-back two-sided card is free to move along the card.
                    continue;
                }
                if (degree != 2)
                {
                    GroupStayOnly.ElementAt(g) = 1;
                    continue;
                }

                var d1 = (double3)positions[v] - (double3)positions[n0];
                var d2 = (double3)positions[n1] - (double3)positions[v];
                var l1Sq = math.lengthsq(d1);
                var l2Sq = math.lengthsq(d2);
                if (l1Sq > 1e-20d && l2Sq > 1e-20d)
                {
                    var cos3d = math.dot(d1, d2) / math.sqrt(l1Sq * l2Sq);
                    if (!math.isfinite(cos3d) || cos3d < MinCornerContinuationDot)
                    {
                        GroupStayOnly.ElementAt(g) = 1;
                        continue;
                    }
                }

                if (hasTexCoords)
                {
                    var u1 = (double2)texCoords[v].xy - (double2)texCoords[n0].xy;
                    var u2 = (double2)texCoords[n1].xy - (double2)texCoords[v].xy;
                    var ul1Sq = math.lengthsq(u1);
                    var ul2Sq = math.lengthsq(u2);
                    if (ul1Sq > 1e-16d && ul2Sq > 1e-16d)
                    {
                        var cosUv = math.dot(u1, u2) / math.sqrt(ul1Sq * ul2Sq);
                        if (!math.isfinite(cosUv) || cosUv < minUvContinuationDot)
                        {
                            GroupStayOnly.ElementAt(g) = 1;
                        }
                    }
                }
            }

            // Clear the hard-lock seam bit (bit 0) ONLY on vertices belonging to valid, unlocked welded seam groups.
            // Any touching disconnected sheets, partial clusters, sharp creases, submesh borders, or thin-shell
            // seam vertices keep bit 0 set and remain hard-locked.
            for (var v = 0; v < vertexCount; v++)
            {
                var g = GroupId[v];
                if (g < 0) continue;
                if (GroupLocked[g] == 0)
                {
                    seamFlags.ElementAt(v) &= unchecked((byte)~1);
                    HasGroups = true;
                }
                else
                {
                    seamFlags.ElementAt(v) |= 1;
                }
            }
        }

        public void Dispose()
        {
            if (GroupId.IsCreated) GroupId.Dispose();
            if (GroupLocked.IsCreated) GroupLocked.Dispose();
            if (GroupStayOnly.IsCreated) GroupStayOnly.Dispose();
            if (IsDoubleSidedInterior.IsCreated) IsDoubleSidedInterior.Dispose();
            if (GroupMembers.IsCreated) GroupMembers.Dispose();
            if (TriangleSubMesh.IsCreated) TriangleSubMesh.Dispose();
            if (VertexSubMesh.IsCreated) VertexSubMesh.Dispose();
        }

        public readonly bool HasSubMeshMismatch(
            int a,
            int b,
            NativeBitArray discardedTriangle,
            NativeParallelMultiHashMap<int, int> vertexContainingTriangles)
        {
            if (!VertexSubMesh.IsCreated || (uint)a >= (uint)VertexSubMesh.Length || (uint)b >= (uint)VertexSubMesh.Length)
                return false;
            var sa = VertexSubMesh[a];
            var sb = VertexSubMesh[b];
            if (sa >= 0 && sb >= 0) return sa != sb;
            if (sa >= 0 || sb >= 0) return true;
            // Both vertices touch multiple submeshes (-2): verify exact active submesh set equality.
            foreach (var ti in vertexContainingTriangles.GetValuesForKey(a))
            {
                if (discardedTriangle.IsSet(ti)) continue;
                var sm = TriangleSubMesh[ti];
                if (!VertexHasActiveSubMesh(b, sm, discardedTriangle, vertexContainingTriangles))
                    return true;
            }
            foreach (var ti in vertexContainingTriangles.GetValuesForKey(b))
            {
                if (discardedTriangle.IsSet(ti)) continue;
                var sm = TriangleSubMesh[ti];
                if (!VertexHasActiveSubMesh(a, sm, discardedTriangle, vertexContainingTriangles))
                    return true;
            }
            return false;
        }

        private readonly bool VertexHasActiveSubMesh(
            int vertex,
            int subMesh,
            NativeBitArray discardedTriangle,
            NativeParallelMultiHashMap<int, int> vertexContainingTriangles)
        {
            foreach (var ti in vertexContainingTriangles.GetValuesForKey(vertex))
            {
                if (!discardedTriangle.IsSet(ti) && TriangleSubMesh[ti] == subMesh)
                    return true;
            }
            return false;
        }

        public readonly bool IsWeldedSeamVertex(int vertex)
        {
            if (!HasGroups || (uint)vertex >= (uint)GroupId.Length) return false;
            var g = GroupId[vertex];
            return g >= 0 && GroupLocked[g] == 0;
        }

        public readonly bool IsStayOnlyGroup(int vertex)
        {
            if (!HasGroups || (uint)vertex >= (uint)GroupId.Length) return false;
            var g = GroupId[vertex];
            return g >= 0 && GroupStayOnly[g] != 0;
        }

        public readonly bool IsSeamEdge(
            int a,
            int b,
            NativeArray<float3> positions,
            NativeArray<int3> triangles,
            NativeBitArray discardedTriangle,
            NativeParallelMultiHashMap<int, int> vertexContainingTriangles)
            => IsSeamEdgeInternal(a, b, positions, triangles, discardedTriangle, vertexContainingTriangles, excludeAntiparallelFolds: false);

        /// <summary>
        /// True when (a, b) is a welded interior seam edge rather than a true outer silhouette border.
        /// Unlike <see cref="IsSeamEdge"/>, antiparallel back-to-back perimeter edges on zero-thickness
        /// double-sided cards return false so they retain open-border quadrics, border locks, and strand guards.
        /// </summary>
        public readonly bool IsInteriorSeamEdge(
            int a,
            int b,
            NativeArray<float3> positions,
            NativeArray<int3> triangles,
            NativeBitArray discardedTriangle,
            NativeParallelMultiHashMap<int, int> vertexContainingTriangles)
            => IsSeamEdgeInternal(a, b, positions, triangles, discardedTriangle, vertexContainingTriangles, excludeAntiparallelFolds: true);

        private readonly bool IsSeamEdgeInternal(
            int a,
            int b,
            NativeArray<float3> positions,
            NativeArray<int3> triangles,
            NativeBitArray discardedTriangle,
            NativeParallelMultiHashMap<int, int> vertexContainingTriangles,
            bool excludeAntiparallelFolds)
        {
            if (!HasGroups) return false;
            var ga = GroupId[a];
            var gb = GroupId[b];
            if (ga < 0 || gb < 0 || ga == gb || GroupLocked[ga] != 0 || GroupLocked[gb] != 0)
                return false;

            if (TryGetUniqueBoundaryHalfEdge(a, b, positions, triangles, discardedTriangle, vertexContainingTriangles, out var tri1, out var dir1, out var normal1))
            {
                var subMesh1 = TriangleSubMesh[tri1];

                foreach (var a2 in GroupMembers.GetValuesForKey(ga))
                {
                    if (a2 == a) continue;
                    foreach (var b2 in GroupMembers.GetValuesForKey(gb))
                    {
                        if (b2 == b) continue;
                        if (!TryGetUniqueBoundaryHalfEdge(a2, b2, positions, triangles, discardedTriangle, vertexContainingTriangles, out var tri2, out var dir2, out var normal2))
                            continue;
                        if (TriangleSubMesh[tri2] != subMesh1) continue;
                        // True welded seam counterparts must be single-face boundary half-edges on the same submesh
                        // with opposing winding direction (dir1 == -dir2) and smooth face normals (unless crease/fold mode).
                        var normalCompatible = AllowCreaseAndFoldSeams
                            ? (!excludeAntiparallelFolds || math.dot(normal1, normal2) > MinInteriorFoldNormalDot)
                            : math.dot(normal1, normal2) > MinSeamNormalDot;
                        if (dir1 == -dir2 && normalCompatible)
                        {
                            return true;
                        }
                    }
                }
                return false;
            }

            if (AllowCreaseAndFoldSeams && IsDoubleSidedInterior.Length > 0 &&
                (IsDoubleSidedInterior[a] != 0 || IsDoubleSidedInterior[b] != 0))
            {
                if (FaQemTopology.CountIncidentFacesLocal(FaQemTopology.CanonicalEdge(a, b), triangles, discardedTriangle, vertexContainingTriangles) == 2)
                {
                    foreach (var a2 in GroupMembers.GetValuesForKey(ga))
                    {
                        if (a2 == a) continue;
                        foreach (var b2 in GroupMembers.GetValuesForKey(gb))
                        {
                            if (b2 == b) continue;
                            if (FaQemTopology.CountIncidentFacesLocal(FaQemTopology.CanonicalEdge(a2, b2), triangles, discardedTriangle, vertexContainingTriangles) == 2)
                                return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool TryGetUniqueBoundaryHalfEdge(
            int a,
            int b,
            NativeArray<float3> positions,
            NativeArray<int3> triangles,
            NativeBitArray discardedTriangle,
            NativeParallelMultiHashMap<int, int> vertexContainingTriangles,
            out int foundTriangle,
            out int direction,
            out float3 normal)
        {
            foundTriangle = -1;
            direction = 0;
            normal = default;
            foreach (var ti in vertexContainingTriangles.GetValuesForKey(a))
            {
                if (discardedTriangle.IsSet(ti)) continue;
                var t = triangles[ti];
                if (!math.any(t == b)) continue;
                if (foundTriangle >= 0) return false; // Interior edge (2+ incident faces)
                foundTriangle = ti;
                if ((t.x == a && t.y == b) || (t.y == a && t.z == b) || (t.z == a && t.x == b))
                    direction = 1;
                else
                    direction = -1;
            }
            if (foundTriangle < 0) return false;
            var ft = triangles[foundTriangle];
            var cross = math.cross(positions[ft.y] - positions[ft.x], positions[ft.z] - positions[ft.x]);
            var lenSq = math.lengthsq(cross);
            if (!math.isfinite(lenSq) || lenSq <= 1e-24f) return false;
            normal = cross * math.rsqrt(lenSq);
            return true;
        }

        /// <summary>
        /// Resolves synchronized collapse pairs (stay, move) for collapsing moveRep's group onto stayRep's group.
        /// Supports both seam-to-seam collapses (k move partners -> unique stay partners) and
        /// interior-to-seam collapses (1 interior vertex -> its connected seam vertex, keeping the seam fixed).
        /// </summary>
        public readonly bool TryResolveCollapsePairs(
            int stayRep,
            int moveRep,
            NativeArray<float3> positions,
            NativeBitArray discardedVertex,
            NativeArray<int3> triangles,
            NativeBitArray discardedTriangle,
            NativeParallelMultiHashMap<int, int> vertexContainingTriangles,
            out FixedList128Bytes<int2> pairs,
            bool ignoreStayOnly = false)
        {
            pairs = default;
            if (!HasGroups) return false;
            if (discardedVertex.IsSet(stayRep) || discardedVertex.IsSet(moveRep)) return false;

            var gStay = GroupId[stayRep];
            var gMove = GroupId[moveRep];

            // Case 1: Interior vertex collapsing into a welded seam vertex (seam vertex stays fixed).
            if (gMove < 0 && gStay >= 0)
            {
                if (GroupLocked[gStay] != 0) return false;
                if (FaQemTopology.CountIncidentFacesLocal(
                        FaQemTopology.CanonicalEdge(stayRep, moveRep),
                        triangles,
                        discardedTriangle,
                        vertexContainingTriangles) <= 0)
                    return false;
                pairs.Add(new int2(stayRep, moveRep));
                return true;
            }

            // Seam group cannot collapse onto a non-seam interior vertex without tearing UV islands apart.
            if (gMove < 0 || gStay < 0 || gMove == gStay) return false;
            if (GroupLocked[gMove] != 0 || GroupLocked[gStay] != 0) return false;
            // Never discard a UV/3D seam corner or endpoint unless explicitly permitted in relaxed fallback.
            if (!ignoreStayOnly && GroupStayOnly[gMove] != 0) return false;

            var moveMembers = new FixedList128Bytes<int>();
            var stayMembers = new FixedList128Bytes<int>();
            foreach (var v in GroupMembers.GetValuesForKey(gMove))
            {
                if (!discardedVertex.IsSet(v)) moveMembers.Add(v);
            }

            foreach (var v in GroupMembers.GetValuesForKey(gStay))
            {
                if (!discardedVertex.IsSet(v)) stayMembers.Add(v);
            }

            if (moveMembers.Length < 2 || moveMembers.Length > stayMembers.Length || moveMembers.Length > MaxAllowedGroupSize)
                return false;

            SortFixedList(ref moveMembers);
            SortFixedList(ref stayMembers);

            // Find an injective seam-edge bijection: every move member must connect to exactly one unique
            // stay member along an actual welded seam edge (preventing sideways bridging across narrow strips).
            var usedStayMask = 0u;
            for (var i = 0; i < moveMembers.Length; i++)
            {
                var p = moveMembers[i];
                var matchedStay = -1;
                var matchedStaySlot = -1;
                for (var j = 0; j < stayMembers.Length; j++)
                {
                    var q = stayMembers[j];
                    if (FaQemTopology.CountIncidentFacesLocal(
                            FaQemTopology.CanonicalEdge(p, q),
                            triangles,
                            discardedTriangle,
                            vertexContainingTriangles) > 0)
                    {
                        if (matchedStay >= 0) return false; // Ambiguous multiple edges to stay group
                        matchedStay = q;
                        matchedStaySlot = j;
                    }
                }

                if (matchedStay < 0 || (usedStayMask & (1u << matchedStaySlot)) != 0)
                    return false;
                if (!IsSeamEdge(matchedStay, p, positions, triangles, discardedTriangle, vertexContainingTriangles))
                    return false;
                usedStayMask |= 1u << matchedStaySlot;
                pairs.Add(new int2(matchedStay, p));
            }

            // Guarantee disjoint collapse stars across pairs so sequential ApplyMerge is order-independent.
            for (var i = 0; i < pairs.Length; i++)
            {
                var p = pairs[i].y;
                foreach (var ti in vertexContainingTriangles.GetValuesForKey(p))
                {
                    if (discardedTriangle.IsSet(ti)) continue;
                    var t = triangles[ti];
                    for (var j = 0; j < pairs.Length; j++)
                    {
                        if (j == i) continue;
                        if (math.any(t == pairs[j].x) || math.any(t == pairs[j].y))
                            return false;
                    }
                }
            }

            return pairs.Length >= 2;
        }

        /// <summary>
        /// Resolves a strict 1-to-1 bijection between two non-stay-only welded seam groups whose
        /// members may move together to an optimal combined position along the seam curve.
        /// </summary>
        public readonly bool TryResolveBijectiveSeamPairs(
            int aRep,
            int bRep,
            NativeArray<float3> positions,
            NativeBitArray discardedVertex,
            NativeArray<int3> triangles,
            NativeBitArray discardedTriangle,
            NativeParallelMultiHashMap<int, int> vertexContainingTriangles,
            out FixedList128Bytes<int2> pairs,
            bool ignoreStayOnly = false)
        {
            pairs = default;
            if (!HasGroups) return false;
            if (discardedVertex.IsSet(aRep) || discardedVertex.IsSet(bRep)) return false;

            var gA = GroupId[aRep];
            var gB = GroupId[bRep];
            if (gA < 0 || gB < 0 || gA == gB) return false;
            if (GroupLocked[gA] != 0 || GroupLocked[gB] != 0) return false;
            if (!ignoreStayOnly && (GroupStayOnly[gA] != 0 || GroupStayOnly[gB] != 0)) return false;

            var aMembers = new FixedList128Bytes<int>();
            var bMembers = new FixedList128Bytes<int>();
            foreach (var v in GroupMembers.GetValuesForKey(gA))
                if (!discardedVertex.IsSet(v)) aMembers.Add(v);
            foreach (var v in GroupMembers.GetValuesForKey(gB))
                if (!discardedVertex.IsSet(v)) bMembers.Add(v);

            if (aMembers.Length < 2 || aMembers.Length != bMembers.Length || aMembers.Length > MaxAllowedGroupSize)
                return false;

            SortFixedList(ref aMembers);
            SortFixedList(ref bMembers);

            var usedBMask = 0u;
            for (var i = 0; i < aMembers.Length; i++)
            {
                var a = aMembers[i];
                var matchedB = -1;
                var matchedBSlot = -1;
                for (var j = 0; j < bMembers.Length; j++)
                {
                    var b = bMembers[j];
                    if (FaQemTopology.CountIncidentFacesLocal(
                            FaQemTopology.CanonicalEdge(a, b),
                            triangles,
                            discardedTriangle,
                            vertexContainingTriangles) > 0)
                    {
                        if (matchedB >= 0) return false;
                        matchedB = b;
                        matchedBSlot = j;
                    }
                }
                if (matchedB < 0 || (usedBMask & (1u << matchedBSlot)) != 0) return false;
                if (!IsSeamEdge(a, matchedB, positions, triangles, discardedTriangle, vertexContainingTriangles))
                    return false;
                usedBMask |= 1u << matchedBSlot;
                pairs.Add(new int2(a, matchedB));
            }

            // Both endpoints move, so guarantee disjoint stars for both a_i and b_i across pairs.
            for (var i = 0; i < pairs.Length; i++)
            {
                for (var side = 0; side < 2; side++)
                {
                    var v = side == 0 ? pairs[i].x : pairs[i].y;
                    foreach (var ti in vertexContainingTriangles.GetValuesForKey(v))
                    {
                        if (discardedTriangle.IsSet(ti)) continue;
                        var t = triangles[ti];
                        for (var j = 0; j < pairs.Length; j++)
                        {
                            if (j == i) continue;
                            if (math.any(t == pairs[j].x) || math.any(t == pairs[j].y))
                                return false;
                        }
                    }
                }
            }

            return pairs.Length >= 2;
        }

        public void RemoveVertex(int vertex)
        {
            if (!HasGroups || (uint)vertex >= (uint)GroupId.Length) return;
            var g = GroupId[vertex];
            if (g < 0) return;
            GroupMembers.Remove(g, vertex);
            GroupId[vertex] = -1;
        }

        private static NativeArray<int> BuildTriangleSubMeshMap(Mesh.MeshData mesh, int triangleCount)
        {
            var map = new NativeArray<int>(triangleCount, Allocator.Temp);
            for (var i = 0; i < triangleCount; i++) map[i] = 0;
            var cursor = 0;
            var subMeshCount = mesh.subMeshCount;
            for (var s = 0; s < subMeshCount; s++)
            {
                var subMesh = mesh.GetSubMesh(s);
                if (subMesh.topology != MeshTopology.Triangles) continue;
                var count = subMesh.indexCount / 3;
                var end = math.min(triangleCount, cursor + count);
                for (; cursor < end; cursor++)
                {
                    map[cursor] = s;
                }
            }
            return map;
        }

        private static NativeArray<int> BuildVertexSubMeshMap(
            int vertexCount,
            NativeArray<int3> triangles,
            NativeBitArray discardedTriangle,
            NativeArray<int> triangleSubMesh)
        {
            var map = new NativeArray<int>(vertexCount, Allocator.Temp);
            for (var v = 0; v < vertexCount; v++) map[v] = -1;
            for (var ti = 0; ti < triangles.Length; ti++)
            {
                if (discardedTriangle.IsSet(ti)) continue;
                var s = triangleSubMesh[ti];
                var t = triangles[ti];
                RecordVertexSubMesh(ref map, t.x, s);
                RecordVertexSubMesh(ref map, t.y, s);
                RecordVertexSubMesh(ref map, t.z, s);
            }
            return map;
        }

        private static void RecordVertexSubMesh(ref NativeArray<int> map, int vertex, int subMesh)
        {
            var current = map[vertex];
            if (current == -1) map[vertex] = subMesh;
            else if (current != subMesh) map[vertex] = -2;
        }

        private static int Find(NativeArray<int> parent, int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }

            return x;
        }

        private static void Union(NativeArray<int> parent, int a, int b)
        {
            var ra = Find(parent, a);
            var rb = Find(parent, b);
            if (ra == rb) return;
            if (ra < rb) parent[rb] = ra;
            else parent[ra] = rb;
        }

        private static void SortFixedList(ref FixedList128Bytes<int> list)
        {
            for (var i = 1; i < list.Length; i++)
            {
                var v = list[i];
                var j = i - 1;
                while (j >= 0 && list[j] > v)
                {
                    list[j + 1] = list[j];
                    j--;
                }

                list[j + 1] = v;
            }
        }

        private static int3 SortTriple(int a, int b, int c)
        {
            if (a > b) { var t = a; a = b; b = t; }
            if (b > c) { var t = b; b = c; c = t; }
            if (a > b) { var t = a; a = b; b = t; }
            return new int3(a, b, c);
        }

        private static void PairMatchingClusterCorners(
            int3 t1,
            int3 t2,
            NativeArray<int> clusterParent,
            NativeArray<int> seamParent,
            NativeArray<byte> doubleSidedInterior)
        {
            for (var i = 0; i < 3; i++)
            {
                var v1 = t1[i];
                var c1 = Find(clusterParent, v1);
                for (var j = 0; j < 3; j++)
                {
                    var v2 = t2[j];
                    if (v1 != v2 && Find(clusterParent, v2) == c1)
                    {
                        Union(seamParent, v1, v2);
                        doubleSidedInterior.ElementAt(v1) = 1;
                        doubleSidedInterior.ElementAt(v2) = 1;
                        break;
                    }
                }
            }
        }

        private static bool AreVertexNormalsCompatible(float3 a, float3 b)
        {
            var lenSqA = math.lengthsq(a);
            var lenSqB = math.lengthsq(b);
            if (!math.isfinite(lenSqA) || !math.isfinite(lenSqB) || lenSqA <= 1e-12f || lenSqB <= 1e-12f)
                return true;
            var na = a * math.rsqrt(lenSqA);
            var nb = b * math.rsqrt(lenSqB);
            return math.dot(na, nb) > MinSeamNormalDot;
        }

        private static bool AreSkinningAndBlendShapesCompatible(
            int a,
            int b,
            int boneDim,
            NativeArray<uint> blendIndices,
            NativeArray<float> blendWeights,
            NativeList<BlendShapeData> blendShapes,
            float blendShapeTolSq)
        {
            if (boneDim > 0)
            {
                var tv = SkinningCollapseMetrics.TotalVariation(
                    blendIndices.AsSpan().Slice(a * boneDim, boneDim),
                    blendWeights.AsSpan().Slice(a * boneDim, boneDim),
                    blendIndices.AsSpan().Slice(b * boneDim, boneDim),
                    blendWeights.AsSpan().Slice(b * boneDim, boneDim));
                if (tv > 0.05f || float.IsNaN(tv)) return false;
            }

            for (var s = 0; s < blendShapes.Length; s++)
            {
                var frames = blendShapes[s].Frames;
                for (var f = 0; f < frames.Length; f++)
                {
                    var deltas = frames[f].DeltaVertices;
                    if (a < deltas.Length && b < deltas.Length)
                    {
                        var diff = deltas[a] - deltas[b];
                        if (math.lengthsq(diff) > blendShapeTolSq) return false;
                    }
                }
            }

            return true;
        }
    }
}
