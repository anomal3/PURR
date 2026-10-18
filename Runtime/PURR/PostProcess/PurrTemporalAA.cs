using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: PURR TAA - HDRP's temporal antialiasing in the slot of URP's TAA resolve (URP's jitter, motion vectors and
    /// depth): anti-flicker, history sharpening, speed rejection, Blackman-Harris central filter and HDRP's sharpening
    /// (<see cref="PurrTemporalAntiAliasing"/>). Each camera keeps its own history (colour and motion length, ping-pong)
    /// written in the resolve pass itself. XR cameras keep URP's TAA.
    /// </summary>
    internal static class PurrTemporalAA
    {
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR TAA");
        static readonly int s_HistoryId = Shader.PropertyToID("_PurrTaaHistory");
        static readonly int s_VelocityHistoryId = Shader.PropertyToID("_PurrTaaVelocityHistory");
        static readonly int s_MotionVectorsId = Shader.PropertyToID("_PurrTaaMotionVectors");
        static readonly int s_DepthId = Shader.PropertyToID("_PurrTaaDepth");
        static readonly int s_Params0Id = Shader.PropertyToID("_PurrTaaParams0");
        static readonly int s_Params1Id = Shader.PropertyToID("_PurrTaaParams1");
        static readonly int s_Params2Id = Shader.PropertyToID("_PurrTaaParams2");
        static readonly int s_SizeId = Shader.PropertyToID("_PurrTaaSize");
        static readonly int s_FilterWeightsId = Shader.PropertyToID("_PurrTaaFilterWeights");

        static readonly Vector2[] s_Offsets =
        {
            new Vector2(0f, 1f), new Vector2(1f, 0f), new Vector2(-1f, 0f), new Vector2(0f, -1f),
            new Vector2(1f, 1f), new Vector2(1f, -1f), new Vector2(-1f, 1f), new Vector2(-1f, -1f),
        };

        sealed class History
        {
            public readonly RTHandle[] color = new RTHandle[2], velocity = new RTHandle[2];
            public int current, width, height, lastFrame = -1;
            public bool valid;
            public Matrix4x4 frameView, frameProjection; // the camera of the frame's first render

            public void Release()
            {
                for (int i = 0; i < 2; ++i)
                {
                    color[i]?.Release();
                    velocity[i]?.Release();
                    color[i] = velocity[i] = null;
                }
                valid = false;
            }
        }

        static readonly Dictionary<Camera, History> s_Histories = new Dictionary<Camera, History>();
        static readonly List<Camera> s_Dead = new List<Camera>();
        static Material s_Material;

        static Material Material
        {
            get
            {
                if (s_Material == null)
                {
                    var shader = Resources.Load<Shader>("PurrTemporalAA");
                    if (shader != null && shader.isSupported)
                        s_Material = CoreUtils.CreateEngineMaterial(shader);
                }
                return s_Material;
            }
        }

        /// <summary>Whether PURR TAA resolves this camera's TAA (else URP's).</summary>
        internal static bool Active(UniversalCameraData cameraData) =>
            PurrRenderFeatures.Current.temporalAA && !cameraData.xr.enabled && Material != null;

        internal static void Cleanup()
        {
            foreach (var h in s_Histories.Values)
                h.Release();
            s_Histories.Clear();
            CoreUtils.Destroy(s_Material);
            s_Material = null;
        }

        static bool SameMatrix(in Matrix4x4 a, in Matrix4x4 b)
        {
            for (int i = 0; i < 16; ++i)
                if (Mathf.Abs(a[i] - b[i]) > 1e-5f)
                    return false;
            return true;
        }

        static History HistoryFor(Camera camera, int width, int height)
        {
            s_Dead.Clear();
            foreach (var kv in s_Histories)
                if (kv.Key == null)
                    s_Dead.Add(kv.Key);
            foreach (var c in s_Dead)
            {
                s_Histories[c].Release();
                s_Histories.Remove(c);
            }

            if (!s_Histories.TryGetValue(camera, out var h))
                s_Histories[camera] = h = new History();
            if (h.color[0] == null || h.width != width || h.height != height)
            {
                h.Release();
                for (int i = 0; i < 2; ++i)
                {
                    h.color[i] = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, filterMode: FilterMode.Bilinear,
                        wrapMode: TextureWrapMode.Clamp, dimension: TextureDimension.Tex2D, name: $"PURR TAA History {i} {camera.name}");
                    h.velocity[i] = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R16_SFloat, filterMode: FilterMode.Bilinear,
                        wrapMode: TextureWrapMode.Clamp, dimension: TextureDimension.Tex2D, name: $"PURR TAA Motion {i} {camera.name}");
                }
                h.width = width;
                h.height = height;
            }
            return h;
        }

        class PassData
        {
            internal Material material;
            internal TextureHandle source, depth, motionVectors, history, velocityHistory;
            internal Vector4 params0, params1, params2, size;
            internal readonly Vector4[] filterWeights = new Vector4[2];
            internal bool bilinearHistory, antiRinging, speedRejection, historyContrast;
        }

        /// <summary>Debugging: when set, each frame's motion vector texture is copied into it (the last camera's).</summary>
        public static RenderTexture debugMotionCopy;

        class DebugCopyData
        {
            internal TextureHandle motionVectors;
        }

        internal static void Render(RenderGraph renderGraph, UniversalCameraData cameraData, in TextureHandle source, in TextureHandle depth,
            in TextureHandle motionVectors, in TextureHandle destination)
        {
            var desc = source.GetDescriptor(renderGraph);
            int width = desc.width, height = desc.height;
            var camera = cameraData.camera;
            var history = HistoryFor(camera, width, height);

            // a new frame swaps the histories; the same frame rendered again (paused editor, a script's extra Camera.Render)
            // resolves against the same one with the same motion vectors - URP updates its motion matrices once per frame.
            // Rendered again from elsewhere (a script moved the camera within the frame) nothing reprojects that history:
            // it starts over (resolved against the last frame's view it drew dark dashes along every edge)
            bool newFrame = history.lastFrame != Time.frameCount;
            Matrix4x4 view = camera.worldToCameraMatrix, projection = camera.projectionMatrix;
            bool moved = false;
            if (newFrame)
            {
                history.current ^= 1;
                history.lastFrame = Time.frameCount;
                history.frameView = view;
                history.frameProjection = projection;
            }
            else
                moved = !SameMatrix(view, history.frameView) || !SameMatrix(projection, history.frameProjection);
            int next = history.current, prev = history.current ^ 1;
            bool reset = !history.valid || cameraData.taaSettings.resetHistoryFrames != 0 || moved;

            var settings = VolumeManager.instance.stack.GetComponent<PurrTemporalAntiAliasing>();
            float sharpen = settings.sharpenStrength.value;
            float historySharpening = settings.historySharpening.value;
            float antiFlickerFactor = settings.antiFlicker.value;
            float baseBlend = settings.baseBlendFactor.value;
            if (camera.cameraType == CameraType.SceneView)
            {
                // HDRP's scene view settings
                historySharpening = 0.25f;
                antiFlickerFactor = 0.7f;
                baseBlend = 0.8f;
            }
            float speed = settings.speedRejection.value;
            float speedMultiplier = Mathf.Lerp(0f, 250f, speed * speed * speed);
            float contrastForMaxAntiFlicker = 0.7f - Mathf.Lerp(0f, 0.3f, Mathf.SmoothStep(0.5f, 1f, antiFlickerFactor));
            float antiFlicker = Mathf.Lerp(0f, 3.5f, antiFlickerFactor);
            float historyContrastLerp = Mathf.Clamp01((antiFlickerFactor - 0.51f) / (1f - 0.51f));

            // debugging: this frame's motion vectors into debugMotionCopy
            if (debugMotionCopy != null && newFrame && motionVectors.IsValid())
            {
                using (var builder = renderGraph.AddUnsafePass<DebugCopyData>("PURR TAA motion copy", out var copy))
                {
                    copy.motionVectors = motionVectors;
                    builder.UseTexture(motionVectors);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (DebugCopyData d, UnsafeGraphContext ctx) =>
                    {
                        if (debugMotionCopy != null)
                            CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd).Blit(d.motionVectors, debugMotionCopy);
                    });
                }
            }

            using (var builder = renderGraph.AddRasterRenderPass<PassData>("PURR TAA", out var passData, s_Sampler))
            {
                passData.material = Material;
                passData.source = source;
                passData.depth = depth;
                passData.motionVectors = motionVectors;
                passData.history = renderGraph.ImportTexture(history.color[prev]);
                passData.velocityHistory = renderGraph.ImportTexture(history.velocity[prev]);
                builder.UseTexture(passData.source);
                builder.UseTexture(passData.depth);
                builder.UseTexture(passData.motionVectors);
                builder.UseTexture(passData.history);
                builder.UseTexture(passData.velocityHistory);
                builder.SetRenderAttachment(destination, 0, AccessFlags.Write);
                builder.SetRenderAttachment(renderGraph.ImportTexture(history.color[next]), 1, AccessFlags.Write);
                passData.speedRejection = speed > 0f;
                if (passData.speedRejection)
                    builder.SetRenderAttachment(renderGraph.ImportTexture(history.velocity[next]), 2, AccessFlags.Write);

                passData.params0 = new Vector4(historySharpening, antiFlicker, speedMultiplier, contrastForMaxAntiFlicker);
                passData.params1 = new Vector4(1f - baseBlend, 0f, sharpen, historyContrastLerp);
                passData.params2 = new Vector4(reset ? 1f : 0f, 0f, 0f, 0f);
                passData.size = new Vector4(width, height, 1f / width, 1f / height);
                passData.bilinearHistory = historySharpening <= 0f;
                passData.antiRinging = settings.antiRinging.value && historySharpening > 0f;
                passData.historyContrast = historyContrastLerp > 0f;
                ComputeFilterWeights(cameraData, ref passData.params1.y, passData.filterWeights);

                builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                {
                    var m = data.material;
                    m.SetTexture(s_HistoryId, data.history);
                    m.SetTexture(s_VelocityHistoryId, data.velocityHistory);
                    m.SetTexture(s_MotionVectorsId, data.motionVectors);
                    m.SetTexture(s_DepthId, data.depth);
                    m.SetVector(s_Params0Id, data.params0);
                    m.SetVector(s_Params1Id, data.params1);
                    m.SetVector(s_Params2Id, data.params2);
                    m.SetVector(s_SizeId, data.size);
                    m.SetVectorArray(s_FilterWeightsId, data.filterWeights);
                    CoreUtils.SetKeyword(m, "PURR_TAA_BILINEAR_HISTORY", data.bilinearHistory);
                    CoreUtils.SetKeyword(m, "PURR_TAA_ANTI_RINGING", data.antiRinging);
                    CoreUtils.SetKeyword(m, "PURR_TAA_SPEED_REJECTION", data.speedRejection);
                    CoreUtils.SetKeyword(m, "PURR_TAA_HISTORY_CONTRAST", data.historyContrast);
                    Blitter.BlitTexture(context.cmd, data.source, Vector2.one, m, 0);
                });
            }
            history.valid = true;
        }

        // HDRP's Gaussian fit of the Blackman-Harris filter over the 3x3 samples, around the pixel's unjittered centre (URP's
        // jitter: that centre lies at -jitter from the sample's)
        static void ComputeFilterWeights(UniversalCameraData cameraData, ref float centralWeight, Vector4[] weights)
        {
            ref var taa = ref cameraData.taaSettings;
            TemporalAA.CalculateJitter(TemporalAA.CalculateTaaFrameIndex(ref taa), out var jitter, out bool allowScaling);
            if (allowScaling)
                jitter *= taa.jitterScale;
            float Weight(Vector2 offset)
            {
                float x = offset.x - jitter.x, y = offset.y - jitter.y;
                return Mathf.Exp((-0.5f / 0.22f) * (x * x + y * y));
            }
            float central = Weight(Vector2.zero);
            float total = central;
            for (int i = 0; i < 8; ++i)
                total += Weight(s_Offsets[i]);
            centralWeight = central / total;
            for (int i = 0; i < 8; ++i)
                weights[i / 4][i % 4] = Weight(s_Offsets[i]) / total;
        }
    }
}
