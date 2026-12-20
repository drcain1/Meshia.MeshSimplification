#nullable enable
using System;
using System.Collections.Generic;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.VisualRegression
{
    public sealed class RenderedFrame
    {
        public int Width { get; }
        public int Height { get; }
        public Color32[] Pixels { get; }

        public RenderedFrame(int width, int height, Color32[] pixels)
        {
            Width = width;
            Height = height;
            Pixels = pixels;
        }
    }

    /// <summary>
    /// Deterministic offscreen renderer executing inside an isolated preview scene so open user scenes are never modified.
    /// </summary>
    public sealed class VisualRegressionRenderer : IDisposable
    {
        public const int DefaultResolution = 256;

        private readonly int width;
        private readonly int height;
        private readonly Scene previewScene;
        private readonly GameObject cameraGo;
        private readonly Camera camera;
        private readonly RenderTexture renderTexture;
        private readonly Texture2D readbackTexture;
        private readonly Shader shader;
        private readonly Material uvMaterial;
        private readonly Material normalMaterial;
        private readonly Material outerClipMaterial;
        private readonly Material innerClipMaterial;

        public VisualRegressionRenderer(int resolution = DefaultResolution)
        {
            width = resolution;
            height = resolution;
            previewScene = EditorSceneManager.NewPreviewScene();

            cameraGo = new GameObject("VisualRegressionCamera") { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(cameraGo, previewScene);
            camera = cameraGo.AddComponent<Camera>();
            camera.scene = previewScene;
            camera.cameraType = CameraType.Preview;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = (Color)VisualRegressionMetrics.BackgroundColor;
            camera.allowMSAA = false;
            camera.allowHDR = false;
            camera.nearClipPlane = 0.02f;
            camera.farClipPlane = 50f;
            camera.aspect = (float)width / height;

            renderTexture = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                antiAliasing = 1,
                filterMode = FilterMode.Point,
                hideFlags = HideFlags.HideAndDontSave,
            };
            renderTexture.Create();

            readbackTexture = new Texture2D(width, height, TextureFormat.RGBA32, false, linear: false)
            {
                filterMode = FilterMode.Point,
                hideFlags = HideFlags.HideAndDontSave,
            };

            shader = Shader.Find("Hidden/MeshiaKaiVisualRegression")
                ?? Shader.Find("Unlit/Color")
                ?? throw new InvalidOperationException("Required VisualRegression shader could not be found.");

            uvMaterial = CreateMaterial(0f, Color.white, 2f);
            normalMaterial = CreateMaterial(1f, Color.white, 2f);
            outerClipMaterial = CreateMaterial(2f, new Color(0.14f, 0.22f, 0.30f, 1f), 2f);
            innerClipMaterial = CreateMaterial(2f, new Color(1f, 0f, 1f, 1f), 2f);
        }

        public RenderedFrame RenderMesh(Mesh primaryMesh, CameraViewSpec view, bool doubleSided, Mesh? innerLayerMesh = null)
        {
            var spawned = new List<GameObject>(2);
            try
            {
                var cullValue = doubleSided ? 0f : 2f;
                var primaryMat = view.PassMode switch
                {
                    RenderPassMode.UvChecker => uvMaterial,
                    RenderPassMode.WorldNormal => normalMaterial,
                    RenderPassMode.ClipCheck => outerClipMaterial,
                    _ => normalMaterial,
                };
                primaryMat.SetFloat("_Cull", cullValue);

                spawned.Add(SpawnMeshObject("PrimaryMesh", primaryMesh, primaryMat));
                if (view.PassMode == RenderPassMode.ClipCheck && innerLayerMesh != null)
                {
                    innerClipMaterial.SetFloat("_Cull", cullValue);
                    spawned.Add(SpawnMeshObject("InnerLayerMesh", innerLayerMesh, innerClipMaterial));
                }

                return RenderCurrentScene(view);
            }
            finally
            {
                foreach (var go in spawned)
                {
                    if (go != null)
                    {
                        Object.DestroyImmediate(go);
                    }
                }
            }
        }

        /// <summary>
        /// Renders a non-destructive temporary clone of a local avatar inside the isolated preview scene,
        /// optionally applying a bent humanoid pose via HumanPoseHandler without touching the open scene.
        /// </summary>
        public RenderedFrame RenderLocalAvatarSnapshot(
            GameObject avatarRoot,
            CameraViewSpec view,
            bool applyBentHumanoidPose = false,
            string? innerLayerNameContains = null)
        {
            if (avatarRoot == null)
            {
                throw new ArgumentNullException(nameof(avatarRoot));
            }

            var clone = Object.Instantiate(avatarRoot);
            clone.hideFlags = HideFlags.HideAndDontSave;
            SceneManager.MoveGameObjectToScene(clone, previewScene);
            var tempMeshes = new List<Mesh>();
            try
            {
                clone.SetActive(true);
                clone.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                clone.transform.localScale = Vector3.one;

                if (applyBentHumanoidPose)
                {
                    ApplyRepresentativeBentHumanoidPose(clone);
                }

                var renderers = clone.GetComponentsInChildren<Renderer>(includeInactive: false);
                var primaryMat = view.PassMode switch
                {
                    RenderPassMode.UvChecker => uvMaterial,
                    RenderPassMode.WorldNormal => normalMaterial,
                    RenderPassMode.ClipCheck => outerClipMaterial,
                    _ => normalMaterial,
                };
                primaryMat.SetFloat("_Cull", 0f);
                innerClipMaterial.SetFloat("_Cull", 0f);

                foreach (var renderer in renderers)
                {
                    var isInner = view.PassMode == RenderPassMode.ClipCheck
                        && !string.IsNullOrEmpty(innerLayerNameContains)
                        && renderer.name.IndexOf(innerLayerNameContains, StringComparison.OrdinalIgnoreCase) >= 0;
                    var mat = isInner ? innerClipMaterial : primaryMat;

                    if (renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null)
                    {
                        var baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                        smr.BakeMesh(baked);
                        tempMeshes.Add(baked);
                        var bakedGo = SpawnMeshObject(renderer.name + "_Baked", baked, mat);
                        bakedGo.transform.SetPositionAndRotation(smr.transform.position, smr.transform.rotation);
                        bakedGo.transform.localScale = Vector3.one;
                        smr.enabled = false;
                    }
                    else if (renderer is MeshRenderer mr)
                    {
                        var mats = new Material[Math.Max(1, mr.sharedMaterials.Length)];
                        for (var i = 0; i < mats.Length; i++)
                        {
                            mats[i] = mat;
                        }

                        mr.sharedMaterials = mats;
                    }
                }

                return RenderCurrentScene(view);
            }
            finally
            {
                var roots = previewScene.GetRootGameObjects();
                foreach (var go in roots)
                {
                    if (go != null && go != cameraGo)
                    {
                        Object.DestroyImmediate(go);
                    }
                }

                foreach (var mesh in tempMeshes)
                {
                    if (mesh != null)
                    {
                        Object.DestroyImmediate(mesh);
                    }
                }
            }
        }

        public static byte[] BuildSideBySideDiffPng(RenderedFrame reference, RenderedFrame simplified, RenderPassMode mode)
        {
            var w = reference.Width;
            var h = reference.Height;
            var outW = w * 3;
            var combined = new Color32[outW * h];

            for (var y = 0; y < h; y++)
            {
                var srcRow = y * w;
                var dstRow = y * outW;
                for (var x = 0; x < w; x++)
                {
                    var a = reference.Pixels[srcRow + x];
                    var b = simplified.Pixels[srcRow + x];
                    combined[dstRow + x] = a;
                    combined[dstRow + w + x] = b;

                    if (mode == RenderPassMode.ClipCheck)
                    {
                        var poke = b.r >= 200 && b.g <= 60 && b.b >= 200;
                        combined[dstRow + 2 * w + x] = poke
                            ? new Color32(255, 40, 220, 255)
                            : new Color32(20, 24, 34, 255);
                    }
                    else
                    {
                        var diff = (Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b)) / 3f;
                        var amp = Mathf.Clamp01((diff * 4f) / 255f);
                        var r = (byte)Mathf.RoundToInt(Mathf.Clamp01(amp * 2.0f) * 255f);
                        var g = (byte)Mathf.RoundToInt(Mathf.Clamp01(amp * 1.4f - 0.35f) * 255f);
                        var bl = (byte)Mathf.RoundToInt(Mathf.Clamp01(0.18f + (1f - amp) * 0.12f) * 255f);
                        combined[dstRow + 2 * w + x] = diff <= 2f
                            ? new Color32(16, 20, 28, 255)
                            : new Color32(r, g, bl, 255);
                    }
                }
            }

            var tex = new Texture2D(outW, h, TextureFormat.RGBA32, false, linear: false);
            try
            {
                tex.SetPixels32(combined);
                tex.Apply(false, false);
                return tex.EncodeToPNG();
            }
            finally
            {
                Object.DestroyImmediate(tex);
            }
        }

        public static Mesh CreateDeformedMeshCopy(
            Mesh source,
            Matrix4x4[]? bentBoneMatrices,
            string? blendShapeName,
            float blendShapeWeight)
        {
            var copy = Object.Instantiate(source);
            copy.hideFlags = HideFlags.HideAndDontSave;
            if (!string.IsNullOrEmpty(blendShapeName) && Mathf.Abs(blendShapeWeight) > 1e-4f)
            {
                var shaped = VisualRegressionMetrics.ApplyBlendShapePositions(copy, blendShapeName!, blendShapeWeight);
                if (shaped != null)
                {
                    copy.vertices = shaped;
                }
            }

            if (bentBoneMatrices != null && copy.boneWeights.Length == copy.vertexCount)
            {
                copy.vertices = VisualRegressionMetrics.SkinPositions(copy, bentBoneMatrices);
            }

            copy.RecalculateNormals();
            copy.RecalculateBounds();
            return copy;
        }

        private static void ApplyRepresentativeBentHumanoidPose(GameObject clone)
        {
            var animator = clone.GetComponent<Animator>();
            if (animator == null || animator.avatar == null || !animator.avatar.isHuman)
            {
                return;
            }

            var handler = new HumanPoseHandler(animator.avatar, clone.transform);
            try
            {
                var pose = new HumanPose();
                handler.GetHumanPose(ref pose);
                var muscles = pose.muscles;
                var muscleNames = HumanTrait.MuscleName;
                for (var i = 0; i < muscleNames.Length && i < muscles.Length; i++)
                {
                    var name = muscleNames[i];
                    if (name.Contains("Forearm Stretch") || name.Contains("Lower Leg Stretch"))
                    {
                        muscles[i] = -0.75f;
                    }
                    else if (name.Contains("Upper Leg Front-Back"))
                    {
                        muscles[i] = 0.55f;
                    }
                    else if (name.Contains("Arm Down-Up"))
                    {
                        muscles[i] = -0.35f;
                    }
                    else if (name.Contains("Stretched") && (name.Contains("Index") || name.Contains("Middle") || name.Contains("Ring") || name.Contains("Little")))
                    {
                        muscles[i] = -0.65f;
                    }
                }

                pose.muscles = muscles;
                handler.SetHumanPose(ref pose);
            }
            finally
            {
                handler.Dispose();
            }
        }

        private GameObject SpawnMeshObject(string name, Mesh mesh, Material material)
        {
            var go = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(go, previewScene);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            var subMeshCount = Math.Max(1, mesh.subMeshCount);
            var mats = new Material[subMeshCount];
            for (var i = 0; i < subMeshCount; i++)
            {
                mats[i] = material;
            }

            renderer.sharedMaterials = mats;
            return go;
        }

        private RenderedFrame RenderCurrentScene(CameraViewSpec view)
        {
            cameraGo.transform.position = view.Position;
            cameraGo.transform.LookAt(view.LookAt, Vector3.up);
            camera.fieldOfView = view.FieldOfView;
            camera.targetTexture = renderTexture;

            var prevActive = RenderTexture.active;
            try
            {
                camera.Render();
                RenderTexture.active = renderTexture;
                readbackTexture.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                readbackTexture.Apply(false, false);
                var pixels = readbackTexture.GetPixels32();
                return new RenderedFrame(width, height, pixels);
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = prevActive;
            }
        }

        private Material CreateMaterial(float mode, Color maskColor, float cull)
        {
            var mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            if (mat.HasProperty("_Mode"))
            {
                mat.SetFloat("_Mode", mode);
            }

            if (mat.HasProperty("_MaskColor"))
            {
                mat.SetColor("_MaskColor", maskColor);
            }

            if (mat.HasProperty("_CheckerScale"))
            {
                mat.SetFloat("_CheckerScale", 8f);
            }

            if (mat.HasProperty("_Cull"))
            {
                mat.SetFloat("_Cull", cull);
            }

            return mat;
        }

        public void Dispose()
        {
            if (uvMaterial != null) Object.DestroyImmediate(uvMaterial);
            if (normalMaterial != null) Object.DestroyImmediate(normalMaterial);
            if (outerClipMaterial != null) Object.DestroyImmediate(outerClipMaterial);
            if (innerClipMaterial != null) Object.DestroyImmediate(innerClipMaterial);
            if (readbackTexture != null) Object.DestroyImmediate(readbackTexture);
            if (renderTexture != null)
            {
                renderTexture.Release();
                Object.DestroyImmediate(renderTexture);
            }

            if (cameraGo != null) Object.DestroyImmediate(cameraGo);
            if (previewScene.IsValid())
            {
                EditorSceneManager.ClosePreviewScene(previewScene);
            }
        }
    }
}
