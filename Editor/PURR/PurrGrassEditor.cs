using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    /// <summary>
    /// PURR Grass inspector: the component's settings plus a density mask brush in the Scene view (left mouse removes the
    /// grass, Shift + left mouse grows it back, [ and ] change the radius), and the GameObject menu items.
    /// </summary>
    [CustomEditor(typeof(PurrGrass))]
    sealed class PurrGrassEditor : Editor
    {
        static bool s_Painting;
        static float s_Radius = 3f;
        static float s_Hardness = 0.5f;
        static float s_Opacity = 1f;
        static int s_NewResolution = 1024;
        bool m_Stroke;

        public override void OnInspectorGUI()
        {
            var grass = (PurrGrass)target;
            DrawDefaultInspector();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Density Mask Brush", EditorStyles.boldLabel);
            if (grass.densityMask == null)
            {
                s_NewResolution = EditorGUILayout.IntPopup("Mask Resolution", s_NewResolution,
                    new[] { "256", "512", "1024", "2048", "4096" }, new[] { 256, 512, 1024, 2048, 4096 });
                if (GUILayout.Button("Create Density Mask"))
                    CreateMask(grass, s_NewResolution);
                return;
            }
            if (!grass.densityMask.isReadable)
            {
                EditorGUILayout.HelpBox("The density mask is not readable: turn on Read/Write in its import settings to paint it.", MessageType.Warning);
                return;
            }

            s_Painting = GUILayout.Toggle(s_Painting, s_Painting ? "Painting (Esc to stop)" : "Paint in the Scene View", "Button");
            s_Radius = EditorGUILayout.Slider("Radius", s_Radius, 0.1f, 100f);
            s_Hardness = EditorGUILayout.Slider("Hardness", s_Hardness, 0f, 1f);
            s_Opacity = EditorGUILayout.Slider("Opacity", s_Opacity, 0.01f, 1f);
            EditorGUILayout.HelpBox("Left mouse: remove grass. Shift + left mouse: grow it back. [ / ]: radius.", MessageType.None);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Fill"))
                    Fill(grass.densityMask, 1f);
                if (GUILayout.Button("Clear"))
                    Fill(grass.densityMask, 0f);
            }
        }

        static void CreateMask(PurrGrass grass, int resolution)
        {
            string folder = "Assets";
            var scenePath = grass.gameObject.scene.path;
            if (!string.IsNullOrEmpty(scenePath))
                folder = System.IO.Path.GetDirectoryName(scenePath)?.Replace('\\', '/') ?? "Assets";
            string path = EditorUtility.SaveFilePanelInProject("PURR Grass Density Mask", grass.name + " Grass Mask", "asset", "Where to save the density mask", folder);
            if (string.IsNullOrEmpty(path))
                return;
            var mask = PurrGrass.CreateMask(resolution);
            AssetDatabase.CreateAsset(mask, path);
            AssetDatabase.SaveAssets();
            Undo.RecordObject(grass, "Create Grass Mask");
            grass.densityMask = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            EditorUtility.SetDirty(grass);
        }

        static void Fill(Texture2D mask, float value)
        {
            Undo.RegisterCompleteObjectUndo(mask, value > 0f ? "Fill Grass Mask" : "Clear Grass Mask");
            var pixels = mask.GetPixels32();
            byte v = (byte)Mathf.RoundToInt(value * 255f);
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(v, v, v, 255);
            mask.SetPixels32(pixels);
            mask.Apply(false);
            EditorUtility.SetDirty(mask);
            AssetDatabase.SaveAssetIfDirty(mask);
            SceneView.RepaintAll();
        }

        static bool Raycast(PurrGrass grass, Ray ray, out Vector3 point)
        {
            Terrain terrain = grass.activeTerrain;
            if (terrain != null)
            {
                var collider = terrain.GetComponent<TerrainCollider>();
                if (collider != null && collider.enabled && collider.Raycast(ray, out var hit, 100000f))
                {
                    point = hit.point;
                    return true;
                }
            }
            float y = terrain != null ? terrain.GetPosition().y : grass.transform.position.y;
            var plane = new Plane(Vector3.up, new Vector3(0f, y, 0f));
            if (plane.Raycast(ray, out float enter))
            {
                point = ray.GetPoint(enter);
                return true;
            }
            point = default;
            return false;
        }

        void OnDisable() => s_Painting = false;

        void OnSceneGUI()
        {
            var grass = (PurrGrass)target;
            if (!s_Painting || grass.densityMask == null || !grass.densityMask.isReadable)
                return;

            Event e = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            if (e.type == EventType.Layout)
                HandleUtility.AddDefaultControl(id);

            if (e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Escape)
                {
                    s_Painting = false;
                    e.Use();
                    Repaint();
                    return;
                }
                if (e.keyCode == KeyCode.LeftBracket || e.keyCode == KeyCode.RightBracket)
                {
                    s_Radius = Mathf.Clamp(s_Radius * (e.keyCode == KeyCode.LeftBracket ? 0.8f : 1.25f), 0.1f, 100f);
                    e.Use();
                    Repaint();
                }
            }

            Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            if (!Raycast(grass, ray, out Vector3 point))
                return;

            Handles.color = e.shift ? new Color(0.3f, 1f, 0.3f, 1f) : new Color(1f, 0.35f, 0.2f, 1f);
            Handles.DrawWireDisc(point, Vector3.up, s_Radius);
            Handles.DrawWireDisc(point, Vector3.up, s_Radius * Mathf.Max(s_Hardness, 0.02f));

            if (e.button == 0 && !e.alt && (e.type == EventType.MouseDown || (e.type == EventType.MouseDrag && m_Stroke)))
            {
                if (e.type == EventType.MouseDown)
                {
                    Undo.RegisterCompleteObjectUndo(grass.densityMask, "Paint Grass Mask");
                    m_Stroke = true;
                    GUIUtility.hotControl = id;
                }
                float opacity = e.type == EventType.MouseDown ? s_Opacity : s_Opacity * 0.35f;
                grass.PaintMask(point, s_Radius, e.shift ? 1f : 0f, s_Hardness, opacity);
                EditorUtility.SetDirty(grass.densityMask);
                e.Use();
            }
            else if (e.type == EventType.MouseUp && e.button == 0 && m_Stroke)
            {
                m_Stroke = false;
                GUIUtility.hotControl = 0;
                AssetDatabase.SaveAssetIfDirty(grass.densityMask);
                e.Use();
            }

            if (e.type == EventType.MouseMove || e.type == EventType.MouseDrag)
                SceneView.RepaintAll();
        }

        // GameObject menu

        [MenuItem("GameObject/Rendering/PURR Grass", priority = CoreUtils.Priorities.gameObjectMenuPriority + 6)]
        static void CreateGrass(MenuCommand menuCommand)
        {
            // On the selected terrain (or the active one) when there is one
            var parent = menuCommand.context as GameObject;
            Terrain terrain = parent != null ? parent.GetComponent<Terrain>() : null;
            if (terrain == null)
                terrain = Terrain.activeTerrain;
            if (terrain != null && terrain.GetComponent<PurrGrass>() == null)
            {
                var grass = Undo.AddComponent<PurrGrass>(terrain.gameObject);
                Selection.activeObject = grass;
                return;
            }
            var go = CoreEditorUtils.CreateGameObject("PURR Grass", menuCommand.context);
            var created = go.AddComponent<PurrGrass>();
            created.terrain = terrain;
        }

        [MenuItem("GameObject/Rendering/PURR Grass Cutter", priority = CoreUtils.Priorities.gameObjectMenuPriority + 7)]
        static void CreateCutter(MenuCommand menuCommand)
        {
            var go = CoreEditorUtils.CreateGameObject("Grass Cutter", menuCommand.context);
            go.AddComponent<PurrGrassCutter>();
        }

        [MenuItem("GameObject/Rendering/PURR Grass Interactor", priority = CoreUtils.Priorities.gameObjectMenuPriority + 8)]
        static void CreateInteractor(MenuCommand menuCommand)
        {
            var go = CoreEditorUtils.CreateGameObject("Grass Interactor", menuCommand.context);
            go.AddComponent<PurrGrassInteractor>();
        }
    }
}
