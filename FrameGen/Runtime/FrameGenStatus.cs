using UnityEngine;

namespace FrameGen
{
    // Почему генерация кадров недоступна (для серого пункта меню и подсказки игроку)
    public enum FrameGenUnavailableReason
    {
        None,                    // доступна
        Editor,                  // в редакторе не работает — только в собранной игре
        UnsupportedPlatform,     // не Windows x64
        NotDirect3D12,           // графический API не D3D12 (Player Settings → Graphics APIs: D3D12 первым)
        PluginNotLoaded,         // FrameGenPlugin.dll не найдена или другой версии
        SwapChainNotIntercepted, // DLL есть, но swapchain Unity не перехвачен (см. FrameGenPlugin.log)
    }

    // Снимок состояния для UI игры: FrameGeneration.GetStatus(). Дешёвый, можно звать каждый кадр.
    public struct FrameGenStatus
    {
        public bool Available;
        public FrameGenUnavailableReason UnavailableReason;
        public bool Generating;          // FSR генерирует кадры прямо сейчас
        public bool AutoDisabled;        // выбран пресет с FG, но база ниже минимума пресета — генерация приостановлена
        public bool UiProtected;         // UI не интерполируется (HUD-less)
        public float GameFps;            // реальные кадры игры
        public float DisplayFps;         // кадры на экране (реальные + сгенерированные); 0 — нет данных
        public Vector2Int RenderSize;    // разрешение рендера (до апскейла)
        public Vector2Int DisplaySize;
        public string FsrVersion;        // провайдер FSR FG, например "3.1.6"

        public FrameGenLatencyTech LatencyTech;  // чем снижается задержка на этой видеокарте
        public bool  LatencyActive;              // драйвер подтвердил включение
        public float LatencyMs;                  // только Reflex: начало кадра -> конец рендера на GPU; 0 — нет данных

        public float  PacingLevelFps;            // ровный вывод: ограничение базы (0 — нет)
        public string PacingDescription;
    }

    // Подписи для меню настроек игры (английские — как в рекомендациях AMD/NVIDIA по названиям; переведите в своей
    // системе локализации). Ключи для локализации — имена значений enum.
    public static class FrameGenOptions
    {
        // Пресеты для выпадающего списка (Custom — «своё» из отдельных галочек — не показываем)
        public static readonly FrameGenPreset[] Presets =
            { FrameGenPreset.Off, FrameGenPreset.Quality, FrameGenPreset.Balanced, FrameGenPreset.Performance };

        public const string FeatureName = "AMD FSR 3 Frame Generation";

        public static string PresetName(FrameGenPreset preset)
        {
            switch (preset)
            {
                case FrameGenPreset.Off:         return "Off";
                case FrameGenPreset.Quality:     return "Quality";
                case FrameGenPreset.Balanced:    return "Balanced";
                case FrameGenPreset.Performance: return "Performance";
                default:                         return "Custom";
            }
        }

        public static string PresetDescription(FrameGenPreset preset)
        {
            switch (preset)
            {
                case FrameGenPreset.Off:
                    return "Frame generation disabled.";
                case FrameGenPreset.Quality:
                    return "Generates frames only at a high base frame rate (60+). Even frame pacing. Lowest artifacts.";
                case FrameGenPreset.Balanced:
                    return "Generates frames from 45 fps. Even frame pacing on displays without VRR.";
                case FrameGenPreset.Performance:
                    return "Generates frames from 30 fps, maximum frame rate. More artifacts and latency; best with G-SYNC/FreeSync.";
                default:
                    return "Custom settings.";
            }
        }

        // Режимы снижения задержки для текущей видеокарты (Boost есть только у Reflex)
        public static FrameGenLowLatency[] LowLatencyModes(FrameGenLatencyTech tech) =>
            tech == FrameGenLatencyTech.Reflex
                ? new[] { FrameGenLowLatency.Off, FrameGenLowLatency.On, FrameGenLowLatency.Boost }
                : new[] { FrameGenLowLatency.Off, FrameGenLowLatency.On };

        // Название пункта меню по видеокарте: «NVIDIA Reflex Low Latency» / «AMD Radeon Anti-Lag 2»
        public static string LowLatencyFeatureName(FrameGenLatencyTech tech)
        {
            switch (tech)
            {
                case FrameGenLatencyTech.Reflex:   return "NVIDIA Reflex Low Latency";
                case FrameGenLatencyTech.AntiLag2: return "AMD Radeon Anti-Lag 2";
                default:                           return "Low Latency";
            }
        }

        public static string LowLatencyName(FrameGenLowLatency mode, FrameGenLatencyTech tech)
        {
            switch (mode)
            {
                case FrameGenLowLatency.Off: return "Off";
                case FrameGenLowLatency.On:  return "On";
                default:                     return tech == FrameGenLatencyTech.Reflex ? "On + Boost" : "On";
            }
        }

        public static string UnavailableText(FrameGenUnavailableReason reason)
        {
            switch (reason)
            {
                case FrameGenUnavailableReason.None:                    return string.Empty;
                case FrameGenUnavailableReason.Editor:                  return "Available in the built game only.";
                case FrameGenUnavailableReason.UnsupportedPlatform:     return "Requires Windows 10/11 x64.";
                case FrameGenUnavailableReason.NotDirect3D12:           return "Requires DirectX 12.";
                case FrameGenUnavailableReason.PluginNotLoaded:         return "Frame generation plugin is missing.";
                default:                                                return "Frame generation could not start.";
            }
        }
    }
}
