#if ENABLE_UPSCALER_FRAMEWORK && (UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN)
using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR FSR: AMD FidelityFX Super Resolution 3.1 / 4 (FidelityFX SDK 2.x, AMD's signed upscaler DLL) as an upscaler of
    /// URP 17.6's upscaler framework - pick "AMD FidelityFX Super Resolution 3.1 / 4" as the URP asset's upscaler. The native
    /// side is PurrFsrUpscaler.dll (FrameGen/Runtime/Plugins/x86_64, sources in the FrameGen repository's upscaler/): FSR runs
    /// on the render thread inside Unity's D3D12 command list. Inputs follow Unity's own FSR2 / DLSS upscalers (jitter,
    /// motion vector scale, depth); colour, depth and motion vectors are copied into persistent textures first, so the
    /// native pointers are taken once per allocation. D3D12 only; FSR 4 needs AMD RDNA 4 (elsewhere FSR 3.1 runs).
    /// </summary>
    public sealed class PurrFsrUpscaler : AbstractUpscaler
    {
        /// <summary>The name in the URP asset's upscaler list.</summary>
        public static readonly string upscalerName = "AMD FidelityFX Super Resolution 3.1 / 4";

        static readonly float[] k_Ratios = { 1.0f, 1.5f, 1.7f, 2.0f, 3.0f };

        readonly bool m_Ready;
        static ComputeShader s_Copy;
        static int s_CopyKernel = -1;

        /// <summary>Creates the upscaler; it reports itself unavailable without D3D12 or the FSR DLLs.</summary>
        public PurrFsrUpscaler()
        {
            m_Ready = PurrFsrNative.Available();
        }

        /// <summary>Whether FSR can run (D3D12, the plugin and AMD's DLLs loaded, an FSR version for this GPU).</summary>
        public bool isAvailable => m_Ready;

        /// <summary>The FSR versions AMD's SDK offers on this GPU ("FSR 3.1.5", "FSR 4.1.1", ...).</summary>
        public static string[] availableVersions => PurrFsrNative.Available() ? PurrFsrNative.Versions() : Array.Empty<string>();

        static int s_LastContextId;

        /// <summary>The FSR version the last upscaled camera runs ("3.1.5", ...), empty before its first frame ran.</summary>
        public static string activeVersion => s_LastContextId != 0 ? PurrFsrNative.ContextVersionName(s_LastContextId) : string.Empty;

        /// <summary>The native result of the last upscaled camera's last frame (0 OK, negative an error, -5 none yet).</summary>
        public static int lastResult => s_LastContextId != 0 ? PurrFsrNative.LastResult(s_LastContextId) : -5;

        /// <summary>The last message of the FSR runtime or the plugin (errors, warnings).</summary>
        public static string lastMessage => PurrFsrNative.LastMessage();

        /// <summary>AMD's runtime checks of the inputs (messages in lastMessage and %TEMP%/PurrFsrUpscaler_<process id>.log); new contexts only.</summary>
        public static bool debugChecking { get; set; }

        /// <summary>
        /// The FSR a version choice runs on this GPU: Automatic is FSR 4 only on AMD (the loader would otherwise be free to
        /// pick the machine-learning FSR 4 provider on hardware it is not made for), FSR 3.1 on NVIDIA and Intel.
        /// </summary>
        public static PurrFsrVersion EffectiveVersion(PurrFsrVersion version)
        {
            const int k_AmdVendorId = 0x1002;
            if (version == PurrFsrVersion.Automatic && SystemInfo.graphicsDeviceVendorID != k_AmdVendorId)
                return PurrFsrVersion.FSR3;
            return version;
        }

        static bool s_Warned;

        /// <inheritdoc/>
        public override string name => upscalerName;
        /// <inheritdoc/>
        public override bool isTemporal => true;
        /// <inheritdoc/>
        public override bool supportsSharpening => true;
        /// <inheritdoc/>
        public override bool hasQualityMode => true;

        /// <inheritdoc/>
        public override IUpscalerContext CreateContext(UpscalerOptions options, Vector2Int displayResolution)
        {
            if (!m_Ready || options is not PurrFsrOptions fsrOptions)
                return null;
            return new PurrFsrUpscalerContext(fsrOptions, displayResolution);
        }

        /// <inheritdoc/>
        public override void CalculateJitter(int frameIndex, float upscaleRatio, out Vector2 jitter, out bool allowScaling)
        {
            // FSR's sequence: Halton (2, 3) over 8 * ratio^2 phases (ffxQueryDescUpscaleGetJitterPhaseCount)
            int phases = Mathf.Max(1, Mathf.FloorToInt(8f * upscaleRatio * upscaleRatio + 0.5f));
            int index = (frameIndex % phases) + 1;
            jitter = new Vector2(HaltonSequence.Get(index, 2) - 0.5f, HaltonSequence.Get(index, 3) - 0.5f);
            allowScaling = false;
        }

        /// <inheritdoc/>
        public override UpscalerResolutionInfo GetResolutionInfo(Vector2Int displayResolution, UpscalerOptions options)
        {
            if (!m_Ready || options is not PurrFsrOptions fsrOptions)
                return UpscalerResolutionInfo.Fixed(displayResolution);
            UpscalerResolutionInfo info;
            if (fsrOptions.resolutionMode == UpscalerResolutionMode.CustomScaling)
                info = base.GetResolutionInfo(displayResolution, options);
            else
                info = UpscalerResolutionInfo.Fixed(RenderResolution(displayResolution, fsrOptions.quality));
            info.recommendedMinScale = 1f / 3f;
            return info;
        }

        /// <summary>The render resolution of a quality mode (FSR's ratios).</summary>
        public static Vector2Int RenderResolution(Vector2Int displayResolution, PurrFsrQuality quality)
        {
            float ratio = k_Ratios[Mathf.Clamp((int)quality, 0, k_Ratios.Length - 1)];
            return new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(displayResolution.x / ratio)), Mathf.Max(1, Mathf.RoundToInt(displayResolution.y / ratio)));
        }

        /// <inheritdoc/>
        public override float CalculateMipBias(Vector2Int preUpscaleResolution, Vector2Int postUpscaleResolution)
        {
            // AMD's recommendation: log2(render / display) - 1
            float x = Mathf.Log((float)preUpscaleResolution.x / postUpscaleResolution.x, 2f);
            float y = Mathf.Log((float)preUpscaleResolution.y / postUpscaleResolution.y, 2f);
            return Mathf.Min(x, y) - 1f;
        }

        class PassData
        {
            public PurrFsrUpscalerContext context;
            public PurrFsrNative.CreateParams create;
            public bool needsCreate;
            public PurrFsrNative.DispatchParams dispatch;
            public TextureHandle color;
            public TextureHandle depth;
            public TextureHandle motion;
            public Vector2Int renderSize;
            public Vector2Int motionSize;
        }

        /// <inheritdoc/>
        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            if (!m_Ready)
                return;
            UpscalingIO io = frameData.Get<UpscalingIO>();
            if (io.context is not PurrFsrUpscalerContext context)
                return;
            if (s_Copy == null)
            {
                s_Copy = Resources.Load<ComputeShader>("PurrUpscaling/PurrUpscaleCopy");
                if (s_Copy == null)
                    return;
                s_CopyKernel = s_Copy.FindKernel("PurrUpscaleCopy");
            }

            // The previous frame's outcome (the render thread ran it by now)
            s_LastContextId = context.id;
            int result = context.lastResult;
            if (result != -5)
            {
                if (result < 0 && !s_Warned)
                {
                    s_Warned = true;
                    Debug.LogWarning($"PURR FSR: error {result} - {PurrFsrNative.LastMessage()}");
                }
            }

            var options = io.options as PurrFsrOptions;
            Vector2Int renderSize = io.preUpscaleResolution;
            Vector2Int maxRenderSize = Vector2Int.Max(io.maxPreUpscaleResolution, renderSize);
            Vector2Int displaySize = io.postUpscaleResolution;
            if (renderSize.x <= 0 || renderSize.y <= 0 || displaySize.x <= 0 || displaySize.y <= 0)
                return;

            uint flags = PurrFsrNative.CreateAutoExposure;
            if (io.hdrInput)
                flags |= PurrFsrNative.CreateHdr;
            if (io.invertedDepth)
                flags |= PurrFsrNative.CreateDepthInverted;
            if (io.jitteredMotionVectors)
                flags |= PurrFsrNative.CreateMotionJitterCancel;
            if (io.dynamicResolution.HasValue)
                flags |= PurrFsrNative.CreateDynamicResolution;
            bool displayResolutionMotion = io.motionVectorTextureSize == displaySize && displaySize != renderSize;
            if (displayResolutionMotion)
                flags |= PurrFsrNative.CreateDisplayResolutionMotion;
            if (debugChecking)
                flags |= PurrFsrNative.CreateDebugChecking;

            Vector2Int motionSize = displayResolutionMotion ? displaySize : renderSize;
            bool needsCreate = context.Ensure(maxRenderSize, displaySize, motionSize, flags, EffectiveVersion(options != null ? options.version : PurrFsrVersion.Automatic));
            TextureHandle output = renderGraph.ImportTexture(context.output);

            using (var builder = renderGraph.AddUnsafePass<PassData>("PURR FSR Upscale", out var passData, new ProfilingSampler("PURR FSR")))
            {
                float motionSign = io.motionVectorDirection == UpscalingIO.MotionVectorDirection.PreviousFrameToCurrentFrame ? -1f : 1f;
                float motionScaleX = io.motionVectorDomain == UpscalingIO.MotionVectorDomain.NDC ? io.motionVectorTextureSize.x : 1f;
                float motionScaleY = io.motionVectorDomain == UpscalingIO.MotionVectorDomain.NDC ? io.motionVectorTextureSize.y : 1f;

                passData.context = context;
                passData.needsCreate = needsCreate;
                passData.create = context.createParams;
                passData.renderSize = renderSize;
                passData.motionSize = motionSize;
                passData.dispatch = new PurrFsrNative.DispatchParams
                {
                    structSize = (uint)Marshal.SizeOf<PurrFsrNative.DispatchParams>(),
                    contextId = context.id,
                    color = context.colorPtr,
                    depth = context.depthPtr,
                    motionVectors = context.motionPtr,
                    output = context.outputPtr,
                    exposure = IntPtr.Zero,
                    reactive = IntPtr.Zero,
                    jitterX = io.subpixelJitter.x,
                    jitterY = io.subpixelJitter.y,
                    motionVectorScaleX = motionSign * motionScaleX,
                    motionVectorScaleY = motionSign * motionScaleY,
                    renderWidth = (uint)renderSize.x,
                    renderHeight = (uint)renderSize.y,
                    upscaleWidth = (uint)displaySize.x,
                    upscaleHeight = (uint)displaySize.y,
                    sharpness = options != null ? options.sharpness : 0f,
                    enableSharpening = options != null && options.enableSharpening ? 1 : 0,
                    // milliseconds; an edit-mode or first frame reports ~0, which FSR reads as a broken input
                    frameTimeDeltaMs = io.deltaTime > 0.001f ? Mathf.Min(io.deltaTime * 1000f, 100f) : 16.67f,
                    preExposure = 1f,
                    reset = io.resetHistory ? 1 : 0,
                    cameraNear = io.nearClipPlane,
                    cameraFar = io.farClipPlane,
                    cameraFovVertical = io.fieldOfViewDegrees * Mathf.Deg2Rad,
                    viewSpaceToMeters = 1f,
                    dispatchFlags = 0,
                };

                builder.UseTexture(io.cameraColor);
                builder.UseTexture(io.cameraDepth);
                builder.UseTexture(io.motionVectorColor);
                builder.UseTexture(output, AccessFlags.Write);
                passData.color = io.cameraColor;
                passData.depth = io.cameraDepth;
                passData.motion = io.motionVectorColor;
                builder.AllowPassCulling(false);

                builder.SetRenderFunc((PassData data, UnsafeGraphContext ctx) =>
                {
                    CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    var c = data.context;
                    Copy(cmd, data.color, c.color, data.renderSize);
                    Copy(cmd, data.depth, c.depth, data.renderSize);
                    Copy(cmd, data.motion, c.motion, data.motionSize);
                    if (data.needsCreate)
                        PurrFsrNative.IssueCreate(cmd, data.create);
                    PurrFsrNative.IssueDispatch(cmd, data.dispatch);
                });
            }

            io.cameraColor = output;
        }

        static void Copy(CommandBuffer cmd, RenderTargetIdentifier source, RTHandle destination, Vector2Int size)
        {
            cmd.SetComputeTextureParam(s_Copy, s_CopyKernel, PurrFsrNative.k_Source, source);
            cmd.SetComputeTextureParam(s_Copy, s_CopyKernel, PurrFsrNative.k_Destination, destination);
            cmd.SetComputeIntParams(s_Copy, PurrFsrNative.k_Size, size.x, size.y);
            cmd.DispatchCompute(s_Copy, s_CopyKernel, (size.x + 7) / 8, (size.y + 7) / 8, 1);
        }
    }

    /// <summary>PURR FSR's per-camera context: the native FSR context and the persistent input / output textures.</summary>
    public sealed class PurrFsrUpscalerContext : PluginUpscalerContext<PurrFsrUpscalerContext.Native, PurrFsrOptions>
    {
        /// <summary>The native side's handle (the context id it knows).</summary>
        public sealed class Native
        {
            internal int id;
        }

        static int s_NextId = 1;

        readonly PurrFsrQuality m_Quality;
        Vector2Int m_MaxRenderSize, m_DisplaySize, m_MotionSize;
        uint m_Flags;
        PurrFsrVersion m_Version;

        internal readonly int id;
        internal RTHandle color, depth, motion, output;
        internal IntPtr colorPtr, depthPtr, motionPtr, outputPtr;
        internal PurrFsrNative.CreateParams createParams;

        /// <summary>Creates the context (the native FSR context comes with the first frame).</summary>
        public PurrFsrUpscalerContext(PurrFsrOptions options, Vector2Int displayResolution) : base(displayResolution)
        {
            m_Quality = options.quality;
            m_Version = options.version;
            id = s_NextId++;
        }

        /// <summary>The FSR version the native context runs ("FSR 3.1.5", ...), empty before it exists.</summary>
        public string versionName => PurrFsrNative.ContextVersionName(id);

        /// <summary>The result of the last native call for this context (0 OK).</summary>
        public int lastResult => PurrFsrNative.LastResult(id);

        // (Re)allocates the textures and asks for a new native context when a size, a flag or the version changed
        internal bool Ensure(Vector2Int maxRenderSize, Vector2Int displaySize, Vector2Int motionSize, uint flags, PurrFsrVersion version)
        {
            if (m_NativeContext != null && maxRenderSize == m_MaxRenderSize && displaySize == m_DisplaySize &&
                motionSize == m_MotionSize && flags == m_Flags && version == m_Version && output != null && output.rt != null)
                return false;

            ReleaseTextures();
            m_MaxRenderSize = maxRenderSize;
            m_DisplaySize = displaySize;
            m_MotionSize = motionSize;
            m_Flags = flags;
            m_Version = version;

            color = Alloc(maxRenderSize, GraphicsFormat.R16G16B16A16_SFloat, "PURR FSR Color");
            depth = Alloc(maxRenderSize, GraphicsFormat.R32_SFloat, "PURR FSR Depth");
            motion = Alloc(Vector2Int.Max(motionSize, maxRenderSize), GraphicsFormat.R16G16_SFloat, "PURR FSR Motion");
            output = Alloc(displaySize, GraphicsFormat.R16G16B16A16_SFloat, "PURR FSR Output");
            colorPtr = color.rt.GetNativeTexturePtr();
            depthPtr = depth.rt.GetNativeTexturePtr();
            motionPtr = motion.rt.GetNativeTexturePtr();
            outputPtr = output.rt.GetNativeTexturePtr();

            createParams = new PurrFsrNative.CreateParams
            {
                structSize = (uint)Marshal.SizeOf<PurrFsrNative.CreateParams>(),
                contextId = id,
                maxRenderWidth = (uint)maxRenderSize.x,
                maxRenderHeight = (uint)maxRenderSize.y,
                displayWidth = (uint)displaySize.x,
                displayHeight = (uint)displaySize.y,
                flags = flags,
                version = (int)version,
            };
            m_NativeContext ??= new Native { id = id };
            return true;
        }

        static RTHandle Alloc(Vector2Int size, GraphicsFormat format, string name)
        {
            var handle = RTHandles.Alloc(size.x, size.y, format, dimension: TextureDimension.Tex2D, enableRandomWrite: true,
                filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: name);
            handle.rt.Create();
            return handle;
        }

        void ReleaseTextures()
        {
            RTHandles.Release(color);
            RTHandles.Release(depth);
            RTHandles.Release(motion);
            RTHandles.Release(output);
            color = depth = motion = output = null;
            colorPtr = depthPtr = motionPtr = outputPtr = IntPtr.Zero;
        }

        /// <inheritdoc/>
        protected override void DestroyNativeContext(CommandBuffer cmd, Native context)
        {
            PurrFsrNative.IssueDestroy(cmd, context.id);
            ReleaseTextures();
        }

        /// <inheritdoc/>
        protected override bool ValidateOptions(PurrFsrOptions options) => options.quality == m_Quality;
    }

    /// <summary>PurrFsrUpscaler.dll.</summary>
    static class PurrFsrNative
    {
        const string k_Dll = "PurrFsrUpscaler";
        const int k_EventCreate = 0x50465501;
        const int k_EventDispatch = 0x50465502;
        const int k_EventDestroy = 0x50465503;
        const int k_Slots = 128;
        const int k_SlotSize = 256;

        internal const uint CreateHdr = 1u << 0;
        internal const uint CreateDisplayResolutionMotion = 1u << 1;
        internal const uint CreateMotionJitterCancel = 1u << 2;
        internal const uint CreateDepthInverted = 1u << 3;
        internal const uint CreateAutoExposure = 1u << 5;
        internal const uint CreateDynamicResolution = 1u << 6;
        internal const uint CreateDebugChecking = 1u << 7;

        internal static readonly int k_Source = Shader.PropertyToID("_Source");
        internal static readonly int k_Destination = Shader.PropertyToID("_Destination");
        internal static readonly int k_Size = Shader.PropertyToID("_Size");

        [StructLayout(LayoutKind.Sequential)]
        internal struct CreateParams
        {
            public uint structSize;
            public int contextId;
            public uint maxRenderWidth, maxRenderHeight;
            public uint displayWidth, displayHeight;
            public uint flags;
            public int version;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct DispatchParams
        {
            public uint structSize;
            public int contextId;
            public IntPtr color, depth, motionVectors, output, exposure, reactive;
            public float jitterX, jitterY;
            public float motionVectorScaleX, motionVectorScaleY;
            public uint renderWidth, renderHeight;
            public uint upscaleWidth, upscaleHeight;
            public float sharpness;
            public int enableSharpening;
            public float frameTimeDeltaMs;
            public float preExposure;
            public int reset;
            public float cameraNear, cameraFar, cameraFovVertical, viewSpaceToMeters;
            public uint dispatchFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct DestroyParams
        {
            public uint structSize;
            public int contextId;
        }

        [DllImport(k_Dll)] static extern int PfuGetApiVersion();
        [DllImport(k_Dll)] static extern int PfuIsAvailable();
        [DllImport(k_Dll)] static extern IntPtr PfuGetRenderEventAndDataFunc();
        [DllImport(k_Dll)] static extern int PfuGetLastResult(int contextId);
        [DllImport(k_Dll)] static extern int PfuGetVersionCount();
        [DllImport(k_Dll)] static extern int PfuGetVersionName(int index, StringBuilder buffer, int bufferSize);
        [DllImport(k_Dll)] static extern int PfuGetContextVersionName(int contextId, StringBuilder buffer, int bufferSize);
        [DllImport(k_Dll)] static extern int PfuGetLastMessage(StringBuilder buffer, int bufferSize);

        static IntPtr s_EventFunc;
        static IntPtr s_Ring;
        static int s_Slot;
        static bool s_Checked, s_Available;

        internal static bool Available()
        {
            if (s_Checked)
                return s_Available;
            s_Checked = true;
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
                return false;
            try
            {
                s_Available = PfuGetApiVersion() == 1 && PfuIsAvailable() != 0;
                if (s_Available)
                {
                    s_EventFunc = PfuGetRenderEventAndDataFunc();
                    s_Ring = Marshal.AllocHGlobal(k_Slots * k_SlotSize);
                }
                else
                    Debug.LogWarning("PURR FSR: not available - " + LastMessage());
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                Debug.LogWarning("PURR FSR: PurrFsrUpscaler.dll is missing (" + e.Message + ")");
                s_Available = false;
            }
            return s_Available;
        }

        // The render thread reads the parameters later: a ring of slots, many frames deep
        static IntPtr Slot<T>(T value) where T : struct
        {
            IntPtr slot = s_Ring + (s_Slot++ % k_Slots) * k_SlotSize;
            Marshal.StructureToPtr(value, slot, false);
            return slot;
        }

        internal static void IssueCreate(CommandBuffer cmd, CreateParams p)
        {
            if (s_Available)
                cmd.IssuePluginEventAndData(s_EventFunc, k_EventCreate, Slot(p));
        }

        internal static void IssueDispatch(CommandBuffer cmd, DispatchParams p)
        {
            if (s_Available)
                cmd.IssuePluginEventAndData(s_EventFunc, k_EventDispatch, Slot(p));
        }

        internal static void IssueDestroy(CommandBuffer cmd, int contextId)
        {
            if (s_Available && cmd != null)
                cmd.IssuePluginEventAndData(s_EventFunc, k_EventDestroy, Slot(new DestroyParams { structSize = 8, contextId = contextId }));
        }

        internal static int LastResult(int contextId) => s_Available ? PfuGetLastResult(contextId) : -3;

        internal static string ContextVersionName(int contextId)
        {
            if (!s_Available)
                return string.Empty;
            var sb = new StringBuilder(128);
            return PfuGetContextVersionName(contextId, sb, sb.Capacity) >= 0 ? sb.ToString() : string.Empty;
        }

        internal static string LastMessage()
        {
            try
            {
                var sb = new StringBuilder(1024);
                PfuGetLastMessage(sb, sb.Capacity);
                return sb.ToString();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>The FSR versions the SDK offers on this GPU.</summary>
        internal static string[] Versions()
        {
            if (!s_Available)
                return Array.Empty<string>();
            int count = PfuGetVersionCount();
            var names = new string[Mathf.Max(count, 0)];
            var sb = new StringBuilder(128);
            for (int i = 0; i < names.Length; i++)
            {
                sb.Clear();
                PfuGetVersionName(i, sb, sb.Capacity);
                names[i] = sb.ToString();
            }
            return names;
        }
    }

#if UNITY_EDITOR
    [InitializeOnLoad]
#endif
    static class PurrFsrRegistration
    {
        static PurrFsrRegistration() => Register();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Register() => UpscalerRegistry.Register<PurrFsrUpscaler, PurrFsrOptions>(PurrFsrUpscaler.upscalerName);
    }
}
#endif
