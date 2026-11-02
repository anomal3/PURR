using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    /// <summary>PURR Custom Pass: the volume's inspector - mode, injection point, priority and the list of passes (add by type).</summary>
    [CustomEditor(typeof(PurrCustomPassVolume))]
    sealed class PurrCustomPassVolumeEditor : Editor
    {
        static readonly string[] k_HeaderFields = { "m_Name", "enabled", "passFoldout", "filterFoldout", "rendererFoldout" };

        SerializedProperty m_IsGlobal, m_FadeRadius, m_Priority, m_InjectionPoint, m_UseTargetCamera, m_TargetCamera, m_CustomPasses;

        void OnEnable()
        {
            m_IsGlobal = serializedObject.FindProperty("m_IsGlobal");
            m_FadeRadius = serializedObject.FindProperty("fadeRadius");
            m_Priority = serializedObject.FindProperty("priority");
            m_InjectionPoint = serializedObject.FindProperty("injectionPoint");
            m_UseTargetCamera = serializedObject.FindProperty("useTargetCamera");
            m_TargetCamera = serializedObject.FindProperty("m_TargetCamera");
            m_CustomPasses = serializedObject.FindProperty("customPasses");
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.PropertyField(m_UseTargetCamera, new GUIContent("Target Camera Mode", "Run for one camera only (any render type), ignoring the mode and the Volume Mask."));
            if (m_UseTargetCamera.boolValue)
                EditorGUILayout.PropertyField(m_TargetCamera, new GUIContent("Target Camera"));
            else
            {
                EditorGUILayout.PropertyField(m_IsGlobal, new GUIContent("Global", "Every base camera (filtered by its Volume Mask); off: the cameras inside this GameObject's colliders."));
                if (!m_IsGlobal.boolValue)
                {
                    EditorGUILayout.PropertyField(m_FadeRadius);
                    var volume = (PurrCustomPassVolume)target;
                    if (!volume.TryGetComponent<Collider>(out _))
                        EditorGUILayout.HelpBox("A local volume needs a collider (convex) on its GameObject.", MessageType.Warning);
                }
            }
            EditorGUILayout.PropertyField(m_InjectionPoint);
            EditorGUILayout.PropertyField(m_Priority, new GUIContent("Priority", "Volumes at the same injection point: a higher priority runs first."));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Custom Passes", EditorStyles.boldLabel);
            for (int i = 0; i < m_CustomPasses.arraySize; i++)
            {
                if (DrawPass(i))
                    break; // the list changed
            }

            if (GUILayout.Button("Add Custom Pass"))
                ShowAddMenu();

            serializedObject.ApplyModifiedProperties();
        }

        bool DrawPass(int index)
        {
            var element = m_CustomPasses.GetArrayElementAtIndex(index);
            var pass = element.managedReferenceValue as PurrCustomPass;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (pass == null)
                        EditorGUILayout.LabelField("Missing pass (its type was removed or renamed)");
                    else
                    {
                        var foldout = element.FindPropertyRelative("passFoldout");
                        var enabled = element.FindPropertyRelative("enabled");
                        var name = element.FindPropertyRelative("m_Name");
                        foldout.boolValue = EditorGUILayout.Toggle(foldout.boolValue, EditorStyles.foldout, GUILayout.Width(14));
                        enabled.boolValue = EditorGUILayout.Toggle(enabled.boolValue, GUILayout.Width(16));
                        name.stringValue = EditorGUILayout.TextField(name.stringValue);
                        GUILayout.Label(ObjectNames.NicifyVariableName(pass.GetType().Name), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                    }
                    using (new EditorGUI.DisabledScope(index == 0))
                        if (GUILayout.Button("▲", EditorStyles.miniButtonLeft, GUILayout.Width(22)))
                        {
                            m_CustomPasses.MoveArrayElement(index, index - 1);
                            return true;
                        }
                    using (new EditorGUI.DisabledScope(index == m_CustomPasses.arraySize - 1))
                        if (GUILayout.Button("▼", EditorStyles.miniButtonMid, GUILayout.Width(22)))
                        {
                            m_CustomPasses.MoveArrayElement(index, index + 1);
                            return true;
                        }
                    if (GUILayout.Button("-", EditorStyles.miniButtonRight, GUILayout.Width(22)))
                    {
                        m_CustomPasses.DeleteArrayElementAtIndex(index);
                        return true;
                    }
                }

                if (pass != null && element.FindPropertyRelative("passFoldout").boolValue)
                {
                    EditorGUI.indentLevel++;
                    var it = element.Copy();
                    var end = element.GetEndProperty();
                    bool enterChildren = true;
                    while (it.NextVisible(enterChildren) && !SerializedProperty.EqualContents(it, end))
                    {
                        enterChildren = false;
                        if (Array.IndexOf(k_HeaderFields, it.name) >= 0)
                            continue;
                        EditorGUILayout.PropertyField(it, true);
                    }
                    EditorGUI.indentLevel--;
                }
            }
            return false;
        }

        void ShowAddMenu()
        {
            var menu = new GenericMenu();
            var types = TypeCache.GetTypesDerivedFrom<PurrCustomPass>()
                .Where(t => !t.IsAbstract && !t.IsGenericType && t.GetConstructor(Type.EmptyTypes) != null)
                .OrderBy(t => t.Name);
            foreach (var type in types)
            {
                var passType = type;
                menu.AddItem(new GUIContent(ObjectNames.NicifyVariableName(passType.Name)), false, () =>
                {
                    serializedObject.Update();
                    int index = m_CustomPasses.arraySize;
                    m_CustomPasses.arraySize++;
                    var pass = (PurrCustomPass)Activator.CreateInstance(passType);
                    pass.name = ObjectNames.NicifyVariableName(passType.Name);
                    m_CustomPasses.GetArrayElementAtIndex(index).managedReferenceValue = pass;
                    serializedObject.ApplyModifiedProperties();
                });
            }
            if (menu.GetItemCount() == 0)
                menu.AddDisabledItem(new GUIContent("No PurrCustomPass types"));
            menu.ShowAsContext();
        }

        [MenuItem("GameObject/Rendering/PURR Custom Pass Volume", priority = CoreUtils.Priorities.gameObjectMenuPriority + 10)]
        static void CreateVolume(MenuCommand menuCommand)
        {
            var go = CoreEditorUtils.CreateGameObject("Custom Pass Volume", menuCommand.context);
            go.AddComponent<PurrCustomPassVolume>();
        }
    }
}
