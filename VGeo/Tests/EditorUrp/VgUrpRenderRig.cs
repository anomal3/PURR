using System;
using System.Collections.Generic;
using NUnit.Framework;
using VGeo.Editor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEditor.Rendering.Universal.ShaderGUI;
using Object = UnityEngine.Object;

namespace VGeo.Tests
{
    /// <summary>Renderer setups the URP tests run with.</summary>
    public enum VgUrpMode
    {
        Forward,
        ForwardPlus,
        /// <summary>Forward+ with a forced depth prepass (depth priming).</summary>
        ForwardPlusPrimed,
        Deferred,
    }

    /// <summary>
    /// Minimal URP render setup for image tests (VgRenderRig's counterpart), placed far above anything in the open scene:
    /// procedural VG rocks and walls, one directional light, a camera without anti-aliasing and post-processing rendering
    /// into a RenderTexture through RenderPipeline.SubmitRenderRequest. Independent of the project's settings: it renders
    /// with a URP asset and renderer of its own. Dispose restores the pipeline assets and the VG settings.
    /// </summary>
    sealed class VgUrpRenderRig : IDisposable
    {
        public static readonly Vector3 Origin = new Vector3(0, 5000, 0);
        const string k_CameraName = "VG URP test camera";

        // Without post-processing URP draws an offscreen forward camera straight into its target, which the visibility buffer
        // does not support ("renders to the back buffer"): this empty pass asks for the usual camera textures.
        sealed class ForceIntermediatePass : ScriptableRenderPass
        {
            public ForceIntermediatePass()
            {
                requiresIntermediateTexture = true;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
            }
        }

        readonly List<Object> m_Objects = new List<Object>();
        readonly VirtualGeometrySettings m_Settings = VirtualGeometrySettings.Active;
        readonly string m_SavedSettings;
        readonly bool m_SavedAsync;
        readonly RenderPipelineAsset m_SavedDefaultPipeline, m_SavedQualityPipeline;
        readonly ForceIntermediatePass m_ForceIntermediate = new ForceIntermediatePass();
        readonly RenderTexture m_Target, m_Resolved;
        readonly VirtualGeometryMesh m_Rock, m_Box;
        readonly Material[] m_Materials;
        readonly Material m_WallMaterial;

        public readonly Camera Camera;
        public readonly Light Light;

        public static void Require()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("requires a graphics device (no -nographics)");
            if (!NativeBuilder.IsAvailable)
                Assert.Ignore(NativeBuilder.LoadError);
            if (VirtualGeometrySettings.Active.MobileProfileApplied)
                Assert.Ignore("the visibility buffer is off in the mobile profile");
        }

        public VgUrpRenderRig(VgUrpMode mode = VgUrpMode.ForwardPlus, int width = 640, int height = 360, int msaa = 1)
        {
            m_SavedSettings = JsonUtility.ToJson(m_Settings);
            m_SavedAsync = UnityEditor.ShaderUtil.allowAsyncCompilation;
            m_SavedDefaultPipeline = GraphicsSettings.defaultRenderPipeline;
            m_SavedQualityPipeline = QualitySettings.renderPipeline;
            try
            {
                UnityEditor.ShaderUtil.allowAsyncCompilation = false; // every variant must be ready in its first frame
                ApplySettings(m_Settings);
                CreatePipeline(mode, msaa);

                var rock = ProceduralRock.Create(6, 11);
                m_Objects.Add(rock);
                m_Rock = BuildMesh(rock);
                m_Box = BuildMesh(Resources.GetBuiltinResource<Mesh>("Cube.fbx")); // 12 triangles: large ones on screen
                m_Materials = new[] { NewLit(new Color(0.8f, 0.5f, 0.3f)), NewLit(new Color(0.3f, 0.6f, 0.3f)) };
                m_WallMaterial = NewLit(new Color(0.35f, 0.4f, 0.7f));

                var lightGo = Track(new GameObject("VG URP test light"));
                lightGo.transform.rotation = Quaternion.Euler(40, 30, 0);
                Light = lightGo.AddComponent<Light>();
                Light.type = LightType.Directional;
                Light.intensity = 2f;
                Light.shadows = LightShadows.None;

                var camGo = Track(new GameObject(k_CameraName));
                Camera = camGo.AddComponent<Camera>();
                Camera.nearClipPlane = 0.05f;
                Camera.farClipPlane = 100f;
                Camera.fieldOfView = 60f;
                Camera.clearFlags = CameraClearFlags.SolidColor;
                Camera.backgroundColor = Color.black;
                Camera.allowMSAA = msaa > 1;
                Camera.allowDynamicResolution = false;
                Camera.enabled = false;
                var data = Camera.GetUniversalAdditionalCameraData();
                data.renderPostProcessing = false;
                data.antialiasing = AntialiasingMode.None;
                data.dithering = false; // per-frame noise would dominate image comparisons
                data.volumeLayerMask = 0; // no volumes of the open scene

                // offscreen cameras take their sample count from the target
                m_Target = new RenderTexture(width, height, 24, GraphicsFormat.R8G8B8A8_SRGB) { antiAliasing = msaa };
                m_Resolved = new RenderTexture(width, height, 0, GraphicsFormat.R8G8B8A8_SRGB);

                RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // the settings the tests rely on, whatever the project's asset holds
        static void ApplySettings(VirtualGeometrySettings s)
        {
            s.pixelError = 1f;
            s.streaming = false; // every page resident
            s.pulledMaterials = false;
            s.visibilityBuffer = true;
            s.directRaster = VgDirectRaster.Hybrid;
            s.directTrianglePixels = 16f;
            s.softwareRaster = false;
            s.virtualShadowMaps = false;
            s.sunShadowClipmap = VgSunClipmapMode.Off;
            s.occlusionCulling = true;
            s.occlusionExpanded = true;
            s.occlusionAutoThrottle = false; // the counters of every frame are checked
            s.occlusionMinHiddenClusters = 10; // (the scenes are small)
            s.occlusionFromMeshRenderers = true;
            s.occluderLayers = ~0;
            s.occluderAlphaTested = false;
            s.debugView = VgDebugView.None;
            s.disableConeCulling = false;
            s.freezeCulling = false;
            s.debugStopAfterStage = 0;
        }

        void CreatePipeline(VgUrpMode mode, int msaa)
        {
            var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
            renderer.name = "VG URP test renderer";
            m_Objects.Add(renderer);
            renderer.renderingMode = mode switch
            {
                VgUrpMode.Forward => RenderingMode.Forward,
                VgUrpMode.Deferred => RenderingMode.Deferred,
                _ => RenderingMode.ForwardPlus,
            };
            renderer.depthPrimingMode = mode == VgUrpMode.ForwardPlusPrimed ? DepthPrimingMode.Forced : DepthPrimingMode.Disabled;

            var asset = UniversalRenderPipelineAsset.Create(renderer);
            asset.name = "VG URP test pipeline";
            m_Objects.Add(asset);
            asset.supportsHDR = true;
            asset.msaaSampleCount = msaa;
            asset.renderScale = 1f;
            asset.supportsCameraDepthTexture = false;
            asset.supportsCameraOpaqueTexture = false;
            GraphicsSettings.defaultRenderPipeline = asset;
            QualitySettings.renderPipeline = asset;
        }

        void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (camera != null && camera == Camera)
                camera.GetUniversalAdditionalCameraData().scriptableRenderer?.EnqueuePass(m_ForceIntermediate);
        }

        VirtualGeometryMesh BuildMesh(Mesh source)
        {
            Assert.IsNotNull(source, "no source mesh");
            var mesh = VirtualGeometryBuilder.Build(source, new VgMeshBuildSettings(), out string error);
            Assert.IsNotNull(mesh, error);
            m_Objects.Add(mesh);
            return mesh;
        }

        GameObject Track(GameObject go)
        {
            go.hideFlags = HideFlags.DontSave;
            m_Objects.Add(go);
            return go;
        }

        // ---------------------------------------------------------------------------------------
        // Materials

        Material NewMaterial(string shaderName, Color color)
        {
            var shader = Shader.Find(shaderName);
            Assert.IsNotNull(shader, $"shader '{shaderName}' not found");
            var m = new Material(shader);
            m_Objects.Add(m);
            m.SetColor("_BaseColor", color);
            return m;
        }

        /// <summary>Opaque PURR/Lit (visibility buffer and resolve).</summary>
        public Material NewLit(Color color)
        {
            var m = NewMaterial("PURR/Lit", color);
            m.SetFloat("_Smoothness", 0.2f);
            PurrLitShaderGUI.SetupMaterial(m);
            return m;
        }

        /// <summary>PURR/Lit with alpha clipping (checkerboard holes): expanded, no resolve.</summary>
        public Material NewAlphaTested(Color color)
        {
            const int size = 64;
            var holes = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
            m_Objects.Add(holes);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; ++y)
                for (int x = 0; x < size; ++x)
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(((x / 4 + y / 4) & 1) == 0 ? 255 : 0));
            holes.SetPixels32(pixels);
            holes.Apply();

            var m = NewMaterial("PURR/Lit", color);
            m.SetTexture("_BaseColorMap", holes);
            m.SetFloat("_Smoothness", 0.2f);
            m.SetFloat("_AlphaCutoffEnable", 1f);
            m.SetFloat("_AlphaCutoff", 0.5f);
            PurrLitShaderGUI.SetupMaterial(m);
            return m;
        }

        /// <summary>Transparent PURR/Lit: expanded, sorted.</summary>
        public Material NewTransparent(Color color)
        {
            var m = NewMaterial("PURR/Lit", color);
            m.SetFloat("_Smoothness", 0.2f);
            m.SetFloat("_SurfaceType", 1f);
            PurrLitShaderGUI.SetupMaterial(m);
            return m;
        }

        /// <summary>URP Simple Lit: opaque without a resolve shader, always expanded.</summary>
        public Material NewSimpleLit(Color color) => NewMaterial("Universal Render Pipeline/Simple Lit", color);

        // ---------------------------------------------------------------------------------------
        // Scene

        /// <summary>A dense rock (80K triangles, two submeshes).</summary>
        public VirtualGeometryRenderer AddRock(Vector3 offset, float scale, Material[] materials = null)
        {
            return AddVg("VG URP test rock", m_Rock, offset, Vector3.one * scale, materials ?? m_Materials);
        }

        /// <summary>A virtual geometry box of 12 large triangles (hybrid direct raster: expanded when it is large on screen).</summary>
        public VirtualGeometryRenderer AddVgBox(Vector3 offset, Vector3 size, Material material = null)
        {
            return AddVg("VG URP test box", m_Box, offset, size, new[] { material != null ? material : m_WallMaterial });
        }

        /// <summary>The same box as a regular MeshRenderer.</summary>
        public GameObject AddMeshBox(Vector3 offset, Vector3 size)
        {
            var go = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            go.name = "VG URP test mesh box";
            go.transform.position = Origin + offset;
            go.transform.localScale = size;
            go.GetComponent<Renderer>().sharedMaterial = m_WallMaterial;
            return go;
        }

        VirtualGeometryRenderer AddVg(string name, VirtualGeometryMesh mesh, Vector3 offset, Vector3 scale, Material[] materials)
        {
            var go = Track(new GameObject(name));
            go.transform.position = Origin + offset;
            go.transform.localScale = scale;
            var vg = go.AddComponent<VirtualGeometryRenderer>();
            vg.SharedMaterials = materials;
            vg.Mesh = mesh;
            if (VgWorld.Instance == null)
                Assert.Ignore("virtual geometry is not supported on this device");
            return vg;
        }

        public void LookFrom(Vector3 offset, Vector3 target)
        {
            Camera.transform.position = Origin + offset;
            Camera.transform.LookAt(Origin + target);
        }

        // ---------------------------------------------------------------------------------------
        // Rendering

        /// <summary>Renders `frames` frames and returns the last one.</summary>
        public Color32[] Render(int frames = 1)
        {
            var request = new RenderPipeline.StandardRequest { destination = m_Target };
            for (int i = 0; i < frames; ++i)
                RenderPipeline.SubmitRenderRequest(Camera, request);

            var prev = RenderTexture.active;
            var source = m_Target;
            if (m_Target.antiAliasing > 1)
            {
                Graphics.Blit(m_Target, m_Resolved);
                source = m_Resolved;
            }
            RenderTexture.active = source;
            var tex = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            var pixels = tex.GetPixels32();
            Object.DestroyImmediate(tex);
            return pixels;
        }

        /// <summary>One frame whose GPU statistics have arrived when it returns (VgWorld.LastFrameStats, the occlusion throttle).</summary>
        public Color32[] RenderMeasured()
        {
            AsyncGPUReadback.WaitAllRequests(); // a pending readback of an earlier frame would skip this frame's
            var image = Render(1);
            AsyncGPUReadback.WaitAllRequests();
            return image;
        }

        /// <summary>The camera's statistics of the last measured frame (RenderMeasured).</summary>
        public VgViewStats Stats
        {
            get
            {
                if (VgWorld.Instance != null)
                    foreach (var s in VgWorld.Instance.LastFrameStats)
                        if (s.name == k_CameraName)
                            return s;
                return default;
            }
        }

        /// <summary>Clusters drawn by the camera in the last measured frame (both phases).</summary>
        public int DrawnClusters
        {
            get
            {
                var s = Stats;
                return s.visibleClusters + s.phase2Clusters;
            }
        }

        /// <summary>VgWorld.DebugReadOcclusion of the rig's camera; (-1, -1) without two-phase occlusion.</summary>
        public (int deferred, int recovered) Occlusion => VgWorld.Instance != null ? VgWorld.Instance.DebugReadOcclusion(Camera) : (-1, -1);

        /// <summary>Mean absolute difference (0..255) and the number of pixels differing by more than `threshold`.</summary>
        public static (double mean, int above) Compare(Color32[] a, Color32[] b, int threshold)
        {
            double sum = 0;
            int above = 0;
            for (int i = 0; i < a.Length; ++i)
            {
                int d = Mathf.Max(Mathf.Abs(a[i].r - b[i].r), Mathf.Max(Mathf.Abs(a[i].g - b[i].g), Mathf.Abs(a[i].b - b[i].b)));
                sum += d;
                if (d > threshold)
                    above++;
            }
            return (sum / a.Length, above);
        }

        public static int Coverage(Color32[] a)
        {
            int covered = 0;
            foreach (var c in a)
                if (c.r + c.g + c.b > 0)
                    covered++;
            return covered;
        }

        /// <summary>Where Save writes: Temp/VGeoTests; in batch mode Logs/VGeoTests (Unity deletes Temp when it quits).</summary>
        public static string ImageFolder => Application.isBatchMode ? "Logs/VGeoTests" : "Temp/VGeoTests";

        /// <summary>Writes an image to `name`.png in ImageFolder (inspection of test renders).</summary>
        public void Save(Color32[] pixels, string name)
        {
            foreach (char c in System.IO.Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            var tex = new Texture2D(m_Target.width, m_Target.height, TextureFormat.RGBA32, false);
            tex.SetPixels32(pixels);
            tex.Apply();
            System.IO.Directory.CreateDirectory(ImageFolder);
            System.IO.File.WriteAllBytes($"{ImageFolder}/{name}.png", tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
        }

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            for (int i = m_Objects.Count - 1; i >= 0; --i)
                if (m_Objects[i] is GameObject go && go != null)
                    Object.DestroyImmediate(go);
            // the pipeline goes before its asset
            QualitySettings.renderPipeline = m_SavedQualityPipeline;
            GraphicsSettings.defaultRenderPipeline = m_SavedDefaultPipeline;
            for (int i = m_Objects.Count - 1; i >= 0; --i)
                if (m_Objects[i] != null)
                    Object.DestroyImmediate(m_Objects[i]);
            m_Objects.Clear();
            foreach (var rt in new[] { m_Target, m_Resolved })
                if (rt != null)
                {
                    rt.Release();
                    Object.DestroyImmediate(rt);
                }
            JsonUtility.FromJsonOverwrite(m_SavedSettings, m_Settings);
            UnityEditor.ShaderUtil.allowAsyncCompilation = m_SavedAsync;
        }
    }
}
