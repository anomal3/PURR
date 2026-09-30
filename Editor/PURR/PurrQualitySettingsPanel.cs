using System.Collections.Generic;
using System.Linq;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace UnityEditor.Rendering.Universal
{
    /// <summary>
    /// PURR: Project Settings > Quality > PURR - the pipeline assets of the project (the default one and those of the
    /// quality levels, tagged with the levels that use them) and the selected asset's settings, as HDRP's Quality > HDRP
    /// page; the project-wide PURR render features (Graphics > URP > PURR) one click away.
    /// </summary>
    static class PurrQualitySettingsPanel
    {
        static readonly Panel s_Panel = new Panel();

        [SettingsProvider]
        static SettingsProvider CreateSettingsProvider()
        {
            return new SettingsProvider("Project/Quality/PURR", SettingsScope.Project)
            {
                label = "PURR",
                activateHandler = s_Panel.OnActivate,
                guiHandler = s_Panel.OnGUI,
                keywords = new[] { "PURR", "URP", "Universal", "Render Pipeline", "Quality", "Shadows", "Lighting", "Post-processing" },
            };
        }

        struct AssetLocations
        {
            public bool isDefault;
            public List<int> levels;
            public UniversalRenderPipelineAsset asset;
        }

        sealed class Panel
        {
            const string k_Help = "PURR (URP) assets assigned in Graphics settings or to a Quality level are listed here.";
            static readonly GUIContent s_Default = new GUIContent("default");
            static readonly GUIContent s_Content = new GUIContent();

            readonly List<AssetLocations> m_Assets = new List<AssetLocations>();
            readonly ReorderableList m_List;
            Vector2 m_ListScroll;
            int m_Selected = -1;
            Editor m_Editor;

            public Panel()
            {
                m_List = new ReorderableList(m_Assets, typeof(AssetLocations), false, false, false, false)
                {
                    drawElementCallback = DrawItem,
                    onSelectCallback = list => m_Selected = list.index,
                };
            }

            public void OnActivate(string searchContext, VisualElement root)
            {
                m_Assets.Clear();
                if (GraphicsSettings.defaultRenderPipeline is UniversalRenderPipelineAsset defaultAsset)
                    m_Assets.Add(new AssetLocations { isDefault = true, levels = new List<int>(), asset = defaultAsset });
                for (int i = 0; i < QualitySettings.names.Length; ++i)
                {
                    if (QualitySettings.GetRenderPipelineAssetAt(i) is not UniversalRenderPipelineAsset asset)
                        continue;
                    int index = m_Assets.FindIndex(a => a.asset == asset);
                    if (index >= 0)
                        m_Assets[index].levels.Add(i);
                    else
                        m_Assets.Add(new AssetLocations { levels = new List<int> { i }, asset = asset });
                }
                m_Assets.Sort((l, r) => string.CompareOrdinal(l.asset.name, r.asset.name));
                var current = QualitySettings.renderPipeline as UniversalRenderPipelineAsset ?? GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
                m_Selected = m_Assets.FindIndex(a => a.asset == current);
                m_List.index = m_Selected;
            }

            public void OnGUI(string searchContext)
            {
                if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset)
                {
                    EditorGUILayout.HelpBox("These settings are available when the active render pipeline is PURR (URP).", MessageType.Warning);
                    return;
                }

                EditorGUILayout.LabelField(k_Help, EditorStyles.largeLabel, GUILayout.Height(22));
                float listHeight = Mathf.Min(150f, 12f + m_List.elementHeight * Mathf.Max(1, m_Assets.Count) + m_List.footerHeight);
                m_ListScroll = EditorGUILayout.BeginScrollView(m_ListScroll, GUILayout.Height(listHeight));
                m_List.DoLayoutList();
                EditorGUILayout.EndScrollView();

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("PURR Render Features...", GUILayout.Width(170)))
                        SettingsService.OpenProjectSettings("Project/Graphics/URP");
                }

                if (m_Selected < 0 || m_Selected >= m_Assets.Count || m_Assets[m_Selected].asset == null)
                    return;
                var selected = m_Assets[m_Selected].asset;
                EditorGUILayout.Space();
                s_Content.text = selected.name;
                EditorGUILayout.LabelField(s_Content, EditorStyles.largeLabel);
                Editor.CreateCachedEditor(selected, typeof(UniversalRenderPipelineAssetEditor), ref m_Editor);
                m_Editor.OnInspectorGUI();
            }

            void DrawItem(Rect rect, int index, bool isActive, bool isFocused)
            {
                var item = m_Assets[index];
                EditorGUI.LabelField(rect, item.asset.name);
                // tags from the right edge: default, then the quality levels
                float x = rect.xMax;
                void Tag(GUIContent label)
                {
                    var size = EditorStyles.label.CalcSize(label);
                    x -= size.x + 4f;
                    var r = new Rect(x, rect.y + (rect.height - size.y) * 0.5f, size.x, size.y);
                    var style = new GUIStyle(EditorStyles.label);
                    style.normal.background = Texture2D.grayTexture;
                    GUI.Box(r, label, style);
                }
                for (int i = item.levels.Count - 1; i >= 0; --i)
                {
                    s_Content.text = QualitySettings.names[item.levels[i]];
                    Tag(s_Content);
                }
                if (item.isDefault)
                    Tag(s_Default);
            }
        }
    }
}
