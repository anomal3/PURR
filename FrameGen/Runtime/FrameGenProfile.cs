using System;

namespace FrameGen
{
    // Пресеты генерации кадров для меню настроек игры. У FSR 3.1 FG нет «уровней качества», как у апскейлера:
    // пресет — это набор компромиссов между задержкой, чистотой UI, нагрузкой на GPU и допустимой базовой частотой.
    public enum FrameGenPreset
    {
        Off,          // генерация выключена (прокси-swapchain остаётся, накладные расходы ~0)
        Quality,      // FG только при базе ≥ 60, UI защищён, без async compute, ровный вывод
        Balanced,     // FG при базе ≥ 45, UI защищён, генерация на async compute, ровный вывод
        Performance,  // FG при базе ≥ 30, максимум кадров без ограничения базы (ровно — только с VRR), async compute
        Custom,       // значения задаёт игрок/игра (FrameGeneration.SetCustomProfile)
    }

    // Ограничение базовой частоты игры при включённой FG
    public enum FrameGenBaseRateCap
    {
        None,             // игра сама решает (targetFrameRate / vSync); с v-sync вывод может быть неровным
        HalfRefreshRate,  // база = половина частоты монитора => вывод = частота монитора (нужен запас мощности)
        EvenPacing,       // ровный вывод: база = частота / (2k), наибольшая, которую игра держит (180 Гц: 90/45/30),
                          // каждый кадр на экране одинаковое число vblank. Уровень подбирается сам (FrameGenPacing)
    }

    // Motion blur URP при генерации: размытие рассчитано на время реального кадра, а на экране кадр живёт
    // вдвое меньше — «правильная» длина размытия для x2 вдвое короче; кроме того, размытие мешает FSR
    // находить движение и даёт «кашу» при повороте камеры
    public enum FrameGenMotionBlur
    {
        Keep,  // как в Volume сцены
        Half,  // интенсивность x0.5 (глобальный Volume с весом 0.5 и intensity = 0 поверх сцены)
        Off,   // выключить на время генерации
    }

    // Снижение задержки (не часть пресета FG: задержку полезно снижать и без генерации).
    // Технологию выбирает DLL по видеокарте: NVIDIA — Reflex, AMD Radeon RX 5000+ — Anti-Lag 2.
    public enum FrameGenLowLatency
    {
        Off,
        On,     // Reflex low latency mode / Anti-Lag 2
        Boost,  // Reflex: + максимальные частоты GPU; Anti-Lag 2: то же, что On
    }

    public enum FrameGenLatencyTech
    {
        None,      // GPU без поддержки (Intel, старый драйвер, редактор)
        Reflex,    // NVIDIA Reflex (NVAPI)
        AntiLag2,  // AMD Anti-Lag 2 (драйвер Adrenalin 24.7.1+)
    }

    [Serializable]
    public struct FrameGenProfile
    {
        public bool  enabled;       // генерация кадров
        public bool  asyncCompute;  // генерация на async compute (разгружает графическую очередь; на слабых GPU может быть хуже)
        public bool  uiProtection;  // HUD-less: UI не интерполируется (копия кадра до uGUI), иначе UI «плывёт»
        public float minBaseFps;    // ниже — FG автоматически выключается (гистерезис 10%); 0 — всегда включена
        public FrameGenBaseRateCap baseRateCap;
        public FrameGenMotionBlur  motionBlur;

        public static FrameGenProfile ForPreset(FrameGenPreset preset)
        {
            switch (preset)
            {
                case FrameGenPreset.Quality:
                    return new FrameGenProfile { enabled = true, asyncCompute = false, uiProtection = true, minBaseFps = 60f,
                                                 baseRateCap = FrameGenBaseRateCap.EvenPacing, motionBlur = FrameGenMotionBlur.Half };
                case FrameGenPreset.Balanced:
                    return new FrameGenProfile { enabled = true, asyncCompute = true, uiProtection = true, minBaseFps = 45f,
                                                 baseRateCap = FrameGenBaseRateCap.EvenPacing, motionBlur = FrameGenMotionBlur.Half };
                case FrameGenPreset.Performance:
                    return new FrameGenProfile { enabled = true, asyncCompute = true, uiProtection = true, minBaseFps = 30f,
                                                 baseRateCap = FrameGenBaseRateCap.None, motionBlur = FrameGenMotionBlur.Half };
                default:
                    return new FrameGenProfile { enabled = false, asyncCompute = false, uiProtection = true, minBaseFps = 60f,
                                                 baseRateCap = FrameGenBaseRateCap.None };
            }
        }
    }

    // Отладка (не входит в пресеты): рисуют сами FSR
    [Flags]
    public enum FrameGenDebug
    {
        None          = 0,
        TearLines     = 1 << 0,  // полосы у края: видно, какие кадры сгенерированы
        ResetIndicators = 1 << 1,
        DebugView     = 1 << 2,  // окно отладки FSR: векторы, глубина, маска UI из HUD-less
        PacingLines   = 1 << 4,
        OnlyGenerated = 1 << 16, // выводить только сгенерированные кадры (onlyPresentGenerated) — анализ артефактов
    }
}
