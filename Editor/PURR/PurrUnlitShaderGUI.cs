using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal.ShaderGUI
{
    /// <summary>
    /// The material inspector of PURR/Unlit, laid out like HDRP's UnlitGUI: Surface Options, Surface Inputs, Emission
    /// Inputs, Distortion (HDRP's DistortionUIBlock, transparent materials only), Advanced Options.
    /// <see cref="SetupMaterial"/> derives keywords, render states, the queue and the passes from the properties - also
    /// for materials converted from HDRP/Unlit (<see cref="PurrMaterialConverter"/>) and set up by scripts (HDRP's
    /// HDMaterial.ValidateMaterial).
    /// </summary>
    public class PurrUnlitShaderGUI : UnityEditor.ShaderGUI
    {
        public const string ShaderName = "PURR/Unlit";

        static readonly GUIContent k_SurfaceOptions = new GUIContent("Surface Options");
        static readonly GUIContent k_SurfaceInputs = new GUIContent("Surface Inputs");
        static readonly GUIContent k_EmissionInputs = new GUIContent("Emission Inputs");
        static readonly GUIContent k_Distortion = new GUIContent("Distortion");
        static readonly GUIContent k_Advanced = new GUIContent("Advanced Options");
        static readonly string[] k_SurfaceTypes = { "Opaque", "Transparent" };
        static readonly string[] k_BlendModes = { "Alpha", "Additive", "Premultiply" };
        static readonly int[] k_BlendModeValues = { 0, 1, 4 }; // HDRP's BlendMode values
        static readonly string[] k_DistortionBlendModes = { "Add", "Multiply", "Replace" };

        static bool s_SurfaceOptions = true, s_SurfaceInputs = true, s_EmissionInputs = true, s_Distortion = true, s_Advanced;

        public override void OnGUI(MaterialEditor editor, MaterialProperty[] props)
        {
            MaterialProperty P(string name) => FindProperty(name, props, false);
            var materials = Array.ConvertAll(editor.targets, t => (Material)t);

            EditorGUI.BeginChangeCheck();

            s_SurfaceOptions = CoreEditorUtils.DrawHeaderFoldout(k_SurfaceOptions, s_SurfaceOptions);
            var surface = P("_SurfaceType");
            if (s_SurfaceOptions)
            {
                ++EditorGUI.indentLevel;
                PopupFloat(surface, "Surface Type", k_SurfaceTypes, new[] { 0, 1 });
                if (surface.floatValue > 0.5f)
                {
                    ++EditorGUI.indentLevel;
                    PopupFloat(P("_BlendMode"), "Blending Mode", k_BlendModes, k_BlendModeValues);
                    editor.ShaderProperty(P("_TransparentZWrite"), "Depth Write");
                    editor.ShaderProperty(P("_EnableFogOnTransparent"), new GUIContent("Receive Fog", "URP's fog on the transparent surface (opaque ones always)"));
                    --EditorGUI.indentLevel;
                }
                var clip = P("_AlphaCutoffEnable");
                editor.ShaderProperty(clip, "Alpha Clipping");
                if (clip.floatValue > 0.5f)
                {
                    ++EditorGUI.indentLevel;
                    editor.ShaderProperty(P("_AlphaCutoff"), "Threshold");
                    --EditorGUI.indentLevel;
                }
                editor.ShaderProperty(P("_DoubleSidedEnable"), "Double-Sided");
                --EditorGUI.indentLevel;
            }

            s_SurfaceInputs = CoreEditorUtils.DrawHeaderFoldout(k_SurfaceInputs, s_SurfaceInputs);
            if (s_SurfaceInputs)
            {
                ++EditorGUI.indentLevel;
                editor.TexturePropertySingleLine(new GUIContent("Color", "Color (RGB) and opacity (A)"), P("_UnlitColorMap"), P("_UnlitColor"));
                editor.TextureScaleOffsetProperty(P("_UnlitColorMap"));
                --EditorGUI.indentLevel;
            }

            s_EmissionInputs = CoreEditorUtils.DrawHeaderFoldout(k_EmissionInputs, s_EmissionInputs);
            if (s_EmissionInputs)
            {
                ++EditorGUI.indentLevel;
                editor.TexturePropertyWithHDRColor(new GUIContent("Emissive Color", "HDR color x intensity (nits with PURR's exposure), times the map"), P("_EmissiveColorMap"), P("_EmissiveColor"), false);
                editor.ShaderProperty(P("_EmissiveExposureWeight"), new GUIContent("Exposure Weight", "1: exposed like the lights (physical intensity), 0: the color as is on screen"));
                --EditorGUI.indentLevel;
            }

            // HDRP's DistortionUIBlock: transparent materials only
            if (surface.floatValue > 0.5f)
            {
                s_Distortion = CoreEditorUtils.DrawHeaderFoldout(k_Distortion, s_Distortion);
                if (s_Distortion)
                {
                    ++EditorGUI.indentLevel;
                    var enable = P("_DistortionEnable");
                    editor.ShaderProperty(enable, new GUIContent("Distortion", "The surface shifts what is behind it on screen by its vector map (PURR Distortion render feature)"));
                    if (enable.floatValue > 0.5f)
                    {
                        PopupFloat(P("_DistortionBlendMode"), "Distortion Blend Mode", k_DistortionBlendModes, new[] { 0, 1, 2 });
                        editor.ShaderProperty(P("_DistortionOnly"), new GUIContent("Distortion Only", "Only the distortion: the surface itself is not drawn"));
                        editor.ShaderProperty(P("_DistortionDepthTest"), new GUIContent("Distortion Depth Test", "Hidden behind opaque objects"));
                        var map = P("_DistortionVectorMap");
                        editor.TexturePropertySingleLine(new GUIContent("Distortion Vector Map", "Screen offset (RG, remapped by Vector Scale and Bias) and blur (B)"), map);
                        editor.TextureScaleOffsetProperty(map);
                        editor.ShaderProperty(P("_DistortionVectorScale"), new GUIContent("Vector Scale", "RG x scale + bias (2, -1: 0..1 to -1..1)"));
                        editor.ShaderProperty(P("_DistortionVectorBias"), new GUIContent("Vector Bias"));
                        editor.ShaderProperty(P("_DistortionScale"), new GUIContent("Intensity", "The offset in pixels for a vector of 1 (HDRP's Distortion Scale)"));
                        editor.ShaderProperty(P("_DistortionBlurScale"), new GUIContent("Blur Intensity", "B x this, 0..1: which mip of the colour behind is fetched"));
                        MinMax(P("_DistortionBlurRemapMin"), P("_DistortionBlurRemapMax"), "Blur Remapping");
                        editor.ShaderProperty(P("_DistortionVertexColor"), new GUIContent("Vertex Color Alpha (PURR)", "The vertex colour's alpha weighs the offset and the blur: particles fade their distortion with their colour over lifetime (not in HDRP)"));
                    }
                    --EditorGUI.indentLevel;
                }
            }

            s_Advanced = CoreEditorUtils.DrawHeaderFoldout(k_Advanced, s_Advanced);
            if (s_Advanced)
            {
                ++EditorGUI.indentLevel;
                editor.EnableInstancingField();
                editor.ShaderProperty(P("_TransparentSortPriority"), "Sorting Priority");
                editor.DoubleSidedGIField();
                --EditorGUI.indentLevel;
            }

            if (EditorGUI.EndChangeCheck())
                foreach (var m in materials)
                    SetupMaterial(m);
        }

        public override void ValidateMaterial(Material material) => SetupMaterial(material);

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            // from URP's Unlit: its properties under HDRP's names; from HDRP's Unlit nothing to rename
            if (oldShader != null && oldShader.name == "Universal Render Pipeline/Unlit")
                CopyFromUniversalUnlit(material);
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            SetupMaterial(material);
        }

        // URP Unlit's saved properties (still in the material after the switch) under HDRP's names
        static void CopyFromUniversalUnlit(Material m)
        {
            var so = new SerializedObject(m);
            foreach (SerializedProperty p in so.FindProperty("m_SavedProperties.m_TexEnvs"))
                if (p.FindPropertyRelative("first").stringValue == "_BaseMap" && m.HasProperty("_UnlitColorMap"))
                {
                    m.SetTexture("_UnlitColorMap", p.FindPropertyRelative("second.m_Texture").objectReferenceValue as Texture);
                    m.SetTextureScale("_UnlitColorMap", p.FindPropertyRelative("second.m_Scale").vector2Value);
                    m.SetTextureOffset("_UnlitColorMap", p.FindPropertyRelative("second.m_Offset").vector2Value);
                }
            foreach (SerializedProperty p in so.FindProperty("m_SavedProperties.m_Colors"))
                if (p.FindPropertyRelative("first").stringValue == "_BaseColor")
                    m.SetColor("_UnlitColor", p.FindPropertyRelative("second").colorValue);
            foreach (SerializedProperty p in so.FindProperty("m_SavedProperties.m_Floats"))
            {
                string name = p.FindPropertyRelative("first").stringValue;
                float v = p.FindPropertyRelative("second").floatValue;
                switch (name)
                {
                    case "_Cutoff": m.SetFloat("_AlphaCutoff", v); break;
                    case "_AlphaClip": m.SetFloat("_AlphaCutoffEnable", v); break;
                    case "_Surface": m.SetFloat("_SurfaceType", v); break;
                    case "_Blend": m.SetFloat("_BlendMode", v == 2f ? 1f : v == 1f ? 4f : 0f); break; // URP: 0 alpha, 1 premultiply, 2 additive
                    case "_Cull": m.SetFloat("_DoubleSidedEnable", v == 0f ? 1f : 0f); break;
                    case "_QueueOffset": m.SetFloat("_TransparentSortPriority", v); break;
                }
            }
        }

        static void PopupFloat(MaterialProperty prop, string label, string[] names, int[] values)
        {
            if (prop == null)
                return;
            int current = Array.IndexOf(values, Mathf.RoundToInt(prop.floatValue));
            EditorGUI.showMixedValue = prop.hasMixedValue;
            EditorGUI.BeginChangeCheck();
            int picked = EditorGUILayout.Popup(label, Mathf.Max(0, current), names);
            if (EditorGUI.EndChangeCheck())
                prop.floatValue = values[picked];
            EditorGUI.showMixedValue = false;
        }

        static void MinMax(MaterialProperty min, MaterialProperty max, string label)
        {
            if (min == null || max == null)
                return;
            float a = min.floatValue, b = max.floatValue;
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.MinMaxSlider(label, ref a, ref b, 0f, 1f);
            if (EditorGUI.EndChangeCheck())
            {
                min.floatValue = a;
                max.floatValue = b;
            }
        }

        /// <summary>
        /// HDRP's distortion render states of a material with HDRP's distortion properties (BaseUnlitAPI.SetupBaseUnlitKeywords):
        /// the blend factors of _DistortionBlendMode (Add, Multiply, Replace) and _ZTestModeDistortion. PURR/Unlit and PURR/Lit.
        /// </summary>
        public static void SetupDistortionStates(Material m)
        {
            if (!m.HasProperty("_DistortionEnable") || !m.HasProperty("_DistortionBlendMode"))
                return;
            bool depthTest = !m.HasProperty("_DistortionDepthTest") || m.GetFloat("_DistortionDepthTest") > 0f;
            if (m.HasProperty("_ZTestModeDistortion"))
                m.SetFloat("_ZTestModeDistortion", (float)(depthTest ? CompareFunction.LessEqual : CompareFunction.Always));
            BlendMode src, dst, blurSrc, blurDst;
            switch (Mathf.RoundToInt(m.GetFloat("_DistortionBlendMode")))
            {
                default: // Add
                    src = BlendMode.One; dst = BlendMode.One;
                    blurSrc = BlendMode.One; blurDst = BlendMode.One;
                    break;
                case 1: // Multiply
                    src = BlendMode.DstColor; dst = BlendMode.Zero;
                    blurSrc = BlendMode.DstAlpha; blurDst = BlendMode.Zero;
                    break;
                case 2: // Replace
                    src = BlendMode.One; dst = BlendMode.Zero;
                    blurSrc = BlendMode.One; blurDst = BlendMode.Zero;
                    break;
            }
            m.SetFloat("_DistortionSrcBlend", (float)src);
            m.SetFloat("_DistortionDstBlend", (float)dst);
            m.SetFloat("_DistortionBlurSrcBlend", (float)blurSrc);
            m.SetFloat("_DistortionBlurDstBlend", (float)blurDst);
            m.SetFloat("_DistortionBlurBlendOp", (float)BlendOp.Add);
        }

        /// <summary>
        /// Keywords, render states, render queue, passes and GI flags of a PURR/Unlit material from its properties (HDRP's
        /// UnlitGUI / HDMaterial.ValidateMaterial): with Distortion on (transparent only) its DistortionVectors pass is
        /// enabled, with Distortion Only every other pass is off.
        /// </summary>
        public static void SetupMaterial(Material m)
        {
            if (m == null)
                return;
            float F(string name, float fallback = 0f) => m.HasProperty(name) ? m.GetFloat(name) : fallback;
            Texture T(string name) => m.HasProperty(name) ? m.GetTexture(name) : null;

            // HDRP's keywords carried over with the material: only ours stay
            foreach (var k in m.shaderKeywords)
                m.DisableKeyword(k);

            bool transparent = F("_SurfaceType") > 0.5f;
            bool alphaTest = F("_AlphaCutoffEnable") > 0.5f;
            bool doubleSided = F("_DoubleSidedEnable") > 0.5f;
            CoreUtils.SetKeyword(m, "_SURFACE_TYPE_TRANSPARENT", transparent);
            CoreUtils.SetKeyword(m, "_ALPHATEST_ON", alphaTest);
            CoreUtils.SetKeyword(m, "_EMISSIVE_COLOR_MAP", T("_EmissiveColorMap") != null);
            CoreUtils.SetKeyword(m, "_ENABLE_FOG_ON_TRANSPARENT", transparent && F("_EnableFogOnTransparent") > 0.5f);
            CoreUtils.SetKeyword(m, "_ADD_PRECOMPUTED_VELOCITY", F("_AddPrecomputedVelocity") > 0.5f);
            m.SetFloat("_CullMode", doubleSided ? (float)CullMode.Off : (float)CullMode.Back);

            int priority = Mathf.RoundToInt(F("_TransparentSortPriority"));
            if (transparent)
            {
                int blend = Mathf.RoundToInt(F("_BlendMode"));
                m.SetFloat("_SrcBlend", (float)BlendMode.One);
                m.SetFloat("_DstBlend", blend == 1 ? (float)BlendMode.One : (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_AlphaSrcBlend", (float)BlendMode.One);
                m.SetFloat("_AlphaDstBlend", blend == 1 ? (float)BlendMode.One : (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", F("_TransparentZWrite") > 0.5f ? 1f : 0f);
                m.SetOverrideTag("RenderType", "Transparent");
                m.renderQueue = (int)RenderQueue.Transparent + priority;
            }
            else
            {
                m.SetFloat("_SrcBlend", (float)BlendMode.One);
                m.SetFloat("_DstBlend", (float)BlendMode.Zero);
                m.SetFloat("_AlphaSrcBlend", (float)BlendMode.One);
                m.SetFloat("_AlphaDstBlend", (float)BlendMode.Zero);
                m.SetFloat("_ZWrite", 1f);
                m.SetOverrideTag("RenderType", alphaTest ? "TransparentCutout" : "Opaque");
                m.renderQueue = alphaTest ? (int)RenderQueue.AlphaTest : (int)RenderQueue.Geometry;
            }

            // HDRP's distortion (BaseUnlitAPI.SetupBaseUnlitPass): transparent only; Distortion Only turns the rest off
            SetupDistortionStates(m);
            bool distortion = transparent && F("_DistortionEnable") > 0.5f;
            bool enablePass = !(distortion && F("_DistortionOnly") > 0.5f);
            m.SetShaderPassEnabled("UniversalForwardOnly", enablePass);
            m.SetShaderPassEnabled("DepthOnly", enablePass && !transparent);
            m.SetShaderPassEnabled("DepthNormalsOnly", enablePass && !transparent);
            m.SetShaderPassEnabled("MotionVectors", enablePass && !transparent && PurrLitShaderGUI.NeedsMotionVectorPass(m));
            m.SetShaderPassEnabled("ShadowCaster", enablePass);
            m.SetShaderPassEnabled("Meta", enablePass);
            m.SetShaderPassEnabled("DistortionVectors", distortion);

            // HDRP's GI hack: the lightmapper reads _MainTex, _Color and _Cutoff
            if (m.HasProperty("_MainTex") && m.HasProperty("_UnlitColorMap"))
            {
                m.SetTexture("_MainTex", T("_UnlitColorMap"));
                m.SetTextureScale("_MainTex", m.GetTextureScale("_UnlitColorMap"));
                m.SetTextureOffset("_MainTex", m.GetTextureOffset("_UnlitColorMap"));
            }
            if (m.HasProperty("_Color") && m.HasProperty("_UnlitColor"))
                m.SetColor("_Color", m.GetColor("_UnlitColor"));
            if (m.HasProperty("_Cutoff"))
                m.SetFloat("_Cutoff", F("_AlphaCutoff", 0.5f));

            // emission for the lightmapper
            var emissive = m.HasProperty("_EmissiveColor") ? m.GetColor("_EmissiveColor") : Color.black;
            var flags = m.globalIlluminationFlags;
            if (emissive.maxColorComponent > 0f)
                flags &= ~MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            else
                flags |= MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            m.globalIlluminationFlags = flags;
        }
    }
}
