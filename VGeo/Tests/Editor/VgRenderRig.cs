using System;
using System.Collections.Generic;
using NUnit.Framework;
using VGeo.Editor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using Object = UnityEngine.Object;

namespace VGeo.Tests
{
    /// <summary>
    /// Minimal HDRP render setup for image tests, placed far above anything in the open scene:
    /// procedural VG rocks, a directional light, fixed exposure, a camera without TAA rendering
    /// into a RenderTexture through RenderPipeline.SubmitRenderRequest. Restores the VG settings
    /// it changes on Dispose.
    /// </summary>
    sealed class VgRenderRig : IDisposable
    {
        public static readonly Vector3 Origin = new Vector3(0, 5000, 0);

        readonly List<Object> m_Objects = new List<Object>();
        readonly VirtualGeometrySettings m_Settings = VirtualGeometrySettings.Active;
        readonly Mesh m_SourceMesh;
        FullScreenDebugMode m_SavedDebugMode = FullScreenDebugMode.None;
        bool m_DebugModeSet;
        readonly bool m_SavedVis, m_SavedOcclusion, m_SavedSoftware, m_SavedShadowRaster, m_SavedStreaming, m_SavedPulled, m_SavedAsync;
        readonly int m_SavedPool;
        readonly VgShadowReceiverCulling m_SavedReceivers;
        readonly float m_SavedError, m_SavedThreshold;
        readonly VgDebugView m_SavedDebug;
        readonly RenderTexture m_Target;
        readonly List<Light> m_MutedLights = new List<Light>();
        readonly VirtualGeometryMesh m_Mesh;
        readonly Material[] m_Materials;

        public readonly Camera Camera;
        public readonly Light Light;

        public static void RequireHdrp()
        {
            if (!(GraphicsSettings.currentRenderPipeline is HDRenderPipelineAsset))
                Assert.Ignore("requires HDRP");
            if (!NativeBuilder.IsAvailable)
                Assert.Ignore(NativeBuilder.LoadError);
        }

        public static Material NewLit(Color color)
        {
            var m = new Material(Shader.Find("HDRP/Lit"));
            m.SetColor("_BaseColor", color);
            HDMaterial.ValidateMaterial(m);
            return m;
        }

        public VgRenderRig(int width = 640, int height = 360)
        {
            m_SavedVis = m_Settings.visibilityBuffer;
            m_SavedOcclusion = m_Settings.occlusionCulling;
            m_SavedError = m_Settings.pixelError;
            m_SavedSoftware = m_Settings.softwareRaster;
            m_SavedThreshold = m_Settings.swRasterThreshold;
            m_SavedDebug = m_Settings.debugView;
            m_SavedShadowRaster = m_Settings.shadowRaster;
            m_SavedReceivers = m_Settings.shadowReceiverCulling;
            m_SavedStreaming = m_Settings.streaming;
            m_SavedPool = m_Settings.streamingPoolMB;
            m_SavedPulled = m_Settings.pulledMaterials;
            m_SavedAsync = UnityEditor.ShaderUtil.allowAsyncCompilation;
            UnityEditor.ShaderUtil.allowAsyncCompilation = false; // generated VG variants must be ready in the first frame
            m_Settings.pixelError = 1f;
            m_Settings.streaming = false; // every page resident; streaming tests switch it on (RenderStreamed)
            m_Settings.debugView = VgDebugView.None;

            var mesh = ProceduralRock.Create(6, 11);
            m_Objects.Add(mesh);
            m_SourceMesh = mesh;
            m_Mesh = VirtualGeometryBuilder.Build(mesh, new VgMeshBuildSettings(), out string error);
            Assert.IsNotNull(m_Mesh, error);
            m_Objects.Add(m_Mesh);
            m_Materials = new[] { NewLit(new Color(0.8f, 0.5f, 0.3f)), NewLit(new Color(0.3f, 0.6f, 0.3f)) };
            m_Objects.AddRange(m_Materials);

            var lightGo = Track(new GameObject("VG test light"));
            lightGo.transform.rotation = Quaternion.Euler(40, 30, 0);
            Light = lightGo.AddComponent<Light>();
            Light.type = LightType.Directional;
            lightGo.AddComponent<HDAdditionalLightData>();

            var volumeGo = Track(new GameObject("VG test volume"));
            var volume = volumeGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 10000;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            m_Objects.Add(profile);
            var exposure = profile.Add<Exposure>(true);
            exposure.mode.Override(ExposureMode.Fixed);
            exposure.fixedExposure.Override(10f);
            volume.sharedProfile = profile;

            var camGo = Track(new GameObject("VG test camera"));
            Camera = camGo.AddComponent<Camera>();
            Camera.nearClipPlane = 0.05f;
            Camera.farClipPlane = 100f;
            Camera.enabled = false;
            var hdCam = camGo.AddComponent<HDAdditionalCameraData>();
            hdCam.antialiasing = HDAdditionalCameraData.AntialiasingMode.None;
            hdCam.dithering = false; // per-frame noise would dominate image comparisons

            m_Target = new RenderTexture(width, height, 24, GraphicsFormat.R8G8B8A8_SRGB);
        }

        GameObject Track(GameObject go)
        {
            go.hideFlags = HideFlags.DontSave;
            m_Objects.Add(go);
            return go;
        }

        public VirtualGeometryMesh Mesh => m_Mesh;
        public Mesh SourceMesh => m_SourceMesh;

        public VirtualGeometryRenderer AddRock(Vector3 offset, float scale, VirtualGeometryMesh mesh = null)
        {
            var go = Track(new GameObject("VG test rock"));
            go.transform.position = Origin + offset;
            go.transform.localScale = Vector3.one * scale;
            var rock = go.AddComponent<VirtualGeometryRenderer>();
            rock.SharedMaterials = m_Materials;
            rock.Mesh = mesh != null ? mesh : m_Mesh;
            return rock;
        }

        /// <summary>The rig's rock as a regular MeshRenderer (reference for VG images).</summary>
        public MeshRenderer AddMeshRock(Vector3 offset, float scale)
        {
            var go = Track(new GameObject("VG test mesh rock"));
            go.transform.position = Origin + offset;
            go.transform.localScale = Vector3.one * scale;
            go.AddComponent<MeshFilter>().sharedMesh = m_SourceMesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterials = m_Materials;
            r.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            return r;
        }

        /// <summary>HDRP full-screen debug view (e.g. motion vectors); restored on Dispose.</summary>
        public void SetFullScreenDebug(FullScreenDebugMode mode)
        {
            var debug = (RenderPipelineManager.currentPipeline as HDRenderPipeline)?.debugDisplaySettings;
            if (debug == null)
                Assert.Ignore("no HDRP debug display settings");
            if (!m_DebugModeSet)
            {
                m_SavedDebugMode = debug.data.fullScreenDebugMode;
                m_DebugModeSet = true;
            }
            debug.SetFullScreenDebugMode(mode);
        }

        public GameObject AddWall(Vector3 offset, Vector3 size)
        {
            var go = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            go.transform.position = Origin + offset;
            go.transform.localScale = size;
            go.GetComponent<Renderer>().sharedMaterial = m_Materials[0];
            return go;
        }

        /// <summary>
        /// Soft shadows from the rig's light. HDRP supports one shadowed directional light, so other
        /// directional lights of the open scene are disabled until Dispose.
        /// </summary>
        public void EnableShadows()
        {
            foreach (var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l != Light && l.type == LightType.Directional && l.enabled)
                {
                    m_MutedLights.Add(l);
                    l.enabled = false;
                }
            // the rig's own light takes over the scene sun's intensity (exposure is fixed)
            Light.intensity = m_MutedLights.Count > 0 ? m_MutedLights[0].intensity : 3000f;
            Light.shadows = LightShadows.Soft;
        }

        /// <summary>Regular MeshRenderer ground (shadow receiver) centred below the origin.</summary>
        public GameObject AddGround(float size)
        {
            var go = AddWall(new Vector3(0f, -0.55f, 0f), new Vector3(size, 0.1f, size));
            go.name = "VG test ground";
            return go;
        }

        public void LookFrom(Vector3 offset, Vector3 target)
        {
            Camera.transform.position = Origin + offset;
            Camera.transform.LookAt(Origin + target);
        }

        /// <summary>Renders `frames` frames and returns the last one.</summary>
        public Color32[] Render(int frames = 1)
        {
            var request = new RenderPipeline.StandardRequest { destination = m_Target };
            for (int i = 0; i < frames; ++i)
                RenderPipeline.SubmitRenderRequest(Camera, request);

            var prev = RenderTexture.active;
            RenderTexture.active = m_Target;
            var tex = new Texture2D(m_Target.width, m_Target.height, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, m_Target.width, m_Target.height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            var pixels = tex.GetPixels32();
            Object.DestroyImmediate(tex);
            return pixels;
        }

        /// <summary>
        /// Renders one frame at a time, waiting for streaming feedback and page reads in between,
        /// until two consecutive frames neither start, upload nor wait for any page load (M7).
        /// Returns the last frame; `frames` = frames rendered.
        /// </summary>
        public Color32[] RenderStreamed(int maxFrames, out int frames)
        {
            Color32[] image = null;
            int quiet = 0;
            for (frames = 1; frames <= maxFrames; ++frames)
            {
                image = Render(1);
                var world = VgWorld.Instance;
                if (world == null)
                    continue;
                world.WaitForStreaming();
                var st = world.StreamingStats;
                bool idle = st.loadsStarted == 0 && st.loadingPages == 0 && st.pagesUploaded == 0;
                quiet = idle && frames > 2 ? quiet + 1 : 0;
                if (quiet >= 2)
                    break;
            }
            return image;
        }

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

        /// <summary>Writes an image to Temp/VGeoTests/`name`.png (inspection of test renders).</summary>
        public void Save(Color32[] pixels, string name)
        {
            var tex = new Texture2D(m_Target.width, m_Target.height, TextureFormat.RGBA32, false);
            tex.SetPixels32(pixels);
            tex.Apply();
            System.IO.Directory.CreateDirectory("Temp/VGeoTests");
            System.IO.File.WriteAllBytes($"Temp/VGeoTests/{name}.png", tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
        }

        public static int Coverage(Color32[] a)
        {
            int covered = 0;
            foreach (var c in a)
                if (c.r + c.g + c.b > 0)
                    covered++;
            return covered;
        }

        public void Dispose()
        {
            m_Settings.visibilityBuffer = m_SavedVis;
            m_Settings.occlusionCulling = m_SavedOcclusion;
            m_Settings.pixelError = m_SavedError;
            m_Settings.softwareRaster = m_SavedSoftware;
            m_Settings.swRasterThreshold = m_SavedThreshold;
            m_Settings.debugView = m_SavedDebug;
            m_Settings.shadowRaster = m_SavedShadowRaster;
            m_Settings.shadowReceiverCulling = m_SavedReceivers;
            m_Settings.streaming = m_SavedStreaming;
            m_Settings.streamingPoolMB = m_SavedPool;
            m_Settings.pulledMaterials = m_SavedPulled;
            UnityEditor.ShaderUtil.allowAsyncCompilation = m_SavedAsync;
            VgWorld.DebugSlotLimit = 0;
            if (m_DebugModeSet)
                (RenderPipelineManager.currentPipeline as HDRenderPipeline)?.debugDisplaySettings.SetFullScreenDebugMode(m_SavedDebugMode);
            foreach (var light in m_MutedLights)
                if (light != null)
                    light.enabled = true;
            for (int i = m_Objects.Count - 1; i >= 0; --i)
                if (m_Objects[i] != null)
                    Object.DestroyImmediate(m_Objects[i]);
            m_Target.Release();
            Object.DestroyImmediate(m_Target);
        }
    }
}
