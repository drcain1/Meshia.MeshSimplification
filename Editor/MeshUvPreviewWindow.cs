#nullable enable
using System;
using System.Collections.Generic;
using UnityEditor;
using MeshiaKai.MeshSimplification.Editor.Localization;
using static MeshiaKai.MeshSimplification.Editor.Localization.LocalizationProvider;
using UnityEngine;
using UnityEngine.Rendering;

namespace MeshiaKai.MeshSimplification.Editor
{
    /// <summary>
    /// Displays mesh UV channels and compares source and simplified topology.
    /// </summary>
    public sealed class MeshUvPreviewWindow : EditorWindow
    {
        enum ViewMode
        {
            Original,
            Simplified,
            Overlay,
            SideBySide,
        }

        struct CachedUvEdges
        {
            public Mesh? Mesh;
            public int Channel;
            public int VertexCount;
            public int SubMeshCount;
            public bool HasUvs;
            public Vector2[] Endpoints;
        }

        static readonly string[] UvChannelNames = { "UV0", "UV1", "UV2", "UV3", "UV4", "UV5", "UV6", "UV7" };
        static readonly int[] UvChannelValues = { 0, 1, 2, 3, 4, 5, 6, 7 };

        [SerializeField] Mesh? originalMesh;
        [SerializeField] Mesh? simplifiedMesh;
        [SerializeField] int uvChannel;
        [SerializeField] ViewMode viewMode = ViewMode.Overlay;
        [SerializeField] float zoom = 0.9f;
        [SerializeField] Vector2 pan;

        Mesh? ownedSimplifiedMesh;
        readonly List<Vector4> uvs = new();
        readonly string[] viewModeLabels = new string[4];
        CachedUvEdges originalEdgeCache;
        CachedUvEdges simplifiedEdgeCache;
        Vector3[] screenPoints = Array.Empty<Vector3>();

        [MenuItem("Window/Meshia Kai/UV Preview")]
        static void OpenFromSelection()
        {
            var window = GetWindow<MeshUvPreviewWindow>(Tr("Meshia UV Preview"));
            window.ReleaseOwnedMesh();
            window.originalMesh = GetSelectedMesh();
            window.simplifiedMesh = null;
            window.viewMode = ViewMode.Original;
            window.InvalidateCaches();
            window.Show();
        }

        /// <summary>
        /// Opens the preview with an original mesh and an owned temporary simplified mesh.
        /// </summary>
        /// <param name="original">The source mesh.</param>
        /// <param name="simplified">The temporary simplified mesh, destroyed when the window releases it.</param>
        public static void ShowComparison(Mesh original, Mesh simplified)
        {
            var window = GetWindow<MeshUvPreviewWindow>(Tr("Meshia UV Preview"));
            window.SetComparison(original, simplified);
            window.viewMode = ViewMode.Overlay;
            window.zoom = 0.9f;
            window.pan = Vector2.zero;
            window.Show();
            window.Repaint();
        }

        /// <summary>
        /// Returns whether the open UV preview is comparing the supplied source mesh.
        /// This does not create a preview window.
        /// </summary>
        public static bool IsShowingComparison(Mesh original)
        {
            return FindOpenWindow(original) != null;
        }

        /// <summary>
        /// Returns whether any UV preview window is currently open.
        /// </summary>
        public static bool HasOpenWindow()
        {
            return Resources.FindObjectsOfTypeAll<MeshUvPreviewWindow>().Length > 0;
        }

        /// <summary>
        /// Replaces the temporary simplified mesh in an existing comparison while
        /// preserving the current UV channel, view mode, zoom, and pan.
        /// </summary>
        /// <returns>Whether an open comparison was updated.</returns>
        public static bool UpdateComparison(Mesh original, Mesh simplified)
        {
            var window = FindOpenWindow(original);
            if (window == null)
            {
                return false;
            }

            window.SetComparison(original, simplified);
            window.Repaint();
            return true;
        }

        /// <summary>Shows a brief notice when Blender Decimate finished a UV loop result.</summary>
        public static void ShowFallbackNotification(Mesh original, MeshSimplificationReport report)
        {
            if (!report.UsedBlenderFallback || FindOpenWindow(original) is not { } window)
            {
                return;
            }

            var message = report.UvLoopDissolvePassCount > 0
                ? Format("UV loops: {0} pass(es), then Blender fallback.", report.UvLoopDissolvePassCount)
                : Tr("No safe UV loops found; using Blender fallback.");
            window.RemoveNotification();
            window.ShowNotification(new GUIContent(message), 2.5);
        }

        static MeshUvPreviewWindow? FindOpenWindow(Mesh original)
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<MeshUvPreviewWindow>())
            {
                if (window.originalMesh == original && window.simplifiedMesh != null)
                {
                    return window;
                }
            }

            return null;
        }

        void SetComparison(Mesh original, Mesh simplified)
        {
            if (ownedSimplifiedMesh != null && ownedSimplifiedMesh != simplified && ownedSimplifiedMesh != original)
            {
                ReleaseOwnedMesh();
            }
            originalMesh = original;
            simplifiedMesh = simplified;
            if (simplified != original)
            {
                ownedSimplifiedMesh = simplified;
                simplified.hideFlags = HideFlags.HideAndDontSave;
            }
            else
            {
                ownedSimplifiedMesh = null;
            }
            InvalidateCaches();
        }

        void InvalidateCaches()
        {
            originalEdgeCache = default;
            simplifiedEdgeCache = default;
        }

        void RefreshLocalizedStrings()
        {
            titleContent.text = Tr("Meshia UV Preview");
            viewModeLabels[0] = Tr("Original");
            viewModeLabels[1] = Tr("Simplified");
            viewModeLabels[2] = Tr("Overlay");
            viewModeLabels[3] = Tr("Side by Side");
        }

        void OnEnable()
        {
            LocalizationProvider.Localization.LocaleChanged -= OnLocaleChanged;
            LocalizationProvider.Localization.LocaleChanged += OnLocaleChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= ReleaseOwnedMesh;
            AssemblyReloadEvents.beforeAssemblyReload += ReleaseOwnedMesh;
            RefreshLocalizedStrings();
        }

        void OnLocaleChanged(string _)
        {
            RefreshLocalizedStrings();
            Repaint();
        }

        void OnDisable()
        {
            LocalizationProvider.Localization.LocaleChanged -= OnLocaleChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= ReleaseOwnedMesh;
        }

        void OnDestroy()
        {
            LocalizationProvider.Localization.LocaleChanged -= OnLocaleChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= ReleaseOwnedMesh;
            ReleaseOwnedMesh();
        }

        void ReleaseOwnedMesh()
        {
            if (ownedSimplifiedMesh != null)
            {
                var toDestroy = ownedSimplifiedMesh;
                ownedSimplifiedMesh = null;
                if (simplifiedMesh == toDestroy)
                {
                    simplifiedMesh = null;
                }
                DestroyImmediate(toDestroy);
                simplifiedEdgeCache = default;
            }
        }

        void OnGUI()
        {
            if (string.IsNullOrEmpty(viewModeLabels[0]))
            {
                RefreshLocalizedStrings();
            }

            DrawToolbar();
            DrawStats();

            var canvas = GUILayoutUtility.GetRect(1f, 100000f, 1f, 100000f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            HandleNavigation(canvas);

            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            EditorGUI.DrawRect(canvas, new Color(0.075f, 0.075f, 0.075f));

            switch (viewMode)
            {
                case ViewMode.Original:
                    DrawUvCanvas(canvas, originalMesh, ref originalEdgeCache, new Color(0.2f, 0.8f, 1f), viewModeLabels[0]);
                    break;
                case ViewMode.Simplified:
                    DrawUvCanvas(canvas, simplifiedMesh, ref simplifiedEdgeCache, new Color(1f, 0.55f, 0.15f), viewModeLabels[1]);
                    break;
                case ViewMode.Overlay:
                    DrawGrid(canvas, Tr("Original + Simplified"));
                    var origHasUvs = DrawMeshUvs(canvas, originalMesh, ref originalEdgeCache, new Color(0.2f, 0.8f, 1f, 0.65f), drawMissingLabel: false);
                    var simpHasUvs = DrawMeshUvs(canvas, simplifiedMesh, ref simplifiedEdgeCache, new Color(1f, 0.55f, 0.15f, 0.9f), drawMissingLabel: false);
                    if ((originalMesh != null || simplifiedMesh != null) && !origHasUvs && !simpHasUvs)
                    {
                        GUI.Label(new Rect(canvas.x + 8, canvas.y + 28, canvas.width - 16, 20), Format("No UV{0} data", uvChannel), EditorStyles.centeredGreyMiniLabel);
                    }
                    break;
                case ViewMode.SideBySide:
                    var gap = 8f;
                    var width = (canvas.width - gap) * 0.5f;
                    DrawUvCanvas(new Rect(canvas.x, canvas.y, width, canvas.height), originalMesh, ref originalEdgeCache, new Color(0.2f, 0.8f, 1f), viewModeLabels[0]);
                    DrawUvCanvas(new Rect(canvas.x + width + gap, canvas.y, width, canvas.height), simplifiedMesh, ref simplifiedEdgeCache, new Color(1f, 0.55f, 0.15f), viewModeLabels[1]);
                    break;
            }
        }

        void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                var newOriginal = (Mesh?)EditorGUILayout.ObjectField(originalMesh, typeof(Mesh), false, GUILayout.MinWidth(120));
                if (newOriginal != originalMesh)
                {
                    originalMesh = newOriginal;
                    originalEdgeCache = default;
                }

                var newSimplified = (Mesh?)EditorGUILayout.ObjectField(simplifiedMesh, typeof(Mesh), false, GUILayout.MinWidth(120));
                if (newSimplified != simplifiedMesh)
                {
                    ReleaseOwnedMesh();
                    simplifiedMesh = newSimplified;
                    simplifiedEdgeCache = default;
                }

                var newChannel = EditorGUILayout.IntPopup(uvChannel, UvChannelNames, UvChannelValues, GUILayout.Width(65));
                if (newChannel != uvChannel)
                {
                    uvChannel = newChannel;
                    InvalidateCaches();
                }

                viewMode = (ViewMode)EditorGUILayout.Popup((int)viewMode, viewModeLabels, EditorStyles.toolbarPopup, GUILayout.Width(110));
                if (GUILayout.Button(Tr("Reset View"), EditorStyles.toolbarButton, GUILayout.MinWidth(90)))
                {
                    zoom = 0.9f;
                    pan = Vector2.zero;
                }
            }
        }

        void DrawStats()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                GUILayout.Label(FormatStats(viewModeLabels[0], originalMesh), GUILayout.ExpandWidth(true));
                GUILayout.Label(FormatStats(viewModeLabels[1], simplifiedMesh), GUILayout.ExpandWidth(true));
                GUILayout.Label(Tr("Cyan: original   Orange: simplified"), GUILayout.ExpandWidth(false));
            }
        }

        static string FormatStats(string label, Mesh? mesh)
        {
            return mesh == null ? Format("{0}: none", label) : Format("{0}: {1:N0} verts, {2:N0} tris", label, mesh.vertexCount, GetTriangleCount(mesh));
        }

        static long GetTriangleCount(Mesh mesh)
        {
            long count = 0;
            for (var subMesh = 0; subMesh < mesh.subMeshCount; subMesh++)
            {
                if (mesh.GetTopology(subMesh) == MeshTopology.Triangles)
                {
                    count += (long)mesh.GetIndexCount(subMesh) / 3;
                }
            }
            return count;
        }

        void HandleNavigation(Rect canvas)
        {
            var current = Event.current;
            if (!canvas.Contains(current.mousePosition))
            {
                return;
            }

            if (current.type == EventType.ScrollWheel)
            {
                zoom = Mathf.Clamp(zoom * Mathf.Pow(1.1f, -current.delta.y), 0.05f, 50f);
                current.Use();
                Repaint();
            }
            else if (current.type == EventType.MouseDrag && (current.button == 1 || current.button == 2))
            {
                pan += current.delta;
                current.Use();
                Repaint();
            }
        }

        void DrawUvCanvas(Rect rect, Mesh? mesh, ref CachedUvEdges cache, Color color, string label)
        {
            DrawGrid(rect, label);
            DrawMeshUvs(rect, mesh, ref cache, color, drawMissingLabel: true);
        }

        void DrawGrid(Rect rect, string label)
        {
            GUI.BeginClip(rect);
            var local = new Rect(0, 0, rect.width, rect.height);
            EditorGUI.DrawRect(local, new Color(0.075f, 0.075f, 0.075f));
            Handles.BeginGUI();
            Handles.color = new Color(1f, 1f, 1f, 0.08f);
            for (var i = 0; i <= 10; i++)
            {
                var t = i / 10f;
                Handles.DrawLine(ToScreen(local, new Vector2(t, 0)), ToScreen(local, new Vector2(t, 1)));
                Handles.DrawLine(ToScreen(local, new Vector2(0, t)), ToScreen(local, new Vector2(1, t)));
            }
            Handles.color = new Color(1f, 1f, 1f, 0.35f);
            Handles.DrawAAPolyLine(2f, ToScreen(local, Vector2.zero), ToScreen(local, Vector2.right), ToScreen(local, Vector2.one), ToScreen(local, Vector2.up), ToScreen(local, Vector2.zero));
            Handles.EndGUI();
            GUI.Label(new Rect(8, 6, local.width - 16, 20), label, EditorStyles.boldLabel);
            GUI.EndClip();
        }

        void EnsureEdgeCache(Mesh mesh, ref CachedUvEdges cache)
        {
            var vCount = mesh.vertexCount;
            var sCount = mesh.subMeshCount;
            if (cache.Mesh == mesh && cache.Channel == uvChannel && cache.VertexCount == vCount && cache.SubMeshCount == sCount && cache.Endpoints != null)
            {
                return;
            }

            uvs.Clear();
            if (mesh.isReadable)
            {
                mesh.GetUVs(uvChannel, uvs);
            }
            else
            {
                using var dataArray = UnityEditor.MeshUtility.AcquireReadOnlyMeshData(mesh);
                var data = dataArray[0];
                var attr = (UnityEngine.Rendering.VertexAttribute)((int)UnityEngine.Rendering.VertexAttribute.TexCoord0 + uvChannel);
                if (data.vertexCount > 0 && data.HasVertexAttribute(attr))
                {
                    using var native = new Unity.Collections.NativeArray<Vector2>(data.vertexCount, Unity.Collections.Allocator.Temp);
                    data.GetUVs(uvChannel, native);
                    for (var i = 0; i < native.Length; i++) uvs.Add(native[i]);
                }
            }
            if (uvs.Count == 0)
            {
                cache = new CachedUvEdges
                {
                    Mesh = mesh,
                    Channel = uvChannel,
                    VertexCount = vCount,
                    SubMeshCount = sCount,
                    HasUvs = false,
                    Endpoints = Array.Empty<Vector2>(),
                };
                return;
            }

            var totalEdges = 0;
            for (var subMesh = 0; subMesh < sCount; subMesh++)
            {
                if (mesh.GetTopology(subMesh) == MeshTopology.Triangles)
                {
                    totalEdges += (int)(mesh.GetIndexCount(subMesh) / 3) * 3;
                }
            }

            var packed = totalEdges > 0 ? new ulong[totalEdges] : Array.Empty<ulong>();
            var write = 0;
            var uvCount = (uint)uvs.Count;
            for (var subMesh = 0; subMesh < sCount; subMesh++)
            {
                if (mesh.GetTopology(subMesh) != MeshTopology.Triangles) continue;
                var indices = MeshDataHelpers.ReadSubMeshIndicesEditor(mesh, subMesh);
                for (var i = 0; i + 2 < indices.Length; i += 3)
                {
                    var a = indices[i];
                    var b = indices[i + 1];
                    var c = indices[i + 2];
                    if ((uint)a >= uvCount || (uint)b >= uvCount || (uint)c >= uvCount) continue;
                    packed[write++] = PackEdge(a, b);
                    packed[write++] = PackEdge(b, c);
                    packed[write++] = PackEdge(c, a);
                }
            }

            Array.Sort(packed, 0, write);
            var uniqueCount = 0;
            for (var i = 0; i < write; i++)
            {
                if (i == 0 || packed[i] != packed[i - 1])
                {
                    packed[uniqueCount++] = packed[i];
                }
            }

            var endpoints = uniqueCount > 0 ? new Vector2[uniqueCount * 2] : Array.Empty<Vector2>();
            for (var i = 0; i < uniqueCount; i++)
            {
                var key = packed[i];
                var a = (int)(key >> 32);
                var b = (int)(uint)key;
                var ua = uvs[a];
                var ub = uvs[b];
                endpoints[i * 2] = new Vector2(ua.x, ua.y);
                endpoints[i * 2 + 1] = new Vector2(ub.x, ub.y);
            }

            cache = new CachedUvEdges
            {
                Mesh = mesh,
                Channel = uvChannel,
                VertexCount = vCount,
                SubMeshCount = sCount,
                HasUvs = true,
                Endpoints = endpoints,
            };
        }

        static ulong PackEdge(int a, int b)
            => a < b
                ? ((ulong)(uint)a << 32) | (uint)b
                : ((ulong)(uint)b << 32) | (uint)a;

        bool DrawMeshUvs(Rect rect, Mesh? mesh, ref CachedUvEdges cache, Color color, bool drawMissingLabel)
        {
            if (mesh == null)
            {
                return false;
            }

            EnsureEdgeCache(mesh, ref cache);
            if (!cache.HasUvs)
            {
                if (drawMissingLabel)
                {
                    GUI.Label(new Rect(rect.x + 8, rect.y + 28, rect.width - 16, 20), Format("No UV{0} data", uvChannel), EditorStyles.centeredGreyMiniLabel);
                }
                return false;
            }

            var endpoints = cache.Endpoints;
            if (endpoints.Length == 0)
            {
                return true;
            }

            if (screenPoints.Length != endpoints.Length)
            {
                screenPoints = new Vector3[endpoints.Length];
            }

            GUI.BeginClip(rect);
            var size = Mathf.Min(rect.width, rect.height) * zoom;
            var centerX = rect.width * 0.5f + pan.x;
            var centerY = rect.height * 0.5f + pan.y;
            for (var i = 0; i < endpoints.Length; i++)
            {
                var uv = endpoints[i];
                screenPoints[i] = new Vector3(centerX + (uv.x - 0.5f) * size, centerY - (uv.y - 0.5f) * size, 0f);
            }

            Handles.BeginGUI();
            Handles.color = color;
            Handles.DrawLines(screenPoints);
            Handles.EndGUI();
            GUI.EndClip();
            return true;
        }

        Vector3 ToScreen(Rect rect, Vector2 uv)
        {
            var size = Mathf.Min(rect.width, rect.height) * zoom;
            var center = rect.center + pan;
            return new Vector3(center.x + (uv.x - 0.5f) * size, center.y - (uv.y - 0.5f) * size);
        }

        static Mesh? GetSelectedMesh()
        {
            if (Selection.activeObject is Mesh mesh)
            {
                return mesh;
            }
            if (Selection.activeGameObject != null)
            {
                if (Selection.activeGameObject.TryGetComponent<MeshFilter>(out var filter))
                {
                    return filter.sharedMesh;
                }
                if (Selection.activeGameObject.TryGetComponent<SkinnedMeshRenderer>(out var skinned))
                {
                    return skinned.sharedMesh;
                }
            }
            return null;
        }
    }
}
