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
        public override ImmutableList<RenderGroup> GetTargetGroups(ComputeContext context)
        {
            var targets = context.GetComponentsByType<MeshiaMeshSimplifier>()
                .Where(meshiaMeshSimplifier => context.ActiveAndEnabled(meshiaMeshSimplifier) &&
                    !context.Observe(meshiaMeshSimplifier.gameObject, g => g != null && RendererUtility.IsEditorOnlyInHierarchy(g)))
                .Select(meshiaMeshSimplifier => context.GetComponent<Renderer>(meshiaMeshSimplifier.gameObject))
                .Where(renderer => renderer is MeshRenderer or SkinnedMeshRenderer &&
                    RendererUtility.GetMesh(renderer) is { } m && m.GetTriangleCount() > 0)
                .ToArray();
            var groups = new List<RenderGroup>();
            foreach (var byRoot in targets.GroupBy(r => context.GetAvatarRoot(r.gameObject)))
            {
                if (byRoot.Key == null) { groups.AddRange(byRoot.Select(RenderGroup.For)); continue; }
                var renderers = context.GetComponentsInChildren<Renderer>(byRoot.Key, true)
                    .Where(r => r is MeshRenderer or SkinnedMeshRenderer &&
                        !context.Observe(r.gameObject, g => g != null && RendererUtility.IsEditorOnlyInHierarchy(g)) &&
                        RendererUtility.GetMesh(r) is { } m && m.GetTriangleCount() > 0).ToArray();
                var hasCuts = false;
                foreach (var renderer in renderers)
                {
                    var mesh = RendererUtility.GetRequiredMesh(renderer);
                    context.Observe(renderer); context.Observe(mesh);
                    if (CutMeshPreparation.HasCuts(renderer, mesh,
                        new MeshSimplificationTarget { Kind = MeshSimplificationTargetKind.FaQemTriangleCount, Value = mesh.GetTriangleCount() },
                        MeshSimplifierOptions.Default, context))
                    {
                        hasCuts = true;
                        break;
                    }
                }
                if (hasCuts) groups.Add(RenderGroup.For(renderers));
                else groups.AddRange(byRoot.Select(RenderGroup.For));
            }
            return groups.ToImmutableList();
        }

        protected override bool IncludesRenderer(ComputeContext context, RenderGroup group, Renderer original)
        {
            if (original == null || context.Observe(original.gameObject, g => g != null && RendererUtility.IsEditorOnlyInHierarchy(g)))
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
