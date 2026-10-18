using UnityEngine;

namespace FrameGen
{
    // Когда разрешены ключи командной строки -fg-* (пресет, отладка, диагностика)
    public enum FrameGenCommandLine
    {
        Always,                  // удобно для QA и игроков-энтузиастов
        DevelopmentBuildsOnly,   // только Development Build (и редактор)
        Never,
    }

    // Настройки проекта: Project Settings → Frame Generation (FSR 3.1). Хранятся в ассете
    // Resources/FrameGenSettings.asset (его создаёт страница настроек). Ассета нет — действуют значения по умолчанию.
    // Выбор игрока (пресет, снижение задержки) хранится отдельно, в PlayerPrefs, — эти значения только стартовые.
    public sealed class FrameGenSettings : ScriptableObject
    {
        public const string ResourceName = "FrameGenSettings";

        [Tooltip("Поднять генерацию кадров автоматически после загрузки первой сцены. Выключите, если игра сама " +
                 "вызывает FrameGeneration.Initialize() (например, после экрана настроек или только в нужных сценах).")]
        public bool autoInitialize = true;

        [Tooltip("Пресет, пока игрок ничего не выбрал.")]
        public FrameGenPreset defaultPreset = FrameGenPreset.Balanced;

        [Tooltip("NVIDIA Reflex / AMD Anti-Lag 2, пока игрок ничего не выбрал. Полезно и без генерации кадров.")]
        public FrameGenLowLatency defaultLowLatency = FrameGenLowLatency.On;

        [Tooltip("Сохранять выбор игрока в PlayerPrefs. Выключите, если игра хранит настройки сама — тогда " +
                 "применяйте их вызовами FrameGeneration.SetPreset(..., save: false) при старте.")]
        public bool savePlayerChoice = true;

        [Tooltip("Префикс ключей PlayerPrefs.")]
        public string playerPrefsPrefix = "FrameGen.";

        [Tooltip("Показывать отладочный оверлей (fps, состояние FSR, задержка) сразу при старте. " +
                 "Обычно выключено: оверлей включают вызовом FrameGenDebugUI.OverlayVisible = true.")]
        public bool showOverlayOnStart;

        [Tooltip("Тестовое меню F10 (пресеты, отладка FSR) и F8 — оверлей. Для QA; в игре своё меню настроек.")]
        public bool enableDebugMenu;

        [Tooltip("Оверлей и меню только в Development Build (в релизной сборке вызовы FrameGenDebugUI игнорируются).")]
        public bool debugUiInDevelopmentBuildsOnly;

        [Tooltip("Ключи командной строки -fg-preset, -fg-overlay, -fg-debug, -fg-abtest ...")]
        public FrameGenCommandLine commandLine = FrameGenCommandLine.Always;

        static FrameGenSettings s_instance;

        public static FrameGenSettings Instance
        {
            get
            {
                if (s_instance == null)
                {
                    s_instance = Resources.Load<FrameGenSettings>(ResourceName);
                    if (s_instance == null)
                        s_instance = CreateInstance<FrameGenSettings>();  // значения по умолчанию
                }
                return s_instance;
            }
        }

        internal static bool CommandLineAllowed
        {
            get
            {
                switch (Instance.commandLine)
                {
                    case FrameGenCommandLine.Never:                 return false;
                    case FrameGenCommandLine.DevelopmentBuildsOnly: return Debug.isDebugBuild;
                    default:                                        return true;
                }
            }
        }

        internal static bool DebugUiAllowed => !Instance.debugUiInDevelopmentBuildsOnly || Debug.isDebugBuild;

        // Аргументы командной строки с учётом настройки commandLine (пустой массив, если ключи запрещены)
        internal static string[] CommandLineArgs() =>
            CommandLineAllowed ? System.Environment.GetCommandLineArgs() : System.Array.Empty<string>();

        internal static bool HasArg(string name)
        {
            foreach (string a in CommandLineArgs())
                if (a.Equals(name, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }
}
