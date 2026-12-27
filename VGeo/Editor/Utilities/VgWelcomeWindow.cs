using UnityEditor;
using UnityEngine;

namespace VGeo.Editor
{
    /// <summary>
    /// Shown after install and on every editor start (until the checkbox at the bottom is cleared):
    /// what PURR and VGeo are, how to start, the license, where the demo project is.
    /// Tools > VGeo > Welcome opens it again.
    /// </summary>
    [InitializeOnLoad]
    public sealed class VgWelcomeWindow : EditorWindow
    {
        public const string RepositoryUrl = "https://github.com/anomal3/PURR";
        public const string DemoUrl = "https://github.com/anomal3/UNanite-Demo";
        const string k_ShowPref = "VGeo.Welcome.ShowAtStartup";
        const string k_SessionKey = "VGeo.Welcome.Shown";

        const string k_Text =
            "Thanks for installing PURR! It is a fork of Unity's Universal Render Pipeline with HDRP-style water, clouds and fog, " +
            "ray tracing, DLSS / FSR upscaling, frame generation and VGeo, virtual geometry similar to Nanite.\n\n" +
            "VGeo splits meshes into small clusters with automatic LOD, culls them on the GPU and draws them through a visibility " +
            "buffer. It pays off with a lot of dense geometry; light models with good LODs can be faster as ordinary meshes.";

        const string k_Start =
            "1.  Window > PURR > Feature Guide: every feature with its settings, its price and a sample scene.\n" +
            "2.  Project Settings > Graphics > URP > PURR: the switches. Ray tracing, DLSS and FSR need Direct3D 12.\n" +
            "3.  Virtual geometry: Tools > VGeo > Scene Setup shows what can be converted, and converts it.";

        const string k_Demo =
            "The older standalone VGeo demo (HDRP) with falling rocks and 82 million triangles is on GitHub, with a ready Windows " +
            "build. I test on Windows, Direct3D 12 and an RTX 3060. If something breaks on your PC, please open an issue on PURR's page.";

        const string k_License =
            "PURR is free for any Unity project, paid or not. My own code, VGeo included, is under MIT No Attribution; the code that " +
            "comes from Unity stays under the Unity Companion License (LICENSE.md in the package). A link to PURR in your credits is " +
            "appreciated, but not required.";

        static VgWelcomeWindow()
        {
            if (Application.isBatchMode)
                return;
            EditorApplication.delayCall += () =>
            {
                if (!EditorPrefs.GetBool(k_ShowPref, true) || SessionState.GetBool(k_SessionKey, false))
                    return;
                SessionState.SetBool(k_SessionKey, true);
                Open();
            };
        }

        [MenuItem("Tools/VGeo/Welcome", priority = 100)]
        public static void Open()
        {
            var w = GetWindow<VgWelcomeWindow>(true, "PURR", true);
            w.minSize = new Vector2(640, 700);
            w.maxSize = new Vector2(900, 1000);
        }

        Texture2D m_Promo;
        Vector2 m_Scroll;
        GUIStyle m_Title, m_Body, m_Badge, m_Head;

        void OnEnable()
        {
            m_Promo = AssetDatabase.LoadAssetAtPath<Texture2D>(VgPackagePaths.AssetRoot + "/Editor/Images/VGeoPromo.png");
        }

        void Styles()
        {
            if (m_Body != null)
                return;
            m_Title = new GUIStyle(EditorStyles.boldLabel) { fontSize = 20 };
            m_Head = new GUIStyle(EditorStyles.boldLabel) { fontSize = 13 };
            m_Body = new GUIStyle(EditorStyles.label) { wordWrap = true, fontSize = 12, richText = true };
            m_Badge = new GUIStyle(EditorStyles.helpBox) { fontSize = 12, alignment = TextAnchor.MiddleCenter };
        }

        void OnGUI()
        {
            Styles();
            m_Scroll = EditorGUILayout.BeginScrollView(m_Scroll);
            if (m_Promo != null)
            {
                float w = position.width - 8f;
                var r = GUILayoutUtility.GetRect(w, w * m_Promo.height / m_Promo.width);
                GUI.DrawTexture(r, m_Promo, ScaleMode.ScaleToFit);
            }
            GUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(new GUIStyle { padding = new RectOffset(12, 12, 0, 0) }))
            {
                EditorGUILayout.LabelField("PURR - Proper Universal-Resolution Render", m_Title, GUILayout.Height(28));
                EditorGUILayout.LabelField("VGeo " + Version(), m_Badge, GUILayout.Height(24));
                GUILayout.Space(6);
                EditorGUILayout.LabelField(k_Text, m_Body);
                GUILayout.Space(8);
                EditorGUILayout.LabelField("How to start", m_Head);
                EditorGUILayout.LabelField(k_Start, m_Body);
                GUILayout.Space(8);
                EditorGUILayout.LabelField("Demo project", m_Head);
                EditorGUILayout.LabelField(k_Demo, m_Body);
                GUILayout.Space(8);
                EditorGUILayout.LabelField("License", m_Head);
                EditorGUILayout.LabelField(k_License, m_Body);
                GUILayout.Space(8);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("PURR on GitHub", GUILayout.Height(30)))
                        Application.OpenURL(RepositoryUrl);
                    if (GUILayout.Button("Demo project", GUILayout.Height(30)))
                        Application.OpenURL(DemoUrl);
                    if (GUILayout.Button("Downloads (releases)", GUILayout.Height(30)))
                        Application.OpenURL(RepositoryUrl + "/releases");
                    if (GUILayout.Button("Support the project", GUILayout.Height(30)))
                        Application.OpenURL(RepositoryUrl + "#support-the-project");
                }
            }
            EditorGUILayout.EndScrollView();

            // bottom bar: the startup checkbox
            var line = GUILayoutUtility.GetRect(position.width, 1f);
            EditorGUI.DrawRect(line, new Color(0f, 0f, 0f, 0.3f));
            using (new EditorGUILayout.HorizontalScope(GUILayout.Height(30)))
            {
                GUILayout.Space(10);
                bool show = EditorPrefs.GetBool(k_ShowPref, true);
                bool next = EditorGUILayout.ToggleLeft("Show this window at every startup", show, GUILayout.Width(260));
                if (next != show)
                    EditorPrefs.SetBool(k_ShowPref, next);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Close", GUILayout.Width(90)))
                    Close();
                GUILayout.Space(8);
            }
            GUILayout.Space(4);
        }

        static string Version()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(VgWelcomeWindow).Assembly);
            return info != null ? $"{VgVersion.Current} (PURR {info.version})" : VgVersion.Current;
        }
    }
}
