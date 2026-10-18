using System;
using UnityEngine;
using UnityEngine.UI;
#if FRAMEGEN_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace FrameGen
{
#if !(FRAMEGEN_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM)
    // Project without the Input System (or it is disabled in Player Settings): the same key names through the legacy Input Manager
    enum Key { F8, F10, UpArrow, DownArrow, LeftArrow, RightArrow }
#endif

    // Frame generation test menu (for QA; keyboard controlled so it does not fight the game's mouse/cursor):
    //   F10 open/close, ↑/↓ item, ←/→ value, F8 stats overlay.
    // Enabled with FrameGenDebugUI.MenuEnabled = true. In a real game the same FrameGeneration.SetPreset /
    // SetLowLatency calls are made by its graphics menu (example: Samples~/SettingsMenu).
    internal sealed class FrameGenMenu : MonoBehaviour
    {
        internal static FrameGenMenu Instance { get; private set; }

        static readonly FrameGenPreset[] s_presets =
            { FrameGenPreset.Off, FrameGenPreset.Quality, FrameGenPreset.Balanced, FrameGenPreset.Performance, FrameGenPreset.Custom };
        static readonly float[] s_minFps = { 0f, 30f, 40f, 45f, 50f, 60f, 70f };

        const int RowCount = 12;

        GameObject m_panel;
        Text       m_text;
        int        m_row;
        bool       m_open;
        float      m_nextRedraw;

        internal void SetEnabled(bool value)
        {
            enabled = value;
            if (!value && m_open)
            {
                m_open = false;
                m_panel.SetActive(false);
            }
        }

        void Awake()
        {
            Instance = this;
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode   = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = short.MaxValue;
            gameObject.AddComponent<CanvasScaler>().uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;

            m_panel = new GameObject("Panel", typeof(RectTransform));
            var rt  = (RectTransform)m_panel.transform;
            rt.SetParent(transform, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(-12f, -12f);
            rt.sizeDelta        = new Vector2(600f, 400f);
            m_panel.AddComponent<Image>().color = new Color(0.04f, 0.05f, 0.07f, 0.85f);

            var textGo = new GameObject("Text", typeof(RectTransform));
            var trt    = (RectTransform)textGo.transform;
            trt.SetParent(rt, false);
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(16f, 12f);
            trt.offsetMax = new Vector2(-16f, -12f);
            m_text = textGo.AddComponent<Text>();
            m_text.font               = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            m_text.fontSize           = 18;
            m_text.supportRichText    = true;
            m_text.color              = new Color(0.92f, 0.95f, 1f);
            m_text.horizontalOverflow = HorizontalWrapMode.Overflow;
            m_text.verticalOverflow   = VerticalWrapMode.Overflow;
            m_text.raycastTarget      = false;

            m_panel.SetActive(false);
            FrameGeneration.Changed += Redraw;
        }

        void OnDestroy()
        {
            FrameGeneration.Changed -= Redraw;
            if (Instance == this)
                Instance = null;
        }

        void Update()
        {
            if (Pressed(Key.F8))
                FrameGenDebugUI.OverlayVisible = !FrameGenDebugUI.OverlayVisible;
            if (Pressed(Key.F10))
            {
                m_open = !m_open;
                m_panel.SetActive(m_open);
                Redraw();
            }
            if (!m_open)
                return;
            if (Time.unscaledTime >= m_nextRedraw)
                Redraw();

            if (Pressed(Key.UpArrow))
                m_row = (m_row + RowCount - 1) % RowCount;
            if (Pressed(Key.DownArrow))
                m_row = (m_row + 1) % RowCount;
            int delta = Pressed(Key.RightArrow) ? 1 : Pressed(Key.LeftArrow) ? -1 : 0;
            if (delta != 0)
                Change(m_row, delta);
            if (delta != 0 || Pressed(Key.UpArrow) || Pressed(Key.DownArrow))
                Redraw();
        }

        void Change(int row, int delta)
        {
            FrameGenProfile p = FrameGeneration.Profile;
            switch (row)
            {
                case 0:
                {
                    int i = Array.IndexOf(s_presets, FrameGeneration.Preset);
                    FrameGeneration.SetPreset(s_presets[(i + delta + s_presets.Length) % s_presets.Length]);
                    return;
                }
                // Changing any individual parameter switches to Custom based on the current values
                case 1: p.enabled      = !p.enabled; break;
                case 2: p.asyncCompute = !p.asyncCompute; break;
                case 3: p.uiProtection = !p.uiProtection; break;
                case 4:
                {
                    int i = Mathf.Max(0, Array.IndexOf(s_minFps, p.minBaseFps));
                    p.minBaseFps = s_minFps[(i + delta + s_minFps.Length) % s_minFps.Length];
                    break;
                }
                case 5: p.baseRateCap = Cycle(p.baseRateCap, delta); break;
                case 6: p.motionBlur  = Cycle(p.motionBlur, delta); break;
                case 7: FrameGeneration.LowLatency = Cycle(FrameGeneration.LowLatency, delta); return;  // not part of the preset
                case 8: FrameGeneration.DebugFlags ^= FrameGenDebug.TearLines; return;
                case 9: FrameGeneration.DebugFlags ^= FrameGenDebug.DebugView; return;
                case 10: FrameGeneration.DebugFlags ^= FrameGenDebug.OnlyGenerated; return;
                case 11: FrameGenDebugUI.OverlayVisible = !FrameGenDebugUI.OverlayVisible; return;
            }
            FrameGeneration.SetCustomProfile(p);
        }

        static T Cycle<T>(T value, int delta) where T : Enum
        {
            var values = (T[])Enum.GetValues(typeof(T));
            int i      = Array.IndexOf(values, value);
            return values[(i + delta + values.Length) % values.Length];
        }

        void Redraw()
        {
            if (!m_open || m_text == null)
                return;
            m_nextRedraw = Time.unscaledTime + 0.5f;
            FrameGenProfile p = FrameGeneration.Profile;
            FrameGenDebug   d = FrameGeneration.DebugFlags;
            string[] rows =
            {
                "Preset            " + FrameGeneration.Preset,
                "Frame generation  " + OnOff(p.enabled),
                "Async compute     " + OnOff(p.asyncCompute),
                "UI protection     " + OnOff(p.uiProtection) + "  (HUD-less)",
                "Min base FPS      " + (p.minBaseFps > 0f ? p.minBaseFps.ToString("0") : "any"),
                "Pacing            " + (p.baseRateCap == FrameGenBaseRateCap.EvenPacing ? "even (auto level)"
                                        : p.baseRateCap == FrameGenBaseRateCap.HalfRefreshRate ? "half refresh" : "uncapped") +
                                        "  <size=14>" + FrameGeneration.PacingDescription + "</size>",
                "Motion blur w/ FG " + (p.motionBlur == FrameGenMotionBlur.Keep ? "keep" : p.motionBlur == FrameGenMotionBlur.Half ? "half" : "off"),
                "Low latency       " + FrameGeneration.LowLatency + "  <size=14>(" +
                                        FrameGenOptions.LowLatencyFeatureName(FrameGeneration.LatencyTech) + ")</size>",
                "Debug: tear lines " + OnOff((d & FrameGenDebug.TearLines) != 0),
                "Debug: FSR view   " + OnOff((d & FrameGenDebug.DebugView) != 0),
                "Debug: only gen.  " + OnOff((d & FrameGenDebug.OnlyGenerated) != 0),
                "Stats overlay     " + OnOff(FrameGenDebugUI.OverlayVisible),
            };
            var sb = new System.Text.StringBuilder(512);
            sb.Append("<b>FRAME GENERATION (AMD FSR 3.1)</b>   F10 close\n");
            sb.Append(FrameGeneration.IsAvailable ? "<color=#7CFF8A>available</color>" : "<color=#FF7A6E>not available (player/D3D12 only)</color>")
              .Append(FrameGeneration.IsGenerating ? "   <color=#7CFF8A>GENERATING</color>" : "   not generating").Append("\n\n");
            for (int i = 0; i < rows.Length; ++i)
                sb.Append(i == m_row ? "<color=#FFC940>> " : "   ").Append(rows[i]).Append(i == m_row ? "</color>" : "").Append('\n');
            sb.Append("\n<size=14>↑↓ select   ←→ change   (changing a value switches to Custom)</size>");
            m_text.text = sb.ToString();
        }

        static string OnOff(bool v) => v ? "ON" : "off";

        static bool Pressed(Key key)
        {
#if FRAMEGEN_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            return kb != null && kb[key].wasPressedThisFrame;
#else
            return Input.GetKeyDown((KeyCode)Enum.Parse(typeof(KeyCode), key.ToString()));
#endif
        }
    }
}
