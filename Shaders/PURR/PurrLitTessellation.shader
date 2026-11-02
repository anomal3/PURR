// PURR/LitTessellation: PURR/Lit with HDRP's tessellation (LitTessellation): the hull and domain stages of every pass
// (PurrLitTessellation.hlsl), Tessellation Mode None / Phong and the tessellation displacement of the height map.
// Generated from PurrLit.shader (the same properties and passes); keep the two in step.
// PURR/Lit: the main lit shader of PURR on URP - HDRP Lit's material (Base Map, Mask Map, Normal Map, Detail Map,
// Emission, Height Map and displacement; the same property names and keywords, so HDRP materials switch over as they are) on
// URP Lit's passes (Forward / Forward+, Deferred, shadows, depth, depth normals, motion vectors, lightmap meta).
// PurrLitInput.hlsl. PURR/LitTessellation (PurrLitTessellation.shader) is the same with the tessellation stages.
Shader "PURR/LitTessellation"
{
    Properties
    {
        [MainTexture] _BaseColorMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)

        _Metallic("Metallic", Range(0.0, 1.0)) = 0.0
        _Smoothness("Smoothness", Range(0.0, 1.0)) = 0.5
        _MaskMap("Mask Map", 2D) = "white" {}
        _MetallicRemapMin("Metallic Remap Min", Float) = 0.0
        _MetallicRemapMax("Metallic Remap Max", Float) = 1.0
        _SmoothnessRemapMin("Smoothness Remap Min", Float) = 0.0
        _SmoothnessRemapMax("Smoothness Remap Max", Float) = 1.0
        _AORemapMin("AO Remap Min", Float) = 0.0
        _AORemapMax("AO Remap Max", Float) = 1.0

        _NormalMap("Normal Map", 2D) = "bump" {}
        _NormalScale("Normal Scale", Range(0.0, 8.0)) = 1
        // HDRP's object-space normal map (Normal Map Space: Object Space): the normal in the object's axes, no scale
        _NormalMapOS("Normal Map (Object Space)", 2D) = "white" {}
        [Enum(TangentSpace, 0, ObjectSpace, 1)] _NormalMapSpace("Normal Map Space", Float) = 0

        _DetailMap("Detail Map", 2D) = "linearGrey" {}
        _DetailAlbedoScale("Detail Albedo Scale", Range(0.0, 2.0)) = 1
        _DetailNormalScale("Detail Normal Scale", Range(0.0, 2.0)) = 1
        _DetailSmoothnessScale("Detail Smoothness Scale", Range(0.0, 2.0)) = 1
        [ToggleUI] _LinkDetailsWithBase("Lock to Base Tiling/Offset", Float) = 1.0

        // HDRP's height map and displacement: Vertex (the height moves the vertices along their normals), Pixel (parallax
        // occlusion mapping of the shading; the depth stays), Tessellation (PURR/LitTessellation; here as None). The
        // amplitudes and the centre are computed by PurrLitShaderGUI from the parametrization (HideInInspector: _HeightAmplitude
        // in metres, _HeightCenter in texture space); the amplitudes and the offset are in centimetres
        _HeightMap("Height Map", 2D) = "black" {}
        [HideInInspector] _HeightAmplitude("Height Amplitude", Float) = 0.02
        [HideInInspector] _HeightCenter("Height Center", Range(0.0, 1.0)) = 0.5
        [Enum(MinMax, 0, Amplitude, 1)] _HeightMapParametrization("Heightmap Parametrization", Float) = 0
        _HeightOffset("Height Offset", Float) = 0
        _HeightMin("Heightmap Min", Float) = -1
        _HeightMax("Heightmap Max", Float) = 1
        _HeightTessAmplitude("Amplitude", Float) = 2.0
        _HeightTessCenter("Height Center", Range(0.0, 1.0)) = 0.5
        _HeightPoMAmplitude("Height Amplitude (Pixel)", Float) = 2.0
        [Enum(None, 0, Vertex, 1, Pixel, 2, Tessellation, 3)] _DisplacementMode("Displacement Mode", Float) = 3
        [ToggleUI] _DisplacementLockObjectScale("Lock Object Scale", Float) = 1.0
        [ToggleUI] _DisplacementLockTilingScale("Lock Tiling Scale", Float) = 1.0

        // HDRP's tessellation (LitTessellation): the factor, the distances (metres) and the triangle size (pixels) of the
        // falloff; Phong smooths the surface on the control points' tangent planes
        [Enum(None, 0, Phong, 1)] _TessellationMode("Tessellation Mode", Float) = 0
        _TessellationFactor("Tessellation Factor", Range(0.0, 64.0)) = 4.0
        _TessellationFactorMinDistance("Tessellation Start Fading Distance", Float) = 20.0
        _TessellationFactorMaxDistance("Tessellation End Fading Distance", Float) = 50.0
        _TessellationFactorTriangleSize("Tessellation Triangle Size", Float) = 100.0
        _TessellationShapeFactor("Tessellation Shape Factor", Range(0.0, 1.0)) = 0.75
        _TessellationBackFaceCullEpsilon("Tessellation Back Face Epsilon", Range(-1.0, 0.0)) = -0.25

        // HDRP Lit's material type (0 Subsurface Scattering, 1 Standard) and its subsurface inputs: the diffusion profile is
        // a PurrDiffusionProfile asset (its hash here, its GUID for the inspector) listed in a PURR/Subsurface Scattering volume
        [HideInInspector] _MaterialID("Material Type", Float) = 1
        [HideInInspector] _DiffusionProfileHash("Diffusion Profile Hash", Float) = 0
        [HideInInspector] _DiffusionProfileAsset("Diffusion Profile Asset", Vector) = (0, 0, 0, 0)
        _SubsurfaceMask("Subsurface Mask", Range(0.0, 1.0)) = 1.0
        _SubsurfaceMaskMap("Subsurface Mask Map", 2D) = "white" {}
        // HDRP Lit's transmission (Subsurface Scattering with Transmission on, or Material Type Translucent: _MaterialID 5)
        [ToggleUI] _TransmissionEnable("Transmission", Float) = 1.0
        _Thickness("Thickness", Range(0.0, 1.0)) = 1.0
        _ThicknessMap("Thickness Map", 2D) = "white" {}
        _ThicknessRemap("Thickness Remap", Vector) = (0, 1, 0, 0)

        // Material Types Fabric Cotton/Wool (10), Fabric Silk (11), Hair (12) - HDRP's Fabric and Hair (Kajiya-Kay) inputs
        _SpecularColor("Specular Color", Color) = (0.2, 0.2, 0.2, 1)
        _Anisotropy("Anisotropy", Range(-1.0, 1.0)) = 0.0
        _SecondarySpecularColor("Secondary Specular Color", Color) = (0.5, 0.5, 0.5, 1)
        _SpecularShift("Specular Shift", Range(-1.0, 1.0)) = 0.1
        _SecondarySpecularShift("Secondary Specular Shift", Range(-1.0, 1.0)) = -0.1
        _SecondarySmoothness("Secondary Smoothness", Range(0.0, 1.0)) = 0.5
        _TransmissionColor("Transmission Color", Color) = (0.3, 0.195, 0.09, 1)
        _RimTransmissionIntensity("Rim Transmission Intensity", Range(0.0, 2.0)) = 0.2
        // Material Type Hair Marschner (13): HDRP's physical hair inputs
        _CuticleAngle("Cuticle Angle", Range(-10.0, 10.0)) = 3.0
        _RadialSmoothness("Radial Smoothness", Range(0.0, 1.0)) = 0.7
        _HairScatter("Multiple Scattering", Range(0.0, 1.0)) = 0.5

        [HDR] _EmissiveColor("Emissive Color", Color) = (0, 0, 0)
        _EmissiveColorMap("Emissive Map", 2D) = "white" {}
        [ToggleUI] _AlbedoAffectEmissive("Albedo Affects Emission", Float) = 0.0
        _EmissiveExposureWeight("Exposure Weight", Range(0.0, 1.0)) = 1.0
        // HDRP's emission editing (color x intensity in nits or EV100): kept so HDRP materials keep their values
        [HideInInspector] _EmissiveColorLDR("Emissive Color LDR", Color) = (0, 0, 0)
        [HideInInspector] _EmissiveIntensity("Emissive Intensity", Float) = 1
        [HideInInspector] _EmissiveIntensityUnit("Emissive Mode", Float) = 0
        [HideInInspector] [ToggleUI] _UseEmissiveIntensity("Use Emissive Intensity", Int) = 0

        // surface options
        [HideInInspector] _SurfaceType("Surface Type", Float) = 0
        [HideInInspector] _BlendMode("Blend Mode", Float) = 0
        [ToggleUI] _AlphaCutoffEnable("Alpha Clipping", Float) = 0.0
        _AlphaCutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [ToggleUI] _DoubleSidedEnable("Double Sided", Float) = 0.0
        [Enum(Flip, 0, Mirror, 1, None, 2)] _DoubleSidedNormalMode("Double Sided Normal Mode", Float) = 1
        [HideInInspector] _DoubleSidedConstants("_DoubleSidedConstants", Vector) = (1, 1, -1, 0)
        [ToggleUI] _ReceiveShadows("Receive Shadows", Float) = 1.0
        [ToggleUI] _TransparentZWrite("Transparent Depth Write", Float) = 0.0
        [ToggleUI] _ReceivesSSRTransparent("Receive Reflections (Transparent)", Float) = 0.0

        // render states (PurrLitShaderGUI.ValidateMaterial sets them from the options)
        [HideInInspector] _SrcBlend("__src", Float) = 1.0
        [HideInInspector] _DstBlend("__dst", Float) = 0.0
        [HideInInspector] _SrcBlendAlpha("__srcA", Float) = 1.0
        [HideInInspector] _DstBlendAlpha("__dstA", Float) = 0.0
        [HideInInspector] _ZWrite("__zw", Float) = 1.0
        [HideInInspector] _CullMode("__cullmode", Float) = 2.0
        [HideInInspector] _AlphaToMask("__alphaToMask", Float) = 0.0
        [HideInInspector] _AddPrecomputedVelocity("_AddPrecomputedVelocity", Float) = 0.0
        [HideInInspector] _XRMotionVectorsPass("_XRMotionVectorsPass", Float) = 1.0
        _QueueOffset("Queue offset", Float) = 0.0

        [HideInInspector][NoScaleOffset]unity_Lightmaps("unity_Lightmaps", 2DArray) = "" {}
        [HideInInspector][NoScaleOffset]unity_LightmapsInd("unity_LightmapsInd", 2DArray) = "" {}
        [HideInInspector][NoScaleOffset]unity_ShadowMasks("unity_ShadowMasks", 2DArray) = "" {}
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "UniversalMaterialType" = "Lit"
            "IgnoreProjector" = "True"
        }
        LOD 300

        Pass
        {
            Name "ForwardLit"
            Tags
            {
                "LightMode" = "UniversalForward"
            }

            Blend[_SrcBlend][_DstBlend], [_SrcBlendAlpha][_DstBlendAlpha]
            ZWrite[_ZWrite]
            Cull[_CullMode]
            AlphaToMask[_AlphaToMask]

            HLSLPROGRAM
            #pragma target 5.0
            #pragma require tessellation tessHW
            #pragma exclude_renderers gles gles3 glcore

            #pragma vertex PurrTessVertex
            #pragma hull PurrHull
            #pragma domain PurrDomain
            #pragma fragment PurrLitPassFragment

            // -------------------------------------
            // Material Keywords
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _DETAIL_MAP
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local _DOUBLESIDED_ON
            #pragma shader_feature_local_fragment _MASKMAP
            #pragma shader_feature_local_fragment _EMISSIVE_COLOR_MAP
            #pragma shader_feature_local_fragment _SURFACE_TYPE_TRANSPARENT
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _ _ALPHAPREMULTIPLY_ON _ALPHAMODULATE_ON
            #pragma shader_feature_local_fragment _MATERIAL_FEATURE_TRANSMISSION
            #pragma shader_feature_local_fragment _THICKNESSMAP
            #pragma shader_feature_local _ _PURR_FABRIC_COTTON _PURR_FABRIC_SILK _PURR_HAIR _PURR_HAIR_MARSCHNER
            #pragma shader_feature_local _HEIGHTMAP
            #pragma shader_feature_local _ _TESSELLATION_DISPLACEMENT _PIXEL_DISPLACEMENT
            #pragma shader_feature_local_domain _TESSELLATION_PHONG

            // -------------------------------------
            // Universal Pipeline keywords
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
            #pragma multi_compile_fragment _ _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            // -------------------------------------
            // Unity defined keywords
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile_fragment _ LIGHTMAP_BICUBIC_SAMPLING
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #pragma multi_compile _ DYNAMICLIGHTMAP_ON
            #pragma multi_compile _ USE_LEGACY_LIGHTMAPS
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_fragment _ DEBUG_DISPLAY
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"

            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define PURR_LIT_FORWARD
            #define PURR_TESSELLATION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitPasses.hlsl"
            ENDHLSL
        }

        // PURR Subsurface Scattering: the diffuse lighting of Material Type Subsurface Scattering (enabled per material by
        // PurrLitShaderGUI) once more over the forward pass's depth - irradiance and the diffusion profile for the
        // screen-space scattering (PurrSubsurfaceScatteringPass); the colour stays the forward pass's
        Pass
        {
            Name "PurrSubsurface"
            Tags
            {
                "LightMode" = "PurrSubsurface"
            }

            ZWrite Off
            ZTest Equal
            Cull[_CullMode]

            HLSLPROGRAM
            #pragma target 5.0
            #pragma require tessellation tessHW
            #pragma exclude_renderers gles gles3 glcore

            #pragma vertex PurrTessVertex
            #pragma hull PurrHull
            #pragma domain PurrDomain
            #pragma fragment PurrSubsurfaceFragment

            // -------------------------------------
            // Material Keywords
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _DETAIL_MAP
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local _DOUBLESIDED_ON
            #pragma shader_feature_local_fragment _MASKMAP
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SUBSURFACE_MASK_MAP
            #pragma shader_feature_local_fragment _MATERIAL_FEATURE_TRANSMISSION
            #pragma shader_feature_local_fragment _THICKNESSMAP
            #pragma shader_feature_local _HEIGHTMAP
            #pragma shader_feature_local _ _TESSELLATION_DISPLACEMENT _PIXEL_DISPLACEMENT
            #pragma shader_feature_local_domain _TESSELLATION_PHONG

            // -------------------------------------
            // Universal Pipeline keywords
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
            #pragma multi_compile_fragment _ _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            // -------------------------------------
            // Unity defined keywords (no lightmaps, debug views, reflection probe options: the scattered part is the
            // diffuse lighting of dynamic objects - fewer variants)
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"

            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #define PURR_LIT_SUBSURFACE
            #define PURR_SPLIT_DIFFUSE
            #define PURR_TESSELLATION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags
            {
                "LightMode" = "ShadowCaster"
            }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull[_CullMode]

            HLSLPROGRAM
            #pragma target 5.0
            #pragma require tessellation tessHW
            #pragma exclude_renderers gles gles3 glcore

            #pragma vertex PurrTessVertex
            #pragma hull PurrHull
            #pragma domain PurrDomain
            #pragma fragment ShadowPassFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local _HEIGHTMAP
            #pragma shader_feature_local _ _TESSELLATION_DISPLACEMENT _PIXEL_DISPLACEMENT
            #pragma shader_feature_local_domain _TESSELLATION_PHONG

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #define PURR_LIT_SHADOW_CASTER
            #define PURR_TESSELLATION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "GBuffer"
            Tags
            {
                "LightMode" = "UniversalGBuffer"
            }

            ZWrite[_ZWrite]
            ZTest LEqual
            Cull[_CullMode]

            HLSLPROGRAM
            #pragma target 5.0
            #pragma require tessellation tessHW
            #pragma exclude_renderers gles gles3 glcore
            
            #pragma vertex PurrTessVertex
            #pragma hull PurrHull
            #pragma domain PurrDomain
            #pragma fragment PurrLitGBufferPassFragment

            // -------------------------------------
            // Material Keywords
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _DETAIL_MAP
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local _DOUBLESIDED_ON
            #pragma shader_feature_local_fragment _MASKMAP
            #pragma shader_feature_local_fragment _EMISSIVE_COLOR_MAP
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local _HEIGHTMAP
            #pragma shader_feature_local _ _TESSELLATION_DISPLACEMENT _PIXEL_DISPLACEMENT
            #pragma shader_feature_local_domain _TESSELLATION_PHONG

            // -------------------------------------
            // Universal Pipeline keywords
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
            #pragma multi_compile_fragment _ _RENDER_PASS_ENABLED
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            // -------------------------------------
            // Unity defined keywords
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile_fragment _ LIGHTMAP_BICUBIC_SAMPLING
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #pragma multi_compile _ DYNAMICLIGHTMAP_ON
            #pragma multi_compile _ USE_LEGACY_LIGHTMAPS
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"

            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define PURR_LIT_GBUFFER
            #define PURR_TESSELLATION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags
            {
                "LightMode" = "DepthOnly"
            }

            ZWrite On
            ColorMask R
            Cull[_CullMode]

            HLSLPROGRAM
            #pragma target 5.0
            #pragma require tessellation tessHW
            #pragma exclude_renderers gles gles3 glcore

            #pragma vertex PurrTessVertex
            #pragma hull PurrHull
            #pragma domain PurrDomain
            #pragma fragment DepthOnlyFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local _HEIGHTMAP
            #pragma shader_feature_local _ _TESSELLATION_DISPLACEMENT _PIXEL_DISPLACEMENT
            #pragma shader_feature_local_domain _TESSELLATION_PHONG

            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define PURR_LIT_DEPTH_ONLY
            #define PURR_TESSELLATION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags
            {
                "LightMode" = "DepthNormals"
            }

            ZWrite On
            Cull[_CullMode]

            HLSLPROGRAM
            #pragma target 5.0
            #pragma require tessellation tessHW
            #pragma exclude_renderers gles gles3 glcore

            #pragma vertex PurrTessVertex
            #pragma hull PurrHull
            #pragma domain PurrDomain
            #pragma fragment PurrDepthNormalsFragment

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local _DOUBLESIDED_ON
            #pragma shader_feature_local_fragment _MASKMAP // PURR Reflections: the smoothness in the normals' alpha
            #pragma shader_feature_local _HEIGHTMAP
            #pragma shader_feature_local _ _TESSELLATION_DISPLACEMENT _PIXEL_DISPLACEMENT
            #pragma shader_feature_local_domain _TESSELLATION_PHONG

            #pragma multi_compile _ LOD_FADE_CROSSFADE

            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define PURR_LIT_DEPTH_NORMALS
            #define PURR_TESSELLATION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitPasses.hlsl"
            ENDHLSL
        }

        // PURR Reflections: transparent surfaces that receive them (Receive Reflections (Transparent), HDRP's Receive SSR
        // Transparent) write their normal, smoothness and depth into PURR's own targets (and depth buffer) before the
        // transparent pass - the frontmost layer traces the reflection, depth of field sees the glass
        Pass
        {
            Name "PurrTransparentReflections"
            Tags
            {
                "LightMode" = "PurrTransparentReflections"
            }

            ZWrite On
            ZTest LEqual
            Cull[_CullMode]

            HLSLPROGRAM
            #pragma target 5.0
            #pragma require tessellation tessHW
            #pragma exclude_renderers gles gles3 glcore

            #pragma vertex PurrTessVertex
            #pragma hull PurrHull
            #pragma domain PurrDomain
            #pragma fragment PurrTransparentReflectionsFragment

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local _DOUBLESIDED_ON
            #pragma shader_feature_local_fragment _MASKMAP
            #pragma shader_feature_local _HEIGHTMAP
            #pragma shader_feature_local _ _TESSELLATION_DISPLACEMENT _PIXEL_DISPLACEMENT
            #pragma shader_feature_local_domain _TESSELLATION_PHONG

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define PURR_LIT_DEPTH_NORMALS
            #define PURR_LIT_TRANSPARENT_REFLECTIONS
            #define PURR_TESSELLATION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitPasses.hlsl"
            ENDHLSL
        }

        // lightmap baking only
        Pass
        {
            Name "Meta"
            Tags
            {
                "LightMode" = "Meta"
            }

            Cull Off

            HLSLPROGRAM
            #pragma target 4.5

            #pragma vertex UniversalVertexMeta
            #pragma fragment UniversalFragmentMetaLit

            #pragma shader_feature_local_fragment _MASKMAP
            #pragma shader_feature_local_fragment _EMISSIVE_COLOR_MAP
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local _DETAIL_MAP
            #pragma shader_feature EDITOR_VISUALIZATION

            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitMetaPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG

            HLSLPROGRAM
            #pragma target 5.0
            #pragma require tessellation tessHW
            #pragma exclude_renderers gles gles3 glcore
            #pragma vertex PurrTessVertex
            #pragma hull PurrHull
            #pragma domain PurrDomain
            #pragma fragment PurrMotionVectorsFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma shader_feature_local_vertex _ADD_PRECOMPUTED_VELOCITY
            #pragma shader_feature_local _HEIGHTMAP
            #pragma shader_feature_local _ _TESSELLATION_DISPLACEMENT _PIXEL_DISPLACEMENT
            #pragma shader_feature_local_domain _TESSELLATION_PHONG

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define PURR_TESSELLATION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitMotionVectors.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "XRMotionVectors"
            Tags { "LightMode" = "XRMotionVectors" }
            ColorMask RGBA

            Stencil
            {
                WriteMask 1
                Ref 1
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma target 5.0
            #pragma require tessellation tessHW
            #pragma exclude_renderers gles gles3 glcore
            #pragma vertex PurrTessVertex
            #pragma hull PurrHull
            #pragma domain PurrDomain
            #pragma fragment PurrMotionVectorsFragment

            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma shader_feature_local_vertex _ADD_PRECOMPUTED_VELOCITY
            #pragma shader_feature_local _HEIGHTMAP
            #pragma shader_feature_local _ _TESSELLATION_DISPLACEMENT _PIXEL_DISPLACEMENT
            #pragma shader_feature_local_domain _TESSELLATION_PHONG
            #define APPLICATION_SPACE_WARP_MOTION 1

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define PURR_TESSELLATION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitMotionVectors.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
    CustomEditor "UnityEditor.Rendering.Universal.ShaderGUI.PurrLitShaderGUI"
}
