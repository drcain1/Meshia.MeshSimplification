#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MeshiaKai.MeshSimplification.VisualRegression
{
    public enum RenderPassMode
    {
        UvChecker = 0,
        WorldNormal = 1,
        ClipCheck = 2,
    }

    public sealed class CameraViewSpec
    {
        public string Name { get; }
        public Vector3 Position { get; }
        public Vector3 LookAt { get; }
        public float FieldOfView { get; }
        public RenderPassMode PassMode { get; }

        public CameraViewSpec(string name, Vector3 position, Vector3 lookAt, float fieldOfView, RenderPassMode passMode)
        {
            Name = name;
            Position = position;
            LookAt = lookAt;
            FieldOfView = fieldOfView;
            PassMode = passMode;
        }
    }

    public sealed class FixtureCase : IDisposable
    {
        public string Name { get; }
        public Mesh PrimaryMesh { get; }
        public Mesh? InnerLayerMesh { get; }
        public bool DoubleSided { get; }
        public MeshSimplifierOptions DefaultOptions { get; }
        public float[] TargetRatios { get; }
        public CameraViewSpec[] Views { get; }
        public Matrix4x4[]? BentBoneMatrices { get; }
        public string? ActiveBlendShapeName { get; }
        public float ActiveBlendShapeWeight { get; }

        public FixtureCase(
            string name,
            Mesh primaryMesh,
            MeshSimplifierOptions defaultOptions,
            CameraViewSpec[] views,
            float[]? targetRatios = null,
            Mesh? innerLayerMesh = null,
            bool doubleSided = false,
            Matrix4x4[]? bentBoneMatrices = null,
            string? activeBlendShapeName = null,
            float activeBlendShapeWeight = 0f)
        {
            Name = name;
            PrimaryMesh = primaryMesh;
            DefaultOptions = defaultOptions;
            Views = views;
            TargetRatios = targetRatios ?? new[] { 0.75f, 0.50f, 0.30f };
            InnerLayerMesh = innerLayerMesh;
            DoubleSided = doubleSided;
            BentBoneMatrices = bentBoneMatrices;
            ActiveBlendShapeName = activeBlendShapeName;
            ActiveBlendShapeWeight = activeBlendShapeWeight;
        }

        public void Dispose()
        {
            if (PrimaryMesh != null)
            {
                Object.DestroyImmediate(PrimaryMesh);
            }

            if (InnerLayerMesh != null)
            {
                Object.DestroyImmediate(InnerLayerMesh);
            }
        }
    }

    /// <summary>
    /// Deterministic, code-generated redistributable synthetic fixtures covering seams, UV islands,
    /// double-walled cloth, nested layers, skinned joints, blendshapes, small parts, and open borders.
    /// </summary>
    public static class VisualRegressionFixtures
    {
        public static List<FixtureCase> CreateAll()
        {
            return new List<FixtureCase>
            {
                CreateSplitSeamCylinder(),
                CreateMirroredTiledUvPatch(),
                CreateDoubleWalledSkirt(),
                CreateNestedLayers("NestedLayers_0_5mm", 0.0005f),
                CreateNestedLayers("NestedLayers_2_0mm", 0.0020f),
                CreateNestedLayers("NestedLayers_5_0mm", 0.0050f),
                CreateSkinnedBendableTube(),
                CreateSmallEyeletRing(),
                CreateOpenStrapTip(),
            };
        }

        public static FixtureCase CreateSplitSeamCylinder()
        {
            const int radialSegments = 48;
            const int heightSegments = 24;
            const float height = 1.0f;
            var cols = radialSegments + 1; // Explicit UV seam split at side == 0 and side == radialSegments
            var rows = heightSegments + 1;
            var vertices = new Vector3[cols * rows];
            var uvs = new Vector2[vertices.Length];
            var triangles = new int[radialSegments * heightSegments * 6];

            for (var r = 0; r < rows; r++)
            {
                var v = (float)r / heightSegments;
                var y = (v - 0.5f) * height;
                var radius = 0.24f + 0.035f * Mathf.Sin(v * Mathf.PI * 2f) + 0.012f * Mathf.Cos(v * Mathf.PI * 4f);
                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / radialSegments;
                    var angle = c == radialSegments ? 0f : u * Mathf.PI * 2f;
                    var idx = r * cols + c;
                    vertices[idx] = new Vector3(Mathf.Cos(angle) * radius, y, Mathf.Sin(angle) * radius);
                    uvs[idx] = new Vector2(u, v);
                }
            }

            var t = 0;
            for (var r = 0; r < heightSegments; r++)
            {
                for (var c = 0; c < radialSegments; c++)
                {
                    var a = r * cols + c;
                    var b = a + 1;
                    var d = a + cols;
                    var e = d + 1;
                    triangles[t++] = a;
                    triangles[t++] = d;
                    triangles[t++] = b;
                    triangles[t++] = b;
                    triangles[t++] = d;
                    triangles[t++] = e;
                }
            }

            var mesh = BuildMesh("SplitSeamCylinder", vertices, uvs, triangles);
            var options = CreateStandardOptions(maxSurfaceDeviation: 0.004f);
            var views = new[]
            {
                new CameraViewSpec("SeamUv", new Vector3(1.15f, 0.05f, 0.0f), Vector3.zero, 42f, RenderPassMode.UvChecker),
                new CameraViewSpec("SeamNormal", new Vector3(1.15f, 0.05f, 0.0f), Vector3.zero, 42f, RenderPassMode.WorldNormal),
                new CameraViewSpec("SideNormal", new Vector3(0.0f, 0.1f, 1.35f), Vector3.zero, 42f, RenderPassMode.WorldNormal),
            };
            return new FixtureCase("SplitSeamCylinder", mesh, options, views);
        }

        public static FixtureCase CreateMirroredTiledUvPatch()
        {
            // Two separate UV islands meeting along x == 0: left half in [0, 1], right half mirrored in tile [1, 2].
            const int halfCols = 16;
            const int rows = 24;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            void BuildHalf(bool rightSide)
            {
                var baseVertex = verts.Count;
                for (var r = 0; r <= rows; r++)
                {
                    var ty = (float)r / rows;
                    var y = (ty - 0.5f) * 1.0f;
                    for (var c = 0; c <= halfCols; c++)
                    {
                        var localX = (float)c / halfCols;
                        var x = rightSide ? localX * 0.5f : (localX - 1f) * 0.5f;
                        var z = 0.06f * Mathf.Sin(x * Mathf.PI * 2f) * Mathf.Cos(y * Mathf.PI)
                                + 0.025f * Mathf.Cos(y * Mathf.PI * 3f);
                        verts.Add(new Vector3(x, y, z));

                        // Non-linear UV warp to expose UV-blind simplification drift.
                        var uLocal = rightSide ? 1f - localX : localX;
                        var warpedU = uLocal + 0.06f * Mathf.Sin(ty * Mathf.PI * 2f) * uLocal * (1f - uLocal);
                        var warpedV = ty + 0.05f * Mathf.Sin(uLocal * Mathf.PI * 2f) * ty * (1f - ty);
                        var u = rightSide ? 1f + warpedU : warpedU;
                        uvs.Add(new Vector2(u, warpedV));
                    }
                }

                var stride = halfCols + 1;
                for (var r = 0; r < rows; r++)
                {
                    for (var c = 0; c < halfCols; c++)
                    {
                        var a = baseVertex + r * stride + c;
                        var b = a + 1;
                        var d = a + stride;
                        var e = d + 1;
                        tris.Add(a);
                        tris.Add(b);
                        tris.Add(e);
                        tris.Add(a);
                        tris.Add(e);
                        tris.Add(d);
                    }
                }
            }

            BuildHalf(false);
            BuildHalf(true);

            var mesh = BuildMesh("MirroredTiledUvPatch", verts.ToArray(), uvs.ToArray(), tris.ToArray());
            var options = CreateStandardOptions(maxSurfaceDeviation: 0.005f);
            var views = new[]
            {
                new CameraViewSpec("FrontUv", new Vector3(0f, 0f, -1.45f), Vector3.zero, 42f, RenderPassMode.UvChecker),
                new CameraViewSpec("ObliqueNormal", new Vector3(0.8f, 0.35f, -1.25f), Vector3.zero, 42f, RenderPassMode.WorldNormal),
            };
            return new FixtureCase("MirroredTiledUvPatch", mesh, options, views, doubleSided: true);
        }

        public static FixtureCase CreateDoubleWalledSkirt()
        {
            const int radialSegments = 36;
            const int heightSegments = 14;
            const float thickness = 0.0022f;
            var cols = radialSegments + 1;
            var rows = heightSegments + 1;
            var shellVertCount = cols * rows;
            var vertices = new Vector3[shellVertCount * 2];
            var uvs = new Vector2[vertices.Length];
            var tris = new List<int>(radialSegments * heightSegments * 12);

            for (var r = 0; r < rows; r++)
            {
                var v = (float)r / heightSegments;
                var y = 0.35f - v * 0.70f;
                var baseRadius = 0.16f + v * 0.24f;
                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / radialSegments;
                    var angle = c == radialSegments ? 0f : u * Mathf.PI * 2f;
                    var pleat = 0.014f * v * Mathf.Sin(angle * 6f);
                    var outerR = baseRadius + pleat;
                    var innerR = outerR - thickness;
                    var dir = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));

                    var outerIdx = r * cols + c;
                    var innerIdx = shellVertCount + outerIdx;
                    vertices[outerIdx] = new Vector3(dir.x * outerR, y, dir.z * outerR);
                    vertices[innerIdx] = new Vector3(dir.x * innerR, y, dir.z * innerR);
                    uvs[outerIdx] = new Vector2(u, v * 0.48f);
                    uvs[innerIdx] = new Vector2(u, 0.52f + v * 0.48f);
                }
            }

            for (var r = 0; r < heightSegments; r++)
            {
                for (var c = 0; c < radialSegments; c++)
                {
                    var a = r * cols + c;
                    var b = a + 1;
                    var d = a + cols;
                    var e = d + 1;
                    // Outer shell (outward facing)
                    tris.Add(a);
                    tris.Add(b);
                    tris.Add(d);
                    tris.Add(b);
                    tris.Add(e);
                    tris.Add(d);

                    // Inner shell (inward facing)
                    var ia = shellVertCount + a;
                    var ib = shellVertCount + b;
                    var id = shellVertCount + d;
                    var ie = shellVertCount + e;
                    tris.Add(ia);
                    tris.Add(id);
                    tris.Add(ib);
                    tris.Add(ib);
                    tris.Add(id);
                    tris.Add(ie);
                }
            }

            var mesh = BuildMesh("DoubleWalledSkirt", vertices, uvs, tris.ToArray());
            var options = CreateStandardOptions(maxSurfaceDeviation: 0.004f);
            var views = new[]
            {
                new CameraViewSpec("FrontUv", new Vector3(0f, -0.05f, 1.25f), new Vector3(0f, -0.05f, 0f), 42f, RenderPassMode.UvChecker),
                new CameraViewSpec("FrontNormal", new Vector3(0f, -0.05f, 1.25f), new Vector3(0f, -0.05f, 0f), 42f, RenderPassMode.WorldNormal),
                new CameraViewSpec("HemCloseUp", new Vector3(0.45f, -0.45f, 0.55f), new Vector3(0f, -0.28f, 0f), 42f, RenderPassMode.WorldNormal),
            };
            return new FixtureCase("DoubleWalledSkirt", mesh, options, views);
        }

        public static FixtureCase CreateNestedLayers(string name, float gapMeters)
        {
            // Curved torso-like shell pair separated by exact radial gapMeters.
            // Inner "body" mesh has finer, phase-staggered tessellation so chord shrinkage of a simplified
            // outer garment at tight gaps (0.5mm / 2mm) realistically produces poke-through without P4 caps.
            Mesh BuildShell(string meshName, int radialSegments, int heightSegments, float radialOffset, float angleOffset)
            {
                var cols = radialSegments + 1;
                var rows = heightSegments + 1;
                var vertices = new Vector3[cols * rows];
                var uvs = new Vector2[vertices.Length];
                var tris = new int[radialSegments * heightSegments * 6];

                for (var r = 0; r < rows; r++)
                {
                    var v = (float)r / heightSegments;
                    var y = (v - 0.5f) * 0.60f;
                    var bulge = 0.025f * Mathf.Sin(v * Mathf.PI);
                    for (var c = 0; c < cols; c++)
                    {
                        var u = (float)c / radialSegments;
                        var angle = (c == radialSegments ? 0f : u * Mathf.PI * 2f) + angleOffset;
                        var rx = 0.16f + bulge + radialOffset;
                        var rz = 0.12f + bulge * 0.8f + radialOffset;
                        var idx = r * cols + c;
                        vertices[idx] = new Vector3(Mathf.Cos(angle) * rx, y, Mathf.Sin(angle) * rz);
                        uvs[idx] = new Vector2(u, v);
                    }
                }

                var t = 0;
                for (var r = 0; r < heightSegments; r++)
                {
                    for (var c = 0; c < radialSegments; c++)
                    {
                        var a = r * cols + c;
                        var b = a + 1;
                        var d = a + cols;
                        var e = d + 1;
                        tris[t++] = a;
                        tris[t++] = d;
                        tris[t++] = b;
                        tris[t++] = b;
                        tris[t++] = d;
                        tris[t++] = e;
                    }
                }

                return BuildMesh(meshName, vertices, uvs, tris);
            }

            var innerMesh = BuildShell(name + "_Inner", radialSegments: 48, heightSegments: 24, radialOffset: 0f, angleOffset: 0.065f);
            var outerMesh = BuildShell(name + "_Outer", radialSegments: 36, heightSegments: 18, radialOffset: gapMeters, angleOffset: 0f);
            var options = CreateStandardOptions(maxSurfaceDeviation: 0.006f);
            var views = new[]
            {
                new CameraViewSpec("FrontNormal", new Vector3(0f, 0f, 0.90f), Vector3.zero, 40f, RenderPassMode.WorldNormal),
                new CameraViewSpec("ClipCheckFront", new Vector3(0f, 0f, 0.90f), Vector3.zero, 40f, RenderPassMode.ClipCheck),
                new CameraViewSpec("ClipCheckOblique", new Vector3(0.65f, 0.15f, 0.65f), Vector3.zero, 40f, RenderPassMode.ClipCheck),
            };
            return new FixtureCase(name, outerMesh, options, views, innerLayerMesh: innerMesh);
        }

        public static FixtureCase CreateSkinnedBendableTube()
        {
            const int rings = 25;
            const int sides = 20;
            var cols = sides + 1;
            var vertices = new Vector3[rings * cols];
            var uvs = new Vector2[vertices.Length];
            var weights = new BoneWeight[vertices.Length];
            var deltaVertices = new Vector3[vertices.Length];
            var triangles = new int[(rings - 1) * sides * 6];

            for (var r = 0; r < rings; r++)
            {
                var tx = (float)r / (rings - 1);
                var x = (tx - 0.5f) * 1.0f;
                var radius = 0.085f + 0.012f * Mathf.Sin(tx * Mathf.PI * 2f);
                var blend = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((tx - 0.35f) / 0.30f));

                // Active fit blendshape creates a curved silhouette change in the middle and upper segments.
                var fitScale = -0.024f * Mathf.Sin(tx * Mathf.PI) + 0.018f * Mathf.Sin(tx * Mathf.PI * 3f);

                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / sides;
                    var angle = c == sides ? 0f : u * Mathf.PI * 2f;
                    var idx = r * cols + c;
                    var radialDir = new Vector3(0f, Mathf.Cos(angle), Mathf.Sin(angle));
                    vertices[idx] = new Vector3(x, radialDir.y * radius, radialDir.z * radius);
                    uvs[idx] = new Vector2(tx, u);
                    weights[idx] = new BoneWeight
                    {
                        boneIndex0 = 0,
                        weight0 = 1f - blend,
                        boneIndex1 = 1,
                        weight1 = blend,
                    };
                    deltaVertices[idx] = radialDir * fitScale;
                }
            }

            var t = 0;
            for (var r = 0; r < rings - 1; r++)
            {
                for (var c = 0; c < sides; c++)
                {
                    var a = r * cols + c;
                    var b = a + 1;
                    var d = a + cols;
                    var e = d + 1;
                    triangles[t++] = a;
                    triangles[t++] = b;
                    triangles[t++] = d;
                    triangles[t++] = b;
                    triangles[t++] = e;
                    triangles[t++] = d;
                }
            }

            var mesh = BuildMesh("SkinnedBendableTube", vertices, uvs, triangles);
            mesh.boneWeights = weights;
            mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
            mesh.AddBlendShapeFrame("SlimFit", 100f, deltaVertices, null, null);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            var options = MeshSimplifierOptions.ConservativeAvatar;
            options.FaQem.MaxSurfaceDeviation = 0.004f;
            var bentMatrices = new[]
            {
                AboutPivot(Vector3.zero, 37.5f),
                AboutPivot(Vector3.zero, -37.5f),
            };
            var views = new[]
            {
                new CameraViewSpec("RestNormal", new Vector3(0f, 0f, 1.35f), Vector3.zero, 38f, RenderPassMode.WorldNormal),
                new CameraViewSpec("RestUv", new Vector3(0f, 0f, 1.35f), Vector3.zero, 38f, RenderPassMode.UvChecker),
            };
            return new FixtureCase(
                "SkinnedBendableTube",
                mesh,
                options,
                views,
                bentBoneMatrices: bentMatrices,
                activeBlendShapeName: "SlimFit",
                activeBlendShapeWeight: 100f);
        }

        public static FixtureCase CreateSmallEyeletRing()
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            // Curved backing cloth panel (16x16 = 512 tris)
            const int panelCols = 16;
            const int panelRows = 16;
            for (var r = 0; r <= panelRows; r++)
            {
                var v = (float)r / panelRows;
                var y = (v - 0.5f) * 0.60f;
                for (var c = 0; c <= panelCols; c++)
                {
                    var u = (float)c / panelCols;
                    var x = (u - 0.5f) * 0.60f;
                    var z = 0.03f * Mathf.Cos(x * Mathf.PI * 2f) * Mathf.Cos(y * Mathf.PI * 2f);
                    verts.Add(new Vector3(x, y, z));
                    uvs.Add(new Vector2(u * 0.5f, v));
                }
            }

            var stride = panelCols + 1;
            for (var r = 0; r < panelRows; r++)
            {
                for (var c = 0; c < panelCols; c++)
                {
                    var a = r * stride + c;
                    var b = a + 1;
                    var d = a + stride;
                    var e = d + 1;
                    tris.Add(a);
                    tris.Add(b);
                    tris.Add(e);
                    tris.Add(a);
                    tris.Add(e);
                    tris.Add(d);
                }
            }

            // Small eyelet torus ring mounted in front of panel (24 x 10 = 480 tris)
            const int majorSegs = 24;
            const int minorSegs = 10;
            const float majorR = 0.032f;
            const float minorR = 0.008f;
            var ringCenter = new Vector3(0f, 0f, -0.055f);
            var ringBase = verts.Count;
            var minorStride = minorSegs + 1;
            for (var i = 0; i <= majorSegs; i++)
            {
                var u = (float)i / majorSegs;
                var theta = i == majorSegs ? 0f : u * Mathf.PI * 2f;
                var cosT = Mathf.Cos(theta);
                var sinT = Mathf.Sin(theta);
                for (var j = 0; j <= minorSegs; j++)
                {
                    var v = (float)j / minorSegs;
                    var phi = j == minorSegs ? 0f : v * Mathf.PI * 2f;
                    var cosP = Mathf.Cos(phi);
                    var sinP = Mathf.Sin(phi);
                    var r = majorR + minorR * cosP;
                    verts.Add(ringCenter + new Vector3(r * cosT, r * sinT, minorR * sinP));
                    uvs.Add(new Vector2(0.55f + u * 0.40f, v));
                }
            }

            for (var i = 0; i < majorSegs; i++)
            {
                for (var j = 0; j < minorSegs; j++)
                {
                    var a = ringBase + i * minorStride + j;
                    var b = a + 1;
                    var d = a + minorStride;
                    var e = d + 1;
                    tris.Add(a);
                    tris.Add(d);
                    tris.Add(b);
                    tris.Add(b);
                    tris.Add(d);
                    tris.Add(e);
                }
            }

            var mesh = BuildMesh("SmallEyeletRing", verts.ToArray(), uvs.ToArray(), tris.ToArray());
            var options = CreateStandardOptions(maxSurfaceDeviation: 0.005f);
            var views = new[]
            {
                new CameraViewSpec("OverviewNormal", new Vector3(0f, 0f, -0.95f), Vector3.zero, 42f, RenderPassMode.WorldNormal),
                new CameraViewSpec("EyeletCloseUp", new Vector3(0f, 0f, -0.22f), ringCenter, 36f, RenderPassMode.WorldNormal),
            };
            return new FixtureCase("SmallEyeletRing", mesh, options, views, doubleSided: true);
        }

        public static FixtureCase CreateOpenStrapTip()
        {
            // Narrow curved strap ribbon with rounded open tip (reproduces Jacket strap-tip opening when PreserveBorderEdges is OFF).
            const int lengthSegs = 24;
            const int widthSegs = 6;
            var cols = widthSegs + 1;
            var rows = lengthSegs + 1;
            var vertices = new Vector3[cols * rows];
            var uvs = new Vector2[vertices.Length];
            var tris = new int[lengthSegs * widthSegs * 6];

            for (var r = 0; r < rows; r++)
            {
                var v = (float)r / lengthSegs;
                var y = (v - 0.5f) * 0.85f;
                // Taper toward the rounded strap tip at v == 1
                var tipFactor = v > 0.78f ? Mathf.Cos(((v - 0.78f) / 0.22f) * Mathf.PI * 0.42f) : 1f;
                var halfWidth = 0.075f * tipFactor;
                var archZ = 0.06f * Mathf.Sin(v * Mathf.PI);

                for (var c = 0; c < cols; c++)
                {
                    var u = (float)c / widthSegs;
                    var x = (u - 0.5f) * 2f * halfWidth;
                    var crossZ = 0.008f * Mathf.Cos((u - 0.5f) * Mathf.PI);
                    var idx = r * cols + c;
                    vertices[idx] = new Vector3(x, y, archZ + crossZ);
                    uvs[idx] = new Vector2(u, v);
                }
            }

            var t = 0;
            for (var r = 0; r < lengthSegs; r++)
            {
                for (var c = 0; c < widthSegs; c++)
                {
                    var a = r * cols + c;
                    var b = a + 1;
                    var d = a + cols;
                    var e = d + 1;
                    tris[t++] = a;
                    tris[t++] = b;
                    tris[t++] = e;
                    tris[t++] = a;
                    tris[t++] = e;
                    tris[t++] = d;
                }
            }

            var mesh = BuildMesh("OpenStrapTip", vertices, uvs, tris);
            var options = CreateStandardOptions(maxSurfaceDeviation: 0.006f);
            var views = new[]
            {
                new CameraViewSpec("FrontNormal", new Vector3(0f, 0f, -1.15f), Vector3.zero, 44f, RenderPassMode.WorldNormal),
                new CameraViewSpec("TipCloseUp", new Vector3(0f, 0.32f, -0.45f), new Vector3(0f, 0.32f, 0.02f), 40f, RenderPassMode.WorldNormal),
            };
            return new FixtureCase("OpenStrapTip", mesh, options, views, doubleSided: true);
        }

        private static MeshSimplifierOptions CreateStandardOptions(float maxSurfaceDeviation)
        {
            var options = MeshSimplifierOptions.Default;
            options.FaQem.MaxSurfaceDeviation = maxSurfaceDeviation;
            return options;
        }

        private static Mesh BuildMesh(string name, Vector3[] vertices, Vector2[] uvs, int[] triangles)
        {
            var mesh = new Mesh
            {
                name = name,
                vertices = vertices,
                uv = uvs,
                triangles = triangles,
            };
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Matrix4x4 AboutPivot(Vector3 pivot, float degrees)
        {
            return Matrix4x4.Translate(pivot)
                * Matrix4x4.Rotate(Quaternion.Euler(0f, 0f, degrees))
                * Matrix4x4.Translate(-pivot);
        }
    }
}
