using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityEditor.Rendering.Universal.ShaderGUI
{
    /// <summary>
    /// The material inspector of PURR/Lit, laid out like HDRP's Lit: Surface Options, Surface Inputs (Base Map, Metallic and
    /// Smoothness or the Mask Map's remapping, Normal Map), Detail Inputs, Emission Inputs, Advanced Options.
    /// <see cref="SetupMaterial"/> derives keywords, render states and the queue from the properties (also for materials
    /// converted from HDRP or URP, <see cref="PurrMaterialConverter"/>).
    /// </summary>
    public class PurrLitShaderGUI : UnityEditor.ShaderGUI
    {
        static readonly GUIContent k_SurfaceOptions = new GUIContent("Surface Options");
        static readonly GUIContent k_SurfaceInputs = new GUIContent("Surface Inputs");
        static readonly GUIContent k_DetailInputs = new GUIContent("Detail Inputs");
        static readonly GUIContent k_EmissionInputs = new GUIContent("Emission Inputs");
        static readonly GUIContent k_Advanced = new GUIContent("Advanced Options");
        static readonly string[] k_SurfaceTypes = { "Opaque", "Transparent" };
        static readonly string[] k_BlendModes = { "Alpha", "Additive", "Premultiply" };
        static readonly int[] k_BlendModeValues = { 0, 1, 4 }; // HDRP's BlendMode values

        static bool s_SurfaceOptions = true, s_SurfaceInputs = true, s_DetailInputs = true, s_EmissionInputs = true, s_Advanced;

        public override void OnGUI(MaterialEditor editor, MaterialProperty[] props)
        {
            MaterialProperty P(string name) => FindProperty(name, props, false);
            var materials = Array.ConvertAll(editor.targets, t => (Material)t);

            EditorGUI.BeginChangeCheck();

            s_SurfaceOptions = CoreEditorUtils.DrawHeaderFoldout(k_SurfaceOptions, s_SurfaceOptions);
            if (s_SurfaceOptions)
            {
                ++EditorGUI.indentLevel;
                var surface = P("_SurfaceType");
                PopupFloat(surface, "Surface Type", k_SurfaceTypes, new[] { 0, 1 });
                if (surface.floatValue > 0.5f)
                {
                    ++EditorGUI.indentLevel;
                    PopupFloat(P("_BlendMode"), "Blending Mode", k_BlendModes, k_BlendModeValues);
                    editor.ShaderProperty(P("_TransparentZWrite"), "Depth Write");
                    var receives = P("_ReceivesSSRTransparent");
                    if (receives != null)
                        editor.ShaderProperty(receives, new GUIContent("Receive Reflections", "PURR Reflections trace this surface's reflection (glass; the frontmost layer of such surfaces, which depth of field then sees)"));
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
                var doubleSided = P("_DoubleSidedEnable");
                editor.ShaderProperty(doubleSided, "Double-Sided");
                if (doubleSided.floatValue > 0.5f)
                {
                    ++EditorGUI.indentLevel;
                    editor.ShaderProperty(P("_DoubleSidedNormalMode"), "Normal Mode");
                    --EditorGUI.indentLevel;
                }
                editor.ShaderProperty(P("_ReceiveShadows"), "Receive Shadows");
                --EditorGUI.indentLevel;
            }

            s_SurfaceInputs = CoreEditorUtils.DrawHeaderFoldout(k_SurfaceInputs, s_SurfaceInputs);
            if (s_SurfaceInputs)
            {
                ++EditorGUI.indentLevel;
                editor.TexturePropertySingleLine(new GUIContent("Base Map", "Albedo (RGB) and opacity (A)"), P("_BaseColorMap"), P("_BaseColor"));
                var mask = P("_MaskMap");
                bool hasMask = mask.textureValue != null;
                if (hasMask)
                {
                    MinMax(P("_MetallicRemapMin"), P("_MetallicRemapMax"), "Metallic Remapping");
                    MinMax(P("_SmoothnessRemapMin"), P("_SmoothnessRemapMax"), "Smoothness Remapping");
                    MinMax(P("_AORemapMin"), P("_AORemapMax"), "Ambient Occlusion Remapping");
                }
                else
                {
                    editor.ShaderProperty(P("_Metallic"), "Metallic");
                    editor.ShaderProperty(P("_Smoothness"), "Smoothness");
                }
                editor.TexturePropertySingleLine(new GUIContent("Mask Map", "Metallic (R), Ambient Occlusion (G), Detail Mask (B), Smoothness (A)"), mask);
                var normal = P("_NormalMap");
                editor.TexturePropertySingleLine(new GUIContent("Normal Map", "Tangent space normal map"), normal, normal.textureValue != null ? P("_NormalScale") : null);
                editor.TextureScaleOffsetProperty(P("_BaseColorMap"));
                --EditorGUI.indentLevel;
            }

            s_DetailInputs = CoreEditorUtils.DrawHeaderFoldout(k_DetailInputs, s_DetailInputs);
            if (s_DetailInputs)
            {
                ++EditorGUI.indentLevel;
                var detail = P("_DetailMap");
                editor.TexturePropertySingleLine(new GUIContent("Detail Map", "Albedo (R, 0.5 neutral), Normal Y (G), Smoothness (B), Normal X (A); masked by the Mask Map's blue channel"), detail);
                if (detail.textureValue != null)
                {
                    editor.ShaderProperty(P("_LinkDetailsWithBase"), "Lock to Base Tiling/Offset");
                    editor.TextureScaleOffsetProperty(detail);
                    editor.ShaderProperty(P("_DetailAlbedoScale"), "Detail Albedo Scale");
                    editor.ShaderProperty(P("_DetailNormalScale"), "Detail Normal Scale");
                    editor.ShaderProperty(P("_DetailSmoothnessScale"), "Detail Smoothness Scale");
                }
                --EditorGUI.indentLevel;
            }

            s_EmissionInputs = CoreEditorUtils.DrawHeaderFoldout(k_EmissionInputs, s_EmissionInputs);
            if (s_EmissionInputs)
            {
                ++EditorGUI.indentLevel;
                editor.TexturePropertyWithHDRColor(new GUIContent("Emissive Color", "HDR color x intensity (nits with PURR's exposure), times the map"), P("_EmissiveColorMap"), P("_EmissiveColor"), false);
                editor.ShaderProperty(P("_AlbedoAffectEmissive"), "Albedo Affects Emission");
                editor.ShaderProperty(P("_EmissiveExposureWeight"), new GUIContent("Exposure Weight", "1: exposed like the lights (physical intensity), 0: the color as is on screen"));
                editor.LightmapEmissionFlagsProperty(MaterialEditor.kMiniTextureFieldLabelIndentLevel, true);
                --EditorGUI.indentLevel;
            }

            s_Advanced = CoreEditorUtils.DrawHeaderFoldout(k_Advanced, s_Advanced);
            if (s_Advanced)
            {
                ++EditorGUI.indentLevel;
                editor.EnableInstancingField();
                editor.ShaderProperty(P("_QueueOffset"), "Sorting Priority");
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
            // from URP's Lit: its properties under HDRP's names; from HDRP's Lit nothing to rename
            if (oldShader != null && oldShader.name.StartsWith("Universal Render Pipeline/"))
                PurrMaterialConverter.CopyFromUniversalLit(material, material);
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            SetupMaterial(material);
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

        /// <summary>Keywords, render states, render queue and GI flags of a PURR/Lit material from its properties.</summary>
        public static void SetupMaterial(Material m)
        {
            if (m == null)
                return;
            float F(string name, float fallback = 0f) => m.HasProperty(name) ? m.GetFloat(name) : fallback;
            Texture T(string name) => m.HasProperty(name) ? m.GetTexture(name) : null;

            // HDRP's keywords carried over with the material, and URP Lit's: only ours stay
            foreach (var k in m.shaderKeywords)
                m.DisableKeyword(k);

            CoreUtils.SetKeyword(m, "_NORMALMAP", T("_NormalMap") != null);
            CoreUtils.SetKeyword(m, "_MASKMAP", T("_MaskMap") != null);
            CoreUtils.SetKeyword(m, "_DETAIL_MAP", T("_DetailMap") != null);
            CoreUtils.SetKeyword(m, "_EMISSIVE_COLOR_MAP", T("_EmissiveColorMap") != null);

            bool transparent = F("_SurfaceType") > 0.5f;
            bool alphaTest = F("_AlphaCutoffEnable") > 0.5f;
            bool doubleSided = F("_DoubleSidedEnable") > 0.5f;
            CoreUtils.SetKeyword(m, "_SURFACE_TYPE_TRANSPARENT", transparent);
            CoreUtils.SetKeyword(m, "_ALPHATEST_ON", alphaTest);
            CoreUtils.SetKeyword(m, "_DOUBLESIDED_ON", doubleSided);
            CoreUtils.SetKeyword(m, "_RECEIVE_SHADOWS_OFF", F("_ReceiveShadows", 1f) < 0.5f);

            // HDRP's double-sided normal modes: flip, mirror, none
            int normalMode = Mathf.RoundToInt(F("_DoubleSidedNormalMode", 1f));
            m.SetVector("_DoubleSidedConstants", normalMode == 0 ? new Vector4(-1f, -1f, -1f, 0f) : normalMode == 1 ? new Vector4(1f, 1f, -1f, 0f) : new Vector4(1f, 1f, 1f, 0f));
            m.SetFloat("_CullMode", doubleSided ? (float)CullMode.Off : (float)CullMode.Back);

            int queueOffset = Mathf.RoundToInt(F("_QueueOffset"));
            if (transparent)
            {
                // HDRP's "preserve specular lighting": the diffuse part fades with alpha, reflections stay (premultiplied)
                int blend = Mathf.RoundToInt(F("_BlendMode"));
                m.SetFloat("_SrcBlend", (float)BlendMode.One);
                m.SetFloat("_DstBlend", blend == 1 ? (float)BlendMode.One : (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
                m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", F("_TransparentZWrite") > 0.5f ? 1f : 0f);
                CoreUtils.SetKeyword(m, "_ALPHAPREMULTIPLY_ON", true);
                m.SetOverrideTag("RenderType", "Transparent");
                m.renderQueue = (int)RenderQueue.Transparent + queueOffset;
                m.SetShaderPassEnabled("DepthOnly", false);
                m.SetShaderPassEnabled("MotionVectors", false);
                m.SetShaderPassEnabled("PurrTransparentReflections", F("_ReceivesSSRTransparent") > 0.5f);
            }
            else
            {
                m.SetFloat("_SrcBlend", (float)BlendMode.One);
                m.SetFloat("_DstBlend", (float)BlendMode.Zero);
                m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
                m.SetFloat("_DstBlendAlpha", (float)BlendMode.Zero);
                m.SetFloat("_ZWrite", 1f);
                m.SetOverrideTag("RenderType", alphaTest ? "TransparentCutout" : "Opaque");
                m.renderQueue = (alphaTest ? (int)RenderQueue.AlphaTest : (int)RenderQueue.Geometry) + queueOffset;
                m.SetShaderPassEnabled("DepthOnly", true);
                m.SetShaderPassEnabled("MotionVectors", true);
                m.SetShaderPassEnabled("PurrTransparentReflections", false);
            }

            // emission for the lightmapper
            var emissive = m.HasProperty("_EmissiveColor") ? m.GetColor("_EmissiveColor") : Color.black;
            bool emits = emissive.maxColorComponent > 0f;
            var flags = m.globalIlluminationFlags;
            if (!emits)
                flags |= MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            else
                flags &= ~MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            m.globalIlluminationFlags = flags;
        }
    }
}
