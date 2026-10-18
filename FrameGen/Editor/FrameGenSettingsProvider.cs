using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace FrameGen.Editor
{
    // Project Settings → Frame Generation (FSR 3.1): настройки пакета + проверка проекта.
    sealed class FrameGenSettingsProvider : SettingsProvider
    {
        const string DefaultAssetPath = "Assets/Settings/FrameGen/Resources/FrameGenSettings.asset";

        UnityEditor.Editor                   m_editor;
        List<FrameGenProjectValidator.Issue> m_issues;

        FrameGenSettingsProvider() : base("Project/Frame Generation (FSR 3.1)", SettingsScope.Project)
        {
            keywords = new HashSet<string> { "FSR", "Frame Generation", "Reflex", "Anti-Lag", "FrameGen", "Pacing" };
        }

        [SettingsProvider]
        static SettingsProvider Create() => new FrameGenSettingsProvider();

        public override void OnActivate(string searchContext, UnityEngine.UIElements.VisualElement rootElement)
        {
            m_issues = FrameGenProjectValidator.Validate();
        }

        public override void OnGUI(string searchContext)
        {
            EditorGUILayout.Space();
            var settings = Resources.Load<FrameGenSettings>(FrameGenSettings.ResourceName);
            if (settings == null)
            {
                EditorGUILayout.HelpBox("Ассета настроек нет — действуют значения по умолчанию: автозапуск, пресет Balanced, " +
                                        "Reflex / Anti-Lag 2 включены, отладочный UI выключен.", MessageType.Info);
                if (GUILayout.Button("Создать ассет настроек (" + DefaultAssetPath + ")"))
                    settings = CreateAsset();
            }
            if (settings != null)
            {
                if (m_editor == null || m_editor.target != settings)
                    m_editor = UnityEditor.Editor.CreateEditor(settings);
                EditorGUILayout.LabelField("Ассет: " + AssetDatabase.GetAssetPath(settings), EditorStyles.miniLabel);
                m_editor.OnInspectorGUI();
            }

            EditorGUILayout.Space(12);
            EditorGUILayout.LabelField("Проверка проекта", EditorStyles.boldLabel);
            if (m_issues == null || GUILayout.Button("Проверить снова", GUILayout.Width(160)))
                m_issues = FrameGenProjectValidator.Validate();
            foreach (var issue in m_issues)
            {
                var type = issue.Severity == FrameGenProjectValidator.Severity.Error   ? MessageType.Error
                         : issue.Severity == FrameGenProjectValidator.Severity.Warning ? MessageType.Warning
                         : issue.Severity == FrameGenProjectValidator.Severity.Info    ? MessageType.Info
                         : MessageType.None;
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.HelpBox((issue.Severity == FrameGenProjectValidator.Severity.Ok ? "✓ " : "") + issue.Message, type);
                if (issue.Fix != null && GUILayout.Button(issue.FixLabel, GUILayout.Width(170), GUILayout.Height(38)))
                {
                    issue.Fix();
                    m_issues = FrameGenProjectValidator.Validate();
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.Space(12);
            EditorGUILayout.HelpBox("Генерация кадров работает только в собранной игре (Windows x64, Direct3D 12). " +
                                    "В редакторе API безопасно и ничего не делает. Документация — Documentation~/FrameGen.md в пакете.",
                                    MessageType.None);
        }

        static FrameGenSettings CreateAsset()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DefaultAssetPath));
            var settings = ScriptableObject.CreateInstance<FrameGenSettings>();
            AssetDatabase.CreateAsset(settings, DefaultAssetPath);
            AssetDatabase.SaveAssets();
            return settings;
        }
    }
}
