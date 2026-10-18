using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace FrameGen
{
    // Test overlay on top of all UI (uGUI Screen Space - Overlay, highest sortingOrder).
    // It doubles as a "typical HUD" for testing FG: static text, a frame counter that changes
    // every real frame, a slider moving at constant speed (it should move smoothly on generated
    // frames) and a square that changes colour every real frame (if the UI is interpolated, the colours blend).
    // Enabled with FrameGenDebugUI.OverlayVisible = true (or F8 when the test menu is enabled).
    internal sealed class FrameGenOverlay : MonoBehaviour
    {
        public static FrameGenOverlay Instance { get; private set; }

        Canvas m_canvas;

        public bool Visible
        {
            get => m_canvas != null && m_canvas.enabled;
            set { if (m_canvas != null) m_canvas.enabled = value; }
        }

        const float StatsInterval = 0.25f;

        Text      m_frameText;
        Text      m_statsText;
        RectTransform m_marker;
        Image     m_parity;
        float     m_trackWidth = 480f;

        float m_windowTime;
        int   m_windowFrames;
        float m_baseFps;
        float m_baseMs;
        float m_nextStatsTime;

        void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
        }

        void Awake()
        {
            Instance = this;
            var canvas = m_canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode   = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = short.MaxValue;  // above any game UI
            gameObject.AddComponent<CanvasScaler>().uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;

            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            var panel = CreateRect("Panel", transform, new Vector2(0, 0), new Vector2(12, 12), new Vector2(760, 320));
            panel.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.6f);

            m_frameText = CreateText("Frame", panel, font, 44, new Vector2(14, 258), new Vector2(740, 56));
            m_frameText.color = new Color(1f, 0.8f, 0.25f);
            m_statsText = CreateText("Stats", panel, font, 17, new Vector2(14, 40), new Vector2(740, 215));

            var track = CreateRect("Track", panel, new Vector2(0, 0), new Vector2(14, 20), new Vector2(m_trackWidth, 6));
            track.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.35f);
            m_marker = CreateRect("Marker", track, new Vector2(0, 0.5f), Vector2.zero, new Vector2(16, 16));
            m_marker.gameObject.AddComponent<Image>().color = new Color(1f, 0.8f, 0.25f);

            var parity = CreateRect("Parity", panel, new Vector2(0, 0), new Vector2(m_trackWidth + 40, 8), new Vector2(28, 28));
            m_parity = parity.gameObject.AddComponent<Image>();
        }

        float m_diagnosticsAt = 3f;

        // One-off diagnostics in Player.log: which cameras render the frame and who draws Screen Space Overlay.
        // URP draws the overlay UI itself, in the render graph of the last camera that outputs to the screen, unless UI protection
        // has handed it to the engine (rendersUIOverlay = false: then the UI is drawn after the HUD-less copy).
        void LogDiagnostics()
        {
            var sb = new System.Text.StringBuilder("[FrameGen] overlay diagnostics: ");
            sb.Append("screen ").Append(Screen.width).Append('x').Append(Screen.height)
              .Append(", rendersUIOverlay=").Append(UnityEngine.Rendering.SupportedRenderingFeatures.active.rendersUIOverlay)
              .Append(", canvas enabled=").Append(GetComponent<Canvas>().enabled)
              .Append(", font=").Append(m_frameText.font != null ? m_frameText.font.name : "null")
              .Append(", material=").Append(m_frameText.materialForRendering != null ? m_frameText.materialForRendering.shader.name : "null");
            foreach (var cam in Camera.allCameras)
                sb.Append("\n  camera ").Append(cam.name).Append(" depth=").Append(cam.depth)
                  .Append(" target=").Append(cam.targetTexture != null ? cam.targetTexture.name : "backbuffer")
                  .Append(" display=").Append(cam.targetDisplay).Append(" type=").Append(cam.cameraType);
            Debug.Log(sb.ToString());
        }

        void Update()
        {
            if (m_diagnosticsAt > 0f && Time.unscaledTime >= m_diagnosticsAt)
            {
                m_diagnosticsAt = 0f;
                LogDiagnostics();
            }

            // Base rate = Unity's real frames (Unity does not see generated frames)
            m_windowTime += Time.unscaledDeltaTime;
            m_windowFrames++;
            if (m_windowTime >= 0.5f)
            {
                m_baseFps      = m_windowFrames / m_windowTime;
                m_baseMs       = m_windowTime * 1000f / m_windowFrames;
                m_windowTime   = 0f;
                m_windowFrames = 0;
            }

            // In large type: frames ON SCREEN (real + generated, from the swapchain stats):
            // Unity itself only sees the game's real frames; their rate is the second number
            float display = FrameGenNative.TryGetStats(out var fs) && fs.presentedFps > 0f ? fs.presentedFps : m_baseFps;
            m_frameText.text = display.ToString("0") + " fps on screen   (game " + m_baseFps.ToString("0") +
                               ")   #" + Time.frameCount;

            float phase = Mathf.Repeat(Time.unscaledTime * 0.5f, 1f);
            m_marker.anchoredPosition = new Vector2(phase * (m_trackWidth - 16f), 0f);
            m_parity.color = (Time.frameCount & 1) == 0 ? new Color(1f, 0.2f, 0.2f) : new Color(0.2f, 0.9f, 1f);

            if (Time.unscaledTime >= m_nextStatsTime)
            {
                m_nextStatsTime   = Time.unscaledTime + StatsInterval;
                m_statsText.text  = BuildStats();
            }
        }

        string BuildStats()
        {
            var sb = new System.Text.StringBuilder(512);
            sb.Append("Unity: ").Append(m_baseFps.ToString("0.0")).Append(" fps (").Append(m_baseMs.ToString("0.00"))
              .Append(" ms)   ").Append(SystemInfo.graphicsDeviceType).Append("   ")
              .Append(Screen.width).Append('x').Append(Screen.height).Append(' ').Append(Screen.fullScreenMode)
              .Append("   vSync ").Append(QualitySettings.vSyncCount).Append('\n');

            // Render resolution: URP Render Scale (the FSR inputs are at this resolution)
            var cam = Camera.main;
            if (cam != null)
            {
                var asset = UniversalRenderPipeline.asset;
                float scale = asset != null ? asset.renderScale : 1f;
                var data = cam.GetUniversalAdditionalCameraData();
                sb.Append("Render ").Append(Mathf.RoundToInt(cam.pixelWidth * scale)).Append('x').Append(Mathf.RoundToInt(cam.pixelHeight * scale))
                  .Append(" -> ").Append(cam.pixelWidth).Append('x').Append(cam.pixelHeight)
                  .Append(" (").Append((scale * 100f).ToString("0")).Append("%)   AA: ")
                  .Append(data != null ? data.antialiasing.ToString() : "-")
                  .Append('\n');
            }

            if (!FrameGenNative.TryGetStats(out var s))
            {
                sb.Append("FrameGen: FrameGenPlugin.dll not loaded").Append(Application.isEditor ? " (editor: player only)" : "");
                return sb.ToString();
            }

            sb.Append("FrameGen: preset ").Append(FrameGeneration.Preset)
              .Append("  swapchain ").Append(s.swapChainWrapped != 0 ? "INTERCEPTED" : "not intercepted")
              .Append("  Unity==wrapper ").Append(s.hostSwapChainIsWrapper < 0 ? "?" : s.hostSwapChainIsWrapper != 0 ? "YES" : "NO")
              .Append("   F10 menu  F8 overlay").Append('\n');
            sb.Append("FSR FG ").Append(s.generating != 0 ? "GENERATING" : s.contextCreated != 0 ? "off" : "no context")
              .Append(s.autoDisabled != 0 ? " (auto-off: base < min)" : "")
              .Append("  UI ").Append(s.hudLessActive != 0 ? "HUD-less" : "interpolated")
              .Append("  inputs ").Append(s.renderWidth).Append('x').Append(s.renderHeight)
              .Append("  rc ").Append(s.lastPrepareResult)
              .Append("  ").Append(string.IsNullOrEmpty(s.fgVersion) ? "-" : s.fgVersion)
              .Append('/').Append(string.IsNullOrEmpty(s.swapChainVersion) ? "-" : s.swapChainVersion).Append('\n');
            float ratio = s.baseFps > 1f ? s.presentedFps / s.baseFps : 0f;
            sb.Append("Presents: game ").Append(s.baseFps.ToString("0.0")).Append("/s -> display ")
              .Append(s.presentedFps.ToString("0.0")).Append("/s  (x").Append(ratio.ToString("0.00")).Append(")")
              .Append("  frames w/o inputs ").Append(s.framesWithoutInputs).Append('\n');
            sb.Append("Pacing: ").Append(FrameGeneration.PacingDescription)
              .Append("   present sync ").Append(s.lastSyncInterval).Append("   blur weight ")
              .Append(FrameGenCapture.Instance != null ? FrameGenCapture.Instance.MotionBlurWeight.ToString("0.#") : "-").Append('\n');
            if (s.lowLatencyTech == (int)FrameGenLatencyTech.AntiLag2)
            {
                // Anti-Lag 2 has no latency report in the SDK; the Radeon driver overlay shows it
                sb.Append("AMD Anti-Lag 2 ").Append(FrameGeneration.LowLatency)
                  .Append(s.antiLagActive != 0 ? " (active)" : " (off)").Append("   latency: Radeon overlay Alt+Shift+L");
            }
            else if (s.reflexAvailable == 0)
            {
                sb.Append("Low latency: not available on this GPU (").Append(FrameGeneration.LowLatency).Append(" requested)");
            }
            else
            {
                sb.Append("NVIDIA Reflex ").Append(FrameGeneration.LowLatency).Append(s.reflexActive != 0 ? " (driver: low latency ON)" : " (driver: off)")
                  .Append("  VRR ").Append(s.reflexVrr != 0 ? "yes" : "no").Append("   latency ");
                if (s.latencyFrames > 0)
                    sb.Append(s.latencyMs.ToString("0.0")).Append(" ms  (sim ").Append(s.latencySimMs.ToString("0.0"))
                      .Append(", queue ").Append(s.latencyQueueMs.ToString("0.0")).Append(", gpu ")
                      .Append(s.gpuActiveMs.ToString("0.0")).Append(')');
                else
                    sb.Append("n/a");
            }
            return sb.ToString();
        }

        static RectTransform CreateRect(string name, Transform parent, Vector2 anchor, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot            = new Vector2(0f, anchor.y);
            rt.anchoredPosition = pos;
            rt.sizeDelta        = size;
            return rt;
        }

        static Text CreateText(string name, Transform parent, Font font, int size, Vector2 pos, Vector2 box)
        {
            var rt   = CreateRect(name, parent, Vector2.zero, pos, box);
            var text = rt.gameObject.AddComponent<Text>();
            text.font               = font;
            text.fontSize           = size;
            text.color              = new Color(0.92f, 0.95f, 1f);
            text.alignment          = TextAnchor.UpperLeft;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow   = VerticalWrapMode.Overflow;
            text.raycastTarget      = false;
            return text;
        }
    }
}
