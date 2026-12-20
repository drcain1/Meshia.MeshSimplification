#nullable enable
#if ENABLE_AAO_CUT_PREPARATION
using System.Collections.Generic;
using System.Linq;
using Anatawa12.AvatarOptimizer;
using Anatawa12.AvatarOptimizer.API;
using nadena.dev.ndmf.preview;
using UnityEditor;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor.Aao
{
    internal static class AaoCutPreparation
    {
        [InitializeOnLoadMethod]
        private static void Register() => CutMeshPreparation.Register(Prepare, HasCuts);

        private static bool TryCreatePredictor(Renderer renderer, Mesh input, ComputeContext? context,
            out GameObject? scratch, out SkinnedMeshRenderer? copy)
        {
            scratch = null;
            copy = null;
            if (renderer is not SkinnedMeshRenderer || input == null) return false;
            IEnumerable<RemoveMeshByBlendShape> components = context != null
                ? context.GetComponents<RemoveMeshByBlendShape>(renderer.gameObject)
                : renderer.GetComponents<RemoveMeshByBlendShape>();
            if (!components.Any()) return false;

            // Query AAO against the exact upstream mesh. Never swap a live
            // renderer's mesh or assume preview indices match the authored mesh.
            scratch = new GameObject("Meshia cut prediction") { hideFlags = HideFlags.HideAndDontSave };
            scratch.SetActive(false);
            copy = scratch.AddComponent<SkinnedMeshRenderer>();
            copy.sharedMesh = input;
            var supported = false;
            foreach (var component in components)
            {
                context?.Observe(component);
                var settings = scratch.AddComponent<RemoveMeshByBlendShape>();
                EditorUtility.CopySerialized(component, settings);
                settings.Initialize(1);
                // Inverted selections are not closed under interpolating deltas.
                // Leave them to AAO until they have their own validated integration.
                if (settings.InvertSelection)
                    Object.DestroyImmediate(settings);
                else supported = true;
            }
            if (supported) return true;
            Object.DestroyImmediate(scratch);
            scratch = null;
            copy = null;
            return false;
        }

        internal static bool HasCuts(Renderer renderer, Mesh input, ComputeContext? context)
        {
            GameObject? scratch = null;
            try
            {
                if (!TryCreatePredictor(renderer, input, context, out scratch, out var copy)) return false;
                using var provider = MeshRemovalProvider.GetForRenderer(copy!);
                if (provider == null) return false;
                var triangle = new int[3];
                for (var submesh = 0; submesh < input.subMeshCount; submesh++)
                {
                    if (input.GetTopology(submesh) != MeshTopology.Triangles) continue;
                    var indices = MeshDataHelpers.ReadSubMeshIndicesEditor(input, submesh);
                    for (var i = 0; i + 2 < indices.Length; i += 3)
                    {
                        triangle[0] = indices[i];
                        triangle[1] = indices[i + 1];
                        triangle[2] = indices[i + 2];
                        if (provider.WillRemovePrimitive(MeshTopology.Triangles, submesh, triangle))
                            return true;
                    }
                }
                return false;
            }
            finally
            {
                if (scratch != null) Object.DestroyImmediate(scratch);
            }
        }

        internal static Mesh? Prepare(Renderer renderer, Mesh input, ComputeContext? context)
        {
            GameObject? scratch = null;
            Mesh? result = null;
            try
            {
                if (!TryCreatePredictor(renderer, input, context, out scratch, out var copy)) return null;
                // Dispose the predictor before changing any mesh data, as AAO requires.
                var kept = new Dictionary<int, (List<int> indices, int baseVertex)>();
                using (var provider = MeshRemovalProvider.GetForRenderer(copy!))
                {
                    if (provider == null) return null;
                    var triangle = new int[3];
                    for (var submesh = 0; submesh < input.subMeshCount; submesh++)
                    {
                        if (input.GetTopology(submesh) != MeshTopology.Triangles) continue;
                        var baseVertex = (int)input.GetBaseVertex(submesh);
                        var rawIndices = MeshDataHelpers.ReadSubMeshIndicesEditor(input, submesh, false);
                        var remaining = new List<int>(rawIndices.Length);
                        for (var i = 0; i + 2 < rawIndices.Length; i += 3)
                        {
                            var r0 = rawIndices[i];
                            var r1 = rawIndices[i + 1];
                            var r2 = rawIndices[i + 2];
                            triangle[0] = r0 + baseVertex;
                            triangle[1] = r1 + baseVertex;
                            triangle[2] = r2 + baseVertex;
                            if (provider.WillRemovePrimitive(MeshTopology.Triangles, submesh, triangle)) continue;
                            remaining.Add(r0);
                            remaining.Add(r1);
                            remaining.Add(r2);
                        }
                        if (remaining.Count != rawIndices.Length) kept.Add(submesh, (remaining, baseVertex));
                    }
                }
                if (kept.Count == 0) return null;
                result = Object.Instantiate(input);
                result.hideFlags = HideFlags.HideAndDontSave;
                // Retain vertex indices, every attribute, blendshape frame, and slot.
                foreach (var pair in kept) result.SetTriangles(pair.Value.indices, pair.Key, false, pair.Value.baseVertex);
                return result;
            }
            catch
            {
                if (result != null) Object.DestroyImmediate(result);
                throw;
            }
            finally
            {
                if (scratch != null) Object.DestroyImmediate(scratch);
            }
        }
    }
}
#endif
