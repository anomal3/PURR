using System;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.Rendering;

namespace FrameGen
{
    // Снижение задержки в Unity (этап 6): точки кадра для драйвера — NVIDIA Reflex или AMD Anti-Lag 2
    // (что есть на этой видеокарте, решает DLL; C# одинаковый).
    //
    //   Initialization (самое начало, до опроса ввода в EarlyUpdate) -> FgpLowLatencyFrameStart:
    //       Reflex: NvAPI_D3D_Sleep + SIMULATION_START;  Anti-Lag 2: AntiLag2DX12::Update.
    //       Здесь драйвер «придерживает» главный поток, если GPU не успевает: ввод читается позже, кадр не ждёт
    //       в очереди. TimeUpdate (ожидание v-sync / targetFrameRate Unity) идёт раньше.
    //   PostLateUpdate (начало, перед рендером) -> SIMULATION_END и событие рендер-потоку с frameID:
    //       рендер-поток, дойдя до него, ставит RENDERSUBMIT_START (только Reflex).
    //   Вокруг Present DLL ставит маркеры Reflex или MarkEndOfFrameRendering Anti-Lag 2.
    //
    // frameID — свой счётчик: он идёт через command buffer на рендер-поток, поэтому маркеры одного кадра
    // с разных потоков совпадают, даже когда рендер-поток отстаёт на кадр.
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
                Debug.LogWarning("[FrameGen] low latency: не найдены Initialization/PostLateUpdate в PlayerLoop — маркеры не ставятся");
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
            // Sleep зовётся всегда (и при Reflex Off): так советует NVIDIA — работает лимит FPS из панели драйвера
            // и отчёт задержки для оверлея; режим low latency включается настройкой (FgpSettings.lowLatencyMode); у Anti-Lag 2 здесь вставляется задержка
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
