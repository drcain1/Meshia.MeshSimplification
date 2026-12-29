#nullable enable
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace MeshiaKai.MeshSimplification
{
    /// <summary>A single active blendshape index and weight evaluated on a source mesh.</summary>
    public readonly struct ActiveBlendShapeWeight : IEquatable<ActiveBlendShapeWeight>
    {
        /// <summary>Zero-based blendshape index on the target mesh.</summary>
        public int ShapeIndex { get; }

        /// <summary>Blendshape weight (Unity scale, typically 0 to 100).</summary>
        public float Weight { get; }

        /// <summary>Creates an active blendshape weight entry.</summary>
        public ActiveBlendShapeWeight(int shapeIndex, float weight)
        {
            if (shapeIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(shapeIndex), "Blendshape index must be nonnegative.");
            if (!float.IsFinite(weight))
                throw new ArgumentOutOfRangeException(nameof(weight), "Blendshape weight must be finite.");
            ShapeIndex = shapeIndex;
            Weight = weight == 0f ? 0f : weight;
        }

        /// <inheritdoc/>
        public bool Equals(ActiveBlendShapeWeight other)
            => ShapeIndex == other.ShapeIndex && Weight.Equals(other.Weight);

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is ActiveBlendShapeWeight other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => HashCode.Combine(ShapeIndex, Weight);

        public static bool operator ==(ActiveBlendShapeWeight left, ActiveBlendShapeWeight right) => left.Equals(right);
        public static bool operator !=(ActiveBlendShapeWeight left, ActiveBlendShapeWeight right) => !left.Equals(right);
    }

    /// <summary>
    /// Immutable sorted set of non-zero blendshape weights active on a mesh at rest,
    /// allowing FA-QEM to preserve the silhouette and curvature of permanently active fit blendshapes.
    /// </summary>
    public sealed class ActiveBlendShapeWeights : IEquatable<ActiveBlendShapeWeights>
    {
        /// <summary>Weights whose absolute value is at or below this threshold are treated as inactive.</summary>
        public const float MinimumActiveWeight = 1e-4f;

        /// <summary>An empty weight set.</summary>
        public static ActiveBlendShapeWeights Empty { get; } = new(Array.Empty<ActiveBlendShapeWeight>(), alreadyNormalized: true);

        private readonly ActiveBlendShapeWeight[] entries;
        private readonly int hash;

        [ThreadStatic] private static Vector3[]? scratchDeltaVertices;

        /// <summary>Number of active non-zero blendshape entries.</summary>
        public int Count => entries.Length;

        internal int EstimatedBytes => entries.Length * 16 + 48;

        /// <summary>True when no blendshapes have a weight exceeding <see cref="MinimumActiveWeight"/>.</summary>
        public bool IsEmpty => entries.Length == 0;

        /// <summary>Gets the active blendshape entry at <paramref name="index"/> (sorted by <see cref="ActiveBlendShapeWeight.ShapeIndex"/>).</summary>
        public ActiveBlendShapeWeight this[int index] => entries[index];

        /// <summary>Creates an immutable set from the given blendshape weights, filtering out near-zero entries.</summary>
        public ActiveBlendShapeWeights(IEnumerable<ActiveBlendShapeWeight> weights)
        {
            if (weights == null) throw new ArgumentNullException(nameof(weights));
            var list = new List<ActiveBlendShapeWeight>();
            foreach (var entry in weights)
            {
                if (entry.ShapeIndex < 0)
                    throw new ArgumentOutOfRangeException(nameof(weights), "Blendshape index must be nonnegative.");
                if (!float.IsFinite(entry.Weight))
                    throw new ArgumentOutOfRangeException(nameof(weights), "Blendshape weight must be finite.");
                if (MathF.Abs(entry.Weight) > MinimumActiveWeight)
                    list.Add(new ActiveBlendShapeWeight(entry.ShapeIndex, entry.Weight));
            }
            list.Sort((a, b) => a.ShapeIndex.CompareTo(b.ShapeIndex));
            for (var i = 1; i < list.Count; i++)
            {
                if (list[i].ShapeIndex == list[i - 1].ShapeIndex)
                    throw new ArgumentException($"Duplicate blendshape index {list[i].ShapeIndex}.", nameof(weights));
            }
            entries = list.ToArray();
            hash = ComputeHash(entries);
        }

        private ActiveBlendShapeWeights(ActiveBlendShapeWeight[] normalizedEntries, bool alreadyNormalized)
        {
            entries = normalizedEntries;
            hash = ComputeHash(entries);
        }

        private static int ComputeHash(ActiveBlendShapeWeight[] items)
        {
            unchecked
            {
                var h = 17;
                for (var i = 0; i < items.Length; i++)
                    h = h * 31 + items[i].GetHashCode();
                return h;
            }
        }

        /// <summary>
        /// Captures non-zero blendshape weights from a <see cref="SkinnedMeshRenderer"/>.
        /// When <paramref name="targetMesh"/> differs from <see cref="SkinnedMeshRenderer.sharedMesh"/>
        /// (for example after upstream pre-cutting), weights are matched by blendshape name.
        /// Returns <see langword="null"/> when the renderer has no active blendshapes.
        /// </summary>
        public static ActiveBlendShapeWeights? FromRenderer(Renderer? renderer, Mesh? targetMesh = null)
        {
            if (renderer is not SkinnedMeshRenderer skinned) return null;
            var sourceMesh = skinned.sharedMesh;
            if (sourceMesh == null || sourceMesh.blendShapeCount == 0) return null;

            var mesh = targetMesh ?? sourceMesh;
            if (mesh == null || mesh.blendShapeCount == 0) return null;

            List<ActiveBlendShapeWeight>? active = null;
            if (mesh == sourceMesh)
            {
                var count = sourceMesh.blendShapeCount;
                for (var i = 0; i < count; i++)
                {
                    var w = skinned.GetBlendShapeWeight(i);
                    if (!float.IsFinite(w) || MathF.Abs(w) <= MinimumActiveWeight) continue;
                    active ??= new List<ActiveBlendShapeWeight>(4);
                    active.Add(new ActiveBlendShapeWeight(i, w));
                }
            }
            else
            {
                var count = mesh.blendShapeCount;
                for (var i = 0; i < count; i++)
                {
                    var sourceIndex = sourceMesh.GetBlendShapeIndex(mesh.GetBlendShapeName(i));
                    if (sourceIndex < 0) continue;
                    var w = skinned.GetBlendShapeWeight(sourceIndex);
                    if (!float.IsFinite(w) || MathF.Abs(w) <= MinimumActiveWeight) continue;
                    active ??= new List<ActiveBlendShapeWeight>(4);
                    active.Add(new ActiveBlendShapeWeight(i, w));
                }
            }

            return active == null || active.Count == 0
                ? null
                : new ActiveBlendShapeWeights(active.ToArray(), alreadyNormalized: true);
        }

        internal void Validate(int blendShapeCount)
        {
            for (var i = 0; i < entries.Length; i++)
            {
                if (entries[i].ShapeIndex >= blendShapeCount)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(ActiveBlendShapeWeights),
                        $"Active blendshape index {entries[i].ShapeIndex} is outside the source mesh blendshape count ({blendShapeCount}).");
                }
            }
        }

        /// <summary>
        /// Resolves Unity's piecewise-linear blendshape frame interpolation into at most two frame indices and linear coefficients.
        /// </summary>
        internal static void ResolveFrameWeights(
            Mesh mesh,
            int shapeIndex,
            float targetWeight,
            out int frame0,
            out float coeff0,
            out int frame1,
            out float coeff1)
        {
            frame0 = -1;
            coeff0 = 0f;
            frame1 = -1;
            coeff1 = 0f;

            var frameCount = mesh.GetBlendShapeFrameCount(shapeIndex);
            if (frameCount <= 0 || !float.IsFinite(targetWeight) || MathF.Abs(targetWeight) <= MinimumActiveWeight)
                return;

            if (frameCount == 1)
            {
                var w0 = mesh.GetBlendShapeFrameWeight(shapeIndex, 0);
                if (!float.IsFinite(w0) || MathF.Abs(w0) <= 1e-6f) return;
                frame0 = 0;
                coeff0 = targetWeight / w0;
                return;
            }

            Span<int> indices = frameCount <= 32 ? stackalloc int[frameCount] : new int[frameCount];
            Span<float> weights = frameCount <= 32 ? stackalloc float[frameCount] : new float[frameCount];
            var validCount = 0;
            for (var i = 0; i < frameCount; i++)
            {
                var w = mesh.GetBlendShapeFrameWeight(shapeIndex, i);
                if (!float.IsFinite(w) || MathF.Abs(w) <= 1e-6f) continue;
                var pos = validCount++;
                while (pos > 0 && weights[pos - 1] > w)
                {
                    weights[pos] = weights[pos - 1];
                    indices[pos] = indices[pos - 1];
                    pos--;
                }
                weights[pos] = w;
                indices[pos] = i;
            }
            if (validCount == 0) return;

            if (targetWeight > 0f)
            {
                var firstPos = -1;
                for (var i = 0; i < validCount; i++)
                {
                    if (weights[i] > 1e-6f) { firstPos = i; break; }
                }
                if (firstPos < 0)
                {
                    // Only negative frames exist: extrapolate from the negative frame closest to zero.
                    frame0 = indices[validCount - 1];
                    coeff0 = targetWeight / weights[validCount - 1];
                    return;
                }
                if (targetWeight <= weights[firstPos] || firstPos == validCount - 1)
                {
                    frame0 = indices[firstPos];
                    coeff0 = targetWeight / weights[firstPos];
                    return;
                }
                for (var i = firstPos + 1; i < validCount; i++)
                {
                    if (targetWeight <= weights[i] || i == validCount - 1)
                    {
                        var denom = weights[i] - weights[i - 1];
                        if (MathF.Abs(denom) <= 1e-6f)
                        {
                            frame0 = indices[i];
                            coeff0 = targetWeight / weights[i];
                            return;
                        }
                        var t = (targetWeight - weights[i - 1]) / denom;
                        AssignTwoFrames(indices[i - 1], 1f - t, indices[i], t, out frame0, out coeff0, out frame1, out coeff1);
                        return;
                    }
                }
            }
            else
            {
                var lastNeg = -1;
                for (var i = validCount - 1; i >= 0; i--)
                {
                    if (weights[i] < -1e-6f) { lastNeg = i; break; }
                }
                if (lastNeg < 0)
                {
                    // Only positive frames exist: extrapolate negatively from the smallest positive frame.
                    frame0 = indices[0];
                    coeff0 = targetWeight / weights[0];
                    return;
                }
                if (targetWeight >= weights[lastNeg] || lastNeg == 0)
                {
                    frame0 = indices[lastNeg];
                    coeff0 = targetWeight / weights[lastNeg];
                    return;
                }
                for (var i = lastNeg - 1; i >= 0; i--)
                {
                    if (targetWeight >= weights[i] || i == 0)
                    {
                        var denom = weights[i] - weights[i + 1];
                        if (MathF.Abs(denom) <= 1e-6f)
                        {
                            frame0 = indices[i];
                            coeff0 = targetWeight / weights[i];
                            return;
                        }
                        var t = (targetWeight - weights[i + 1]) / denom;
                        AssignTwoFrames(indices[i + 1], 1f - t, indices[i], t, out frame0, out coeff0, out frame1, out coeff1);
                        return;
                    }
                }
            }
        }

        private static void AssignTwoFrames(
            int fA, float cA, int fB, float cB,
            out int frame0, out float coeff0, out int frame1, out float coeff1)
        {
            var useA = MathF.Abs(cA) > 1e-7f;
            var useB = MathF.Abs(cB) > 1e-7f;
            if (useA && useB)
            {
                frame0 = fA; coeff0 = cA;
                frame1 = fB; coeff1 = cB;
            }
            else if (useA)
            {
                frame0 = fA; coeff0 = cA;
                frame1 = -1; coeff1 = 0f;
            }
            else if (useB)
            {
                frame0 = fB; coeff0 = cB;
                frame1 = -1; coeff1 = 0f;
            }
            else
            {
                frame0 = -1; coeff0 = 0f;
                frame1 = -1; coeff1 = 0f;
            }
        }

        private static Vector3[] GetScratchBuffer(int vertexCount)
        {
            if (scratchDeltaVertices != null && scratchDeltaVertices.Length == vertexCount)
                return scratchDeltaVertices;
            return scratchDeltaVertices = new Vector3[vertexCount];
        }

        /// <summary>
        /// Accumulates the exact displayed vertex displacement for all active blendshapes into <paramref name="destination"/>.
        /// Clears <paramref name="destination"/> if all resulting displacements are zero.
        /// </summary>
        internal void FillCombinedDeltas(Mesh source, NativeList<float3> destination)
        {
            destination.Clear();
            if (IsEmpty || source == null) return;
            var vertexCount = source.vertexCount;
            if (vertexCount == 0) return;
            Validate(source.blendShapeCount);

            destination.Resize(vertexCount, NativeArrayOptions.ClearMemory);
            var buffer = GetScratchBuffer(vertexCount);
            var anyApplied = false;

            for (var i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                ResolveFrameWeights(source, entry.ShapeIndex, entry.Weight, out var f0, out var c0, out var f1, out var c1);
                if (f0 >= 0 && MathF.Abs(c0) > 1e-7f)
                {
                    source.GetBlendShapeFrameVertices(entry.ShapeIndex, f0, buffer, null, null);
                    AccumulateScaled(destination, buffer, c0);
                    anyApplied = true;
                }
                if (f1 >= 0 && MathF.Abs(c1) > 1e-7f)
                {
                    source.GetBlendShapeFrameVertices(entry.ShapeIndex, f1, buffer, null, null);
                    AccumulateScaled(destination, buffer, c1);
                    anyApplied = true;
                }
            }

            if (!anyApplied)
            {
                destination.Clear();
                return;
            }

            var hasNonZero = false;
            for (var v = 0; v < vertexCount; v++)
            {
                var d = destination[v];
                if (!math.all(math.isfinite(d)))
                {
                    destination.Clear();
                    return;
                }
                if (math.lengthsq(d) > 1e-16f) hasNonZero = true;
            }
            if (!hasNonZero) destination.Clear();
        }

        private static void AccumulateScaled(NativeList<float3> destination, Vector3[] frameDeltas, float coeff)
        {
            for (var v = 0; v < frameDeltas.Length; v++)
            {
                var d = frameDeltas[v];
                destination[v] += new float3(d.x * coeff, d.y * coeff, d.z * coeff);
            }
        }

        /// <summary>
        /// Returns true when FA-QEM seam grouping loads all blendshape frames to verify that split
        /// seam vertices deform identically across every shape (active or inactive).
        /// </summary>
        internal static bool NeedsBlendShapesForSeams(Mesh? source, in MeshSimplifierOptions options)
        {
            if (source == null || source.blendShapeCount <= 0 || options.AllowUnsafeGeometry) return false;
            var faQem = options.FaQem.Effective;
            return faQem.PreserveAttributeSeams &&
                (faQem.AllowWeldedSeamCollapse || faQem.PreserveHairStrands || faQem.AllowRelaxedFallback);
        }

        /// <summary>
        /// Computes a replay-cache blendshape delta fingerprint covering active blendshapes and,
        /// whenever seam compatibility inspects all shapes (<see cref="NeedsBlendShapesForSeams"/>),
        /// all blendshape frame vertex deltas so inactive shape mutations never reuse stale seam collapses.
        /// </summary>
        internal static ulong ComputeReplayBlendShapeDeltaHash(
            Mesh? source,
            in MeshSimplifierOptions options,
            ActiveBlendShapeWeights? active)
        {
            var activeHash = ComputeDeltaContentHash(source!, active);
            if (!NeedsBlendShapesForSeams(source, in options)) return activeHash;

            var vertexCount = source!.vertexCount;
            var shapeCount = source.blendShapeCount;
            if (vertexCount == 0 || shapeCount == 0) return activeHash;

            var buffer = GetScratchBuffer(vertexCount);
            var h = 14695981039346656037UL;
            MixHash(ref h, activeHash);
            MixHash(ref h, (ulong)(uint)shapeCount);
            for (var s = 0; s < shapeCount; s++)
            {
                var frameCount = source.GetBlendShapeFrameCount(s);
                MixHash(ref h, (ulong)(uint)frameCount);
                for (var f = 0; f < frameCount; f++)
                {
                    source.GetBlendShapeFrameVertices(s, f, buffer, null, null);
                    HashVectors(ref h, buffer);
                }
            }

            unchecked
            {
                h ^= h >> 33;
                h *= 0xFF51AFD7ED558CCDUL;
                h ^= h >> 33;
                return h;
            }
        }

        /// <summary>
        /// Computes a fast 64-bit fingerprint over ONLY the active blendshapes' weights and vertex deltas
        /// so in-memory blendshape mutations invalidate <see cref="FaQemReplayCache"/> without hashing inactive shapes.
        /// </summary>
        internal static ulong ComputeDeltaContentHash(Mesh source, ActiveBlendShapeWeights? active)
        {
            if (active == null || active.IsEmpty || source == null) return 0UL;
            var vertexCount = source.vertexCount;
            var shapeCount = source.blendShapeCount;
            if (vertexCount == 0 || shapeCount == 0) return 0UL;

            var buffer = GetScratchBuffer(vertexCount);
            var h = 14695981039346656037UL;
            MixHash(ref h, (ulong)(uint)active.entries.Length);
            for (var i = 0; i < active.entries.Length; i++)
            {
                var entry = active.entries[i];
                if (entry.ShapeIndex >= shapeCount) continue;
                MixHash(ref h, (ulong)(uint)entry.ShapeIndex);
                MixHash(ref h, math.asuint(entry.Weight));
                ResolveFrameWeights(source, entry.ShapeIndex, entry.Weight, out var f0, out var c0, out var f1, out var c1);
                if (f0 >= 0 && MathF.Abs(c0) > 1e-7f)
                {
                    MixHash(ref h, (ulong)(uint)f0);
                    MixHash(ref h, math.asuint(c0));
                    source.GetBlendShapeFrameVertices(entry.ShapeIndex, f0, buffer, null, null);
                    HashVectors(ref h, buffer);
                }
                if (f1 >= 0 && MathF.Abs(c1) > 1e-7f)
                {
                    MixHash(ref h, (ulong)(uint)f1);
                    MixHash(ref h, math.asuint(c1));
                    source.GetBlendShapeFrameVertices(entry.ShapeIndex, f1, buffer, null, null);
                    HashVectors(ref h, buffer);
                }
            }

            unchecked
            {
                h ^= h >> 33;
                h *= 0xFF51AFD7ED558CCDUL;
                h ^= h >> 33;
                return h;
            }
        }

        private static void MixHash(ref ulong state, ulong value)
        {
            unchecked
            {
                // Propagate high bits (including bit 63 sign bits in packed float2 words) into
                // low bits on every word so mirrored sign flips across pairs of vertices cannot cancel.
                state ^= value + 0x9E3779B97F4A7C15UL + (state << 6) + (state >> 2);
                state ^= state >> 30;
                state *= 0xBF58476D1CE4E5B9UL;
                state ^= state >> 27;
            }
        }

        private static void HashVectors(ref ulong state, Vector3[] vectors)
        {
            unchecked
            {
                for (var i = 0; i < vectors.Length; i++)
                {
                    var v = vectors[i];
                    var xy = (ulong)math.asuint(v.x) | ((ulong)math.asuint(v.y) << 32);
                    MixHash(ref state, xy);
                    MixHash(ref state, math.asuint(v.z));
                }
            }
        }

        /// <inheritdoc/>
        public bool Equals(ActiveBlendShapeWeights? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null || hash != other.hash || entries.Length != other.entries.Length) return false;
            for (var i = 0; i < entries.Length; i++)
            {
                if (!entries[i].Equals(other.entries[i])) return false;
            }
            return true;
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is ActiveBlendShapeWeights other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => hash;
    }
}
