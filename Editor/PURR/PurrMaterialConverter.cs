using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace UnityEditor.Rendering.Universal.ShaderGUI
{
    /// <summary>
    /// Materials to PURR/Lit: HDRP's Lit (also when HDRP is not in the project and the material's shader is missing - the
    /// material file still names HDRP Lit's shader and keeps all its properties) switches over as it is, the property names
    /// are the same; URP's Lit has its properties copied to HDRP's names (a metallic / smoothness map becomes the Mask Map's
    /// remap ranges only when there is no map: URP packs smoothness into the metallic map's alpha, PURR/Lit into the Mask Map's).
    /// PURR: HDRP's Unlit (also with its shader missing) switches to PURR/Unlit as it is - the same property names, its
    /// distortion included (PurrUnlitShaderGUI.SetupMaterial).
    /// Tools > PURR > Convert Materials to PURR Lit (selection or project).
    /// </summary>
    public static class PurrMaterialConverter
    {
        public const string ShaderName = "PURR/Lit";
        // HDRP's LitTessellation keeps its tessellation: PURR/LitTessellation (the same properties and passes, with the hull and domain stages)
        public const string TessellationShaderName = "PURR/LitTessellation";

        // HDRP 17's Lit.shader and LitTessellation.shader (the GUIDs a material file refers to)
        const string k_HdrpLitGuid = "6e4ae4064600d784cac1e41a9e6f2e59";
        const string k_HdrpLitTessellationGuid = "756bac9090102564582875f4c7e30202";

        // PURR: HDRP 17's Unlit.shader
        const string k_HdrpUnlitGuid = "c4edd00ff2db5b24391a4fcb1762e459";

        enum Source { None, HdrpLit, UniversalLit, HdrpUnlit }

        static Source SourceOf(Material m)
        {
            if (m == null || m.shader == null)
                return Source.None;
            string name = m.shader.name;
            if (name == ShaderName || name == TessellationShaderName || name == PurrUnlitShaderGUI.ShaderName)
                return Source.None;
            if (name == "HDRP/Lit" || name == "HDRP/LitTessellation")
                return Source.HdrpLit;
            if (name == "Universal Render Pipeline/Lit" || name == "Universal Render Pipeline/Complex Lit")
                return Source.UniversalLit;
            if (name == "HDRP/Unlit")
                return Source.HdrpUnlit;
            if (name == "Hidden/InternalErrorShader")
            {
                string path = AssetDatabase.GetAssetPath(m);
                if (!string.IsNullOrEmpty(path) && path.EndsWith(".mat") && File.Exists(path))
                {
                    string text = File.ReadAllText(path);
                    int at = text.IndexOf("m_Shader:");
                    if (at >= 0)
                    {
                        string line = text.Substring(at, Mathf.Min(120, text.Length - at));
                        if (line.Contains(k_HdrpLitGuid) || line.Contains(k_HdrpLitTessellationGuid))
                            return Source.HdrpLit;
                        if (line.Contains(k_HdrpUnlitGuid))
                            return Source.HdrpUnlit;
                    }
                }
            }
            return Source.None;
        }

        // the PURR shader a material becomes: HDRP's LitTessellation (by its name, or by the GUID its file refers to when HDRP
        // is not in the project) keeps its tessellation, everything else is PURR/Lit
        static string TargetShaderName(Material m)
        {
            if (m.shader != null && m.shader.name == "HDRP/LitTessellation")
                return TessellationShaderName;
            if (m.shader != null && m.shader.name == "Hidden/InternalErrorShader")
            {
                string path = AssetDatabase.GetAssetPath(m);
                if (!string.IsNullOrEmpty(path) && path.EndsWith(".mat") && File.Exists(path))
                {
                    string text = File.ReadAllText(path);
                    int at = text.IndexOf("m_Shader:");
                    if (at >= 0 && text.Substring(at, Mathf.Min(120, text.Length - at)).Contains(k_HdrpLitTessellationGuid))
                        return TessellationShaderName;
                }
            }
            return ShaderName;
        }

        /// <summary>URP Lit's properties of <paramref name="src"/> under HDRP's names on <paramref name="dst"/>.</summary>
        public static void CopyFromUniversalLit(Material src, Material dst)
        {
            // read everything first (src and dst can be the same material)
            var so = new SerializedObject(src);
            var texEnvs = new Dictionary<string, (Texture tex, Vector2 scale, Vector2 offset)>();
            foreach (SerializedProperty p in so.FindProperty("m_SavedProperties.m_TexEnvs"))
                texEnvs[p.FindPropertyRelative("first").stringValue] = (
                    p.FindPropertyRelative("second.m_Texture").objectReferenceValue as Texture,
                    p.FindPropertyRelative("second.m_Scale").vector2Value,
                    p.FindPropertyRelative("second.m_Offset").vector2Value);
            var floats = new Dictionary<string, float>();
            foreach (SerializedProperty p in so.FindProperty("m_SavedProperties.m_Floats"))
                floats[p.FindPropertyRelative("first").stringValue] = p.FindPropertyRelative("second").floatValue;
            var colors = new Dictionary<string, Color>();
            foreach (SerializedProperty p in so.FindProperty("m_SavedProperties.m_Colors"))
                colors[p.FindPropertyRelative("first").stringValue] = p.FindPropertyRelative("second").colorValue;

            void Tex(string from, string to)
            {
                if (!texEnvs.TryGetValue(from, out var t) || !dst.HasProperty(to))
                    return;
                dst.SetTexture(to, t.tex);
                dst.SetTextureScale(to, t.scale);
                dst.SetTextureOffset(to, t.offset);
            }
            void Float(string from, string to)
            {
                if (floats.TryGetValue(from, out var v) && dst.HasProperty(to))
                    dst.SetFloat(to, v);
            }
            void Col(string from, string to)
            {
                if (colors.TryGetValue(from, out var v) && dst.HasProperty(to))
                    dst.SetColor(to, v);
            }

            Tex("_BaseMap", "_BaseColorMap");
            Col("_BaseColor", "_BaseColor");
            Tex("_BumpMap", "_NormalMap");
            Float("_BumpScale", "_NormalScale");
            Tex("_EmissionMap", "_EmissiveColorMap");
            Col("_EmissionColor", "_EmissiveColor");
            Float("_Metallic", "_Metallic");
            Float("_Smoothness", "_Smoothness");
            Float("_Cutoff", "_AlphaCutoff");
            Float("_AlphaClip", "_AlphaCutoffEnable");
            Float("_Surface", "_SurfaceType");
            Float("_QueueOffset", "_QueueOffset");
            Float("_ReceiveShadows", "_ReceiveShadows");
            if (floats.TryGetValue("_Blend", out var blend))
                dst.SetFloat("_BlendMode", blend == 2f ? 1f : blend == 1f ? 4f : 0f); // URP: 0 alpha, 1 premultiply, 2 additive
            if (floats.TryGetValue("_Cull", out var cull))
                dst.SetFloat("_DoubleSidedEnable", cull == 0f ? 1f : 0f);
            // the emission: URP shows it at display brightness (no exposure)
            if (dst.HasProperty("_EmissiveExposureWeight"))
                dst.SetFloat("_EmissiveExposureWeight", 0f);
            // URP's metallic map (R metallic, A smoothness) is not a mask map: keep the scalar values
            if (texEnvs.TryGetValue("_MetallicGlossMap", out var mg) && mg.tex != null)
                Debug.Log($"PURR: {dst.name}: URP's metallic map is not converted (a Mask Map packs smoothness in A too, but AO in G) - {AssetDatabase.GetAssetPath(mg.tex)}");
        }

        /// <summary>Converts one material; false: not HDRP's or URP's Lit, nor HDRP's Unlit.</summary>
        public static bool Convert(Material m)
        {
            var source = SourceOf(m);
            if (source == Source.None)
                return false;
            if (source == Source.HdrpUnlit)
                return ConvertHdrpUnlit(m);
            string target = TargetShaderName(m);
            var shader = Shader.Find(target);
            if (shader == null)
            {
                Debug.LogError("PURR: shader " + target + " not found");
                return false;
            }
            Undo.RecordObject(m, "Convert to " + target);
            if (source == Source.UniversalLit)
            {
                var copy = new Material(m);
                m.shader = shader;
                CopyFromUniversalLit(copy, m);
                Object.DestroyImmediate(copy);
            }
            else
                m.shader = shader; // HDRP's saved properties are PURR/Lit's (and PURR/LitTessellation's)
            PurrLitShaderGUI.SetupMaterial(m);
            EditorUtility.SetDirty(m);
            return true;
        }

        // PURR: HDRP/Unlit to PURR/Unlit - HDRP's saved properties are PURR/Unlit's (colour, emission, surface options,
        // distortion); the keywords, states and passes from them
        static bool ConvertHdrpUnlit(Material m)
        {
            var shader = Shader.Find(PurrUnlitShaderGUI.ShaderName);
            if (shader == null)
            {
                Debug.LogError("PURR: shader PURR/Unlit not found");
                return false;
            }
            Undo.RecordObject(m, "Convert to PURR Unlit");
            int queue = m.renderQueue;
            m.shader = shader;
            // HDRP's transparent sort priority lives in the queue too: keep a custom one as the priority
            if (m.GetFloat("_SurfaceType") > 0.5f && m.GetFloat("_TransparentSortPriority") == 0f &&
                queue > (int)UnityEngine.Rendering.RenderQueue.GeometryLast && queue != (int)UnityEngine.Rendering.RenderQueue.Transparent &&
                Mathf.Abs(queue - (int)UnityEngine.Rendering.RenderQueue.Transparent) <= 100)
                m.SetFloat("_TransparentSortPriority", queue - (int)UnityEngine.Rendering.RenderQueue.Transparent);
            PurrUnlitShaderGUI.SetupMaterial(m);
            EditorUtility.SetDirty(m);
            return true;
        }

        static int ConvertAll(IEnumerable<Material> materials)
        {
            int n = 0;
            var list = materials.Where(x => x != null).Distinct().ToList();
            try
            {
                for (int i = 0; i < list.Count; ++i)
                {
                    if (i % 16 == 0)
                        EditorUtility.DisplayProgressBar("PURR", "Converting materials to PURR Lit", i / (float)list.Count);
                    if (Convert(list[i]))
                        n++;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"PURR: {n} of {list.Count} materials converted to PURR/Lit or PURR/Unlit");
            return n;
        }

        /// <summary>
        /// Turns the MotionVectors pass off in the project's PURR/Lit, PURR/LitTessellation and PURR/Unlit materials that do not
        /// need it (PurrLitShaderGUI.NeedsMotionVectorPass): materials set up before 17.6.58 have it on, and their static
        /// objects are drawn into the motion vectors every frame. Moving and skinned objects keep their motion vectors.
        /// Returns how many materials changed.
        /// </summary>
        [MenuItem("Tools/PURR/Motion Vectors Only for What Moves (existing materials)")]
        static void DisableStaticMotionVectorsMenu() => DisableStaticMotionVectors("Assets");

        public static int DisableStaticMotionVectors(params string[] folders)
        {
            int n = 0;
            foreach (string guid in AssetDatabase.FindAssets("t:Material", folders))
            {
                var m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
                if (m == null || m.shader == null || (m.hideFlags & HideFlags.NotEditable) != 0)
                    continue;
                string name = m.shader.name;
                if (name != ShaderName && name != TessellationShaderName && name != PurrUnlitShaderGUI.ShaderName)
                    continue;
                if (!m.GetShaderPassEnabled("MotionVectors") || PurrLitShaderGUI.NeedsMotionVectorPass(m))
                    continue;
                m.SetShaderPassEnabled("MotionVectors", false);
                EditorUtility.SetDirty(m);
                n++;
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"PURR: static objects of {n} materials no longer drawn into the motion vectors");
            return n;
        }

        [MenuItem("Tools/PURR/Convert Materials to PURR Lit/Selection")]
        static void ConvertSelection()
        {
            var mats = Selection.GetFiltered<Material>(SelectionMode.DeepAssets);
            ConvertAll(mats);
        }

        [MenuItem("Tools/PURR/Convert Materials to PURR Lit/Project")]
        public static int ConvertProject()
        {
            var mats = AssetDatabase.FindAssets("t:Material", new[] { "Assets" })
                .Select(g => AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g)));
            return ConvertAll(mats);
        }
    }
}
