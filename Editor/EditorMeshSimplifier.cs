#nullable enable
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Editor
{
    /// <summary>
    /// Editor-only entry points for simplifying meshes, including assets imported with Read/Write Disabled
    /// via <see cref="UnityEditor.MeshUtility.AcquireReadOnlyMeshData(Mesh)"/>.
    /// </summary>
    public static class EditorMeshSimplifier
    {
        /// <summary>Simplifies a mesh in the Unity Editor, including non-Read/Write meshes.</summary>
        public static void Simplify(Mesh mesh, MeshSimplificationTarget target, MeshSimplifierOptions options, Mesh destination)
            => MeshSimplifier.SimplifyWithReportInternal(mesh, target, options, null, destination, null, useMeshUtility: true);

        /// <summary>Simplifies a mesh in the Unity Editor with per-bone border preservation and optional vertex protection.</summary>
        public static void Simplify(
            Mesh mesh,
            MeshSimplificationTarget target,
            MeshSimplifierOptions options,
            BitArray? preserveBorderEdgesBoneIndices,
            Mesh destination,
            ProtectedVertexSelection? protection = null)
            => MeshSimplifier.SimplifyWithReportInternal(mesh, target, options, preserveBorderEdgesBoneIndices, destination, protection, useMeshUtility: true);

        /// <summary>Simplifies a mesh in the Unity Editor and returns a diagnostic report.</summary>
        public static MeshSimplificationReport SimplifyWithReport(
            Mesh mesh,
            MeshSimplificationTarget target,
            MeshSimplifierOptions options,
            Mesh destination,
            BitArray? preserveBorderEdgesBoneIndices = null,
            ProtectedVertexSelection? protection = null)
            => MeshSimplifier.SimplifyWithReportInternal(mesh, target, options, preserveBorderEdgesBoneIndices, destination, protection, useMeshUtility: true);

        /// <summary>Simplifies a mesh in the Unity Editor and returns its FA-QEM collapse history.</summary>
        public static FaQemHistory SimplifyWithHistory(
            Mesh mesh,
            MeshSimplificationTarget target,
            MeshSimplifierOptions options,
            Mesh destination,
            BitArray? preserveBorderEdgesBoneIndices = null,
            ProtectedVertexSelection? protection = null)
            => MeshSimplifier.SimplifyWithHistoryInternal(mesh, target, options, preserveBorderEdgesBoneIndices, destination, protection, useMeshUtility: true);

        /// <summary>Asynchronously simplifies a mesh in the Unity Editor, including non-Read/Write meshes.</summary>
        public static Task SimplifyAsync(
            Mesh mesh,
            MeshSimplificationTarget target,
            MeshSimplifierOptions options,
            Mesh destination,
            BitArray? preserveBorderEdgesBoneIndices = null,
            ProtectedVertexSelection? protection = null,
            CancellationToken cancellationToken = default)
            => MeshSimplifier.SimplifyAsyncInternal(mesh, target, options, preserveBorderEdgesBoneIndices, destination, protection, useMeshUtility: true, cancellationToken);

        /// <summary>Simplifies a batch of meshes in parallel in the Unity Editor, including non-Read/Write meshes.</summary>
        public static void SimplifyBatch(
            IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, Mesh Destination)> parameters)
            => MeshSimplifier.SimplifyBatchInternal(
                parameters.Select(p => (p.Mesh, p.Target, p.Options, (BitArray?)null, p.Destination)).ToList(),
                null,
                null,
                useMeshUtility: true);

        /// <summary>Simplifies a batch of meshes in parallel in the Unity Editor with optional count profiles and vertex protection.</summary>
        public static void SimplifyBatch(
            IReadOnlyList<(Mesh Mesh, MeshSimplificationTarget Target, MeshSimplifierOptions Options, BitArray? PreserveBorderEdgesBoneIndices, Mesh Destination)> parameters,
            IList<FaQemCountProfile?>? countProfiles = null,
            IReadOnlyList<ProtectedVertexSelection?>? protections = null)
            => MeshSimplifier.SimplifyBatchInternal(parameters, countProfiles, protections, useMeshUtility: true);

        /// <summary>Measures an FA-QEM count profile in the Unity Editor, including non-Read/Write meshes.</summary>
        public static FaQemCountProfile MeasureFaQemCounts(
            Mesh source,
            int minimumTarget,
            MeshSimplifierOptions options,
            BitArray? preserveBones = null,
            ProtectedVertexSelection? protection = null)
            => MeshSimplifier.MeasureFaQemCounts(source, minimumTarget, options, preserveBones, protection, useMeshUtility: true);

        /// <summary>Asynchronously measures an FA-QEM count profile in the Unity Editor, including non-Read/Write meshes.</summary>
        public static Task<FaQemCountProfile> MeasureFaQemCountsAsync(
            Mesh source,
            int minimumTarget,
            MeshSimplifierOptions options,
            BitArray? preserveBones = null,
            ProtectedVertexSelection? protection = null,
            CancellationToken cancellationToken = default)
            => MeshSimplifier.MeasureFaQemCountsAsync(source, minimumTarget, options, preserveBones, protection, useMeshUtility: true, cancellationToken);
    }
}
