using System;
using System.Runtime.CompilerServices;
using Unity.Burst.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;

namespace MeshiaKai.MeshSimplification
{
    // Immutable source surface in normalized coordinates. The balanced BVH
    // keeps optional envelope checks local even on large input meshes.
    internal struct FaQemSurfaceEnvelope : IDisposable
    {
        struct Node
        {
            internal double3 Min, Max;
            internal int Start, Count, Left, Right;
        }

        struct BuildTriangle
        {
            internal int3 Indices;
            internal double3 Centroid;
        }

        struct PackedTriangle
        {
            internal double3 A, B, C, AB, AC, Normal;
            internal double NormalLengthSq;
            internal double InvNormalLengthSq;
            internal double InvABLengthSq, InvBCLengthSq, InvCALengthSq;
        }

        NativeArray<PackedTriangle> packedTriangles;
        NativeList<Node> nodes;
        double toleranceSquared;
        const int SampleCacheCapacity = 16384;
        NativeHashMap<Sample, bool> samples;

        struct Sample : IEquatable<Sample>
        {
            internal double3 Point;
            internal double ToleranceSquared;
            public bool Equals(Sample other) => Point.Equals(other.Point) && ToleranceSquared.Equals(other.ToleranceSquared);
            public override int GetHashCode() => (int)math.hash(new double4(Point, ToleranceSquared));
        }

        internal FaQemSurfaceEnvelope(NativeArray<float3> sourcePositions, NativeArray<int3> sourceTriangles,
            NativeBitArray discarded, double3 center, double scale, double tolerance)
        {
            this = default;
            if (tolerance <= 0d) return;
            toleranceSquared = tolerance * tolerance;
            samples = new NativeHashMap<Sample, bool>(SampleCacheCapacity, Allocator.Temp);
            using var positions = new NativeArray<double3>(sourcePositions.Length, Allocator.Temp);
            for (var i = 0; i < positions.Length; i++) positions.ElementAt(i) = ((double3)sourcePositions[i] - center) / scale;
            using var buildTriangles = new NativeList<BuildTriangle>(sourceTriangles.Length, Allocator.Temp);
            for (var i = 0; i < sourceTriangles.Length; i++)
            {
                if (discarded.IsSet(i)) continue;
                var t = sourceTriangles[i];
                buildTriangles.Add(new BuildTriangle
                {
                    Indices = t,
                    Centroid = positions[t.x] + positions[t.y] + positions[t.z],
                });
            }
            nodes = new NativeList<Node>(math.max(1, buildTriangles.Length * 2), Allocator.Temp);
            if (buildTriangles.Length == 0) return;
            var buildArray = buildTriangles.AsArray();
            nodes.Add(new Node { Start = 0, Count = buildArray.Length });
            for (var index = 0; index < nodes.Length; index++)
            {
                var node = nodes[index];
                node.Min = new double3(double.PositiveInfinity);
                node.Max = new double3(double.NegativeInfinity);
                for (var i = node.Start; i < node.Start + node.Count; i++)
                {
                    var t = buildArray[i].Indices;
                    node.Min = math.min(node.Min, math.min(positions[t.x], math.min(positions[t.y], positions[t.z])));
                    node.Max = math.max(node.Max, math.max(positions[t.x], math.max(positions[t.y], positions[t.z])));
                }
                if (node.Count > 8)
                {
                    var size = node.Max - node.Min;
                    var axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
                    var half = node.Count / 2;
                    PartitionMedian(buildArray, node.Start, node.Start + node.Count - 1, node.Start + half, axis);
                    node.Left = nodes.Length;
                    node.Right = nodes.Length + 1;
                    nodes.Add(new Node { Start = node.Start, Count = half });
                    nodes.Add(new Node { Start = node.Start + half, Count = node.Count - half });
                    node.Count = 0;
                }
                nodes[index] = node;
            }
            packedTriangles = new NativeArray<PackedTriangle>(buildArray.Length, Allocator.Temp);
            for (var i = 0; i < buildArray.Length; i++)
            {
                var t = buildArray[i].Indices;
                var a = positions[t.x];
                var b = positions[t.y];
                var c = positions[t.z];
                var ab = b - a;
                var ac = c - a;
                var bc = c - b;
                var ca = a - c;
                var n = math.cross(ab, ac);
                var n2 = math.lengthsq(n);
                var ab2 = math.lengthsq(ab);
                var bc2 = math.lengthsq(bc);
                var ca2 = math.lengthsq(ca);
                packedTriangles[i] = new PackedTriangle
                {
                    A = a,
                    B = b,
                    C = c,
                    AB = ab,
                    AC = ac,
                    Normal = n,
                    NormalLengthSq = n2,
                    InvNormalLengthSq = n2 > 0d ? 1d / n2 : 0d,
                    InvABLengthSq = ab2 > 0d ? 1d / ab2 : 0d,
                    InvBCLengthSq = bc2 > 0d ? 1d / bc2 : 0d,
                    InvCALengthSq = ca2 > 0d ? 1d / ca2 : 0d,
                };
            }
        }

        static void PartitionMedian(NativeArray<BuildTriangle> items, int left, int right, int target, int axis)
        {
            while (left < right)
            {
                var mid = left + ((right - left) >> 1);
                if (CompareBuild(items[mid], items[left], axis) < 0) Swap(items, left, mid);
                if (CompareBuild(items[right], items[left], axis) < 0) Swap(items, left, right);
                if (CompareBuild(items[mid], items[right], axis) < 0) Swap(items, mid, right);
                var pivot = items[right];
                var store = left;
                for (var i = left; i < right; i++)
                {
                    if (CompareBuild(items[i], pivot, axis) < 0)
                    {
                        Swap(items, store, i);
                        store++;
                    }
                }
                Swap(items, store, right);
                if (store == target) return;
                if (store < target) left = store + 1;
                else right = store - 1;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int CompareBuild(in BuildTriangle a, in BuildTriangle b, int axis)
        {
            var ca = a.Centroid[axis];
            var cb = b.Centroid[axis];
            if (ca < cb) return -1;
            if (ca > cb) return 1;
            var order = a.Indices.x.CompareTo(b.Indices.x);
            if (order != 0) return order;
            order = a.Indices.y.CompareTo(b.Indices.y);
            return order != 0 ? order : a.Indices.z.CompareTo(b.Indices.z);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Swap(NativeArray<BuildTriangle> items, int a, int b)
        {
            var tmp = items[a];
            items[a] = items[b];
            items[b] = tmp;
        }

        // A borrowed view of the same immutable BVH; only the original owner
        // disposes its buffers. Local limits never weaken the configured limit.
        internal readonly FaQemSurfaceEnvelope WithTolerance(double tolerance)
        {
            var result = this;
            var clamped = math.max(0d, tolerance);
            result.toleranceSquared = math.min(toleranceSquared, clamped * clamped);
            return result;
        }

        internal readonly bool Contains(double3 point)
        {
            if (!nodes.IsCreated) return true;
            if (nodes.Length == 0 || !math.all(math.isfinite(point))) return false;
            if (double.IsPositiveInfinity(toleranceSquared)) return true;
            // The source surface is immutable. Shared edge midpoints and candidate
            // placements recur across local checks; cache exact queries, including
            // the tolerance so tighter cut guards never reuse a looser answer.
            var sample = new Sample { Point = point, ToleranceSquared = toleranceSquared };
            if (samples.TryGetValue(sample, out var cached)) return cached;
            var result = ContainsUncached(point);
            if (samples.Count >= SampleCacheCapacity) samples.Clear();
            samples.TryAdd(sample, result);
            return result;
        }

        // Same-hemisphere envelope query for face samples: prevents a front-facing
        // triangle on a thin double-walled shell from passing the surface limit by
        // snapping onto the opposite-facing back wall.
        internal readonly bool ContainsFacing(double3 point, double3 unitNormal)
        {
            if (!nodes.IsCreated) return true;
            if (nodes.Length == 0 || !math.all(math.isfinite(point))) return false;
            if (double.IsPositiveInfinity(toleranceSquared)) return true;
            if (!math.all(math.isfinite(unitNormal)) || math.lengthsq(unitNormal) <= 1e-24d)
                return Contains(point);
            return ContainsFacingUncached(point, unitNormal);
        }

        // One-sided inward depth check against the nearest same-hemisphere source triangle:
        // allows outward convexity (moving away from the opposite wall, still bounded by the
        // global envelope) while rejecting inward drift deeper than maxInwardDistance toward
        // the opposite wall of a thin double-walled shell.
        [SkipLocalsInit]
        internal readonly bool ContainsFacingInwardLimit(double3 point, double3 unitNormal, double maxInwardDistance)
        {
            if (!nodes.IsCreated) return true;
            if (nodes.Length == 0 || !math.all(math.isfinite(point))) return false;
            if (!math.all(math.isfinite(unitNormal)) || math.lengthsq(unitNormal) <= 1e-24d)
                return true;
            var bestDistSq = double.IsPositiveInfinity(toleranceSquared) ? double.PositiveInfinity : toleranceSquared;
            if (BoundsDistanceSquared(nodes[0], point) > bestDistSq) return false;

            var found = false;
            var bestDiff = double3.zero;
            var bestNormal = double3.zero;
            var bestInvNormalLenSq = 0d;

            Span<int> stack = stackalloc int[64];
            var stackCount = 0;
            stack[stackCount++] = 0;
            while (stackCount > 0)
            {
                var node = nodes[stack[--stackCount]];
                if (BoundsDistanceSquared(node, point) > bestDistSq) continue;
                if (node.Count == 0)
                {
                    var left = BoundsDistanceSquared(nodes[node.Left], point);
                    var right = BoundsDistanceSquared(nodes[node.Right], point);
                    if (left <= right)
                    {
                        if (right <= bestDistSq) stack[stackCount++] = node.Right;
                        if (left <= bestDistSq) stack[stackCount++] = node.Left;
                    }
                    else
                    {
                        if (left <= bestDistSq) stack[stackCount++] = node.Left;
                        if (right <= bestDistSq) stack[stackCount++] = node.Right;
                    }
                    continue;
                }
                var end = node.Start + node.Count;
                for (var i = node.Start; i < end; i++)
                {
                    var tri = packedTriangles[i];
                    if (tri.NormalLengthSq <= 0d || math.dot(tri.Normal, unitNormal) <= 0d) continue;
                    var diff = PointToPackedTriangleVector(point, tri);
                    var dSq = math.lengthsq(diff);
                    if (dSq < bestDistSq || (!found && dSq <= bestDistSq))
                    {
                        bestDistSq = dSq;
                        bestDiff = diff;
                        bestNormal = tri.Normal;
                        bestInvNormalLenSq = tri.InvNormalLengthSq;
                        found = true;
                    }
                }
            }
            if (!found) return false;
            var signedHeight = math.dot(bestDiff, bestNormal) * math.sqrt(bestInvNormalLenSq);
            return signedHeight >= -maxInwardDistance;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static double3 PointToPackedTriangleVector(double3 p, in PackedTriangle tri)
        {
            var ap = p - tri.A;
            if (tri.NormalLengthSq > 0d)
            {
                var v = math.dot(math.cross(ap, tri.AC), tri.Normal) * tri.InvNormalLengthSq;
                var w = math.dot(math.cross(tri.AB, ap), tri.Normal) * tri.InvNormalLengthSq;
                if (v >= 0d && w >= 0d && v + w <= 1d)
                    return (math.dot(ap, tri.Normal) * tri.InvNormalLengthSq) * tri.Normal;
            }
            var tAb = tri.InvABLengthSq > 0d ? math.saturate(math.dot(ap, tri.AB) * tri.InvABLengthSq) : 0d;
            var best = ap - tAb * tri.AB;
            var bestSq = math.lengthsq(best);

            var bp = p - tri.B;
            var bc = tri.C - tri.B;
            var tBc = tri.InvBCLengthSq > 0d ? math.saturate(math.dot(bp, bc) * tri.InvBCLengthSq) : 0d;
            var candBc = bp - tBc * bc;
            var candBcSq = math.lengthsq(candBc);
            if (candBcSq < bestSq) { best = candBc; bestSq = candBcSq; }

            var cp = p - tri.C;
            var ca = tri.A - tri.C;
            var tCa = tri.InvCALengthSq > 0d ? math.saturate(math.dot(cp, ca) * tri.InvCALengthSq) : 0d;
            var candCa = cp - tCa * ca;
            if (math.lengthsq(candCa) < bestSq) best = candCa;
            return best;
        }

        [SkipLocalsInit]
        readonly bool ContainsUncached(double3 point)
        {
            if (BoundsDistanceSquared(nodes[0], point) > toleranceSquared) return false;
            // Balanced median splits require at most 32 pending nodes for an
            // int-indexed mesh. No recursion or per-query allocation in Burst.
            Span<int> stack = stackalloc int[64];
            var stackCount = 0;
            stack[stackCount++] = 0;
            while (stackCount > 0)
            {
                var node = nodes[stack[--stackCount]];
                if (node.Count == 0)
                {
                    var left = BoundsDistanceSquared(nodes[node.Left], point);
                    var right = BoundsDistanceSquared(nodes[node.Right], point);
                    // Visit the nearer child first: Contains can stop at the first
                    // surface hit. Pruning still uses the exact original limit.
                    if (left <= right)
                    {
                        if (right <= toleranceSquared) stack[stackCount++] = node.Right;
                        if (left <= toleranceSquared) stack[stackCount++] = node.Left;
                    }
                    else
                    {
                        if (left <= toleranceSquared) stack[stackCount++] = node.Left;
                        if (right <= toleranceSquared) stack[stackCount++] = node.Right;
                    }
                    continue;
                }
                var end = node.Start + node.Count;
                for (var i = node.Start; i < end; i++)
                {
                    if (IsPointWithinPackedTriangle(point, packedTriangles[i], toleranceSquared)) return true;
                }
            }
            return false;
        }

        [SkipLocalsInit]
        readonly bool ContainsFacingUncached(double3 point, double3 unitNormal)
        {
            if (BoundsDistanceSquared(nodes[0], point) > toleranceSquared) return false;
            Span<int> stack = stackalloc int[64];
            var stackCount = 0;
            stack[stackCount++] = 0;
            while (stackCount > 0)
            {
                var node = nodes[stack[--stackCount]];
                if (node.Count == 0)
                {
                    var left = BoundsDistanceSquared(nodes[node.Left], point);
                    var right = BoundsDistanceSquared(nodes[node.Right], point);
                    if (left <= right)
                    {
                        if (right <= toleranceSquared) stack[stackCount++] = node.Right;
                        if (left <= toleranceSquared) stack[stackCount++] = node.Left;
                    }
                    else
                    {
                        if (left <= toleranceSquared) stack[stackCount++] = node.Left;
                        if (right <= toleranceSquared) stack[stackCount++] = node.Right;
                    }
                    continue;
                }
                var end = node.Start + node.Count;
                for (var i = node.Start; i < end; i++)
                {
                    var tri = packedTriangles[i];
                    if (tri.NormalLengthSq <= 0d || math.dot(tri.Normal, unitNormal) <= 0d) continue;
                    if (IsPointWithinPackedTriangle(point, tri, toleranceSquared)) return true;
                }
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static double BoundsDistanceSquared(in Node node, double3 point)
            => math.lengthsq(math.max(math.max(node.Min - point, point - node.Max), 0d));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool IsPointWithinPackedTriangle(double3 p, in PackedTriangle tri, double maxDistSq)
        {
            var ap = p - tri.A;
            if (tri.NormalLengthSq > 0d)
            {
                var height = math.dot(ap, tri.Normal);
                var planeDistSq = height * height * tri.InvNormalLengthSq;
                if (planeDistSq > maxDistSq) return false;
                var v = math.dot(math.cross(ap, tri.AC), tri.Normal) * tri.InvNormalLengthSq;
                var w = math.dot(math.cross(tri.AB, ap), tri.Normal) * tri.InvNormalLengthSq;
                if (v >= 0d && w >= 0d && v + w <= 1d) return true;
            }
            var tAb = tri.InvABLengthSq > 0d ? math.saturate(math.dot(ap, tri.AB) * tri.InvABLengthSq) : 0d;
            if (math.lengthsq(ap - tAb * tri.AB) <= maxDistSq) return true;
            var bp = p - tri.B;
            var bc = tri.C - tri.B;
            var tBc = tri.InvBCLengthSq > 0d ? math.saturate(math.dot(bp, bc) * tri.InvBCLengthSq) : 0d;
            if (math.lengthsq(bp - tBc * bc) <= maxDistSq) return true;
            var cp = p - tri.C;
            var ca = tri.A - tri.C;
            var tCa = tri.InvCALengthSq > 0d ? math.saturate(math.dot(cp, ca) * tri.InvCALengthSq) : 0d;
            return math.lengthsq(cp - tCa * ca) <= maxDistSq;
        }

        internal static double PointTriangleDistanceSquared(double3 p, double3 a, double3 b, double3 c)
        {
            var ab = b - a;
            var ac = c - a;
            var n = math.cross(ab, ac);
            var n2 = math.lengthsq(n);
            if (n2 > 0d)
            {
                // Barycentrics of the orthogonal projection onto the plane.
                var v = math.dot(math.cross(p - a, ac), n) / n2;
                var w = math.dot(math.cross(ab, p - a), n) / n2;
                if (v >= 0d && w >= 0d && v + w <= 1d)
                {
                    var height = math.dot(p - a, n);
                    return height * height / n2;
                }
            }
            return math.min(SegmentDistanceSquared(p, a, b), math.min(SegmentDistanceSquared(p, b, c), SegmentDistanceSquared(p, c, a)));
        }

        static double SegmentDistanceSquared(double3 p, double3 a, double3 b)
        {
            var edge = b - a;
            var length = math.lengthsq(edge);
            var t = length > 0d ? math.saturate(math.dot(p - a, edge) / length) : 0d;
            return math.lengthsq(p - (a + t * edge));
        }

        public void Dispose()
        {
            if (packedTriangles.IsCreated) packedTriangles.Dispose();
            if (nodes.IsCreated) nodes.Dispose();
            if (samples.IsCreated) samples.Dispose();
        }
    }
}
