using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Volumetric Fog (PURR Fog's Volumetric Fog): HDRP's volumetric fog - a froxel grid lit by the main light with its
    /// shadow (PURR Sun Shadows' provider, URP's cascades, the clouds'), the point and spot lights and PURR Sky's ambient
    /// light, PURR Fog's medium plus the PURR Local Volumetric Fog boxes, accumulated over frames, integrated from the camera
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
            public static readonly int Lights = Shader.PropertyToID("_PurrVolFogLights");
            public static readonly int AdditionalShadows = Shader.PropertyToID("_AdditionalLightsShadowmapTexture");
            public static readonly int SunShadow = Shader.PropertyToID("_PurrVolFogSunShadow");
            public static readonly int Boxes = Shader.PropertyToID("_PurrVolFogBoxes");
            // PurrFog.hlsl
            public static readonly int Texture = Shader.PropertyToID("_PurrVolFogTexture");
            public static readonly int Params = Shader.PropertyToID("_PurrVolFogParams");
            public static readonly int EncodeP = Shader.PropertyToID("_PurrVolFogEncodeP");
            public static readonly int UV = Shader.PropertyToID("_PurrVolFogUV");
        }

        // per camera: the froxels' radiance history (ping-pong), the integrated grid, the previous frame's camera
        sealed class History
        {
            public RTHandle a, b, integrated, filterTemp, geometry;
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
                filterTemp?.Release();
                geometry?.Release();
                a = b = integrated = filterTemp = geometry = null;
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

        /// <summary>Debugging (A/B): false = the fog ignores PURR Sun Shadows' provider (URP's cascades only).</summary>
        internal static bool sunProvider = true;

        const int k_MaxLights = 32;
        static GraphicsBuffer s_LightBuffer;
        static readonly List<(float distance, int index)> s_LightOrder = new List<(float, int)>();

        // PURR Local Volumetric Fog: the boxes nearest the camera that reach into the volumetric range, 8 float4 each
        const int k_MaxBoxes = 32;
        const int k_BoxStride = 8;
        static GraphicsBuffer s_BoxBuffer;
        static readonly List<(float distance, PurrLocalVolumetricFog box)> s_BoxOrder = new List<(float, PurrLocalVolumetricFog)>();

        // their density masks: resampled to 64^3 into one atlas (slots stacked along z), refreshed when a slot's texture
        // changes (another texture, or the same one updated)
        const int k_MaskSize = 64;
        const int k_MaskSlots = 8;
        static RenderTexture s_MaskAtlas;
        static readonly Texture3D[] s_SlotMask = new Texture3D[k_MaskSlots];
        static readonly uint[] s_SlotUpdate = new uint[k_MaskSlots];
        static readonly bool[] s_SlotUsed = new bool[k_MaskSlots];
        static readonly List<(int slot, Texture3D mask)> s_MaskUploads = new List<(int, Texture3D)>();

        // the atlas slot of a mask this frame (-1: none / no slot left), queuing its resample when the slot changed
        static int MaskSlot(Texture3D mask)
        {
            if (mask == null)
                return -1;
            for (int s = 0; s < k_MaskSlots; s++)
                if (s_SlotMask[s] == mask)
                {
                    if (s_SlotUpdate[s] != mask.updateCount)
                    {
                        s_SlotUpdate[s] = mask.updateCount;
                        s_MaskUploads.Add((s, mask));
                    }
                    s_SlotUsed[s] = true;
                    return s;
                }
            for (int s = 0; s < k_MaskSlots; s++)
                if (!s_SlotUsed[s])
                {
                    s_SlotMask[s] = mask;
                    s_SlotUpdate[s] = mask.updateCount;
                    s_SlotUsed[s] = true;
                    s_MaskUploads.Add((s, mask));
                    return s;
                }
            return -1;
        }

        ComputeShader m_Shader;
        int m_Kernel, m_MaskKernel, m_FilterXKernel, m_FilterYKernel;
        PurrFog m_Settings;

        public PurrVolumetricFogPass()
        {
            profilingSampler = s_Sampler;
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
        }

        // the camera's point / spot lights, gathered when the pass is enqueued: during the recording Forward+'s jobs
        // (TilingJob, ZBinningJob) are using the visible lights - touching them there threw and broke the frame
        readonly Vector4[] m_Lights = new Vector4[k_MaxLights * 4];
        readonly int[] m_LightVisibleIndex = new int[k_MaxLights]; // the lights' indices in visibleLights (their shadows)
        int m_LightCount;

        internal bool Setup(ComputeShader shader, PurrFog settings, ref RenderingData renderingData)
        {
            var camera = renderingData.cameraData.camera;
            float range = Mathf.Max(settings.volumetricFogDistance.value, camera.nearClipPlane * 2f);
            m_LightCount = CollectLights(renderingData.lightData.visibleLights, renderingData.lightData.mainLightIndex,
                camera.transform.position, range, settings.volumetricLocalLightsDimmer.value, m_Lights, m_LightVisibleIndex);
            if (shader == null)
                return false;
            if (m_Shader != shader)
            {
                m_Shader = shader;
                m_Kernel = shader.FindKernel("Column");
                m_MaskKernel = shader.FindKernel("ResampleMask");
                m_FilterXKernel = shader.FindKernel("FilterX");
                m_FilterYKernel = shader.FindKernel("FilterY");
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
            s_LightBuffer?.Release();
            s_LightBuffer = null;
            s_BoxBuffer?.Release();
            s_BoxBuffer = null;
            CoreUtils.Destroy(s_MaskAtlas);
            s_MaskAtlas = null;
            System.Array.Clear(s_SlotMask, 0, k_MaskSlots);
        }

        // the PURR Local Volumetric Fog boxes that reach into the volumetric range (bounding sphere), nearest first
        static int CollectBoxes(Vector3 cameraPos, float range, Vector4[] output)
        {
            s_BoxOrder.Clear();
            foreach (var box in PurrLocalVolumetricFog.active)
            {
                if (box == null || box.meanFreePath <= 0f)
                    continue;
                var m = box.BoxToWorld();
                float radius = 0.5f * new Vector3(m.GetColumn(0).magnitude, m.GetColumn(1).magnitude, m.GetColumn(2).magnitude).magnitude;
                float d = Vector3.Distance(m.GetColumn(3), cameraPos);
                if (d - radius < range && (box.distanceFadeEnd <= 0f || d - radius < box.distanceFadeEnd))
                    s_BoxOrder.Add((d, box));
            }
            s_BoxOrder.Sort((a, b) => a.distance.CompareTo(b.distance));
            int n = Mathf.Min(s_BoxOrder.Count, k_MaxBoxes);
            System.Array.Clear(s_SlotUsed, 0, k_MaskSlots);
            s_MaskUploads.Clear();
            // masks already in the atlas keep their slots (a new mask must not take a slot another box still needs)
            for (int k = 0; k < n; k++)
            {
                var mask = s_BoxOrder[k].box.densityMask;
                for (int s = 0; s < k_MaskSlots && mask != null; s++)
                    if (s_SlotMask[s] == mask)
                        s_SlotUsed[s] = true;
            }
            float time =Application.isPlaying ? Time.time : (float)Time.realtimeSinceStartupAsDouble;
            for (int k = 0; k < n; k++)
            {
                var box = s_BoxOrder[k].box;
                var worldToBox = box.BoxToWorld().inverse;
                int o = k * k_BoxStride;
                output[o + 0] = worldToBox.GetRow(0);
                output[o + 1] = worldToBox.GetRow(1);
                output[o + 2] = worldToBox.GetRow(2);
                float ext = box.extinction;
                Color a = box.albedo; // as PURR Fog's albedo
                output[o + 3] = new Vector4(a.r * ext, a.g * ext, a.b * ext, ext);
                // the faces' fade: (0.5 - |u|) x size / blend, size in metres along each axis of the box
                var m = box.BoxToWorld();
                float blend = Mathf.Max(box.blendDistance, 1e-4f);
                output[o + 4] = new Vector4(m.GetColumn(0).magnitude / blend, m.GetColumn(1).magnitude / blend, m.GetColumn(2).magnitude / blend, 0f);
                float fadeLength = box.distanceFadeEnd - box.distanceFadeStart;
                output[o + 5] = box.distanceFadeEnd > 0f
                    ? new Vector4(1f / Mathf.Max(fadeLength, 1e-3f), box.distanceFadeEnd / Mathf.Max(fadeLength, 1e-3f), 0f, 0f)
                    : new Vector4(0f, 1f, 0f, 0f);
                // the density mask: tiling, atlas slot (-1: none), scroll offset (box sizes, wrapped)
                int slot = MaskSlot(box.densityMask);
                var scroll = box.maskScrollSpeed * time;
                output[o + 6] = new Vector4(box.maskTiling.x, box.maskTiling.y, box.maskTiling.z, slot);
                output[o + 7] = new Vector4(scroll.x - Mathf.Floor(scroll.x), scroll.y - Mathf.Floor(scroll.y), scroll.z - Mathf.Floor(scroll.z), 0f);
            }
            return n;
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
                h.filterTemp = Alloc3D(size, "PURR Volumetric Fog Filter " + camera.name);
                h.geometry = RTHandles.Alloc(size.x, size.y, colorFormat: GraphicsFormat.R32_SFloat, enableRandomWrite: true,
                    filterMode: FilterMode.Point, wrapMode: TextureWrapMode.Clamp, name: "PURR Volumetric Fog Geometry " + camera.name);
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
            public TextureHandle depth, historyPrev, historyCurr, output, additionalShadows;
            public Vector4 size, screen, proj, z, camera, decode, encode, prevOffset, medium, albedo, sunDir, sunColor, ambient, sunShadow;
            public Matrix4x4 viewToWorld, reproject;
            public PurrClouds.ShadowState cloudShadow;
            public Vector4[] lights = new Vector4[k_MaxLights * 4];
            public int lightCount;
            public GraphicsBuffer lightBuffer;
            public Vector4[] boxes = new Vector4[k_MaxBoxes * k_BoxStride];
            public int boxCount;
            public GraphicsBuffer boxBuffer;
            public RenderTexture maskAtlas;
            public int maskKernel, filterXKernel, filterYKernel;
            public bool filter;
            public RTHandle geometry, filterTemp;
            public readonly List<(int slot, Texture3D mask)> maskUploads = new List<(int, Texture3D)>();
        }

        static readonly int s_GeometryOutId = Shader.PropertyToID("_PurrVolFogGeometryOut");
        static readonly int s_GeometryId = Shader.PropertyToID("_PurrVolFogGeometry");
        static readonly int s_FilterSrcId = Shader.PropertyToID("_PurrVolFogFilterSrc");
        static readonly int s_FilterDstId = Shader.PropertyToID("_PurrVolFogFilterDst");
        static readonly int s_MaskAtlasId = Shader.PropertyToID("_PurrVolFogMaskAtlas");
        static readonly int s_MaskAtlasRWId = Shader.PropertyToID("_PurrVolFogMaskAtlasRW");
        static readonly int s_MaskSourceId = Shader.PropertyToID("_PurrVolFogMaskSource");
        static readonly int s_MaskParamsId = Shader.PropertyToID("_PurrVolFogMaskParams");

        static RenderTexture MaskAtlas()
        {
            if (s_MaskAtlas == null)
            {
                s_MaskAtlas = new RenderTexture(k_MaskSize, k_MaskSize, 0, GraphicsFormat.R8_UNorm)
                {
                    dimension = TextureDimension.Tex3D, volumeDepth = k_MaskSize * k_MaskSlots, enableRandomWrite = true,
                    filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, name = "PURR Local Volumetric Fog masks",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                s_MaskAtlas.Create();
                System.Array.Clear(s_SlotMask, 0, k_MaskSlots); // a new atlas holds nothing yet
            }
            return s_MaskAtlas;
        }

        // the point and spot lights that reach into the volumetric range, nearest first (URP's light constants: PURR's units)
        static int CollectLights(Unity.Collections.NativeArray<VisibleLight> lights, int mainLightIndex, Vector3 cameraPos, float range, float dimmer, Vector4[] output, int[] visibleIndex)
        {
            if (dimmer <= 0f || !lights.IsCreated)
                return 0;
            s_LightOrder.Clear();
            for (int i = 0; i < lights.Length; i++)
            {
                if (i == mainLightIndex)
                    continue;
                var vl = lights[i];
                if (vl.lightType != LightType.Point && vl.lightType != LightType.Spot)
                    continue;
                float d = Vector3.Distance(vl.localToWorldMatrix.GetColumn(3), cameraPos);
                if (d - vl.range < range)
                    s_LightOrder.Add((d, i));
            }
            s_LightOrder.Sort((a, b) => a.distance.CompareTo(b.distance));
            int n = Mathf.Min(s_LightOrder.Count, k_MaxLights);
            for (int k = 0; k < n; k++)
            {
                UniversalRenderPipeline.InitializeLightConstants_Common(lights, s_LightOrder[k].index, out var pos, out var color, out var atten, out var spotDir, out _);
                bool spot = lights[s_LightOrder[k].index].lightType == LightType.Spot;
                visibleIndex[k] = s_LightOrder[k].index;
                pos.w = -1f; // the shadow (the additional light index of URP's shadow data), set when the pass records
                output[k * 4 + 0] = pos;
                output[k * 4 + 1] = color * (Mathf.PI * dimmer); // URP's colour is intensity x exposure / pi in PURR
                output[k * 4 + 2] = atten;
                output[k * 4 + 3] = new Vector4(spotDir.x, spotDir.y, spotDir.z, spot ? 1f : 0f);
            }
            return n;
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
                // the sun's shadow as PURR Sun Shadows resolves it: its provider (VGeo's clipmap; in its Clipmap mode URP's
                // cascades hold no virtual geometry) where the provider's pass bound its lookup for this camera, and the
                // clouds' shadow (both passes recorded before this one)
                data.sunShadow = new Vector4(shadows && sunProvider && PurrSunShadow.providerBound ? 1f : 0f, 0f, 0f, 0f);
                data.cloudShadow = shadows ? PurrClouds.currentShadow : default;
                data.lightCount = m_LightCount;
                System.Array.Copy(m_Lights, data.lights, m_LightCount * 4);
                // the lamps' shadows: URP's additional light shadow atlas (rendered before this pass), its per-light data
                // (_AdditionalShadowParams, _AdditionalLightsWorldToShadow: globals) indexed by the additional light index
                var shadowPass = (cameraData.renderer as UniversalRenderer)?.purrAdditionalLightsShadowCasterPass;
                bool lampShadows = s.volumetricLocalLightShadows.value && shadowData.supportsAdditionalLightShadows && shadowPass != null &&
                    resourceData.additionalShadowsTexture.IsValid();
                for (int k = 0; k < m_LightCount; k++)
                    data.lights[k * 4].w = lampShadows ? shadowPass.GetShadowLightIndexFromLightIndex(m_LightVisibleIndex[k]) : -1;
                data.additionalShadows = lampShadows ? resourceData.additionalShadowsTexture : TextureHandle.nullHandle;
                if (lampShadows)
                    builder.UseTexture(resourceData.additionalShadowsTexture, AccessFlags.Read);
                s_LightBuffer ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, k_MaxLights * 4, 16) { name = "PURR Volumetric Fog lights" };
                data.lightBuffer = s_LightBuffer;
                data.maskAtlas = MaskAtlas();
                data.maskKernel = m_MaskKernel;
                data.filterXKernel = m_FilterXKernel;
                data.filterYKernel = m_FilterYKernel;
                data.filter = s.volumetricFilter.value;
                data.geometry = history.geometry;
                data.filterTemp = history.filterTemp;
                data.boxCount = CollectBoxes(cameraPos, range, data.boxes);
                data.maskUploads.Clear();
                data.maskUploads.AddRange(s_MaskUploads);
                s_BoxBuffer ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, k_MaxBoxes * k_BoxStride, 16) { name = "PURR Local Volumetric Fog boxes" };
                data.boxBuffer = s_BoxBuffer;
                data.ambient = new Vector4(s.volumetricAmbientDimmer.value, PurrClouds.k_SkyMip, data.lightCount, data.boxCount);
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
                    cmd.SetComputeVectorParam(cs, Ids.SunShadow, d.sunShadow);
                    var cloud = d.cloudShadow;
                    bool cloudOn = cloud.active && cloud.texture != null;
                    cmd.SetComputeVectorParam(cs, PurrClouds.Ids.ShadowRight, cloudOn ? cloud.right : Vector4.zero);
                    if (!cloudOn)
                        cmd.SetComputeTextureParam(cs, d.kernel, PurrClouds.Ids.ShadowTexture, Texture2D.whiteTexture); // never sampled
                    else
                    {
                        cmd.SetComputeTextureParam(cs, d.kernel, PurrClouds.Ids.ShadowTexture, cloud.texture);
                        cmd.SetComputeVectorParam(cs, PurrClouds.Ids.ShadowOrigin, cloud.origin);
                        cmd.SetComputeVectorParam(cs, PurrClouds.Ids.ShadowUp, cloud.up);
                    }
                    if (d.lightCount > 0)
                        cmd.SetBufferData(d.lightBuffer, d.lights, 0, 0, d.lightCount * 4);
                    cmd.SetComputeBufferParam(cs, d.kernel, Ids.Lights, d.lightBuffer);
                    if (d.boxCount > 0)
                        cmd.SetBufferData(d.boxBuffer, d.boxes, 0, 0, d.boxCount * k_BoxStride);
                    cmd.SetComputeBufferParam(cs, d.kernel, Ids.Boxes, d.boxBuffer);
                    // density masks that changed: resampled into their atlas slots (alpha, or red without alpha)
                    foreach (var (slot, mask) in d.maskUploads)
                    {
                        if (mask == null)
                            continue;
                        bool alpha = GraphicsFormatUtility.HasAlphaChannel(mask.graphicsFormat);
                        cmd.SetComputeVectorParam(cs, s_MaskParamsId, new Vector4(slot, alpha ? 1f : 0f, k_MaskSize, 0f));
                        cmd.SetComputeTextureParam(cs, d.maskKernel, s_MaskSourceId, mask);
                        cmd.SetComputeTextureParam(cs, d.maskKernel, s_MaskAtlasRWId, d.maskAtlas);
                        cmd.DispatchCompute(cs, d.maskKernel, k_MaskSize / 4, k_MaskSize / 4, k_MaskSize / 4);
                    }
                    cmd.SetComputeTextureParam(cs, d.kernel, s_MaskAtlasId, d.maskAtlas);
                    cmd.SetComputeTextureParam(cs, d.kernel, Ids.Depth, (RTHandle)d.depth);
                    if (d.additionalShadows.IsValid())
                        cmd.SetComputeTextureParam(cs, d.kernel, Ids.AdditionalShadows, (RTHandle)d.additionalShadows);
                    else
                        cmd.SetComputeTextureParam(cs, d.kernel, Ids.AdditionalShadows, Texture2D.whiteTexture); // never sampled
                    cmd.SetComputeTextureParam(cs, d.kernel, Ids.History, (RTHandle)d.historyPrev);
                    cmd.SetComputeTextureParam(cs, d.kernel, Ids.HistoryOut, (RTHandle)d.historyCurr);
                    cmd.SetComputeTextureParam(cs, d.kernel, Ids.Output, (RTHandle)d.output);
                    cmd.SetComputeTextureParam(cs, d.kernel, s_GeometryOutId, d.geometry);
                    cmd.DispatchCompute(cs, d.kernel, ((int)d.size.x + 7) / 8, ((int)d.size.y + 7) / 8, 1);
                    if (d.filter)
                    {
                        // HDRP's Gaussian filter, separable: integrated -> temp (X), temp -> integrated (Y)
                        int gx = ((int)d.size.x + 7) / 8, gy = ((int)d.size.y + 7) / 8, gz = (int)d.size.z;
                        cmd.SetComputeTextureParam(cs, d.filterXKernel, s_GeometryId, d.geometry);
                        cmd.SetComputeTextureParam(cs, d.filterXKernel, s_FilterSrcId, (RTHandle)d.output);
                        cmd.SetComputeTextureParam(cs, d.filterXKernel, s_FilterDstId, d.filterTemp);
                        cmd.DispatchCompute(cs, d.filterXKernel, gx, gy, gz);
                        cmd.SetComputeTextureParam(cs, d.filterYKernel, s_GeometryId, d.geometry);
                        cmd.SetComputeTextureParam(cs, d.filterYKernel, s_FilterSrcId, d.filterTemp);
                        cmd.SetComputeTextureParam(cs, d.filterYKernel, s_FilterDstId, (RTHandle)d.output);
                        cmd.DispatchCompute(cs, d.filterYKernel, gx, gy, gz);
                    }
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
