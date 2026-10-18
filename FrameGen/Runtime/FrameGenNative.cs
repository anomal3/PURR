using System;
using System.Runtime.InteropServices;

namespace FrameGen
{
    // P/Invoke к FrameGenPlugin.dll. Раскладка структур — один в один с plugin/include/FrameGenPlugin.h
    // (LayoutKind.Sequential даёт то же выравнивание, что MSVC x64: указатели и ulong по 8 байт).
    // Внутреннее: игра работает через FrameGeneration / FrameGenStatus, а не напрямую с DLL
    internal static class FrameGenNative
    {
        const string Dll = "FrameGenPlugin";
        public const uint ApiVersion = 4;
        public const int EventPrepare     = 0x46470001;  // FGP_UNITY_EVENT_PREPARE
        public const int EventRenderBegin = 0x46470002;  // FGP_UNITY_EVENT_RENDER_BEGIN (данные — frameID)

        // FgpLatencyMarker (= NV_LATENCY_MARKER_TYPE)
        public const uint MarkerSimulationEnd = 1;
        public const uint MarkerInputSample   = 6;

        // FgpPrepareFlags
        public const uint PrepareReset               = 1u << 0;
        public const uint PrepareDepthInverted       = 1u << 1;
        public const uint PrepareDepthInfinite       = 1u << 2;
        public const uint PrepareHudLessFromBackBuffer = 1u << 3;

        // FfxApiDispatchFramegenerationFlags (ffx_framegeneration.h)
        public const uint DebugTearLines     = 1u << 0;
        public const uint DebugResetIndicators = 1u << 1;
        public const uint DebugView          = 1u << 2;
        public const uint DebugPacingLines   = 1u << 4;

        [StructLayout(LayoutKind.Sequential)]
        public struct PrepareParams
        {
            public uint structSize;
            public uint flags;
            public IntPtr depth;          // ID3D12Resource* (RenderTexture.GetNativeTexturePtr)
            public IntPtr motionVectors;
            public IntPtr hudLess;        // в Unity не используется: DLL снимает копию backbuffer сама
            public uint depthState;       // заполняет DLL (через IUnityGraphicsD3D12v8::RequestResourceState)
            public uint motionVectorsState;
            public uint hudLessState;
            public uint renderWidth;
            public uint renderHeight;
            public float jitterX;
            public float jitterY;
            public float motionVectorScaleX;
            public float motionVectorScaleY;
            public float frameTimeDeltaMs;
            public float cameraNear;
            public float cameraFar;
            public float cameraFovAngleVertical;
            public float viewSpaceToMetersFactor;
            public float cameraPositionX, cameraPositionY, cameraPositionZ;
            public float cameraUpX, cameraUpY, cameraUpZ;
            public float cameraRightX, cameraRightY, cameraRightZ;
            public float cameraForwardX, cameraForwardY, cameraForwardZ;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Settings
        {
            public uint structSize;
            public int enabled;
            public int allowAsyncWorkloads;
            public uint debugFlags;
            public int onlyPresentGenerated;
            public float minBaseFps;
            public int presentSyncInterval;  // 0 — как у Unity; 1 — v-sync в прокси (ровный вывод без ограничителя драйвера)
            public int lowLatencyMode;       // FrameGenLowLatency
            public float frameLimitFps;      // ограничитель драйвера (Reflex / Anti-Lag 2); 0 — нет
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        public struct Stats
        {
            public uint structSize;
            public int hooksInstalled;
            public int swapChainWrapped;
            public int contextCreated;
            public int generating;
            public int autoDisabled;
            public int hostSwapChainIsWrapper;
            public int lastPrepareResult;
            public int hudLessActive;
            public uint renderWidth;
            public uint renderHeight;
            public uint displayWidth;
            public uint displayHeight;
            public uint backBufferFormat;
            public uint colorSpace;
            public float baseFps;
            public float presentedFps;
            public ulong frameId;
            public ulong appPresents;
            public ulong framesWithoutInputs;
            public ulong swapChainsWrapped;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string fgVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string swapChainVersion;
            public uint lastSyncInterval;
            public uint lastPresentFlags;
            public int reflexAvailable;
            public int reflexActive;
            public int reflexVrr;
            public uint reflexSleepIntervalUs;
            public float latencyMs;       // начало симуляции -> конец рендера на GPU (отчёт Reflex)
            public float latencySimMs;
            public float latencyQueueMs;
            public float gpuActiveMs;
            public float gpuFrameMs;
            public uint latencyFrames;
            public int lowLatencyTech;    // FrameGenLatencyTech
            public int antiLagActive;
        }

        [DllImport(Dll)] public static extern uint FgpGetApiVersion();
        [DllImport(Dll)] public static extern void FgpSetSettings(ref Settings settings);
        [DllImport(Dll)] public static extern void FgpGetSettings(ref Settings settings);
        [DllImport(Dll)] public static extern void FgpGetStats(ref Stats stats);
        [DllImport(Dll)] public static extern IntPtr FgpGetRenderEventAndDataFunc();
        [DllImport(Dll)] public static extern void FgpLowLatencyFrameStart(ulong frameId);
        [DllImport(Dll)] public static extern void FgpLowLatencyMarker(uint marker, ulong frameId);

        static bool s_checked;
        static bool s_available;

        // DLL есть только в Windows x64-плеере (в редакторе она отключена в настройках импорта:
        // хук DXGI в процессе редактора перехватил бы swapchain его окон)
        public static bool Available
        {
            get
            {
                if (s_checked)
                    return s_available;
                s_checked = true;
                try
                {
                    uint version = FgpGetApiVersion();
                    s_available = version == ApiVersion;
                    if (!s_available)
                        UnityEngine.Debug.LogError($"[FrameGen] FrameGenPlugin.dll API v{version}, пакет ожидает v{ApiVersion}");
                }
                catch (DllNotFoundException) { s_available = false; }
                catch (EntryPointNotFoundException) { s_available = false; }
                return s_available;
            }
        }

        public static bool TryGetStats(out Stats stats)
        {
            stats = new Stats { structSize = (uint)Marshal.SizeOf<Stats>() };
            if (!Available)
                return false;
            FgpGetStats(ref stats);
            return true;
        }
    }
}
