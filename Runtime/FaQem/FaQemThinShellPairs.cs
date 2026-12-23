using System;
using Unity.Collections;
using Unity.Mathematics;

namespace MeshiaKai.MeshSimplification
{
    // Detects paired double-walled thin shells (such as solidified skirts, ruffles,
    // and duplicated cloth linings) so FA-QEM can collapse both walls synchronously
    // and preserve their thickness separation without front/back poke-through.
    internal struct FaQemThinShellPairs : IDisposable
    {
        internal const sbyte SideUnpaired = -1;
        internal const sbyte SideMaster = 0;
        internal const sbyte SideFollower = 1;

        internal NativeArray<int> Twin;
        internal NativeArray<sbyte> Side;
        internal NativeArray<float3> Offset;
        internal NativeArray<float> UnpairedThickness;
        internal bool HasPairs;

        internal FaQemThinShellPairs(
            NativeArray<float3> positions,
            NativeArray<float4> vertexNormals,
            NativeArray<int3> triangles,
            NativeBitArray discardedVertices,
            NativeBitArray discardedTriangles,
            NativeParallelMultiHashMap<int, int> containingTriangles,
            double3 center,
            double scale,
            bool enabled,
            NativeArray<uint> blendIndices = default,
            NativeArray<float> blendWeights = default)
        {
            this = default;
            var vCount = positions.Length;
            if (!enabled || vCount < 16 || !math.isfinite(scale) || scale <= 1e-12d) return;

            const double maxSolidTubeCurvatureRatio = 0.75d;
            const double propagationThicknessGrowthFactor = 1.75d;
            const float maxSeedTwinBoneWeightDistance = 0.35f;
            const float maxPropagatedTwinBoneWeightDistance = 0.85f;

            var maxThick = scale * 0.0055d;
            var minThick = math.max(1e-12d, scale * 1e-4d);
            if (maxThick <= minThick) return;
            var maxThickSq = maxThick * maxThick;
            var minThickSq = minThick * minThick;
            var blendDimension = blendIndices.IsCreated && blendWeights.IsCreated &&
                blendIndices.Length > 0 && blendIndices.Length == blendWeights.Length &&
                blendIndices.Length % vCount == 0
                ? blendIndices.Length / vCount
                : 0;

            // 1. Compute unit vertex normals (source normals with area-weighted face fallback).
            using var normals = new NativeArray<double3>(vCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (var ti = 0; ti < triangles.Length; ti++)
            {
                if (discardedTriangles.IsSet(ti)) continue;
                var t = triangles[ti];
                var a = (double3)positions[t.x];
                var b = (double3)positions[t.y];
                var c = (double3)positions[t.z];
                var cross = math.cross(b - a, c - a);
                if (!math.all(math.isfinite(cross))) continue;
                normals.ElementAt(t.x) += cross;
                normals.ElementAt(t.y) += cross;
                normals.ElementAt(t.z) += cross;
            }
            for (var v = 0; v < vCount; v++)
            {
                if (discardedVertices.IsSet(v)) { normals.ElementAt(v) = double3.zero; continue; }
                var n = normals[v];
                if (vertexNormals.Length == vCount)
                {
                    var sn = (double3)vertexNormals[v].xyz;
                    if (math.all(math.isfinite(sn)) && math.lengthsq(sn) > FaQemMath.AreaEpsilon)
                        n = sn;
                }
                normals.ElementAt(v) = math.normalizesafe(n);
            }

            // 1b. Compute per-vertex maximum inward normal curvature to distinguish solid tubes
            // (toes/fingers, where both opposite walls are convex with kappa * d ~ 2.0) from
            // curved thin cloth shells (where the inner wall is concave, min(k_u, k_v) * d <= 0).
            using var maxInwardCurvature = new NativeArray<double>(vCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (var ti = 0; ti < triangles.Length; ti++)
            {
                if (discardedTriangles.IsSet(ti)) continue;
                var t = triangles[ti];
                UpdateInwardCurvature(t.x, t.y, positions, normals, maxInwardCurvature);
                UpdateInwardCurvature(t.y, t.z, positions, normals, maxInwardCurvature);
                UpdateInwardCurvature(t.z, t.x, positions, normals, maxInwardCurvature);
            }

            // 2. Spatial hash all active vertices by maxThick cells.
            using var buckets = new NativeParallelMultiHashMap<int3, int>(math.max(1, vCount), Allocator.Temp);
            for (var v = 0; v < vCount; v++)
            {
                if (discardedVertices.IsSet(v) || math.lengthsq(normals[v]) <= 0.25d) continue;
                var cell = (int3)math.floor(((double3)positions[v] - center) / maxThick);
                buckets.Add(cell, v);
            }

            // 3. Find closest opposite-normal twin strictly behind both normals (inside the shell).
            using var twin = new NativeArray<int>(vCount, Allocator.Temp);
            for (var v = 0; v < vCount; v++) twin.ElementAt(v) = -1;
            for (var v = 0; v < vCount; v++)
            {
                var nv = normals[v];
                if (discardedVertices.IsSet(v) || math.lengthsq(nv) <= 0.25d) continue;
                var pv = (double3)positions[v];
                var cell = (int3)math.floor((pv - center) / maxThick);
                var best = -1;
                var bestDistSq = maxThickSq;
                for (var dx = -1; dx <= 1; dx++)
                for (var dy = -1; dy <= 1; dy++)
                for (var dz = -1; dz <= 1; dz++)
                {
                    foreach (var other in buckets.GetValuesForKey(cell + new int3(dx, dy, dz)))
                    {
                        if (other == v) continue;
                        var diff = (double3)positions[other] - pv;
                        var distSq = math.lengthsq(diff);
                        if (distSq < minThickSq || distSq >= bestDistSq) continue;
                        var no = normals[other];
                        if (math.dot(nv, no) >= -0.5d) continue;
                        var dist = math.sqrt(distSq);
                        var dir = diff / dist;
                        // Require other to lie behind v (-nv) and v behind other (-no) so facing
                        // surfaces separated by an air gap never pair as a solid shell.
                        if (math.dot(dir, -nv) <= 0.5d || math.dot(-dir, -no) <= 0.5d) continue;
                        if (math.min(maxInwardCurvature[v], maxInwardCurvature[other]) * dist >= maxSolidTubeCurvatureRatio) continue;
                        if (!AreSkinWeightsCompatible(v, other, blendIndices, blendWeights, blendDimension, maxSeedTwinBoneWeightDistance)) continue;
                        bestDistSq = distSq;
                        best = other;
                    }
                }
                twin.ElementAt(v) = best;
            }

            // Enforce mutual nearest-neighbor symmetry and forbid direct-edge self-twins.
            for (var v = 0; v < vCount; v++)
            {
                var t = twin[v];
                if (t < 0) continue;
                if (twin[t] != v || FaQemTopology.CountIncidentFacesLocal(new int2(v, t), triangles, discardedTriangles, containingTriangles) > 0)
                {
                    twin.ElementAt(v) = -1;
                    if (t >= 0 && twin[t] == v) twin.ElementAt(t) = -1;
                }
            }

            // 3b. Propagate pairs topologically across exact reversed-winding twin triangles
            // with smooth thickness continuity so curved ruffle folds and tapered double-walled
            // skirts pair seamlessly without jumping across unrelated layers or thick solid bodies.
            var propMaxThick = scale * 0.0180d;
            using var propQueue = new NativeList<int>(vCount, Allocator.Temp);
            for (var v = 0; v < vCount; v++)
                if (twin[v] >= 0 && v < twin[v]) propQueue.Add(v);
            var propHead = 0;
            while (propHead < propQueue.Length)
            {
                var a = propQueue[propHead++];
                var ta = twin[a];
                if (ta < 0) continue;
                var distA = math.length((double3)positions[ta] - (double3)positions[a]);
                foreach (var ti in containingTriangles.GetValuesForKey(a))
                {
                    if (discardedTriangles.IsSet(ti)) continue;
                    var tri = triangles[ti];
                    int b, c;
                    if (tri.x == a) { b = tri.y; c = tri.z; }
                    else if (tri.y == a) { b = tri.z; c = tri.x; }
                    else if (tri.z == a) { b = tri.x; c = tri.y; }
                    else continue;

                    if (twin[c] >= 0 && twin[b] < 0 && !discardedVertices.IsSet(b))
                    {
                        var tc = twin[c];
                        var matchedTb = FindReversedTwinThirdVertex(ta, tc, triangles, discardedTriangles, containingTriangles);
                        var refDist = math.max(distA, math.length((double3)positions[tc] - (double3)positions[c]));
                        var localMaxThick = math.min(propMaxThick, math.max(maxThick, refDist * propagationThicknessGrowthFactor));
                        if (matchedTb >= 0 && twin[matchedTb] < 0 && !discardedVertices.IsSet(matchedTb) &&
                            IsValidPropagatedPair(b, matchedTb, positions, normals, maxInwardCurvature,
                                blendIndices, blendWeights, blendDimension, maxPropagatedTwinBoneWeightDistance,
                                triangles, discardedTriangles, containingTriangles,
                                minThickSq, localMaxThick * localMaxThick, maxSolidTubeCurvatureRatio))
                        {
                            twin.ElementAt(b) = matchedTb;
                            twin.ElementAt(matchedTb) = b;
                            propQueue.Add(b);
                        }
                    }
                    else if (twin[b] >= 0 && twin[c] < 0 && !discardedVertices.IsSet(c))
                    {
                        var tb = twin[b];
                        var matchedTc = FindReversedTwinThirdVertex(tb, ta, triangles, discardedTriangles, containingTriangles);
                        var refDist = math.max(distA, math.length((double3)positions[tb] - (double3)positions[b]));
                        var localMaxThick = math.min(propMaxThick, math.max(maxThick, refDist * propagationThicknessGrowthFactor));
                        if (matchedTc >= 0 && twin[matchedTc] < 0 && !discardedVertices.IsSet(matchedTc) &&
                            IsValidPropagatedPair(c, matchedTc, positions, normals, maxInwardCurvature,
                                blendIndices, blendWeights, blendDimension, maxPropagatedTwinBoneWeightDistance,
                                triangles, discardedTriangles, containingTriangles,
                                minThickSq, localMaxThick * localMaxThick, maxSolidTubeCurvatureRatio))
                        {
                            twin.ElementAt(c) = matchedTc;
                            twin.ElementAt(matchedTc) = c;
                            propQueue.Add(c);
                        }
                    }
                }
            }

            // 4. Require local paired-edge support (at least 2 paired incident edges) to reject
            // accidental geometric coincidences on non-shell meshes.
            using var neighbors = new NativeHashSet<int>(16, Allocator.Temp);
            using var validFlag = new NativeArray<byte>(vCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            for (var pass = 0; pass < 2; pass++)
            {
                var anyPruned = false;
                for (var v = 0; v < vCount; v++)
                {
                    var t = twin[v];
                    if (t < 0) { validFlag.ElementAt(v) = 0; continue; }
                    neighbors.Clear();
                    var pairedEdges = 0;
                    foreach (var ti in containingTriangles.GetValuesForKey(v))
                    {
                        if (discardedTriangles.IsSet(ti)) continue;
                        var tri = triangles[ti];
                        for (var k = 0; k < 3; k++)
                        {
                            var nb = tri[k];
                            if (nb == v || nb == t || !neighbors.Add(nb)) continue;
                            var tnb = twin[nb];
                            if (tnb < 0 || tnb == t) continue;
                            if (FaQemTopology.CountIncidentFacesLocal(new int2(t, tnb), triangles, discardedTriangles, containingTriangles) > 0)
                                pairedEdges++;
                        }
                    }
                    validFlag.ElementAt(v) = (byte)(pairedEdges >= 2 ? 1 : 0);
                }
                for (var v = 0; v < vCount; v++)
                {
                    var t = twin[v];
                    if (t >= 0 && (validFlag[v] == 0 || validFlag[t] == 0))
                    {
                        twin.ElementAt(v) = -1;
                        twin.ElementAt(t) = -1;
                        anyPruned = true;
                    }
                }
                if (!anyPruned) break;
            }

            // 5. Bipartite BFS coloring into Master (0) and Follower (1) sheets.
            // Any component with a parity conflict (e.g., closed tube/Mobius loop) or
            // fewer than 4 pairs is discarded cleanly.
            using var side = new NativeArray<sbyte>(vCount, Allocator.Temp);
            for (var v = 0; v < vCount; v++) side.ElementAt(v) = SideUnpaired;
            using var bfsQueue = new NativeList<int>(128, Allocator.Temp);
            using var component = new NativeList<int>(128, Allocator.Temp);
            var validPairCount = 0;
            for (var seed = 0; seed < vCount; seed++)
            {
                if (twin[seed] < 0 || side[seed] != SideUnpaired) continue;
                bfsQueue.Clear();
                component.Clear();
                var conflict = false;
                side.ElementAt(seed) = SideMaster;
                bfsQueue.Add(seed);
                component.Add(seed);
                var head = 0;
                while (head < bfsQueue.Length)
                {
                    var cur = bfsQueue[head++];
                    var s = side[cur];
                    var tw = twin[cur];
                    if (tw >= 0)
                    {
                        var expectedTwinSide = (sbyte)(1 - s);
                        if (side[tw] == SideUnpaired)
                        {
                            side.ElementAt(tw) = expectedTwinSide;
                            bfsQueue.Add(tw);
                            component.Add(tw);
                        }
                        else if (side[tw] != expectedTwinSide)
                        {
                            conflict = true;
                        }
                    }
                    neighbors.Clear();
                    foreach (var ti in containingTriangles.GetValuesForKey(cur))
                    {
                        if (discardedTriangles.IsSet(ti)) continue;
                        var tri = triangles[ti];
                        for (var k = 0; k < 3; k++)
                        {
                            var nb = tri[k];
                            if (nb == cur || nb == tw || !neighbors.Add(nb)) continue;
                            var tnb = twin[nb];
                            if (tnb < 0 || tw < 0) continue;
                            if (FaQemTopology.CountIncidentFacesLocal(new int2(tw, tnb), triangles, discardedTriangles, containingTriangles) <= 0)
                                continue;
                            if (side[nb] == SideUnpaired)
                            {
                                side.ElementAt(nb) = s;
                                bfsQueue.Add(nb);
                                component.Add(nb);
                            }
                            else if (side[nb] != s)
                            {
                                conflict = true;
                            }
                        }
                    }
                }
                if (conflict || component.Length < 32)
                {
                    for (var k = 0; k < component.Length; k++)
                    {
                        var u = component[k];
                        twin.ElementAt(u) = -1;
                        side.ElementAt(u) = SideUnpaired;
                    }
                }
                else
                {
                    validPairCount += component.Length / 2;
                }
            }

            if (validPairCount == 0) return;

            Twin = new NativeArray<int>(vCount, Allocator.Temp);
            Side = new NativeArray<sbyte>(vCount, Allocator.Temp);
            Offset = new NativeArray<float3>(vCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            UnpairedThickness = new NativeArray<float>(vCount, Allocator.Temp);
            NativeArray<int>.Copy(twin, Twin);
            NativeArray<sbyte>.Copy(side, Side);
            for (var v = 0; v < vCount; v++)
            {
                if (Side[v] == SideMaster && Twin[v] >= 0)
                    Offset[v] = positions[Twin[v]] - positions[v];
                UnpairedThickness.ElementAt(v) = float.PositiveInfinity;
            }
            // Propagate local thin-shell wall thickness onto 1-ring unpaired boundary vertices
            // (such as solidified cloth rims and asymmetric UV-seam splits) directly incident to
            // paired walls — but only when the unpaired vertex actually faces or rims an opposite
            // wall (never locking single-sided cloth that merely attaches to a double-walled trim).
            using var adjSideMask = new NativeArray<byte>(vCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            using var candidateThick = new NativeArray<float>(vCount, Allocator.Temp);
            for (var v = 0; v < vCount; v++) candidateThick.ElementAt(v) = float.PositiveInfinity;
            for (var ti = 0; ti < triangles.Length; ti++)
            {
                if (discardedTriangles.IsSet(ti)) continue;
                var t = triangles[ti];
                var s0 = Side[t.x];
                var s1 = Side[t.y];
                var s2 = Side[t.z];
                if ((s0 >= 0 && s1 >= 0 && s2 >= 0) || (s0 < 0 && s1 < 0 && s2 < 0)) continue;
                var minTriThick = float.PositiveInfinity;
                byte mask = 0;
                if (s0 >= 0)
                {
                    mask |= (byte)(1 << s0);
                    var m0 = s0 == SideMaster ? t.x : Twin[t.x];
                    if (m0 >= 0) minTriThick = math.min(minTriThick, math.length(Offset[m0]));
                }
                if (s1 >= 0)
                {
                    mask |= (byte)(1 << s1);
                    var m1 = s1 == SideMaster ? t.y : Twin[t.y];
                    if (m1 >= 0) minTriThick = math.min(minTriThick, math.length(Offset[m1]));
                }
                if (s2 >= 0)
                {
                    mask |= (byte)(1 << s2);
                    var m2 = s2 == SideMaster ? t.z : Twin[t.z];
                    if (m2 >= 0) minTriThick = math.min(minTriThick, math.length(Offset[m2]));
                }
                if (!math.isfinite(minTriThick) || minTriThick <= 0f) continue;
                if (s0 == SideUnpaired) { adjSideMask.ElementAt(t.x) |= mask; if (minTriThick < candidateThick[t.x]) candidateThick.ElementAt(t.x) = minTriThick; }
                if (s1 == SideUnpaired) { adjSideMask.ElementAt(t.y) |= mask; if (minTriThick < candidateThick[t.y]) candidateThick.ElementAt(t.y) = minTriThick; }
                if (s2 == SideUnpaired) { adjSideMask.ElementAt(t.z) |= mask; if (minTriThick < candidateThick[t.z]) candidateThick.ElementAt(t.z) = minTriThick; }
            }
            for (var v = 0; v < vCount; v++)
            {
                if (Side[v] != SideUnpaired || !math.isfinite(candidateThick[v])) continue;
                var h = candidateThick[v];
                var mask = adjSideMask[v];
                // Case A: Vertex already bridges both sides directly (rim vertex shared by both walls).
                var hasOppositeWall = mask == 3;
                // Case B: Solidified rim or asymmetric UV-seam vertex directly across from the
                // opposite wall (within 1.5x local wall thickness), including across UV-seam
                // splits where the rim cap vertex and front-wall vertex are coincident copies.
                var rimDistSq = (double)(1.5f * h) * (double)(1.5f * h);
                var pv = (double3)positions[v];
                var oppBit = (byte)(mask ^ 3);
                if (!hasOppositeWall)
                {
                    foreach (var ti in containingTriangles.GetValuesForKey(v))
                    {
                        if (discardedTriangles.IsSet(ti)) continue;
                        var tri = triangles[ti];
                        for (var k = 0; k < 3; k++)
                        {
                            var nb = tri[k];
                            if (nb == v) continue;
                            var nbOpp = Side[nb] >= 0 ? ((1 << Side[nb]) & oppBit) != 0 : (adjSideMask[nb] & oppBit) != 0;
                            if (nbOpp && math.lengthsq((double3)positions[nb] - pv) <= rimDistSq)
                            {
                                hasOppositeWall = true;
                                break;
                            }
                        }
                        if (hasOppositeWall) break;
                    }
                }
                if (!hasOppositeWall)
                {
                    var rimRadius = 1.5d * h;
                    var minCell = (int3)math.floor((pv - new double3(rimRadius) - center) / maxThick);
                    var maxCell = (int3)math.floor((pv + new double3(rimRadius) - center) / maxThick);
                    for (var cx = minCell.x; cx <= maxCell.x && !hasOppositeWall; cx++)
                    for (var cy = minCell.y; cy <= maxCell.y && !hasOppositeWall; cy++)
                    for (var cz = minCell.z; cz <= maxCell.z && !hasOppositeWall; cz++)
                    {
                        foreach (var other in buckets.GetValuesForKey(new int3(cx, cy, cz)))
                        {
                            if (other == v) continue;
                            var otherOpp = Side[other] >= 0 ? ((1 << Side[other]) & oppBit) != 0 : (adjSideMask[other] & oppBit) != 0;
                            if (!otherOpp) continue;
                            var distSq = math.lengthsq((double3)positions[other] - pv);
                            if (distSq <= rimDistSq)
                            {
                                hasOppositeWall = true;
                                break;
                            }
                        }
                    }
                }
                if (hasOppositeWall) UnpairedThickness.ElementAt(v) = h;
            }
            HasPairs = true;
        }

        static int FindReversedTwinThirdVertex(int first, int second, NativeArray<int3> triangles,
            NativeBitArray discardedTriangles, NativeParallelMultiHashMap<int, int> containingTriangles)
        {
            var found = -1;
            foreach (var ti in containingTriangles.GetValuesForKey(first))
            {
                if (discardedTriangles.IsSet(ti)) continue;
                var tri = triangles[ti];
                int third;
                if (tri.x == first && tri.y == second) third = tri.z;
                else if (tri.y == first && tri.z == second) third = tri.x;
                else if (tri.z == first && tri.x == second) third = tri.y;
                else continue;
                if (found >= 0 && found != third) return -1;
                found = third;
            }
            return found;
        }

        static void UpdateInwardCurvature(int u, int v, NativeArray<float3> positions,
            NativeArray<double3> normals, NativeArray<double> maxInwardCurvature)
        {
            var diff = (double3)positions[v] - (double3)positions[u];
            var lenSq = math.lengthsq(diff);
            if (!math.isfinite(lenSq) || lenSq <= 1e-18d) return;
            var dropU = math.dot(-diff, normals[u]);
            if (dropU > 0d)
            {
                var k = 2d * dropU / lenSq;
                if (k > maxInwardCurvature[u]) maxInwardCurvature.ElementAt(u) = k;
            }
            var dropV = math.dot(diff, normals[v]);
            if (dropV > 0d)
            {
                var k = 2d * dropV / lenSq;
                if (k > maxInwardCurvature[v]) maxInwardCurvature.ElementAt(v) = k;
            }
        }

        static bool AreSkinWeightsCompatible(int u, int v, NativeArray<uint> blendIndices, NativeArray<float> blendWeights, int dimension, float maxTwinBoneWeightDistance)
        {
            if (dimension <= 0) return true;
            var indices = blendIndices.AsSpan();
            var weights = blendWeights.AsSpan();
            var tv = SkinningCollapseMetrics.TotalVariation(
                indices.Slice(u * dimension, dimension), weights.Slice(u * dimension, dimension),
                indices.Slice(v * dimension, dimension), weights.Slice(v * dimension, dimension));
            return math.isfinite(tv) && tv <= maxTwinBoneWeightDistance;
        }

        static bool IsValidPropagatedPair(int u, int v, NativeArray<float3> positions, NativeArray<double3> normals,
            NativeArray<double> maxInwardCurvature,
            NativeArray<uint> blendIndices, NativeArray<float> blendWeights, int blendDimension, float maxBoneWeightDistance,
            NativeArray<int3> triangles, NativeBitArray discardedTriangles, NativeParallelMultiHashMap<int, int> containingTriangles,
            double minThickSq, double maxThickSq, double maxSolidTubeCurvatureRatio)
        {
            if (u == v) return false;
            var diff = (double3)positions[v] - (double3)positions[u];
            var distSq = math.lengthsq(diff);
            if (distSq < minThickSq || distSq > maxThickSq) return false;
            var dist = math.sqrt(distSq);
            var nu = normals[u];
            var nv = normals[v];
            if (math.lengthsq(nu) > 0.25d && math.lengthsq(nv) > 0.25d)
            {
                if (math.dot(nu, nv) >= -0.1d) return false;
                var dir = diff / dist;
                if (math.dot(dir, -nu) <= 0.1d || math.dot(-dir, -nv) <= 0.1d) return false;
            }
            if (math.min(maxInwardCurvature[u], maxInwardCurvature[v]) * dist >= maxSolidTubeCurvatureRatio) return false;
            if (!AreSkinWeightsCompatible(u, v, blendIndices, blendWeights, blendDimension, maxBoneWeightDistance)) return false;
            return FaQemTopology.CountIncidentFacesLocal(new int2(u, v), triangles, discardedTriangles, containingTriangles) == 0;
        }

        public void Dispose()
        {
            if (Twin.IsCreated) Twin.Dispose();
            if (Side.IsCreated) Side.Dispose();
            if (Offset.IsCreated) Offset.Dispose();
            if (UnpairedThickness.IsCreated) UnpairedThickness.Dispose();
        }
    }
}
