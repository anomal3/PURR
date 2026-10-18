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
    // Сбор входов FSR Frame Generation из URP (PURR) и передача их в FrameGenPlugin.dll.
    //
    // Кадр выглядит так:
    //  1. beginContextRendering: если включена защита UI — Screen Space Overlay рисует не URP (внутри render graph),
    //     а движок после SRP. URP решает это в AdjustUIOverlayOwnership до этого колбэка.
    //  2. beginCameraRendering главной камеры: в её рендерер ставится FrameGenInputsPass (BeforeRenderingPostProcessing,
    //     render resolution): глубина и векторы движения копируются в свои постоянные RenderTexture (указатели
    //     ID3D12Resource стабильны между кадрами), джиттер TAA этого кадра берётся из матриц камеры.
    //  3. endContextRendering: URP закончил кадр, backbuffer = готовый кадр без UI. IssuePluginEventAndData →
    //     DLL на рендер-потоке копирует backbuffer в HUD-less, делает ffxConfigure + PrepareV2.
    //  4. Движок рисует uGUI в backbuffer и вызывает Present — прокси FSR генерирует промежуточный кадр,
    //     находя UI по разнице backbuffer и HUD-less.
    // Там же живут ровный вывод (FrameGenPacing), маркеры Reflex / Anti-Lag 2 (FrameGenLatency) и motion blur при FG.
    [DisallowMultipleComponent]
    public sealed class FrameGenCapture : MonoBehaviour
    {
        const int ParamSlots = 4;  // рендер-поток отстаёт от главного — кольцо буферов параметров

        // Камера, для которой собираются входы; null — Camera.main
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
                enabled = false;  // редактор или DLL не загружена: ничего не трогаем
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

            // Смена разрешения / частоты монитора — уровень ровного вывода подбирается заново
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
            // Буферы параметров могут ещё читаться рендер-потоком этого кадра — освобождаем только при выходе
        }

        void OnApplicationQuit()
        {
            // Рендер-поток к этому моменту остановлен после последнего кадра
            if (m_params != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(m_params);
                m_params = IntPtr.Zero;
            }
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            m_resetPending = true;
            FrameGenPacing.Restart();  // другая сцена — другая нагрузка
        }

        bool UiProtectionActive()
        {
            FrameGenProfile p = FrameGeneration.Profile;
            // При HDR-выводе URP рисует UI в отдельный буфер и сам композитит его в final pass —
            // отдавать UI движку нельзя; FG работает, но UI интерполируется (см. README, риски)
            return p.enabled && p.uiProtection && FrameGeneration.IsAvailable && !HDROutputSettings.main.active;
        }

        void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (UiProtectionActive())
            {
                // URP только что (AdjustUIOverlayOwnership) забрал UI себе — возвращаем движку: тогда uGUI
                // рисуется после endContextRendering, а до него backbuffer — чистый кадр без UI
                SupportedRenderingFeatures.active.rendersUIOverlay = false;
                m_uiOwnershipTaken = true;
            }
            else
            {
                ReleaseUiOwnership();
            }
        }

        // Проход сбора входов — в рендерер главной камеры (документированный способ URP добавить проход из скрипта)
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
            // URP сам выставит rendersUIOverlay = true в начале следующего Render
            m_uiOwnershipTaken = false;
        }

        void OnEndContextRendering(ScriptableRenderContext context, List<Camera> cameras)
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

            uint flags = SystemInfo.usesReversedZBuffer ? FrameGenNative.PrepareDepthInverted : 0u;  // D3D12 — reversed-Z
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
                // FSR ждёт (предыдущая − текущая) в пикселях, ось Y вниз — как в backbuffer. URP, как и HDRP, хранит
                // (текущая − предыдущая) в UV; копия переворачивает строки (буферы на D3D лежат «снизу вверх»),
                // поэтому по X знак меняется (−width), а по Y — нет (+height) — как в HDRP-версии (проверено -fg-pan /
                // -fg-pitch). Джиттер: HDRP сдвигает плоскости фрустума на +j (картинка уходит на −j), URP сдвигает
                // клип-пространство на +j (картинка уходит на +j) — отсюда знаки обратные HDRP-версии: (+x, −y).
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

    // Проход URP: копия глубины и векторов движения главной камеры в свои RenderTexture (render resolution) и
    // джиттер TAA этого кадра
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
            public Vector2 jitter;      // пиксели рендера, сдвиг картинки (URP: клип-пространство на +jitter)
            public bool    sizeChanged;
            public RenderTexture depthTexture;   // для диагностики (-fg-diag)
            public RenderTexture motionTexture;
        }

        static readonly int s_depthId     = Shader.PropertyToID("_FrameGenDepth");
        static readonly int s_motionId    = Shader.PropertyToID("_FrameGenMotionVectors");
        static readonly int s_depthOutId  = Shader.PropertyToID("_FrameGenDepthOut");
        static readonly int s_motionOutId = Shader.PropertyToID("_FrameGenMotionOut");
        static readonly int s_sizeId      = Shader.PropertyToID("_FrameGenSize");

        internal Captured LastCapture;

        // Диагностика (-fg-diag): запрос чтения копий с GPU в том же command buffer, сразу после копирования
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
                Debug.LogError("[FrameGen] compute shader FrameGenCopyInputs не найден");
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

            // джиттер TAA: URP умножает проекцию слева на Translate(ox, oy) в клип-пространстве;
            // camera.projectionMatrix — без джиттера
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

        // Пересоздание при смене разрешения рендера (ресайз окна, render scale)
        bool EnsureTargets(int w, int h)
        {
            if (m_depth != null && m_depth.width == w && m_depth.height == h)
                return false;
            ReleaseTargets();
            m_depthHandle  = Create("FrameGen.Depth", w, h, GraphicsFormat.R32_SFloat);
            m_motionHandle = Create("FrameGen.MotionVectors", w, h, GraphicsFormat.R16G16_SFloat);
            m_depth  = m_depthHandle.rt;
            m_motion = m_motionHandle.rt;
            // На D3D12 GetNativeTexturePtr — ID3D12Resource*. Разово при создании (синхронизация с рендер-потоком)
            m_depthPtr  = m_depth.GetNativeTexturePtr();
            m_motionPtr = m_motion.GetNativeTexturePtr();
            return true;
        }

        static RTHandle Create(string name, int w, int h, GraphicsFormat format) =>
            RTHandles.Alloc(w, h, colorFormat: format, enableRandomWrite: true, filterMode: FilterMode.Point,
                wrapMode: TextureWrapMode.Clamp, useMipMap: false, autoGenerateMips: false, name: name);

        void ReleaseTargets()
        {
            // Старые текстуры FSR мог ещё читать в prepare прошлого кадра — Unity уничтожает их отложенно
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
