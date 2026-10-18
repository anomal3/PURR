using UnityEngine;

namespace FrameGen
{
    // Ровный вывод кадров при генерации на мониторе без VRR (FrameGenBaseRateCap.EvenPacing / HalfRefreshRate).
    //
    // С v-sync каждый кадр на экране держится целое число обновлений монитора. Если база 55 fps, FSR выводит
    // 110 кадров/с, а монитор 180 Гц: 110 не делит 180, кадры висят то 1, то 2 vblank — движение «дёргается»,
    // хотя кадров много. Ровно будет, если вывод = частота / k, т. е. база = частота / (2k):
    //   180 Гц: база 90 -> 180, 45 -> 90, 30 -> 60;  144 Гц: 72 -> 144, 36 -> 72;  120 Гц: 60 -> 120, 30 -> 60.
    // Контроллер измеряет, какую базу игра держит С генерацией (2.5 с без ограничения), берёт наибольший уровень
    // с запасом 3%, опускается на уровень ниже, если игра перестала его держать, и раз в 30 с (или после смены
    // сцены/настроек) пробует уровень выше.
    //
    // Чем ограничивается база:
    //   - есть Reflex или Anti-Lag 2: ограничитель драйвера (NvAPI_D3D_SetSleepMode.minimumIntervalUs /
    //     AntiLag2DX12::Update maxFPS) — сон в начале кадра, наименьшая задержка; v-sync Unity не трогаем
    //     (прокси и так выводит по vblank);
    //   - иначе: QualitySettings.vSyncCount = 0 + Application.targetFrameRate, а DLL принудительно выводит
    //     через прокси с syncInterval 1 (без этого — разрывы изображения). Значения игры восстанавливаются.
    internal static class FrameGenPacing
    {
        enum Phase { Idle, Measuring, Locked }

        const float MeasureWarmUp   = 1.0f;   // FSR должен генерировать столько подряд до начала замера: создание
                                              // FG-контекста и компиляция его шейдеров дают провал базы на ~0.5 с
        const float MaxFrameTime    = 0.1f;   // кадры длиннее (загрузка, alt-tab) в замер не идут
        const float MeasureDuration = 2.5f;
        const float Headroom        = 0.97f;  // уровень <= измеренной базы * 0.97
        const float DropRatio       = 0.93f;  // база ниже уровня * 0.93 ...
        const int   DropWindows     = 3;      // ... три окна по 0.5 с подряд — уровень ниже
        const float ProbeInterval   = 30f;
        const float MinLevel        = 20f;

        static Phase s_phase;
        static float s_phaseStart;
        static int   s_measureFrames;
        static float s_measureTime;
        static float s_measuredBase;
        static float s_level;        // текущее ограничение базы, 0 — нет
        static int   s_divider;      // k: вывод = частота / k
        static float s_windowStart;
        static int   s_windowFrames;
        static int   s_lowWindows;
        static float s_nextProbe;
        static bool  s_fixed;        // HalfRefreshRate — уровень не подбирается

        // Что сейчас применено
        static bool  s_unityCap;     // vSyncCount/targetFrameRate изменены нами
        static int   s_savedVSync;
        static int   s_savedTargetFrameRate;
        static bool  s_useDriver;    // ограничитель Reflex / Anti-Lag 2
        static FrameGenLatencyTech s_tech;

        internal static float  LevelFps       => s_level;
        internal static float  MeasuredBase   => s_measuredBase;
        internal static bool   Measuring      => s_phase == Phase.Measuring;
        internal static bool   LimiterIsDriver => s_level > 0f && s_useDriver;
        internal static int    PresentSyncInterval => s_level > 0f && !s_useDriver ? 1 : 0;
        internal static float  DriverLimitFps => s_level > 0f && s_useDriver ? s_level : 0f;

        // Нижний порог авто-выключения FG: если мы сами держим базу на уровне L, база ≈ L — это не «игра
        // не тянет». Иначе база 44.9 при уровне 45 и пороге 45 выключала бы генерацию.
        internal static float EffectiveMinBaseFps(float minBaseFps) =>
            s_level > 0f && minBaseFps > 0f ? Mathf.Min(minBaseFps, s_level * 0.9f) : minBaseFps;

        internal static double RefreshRate()
        {
            double hz = Screen.currentResolution.refreshRateRatio.value;
            return hz >= 23.0 ? hz : 60.0;
        }

        internal static string Describe()
        {
            FrameGenProfile p = FrameGeneration.Profile;
            if (!p.enabled || p.baseRateCap == FrameGenBaseRateCap.None)
                return "off";
            if (s_phase == Phase.Measuring)
                return "measuring (uncapped)";
            if (s_level <= 0f)
                return "no even level reachable (base " + s_measuredBase.ToString("0") + ")";
            return (s_fixed ? "half refresh " : "even ") + s_level.ToString("0.#") + " -> " + (s_level * 2f).ToString("0.#") +
                   " @" + RefreshRate().ToString("0") + " Hz, limiter " + (s_useDriver ? (s_tech == FrameGenLatencyTech.AntiLag2 ? "Anti-Lag 2" : "Reflex") : "Unity + vsync");
        }

        // Смена настроек / сцены / разрешения — подобрать уровень заново
        internal static void Restart()
        {
            if (s_phase != Phase.Idle)
                s_phase = Phase.Idle;
        }

        // Каждый кадр (FrameGenCapture.Update)
        internal static void Tick()
        {
            FrameGenProfile p = FrameGeneration.Profile;
            bool haveStats    = FrameGenNative.TryGetStats(out var st);
            bool want         = p.enabled && p.baseRateCap != FrameGenBaseRateCap.None && haveStats &&
                                st.swapChainWrapped != 0 && st.autoDisabled == 0;
            if (!want)
            {
                if (s_phase != Phase.Idle || s_level > 0f)
                {
                    s_phase = Phase.Idle;
                    SetLevel(0f, 0);
                }
                return;
            }

            float  now     = Time.unscaledTime;
            double refresh = RefreshRate();
            if (p.baseRateCap == FrameGenBaseRateCap.HalfRefreshRate)
            {
                s_fixed = true;
                s_phase = Phase.Locked;
                if (Mathf.Abs(s_level - (float)(refresh * 0.5)) > 0.01f || s_useDriver != (st.lowLatencyTech != 0))
                    SetLevel((float)(refresh * 0.5), 1);
                return;
            }
            s_fixed = false;

            switch (s_phase)
            {
                case Phase.Idle:
                    SetLevel(0f, 0);
                    s_phase         = Phase.Measuring;
                    s_phaseStart    = now;
                    s_measureFrames = 0;
                    s_measureTime   = 0f;
                    break;

                case Phase.Measuring:
                    // Меряем только базу С генерацией: пока FSR не генерирует (контекст создаётся, первые кадры
                    // после загрузки сцены) — отсчёт прогрева начинается заново
                    if (st.generating == 0)
                        s_phaseStart = now;
                    if (now - s_phaseStart < MeasureWarmUp)
                        break;
                    if (Time.unscaledDeltaTime > MaxFrameTime)
                        break;
                    s_measureFrames++;
                    s_measureTime += Time.unscaledDeltaTime;
                    if (now - s_phaseStart < MeasureWarmUp + MeasureDuration)
                        break;
                    s_measuredBase = s_measureTime > 0f ? s_measureFrames / s_measureTime : 0f;
                    ChooseLevel(refresh, s_measuredBase * Headroom, p.minBaseFps);
                    s_phase        = Phase.Locked;
                    s_nextProbe    = now + ProbeInterval;
                    s_windowStart  = now;
                    s_windowFrames = 0;
                    s_lowWindows   = 0;
                    Debug.Log($"[FrameGen] pacing: base with FG {s_measuredBase:F1} fps @ {refresh:F1} Hz -> " + Describe());
                    break;

                case Phase.Locked:
                    s_windowFrames++;
                    if (now - s_windowStart >= 0.5f)
                    {
                        float fps      = s_windowFrames / (now - s_windowStart);
                        s_windowStart  = now;
                        s_windowFrames = 0;
                        s_lowWindows   = s_level > 0f && fps < s_level * DropRatio ? s_lowWindows + 1 : 0;
                        if (s_lowWindows >= DropWindows)
                        {
                            // Игра перестала держать уровень (тяжёлая сцена) — на ступень ниже, без повторного замера
                            s_lowWindows = 0;
                            float before = s_level;
                            ChooseLevel(refresh, fps * Headroom, p.minBaseFps);
                            s_nextProbe = now + ProbeInterval;
                            Debug.Log($"[FrameGen] pacing: base {fps:F1} < {before:F1} — " + Describe());
                        }
                    }
                    // Проба уровня выше: снимаем ограничение и меряем заново (если выше вообще есть куда)
                    if (now >= s_nextProbe && (s_level <= 0f || s_divider > 1))
                        s_phase = Phase.Idle;
                    break;
            }

            // Ограничитель драйвера мог стать доступен позже (или пропасть) — переключаем способ ограничения
            if (s_level > 0f && s_useDriver != (st.lowLatencyTech != 0))
                SetLevel(s_level, s_divider);
        }

        // Наибольший уровень частота / (2k) <= baseLimit; ниже порога FG (или 20 fps) — без ограничения
        static void ChooseLevel(double refresh, float baseLimit, float minBaseFps)
        {
            float floor = Mathf.Max(MinLevel, minBaseFps > 0f ? minBaseFps * 0.9f : 0f);
            for (int k = 1; k <= 8; ++k)
            {
                float level = (float)(refresh / (2 * k));
                if (level < floor)
                    break;
                if (level <= baseLimit)
                {
                    SetLevel(level, k);
                    return;
                }
            }
            SetLevel(0f, 0);
        }

        static void SetLevel(float level, int divider)
        {
            bool haveStats = FrameGenNative.TryGetStats(out var st);
            bool driver    = haveStats && st.lowLatencyTech != 0;
            s_tech         = haveStats ? (FrameGenLatencyTech)st.lowLatencyTech : FrameGenLatencyTech.None;
            s_level     = level;
            s_divider   = divider;
            s_useDriver = driver;

            bool unityCap = level > 0f && !driver;
            if (unityCap)
            {
                if (!s_unityCap)
                {
                    s_savedVSync           = QualitySettings.vSyncCount;
                    s_savedTargetFrameRate = Application.targetFrameRate;
                    s_unityCap             = true;
                }
                // С vSyncCount > 0 Unity игнорирует targetFrameRate; v-sync остаётся за прокси (syncInterval 1 в DLL)
                QualitySettings.vSyncCount  = 0;
                Application.targetFrameRate = Mathf.RoundToInt(level);
            }
            else if (s_unityCap)
            {
                QualitySettings.vSyncCount  = s_savedVSync;
                Application.targetFrameRate = s_savedTargetFrameRate;
                s_unityCap                  = false;
            }
            FrameGeneration.PushNative();
        }
    }
}
