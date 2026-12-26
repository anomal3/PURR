using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace FrameGen
{
    // Gathers the FSR Frame Generation inputs from URP (PURR) and passes them to FrameGenPlugin.dll.
    //
    // A frame goes like this:
    //  1. beginContextRendering: if UI protection is on, Screen Space Overlay is drawn not by URP (inside the render graph)
    //     but by the engine after the SRP. URP decides this in AdjustUIOverlayOwnership before this callback.
    //  2. beginCameraRendering of the main camera: FrameGenInputsPass is enqueued in its renderer (BeforeRenderingPostProcessing,
    //     render resolution): depth and motion vectors are copied into dedicated persistent RenderTextures (the
    //     ID3D12Resource pointers stay stable between frames), and this frame's TAA jitter is taken from the camera matrices.
    //  3. endContextRendering: URP has finished the frame, the backbuffer holds the finished frame without UI. IssuePluginEventAndData ->
    //     on the render thread the DLL copies the backbuffer into the HUD-less texture and runs ffxConfigure + PrepareV2.
    //  4. The engine draws uGUI into the backbuffer and calls Present; the FSR proxy generates the intermediate frame,
    //     finding the UI from the difference between the backbuffer and the HUD-less texture.
    // Even pacing (FrameGenPacing), Reflex / Anti-Lag 2 markers (FrameGenLatency) and motion blur under FG also live here.
    [DisallowMultipleComponent]
    public sealed class FrameGenCapture : MonoBehaviour
    {
        const int ParamSlots = 4;  // the render thread lags behind the main thread, hence a ring of parameter buffers

        // Camera whose inputs are gathered; null means Camera.main
        public static Camera TargetCamera;

        internal static FrameGenCapture Instance { get; private set; }
        internal FrameGenInputsPass Pass => m_pass;
        internal float MotionBlurWeight => m_motionBlur != null ? m_motionBlur.Weight : 0f;
        internal float GameFps { get; private set; }
        float m_fpsTime;
        int   m_fpsFrames;

        FrameGenInputsPass m_pass;
        CommandBuffer      m_cmd;
        IntPtr             m_eventFunc;
        IntPtr             m_params;
        int                m_paramSlot;
        int                m_paramSize;
        bool               m_uiOwnershipTaken;
        bool               m_resetPending = true;
        int                m_lastSubmittedFrame = -1;
        FrameGenMotionBlurOverride m_motionBlur;
        int                m_screenW, m_screenH;
        double             m_screenHz;

        internal static bool IsTargetCamera(Camera cam)
        {
            if (cam == null || cam.cameraType != CameraType.Game || cam.targetTexture != null)
                return false;
            Camera target = TargetCamera != null ? TargetCamera : Camera.main;
            return cam == target;
        }

        void OnEnable()
        {
            if (!FrameGenNative.Available)
            {
                enabled = false;  // Editor, or the DLL is not loaded: leave everything alone
                return;
            }

            Instance    = this;
            m_eventFunc = FrameGenNative.FgpGetRenderEventAndDataFunc();
            m_paramSize = Marshal.SizeOf<FrameGenNative.PrepareParams>();
            if (m_params == IntPtr.Zero)
                m_params = Marshal.AllocHGlobal(m_paramSize * ParamSlots);
            m_cmd       = new CommandBuffer { name = "FrameGen.Prepare" };
            m_pass      = new FrameGenInputsPass();

            m_motionBlur = new FrameGenMotionBlurOverride(transform);
            FrameGenLatency.Install();

            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
            RenderPipelineManager.beginCameraRendering  += OnBeginCameraRendering;
            RenderPipelineManager.endContextRendering   += OnEndContextRendering;
            SceneManager.sceneLoaded                    += OnSceneLoaded;
            FrameGeneration.Apply();
        }

        void Update()
        {
            m_fpsTime += Time.unscaledDeltaTime;
            m_fpsFrames++;
            if (m_fpsTime >= 0.5f)
            {
                GameFps     = m_fpsFrames / m_fpsTime;
                m_fpsTime   = 0f;
                m_fpsFrames = 0;
            }

            // Resolution / monitor refresh rate changed: the even pacing level is selected again
            double hz = FrameGenPacing.RefreshRate();
            if (Screen.width != m_screenW || Screen.height != m_screenH || System.Math.Abs(hz - m_screenHz) > 0.5)
            {
                m_screenW  = Screen.width;
                m_screenH  = Screen.height;
                m_screenHz = hz;
                FrameGenPacing.Restart();
            }
            FrameGenPacing.Tick();
            m_motionBlur?.Update(FrameGeneration.IsGenerating, FrameGeneration.Profile.motionBlur);
        }

        void OnDisable()
        {
            RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
            RenderPipelineManager.beginCameraRendering  -= OnBeginCameraRendering;
            RenderPipelineManager.endContextRendering   -= OnEndContextRendering;
            SceneManager.sceneLoaded                    -= OnSceneLoaded;
            ReleaseUiOwnership();
            FrameGenLatency.Uninstall();
            m_motionBlur?.Destroy();
            m_motionBlur = null;
            m_pass?.Cleanup();
            m_pass = null;
            m_cmd?.Release();
            m_cmd = null;
            // The render thread may still be reading the parameter buffers for this frame, so they are only freed on quit
        }

        void OnApplicationQuit()
        {
            // By now the render thread has stopped after the last frame
            if (m_params != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(m_params);
                m_params = IntPtr.Zero;
            }
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            m_resetPending = true;
            FrameGenPacing.Restart();  // a different scene means a different load
        }

        bool UiProtectionActive()
        {
            FrameGenProfile p = FrameGeneration.Profile;
            // With HDR output URP draws the UI into a separate buffer and composites it in the final pass itself,
            // so the UI cannot be handed to the engine; FG works, but the UI gets interpolated (see README, risks)
            return p.enabled && p.uiProtection && FrameGeneration.IsAvailable && !HDROutputSettings.main.active;
        }

        // The engine draws the post-SRP Screen Space Overlay UI with whatever render target and viewport URP left bound: after
        // a pass at another resolution (upscaler input, half-size bloom) the UI came out shrunk into a corner of the screen,
        // with an upscaler or without one. Handing the UI over therefore ends with the full backbuffer bound again.
        void RestoreBackBufferForUi(ScriptableRenderContext context)
        {
            m_cmd.Clear();
            m_cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            m_cmd.SetViewport(new Rect(0f, 0f, Screen.width, Screen.height));
            m_cmd.DisableScissorRect();
            context.ExecuteCommandBuffer(m_cmd);
            context.Submit();
        }

        void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (UiProtectionActive())
            {
                // URP has just taken the UI for itself (AdjustUIOverlayOwnership); hand it back to the engine: uGUI is then
                // drawn after endContextRendering, and until then the backbuffer holds a clean frame without UI
                SupportedRenderingFeatures.active.rendersUIOverlay = false;
                m_uiOwnershipTaken = true;
            }
            else
            {
                ReleaseUiOwnership();
            }
        }

        // The input capture pass goes into the main camera's renderer (URP's documented way to add a pass from a script)
        void OnBeginCameraRendering(ScriptableRenderContext context, Camera cam)
        {
            if (m_pass == null || !IsTargetCamera(cam))
                return;
            var data = cam.GetUniversalAdditionalCameraData();
            if (data == null || data.renderType != CameraRenderType.Base || data.scriptableRenderer == null)
                return;
            data.scriptableRenderer.EnqueuePass(m_pass);
        }

        void ReleaseUiOwnership()
        {
            // URP sets rendersUIOverlay = true itself at the start of the next Render
            m_uiOwnershipTaken = false;
        }

        void OnEndContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            SubmitInputs(context, cameras);
            if (m_uiOwnershipTaken) RestoreBackBufferForUi(context);
        }

        void SubmitInputs(ScriptableRenderContext context, List<Camera> cameras)
        {
            FrameGenInputsPass.Captured c = m_pass != null ? m_pass.LastCapture : default;
            if (!c.valid || c.frame != Time.frameCount || m_lastSubmittedFrame == Time.frameCount)
                return;
            if (c.camera == null || !cameras.Contains(c.camera))
                return;
            m_lastSubmittedFrame = Time.frameCount;

            Camera cam   = c.camera;
            bool   reset = m_resetPending || c.sizeChanged || FrameGeneration.ConsumeResetRequest();
            m_resetPending = false;

            uint flags = SystemInfo.usesReversedZBuffer ? FrameGenNative.PrepareDepthInverted : 0u;  // D3D12 uses reversed-Z
            if (reset)
                flags |= FrameGenNative.PrepareReset;
            if (m_uiOwnershipTaken)
                flags |= FrameGenNative.PrepareHudLessFromBackBuffer;

            Transform t = cam.transform;
            Vector3 pos = t.position, up = t.up, right = t.right, fwd = t.forward;
            var p = new FrameGenNative.PrepareParams
            {
                structSize              = (uint)m_paramSize,
                flags                   = flags,
                depth                   = c.depthPtr,
                motionVectors           = c.motionPtr,
                renderWidth             = (uint)c.width,
                renderHeight            = (uint)c.height,
                // FSR expects (previous − current) in pixels with Y pointing down, as in the backbuffer. URP, like HDRP, stores
                // (current − previous) in UV; the copy flips the rows (D3D buffers are stored bottom-up),
                // so the sign flips on X (−width) but not on Y (+height), same as the HDRP version (verified with -fg-pan /
                // -fg-pitch). Jitter: HDRP shifts the frustum planes by +j (the image moves by −j), URP shifts
                // clip space by +j (the image moves by +j), hence the signs are the reverse of the HDRP version: (+x, −y).
                jitterX                 = c.jitter.x,
                jitterY                 = -c.jitter.y,
                motionVectorScaleX      = -c.width,
                motionVectorScaleY      = c.height,
                frameTimeDeltaMs        = Time.unscaledDeltaTime * 1000f,
                cameraNear              = cam.nearClipPlane,
                cameraFar               = cam.farClipPlane,
                cameraFovAngleVertical  = cam.fieldOfView * Mathf.Deg2Rad,
                viewSpaceToMetersFactor = 1f,
                cameraPositionX = pos.x, cameraPositionY = pos.y, cameraPositionZ = pos.z,
                cameraUpX = up.x, cameraUpY = up.y, cameraUpZ = up.z,
                cameraRightX = right.x, cameraRightY = right.y, cameraRightZ = right.z,
                cameraForwardX = fwd.x, cameraForwardY = fwd.y, cameraForwardZ = fwd.z,
            };

            IntPtr slot = m_params + m_paramSlot * m_paramSize;
            m_paramSlot = (m_paramSlot + 1) % ParamSlots;
            Marshal.StructureToPtr(p, slot, false);

            m_cmd.Clear();
            m_cmd.IssuePluginEventAndData(m_eventFunc, FrameGenNative.EventPrepare, slot);
            context.ExecuteCommandBuffer(m_cmd);
            context.Submit();
        }
    }

    // URP pass: copies the main camera's depth and motion vectors into dedicated RenderTextures (render resolution) and
    // records this frame's TAA jitter
    public sealed class FrameGenInputsPass : ScriptableRenderPass
    {
        internal struct Captured
        {
            public bool    valid;
            public int     frame;
            public Camera  camera;
            public IntPtr  depthPtr;
            public IntPtr  motionPtr;
            public int     width;
            public int     height;
            public Vector2 jitter;      // render pixels, image shift (URP: clip space by +jitter)
            public bool    sizeChanged;
            public RenderTexture depthTexture;   // for diagnostics (-fg-diag)
            public RenderTexture motionTexture;
        }

        static readonly int s_depthId     = Shader.PropertyToID("_FrameGenDepth");
        static readonly int s_motionId    = Shader.PropertyToID("_FrameGenMotionVectors");
        static readonly int s_depthOutId  = Shader.PropertyToID("_FrameGenDepthOut");
        static readonly int s_motionOutId = Shader.PropertyToID("_FrameGenMotionOut");
        static readonly int s_sizeId      = Shader.PropertyToID("_FrameGenSize");

        internal Captured LastCapture;

        // Diagnostics (-fg-diag): GPU readback request for the copies in the same command buffer, right after copying
        internal static Action<AsyncGPUReadbackRequest> DiagMotionCallback;
        internal static Action<AsyncGPUReadbackRequest> DiagDepthCallback;

        ComputeShader m_shader;
        int           m_kernel = -1;
        RenderTexture m_depth;
        RenderTexture m_motion;
        RTHandle      m_depthHandle;
        RTHandle      m_motionHandle;
        IntPtr        m_depthPtr;
        IntPtr        m_motionPtr;

        public FrameGenInputsPass()
        {
            renderPassEvent  = RenderPassEvent.BeforeRenderingPostProcessing;
            profilingSampler = new ProfilingSampler("FrameGen inputs (depth + motion vectors)");
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Motion);
            m_shader = Resources.Load<ComputeShader>("FrameGenCopyInputs");
            if (m_shader != null)
                m_kernel = m_shader.FindKernel("CopyInputs");
            else
                Debug.LogError("[FrameGen] compute shader FrameGenCopyInputs not found");
        }

        class PassData
        {
            public ComputeShader shader;
            public int           kernel;
            public TextureHandle depth, motion, depthOut, motionOut;
            public Vector4       size;
            public RenderTexture diagDepth, diagMotion;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData   = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            Camera cam = cameraData.camera;
            if (m_kernel < 0 || !FrameGenCapture.IsTargetCamera(cam) || cameraData.xr.enabled)
                return;
            TextureHandle depth  = resourceData.cameraDepthTexture;
            TextureHandle motion = resourceData.motionVectorColor;
            if (!depth.IsValid() || !motion.IsValid())
                return;

            int w = cameraData.cameraTargetDescriptor.width;
            int h = cameraData.cameraTargetDescriptor.height;
            bool sizeChanged = EnsureTargets(w, h);

            // TAA jitter: URP left-multiplies the projection by Translate(ox, oy) in clip space;
            // camera.projectionMatrix has no jitter
            Matrix4x4 jittered = cameraData.GetProjectionMatrix();
            Matrix4x4 plain    = cam.projectionMatrix;
            Vector2 offset = cam.orthographic
                ? new Vector2(jittered.m03 - plain.m03, jittered.m13 - plain.m13)
                : new Vector2(plain.m02 - jittered.m02, plain.m12 - jittered.m12);
            Vector2 jitter = new Vector2(offset.x * 0.5f * w, offset.y * 0.5f * h);

            using (var builder = renderGraph.AddUnsafePass<PassData>("FrameGen inputs", out var data, profilingSampler))
            {
                data.shader    = m_shader;
                data.kernel    = m_kernel;
                data.depth     = depth;
                data.motion    = motion;
                data.depthOut  = renderGraph.ImportTexture(m_depthHandle);
                data.motionOut = renderGraph.ImportTexture(m_motionHandle);
                data.size      = new Vector4(w, h, 0f, 0f);
                bool diag = DiagMotionCallback != null && DiagDepthCallback != null;
                data.diagDepth  = diag ? m_depth : null;
                data.diagMotion = diag ? m_motion : null;
                builder.UseTexture(depth, AccessFlags.Read);
                builder.UseTexture(motion, AccessFlags.Read);
                builder.UseTexture(data.depthOut, AccessFlags.WriteAll);
                builder.UseTexture(data.motionOut, AccessFlags.WriteAll);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    cmd.SetComputeVectorParam(d.shader, s_sizeId, d.size);
                    cmd.SetComputeTextureParam(d.shader, d.kernel, s_depthId, d.depth);
                    cmd.SetComputeTextureParam(d.shader, d.kernel, s_motionId, d.motion);
                    cmd.SetComputeTextureParam(d.shader, d.kernel, s_depthOutId, d.depthOut);
                    cmd.SetComputeTextureParam(d.shader, d.kernel, s_motionOutId, d.motionOut);
                    cmd.DispatchCompute(d.shader, d.kernel, ((int)d.size.x + 7) / 8, ((int)d.size.y + 7) / 8, 1);
                    if (d.diagMotion != null && DiagMotionCallback != null && DiagDepthCallback != null)
                    {
                        cmd.RequestAsyncReadback(d.diagMotion, DiagMotionCallback);
                        cmd.RequestAsyncReadback(d.diagDepth, DiagDepthCallback);
                        DiagMotionCallback = null;
                        DiagDepthCallback  = null;
                    }
                });
            }

            LastCapture = new Captured
            {
                valid       = true,
                frame       = Time.frameCount,
                camera      = cam,
                depthPtr    = m_depthPtr,
                motionPtr   = m_motionPtr,
                width       = w,
                height      = h,
                jitter      = jitter,
                sizeChanged = sizeChanged,
                depthTexture  = m_depth,
                motionTexture = m_motion,
            };
        }

        // Recreated when the render resolution changes (window resize, render scale)
        bool EnsureTargets(int w, int h)
        {
            if (m_depth != null && m_depth.width == w && m_depth.height == h)
                return false;
            ReleaseTargets();
            m_depthHandle  = Create("FrameGen.Depth", w, h, GraphicsFormat.R32_SFloat);
            m_motionHandle = Create("FrameGen.MotionVectors", w, h, GraphicsFormat.R16G16_SFloat);
            m_depth  = m_depthHandle.rt;
            m_motion = m_motionHandle.rt;
            // On D3D12 GetNativeTexturePtr returns ID3D12Resource*. Called once at creation (it syncs with the render thread)
            m_depthPtr  = m_depth.GetNativeTexturePtr();
            m_motionPtr = m_motion.GetNativeTexturePtr();
            return true;
        }

        static RTHandle Create(string name, int w, int h, GraphicsFormat format) =>
            RTHandles.Alloc(w, h, colorFormat: format, enableRandomWrite: true, filterMode: FilterMode.Point,
                wrapMode: TextureWrapMode.Clamp, useMipMap: false, autoGenerateMips: false, name: name);

        void ReleaseTargets()
        {
            // FSR may still be reading the old textures in the previous frame's prepare; Unity destroys them deferred
            m_depthHandle?.Release();
            m_motionHandle?.Release();
            m_depthHandle = m_motionHandle = null;
            m_depth = m_motion = null;
            m_depthPtr = m_motionPtr = IntPtr.Zero;
        }

        internal void Cleanup()
        {
            ReleaseTargets();
            LastCapture = default;
        }
    }
}
