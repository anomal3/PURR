using System;
using UnityEngine;

namespace FrameGen
{
    // A/B measurement in a single run: one setting is toggled every N seconds and the per-period averages are
    // written to Player.log (the first seconds after a toggle are discarded: FSR history, pacing, level selection).
    //   -fg-abtest N                    Off <-> preset (-fg-preset)
    //   -fg-abtest N -fg-abmode latency preset with latency reduction Off <-> On (Reflex / Anti-Lag 2; = reflex)
    //   -fg-abtest N -fg-abmode pacing  preset with uncapped base rate <-> even pacing
    //   FrameGen2.exe -screen-fullscreen 1 -fg-preset Balanced -fg-abtest 8 -fg-abmode latency
    internal sealed class FrameGenABTest : MonoBehaviour
    {
        enum Mode { FrameGen, Reflex, Pacing }

        float           m_period;
        float           m_warmUp;
        Mode            m_mode;
        FrameGenPreset  m_testPreset;
        FrameGenProfile m_baseProfile;
        FrameGenLowLatency m_latencyOn;
        bool            m_on;
        float           m_phaseStart;
        int             m_frames;
        float           m_time;
        double          m_presentedSum;
        int             m_presentedSamples;
        double          m_latencySum;
        int             m_latencySamples;
        float           m_worstFrame;
        int             m_cycle;

        internal static float ParsePeriod()
        {
            string[] args = FrameGenSettings.CommandLineArgs();
            for (int i = 0; i + 1 < args.Length; ++i)
                if (args[i].Equals("-fg-abtest", StringComparison.OrdinalIgnoreCase) &&
                    float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float,
                                   System.Globalization.CultureInfo.InvariantCulture, out float p) && p >= 3f)
                    return p;
            return 0f;
        }

        static Mode ParseMode()
        {
            string[] args = FrameGenSettings.CommandLineArgs();
            for (int i = 0; i + 1 < args.Length; ++i)
                if (args[i].Equals("-fg-abmode", StringComparison.OrdinalIgnoreCase))
                    return args[i + 1].ToLowerInvariant() switch { "reflex" => Mode.Reflex, "latency" => Mode.Reflex, "pacing" => Mode.Pacing, _ => Mode.FrameGen };
            return Mode.FrameGen;
        }

        void Start()
        {
            m_period      = ParsePeriod();
            m_mode        = ParseMode();
            m_testPreset  = FrameGeneration.Preset == FrameGenPreset.Off ? FrameGenPreset.Balanced : FrameGeneration.Preset;
            m_baseProfile = FrameGeneration.Profile;
            if (!m_baseProfile.enabled)
                m_baseProfile = FrameGenProfile.ForPreset(m_testPreset);
            m_latencyOn = FrameGeneration.LowLatency == FrameGenLowLatency.Off ? FrameGenLowLatency.On : FrameGeneration.LowLatency;
            // Even pacing first measures the uncapped base rate for 2.5 s, so the measurement period starts later
            m_warmUp = m_mode == Mode.Pacing || m_baseProfile.baseRateCap == FrameGenBaseRateCap.EvenPacing ? 4.5f : 1.5f;
            if (m_period < m_warmUp + 2f)
                m_period = m_warmUp + 2f;
            Switch(false);
        }

        string PhaseName() => m_mode switch
        {
            Mode.Reflex => "Latency " + (m_on ? m_latencyOn.ToString() : "Off"),
            Mode.Pacing => m_on ? "even pacing" : "uncapped",
            _           => m_on ? m_testPreset.ToString() : "Off",
        };

        void Switch(bool on)
        {
            m_on = on;
            switch (m_mode)
            {
                case Mode.Reflex:
                    FrameGeneration.SetLowLatencyForTest(on ? m_latencyOn : FrameGenLowLatency.Off);
                    break;
                case Mode.Pacing:
                {
                    FrameGenProfile p = m_baseProfile;
                    p.baseRateCap     = on ? FrameGenBaseRateCap.EvenPacing : FrameGenBaseRateCap.None;
                    FrameGeneration.SetCustomProfile(p, save: false);
                    break;
                }
                default:
                    FrameGeneration.SetPreset(on ? m_testPreset : FrameGenPreset.Off, save: false);
                    break;
            }
            m_phaseStart       = Time.unscaledTime;
            m_frames           = 0;
            m_time             = 0f;
            m_presentedSum     = 0.0;
            m_presentedSamples = 0;
            m_latencySum       = 0.0;
            m_latencySamples   = 0;
            m_worstFrame       = 0f;
        }

        void Update()
        {
            if (m_period <= 0f)
                return;
            float since = Time.unscaledTime - m_phaseStart;
            if (since >= m_warmUp)
            {
                m_frames++;
                m_time += Time.unscaledDeltaTime;
                m_worstFrame = Mathf.Max(m_worstFrame, Time.unscaledDeltaTime);
                if (FrameGenNative.TryGetStats(out var s))
                {
                    if (s.presentedFps > 0f)
                    {
                        m_presentedSum += s.presentedFps;
                        m_presentedSamples++;
                    }
                    if (s.latencyFrames > 0)
                    {
                        m_latencySum += s.latencyMs;
                        m_latencySamples++;
                    }
                }
            }
            if (since < m_period)
                return;

            float game    = m_time > 0f ? m_frames / m_time : 0f;
            float display = m_presentedSamples > 0 ? (float)(m_presentedSum / m_presentedSamples) : 0f;
            float latency = m_latencySamples > 0 ? (float)(m_latencySum / m_latencySamples) : 0f;
            FrameGenNative.TryGetStats(out var st);
            Debug.Log($"[FrameGen A/B] cycle {m_cycle} {PhaseName(),-14} " +
                      $"game {game:F1} fps ({(game > 0f ? 1000f / game : 0f):F2} ms, worst {m_worstFrame * 1000f:F1})  " +
                      $"display {display:F1}/s  x{(game > 0f ? display / game : 0f):F2}  " +
                      $"latency {(latency > 0f ? latency.ToString("F1") + " ms" : "n/a")}  " +
                      $"generating {st.generating}  hudless {st.hudLessActive}  latency {(FrameGenLatencyTech)st.lowLatencyTech} {st.reflexActive}/{st.antiLagActive}  " +
                      $"sync {st.lastSyncInterval}  vSyncCount {QualitySettings.vSyncCount}  target {Application.targetFrameRate}  " +
                      $"pacing [{FrameGeneration.PacingDescription}]  render {st.renderWidth}x{st.renderHeight}");
            if (m_on)
                m_cycle++;
            Switch(!m_on);
        }
    }
}
