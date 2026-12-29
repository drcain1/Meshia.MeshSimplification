#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace MeshiaKai.MeshSimplification
{
    internal readonly struct MeshContentFingerprint : IEquatable<MeshContentFingerprint>
    {
        internal readonly ulong H1;
        internal readonly ulong H2;

        internal MeshContentFingerprint(ulong h1, ulong h2)
        {
            H1 = h1;
            H2 = h2;
        }

        public bool Equals(MeshContentFingerprint other) => H1 == other.H1 && H2 == other.H2;
        public override bool Equals(object? obj) => obj is MeshContentFingerprint other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(H1, H2);
        public static bool operator ==(MeshContentFingerprint left, MeshContentFingerprint right) => left.Equals(right);
        public static bool operator !=(MeshContentFingerprint left, MeshContentFingerprint right) => !left.Equals(right);

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private unsafe struct HashMeshDataJob : IJob
        {
            [ReadOnly] public Mesh.MeshData Mesh;
            public bool HasSourceBlendShapes;
            [ReadOnly] public NativeArray<byte> BonesPerVertex;
            [ReadOnly] public NativeArray<BoneWeight1> BoneWeights;
            [WriteOnly] public NativeReference<MeshContentFingerprint> Result;

            public void Execute()
            {
                var h1 = 14695981039346656037UL;
                var h2 = 0x9E3779B97F4A7C15UL;

                MixUInt64(ref h1, ref h2, (ulong)(uint)Mesh.vertexCount);
                MixUInt64(ref h1, ref h2, (ulong)(uint)Mesh.subMeshCount);
                MixUInt64(ref h1, ref h2, (ulong)(uint)Mesh.indexFormat);
                MixUInt64(ref h1, ref h2, HasSourceBlendShapes ? 1UL : 0UL);

                uint usedStreams = 0;
                for (var attr = VertexAttribute.Position; attr <= VertexAttribute.BlendIndices; attr++)
                {
                    if (!Mesh.HasVertexAttribute(attr)) continue;
                    var stream = Mesh.GetVertexAttributeStream(attr);
                    var descriptor = ((ulong)(uint)attr)
                        | ((ulong)(uint)Mesh.GetVertexAttributeFormat(attr) << 8)
                        | ((ulong)(uint)Mesh.GetVertexAttributeDimension(attr) << 16)
                        | ((ulong)(uint)stream << 24)
                        | ((ulong)(uint)Mesh.GetVertexAttributeOffset(attr) << 32)
                        | ((ulong)(uint)Mesh.GetVertexBufferStride(stream) << 48);
                    MixUInt64(ref h1, ref h2, descriptor);
                    if ((uint)stream < 32u) usedStreams |= 1u << stream;
                }

                for (var stream = 0; stream < 32; stream++)
                {
                    if ((usedStreams & (1u << stream)) == 0) continue;
                    var data = Mesh.GetVertexData<byte>(stream);
                    MixUInt64(ref h1, ref h2, (ulong)(uint)stream | ((ulong)(uint)data.Length << 32));
                    if (data.Length > 0)
                        HashBytes(ref h1, ref h2, (byte*)data.GetUnsafeReadOnlyPtr(), data.Length);
                }

                var subMeshCount = Mesh.subMeshCount;
                for (var s = 0; s < subMeshCount; s++)
                {
                    var desc = Mesh.GetSubMesh(s);
                    MixUInt64(ref h1, ref h2, ((ulong)(uint)desc.topology) | ((ulong)(uint)desc.indexStart << 32));
                    MixUInt64(ref h1, ref h2, ((ulong)(uint)desc.indexCount) | ((ulong)(uint)desc.baseVertex << 32));
                    MixUInt64(ref h1, ref h2, ((ulong)(uint)desc.firstVertex) | ((ulong)(uint)desc.vertexCount << 32));
                }

                if (Mesh.indexFormat == IndexFormat.UInt16)
                {
                    var indices = Mesh.GetIndexData<ushort>();
                    MixUInt64(ref h1, ref h2, (ulong)(uint)indices.Length);
                    if (indices.Length > 0)
                        HashBytes(ref h1, ref h2, (byte*)indices.GetUnsafeReadOnlyPtr(), indices.Length * sizeof(ushort));
                }
                else
                {
                    var indices = Mesh.GetIndexData<uint>();
                    MixUInt64(ref h1, ref h2, (ulong)(uint)indices.Length);
                    if (indices.Length > 0)
                        HashBytes(ref h1, ref h2, (byte*)indices.GetUnsafeReadOnlyPtr(), indices.Length * sizeof(uint));
                }

                MixUInt64(ref h1, ref h2, (ulong)(uint)BonesPerVertex.Length);
                if (BonesPerVertex.Length > 0)
                    HashBytes(ref h1, ref h2, (byte*)BonesPerVertex.GetUnsafeReadOnlyPtr(), BonesPerVertex.Length);

                MixUInt64(ref h1, ref h2, (ulong)(uint)BoneWeights.Length);
                if (BoneWeights.Length > 0)
                    HashBytes(ref h1, ref h2, (byte*)BoneWeights.GetUnsafeReadOnlyPtr(), BoneWeights.Length * UnsafeUtility.SizeOf<BoneWeight1>());

                Result.Value = new MeshContentFingerprint(FinalizeHash(h1), FinalizeHash(h2));
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static void MixUInt64(ref ulong h1, ref ulong h2, ulong value)
            {
                unchecked
                {
                    // Propagate high bits (including bit 63) into low bits on every word so
                    // sign-bit flips across pairs of float/uint64 components cannot cancel.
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

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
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

            private static void HashBytes(ref ulong h1, ref ulong h2, byte* ptr, int byteLength)
            {
                var i = 0;
                var end8 = byteLength & ~7;
                for (; i < end8; i += 8)
                {
                    MixUInt64(ref h1, ref h2, *(ulong*)(ptr + i));
                }
                if (i < byteLength)
                {
                    ulong tail = 0;
                    var shift = 0;
                    for (; i < byteLength; i++)
                    {
                        tail |= (ulong)ptr[i] << shift;
                        shift += 8;
                    }
                    MixUInt64(ref h1, ref h2, tail);
                }
            }
        }

        internal static MeshContentFingerprint Compute(Mesh source, bool useMeshUtility = false)
        {
            using var data = MeshDataHelpers.AcquireReadOnlyMeshData(source, useMeshUtility);
            using var bonesPerVertex = source.GetBonesPerVertex();
            using var boneWeights = source.GetAllBoneWeights();
            using var result = new NativeReference<MeshContentFingerprint>(Allocator.TempJob);
            new HashMeshDataJob
            {
                Mesh = data[0],
                HasSourceBlendShapes = source.blendShapeCount > 0,
                BonesPerVertex = bonesPerVertex,
                BoneWeights = boneWeights,
                Result = result,
            }.Run();
            return result.Value;
        }

        internal static MeshContentFingerprint[] ComputeBatch(IReadOnlyList<Mesh> sources, Mesh.MeshDataArray meshDataArray)
        {
            var count = sources.Count;
            if (count == 0) return Array.Empty<MeshContentFingerprint>();
            var bonesPerVertexList = new NativeArray<byte>[count];
            var boneWeightsList = new NativeArray<BoneWeight1>[count];
            var results = new NativeReference<MeshContentFingerprint>[count];
            var handles = new NativeArray<JobHandle>(count, Allocator.Temp);
            var scheduled = 0;
            try
            {
                for (var i = 0; i < count; i++)
                {
                    bonesPerVertexList[i] = sources[i].GetBonesPerVertex();
                    boneWeightsList[i] = sources[i].GetAllBoneWeights();
                    results[i] = new NativeReference<MeshContentFingerprint>(Allocator.TempJob);
                    handles[i] = new HashMeshDataJob
                    {
                        Mesh = meshDataArray[i],
                        HasSourceBlendShapes = sources[i].blendShapeCount > 0,
                        BonesPerVertex = bonesPerVertexList[i],
                        BoneWeights = boneWeightsList[i],
                        Result = results[i],
                    }.Schedule();
                    scheduled = i + 1;
                }
                JobHandle.ScheduleBatchedJobs();
                JobHandle.CombineDependencies(handles).Complete();
                var output = new MeshContentFingerprint[count];
                for (var i = 0; i < count; i++) output[i] = results[i].Value;
                return output;
            }
            finally
            {
                if (scheduled > 0)
                    JobHandle.CombineDependencies(handles.GetSubArray(0, scheduled)).Complete();
                handles.Dispose();
                for (var i = 0; i < count; i++)
                {
                    if (results[i].IsCreated) results[i].Dispose();
                    if (bonesPerVertexList[i].IsCreated) bonesPerVertexList[i].Dispose();
                    if (boneWeightsList[i].IsCreated) boneWeightsList[i].Dispose();
                }
            }
        }

        /// <summary>
        /// Extends a geometry fingerprint with bounds, bindposes, and blendshape deltas so an output mesh
        /// can be cloned safely without rerunning replay or simplification when the target is unchanged.
        /// </summary>
        internal static MeshContentFingerprint ComputeFullOutputFingerprint(Mesh source, MeshContentFingerprint geometry)
        {
            var h1 = geometry.H1;
            var h2 = geometry.H2;

            static void Mix(ref ulong a, ref ulong b, ulong value)
            {
                unchecked
                {
                    a = (a ^ value) * 1099511628211UL;
                    b = (b * 6364136223846793005UL) ^ (value + 0x9E3779B97F4A7C15UL);
                }
            }
            static void MixFloat(ref ulong a, ref ulong b, float value)
                => Mix(ref a, ref b, math.asuint(value));
            static void MixVector3(ref ulong a, ref ulong b, Vector3 v)
            {
                MixFloat(ref a, ref b, v.x);
                MixFloat(ref a, ref b, v.y);
                MixFloat(ref a, ref b, v.z);
            }

            var bounds = source.bounds;
            MixVector3(ref h1, ref h2, bounds.center);
            MixVector3(ref h1, ref h2, bounds.size);

            var bindposes = source.bindposes;
            Mix(ref h1, ref h2, (ulong)(uint)bindposes.Length);
            for (var i = 0; i < bindposes.Length; i++)
            {
                var m = bindposes[i];
                for (var k = 0; k < 16; k++) MixFloat(ref h1, ref h2, m[k]);
            }

            var shapeCount = source.blendShapeCount;
            Mix(ref h1, ref h2, (ulong)(uint)shapeCount);
            if (shapeCount > 0)
            {
                var vertexCount = source.vertexCount;
                GetBlendShapeScratchBuffers(vertexCount, out var dv, out var dn, out var dt);
                for (var s = 0; s < shapeCount; s++)
                {
                    var name = source.GetBlendShapeName(s);
                    Mix(ref h1, ref h2, (ulong)(uint)name.Length);
                    for (var c = 0; c < name.Length; c++) Mix(ref h1, ref h2, name[c]);
                    var frameCount = source.GetBlendShapeFrameCount(s);
                    Mix(ref h1, ref h2, (ulong)(uint)frameCount);
                    for (var f = 0; f < frameCount; f++)
                    {
                        MixFloat(ref h1, ref h2, source.GetBlendShapeFrameWeight(s, f));
                        source.GetBlendShapeFrameVertices(s, f, dv, dn, dt);
                        for (var v = 0; v < vertexCount; v++)
                        {
                            MixVector3(ref h1, ref h2, dv[v]);
                            MixVector3(ref h1, ref h2, dn[v]);
                            MixVector3(ref h1, ref h2, dt[v]);
                        }
                    }
                }
            }
            return new MeshContentFingerprint(h1, h2);
        }

        [ThreadStatic] private static Vector3[]? scratchDeltaVertices;
        [ThreadStatic] private static Vector3[]? scratchDeltaNormals;
        [ThreadStatic] private static Vector3[]? scratchDeltaTangents;

        private static void GetBlendShapeScratchBuffers(int vertexCount, out Vector3[] dv, out Vector3[] dn, out Vector3[] dt)
        {
            if (scratchDeltaVertices != null && scratchDeltaVertices.Length == vertexCount &&
                scratchDeltaNormals != null && scratchDeltaNormals.Length == vertexCount &&
                scratchDeltaTangents != null && scratchDeltaTangents.Length == vertexCount)
            {
                dv = scratchDeltaVertices;
                dn = scratchDeltaNormals;
                dt = scratchDeltaTangents;
                return;
            }
            dv = scratchDeltaVertices = new Vector3[vertexCount];
            dn = scratchDeltaNormals = new Vector3[vertexCount];
            dt = scratchDeltaTangents = new Vector3[vertexCount];
        }
    }

    internal sealed class FaQemReplayCache
    {
        internal sealed class Entry
        {
            internal readonly FaQemReplayStep[] Steps;
            internal readonly FaQemCountProfile Counts;
            internal readonly int EstimatedBytes;

            internal Entry(FaQemReplayStep[] steps, FaQemCountProfile counts, int keyBytes = 0)
            {
                Steps = steps;
                Counts = counts;
                EstimatedBytes = steps.Length * 32 + counts.Count * 4 + keyBytes + 128;
            }
        }

        internal sealed class Key : IEquatable<Key>
        {
            internal readonly MeshContentFingerprint MeshHash;
            internal readonly MeshSimplifierOptions Options;
            private readonly int preserveHash;
            private readonly uint[]? preserveWords;
            private readonly ProtectedVertexSelection? protection;
            private readonly FaQemInputs? faQemInputs;
            private readonly BlendShapeDeformationKey blendShapeDeformationKey;
            private readonly ulong activeBlendShapeDeltaHash;
            private readonly int cachedHash;

            internal Key(
                MeshContentFingerprint meshHash,
                in MeshSimplifierOptions options,
                BitArray? preserveBones,
                ProtectedVertexSelection? protection,
                FaQemInputs? faQemInputs = null,
                ulong activeBlendShapeDeltaHash = 0UL)
            {
                MeshHash = meshHash;
                Options = options;
                this.protection = protection;
                var normalized = FaQemInputs.Normalize(faQemInputs);
                blendShapeDeformationKey = normalized?.BlendShapeDeformation != null
                    ? normalized.BlendShapeDeformation.CacheKey
                    : default;
                // Keep only the 48-byte content key rather than pinning multi-megabyte CSR
                // blendshape arrays inside the replay LRU cache.
                this.faQemInputs = normalized?.WithoutBlendShapeDeformationForCacheKey();
                this.activeBlendShapeDeltaHash = activeBlendShapeDeltaHash;

                // PreserveBorderEdgesBoneIndices is never read when PreserveBorderEdges or
                // AllowUnsafeGeometry is true, and otherwise only IsSet(bone) is tested
                // (so trailing false bits from appended clothing/merged bones are identical).
                if (options.PreserveBorderEdges || options.AllowUnsafeGeometry ||
                    preserveBones == null || preserveBones.Length == 0)
                {
                    preserveHash = 0;
                    preserveWords = null;
                }
                else
                {
                    var highestSet = -1;
                    for (var i = preserveBones.Length - 1; i >= 0; i--)
                    {
                        if (preserveBones[i]) { highestSet = i; break; }
                    }
                    if (highestSet < 0)
                    {
                        preserveHash = 0;
                        preserveWords = null;
                    }
                    else
                    {
                        var wordCount = (highestSet >> 5) + 1;
                        var words = new uint[wordCount];
                        for (var i = 0; i <= highestSet; i++)
                        {
                            if (preserveBones[i]) words[i >> 5] |= 1u << (i & 31);
                        }
                        unchecked
                        {
                            var h = wordCount;
                            for (var i = 0; i < words.Length; i++) h = h * 31 + (int)words[i];
                            preserveHash = h;
                        }
                        preserveWords = words;
                    }
                }

                cachedHash = HashCode.Combine(meshHash, options, preserveHash, protection, this.faQemInputs, blendShapeDeformationKey, this.activeBlendShapeDeltaHash);
            }

            internal int EstimatedBytes =>
                208 +
                (preserveWords != null ? preserveWords.Length * sizeof(uint) : 0) +
                (protection != null ? protection.Length * sizeof(bool) + 48 : 0) +
                (faQemInputs?.EstimatedBytes ?? 0);

            public bool Equals(Key? other)
            {
                if (ReferenceEquals(this, other)) return true;
                if (other == null ||
                    cachedHash != other.cachedHash ||
                    MeshHash != other.MeshHash ||
                    preserveHash != other.preserveHash ||
                    blendShapeDeformationKey != other.blendShapeDeformationKey ||
                    activeBlendShapeDeltaHash != other.activeBlendShapeDeltaHash ||
                    !Options.Equals(other.Options) ||
                    !Equals(protection, other.protection) ||
                    !Equals(faQemInputs, other.faQemInputs))
                {
                    return false;
                }
                if (preserveWords == null && other.preserveWords == null) return true;
                if (preserveWords == null || other.preserveWords == null || preserveWords.Length != other.preserveWords.Length) return false;
                for (var i = 0; i < preserveWords.Length; i++)
                {
                    if (preserveWords[i] != other.preserveWords[i]) return false;
                }
                return true;
            }

            public override bool Equals(object? obj) => obj is Key other && Equals(other);
            public override int GetHashCode() => cachedHash;
        }

        private const int MaxEntries = 64;
        private const int MaxBytes = 32 * 1024 * 1024;

        private static readonly object Gate = new();
        private static readonly Dictionary<Key, LinkedListNode<(Key Key, Entry Value)>> Map = new();
        private static readonly LinkedList<(Key Key, Entry Value)> Lru = new();
        private static long s_totalBytes;

        internal static bool TryGet(Key key, out Entry entry)
        {
            lock (Gate)
            {
                if (Map.TryGetValue(key, out var node))
                {
                    if (node != Lru.First)
                    {
                        Lru.Remove(node);
                        Lru.AddFirst(node);
                    }
                    entry = node.Value.Value;
                    return true;
                }
            }
            entry = null!;
            return false;
        }

        internal static void Store(Key key, FaQemReplayStep[] steps, FaQemCountProfile counts)
        {
            var entry = new Entry(steps, counts, key.EstimatedBytes);
            if (entry.EstimatedBytes > MaxBytes) return;
            lock (Gate)
            {
                if (Map.TryGetValue(key, out var existing))
                {
                    s_totalBytes -= existing.Value.Value.EstimatedBytes;
                    Lru.Remove(existing);
                    Map.Remove(key);
                }

                var node = new LinkedListNode<(Key Key, Entry Value)>((key, entry));
                Lru.AddFirst(node);
                Map[key] = node;
                s_totalBytes += entry.EstimatedBytes;

                while (Map.Count > MaxEntries || s_totalBytes > MaxBytes)
                {
                    var last = Lru.Last;
                    if (last == null) break;
                    Lru.RemoveLast();
                    Map.Remove(last.Value.Key);
                    s_totalBytes -= last.Value.Value.EstimatedBytes;
                }
            }
        }

        internal static void Clear()
        {
            lock (Gate)
            {
                Map.Clear();
                Lru.Clear();
                s_totalBytes = 0;
            }
        }

        internal static int EntryCount
        {
            get { lock (Gate) return Map.Count; }
        }
    }
}
