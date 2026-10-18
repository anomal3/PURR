using UnityEngine;
using UnityEngine.UI;

namespace FrameGen.Samples
{
    // Пример привязки генерации кадров к меню графики игры (uGUI).
    //
    // Два варианта:
    //  1. Своя разметка: укажите в инспекторе Dropdown пресета, Dropdown задержки, Text для описаний и статуса,
    //     Toggle оверлея — компонент заполнит списки и будет применять выбор через API.
    //  2. Пусто: повесьте компонент на любой объект сцены — он построит простую панель сам (для быстрой проверки).
    //
    // Всё, что делает панель, — это вызовы публичного API:
    //   FrameGenOptions.Presets / PresetName / PresetDescription      — пункты списка
    //   FrameGeneration.SetPreset(preset)                             — применить и сохранить выбор игрока
    //   FrameGenOptions.LowLatencyModes(tech) / LowLatencyFeatureName  — список и подпись для текущей видеокарты
    //   FrameGeneration.SetLowLatency(mode)
    //   FrameGeneration.GetStatus()                                   — доступность, fps, задержка
    //   FrameGenDebugUI.OverlayVisible                                — отладочный оверлей пакета
    // Подписи английские — замените своей локализацией (ключи — имена enum).
    public sealed class FrameGenSettingsPanel : MonoBehaviour
    {
        [Header("Своя разметка (необязательно)")]
        [SerializeField] Dropdown m_presetDropdown;
        [SerializeField] Text     m_presetDescription;
        [SerializeField] Text     m_lowLatencyLabel;
        [SerializeField] Dropdown m_lowLatencyDropdown;
        [SerializeField] Toggle   m_overlayToggle;
        [SerializeField] Text     m_statusText;

        [Header("Панель по умолчанию")]
        [SerializeField] bool    m_buildDefaultUi = true;
#pragma warning disable CS0414  // без старого Input Manager поле не читается, но остаётся в инспекторе
        [SerializeField] KeyCode m_toggleKey = KeyCode.None;  // показать/скрыть панель (только старый Input Manager)
#pragma warning restore CS0414

        GameObject          m_panel;
        FrameGenLatencyTech m_shownTech = (FrameGenLatencyTech)(-1);
        FrameGenLowLatency[] m_latencyModes;
        bool                m_updating;
        float               m_nextStatus;

        void Start()
        {
            if (m_presetDropdown == null && m_buildDefaultUi)
                BuildDefaultUi();

            if (m_presetDropdown != null)
            {
                m_presetDropdown.ClearOptions();
                foreach (FrameGenPreset p in FrameGenOptions.Presets)
                    m_presetDropdown.options.Add(new Dropdown.OptionData(FrameGenOptions.PresetName(p)));
                m_presetDropdown.onValueChanged.AddListener(i => { if (!m_updating) FrameGeneration.SetPreset(FrameGenOptions.Presets[i]); });
            }
            if (m_lowLatencyDropdown != null)
                m_lowLatencyDropdown.onValueChanged.AddListener(i =>
                {
                    if (!m_updating && m_latencyModes != null && i < m_latencyModes.Length)
                        FrameGeneration.SetLowLatency(m_latencyModes[i]);
                });
            if (m_overlayToggle != null)
                m_overlayToggle.onValueChanged.AddListener(v => { if (!m_updating) FrameGenDebugUI.OverlayVisible = v; });

            FrameGeneration.Changed += Refresh;
            Refresh();
        }

        void OnDestroy() => FrameGeneration.Changed -= Refresh;

        void Update()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            if (m_toggleKey != KeyCode.None && m_panel != null && Input.GetKeyDown(m_toggleKey))
                m_panel.SetActive(!m_panel.activeSelf);
#endif
            if (Time.unscaledTime < m_nextStatus)
                return;
            m_nextStatus = Time.unscaledTime + 0.5f;
            // Видеокарта (Reflex / Anti-Lag 2) становится известна после создания swapchain — список задержки обновляем
            if (FrameGeneration.LatencyTech != m_shownTech)
                Refresh();
            // Оверлей переключается и в обход панели (F8, код игры, ключ -fg-overlay)
            if (m_overlayToggle != null && m_overlayToggle.isOn != FrameGenDebugUI.OverlayVisible)
                m_overlayToggle.SetIsOnWithoutNotify(FrameGenDebugUI.OverlayVisible);
            UpdateStatus();
        }

        // Синхронизировать элементы с текущими настройками (при старте и после любого изменения)
        void Refresh()
        {
            m_updating = true;
            FrameGenStatus status = FrameGeneration.GetStatus();

            if (m_presetDropdown != null)
            {
                int index = System.Array.IndexOf(FrameGenOptions.Presets, FrameGeneration.Preset);
                // Custom (из отладочного меню или кода) в списке нет — показываем ближайшее «Balanced» без применения
                m_presetDropdown.SetValueWithoutNotify(index >= 0 ? index : 2);
                m_presetDropdown.interactable = status.Available;
                m_presetDropdown.RefreshShownValue();
            }
            if (m_presetDescription != null)
                m_presetDescription.text = status.Available
                    ? FrameGenOptions.PresetDescription(FrameGeneration.Preset)
                    : FrameGenOptions.UnavailableText(status.UnavailableReason);

            m_shownTech = status.LatencyTech;
            if (m_lowLatencyLabel != null)
                m_lowLatencyLabel.text = FrameGenOptions.LowLatencyFeatureName(m_shownTech);
            if (m_lowLatencyDropdown != null)
            {
                m_latencyModes = FrameGenOptions.LowLatencyModes(m_shownTech);
                m_lowLatencyDropdown.ClearOptions();
                foreach (FrameGenLowLatency mode in m_latencyModes)
                    m_lowLatencyDropdown.options.Add(new Dropdown.OptionData(FrameGenOptions.LowLatencyName(mode, m_shownTech)));
                int index = System.Array.IndexOf(m_latencyModes, FrameGeneration.LowLatency);
                m_lowLatencyDropdown.SetValueWithoutNotify(index >= 0 ? index : m_latencyModes.Length - 1);
                m_lowLatencyDropdown.interactable = m_shownTech != FrameGenLatencyTech.None;
                m_lowLatencyDropdown.RefreshShownValue();
            }
            if (m_overlayToggle != null)
                m_overlayToggle.SetIsOnWithoutNotify(FrameGenDebugUI.OverlayVisible);

            m_updating = false;
            UpdateStatus();
        }

        void UpdateStatus()
        {
            if (m_statusText == null)
                return;
            FrameGenStatus s = FrameGeneration.GetStatus();
            if (!s.Available)
            {
                m_statusText.text = FrameGenOptions.UnavailableText(s.UnavailableReason);
                return;
            }
            string fg = s.Generating ? $"generating: {s.GameFps:0} → {s.DisplayFps:0} fps"
                      : s.AutoDisabled ? $"paused: game {s.GameFps:0} fps is below the preset minimum"
                      : $"off: {s.GameFps:0} fps";
            string latency = s.LatencyTech == FrameGenLatencyTech.None ? "" :
                             "\n" + FrameGenOptions.LowLatencyFeatureName(s.LatencyTech) + (s.LatencyActive ? ": active" : ": off") +
                             (s.LatencyMs > 0f ? $" ({s.LatencyMs:0.0} ms)" : "");
            m_statusText.text = FrameGenOptions.FeatureName + " " + fg + latency;
        }

        // --- Простая панель по умолчанию (DefaultControls — те же элементы, что GameObject → UI в редакторе) ---
        void BuildDefaultUi()
        {
            var canvasGo = new GameObject("FrameGen Settings Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode   = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1000;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode         = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            // Для кликов по панели нужен EventSystem. В сцене игры он обычно уже есть; иначе создаём сами:
            // с модулем Input System, если пакет установлен (через reflection — пример не зависит от него),
            // иначе с модулем старого Input Manager
            if (FindAnyObjectByType<UnityEngine.EventSystems.EventSystem>() == null)
            {
                var es = new GameObject("EventSystem", typeof(UnityEngine.EventSystems.EventSystem));
                var inputSystemModule = System.Type.GetType(
                    "UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
                if (inputSystemModule != null)
                    es.AddComponent(inputSystemModule);
#if ENABLE_LEGACY_INPUT_MANAGER
                else
                    es.AddComponent<UnityEngine.EventSystems.StandaloneInputModule>();
#endif
            }

            var resources = new DefaultControls.Resources();
            m_panel = DefaultControls.CreatePanel(resources);
            m_panel.name = "FrameGen Settings";
            m_panel.transform.SetParent(canvasGo.transform, false);
            var rt = (RectTransform)m_panel.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(-20f, -20f);
            rt.sizeDelta        = new Vector2(520f, 330f);
            m_panel.GetComponent<Image>().color = new Color(0.05f, 0.06f, 0.08f, 0.9f);

            float y = -20f;
            Label(FrameGenOptions.FeatureName, ref y, 22, FontStyle.Bold);
            m_presetDropdown    = Dropdown(ref y);
            m_presetDescription = Label("", ref y, 15, FontStyle.Italic, 40f);
            m_lowLatencyLabel   = Label("Low Latency", ref y, 18, FontStyle.Bold);
            m_lowLatencyDropdown = Dropdown(ref y);
            m_overlayToggle     = ToggleRow("Show performance overlay", ref y);
            m_statusText        = Label("", ref y, 15, FontStyle.Normal, 44f);
        }

        Text Label(string text, ref float y, int size, FontStyle style, float height = 28f)
        {
            var go = DefaultControls.CreateText(new DefaultControls.Resources());
            go.transform.SetParent(m_panel.transform, false);
            var t = go.GetComponent<Text>();
            t.text      = text;
            t.fontSize  = size;
            t.fontStyle = style;
            t.color     = new Color(0.92f, 0.95f, 1f);
            Place(go, ref y, height);
            return t;
        }

        Dropdown Dropdown(ref float y)
        {
            var go = DefaultControls.CreateDropdown(new DefaultControls.Resources());
            go.transform.SetParent(m_panel.transform, false);
            Place(go, ref y, 34f);
            return go.GetComponent<Dropdown>();
        }

        Toggle ToggleRow(string text, ref float y)
        {
            var go = DefaultControls.CreateToggle(new DefaultControls.Resources());
            go.transform.SetParent(m_panel.transform, false);
            var label = go.GetComponentInChildren<Text>();
            label.text  = text;
            label.color = new Color(0.92f, 0.95f, 1f);
            Place(go, ref y, 28f);
            var toggle = go.GetComponent<Toggle>();
            // Без спрайтов DefaultControls рисует и фон, и галочку белыми квадратами — галочку красим, чтобы её было видно
            if (toggle.graphic != null)
                toggle.graphic.color = new Color(0.2f, 0.75f, 0.35f);
            return toggle;
        }

        static void Place(GameObject go, ref float y, float height)
        {
            var rt = (RectTransform)go.transform;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot     = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(20f, 0f);
            rt.offsetMax = new Vector2(-20f, 0f);
            rt.anchoredPosition = new Vector2(0f, y);
            rt.sizeDelta = new Vector2(-40f, height);
            y -= height + 6f;
        }
    }
}
