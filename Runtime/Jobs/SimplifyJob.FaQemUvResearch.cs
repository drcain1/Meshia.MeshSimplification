using Unity.Collections;
using Unity.Mathematics;

namespace MeshiaKai.MeshSimplification
{
    partial struct SimplifyJob
    {
        // Research branch only: optional joint placement alongside geometric ranking.

        readonly struct FaQemUvValidationPolicy
        {
            public readonly bool RequireSameTile;
            public readonly bool RequireStarBounds;
            public readonly bool CheckOnlyMoveVertex;
            public readonly bool PreserveDegenerateMapping;
            public readonly double MinAreaRatio;

            public FaQemUvValidationPolicy(
                bool requireSameTile,
                bool requireStarBounds,
                bool checkOnlyMoveVertex,
                bool preserveDegenerateMapping,
                double minAreaRatio)
            {
                RequireSameTile = requireSameTile;
                RequireStarBounds = requireStarBounds;
                CheckOnlyMoveVertex = checkOnlyMoveVertex;
                PreserveDegenerateMapping = preserveDegenerateMapping;
                MinAreaRatio = minAreaRatio;
            }

            public static FaQemUvValidationPolicy JointUv => new(requireSameTile: true, requireStarBounds: true, checkOnlyMoveVertex: false, preserveDegenerateMapping: true, minAreaRatio: 0.05d);
            public static FaQemUvValidationPolicy Interpolated => new(requireSameTile: false, requireStarBounds: false, checkOnlyMoveVertex: false, preserveDegenerateMapping: false, minAreaRatio: 0.005d);
            public static FaQemUvValidationPolicy SeamStayStrict => new(requireSameTile: true, requireStarBounds: false, checkOnlyMoveVertex: true, preserveDegenerateMapping: true, minAreaRatio: 0.05d);
            public static FaQemUvValidationPolicy SeamStayRelaxed => new(requireSameTile: false, requireStarBounds: false, checkOnlyMoveVertex: true, preserveDegenerateMapping: true, minAreaRatio: 0.005d);
            public static FaQemUvValidationPolicy SeamMove => new(requireSameTile: false, requireStarBounds: false, checkOnlyMoveVertex: false, preserveDegenerateMapping: true, minAreaRatio: 0.005d);
        }

        readonly bool IsFaQemJointUvValid(int2 edge, float2 uv)
            => IsFaQemUvReplacementValid(edge.x, edge.y, uv, FaQemUvValidationPolicy.JointUv);

        readonly bool IsFaQemUvReplacementValid(int stayOrA, int moveOrB, float2 newUv, in FaQemUvValidationPolicy policy)
        {
            if (VertexTexCoord0Buffer.Length != VertexPositionBuffer.Length) return true;
            if (!math.all(math.isfinite(newUv))) return false;
            var a = VertexTexCoord0Buffer[stayOrA].xy;
            var b = VertexTexCoord0Buffer[moveOrB].xy;
            if (!math.all(math.isfinite(a)) || !math.all(math.isfinite(b))) return false;
            if (policy.RequireSameTile &&
                (math.any(math.floor(a) != math.floor(b)) || math.any(math.floor(newUv) != math.floor(a))))
            {
                return false;
            }

            var min = math.min(a, b);
            var max = math.max(a, b);
            var hasPos = false;
            var hasNeg = false;
            var unfoldedPos = false;
            var unfoldedNeg = false;
            var startSide = policy.CheckOnlyMoveVertex ? 1 : 0;
            for (var side = startSide; side < 2; side++)
            {
                var vertex = side == 0 ? stayOrA : moveOrB;
                var other = side == 0 ? moveOrB : stayOrA;
                var uvUnchanged = math.all(newUv == VertexTexCoord0Buffer[vertex].xy);
                if (!policy.RequireStarBounds && policy.PreserveDegenerateMapping && uvUnchanged)
                    continue;

                foreach (var ti in VertexContainingTriangles.GetValuesForKey(vertex))
                {
                    if (IsDiscardedTriangle(ti)) continue;
                    var t = Triangles[ti];
                    var u0 = VertexTexCoord0Buffer[t.x].xy;
                    var u1 = VertexTexCoord0Buffer[t.y].xy;
                    var u2 = VertexTexCoord0Buffer[t.z].xy;
                    if (policy.RequireStarBounds)
                    {
                        min = math.min(min, math.min(u0, math.min(u1, u2)));
                        max = math.max(max, math.max(u0, math.max(u1, u2)));
                    }
                    if (math.any(t == other)) continue;
                    var before = UvSignedArea(u0, u1, u2);
                    if (!math.isfinite(before)) return false;
                    if (uvUnchanged)
                    {
                        if (before > 0d) hasPos = true;
                        else if (before < 0d) hasNeg = true;
                        continue;
                    }
                    var after = UvSignedArea(
                        t.x == vertex ? newUv : u0,
                        t.y == vertex ? newUv : u1,
                        t.z == vertex ? newUv : u2);
                    if (!math.isfinite(after)) return false;
                    var absBefore = math.abs(before);
                    var absAfter = math.abs(after);
                    if (before != 0d)
                    {
                        // Preserve each face's original UV orientation (including mirrored and near-degenerate islands)
                        // and prevent zero-area collapse.
                        if (before > 0d)
                        {
                            if (after <= 0d || absAfter < absBefore * policy.MinAreaRatio) return false;
                            hasPos = true;
                        }
                        else
                        {
                            if (after >= 0d || absAfter < absBefore * policy.MinAreaRatio) return false;
                            hasNeg = true;
                        }
                    }
                    else if (!policy.PreserveDegenerateMapping)
                    {
                        if (after > 0d) unfoldedPos = true;
                        else if (after < 0d) unfoldedNeg = true;
                    }
                    // Preserve degenerate mappings for joint UV and seam operations.
                    // Interpolated merges may unfold exactly zero-area faces only when they agree
                    // with a consistently oriented surviving star; mixed-orientation mirrored stars
                    // conservatively reject ambiguous unfolding of zero-area faces.
                    if (policy.PreserveDegenerateMapping && absBefore < 1e-14d && absAfter > 1e-14d) return false;
                }
            }
            if (!policy.PreserveDegenerateMapping)
            {
                if (hasPos && hasNeg && (unfoldedPos || unfoldedNeg)) return false;
                if (hasPos && !hasNeg && unfoldedNeg) return false;
                if (hasNeg && !hasPos && unfoldedPos) return false;
                if (!hasPos && !hasNeg && unfoldedPos && unfoldedNeg) return false;
            }
            return !policy.RequireStarBounds || (math.all(newUv >= min) && math.all(newUv <= max));
        }

        internal static double UvSignedArea(float2 a, float2 b, float2 c)
        {
            var ab = (double2)b - a; var ac = (double2)c - a;
            var p = ab.x * ac.y;
            var q = ab.y * ac.x;
            var det = p - q;
            var scale = math.abs(p) + math.abs(q);
            if (!math.isfinite(det) || math.abs(det) > 1e-12d * scale) return det;
            return ExactFloat2SignedArea(a, b, c);
        }

        static void TwoSum(double a, double b, out double sum, out double err)
        {
            sum = a + b;
            var bVirtual = sum - a;
            var aVirtual = sum - bVirtual;
            var bRoundoff = b - bVirtual;
            var aRoundoff = a - aVirtual;
            err = aRoundoff + bRoundoff;
        }

        static unsafe int GrowExpansion(double* e, int elen, double b)
        {
            var q = b;
            var outIdx = 0;
            for (var i = 0; i < elen; i++)
            {
                TwoSum(q, e[i], out q, out var hh);
                if (hh != 0d) e[outIdx++] = hh;
            }
            if (q != 0d || outIdx == 0) e[outIdx++] = q;
            return outIdx;
        }

        // Exact 2x2 orientation determinant for finite float2 coordinates: every product of two
        // finite IEEE-754 floats is exact in double (48-bit product within 53-bit significand and
        // exponent strictly within [-298, +254]), so a 6-term Shewchuk expansion preserves exact sign.
        static unsafe double ExactFloat2SignedArea(float2 a, float2 b, float2 c)
        {
            if (!math.all(math.isfinite(a)) || !math.all(math.isfinite(b)) || !math.all(math.isfinite(c)))
                return double.NaN;
            double* e = stackalloc double[6];
            e[0] = (double)b.x * (double)c.y;
            var len = 1;
            len = GrowExpansion(e, len, -(double)b.y * (double)c.x);
            len = GrowExpansion(e, len, (double)c.x * (double)a.y);
            len = GrowExpansion(e, len, -(double)c.y * (double)a.x);
            len = GrowExpansion(e, len, (double)a.x * (double)b.y);
            len = GrowExpansion(e, len, -(double)a.y * (double)b.x);
            var sum = 0d;
            for (var i = 0; i < len; i++) sum += e[i];
            return sum != 0d ? sum : e[len - 1];
        }

        // UV edits change the tangent basis. Rebuild on the job path so sync,
        // async, batch and preview exports all receive the same attributes.
        // Blend-shape tangents remain deltas, never normalized direction vectors.
        unsafe void RebuildFaQemUvTangents()
        {
            var vertexCount = VertexPositionBuffer.Length;
            if (VertexTangentBuffer.Length != vertexCount ||
                VertexNormalBuffer.Length != vertexCount ||
                VertexTexCoord0Buffer.Length != vertexCount)
            {
                return;
            }
            var baseTangents = new NativeArray<double3>(vertexCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            var baseBitangents = new NativeArray<double3>(vertexCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            var originalTangents = new NativeArray<float4>(VertexTangentBuffer, Allocator.Temp);
            var baseValid = new NativeArray<byte>(vertexCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            using var _bt = baseTangents;
            using var _bb = baseBitangents;
            using var _ot = originalTangents;
            using var _bv = baseValid;

            for (var ti = 0; ti < Triangles.Length; ti++)
            {
                if (IsDiscardedTriangle(ti)) continue;
                var t = Triangles[ti];
                if (TryComputeTriangleTangent(
                        (double3)VertexPositionBuffer[t.x],
                        (double3)VertexPositionBuffer[t.y],
                        (double3)VertexPositionBuffer[t.z],
                        t, out var tangent, out var bitangent))
                {
                    baseTangents[t.x] += tangent; baseBitangents[t.x] += bitangent;
                    baseTangents[t.y] += tangent; baseBitangents[t.y] += bitangent;
                    baseTangents[t.z] += tangent; baseBitangents[t.z] += bitangent;
                }
            }

            for (var i = 0; i < vertexCount; i++)
            {
                if (IsDiscardedVertex(i) || IsExplicitlyProtected(i)) continue;
                var normal = math.normalizesafe((double3)VertexNormalBuffer[i].xyz);
                var projected = baseTangents[i] - normal * math.dot(normal, baseTangents[i]);
                if (!math.all(math.isfinite(projected)) || math.lengthsq(projected) < 1e-24d) continue;
                var tangent = (float3)math.normalize(projected);
                var sign = math.dot(math.cross(normal, (double3)tangent), baseBitangents[i]) < 0d ? -1f : 1f;
                VertexTangentBuffer[i] = new float4(tangent, sign);
                baseValid[i] = 1;
            }

            if (BlendShapes.Length == 0) return;

            using var deltaTangents = new NativeArray<double3>(vertexCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            using var dirtyVertices = new NativeList<int>(256, Allocator.Temp);
            using var dirtyVertexFlags = new NativeArray<byte>(vertexCount, Allocator.Temp, NativeArrayOptions.ClearMemory);
            using var affectedTriangles = new NativeHashSet<int>(256, Allocator.Temp);

            for (var s = 0; s < BlendShapes.Length; s++)
            {
                var frames = BlendShapes[s].Frames;
                for (var f = 0; f < frames.Length; f++)
                    RebuildFaQemUvBlendShapeFrame(baseTangents, baseValid, originalTangents, frames[f],
                        deltaTangents, dirtyVertices, dirtyVertexFlags, affectedTriangles);
            }
        }

        readonly bool TryComputeTriangleTangent(double3 p0, double3 p1, double3 p2, int3 t,
            out double3 tangent, out double3 bitangent)
        {
            var uv0 = (double2)VertexTexCoord0Buffer[t.x].xy;
            var d1 = (double2)VertexTexCoord0Buffer[t.y].xy - uv0;
            var d2 = (double2)VertexTexCoord0Buffer[t.z].xy - uv0;
            var determinant = d1.x * d2.y - d1.y * d2.x;
            if (math.abs(determinant) < 1e-14d)
            {
                tangent = default;
                bitangent = default;
                return false;
            }
            tangent = ((p1 - p0) * d2.y - (p2 - p0) * d1.y) / determinant;
            bitangent = ((p2 - p0) * d1.x - (p1 - p0) * d2.x) / determinant;
            return math.all(math.isfinite(tangent)) && math.all(math.isfinite(bitangent));
        }

        unsafe void RebuildFaQemUvBlendShapeFrame(
            NativeArray<double3> baseTangents,
            NativeArray<byte> baseValid,
            NativeArray<float4> originalTangents,
            BlendShapeFrameData frame,
            NativeArray<double3> deltaTangents,
            NativeList<int> dirtyVertices,
            NativeArray<byte> dirtyVertexFlags,
            NativeHashSet<int> affectedTriangles)
        {
            var vertexCount = VertexPositionBuffer.Length;
            dirtyVertices.Clear();
            affectedTriangles.Clear();

            for (var i = 0; i < vertexCount; i++)
            {
                if (IsDiscardedVertex(i)) continue;
                var dv = frame.DeltaVertices[i];
                var dn = frame.DeltaNormals[i];
                var hasDv = dv.x != 0f || dv.y != 0f || dv.z != 0f;
                var hasDn = dn.x != 0f || dn.y != 0f || dn.z != 0f;
                if (hasDv)
                {
                    foreach (var ti in VertexContainingTriangles.GetValuesForKey(i))
                    {
                        if (!IsDiscardedTriangle(ti)) affectedTriangles.Add(ti);
                    }
                }
                if (hasDv || hasDn)
                {
                    if (dirtyVertexFlags[i] == 0)
                    {
                        dirtyVertexFlags[i] = 1;
                        dirtyVertices.Add(i);
                    }
                }
            }

            foreach (var ti in affectedTriangles)
            {
                var t = Triangles[ti];
                var bp0 = (double3)VertexPositionBuffer[t.x];
                var bp1 = (double3)VertexPositionBuffer[t.y];
                var bp2 = (double3)VertexPositionBuffer[t.z];
                var hadBase = TryComputeTriangleTangent(bp0, bp1, bp2, t, out var oldT, out _);
                var hasNew = TryComputeTriangleTangent(
                    bp0 + (double3)frame.DeltaVertices[t.x],
                    bp1 + (double3)frame.DeltaVertices[t.y],
                    bp2 + (double3)frame.DeltaVertices[t.z],
                    t, out var newT, out _);
                var diff = (hasNew ? newT : double3.zero) - (hadBase ? oldT : double3.zero);
                for (var j = 0; j < 3; j++)
                {
                    var v = t[j];
                    deltaTangents[v] += diff;
                    if (dirtyVertexFlags[v] == 0)
                    {
                        dirtyVertexFlags[v] = 1;
                        dirtyVertices.Add(v);
                    }
                }
            }

            // Vertices unaffected by this frame's position/normal deltas keep the rebuilt base tangent (delta = 0).
            for (var i = 0; i < vertexCount; i++)
            {
                if (dirtyVertexFlags[i] == 0 && baseValid[i] != 0 && !IsDiscardedVertex(i) && !IsExplicitlyProtected(i))
                {
                    frame.DeltaTangents[i] = float3.zero;
                }
            }

            for (var idx = 0; idx < dirtyVertices.Length; idx++)
            {
                var i = dirtyVertices[idx];
                if (!IsExplicitlyProtected(i))
                {
                    var totalTangent = baseTangents[i] + deltaTangents[i];
                    var normal = math.normalizesafe((double3)VertexNormalBuffer[i].xyz + (double3)frame.DeltaNormals[i]);
                    var projected = totalTangent - normal * math.dot(normal, totalTangent);
                    if (!math.all(math.isfinite(projected)) || math.lengthsq(projected) < 1e-24d)
                    {
                        // If this pose has no usable UV tangent, retain its previous
                        // absolute direction even if the base tangent was rebuilt.
                        frame.DeltaTangents[i] += originalTangents[i].xyz - VertexTangentBuffer[i].xyz;
                    }
                    else
                    {
                        var tangent = (float3)math.normalize(projected);
                        frame.DeltaTangents[i] = tangent - VertexTangentBuffer[i].xyz;
                    }
                }
                deltaTangents[i] = double3.zero;
                dirtyVertexFlags[i] = 0;
            }
        }

        void InitializeFaQemUvQuadrics(NativeArray<FaQemUvQuadric> quadrics, double3 center, double scale)
        {
            for (var i = 0; i < Triangles.Length; i++)
            {
                if (IsDiscardedTriangle(i)) continue;
                var t = Triangles[i];
                var q = FaQemUvQuadric.FromTriangle(
                    ((double3)VertexPositionBuffer[t.x] - center) / scale,
                    ((double3)VertexPositionBuffer[t.y] - center) / scale,
                    ((double3)VertexPositionBuffer[t.z] - center) / scale,
                    (double2)VertexTexCoord0Buffer[t.x].xy,
                    (double2)VertexTexCoord0Buffer[t.y].xy,
                    (double2)VertexTexCoord0Buffer[t.z].xy);
                quadrics[t.x] = quadrics[t.x] + q;
                quadrics[t.y] = quadrics[t.y] + q;
                quadrics[t.z] = quadrics[t.z] + q;
            }
        }

        readonly float2 PredictFaQemWrittenUv(int a, int b, float3 position)
        {
            if (Options.UseBarycentricCoordinateInterpolation)
            {
                // Keep the exact same triangle traversal, interpolation, and lerp fallback as MergeVertexAttributeData.
                foreach (var ti in VertexContainingTriangles.GetValuesForKey(a))
                {
                    if (IsDiscardedTriangle(ti)) continue;
                    var t = Triangles[ti];
                    if (!math.any(t == b)) continue;
                    var weights = ComputeBarycentricCoordinate(new float3x3(
                        VertexPositionBuffer[t.x], VertexPositionBuffer[t.y], VertexPositionBuffer[t.z]), position);
                    return VertexTexCoord0Buffer[t.x].xy * weights.x +
                        VertexTexCoord0Buffer[t.y].xy * weights.y + VertexTexCoord0Buffer[t.z].xy * weights.z;
                }
            }
            return math.lerp(VertexTexCoord0Buffer[a].xy, VertexTexCoord0Buffer[b].xy, ComputeLerpFactor(a, b, position));
        }

        readonly float2 PredictFaQemMergedUv(int a, int b, float3 position, bool ignoreBorderPreservation = false)
        {
            if (!ignoreBorderPreservation)
            {
                if (PreservedVertexPredicator.IsPreserved(a)) return VertexTexCoord0Buffer[a].xy;
                if (PreservedVertexPredicator.IsPreserved(b)) return VertexTexCoord0Buffer[b].xy;
            }
            return PredictFaQemWrittenUv(a, b, position);
        }
    }
}
