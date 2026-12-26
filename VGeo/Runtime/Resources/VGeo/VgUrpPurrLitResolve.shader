// PURR: visibility-buffer resolve of "PURR/Lit" materials (HDRP Lit's material on URP Lit's passes), the twin of
// Hidden/VGeo/URP/LitResolve: a runtime twin of the source material (its properties and keywords, VgWorld.RefreshBin) is
// drawn by BatchRendererGroup as procedural tile draws inside URP's own passes (GBuffer, forward / Forward+, DepthOnly,
// DepthNormals); each pass runs URP's Lit pass code with PURR/Lit's surface (PurrLitInput.hlsl) on the pixel's visible
// triangle (ShaderLibrary/VgUrpResolve.hlsl). The keyword sets are PURR/Lit's for the same passes.
Shader "Hidden/VGeo/URP/PurrLitResolve"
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
        [HideInInspector] _NormalMapSpace("Normal Map Space", Float) = 0

        _DetailMap("Detail Map", 2D) = "linearGrey" {}
        _DetailAlbedoScale("Detail Albedo Scale", Range(0.0, 2.0)) = 1
        _DetailNormalScale("Detail Normal Scale", Range(0.0, 2.0)) = 1
        _DetailSmoothnessScale("Detail Smoothness Scale", Range(0.0, 2.0)) = 1
        [ToggleUI] _LinkDetailsWithBase("Lock to Base Tiling/Offset", Float) = 1.0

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
        PackageRequirements { "com.unity.render-pipelines.universal" }
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "UniversalMaterialType" = "Lit"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "GBuffer"
            Tags { "LightMode" = "UniversalGBuffer" }

            // screen tiles: no culling; SV_Depth = the visibility buffer's depth (LEqual passes where VG is front-most)
            ZWrite On
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma exclude_renderers gles3 glcore
            #pragma vertex VgResolveVert
            #pragma fragment VgLitGBufferFragment

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _DETAIL_MAP
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local_fragment _MASKMAP
            #pragma shader_feature_local_fragment _EMISSIVE_COLOR_MAP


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

            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile_fragment _ LIGHTMAP_BICUBIC_SAMPLING
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #pragma multi_compile _ DYNAMICLIGHTMAP_ON
            #pragma multi_compile _ USE_LEGACY_LIGHTMAPS
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"

            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #if defined(_DETAIL_MAP)
            #define _DETAIL // the detail map needs the tangent frame
            #endif
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitGBufferPass.hlsl"
            #include "../../ShaderLibrary/VgUrpResolve.hlsl"

            GBufferFragOutput VgLitGBufferFragment(VgResolveVaryings tile, out float outDepth : SV_Depth)
            {
                VgUrpSurface s = VgUrpResolvePixel(tile);
                Attributes a = (Attributes)0;
                a.positionOS = float4(s.positionWS, 1.0);
                a.normalOS = s.normalWS;
                a.tangentOS = s.tangentWS;
                a.texcoord = s.uv0;
                a.staticLightmapUV = s.uv1;
                VG_URP_SET_INSTANCE_ID(a, s);
                Varyings v = LitGBufferPassVertex(a);
                v.positionCS = s.positionCS;
                GBufferFragOutput o = LitGBufferPassFragment(v);
                outDepth = s.depth;
                VgUrpClip(s);
                return o;
            }
            ENDHLSL
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            ZWrite On
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VgResolveVert
            #pragma fragment VgLitForwardFragment

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _DETAIL_MAP
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local_fragment _MASKMAP
            #pragma shader_feature_local_fragment _EMISSIVE_COLOR_MAP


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

            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile_fragment _ LIGHTMAP_BICUBIC_SAMPLING
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #pragma multi_compile _ DYNAMICLIGHTMAP_ON
            #pragma multi_compile _ USE_LEGACY_LIGHTMAPS
            #pragma multi_compile_fragment _ DEBUG_DISPLAY
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"

            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #if defined(_DETAIL_MAP)
            #define _DETAIL // the detail map needs the tangent frame
            #endif
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
            #include "../../ShaderLibrary/VgUrpResolve.hlsl"

            void VgLitForwardFragment(VgResolveVaryings tile, out half4 outColor : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
                , out float outDepth : SV_Depth)
            {
                VgUrpSurface s = VgUrpResolvePixel(tile);
                Attributes a = (Attributes)0;
                a.positionOS = float4(s.positionWS, 1.0);
                a.normalOS = s.normalWS;
                a.tangentOS = s.tangentWS;
                a.texcoord = s.uv0;
                a.staticLightmapUV = s.uv1;
                VG_URP_SET_INSTANCE_ID(a, s);
                Varyings v = LitPassVertex(a);
                v.positionCS = s.positionCS;
                LitPassFragment(v, outColor
            #ifdef _WRITE_RENDERING_LAYERS
                    , outRenderingLayers
            #endif
                );
                outDepth = s.depth;
                VgUrpClip(s);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ZTest LEqual
            ColorMask R
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VgResolveVert
            #pragma fragment VgDepthOnlyFragment

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "../../ShaderLibrary/VgUrpResolve.hlsl"

            half VgDepthOnlyFragment(VgResolveVaryings tile, out float outDepth : SV_Depth) : SV_Target
            {
                VgUrpSurface s = VgUrpResolvePixel(tile);
                outDepth = s.depth;
                VgUrpClip(s);
                return s.depth;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VgResolveVert
            #pragma fragment VgDepthNormalsFragment

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local_fragment _MASKMAP // PURR Reflections: the smoothness in the normals' alpha


            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitDepthNormalsPass.hlsl"
            #include "../../ShaderLibrary/VgUrpResolve.hlsl"

            void VgDepthNormalsFragment(VgResolveVaryings tile, out half4 outNormalWS : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
                , out float outDepth : SV_Depth)
            {
                VgUrpSurface s = VgUrpResolvePixel(tile);
                Attributes a = (Attributes)0;
                a.positionOS = float4(s.positionWS, 1.0);
                a.normal = s.normalWS;
                a.tangentOS = s.tangentWS;
                a.texcoord = s.uv0;
                VG_URP_SET_INSTANCE_ID(a, s);
                Varyings v = DepthNormalsVertex(a);
                v.positionCS = s.positionCS;
                DepthNormalsFragment(v, outNormalWS
            #ifdef _WRITE_RENDERING_LAYERS
                    , outRenderingLayers
            #endif
                );
                outDepth = s.depth;
                VgUrpClip(s);
            }
            ENDHLSL
        }
    }
}
