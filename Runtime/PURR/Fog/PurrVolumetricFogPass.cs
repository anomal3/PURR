using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Volumetric Fog (PURR Fog's Volumetric Fog): HDRP's volumetric fog - a froxel grid lit by the main light with its
    /// shadow cascades and PURR Sky's ambient light, accumulated over frames, integrated from the camera
    /// (PurrVolumetricFog.compute) - before PURR Fog's pass, which reads it with the transparent objects (PurrFog.hlsl).
    /// </summary>
    sealed class PurrVolumetricFogPass : ScriptableRenderPass
    {
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR Volumetric Fog");

        static class Ids
        {
            public static readonly int Depth = Shader.PropertyToID("_PurrVolFogDepth");
            public static readonly int History = Shader.PropertyToID("_PurrVolFogHistory");
            public static readonly int HistoryOut = Shader.PropertyToID("_PurrVolFogHistoryOut");
            public static readonly int Output = Shader.PropertyToID("_PurrVolFogOutput");
            public static readonly int Size = Shader.PropertyToID("_PurrVolFogSize");
            public static readonly int Screen = Shader.PropertyToID("_PurrVolFogScreen");
            public static readonly int Proj = Shader.PropertyToID("_PurrVolFogProj");
            public static readonly int Z = Shader.PropertyToID("_PurrVolFogZ");
            public static readonly int Camera = Shader.PropertyToID("_PurrVolFogCamera");
            public static readonly int ViewToWorld = Shader.PropertyToID("_PurrVolFogViewToWorld");
            public static readonly int Reproject = Shader.PropertyToID("_PurrVolFogReproject");
            public static readonly int Decode = Shader.PropertyToID("_PurrVolFogDecode");
            public static readonly int Encode = Shader.PropertyToID("_PurrVolFogEncode");
            public static readonly int PrevOffset = Shader.PropertyToID("_PurrVolFogPrevOffset");
            public static readonly int Medium = Shader.PropertyToID("_PurrVolFogMedium");
            public static readonly int Albedo = Shader.PropertyToID("_PurrVolFogAlbedo");
            public static readonly int SunDir = Shader.PropertyToID("_PurrVolFogSunDir");
            public static readonly int SunColor = Shader.PropertyToID("_PurrVolFogSunColor");
            public static readonly int Ambient = Shader.PropertyToID("_PurrVolFogAmbient");
            // PurrFog.hlsl
            public static readonly int Texture = Shader.PropertyToID("_PurrVolFogTexture");
            public static readonly int Params = Shader.PropertyToID("_PurrVolFogParams");
            public static readonly int EncodeP = Shader.PropertyToID("_PurrVolFogEncodeP");
            public static readonly int UV = Shader.PropertyToID("_PurrVolFogUV");
        }

        // per camera: the froxels' radiance history (ping-pong), the integrated grid, the previous frame's camera
        sealed class History
        {
            public RTHandle a, b, integrated;
            public bool aIsCurrent, valid;
            public Matrix4x4 prevViewProj;
            public Vector3 prevPosition;
            public Vector3Int size;
            public int frame;

            public void Release()
            {
                a?.Release();
                b?.Release();
                integrated?.Release();
                a = b = integrated = null;
            }
        }

        static readonly Dictionary<Camera, History> s_Histories = new Dictionary<Camera, History>();
        static readonly List<Camera> s_Dead = new List<Camera>();

        /// <summary>The volumetric fog of the camera being rendered, for PURR Fog's pass (none: params.x 0).</summary>
        internal struct Result
        {
            public bool active;
            public RTHandle texture;
            public Vector4 parameters, encode, uv;
        }
        internal static Result current;

        ComputeShader m_Shader;
        int m_Kernel;
        PurrFog m_Settings;

        public PurrVolumetricFogPass()
        {
            profilingSampler = s_Sampler;
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
        }

        internal bool Setup(ComputeShader shader, PurrFog settings)
        {
            if (shader == null)
                return false;
            if (m_Shader != shader)
            {
                m_Shader = shader;
                m_Kernel = shader.FindKernel("Column");
            }
            m_Settings = settings;
            ConfigureInput(ScriptableRenderPassInput.Depth);
            return true;
        }

        internal static void Cleanup()
        {
            foreach (var h in s_Histories.Values)
                h.Release();
            s_Histories.Clear();
            current = default;
        }

        static RTHandle Alloc3D(Vector3Int size, string name) =>
            RTHandles.Alloc(size.x, size.y, size.z, dimension: TextureDimension.Tex3D, colorFormat: GraphicsFormat.R16G16B16A16_SFloat,
                enableRandomWrite: true, filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: name);

        static History HistoryFor(Camera camera, Vector3Int size)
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
            if (h.a == null || h.size != size)
            {
                h.Release();
                h.a = Alloc3D(size, "PURR Volumetric Fog History A " + camera.name);
                h.b = Alloc3D(size, "PURR Volumetric Fog History B " + camera.name);
                h.integrated = Alloc3D(size, "PURR Volumetric Fog " + camera.name);
                h.size = size;
                h.valid = false;
            }
            return h;
        }

        // HDRP's slice distribution: c = 2 - 2 x uniformity; z = 1/c (2^(d log2(c (f - n) + 1)) - 1) + n
        static void LogDepthParams(float n, float f, float uniformity, out Vector4 encode, out Vector4 decode)
        {
            float c = Mathf.Max(2f - 2f * uniformity, 0.001f);
            float l = Mathf.Log(c * (f - n) + 1f, 2f);
            encode = new Vector4(Mathf.Log(c, 2f) / l, 1f / l, n - 1f / c, 0f);
            decode = new Vector4(1f / c, l, n - 1f / c, 0f);
        }

        class PassData
        {
            public ComputeShader cs;
            public int kernel;
            public TextureHandle depth, historyPrev, historyCurr, output;
            public Vector4 size, screen, proj, z, camera, decode, encode, prevOffset, medium, albedo, sunDir, sunColor, ambient;
            public Matrix4x4 viewToWorld, reproject;
        }

        // HDRP: exp(-d / H) = 0.001 at the layer's depth d (PurrFogPass)
        static float ScaleHeightFromLayerDepth(float d) => d * 0.144765f;

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            current = default;
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var lightData = frameData.Get<UniversalLightData>();
            var shadowData = frameData.Get<UniversalShadowData>();
            TextureHandle depth = resourceData.cameraDepthTexture;
            var s = m_Settings;
            if (m_Shader == null || s == null || !depth.IsValid())
                return;
            var camera = cameraData.camera;

            int voxel = s.volumetricVoxelSize.value;
            int fullW = cameraData.cameraTargetDescriptor.width, fullH = cameraData.cameraTargetDescriptor.height;
            var size = new Vector3Int((fullW + voxel - 1) / voxel, (fullH + voxel - 1) / voxel, s.volumetricSliceCount.value);
            var history = HistoryFor(camera, size);

            float near = camera.nearClipPlane, far = camera.farClipPlane;
            float range = Mathf.Max(s.volumetricFogDistance.value, near * 2f);
            LogDepthParams(near, range, s.sliceDistributionUniformity.value, out var encode, out var decode);

            var proj = camera.projectionMatrix;
            var view = camera.worldToCameraMatrix;
            var cameraPos = camera.transform.position;
            var reproject = history.prevViewProj * Matrix4x4.Translate(cameraPos);
            var prevOffset = cameraPos - history.prevPosition;
            bool historyOk = history.valid;
            history.prevViewProj = proj * view;
            history.prevPosition = cameraPos;
            history.valid = true;
            int frame = history.frame = (history.frame + 1) & 1023;

            Vector4 zParams = SystemInfo.usesReversedZBuffer
                ? new Vector4(-1f + far / near, 1f, (-1f + far / near) / far, 1f / far)
                : new Vector4(1f - far / near, far / near, (1f - far / near) / far, (far / near) / far);

            PurrClouds.Sun(lightData, s.volumetricLightDimmer.value, out var sunDir, out var sunColor, out _);
            bool shadows = shadowData.supportsMainLightShadows && lightData.mainLightIndex >= 0 &&
                lightData.visibleLights[lightData.mainLightIndex].light != null &&
                lightData.visibleLights[lightData.mainLightIndex].light.shadows != LightShadows.None;
            float scaleHeight = ScaleHeightFromLayerDepth(Mathf.Max(0.01f, s.maximumHeight.value - s.baseHeight.value));
            var albedo = s.albedo.value;

            using (var builder = renderGraph.AddUnsafePass<PassData>("PURR Volumetric Fog", out var data, s_Sampler))
            {
                data.cs = m_Shader;
                data.kernel = m_Kernel;
                data.size = new Vector4(size.x, size.y, size.z, voxel);
                data.screen = new Vector4(fullW, fullH, frame, historyOk ? 1f : 0f);
                data.proj = new Vector4(1f / Mathf.Abs(proj.m00), 1f / Mathf.Abs(proj.m11), near, shadows ? 1f : 0f);
                data.z = zParams;
                data.camera = new Vector4(cameraPos.x, cameraPos.y, cameraPos.z, far);
                data.viewToWorld = camera.cameraToWorldMatrix;
                data.reproject = reproject;
                data.decode = decode;
                data.encode = encode;
                data.prevOffset = prevOffset;
                data.medium = new Vector4(1f / Mathf.Max(s.meanFreePath.value, 1f), s.baseHeight.value, 1f / scaleHeight, s.anisotropy.value);
                data.albedo = new Vector4(albedo.r, albedo.g, albedo.b, s.volumetricHistoryWeight.value);
                data.sunDir = sunDir;
                data.sunColor = sunColor;
                data.ambient = new Vector4(s.volumetricAmbientDimmer.value, PurrClouds.k_SkyMip, 0f, 0f);
                data.depth = depth;
                data.historyPrev = renderGraph.ImportTexture(history.aIsCurrent ? history.a : history.b);
                data.historyCurr = renderGraph.ImportTexture(history.aIsCurrent ? history.b : history.a);
                history.aIsCurrent = !history.aIsCurrent;
                data.output = renderGraph.ImportTexture(history.integrated);
                builder.UseTexture(depth, AccessFlags.Read);
                builder.UseTexture(data.historyPrev, AccessFlags.Read);
                builder.UseTexture(data.historyCurr, AccessFlags.Write);
                builder.UseTexture(data.output, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    var cs = d.cs;
                    cmd.SetComputeVectorParam(cs, Ids.Size, d.size);
                    cmd.SetComputeVectorParam(cs, Ids.Screen, d.screen);
                    cmd.SetComputeVectorParam(cs, Ids.Proj, d.proj);
                    cmd.SetComputeVectorParam(cs, Ids.Z, d.z);
                    cmd.SetComputeVectorParam(cs, Ids.Camera, d.camera);
                    cmd.SetComputeMatrixParam(cs, Ids.ViewToWorld, d.viewToWorld);
                    cmd.SetComputeMatrixParam(cs, Ids.Reproject, d.reproject);
                    cmd.SetComputeVectorParam(cs, Ids.Decode, d.decode);
                    cmd.SetComputeVectorParam(cs, Ids.Encode, d.encode);
                    cmd.SetComputeVectorParam(cs, Ids.PrevOffset, d.prevOffset);
                    cmd.SetComputeVectorParam(cs, Ids.Medium, d.medium);
                    cmd.SetComputeVectorParam(cs, Ids.Albedo, d.albedo);
                    cmd.SetComputeVectorParam(cs, Ids.SunDir, d.sunDir);
                    cmd.SetComputeVectorParam(cs, Ids.SunColor, d.sunColor);
                    cmd.SetComputeVectorParam(cs, Ids.Ambient, d.ambient);
                    cmd.SetComputeTextureParam(cs, d.kernel, Ids.Depth, (RTHandle)d.depth);
                    cmd.SetComputeTextureParam(cs, d.kernel, Ids.History, (RTHandle)d.historyPrev);
                    cmd.SetComputeTextureParam(cs, d.kernel, Ids.HistoryOut, (RTHandle)d.historyCurr);
                    cmd.SetComputeTextureParam(cs, d.kernel, Ids.Output, (RTHandle)d.output);
                    cmd.DispatchCompute(cs, d.kernel, ((int)d.size.x + 7) / 8, ((int)d.size.y + 7) / 8, 1);
                });
            }

            current = new Result
            {
                active = true,
                texture = history.integrated,
                parameters = new Vector4(1f, range, size.z, 0f),
                encode = encode,
                uv = new Vector4(fullW / (float)(size.x * voxel), fullH / (float)(size.y * voxel), 0f, 0f),
            };
        }

        /// <summary>Binds the camera's volumetric fog for PURR Fog's pass and the transparent objects (or switches it off).</summary>
        internal static void Bind(CommandBuffer cmd, in Result r)
        {
            cmd.SetGlobalVector(Ids.Params, r.active ? r.parameters : Vector4.zero);
            if (!r.active)
                return;
            cmd.SetGlobalTexture(Ids.Texture, r.texture);
            cmd.SetGlobalVector(Ids.EncodeP, r.encode);
            cmd.SetGlobalVector(Ids.UV, r.uv);
        }

        /// <summary>The same in a render graph pass: `texture` is <see cref="Result.texture"/> imported into it.</summary>
        internal static void Bind(RasterCommandBuffer cmd, in Result r, TextureHandle texture)
        {
            cmd.SetGlobalVector(Ids.Params, r.active ? r.parameters : Vector4.zero);
            if (!r.active)
                return;
            cmd.SetGlobalTexture(Ids.Texture, texture);
            cmd.SetGlobalVector(Ids.EncodeP, r.encode);
            cmd.SetGlobalVector(Ids.UV, r.uv);
        }
    }
}
