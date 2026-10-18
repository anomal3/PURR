using System;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.Rendering;

namespace FrameGen
{
    // Latency reduction in Unity (stage 6): frame markers for the driver, NVIDIA Reflex or AMD Anti-Lag 2
    // (the DLL decides which one this GPU has; the C# side is the same).
    //
    //   Initialization (the very start, before input polling in EarlyUpdate) -> FgpLowLatencyFrameStart:
    //       Reflex: NvAPI_D3D_Sleep + SIMULATION_START;  Anti-Lag 2: AntiLag2DX12::Update.
    //       This is where the driver holds back the main thread if the GPU cannot keep up: input is read later and the frame
    //       does not wait in the queue. TimeUpdate (Unity's v-sync / targetFrameRate wait) runs earlier.
    //   PostLateUpdate (start, before rendering) -> SIMULATION_END and a render-thread event carrying the frameID:
    //       when the render thread reaches it, it sets RENDERSUBMIT_START (Reflex only).
    //   Around Present the DLL sets the Reflex markers or Anti-Lag 2 MarkEndOfFrameRendering.
    //
    // frameID is our own counter: it travels to the render thread through a command buffer, so the markers of one frame
    // from different threads match even when the render thread lags a frame behind.
    internal static class FrameGenLatency
    {
        struct FrameStartSystem { }
        struct SimulationEndSystem { }

        static bool          s_installed;
        static ulong         s_frameId;
        static CommandBuffer s_renderBegin;
        static IntPtr        s_eventFunc;

        internal static void Install()
        {
            if (s_installed || !FrameGenNative.Available)
                return;
            s_eventFunc   = FrameGenNative.FgpGetRenderEventAndDataFunc();
            s_renderBegin = new CommandBuffer { name = "FrameGen.RenderBegin" };

            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            bool ok = Insert(ref loop, typeof(Initialization), 0,
                             new PlayerLoopSystem { type = typeof(FrameStartSystem), updateDelegate = OnFrameStart });
            ok &= Insert(ref loop, typeof(PostLateUpdate), 0,
                         new PlayerLoopSystem { type = typeof(SimulationEndSystem), updateDelegate = OnSimulationEnd });
            if (!ok)
            {
                Debug.LogWarning("[FrameGen] low latency: Initialization/PostLateUpdate not found in the PlayerLoop, markers are not set");
                return;
            }
            PlayerLoop.SetPlayerLoop(loop);
            s_installed = true;
        }

        internal static void Uninstall()
        {
            if (!s_installed)
                return;
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            Remove(ref loop, typeof(FrameStartSystem));
            Remove(ref loop, typeof(SimulationEndSystem));
            PlayerLoop.SetPlayerLoop(loop);
            s_installed = false;
            s_renderBegin?.Release();
            s_renderBegin = null;
        }

        static void OnFrameStart()
        {
            // Sleep is always called (even with Reflex Off), as NVIDIA recommends: the driver panel FPS limit and the latency
            // report for the overlay keep working; low latency mode is enabled by a setting (FgpSettings.lowLatencyMode); for Anti-Lag 2 this is where the delay is inserted
            s_frameId++;
            FrameGenNative.FgpLowLatencyFrameStart(s_frameId);
        }

        static void OnSimulationEnd()
        {
            if (s_frameId == 0)
                return;
            FrameGenNative.FgpLowLatencyMarker(FrameGenNative.MarkerSimulationEnd, s_frameId);
            s_renderBegin.Clear();
            s_renderBegin.IssuePluginEventAndData(s_eventFunc, FrameGenNative.EventRenderBegin, new IntPtr((long)s_frameId));
            Graphics.ExecuteCommandBuffer(s_renderBegin);
        }

        static bool Insert(ref PlayerLoopSystem loop, Type parent, int index, PlayerLoopSystem system)
        {
            if (loop.subSystemList == null)
                return false;
            for (int i = 0; i < loop.subSystemList.Length; ++i)
            {
                if (loop.subSystemList[i].type != parent)
                    continue;
                var list = new System.Collections.Generic.List<PlayerLoopSystem>(
                    loop.subSystemList[i].subSystemList ?? Array.Empty<PlayerLoopSystem>());
                list.Insert(Mathf.Min(index, list.Count), system);
                loop.subSystemList[i].subSystemList = list.ToArray();
                return true;
            }
            return false;
        }

        static void Remove(ref PlayerLoopSystem loop, Type type)
        {
            if (loop.subSystemList == null)
                return;
            for (int i = 0; i < loop.subSystemList.Length; ++i)
            {
                var subs = loop.subSystemList[i].subSystemList;
                if (subs == null)
                    continue;
                int idx = Array.FindIndex(subs, s => s.type == type);
                if (idx < 0)
                    continue;
                var list = new System.Collections.Generic.List<PlayerLoopSystem>(subs);
                list.RemoveAt(idx);
                loop.subSystemList[i].subSystemList = list.ToArray();
            }
        }
    }
}
