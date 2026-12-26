#nullable enable

using System;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf
{
    public class RendererUtility
    {
        public static Mesh GetRequiredMesh(Renderer renderer) => GetMesh(renderer) ?? throw new ArgumentException("The associated renderer does not have mesh.");
        public static Mesh? GetMesh(Renderer renderer)
        {
            switch (renderer)
            {
                case MeshRenderer meshRenderer:
                    {
                        if (meshRenderer.TryGetComponent<MeshFilter>(out var meshFilter))
                        {
                            var mesh = meshFilter.sharedMesh;
                            if (mesh == null) return null;
                            return mesh;
                        }
                        else
                        {
                            return null;
                        }
                    }
                case SkinnedMeshRenderer skinnedMeshRenderer:
                    {
                        var mesh = skinnedMeshRenderer.sharedMesh;
                        if (mesh == null) return null;
                        return mesh;
                    }
                default:
                    throw new ArgumentException($"Unsupported type of renderer: {renderer.GetType()}");
            }
        }
        
        public static void SetMesh(Renderer renderer, Mesh mesh)
        {
            switch (renderer)
            {
                case MeshRenderer meshrenderer:
                    var meshfilter = meshrenderer.GetComponent<MeshFilter>();
                    if (meshfilter == null) throw new ArgumentException($"The associated renderer was {nameof(MeshRenderer)}, but it has no {nameof(MeshFilter)}.");
                    meshfilter.sharedMesh = mesh;
                    break;
                case SkinnedMeshRenderer skinnedMeshRenderer:
                    skinnedMeshRenderer.sharedMesh = mesh;
                    break;
                default:
                    throw new ArgumentException($"Unsupported type of renderer: {renderer.GetType()}");
            }
        }

        public static bool IsEditorOnlyInHierarchy(GameObject? gameObject)
        {
            if (gameObject == null) return false;
            var current = gameObject.transform;
            while (current != null)
            {
                if (current.CompareTag("EditorOnly"))
                {
                    return true;
                }
                current = current.parent;
            }
            return false;
        }

        /// <summary>
        /// Returns true when <paramref name="obj"/> and every ancestor strictly below <paramref name="root"/>
        /// are locally active (<c>activeSelf</c>), ignoring whether <paramref name="root"/> itself is active.
        /// Mirrors VRChat / NDMF build clones where the avatar root is activated before build.
        /// </summary>
        public static bool IsActiveRelativeToRoot(GameObject? obj, GameObject? root)
        {
            if (obj == null) return false;
            if (root == null) return obj.activeInHierarchy;
            var current = obj.transform;
            var rootTransform = root.transform;
            while (current != null && current != rootTransform)
            {
                if (!current.gameObject.activeSelf) return false;
                current = current.parent;
            }
            return current == rootTransform || obj.activeInHierarchy;
        }
    }
}