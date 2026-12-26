using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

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
        static readonly GUIContent k_Displacement = new GUIContent("Height and Displacement");
        static readonly GUIContent k_Tessellation = new GUIContent("Tessellation Options");
        static readonly GUIContent k_EmissionInputs = new GUIContent("Emission Inputs");
        static readonly GUIContent k_Advanced = new GUIContent("Advanced Options");
        static readonly string[] k_NormalSpaces = { "Tangent Space", "Object Space" };
        static readonly string[] k_DisplacementModes = { "None", "Vertex", "Pixel" }; // PURR/Lit: no tessellation
        static readonly int[] k_DisplacementValues = { 0, 1, 2 };
        static readonly string[] k_DisplacementModesTessellation = { "None", "Pixel", "Tessellation" }; // PURR/LitTessellation
        static readonly int[] k_DisplacementValuesTessellation = { 0, 2, 3 };
        static readonly string[] k_HeightParametrizations = { "Min Max", "Amplitude" };
        static readonly string[] k_TessellationModes = { "None", "Phong" };
        static readonly string[] k_SurfaceTypes = { "Opaque", "Transparent" };
        static readonly string[] k_BlendModes = { "Alpha", "Additive", "Premultiply" };
        static readonly int[] k_BlendModeValues = { 0, 1, 4 }; // HDRP's BlendMode values
        static readonly string[] k_MaterialTypes = { "Standard", "Subsurface Scattering", "Translucent", "Fabric Cotton/Wool", "Fabric Silk", "Hair (Kajiya-Kay)", "Hair (Marschner)" };
        static readonly int[] k_MaterialTypeValues = { 1, 0, 5, 10, 11, 12, 13 }; // HDRP Lit's _MaterialID values; 10-12 PURR's (HDRP's Fabric / Hair shaders)

        static bool s_SurfaceOptions = true, s_SurfaceInputs = true, s_DetailInputs = true, s_Displacement = true, s_Tessellation = true, s_EmissionInputs = true, s_Advanced;
        static readonly GUIContent k_Distortion = new GUIContent("Distortion"); // PURR Distortion
        static bool s_Distortion = true;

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
                if (surface.floatValue < 0.5f)
                    PopupFloat(P("_MaterialID"), "Material Type", k_MaterialTypes, k_MaterialTypeValues);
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
                // HDRP's Normal Map Space: tangent space (scaled) or object space (the object's axes, no scale)
                var normalSpace = P("_NormalMapSpace");
                if (normalSpace != null)
                    PopupFloat(normalSpace, "Normal Map Space", k_NormalSpaces, new[] { 0, 1 });
                bool objectSpace = normalSpace != null && normalSpace.floatValue > 0.5f;
                var normal = P(objectSpace ? "_NormalMapOS" : "_NormalMap");
                editor.TexturePropertySingleLine(new GUIContent("Normal Map", objectSpace ? "Object space normal map: the normal in the object's axes (no scale)" : "Tangent space normal map"),
                    normal, !objectSpace && normal.textureValue != null ? P("_NormalScale") : null);
                editor.TextureScaleOffsetProperty(P("_BaseColorMap"));
                var materialId = P("_MaterialID");
                int id = materialId != null ? Mathf.RoundToInt(materialId.floatValue) : 1;
                if (id == 13)
                {
                    editor.ShaderProperty(P("_CuticleAngle"), new GUIContent("Cuticle Angle", "Tilt of the fibre's scales (degrees): shifts the primary and secondary highlights apart (HDRP: 3)"));
                    editor.ShaderProperty(P("_RadialSmoothness"), new GUIContent("Radial Smoothness", "Azimuthal smoothness: how saturated the colour of light through the fibres is"));
                    editor.ShaderProperty(P("_HairScatter"), new GUIContent("Multiple Scattering", "Light scattered between fibres (Karis' approximation) - also the ambient's share"));
                }
                if (id >= 10 && id <= 12)
                {
                    editor.ShaderProperty(P("_SpecularColor"), new GUIContent(id == 12 ? "Specular Color" : "Sheen / Specular Color", id == 10 ? "Tint of the fuzz (Charlie sheen; no Fresnel)" : id == 11 ? "Specular colour (F0) of the silk" : "Tint of the primary (white) lobe"));
                    if (id == 11)
                        editor.ShaderProperty(P("_Anisotropy"), new GUIContent("Anisotropy", "Stretch of the highlight along the tangent (+) or bitangent (-)"));
                    if (id == 12)
                    {
                        editor.ShaderProperty(P("_SpecularShift"), new GUIContent("Specular Shift", "Shift of the primary lobe along the strand"));
                        editor.ShaderProperty(P("_SecondarySpecularColor"), new GUIContent("Secondary Specular Color", "Tint of the secondary (coloured) lobe; also the environment's"));
                        editor.ShaderProperty(P("_SecondarySmoothness"), new GUIContent("Secondary Smoothness"));
                        editor.ShaderProperty(P("_SecondarySpecularShift"), new GUIContent("Secondary Specular Shift"));
                        editor.ShaderProperty(P("_TransmissionColor"), new GUIContent("Transmission Color", "Light through the hair from behind"));
                        editor.ShaderProperty(P("_RimTransmissionIntensity"), new GUIContent("Rim Transmission Intensity"));
                    }
                }
                if ((id == 0 || id == 5) && P("_SurfaceType").floatValue < 0.5f)
                {
                    DiffusionProfileField(materials, P("_DiffusionProfileAsset"), P("_DiffusionProfileHash"));
                    if (id == 0)
                    {
                        editor.TexturePropertySingleLine(new GUIContent("Subsurface Mask", "How much the diffuse lighting scatters (0: none) - the value x the map's red channel; scales the profile's radius"), P("_SubsurfaceMaskMap"), P("_SubsurfaceMask"));
                        editor.ShaderProperty(P("_TransmissionEnable"), new GUIContent("Transmission", "Light from behind passes through (thin parts: ears, fingers, leaves) by the profile's thickness range and tint"));
                    }
                    if (id == 5 || P("_TransmissionEnable").floatValue > 0.5f)
                    {
                        var thicknessMap = P("_ThicknessMap");
                        editor.TexturePropertySingleLine(new GUIContent("Thickness Map", "Thickness 0..1 (red; the profile's Thickness Remap maps it to mm) - without a map the value"), thicknessMap, thicknessMap.textureValue == null ? P("_Thickness") : null);
                        if (thicknessMap.textureValue != null)
                        {
                            var remap = P("_ThicknessRemap");
                            var v = remap.vectorValue;
                            EditorGUI.BeginChangeCheck();
                            EditorGUILayout.MinMaxSlider("Thickness Remapping", ref v.x, ref v.y, 0f, 1f);
                            if (EditorGUI.EndChangeCheck())
                                remap.vectorValue = v;
                        }
                    }
                }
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

            // HDRP's Height Map and displacement modes; the amplitudes and the offset are in centimetres (the material stores metres)
            s_Displacement = CoreEditorUtils.DrawHeaderFoldout(k_Displacement, s_Displacement);
            if (s_Displacement)
            {
                ++EditorGUI.indentLevel;
                var height = P("_HeightMap");
                editor.TexturePropertySingleLine(new GUIContent("Height Map", "Height (R): 1 the top, 0 the bottom. Vertex / Tessellation move the vertices along their normals, Pixel shades parallax occlusion"), height);
                var displacement = P("_DisplacementMode");
                bool tessellationShader = P("_TessellationFactor") != null;
                if (tessellationShader)
                    PopupFloat(displacement, "Displacement Mode", k_DisplacementModesTessellation, k_DisplacementValuesTessellation);
                else
                    PopupFloat(displacement, "Displacement Mode", k_DisplacementModes, k_DisplacementValues);
                int mode = displacement != null ? Mathf.RoundToInt(displacement.floatValue) : 0;
                if (height != null && height.textureValue != null && mode != 0)
                {
                    if (mode == 2)
                        editor.ShaderProperty(P("_HeightPoMAmplitude"), new GUIContent("Height Amplitude", "Parallax depth (cm)"));
                    else
                    {
                        var parametrization = P("_HeightMapParametrization");
                        PopupFloat(parametrization, "Heightmap Parametrization", k_HeightParametrizations, new[] { 0, 1 });
                        if (parametrization != null && Mathf.RoundToInt(parametrization.floatValue) == 0)
                        {
                            editor.ShaderProperty(P("_HeightMin"), new GUIContent("Heightmap Min (cm)", "The height at the map's 0"));
                            editor.ShaderProperty(P("_HeightMax"), new GUIContent("Heightmap Max (cm)", "The height at the map's 1"));
                        }
                        else
                        {
                            editor.ShaderProperty(P("_HeightTessAmplitude"), new GUIContent("Amplitude (cm)", "The height range around the centre"));
                            editor.ShaderProperty(P("_HeightTessCenter"), new GUIContent("Height Center", "The map's value at height 0"));
                        }
                        editor.ShaderProperty(P("_HeightOffset"), new GUIContent("Height Offset (cm)", "Added to the height"));
                    }
                    editor.ShaderProperty(P("_DisplacementLockObjectScale"), new GUIContent("Lock Object Scale", "The height grows with the object's scale (else it is the same in the world)"));
                    editor.ShaderProperty(P("_DisplacementLockTilingScale"), new GUIContent("Lock Tiling Scale", "The height is divided by the base map's tiling"));
                }
                --EditorGUI.indentLevel;
            }

            // PURR/LitTessellation only (HDRP's Tessellation Options)
            if (P("_TessellationFactor") != null)
            {
                s_Tessellation = CoreEditorUtils.DrawHeaderFoldout(k_Tessellation, s_Tessellation);
                if (s_Tessellation)
                {
                    ++EditorGUI.indentLevel;
                    var tessellationMode = P("_TessellationMode");
                    PopupFloat(tessellationMode, "Tessellation Mode", k_TessellationModes, new[] { 0, 1 });
                    editor.ShaderProperty(P("_TessellationFactor"), "Tessellation Factor");
                    editor.ShaderProperty(P("_TessellationFactorTriangleSize"), new GUIContent("Triangle Size", "Screen-space edge length in pixels for the full factor (0: off)"));
                    editor.ShaderProperty(P("_TessellationFactorMinDistance"), "Start Fading Distance");
                    editor.ShaderProperty(P("_TessellationFactorMaxDistance"), "End Fading Distance");
                    if (tessellationMode != null && Mathf.RoundToInt(tessellationMode.floatValue) == 1)
                        editor.ShaderProperty(P("_TessellationShapeFactor"), "Shape Factor");
                    editor.ShaderProperty(P("_TessellationBackFaceCullEpsilon"), new GUIContent("Back Face Epsilon", "Back faces culled from this (-1: off)"));
                    --EditorGUI.indentLevel;
                }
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

            // PURR Distortion: HDRP's DistortionUIBlock (transparent only)
            if (P("_SurfaceType").floatValue > 0.5f && P("_DistortionEnable") != null)
            {
                s_Distortion = CoreEditorUtils.DrawHeaderFoldout(k_Distortion, s_Distortion);
                if (s_Distortion)
                {
                    ++EditorGUI.indentLevel;
                    var enable = P("_DistortionEnable");
                    editor.ShaderProperty(enable, new GUIContent("Distortion", "The surface shifts what is behind it on screen by its vector map (PURR Distortion render feature)"));
                    if (enable.floatValue > 0.5f)
                    {
                        editor.ShaderProperty(P("_DistortionBlendMode"), "Distortion Blend Mode");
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
                        editor.ShaderProperty(P("_DistortionVertexColor"), new GUIContent("Vertex Color Alpha (PURR)", "The vertex colour's alpha weighs the offset and the blur (not in HDRP)"));
                    }
                    --EditorGUI.indentLevel;
                }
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

        // HDRP's diffusion profile field: the asset's GUID in _DiffusionProfileAsset (4 floats), its hash in _DiffusionProfileHash
        static void DiffusionProfileField(Material[] materials, MaterialProperty asset, MaterialProperty hash)
        {
            if (asset == null || hash == null)
                return;
            var current = AssetDatabase.LoadAssetAtPath<PurrDiffusionProfile>(AssetDatabase.GUIDToAssetPath(VectorToGuid(asset.vectorValue)));
            EditorGUI.showMixedValue = asset.hasMixedValue;
            EditorGUI.BeginChangeCheck();
            var picked = (PurrDiffusionProfile)EditorGUILayout.ObjectField(new GUIContent("Diffusion Profile", "How far light scatters under the surface (a PURR Diffusion Profile asset, listed in a PURR/Subsurface Scattering volume)"), current, typeof(PurrDiffusionProfile), false);
            EditorGUI.showMixedValue = false;
            if (EditorGUI.EndChangeCheck())
            {
                asset.vectorValue = picked != null ? GuidToVector(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(picked))) : Vector4.zero;
                hash.floatValue = picked != null ? picked.hashAsFloat : 0f;
            }
            else if (current != null && !hash.hasMixedValue && BitConverter.SingleToInt32Bits(hash.floatValue) != (int)current.hash)
                hash.floatValue = current.hashAsFloat; // the asset's hash changed (a duplicate got a new one)
        }

        static Vector4 GuidToVector(string guid)
        {
            if (string.IsNullOrEmpty(guid) || guid.Length != 32)
                return Vector4.zero;
            float F(int i) => BitConverter.Int32BitsToSingle((int)Convert.ToUInt32(guid.Substring(i * 8, 8), 16));
            return new Vector4(F(0), F(1), F(2), F(3));
        }

        static string VectorToGuid(Vector4 v)
        {
            string H(float f) => ((uint)BitConverter.SingleToInt32Bits(f)).ToString("x8");
            return H(v.x) + H(v.y) + H(v.z) + H(v.w);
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
        /// Whether a PURR/Lit or PURR/Unlit material's MotionVectors pass has to be on: only for a velocity the mesh carries
        /// (_AddPrecomputedVelocity) or a shader tagged AlwaysRenderMotionVectors, as URP's own materials
        /// (BaseShaderGUI.SetMaterialKeywords). Unity draws the pass of an object that moves or is skinned also when the
        /// material has it off; on, every static object is drawn into the motion vectors as well - a whole city drawn once more
        /// each frame for what the full-screen camera motion already gives.
        /// </summary>
        public static bool NeedsMotionVectorPass(Material m) =>
            m.HasProperty("_AddPrecomputedVelocity") && m.GetFloat("_AddPrecomputedVelocity") > 0.5f ||
            m.GetTag("AlwaysRenderMotionVectors", false, "false") == "true";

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

            // the normal map of its space (_NormalMapSpace: tangent or object space)
            bool objectSpaceNormals = F("_NormalMapSpace") > 0.5f;
            CoreUtils.SetKeyword(m, "_NORMALMAP", T(objectSpaceNormals ? "_NormalMapOS" : "_NormalMap") != null);
            CoreUtils.SetKeyword(m, "_MASKMAP", T("_MaskMap") != null);
            CoreUtils.SetKeyword(m, "_DETAIL_MAP", T("_DetailMap") != null);
            CoreUtils.SetKeyword(m, "_EMISSIVE_COLOR_MAP", T("_EmissiveColorMap") != null);

            // HDRP's height map and displacement: the keywords of the displacement mode (PURR/LitTessellation has its own
            // tessellation keywords and no vertex displacement); the amplitude in metres and the centre from the parametrization
            // (Pixel: the Pixel amplitude)
            bool hasHeight = T("_HeightMap") != null;
            bool tessellationShader = m.HasProperty("_TessellationFactor");
            int displacement = Mathf.RoundToInt(F("_DisplacementMode"));
            CoreUtils.SetKeyword(m, "_HEIGHTMAP", hasHeight);
            CoreUtils.SetKeyword(m, "_PIXEL_DISPLACEMENT", hasHeight && displacement == 2);
            if (tessellationShader)
            {
                CoreUtils.SetKeyword(m, "_TESSELLATION_DISPLACEMENT", hasHeight && displacement == 3);
                CoreUtils.SetKeyword(m, "_TESSELLATION_PHONG", Mathf.RoundToInt(F("_TessellationMode")) == 1);
            }
            else
                CoreUtils.SetKeyword(m, "_VERTEX_DISPLACEMENT", hasHeight && displacement == 1);

            float heightAmplitude, heightCenter;
            if (displacement == 2)
            {
                heightAmplitude = F("_HeightPoMAmplitude", 2f) * 0.01f;
                heightCenter = F("_HeightTessCenter", 0.5f);
            }
            else if (Mathf.RoundToInt(F("_HeightMapParametrization")) == 0)
            {
                float min = F("_HeightMin", -1f), max = F("_HeightMax", 1f), range = max - min;
                heightAmplitude = range * 0.01f;
                heightCenter = Mathf.Abs(range) > 1e-6f ? -min / range : 0.5f;
            }
            else
            {
                heightAmplitude = F("_HeightTessAmplitude", 2f) * 0.01f;
                heightCenter = F("_HeightTessCenter", 0.5f);
            }
            m.SetFloat("_HeightAmplitude", heightAmplitude);
            m.SetFloat("_HeightCenter", heightCenter);
            CoreUtils.SetKeyword(m, "_SUBSURFACE_MASK_MAP", T("_SubsurfaceMaskMap") != null);
            // HDRP's transmission: Subsurface Scattering with Transmission, or Translucent - opaque, with a diffusion profile
            int materialId = Mathf.RoundToInt(F("_MaterialID", 1f));
            bool transmission = F("_SurfaceType") < 0.5f && F("_DiffusionProfileHash") != 0f &&
                                ((materialId == 0 && F("_TransmissionEnable", 1f) > 0.5f) || materialId == 5);
            CoreUtils.SetKeyword(m, "_MATERIAL_FEATURE_TRANSMISSION", transmission);
            CoreUtils.SetKeyword(m, "_THICKNESSMAP", transmission && T("_ThicknessMap") != null);
            // PURR's fabric / hair material types (forward / Forward+; deferred lighting shades their GBuffer as Standard)
            CoreUtils.SetKeyword(m, "_PURR_FABRIC_COTTON", materialId == 10);
            CoreUtils.SetKeyword(m, "_PURR_FABRIC_SILK", materialId == 11);
            CoreUtils.SetKeyword(m, "_PURR_HAIR", materialId == 12);
            CoreUtils.SetKeyword(m, "_PURR_HAIR_MARSCHNER", materialId == 13);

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
                m.SetShaderPassEnabled("PurrSubsurface", false);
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
                m.SetShaderPassEnabled("MotionVectors", NeedsMotionVectorPass(m));
                m.SetShaderPassEnabled("PurrTransparentReflections", false);
                // HDRP's Material Type Subsurface Scattering (_MaterialID 0) with a diffusion profile
                m.SetShaderPassEnabled("PurrSubsurface", Mathf.RoundToInt(F("_MaterialID", 1f)) == 0 && F("_DiffusionProfileHash") != 0f);
            }

            // PURR Distortion: HDRP Lit's distortion (BaseLitAPI / BaseUnlitAPI) - transparent only; Distortion Only turns
            // the surface's own passes off
            if (m.HasProperty("_DistortionEnable"))
            {
                PurrUnlitShaderGUI.SetupDistortionStates(m);
                bool distortion = transparent && F("_DistortionEnable") > 0.5f;
                m.SetShaderPassEnabled("DistortionVectors", distortion);
                if (distortion && F("_DistortionOnly") > 0.5f)
                    foreach (var pass in new[] { "UniversalForward", "UniversalGBuffer", "DepthOnly", "DepthNormals", "ShadowCaster", "Meta", "MotionVectors", "PurrTransparentReflections", "PurrSubsurface" })
                        m.SetShaderPassEnabled(pass, false);
                else
                {
                    m.SetShaderPassEnabled("UniversalForward", true);
                    m.SetShaderPassEnabled("UniversalGBuffer", true);
                    m.SetShaderPassEnabled("DepthNormals", true);
                    m.SetShaderPassEnabled("ShadowCaster", true);
                    m.SetShaderPassEnabled("Meta", true);
                }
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
