#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Unity.Collections;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor
{
    // Source-space masks are copied into options, so cached count profiles and
    // asynchronous trials never refer to an already-disposed preparation buffer.
    internal static class CutOverlapProtection
    {
        internal static bool[][] Calculate(IReadOnlyList<Renderer> renderers, IReadOnlyList<Mesh> inputs, IReadOnlyList<Mesh> originals)
            => CalculateResolved(renderers, inputs, originals).Select(p => p.Mask).ToArray();

        internal sealed class Protection
        {
            internal readonly bool[] Mask;
            internal readonly int[] JointBones;

            internal Protection(bool[] mask, int[] jointBones)
            {
                Mask = mask;
                JointBones = jointBones;
            }
        }

        internal static Protection[] CalculateResolved(IReadOnlyList<Renderer> renderers, IReadOnlyList<Mesh> inputs, IReadOnlyList<Mesh> originals)
        {
            var result = new Protection[inputs.Count];
            var hasCut = false;
            for (var i = 0; i < inputs.Count; i++)
            {
                result[i] = new Protection(new bool[inputs[i].vertexCount], Array.Empty<int>());
                if (inputs[i] != originals[i]) hasCut = true;
            }
            if (!hasCut) return result;
            var surfaces = new List<Surface>(inputs.Count);
            var indices = new List<int>(inputs.Count);
            for (var i = 0; i < inputs.Count; i++)
            {
                var positions = WorldPositions(renderers[i], inputs[i]);
                // A currently hidden NaNimation surface has no finite contact
                // geometry. Its independent visibility guard still applies.
                var allFinite = true;
                for (var p = 0; p < positions.Length; p++)
                {
                    var pos = positions[p];
                    if (!Finite(pos.x) || !Finite(pos.y) || !Finite(pos.z))
                    {
                        allFinite = false;
                        break;
                    }
                }
                if (!allFinite) continue;
                var inputMesh = inputs[i];
                var originalMesh = originals[i];
                var inputTris = Triangles(inputMesh);
                var originalTris = inputMesh == originalMesh ? inputTris : Triangles(originalMesh);
                var renderer = renderers[i];
                var surface = new Surface(positions, inputTris, originalTris, () => ReadInfluences(renderer, inputMesh));
                surfaces.Add(surface);
                indices.Add(i);
            }
            Protect(surfaces);
            for (var i = 0; i < indices.Count; i++)
            {
                var jointBones = surfaces[i].JointBones.Count == 0
                    ? Array.Empty<int>()
                    : surfaces[i].JointBones.OrderBy(b => b).ToArray();
                result[indices[i]] = new Protection(surfaces[i].Protected, jointBones);
            }
            return result;
        }

        internal static int[][] ReadInfluences(Renderer renderer, Mesh mesh)
        {
            if (renderer is not SkinnedMeshRenderer skin) return Array.Empty<int[]>();
            var bones = skin.bones;
            var result = new int[mesh.vertexCount][];
            using var counts = mesh.GetBonesPerVertex();
            using var weights = mesh.GetAllBoneWeights();
            if (counts.Length != result.Length) return Array.Empty<int[]>();
            var scratch = new List<int>(8);
            var offset = 0;
            for (var vertex = 0; vertex < result.Length; vertex++)
            {
                scratch.Clear();
                var count = counts[vertex];
                for (var i = 0; i < count; i++)
                {
                    var weight = weights[offset++];
                    if (weight.weight > .001f && weight.boneIndex >= 0 && weight.boneIndex < bones.Length &&
                        bones[weight.boneIndex] != null)
                    {
                        var boneIndex = weight.boneIndex;
                        // Insert sorted & deduplicated in-place.
                        var insertAt = 0;
                        var duplicate = false;
                        while (insertAt < scratch.Count)
                        {
                            var existing = scratch[insertAt];
                            if (existing == boneIndex) { duplicate = true; break; }
                            if (existing > boneIndex) break;
                            insertAt++;
                        }
                        if (!duplicate) scratch.Insert(insertAt, boneIndex);
                    }
                }
                result[vertex] = scratch.Count == 0 ? Array.Empty<int>() : scratch.ToArray();
            }
            return result;
        }

        private static bool Finite(float value) => !float.IsInfinity(value) && !float.IsNaN(value);

        private static int[] Triangles(Mesh mesh) => MeshDataHelpers.ReadAllTrianglesEditor(mesh);

        internal static Vector3[] WorldPositions(Renderer renderer, Mesh input)
        {
            Vector3[] positions;
            if (renderer is SkinnedMeshRenderer skinned && (input.bindposeCount > 0 || input.blendShapeCount > 0))
            {
                var scratch = new GameObject("Meshia overlap measurement") { hideFlags = HideFlags.HideAndDontSave };
                scratch.SetActive(false);
                var baked = new Mesh();
                try
                {
                    // An identity renderer with bindposes bakes directly into world space
                    // through boneWorld * bindPose. Reconstructing its transform from
                    // lossyScale loses parent shear and can apply scale twice.
                    // Without bindposes, BakeMesh still applies blendshapes in local space.
                    var copy = scratch.AddComponent<SkinnedMeshRenderer>();
                    copy.sharedMesh = input;
                    copy.bones = skinned.bones;
                    copy.rootBone = skinned.rootBone;
                    var sourceMesh = skinned.sharedMesh;
                    var blendShapeCount = input.blendShapeCount;
                    if (blendShapeCount > 0 && sourceMesh != null)
                    {
                        if (sourceMesh == input)
                        {
                            for (var j = 0; j < blendShapeCount; j++)
                                copy.SetBlendShapeWeight(j, skinned.GetBlendShapeWeight(j));
                        }
                        else if (sourceMesh.blendShapeCount > 0)
                        {
                            var sourceShapeCount = sourceMesh.blendShapeCount;
                            var shapeIndices = new Dictionary<string, int>(sourceShapeCount, StringComparer.Ordinal);
                            for (var s = 0; s < sourceShapeCount; s++)
                                shapeIndices[sourceMesh.GetBlendShapeName(s)] = s;
                            for (var j = 0; j < blendShapeCount; j++)
                            {
                                if (shapeIndices.TryGetValue(input.GetBlendShapeName(j), out var index))
                                    copy.SetBlendShapeWeight(j, skinned.GetBlendShapeWeight(index));
                            }
                        }
                    }
                    copy.BakeMesh(baked);
                    positions = baked.vertices;
                    if (input.bindposeCount > 0) return positions;
                }
                finally { UnityEngine.Object.DestroyImmediate(baked); UnityEngine.Object.DestroyImmediate(scratch); }
            }
            else positions = MeshDataHelpers.ReadVerticesEditor(input);
            var matrix = renderer.localToWorldMatrix;
            for (var i = 0; i < positions.Length; i++) positions[i] = matrix.MultiplyPoint3x4(positions[i]);
            return positions;
        }

        private struct Aabb
        {
            internal float MinX, MinY, MinZ;
            internal float MaxX, MaxY, MaxZ;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal Aabb(Vector3 p)
            {
                MinX = MaxX = p.x;
                MinY = MaxY = p.y;
                MinZ = MaxZ = p.z;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal void Encapsulate(Vector3 p)
            {
                if (p.x < MinX) MinX = p.x; else if (p.x > MaxX) MaxX = p.x;
                if (p.y < MinY) MinY = p.y; else if (p.y > MaxY) MaxY = p.y;
                if (p.z < MinZ) MinZ = p.z; else if (p.z > MaxZ) MaxZ = p.z;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal void Encapsulate(in Aabb other)
            {
                if (other.MinX < MinX) MinX = other.MinX;
                if (other.MinY < MinY) MinY = other.MinY;
                if (other.MinZ < MinZ) MinZ = other.MinZ;
                if (other.MaxX > MaxX) MaxX = other.MaxX;
                if (other.MaxY > MaxY) MaxY = other.MaxY;
                if (other.MaxZ > MaxZ) MaxZ = other.MaxZ;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal float SqrDistance(Vector3 p)
            {
                var dx = p.x < MinX ? MinX - p.x : (p.x > MaxX ? p.x - MaxX : 0f);
                var dy = p.y < MinY ? MinY - p.y : (p.y > MaxY ? p.y - MaxY : 0f);
                var dz = p.z < MinZ ? MinZ - p.z : (p.z > MaxZ ? p.z - MaxZ : 0f);
                return dx * dx + dy * dy + dz * dz;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal int LongestAxis()
            {
                var sx = MaxX - MinX;
                var sy = MaxY - MinY;
                var sz = MaxZ - MinZ;
                if (sx >= sy) return sx >= sz ? 0 : 2;
                return sy >= sz ? 1 : 2;
            }

            internal Bounds ToBounds()
            {
                var min = new Vector3(MinX, MinY, MinZ);
                var max = new Vector3(MaxX, MaxY, MaxZ);
                return new Bounds((min + max) * .5f, max - min);
            }
        }

        internal sealed class Surface
        {
            internal readonly Vector3[] Positions;
            internal readonly int[] Triangles;
            internal readonly int[] CutVertices;
            internal readonly bool[] Protected;
            internal readonly bool[] Used;
            internal readonly float Distance;
            internal readonly Bounds Bounds;
            private readonly Aabb aabb;
            private (int, int)[]? rim;
            private float rimWidth;
            private Aabb rimAabb;
            private RimTree? rimTree;
            private int[][]? influences;
            private readonly Func<int[][]>? readInfluences;
            internal readonly HashSet<int> JointBones = new();
            private Tree? tree;

            internal (int, int)[] Rim { get { EnsureRim(); return rim!; } }
            internal float RimWidth { get { EnsureRim(); return rimWidth; } }
            internal int[][] Influences
            {
                get => influences ??= readInfluences?.Invoke() ?? Array.Empty<int[]>();
                set => influences = value;
            }
            internal Tree Index => tree ??= new Tree(Positions, Triangles);

            internal Surface(Vector3[] positions, int[] triangles, int[] originalTriangles)
                : this(positions, triangles, originalTriangles, null)
            {
            }

            internal Surface(Vector3[] positions, int[] triangles, int[] originalTriangles, Func<int[][]>? readInfluences)
            {
                Positions = positions;
                Triangles = triangles;
                this.readInfluences = readInfluences;
                Protected = new bool[positions.Length];
                Used = new bool[positions.Length];
                for (var i = 0; i < triangles.Length; i++) Used[triangles[i]] = true;

                if (ReferenceEquals(triangles, originalTriangles))
                {
                    CutVertices = Array.Empty<int>();
                    Distance = 0f;
                }
                else
                {
                    var oldEdges = SortedBoundaryEdges(originalTriangles);
                    var newEdges = SortedBoundaryEdges(triangles);
                    var cutVertexFlags = new bool[positions.Length];
                    var cutVertexList = new List<int>();
                    var lengths = new List<float>();
                    var o = 0;
                    for (var n = 0; n < newEdges.Length; n++)
                    {
                        var key = newEdges[n];
                        while (o < oldEdges.Length && oldEdges[o] < key) o++;
                        if (o < oldEdges.Length && oldEdges[o] == key) continue;
                        var a = (int)(key >> 32);
                        var b = (int)(uint)key;
                        if (!cutVertexFlags[a]) { cutVertexFlags[a] = true; cutVertexList.Add(a); }
                        if (!cutVertexFlags[b]) { cutVertexFlags[b] = true; cutVertexList.Add(b); }
                        var length = Vector3.Distance(positions[a], positions[b]);
                        if (length > 0f && Finite(length)) lengths.Add(length);
                    }
                    CutVertices = cutVertexList.Count == 0 ? Array.Empty<int>() : cutVertexList.ToArray();
                    if (lengths.Count == 0) Distance = 0f;
                    else
                    {
                        lengths.Sort();
                        Distance = lengths[lengths.Count / 2] * .5f;
                    }
                }

                var first = Array.FindIndex(Used, x => x);
                var box = new Aabb(first < 0 ? Vector3.zero : positions[first]);
                for (var i = 0; i < positions.Length; i++) if (Used[i]) box.Encapsulate(positions[i]);
                aabb = box;
                Bounds = box.ToBounds();
                Distance = Mathf.Min(Distance, Bounds.size.magnitude * .01f);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal float BoundsSqrDistance(Vector3 p) => aabb.SqrDistance(p);

            private void EnsureRim()
            {
                if (rim != null) return;
                // Find physical openings, not duplicated UV/normal seams. Welding
                // is only for detecting the rim; mesh topology is never changed.
                var epsilon = Mathf.Max(Bounds.size.magnitude * 1e-6f, 1e-9f);
                var minX = aabb.MinX;
                var minY = aabb.MinY;
                var minZ = aabb.MinZ;
                var weld = new Dictionary<Vector3Int, int>(Positions.Length);
                var map = new int[Positions.Length];
                for (var i = 0; i < Positions.Length; i++)
                {
                    var p = Positions[i];
                    var key = new Vector3Int(
                        Mathf.RoundToInt((p.x - minX) / epsilon),
                        Mathf.RoundToInt((p.y - minY) / epsilon),
                        Mathf.RoundToInt((p.z - minZ) / epsilon));
                    if (!weld.TryGetValue(key, out var representative)) weld[key] = representative = i;
                    map[i] = representative;
                }
                var mapped = new int[Triangles.Length];
                for (var i = 0; i < Triangles.Length; i++) mapped[i] = map[Triangles[i]];
                var boundaryKeys = SortedBoundaryEdges(mapped);
                var rimList = new List<(int, int)>(boundaryKeys.Length);
                var rimLengths = new List<float>(boundaryKeys.Length);
                var hasRimBounds = false;
                var rb = default(Aabb);
                for (var i = 0; i < boundaryKeys.Length; i++)
                {
                    var key = boundaryKeys[i];
                    var a = (int)(key >> 32);
                    var b = (int)(uint)key;
                    if (a == b) continue;
                    rimList.Add((a, b));
                    var pa = Positions[a];
                    var pb = Positions[b];
                    rimLengths.Add(Vector3.Distance(pa, pb));
                    if (!hasRimBounds) { rb = new Aabb(pa); hasRimBounds = true; }
                    else rb.Encapsulate(pa);
                    rb.Encapsulate(pb);
                }
                rim = rimList.Count == 0 ? Array.Empty<(int, int)>() : rimList.ToArray();
                rimAabb = rb;
                if (rimLengths.Count == 0) rimWidth = 0f;
                else
                {
                    rimLengths.Sort();
                    rimWidth = Mathf.Min(rimLengths[rimLengths.Count / 2], Bounds.size.magnitude * .08f);
                }
                if (rim.Length > 16) rimTree = new RimTree(Positions, rim);
            }

            internal bool NearRim(Vector3 point)
            {
                EnsureRim();
                if (rim!.Length == 0) return false;
                var maxDistSq = rimWidth * rimWidth;
                var padSq = maxDistSq * 1.0001f + 1e-12f;
                if (rimAabb.SqrDistance(point) > padSq) return false;
                if (rimTree != null) return rimTree.ContainsWithin(point, maxDistSq, padSq);
                for (var i = 0; i < rim.Length; i++)
                {
                    var edge = rim[i];
                    var a = Positions[edge.Item1];
                    var d = Positions[edge.Item2] - a;
                    var dSq = d.sqrMagnitude;
                    var t = dSq > 0f ? Mathf.Clamp01(Vector3.Dot(point - a, d) / dSq) : 0f;
                    if ((point - a - d * t).sqrMagnitude <= maxDistSq) return true;
                }
                return false;
            }
        }

        internal static void Protect(IReadOnlyList<Surface> surfaces)
        {
            for (var i = 0; i < surfaces.Count; i++)
            {
                var cut = surfaces[i];
                if (cut.CutVertices.Length == 0 || !(cut.Distance > 0f)) continue;
                var expanded = cut.Bounds;
                expanded.Expand(cut.Distance * 2f);
                for (var j = 0; j < surfaces.Count; j++)
                {
                    if (i == j) continue;
                    var other = surfaces[j];
                    if (!expanded.Intersects(other.Bounds)) continue;
                    if (other.Rim.Length == 0) continue;
                    // A neighboring surface must actually cover this cut. Merely
                    // sharing the avatar or having intersecting bounds is insufficient.
                    var coversCut = false;
                    for (var c = 0; c < cut.CutVertices.Length; c++)
                    {
                        if (other.Index.Find(cut.Positions[cut.CutVertices[c]], cut.Distance) >= 0)
                        {
                            coversCut = true;
                            break;
                        }
                    }
                    if (!coversCut) continue;
                    MarkContact(cut, other, cut.Distance, other);
                    MarkContact(other, cut, cut.Distance, other);
                    ProtectDeformingContact(cut, other);
                }
            }
            for (var s = 0; s < surfaces.Count; s++)
            {
                var surface = surfaces[s];
                var hasProtected = false;
                for (var i = 0; i < surface.Protected.Length; i++)
                {
                    if (surface.Protected[i]) { hasProtected = true; break; }
                }
                if (!hasProtected) continue;
                var seeds = (bool[])surface.Protected.Clone();
                for (var i = 0; i < surface.Triangles.Length; i += 3)
                {
                    int a = surface.Triangles[i], b = surface.Triangles[i + 1], c = surface.Triangles[i + 2];
                    if (seeds[a] || seeds[b] || seeds[c])
                        surface.Protected[a] = surface.Protected[b] = surface.Protected[c] = true;
                }
            }
        }

        private static void ProtectDeformingContact(Surface cut, Surface clothing)
        {
            var clothingInfluences = clothing.Influences;
            if (clothingInfluences.Length != clothing.Positions.Length) return;
            // Discover the bending influences at actual contact with the cut.
            // Follow only those influence pairs, not every joint on the avatar.
            var pairs = new HashSet<(int, int)>();
            for (var c = 0; c < cut.CutVertices.Length; c++)
            {
                var vertex = cut.CutVertices[c];
                var triangle = clothing.Index.Find(cut.Positions[vertex], cut.Distance);
                if (triangle < 0) continue;
                for (var corner = 0; corner < 3; corner++)
                {
                    var influences = clothingInfluences[clothing.Triangles[triangle * 3 + corner]];
                    for (var a = 0; a < influences.Length; a++)
                        for (var b = a + 1; b < influences.Length; b++)
                            pairs.Add((influences[a], influences[b]));
                }
            }
            if (pairs.Count == 0) return;
            for (var vertex = 0; vertex < clothing.Positions.Length; vertex++)
            {
                if (!clothing.Used[vertex]) continue;
                var influences = clothingInfluences[vertex];
                for (var a = 0; a < influences.Length; a++)
                    for (var b = a + 1; b < influences.Length; b++)
                    {
                        if (!pairs.Contains((influences[a], influences[b]))) continue;
                        clothing.Protected[vertex] = true;
                        clothing.JointBones.Add(influences[a]);
                        clothing.JointBones.Add(influences[b]);
                    }
            }
        }

        internal static MeshSimplifierOptions ApplyResolved(MeshSimplifierOptions options, Protection protection)
        {
            options = Apply(options, protection.Mask);
            if (!options.PreserveBorderEdges || options.AllowUnsafeGeometry || protection.JointBones.Length == 0)
                return options;
            var skinning = options.SkinningProtection;
            // An enabled empty selection already means all joints. Otherwise
            // merge the automatic selection with the user's existing selection.
            if (!(skinning.PreserveJointTransitions && skinning.JointProtectionBoneIndices.Length == 0))
            {
                if (!skinning.PreserveJointTransitions) skinning.JointProtectionBoneIndices.Clear();
                foreach (var bone in protection.JointBones)
                {
                    if (skinning.JointProtectionBoneIndices.Contains(bone)) continue;
                    if (skinning.JointProtectionBoneIndices.Length == skinning.JointProtectionBoneIndices.Capacity)
                    {
                        skinning.JointProtectionBoneIndices.Clear();
                        break;
                    }
                    skinning.JointProtectionBoneIndices.Add(bone);
                }
            }
            skinning.PreserveJointTransitions = true;
            options.SkinningProtection = skinning;
            return options;
        }

        private static void MarkContact(Surface a, Surface b, float distance, Surface opening)
        {
            var distSqPad = distance * distance * 1.0001f + 1e-12f;
            for (var v = 0; v < a.Positions.Length; v++)
            {
                if (!a.Used[v]) continue;
                var pos = a.Positions[v];
                if (b.BoundsSqrDistance(pos) > distSqPad) continue;
                if (!opening.NearRim(pos)) continue;
                var tri = b.Index.Find(pos, distance);
                if (tri < 0) continue;
                a.Protected[v] = true;
                for (var k = 0; k < 3; k++) b.Protected[b.Triangles[tri * 3 + k]] = true;
            }
        }

        internal static MeshSimplifierOptions Apply(MeshSimplifierOptions options, bool[] mask)
        {
            options.CutOverlapVertexRanges.Clear();
            if (!options.PreserveBorderEdges || options.AllowUnsafeGeometry) return options;
            // If an unusually fragmented selection exceeds the job's bounded
            // metadata, widen source-index buckets conservatively. This never
            // drops protected vertices or immediately locks the whole mesh.
            for (long width = 1; width <= Math.Max(1, (long)mask.Length * 2); width *= 2)
            {
                options.CutOverlapVertexRanges.Clear();
                var start = -1; var fits = true;
                for (long bucket = 0; bucket < mask.Length; bucket += width)
                {
                    var end = (int)Math.Min(mask.Length, bucket + width);
                    var selected = false;
                    for (var i = (int)bucket; i < end; i++) selected |= mask[i];
                    if (selected && start < 0) start = (int)bucket;
                    if (!selected && start >= 0)
                    {
                        if (!options.CutOverlapVertexRanges.TryAdd(start, (int)bucket)) { fits = false; break; }
                        start = -1;
                    }
                }
                if (fits && start >= 0) fits = options.CutOverlapVertexRanges.TryAdd(start, mask.Length);
                if (fits) return options;
            }
            return options;
        }

        private static ulong[] SortedBoundaryEdges(int[] triangles)
        {
            if (triangles.Length < 3) return Array.Empty<ulong>();
            var edgeCount = (triangles.Length / 3) * 3;
            var edges = new ulong[edgeCount];
            var w = 0;
            for (var i = 0; i + 2 < triangles.Length; i += 3)
            {
                int v0 = triangles[i], v1 = triangles[i + 1], v2 = triangles[i + 2];
                edges[w++] = PackEdge(v0, v1);
                edges[w++] = PackEdge(v1, v2);
                edges[w++] = PackEdge(v2, v0);
            }
            Array.Sort(edges);
            var boundaryCount = 0;
            for (var i = 0; i < edges.Length;)
            {
                var key = edges[i];
                var j = i + 1;
                while (j < edges.Length && edges[j] == key) j++;
                if (j == i + 1) edges[boundaryCount++] = key;
                i = j;
            }
            if (boundaryCount == 0) return Array.Empty<ulong>();
            var result = new ulong[boundaryCount];
            Array.Copy(edges, result, boundaryCount);
            return result;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong PackEdge(int a, int b)
            => a < b
                ? ((ulong)(uint)a << 32) | (uint)b
                : ((ulong)(uint)b << 32) | (uint)a;

        private static void PartitionMedian(int[] order, float[] keys, int start, int count, int midOffset)
        {
            var left = start;
            var right = start + count - 1;
            var target = start + midOffset;
            while (left < right)
            {
                var pivotIndex = left + ((right - left) >> 1);
                var pivotValue = keys[order[pivotIndex]];
                (order[pivotIndex], order[right]) = (order[right], order[pivotIndex]);
                var store = left;
                for (var i = left; i < right; i++)
                {
                    if (keys[order[i]] < pivotValue)
                    {
                        (order[store], order[i]) = (order[i], order[store]);
                        store++;
                    }
                }
                (order[store], order[right]) = (order[right], order[store]);
                var eqEnd = store;
                for (var i = store + 1; i <= right; i++)
                {
                    if (keys[order[i]] == pivotValue)
                    {
                        eqEnd++;
                        (order[eqEnd], order[i]) = (order[i], order[eqEnd]);
                    }
                }
                if (target < store) right = store - 1;
                else if (target > eqEnd) left = eqEnd + 1;
                else break;
            }
        }

        private sealed class RimTree
        {
            private readonly Vector3[] positions;
            private readonly (int, int)[] edges;
            private readonly int[] order;
            private readonly Aabb[] bounds;
            private readonly float[] cx, cy, cz;
            private readonly Node? root;

            private sealed class Node { internal Aabb Bounds; internal int Start, Count; internal Node? Left, Right; }

            internal RimTree(Vector3[] positions, (int, int)[] edges)
            {
                this.positions = positions;
                this.edges = edges;
                var n = edges.Length;
                order = new int[n];
                bounds = new Aabb[n];
                cx = new float[n];
                cy = new float[n];
                cz = new float[n];
                for (var i = 0; i < n; i++)
                {
                    order[i] = i;
                    var pa = positions[edges[i].Item1];
                    var pb = positions[edges[i].Item2];
                    var b = new Aabb(pa);
                    b.Encapsulate(pb);
                    bounds[i] = b;
                    cx[i] = b.MinX + b.MaxX;
                    cy[i] = b.MinY + b.MaxY;
                    cz[i] = b.MinZ + b.MaxZ;
                }
                root = n == 0 ? null : Build(0, n);
            }

            private Node Build(int start, int count)
            {
                var b = bounds[order[start]];
                for (var i = start + 1; i < start + count; i++) b.Encapsulate(in bounds[order[i]]);
                var n = new Node { Bounds = b, Start = start, Count = count };
                if (count <= 8) return n;
                var axis = b.LongestAxis();
                var keys = axis == 0 ? cx : (axis == 1 ? cy : cz);
                var half = count / 2;
                PartitionMedian(order, keys, start, count, half);
                n.Left = Build(start, half);
                n.Right = Build(start + half, count - half);
                return n;
            }

            internal bool ContainsWithin(Vector3 point, float maxDistSq, float padSq)
                => Search(root, point, maxDistSq, padSq);

            private bool Search(Node? n, Vector3 p, float maxDistSq, float padSq)
            {
                if (n == null || n.Bounds.SqrDistance(p) > padSq) return false;
                if (n.Left != null) return Search(n.Left, p, maxDistSq, padSq) || Search(n.Right, p, maxDistSq, padSq);
                for (var i = n.Start; i < n.Start + n.Count; i++)
                {
                    var e = order[i];
                    if (bounds[e].SqrDistance(p) > padSq) continue;
                    var edge = edges[e];
                    var a = positions[edge.Item1];
                    var d = positions[edge.Item2] - a;
                    var dSq = d.sqrMagnitude;
                    var t = dSq > 0f ? Mathf.Clamp01(Vector3.Dot(p - a, d) / dSq) : 0f;
                    if ((p - a - d * t).sqrMagnitude <= maxDistSq) return true;
                }
                return false;
            }
        }

        internal sealed class Tree
        {
            private readonly Vector3[] vertices;
            private readonly int[] triangles, order;
            private readonly Aabb[] bounds;
            private readonly float[] cx, cy, cz;
            private readonly Node? root;
            private sealed class Node { internal Aabb Bounds; internal int Start, Count; internal Node? Left, Right; }

            internal Tree(Vector3[] vertices, int[] triangles)
            {
                this.vertices = vertices;
                this.triangles = triangles;
                var triCount = triangles.Length / 3;
                order = new int[triCount];
                bounds = new Aabb[triCount];
                cx = new float[triCount];
                cy = new float[triCount];
                cz = new float[triCount];
                for (var i = 0; i < triCount; i++)
                {
                    order[i] = i;
                    var b = new Aabb(vertices[triangles[3 * i]]);
                    b.Encapsulate(vertices[triangles[3 * i + 1]]);
                    b.Encapsulate(vertices[triangles[3 * i + 2]]);
                    bounds[i] = b;
                    cx[i] = b.MinX + b.MaxX;
                    cy[i] = b.MinY + b.MaxY;
                    cz[i] = b.MinZ + b.MaxZ;
                }
                root = triCount == 0 ? null : Build(0, triCount);
            }

            private Node Build(int start, int count)
            {
                var b = bounds[order[start]];
                for (var i = start + 1; i < start + count; i++) b.Encapsulate(in bounds[order[i]]);
                var n = new Node { Bounds = b, Start = start, Count = count };
                if (count <= 8) return n;
                var axis = b.LongestAxis();
                var keys = axis == 0 ? cx : (axis == 1 ? cy : cz);
                var half = count / 2;
                PartitionMedian(order, keys, start, count, half);
                n.Left = Build(start, half);
                n.Right = Build(start + half, count - half);
                return n;
            }

            internal int Find(Vector3 point, float distance)
            {
                var squared = distance * distance;
                var result = -1;
                Search(root, point, ref squared, ref result);
                return result;
            }

            internal float FindMinDistanceSq(Vector3 point, float maxDistanceSq)
            {
                if (root == null) return float.PositiveInfinity;
                var best = maxDistanceSq;
                var result = -1;
                Search(root, point, ref best, ref result);
                return result >= 0 ? best : float.PositiveInfinity;
            }

            private void Search(Node? n, Vector3 p, ref float best, ref int result)
            {
                if (n == null || n.Bounds.SqrDistance(p) > best) return;
                if (n.Left != null)
                {
                    var dLeft = n.Left.Bounds.SqrDistance(p);
                    var dRight = n.Right!.Bounds.SqrDistance(p);
                    if (dLeft <= dRight)
                    {
                        if (dLeft <= best) Search(n.Left, p, ref best, ref result);
                        if (dRight <= best) Search(n.Right, p, ref best, ref result);
                    }
                    else
                    {
                        if (dRight <= best) Search(n.Right, p, ref best, ref result);
                        if (dLeft <= best) Search(n.Left, p, ref best, ref result);
                    }
                    return;
                }
                for (var i = n.Start; i < n.Start + n.Count; i++)
                {
                    var t = order[i];
                    if (bounds[t].SqrDistance(p) > best) continue;
                    var d = (Closest(p, vertices[triangles[3 * t]], vertices[triangles[3 * t + 1]], vertices[triangles[3 * t + 2]]) - p).sqrMagnitude;
                    if (d <= best) { best = d; result = t; }
                }
            }

            private static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
            {
                var ab = b - a; var ac = c - a; var ap = p - a;
                var d1 = Vector3.Dot(ab, ap); var d2 = Vector3.Dot(ac, ap);
                if (d1 <= 0 && d2 <= 0) return a;
                var bp = p - b; var d3 = Vector3.Dot(ab, bp); var d4 = Vector3.Dot(ac, bp);
                if (d3 >= 0 && d4 <= d3) return b;
                var vc = d1 * d4 - d3 * d2;
                if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
                var cp = p - c; var d5 = Vector3.Dot(ab, cp); var d6 = Vector3.Dot(ac, cp);
                if (d6 >= 0 && d5 <= d6) return c;
                var vb = d5 * d2 - d1 * d6;
                if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
                var va = d3 * d6 - d5 * d4;
                if (va <= 0 && d4 >= d3 && d5 >= d6) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
                var sum = va + vb + vc;
                return sum > 1e-30f ? a + ab * (vb / sum) + ac * (vc / sum) : a;
            }
        }
    }
}
