#nullable enable

using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using nadena.dev.ndmf.preview;
using UnityEngine;

namespace MeshiaKai.MeshSimplification.Ndmf.Editor.Preview
{
    internal class MeshiaMeshSimplifierPreview : MeshiaMeshSimplifierPreviewBase<MeshiaMeshSimplifierPreview>
    {
        private static bool IsEditorOnlyObserved(ComputeContext context, GameObject? obj)
        {
            if (obj == null) return false;
            var isEditorOnly = false;
            for (var t = obj.transform; t != null; t = t.parent)
            {
                if (context.Observe(t.gameObject, g => g != null && g.CompareTag("EditorOnly")))
                    isEditorOnly = true;
            }
            return isEditorOnly;
        }

        private static bool ObserveAndHasTriangles(ComputeContext context, Renderer? renderer)
        {
            if (renderer == null || renderer is not (MeshRenderer or SkinnedMeshRenderer)) return false;
            // Observe mesh assignment before filtering so an empty renderer that later receives a mesh invalidates group discovery.
            context.Observe(renderer);
            if (renderer is MeshRenderer)
            {
                var mf = context.GetComponent<MeshFilter>(renderer.gameObject);
                if (mf != null) context.Observe(mf);
            }
            var mesh = RendererUtility.GetMesh(renderer);
            if (mesh == null) return false;
            context.Observe(mesh);
            return mesh.GetTriangleCount() > 0;
        }

        public override ImmutableList<RenderGroup> GetTargetGroups(ComputeContext context)
        {
            var targets = context.GetComponentsByType<MeshiaMeshSimplifier>()
                .Where(meshiaMeshSimplifier => context.ActiveAndEnabled(meshiaMeshSimplifier) &&
                    !IsEditorOnlyObserved(context, meshiaMeshSimplifier.gameObject))
                .Select(meshiaMeshSimplifier => context.GetComponent<Renderer>(meshiaMeshSimplifier.gameObject))
                .Where(renderer => ObserveAndHasTriangles(context, renderer))
                .ToArray();
            var groups = new List<RenderGroup>();
            foreach (var byRoot in targets.GroupBy(r => context.GetAvatarRoot(r.gameObject)))
            {
                if (byRoot.Key == null) { groups.AddRange(byRoot.Select(RenderGroup.For)); continue; }
                var candidateRenderers = context.GetComponentsInChildren<Renderer>(byRoot.Key, true);
                var rendererList = new List<Renderer>(candidateRenderers.Length);
                foreach (var r in candidateRenderers)
                {
                    if (r == null || r is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                    if (IsEditorOnlyObserved(context, r.gameObject)) continue;
                    if (ObserveAndHasTriangles(context, r)) rendererList.Add(r);
                }
                var renderers = rendererList.ToArray();
                var hasHairStrands = byRoot.Any(r =>
                {
                    var s = context.GetComponent<MeshiaMeshSimplifier>(r.gameObject);
                    return s != null && context.Observe(s, c => c != null &&
                        c.target.Kind == MeshSimplificationTargetKind.FaQemTriangleCount &&
                        !c.options.AllowUnsafeGeometry &&
                        c.options.FaQem.Effective.PreserveHairStrands);
                });
                var hasCuts = false;
                foreach (var renderer in renderers)
                {
                    var mesh = RendererUtility.GetRequiredMesh(renderer);
                    if (!hasCuts && CutMeshPreparation.HasCuts(renderer, mesh,
                        new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = mesh.GetTriangleCount() },
                        MeshSimplifierOptions.Default, context))
                    {
                        hasCuts = true;
                    }
                }
                if (hasCuts || hasHairStrands) groups.Add(RenderGroup.For(renderers));
                else groups.AddRange(byRoot.Select(RenderGroup.For));
            }
            return groups.ToImmutableList();
        }

        protected override bool IncludesRenderer(ComputeContext context, RenderGroup group, Renderer original)
        {
            if (original == null || IsEditorOnlyObserved(context, original.gameObject))
                return false;
            var component = context.GetComponent<MeshiaMeshSimplifier>(original.gameObject);
            return component != null && context.ActiveAndEnabled(component);
        }

        protected override IReadOnlyList<DecimationMask>? QueryMasks(ComputeContext context, RenderGroup group, Renderer original)
        {
            var component = original != null ? context.GetComponent<MeshiaMeshSimplifier>(original.gameObject) : null;
            if (component == null) return null;
            context.Observe(component, c => c != null ? DecimationMasks.Configuration(c.ProtectedAreas) : "");
            return component.ProtectedAreas;
        }

        protected override (MeshSimplificationTarget, MeshSimplifierOptions, BitArray?) QueryTarget(ComputeContext context, RenderGroup group, Renderer original, Renderer proxy)
        {
            var ndmfMeshSimplifier = original.GetComponent<MeshiaMeshSimplifier>();
            var target = context.Observe(ndmfMeshSimplifier, s => s != null ? s.target : default, (x, y) => x == y);
            var options = context.Observe(ndmfMeshSimplifier, s => s != null ? s.options : MeshSimplifierOptions.Default, (x, y) => x == y);
            return (target, options, null);
        }
    }
}
