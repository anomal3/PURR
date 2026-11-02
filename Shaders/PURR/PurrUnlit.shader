// PURR/Unlit: HDRP Unlit's material on URP - the same property names (_UnlitColor, _UnlitColorMap, _EmissiveColor,
// _SurfaceType, _BlendMode, _AlphaCutoffEnable, _DoubleSidedEnable) and HDRP's distortion (_DistortionEnable,
// _DistortionOnly, _DistortionVectorMap ...: the "DistortionVectors" pass, drawn and applied by PURR Distortion), so HDRP
// materials switch over as they are. PurrUnlitShaderGUI.SetupMaterial sets the keywords, render states, queue and passes
// from the properties (HDRP's UnlitGUI / DistortionUIBlock). PurrUnlitInput.hlsl, ShaderLibrary/PURR/PurrDistortion.hlsl.
Shader "PURR/Unlit"
{
    Properties
    {
        [MainColor] _UnlitColor("Color", Color) = (1, 1, 1, 1)
        [MainTexture] _UnlitColorMap("Color Map", 2D) = "white" {}
        [HideInInspector] _AlphaRemapMin("Alpha Remap Min", Float) = 0.0
        [HideInInspector] _AlphaRemapMax("Alpha Remap Max", Float) = 1.0

        [HDR] _EmissiveColor("Emissive Color", Color) = (0, 0, 0)
        _EmissiveColorMap("Emissive Color Map", 2D) = "white" {}
        _EmissiveExposureWeight("Emissive Pre Exposure", Range(0.0, 1.0)) = 1.0
        // HDRP's emission editing: kept so HDRP materials keep their values
        [HideInInspector] _EmissiveColorLDR("Emissive Color LDR", Color) = (0, 0, 0)
        [HideInInspector] [ToggleUI] _AlbedoAffectEmissive("Albedo Affect Emissive", Float) = 0.0
        [HideInInspector] _EmissiveIntensityUnit("Emissive Mode", Int) = 0
        [HideInInspector] [ToggleUI] _UseEmissiveIntensity("Use Emissive Intensity", Int) = 0
        [HideInInspector] _EmissiveIntensity("Emissive Intensity", Float) = 1

        // HDRP's distortion
        _DistortionVectorMap("Distortion Vector Map", 2D) = "black" {}
        [ToggleUI] _DistortionEnable("Enable Distortion", Float) = 0.0
        [ToggleUI] _DistortionOnly("Distortion Only", Float) = 0.0
        [ToggleUI] _DistortionDepthTest("Distortion Depth Test Enable", Float) = 1.0
        [Enum(Add, 0, Multiply, 1, Replace, 2)] _DistortionBlendMode("Distortion Blend Mode", Int) = 0
        [HideInInspector] _DistortionSrcBlend("Distortion Blend Src", Int) = 1
        [HideInInspector] _DistortionDstBlend("Distortion Blend Dst", Int) = 1
        [HideInInspector] _DistortionBlurSrcBlend("Distortion Blur Blend Src", Int) = 1
        [HideInInspector] _DistortionBlurDstBlend("Distortion Blur Blend Dst", Int) = 1
        [HideInInspector] _DistortionBlurBlendOp("Distortion Blur Blend Op", Int) = 0
        [HideInInspector] _DistortionBlurBlendMode("Distortion Blur Blend Mode", Int) = 0
        _DistortionScale("Distortion Scale", Float) = 1
        _DistortionVectorScale("Distortion Vector Scale", Float) = 2
        _DistortionVectorBias("Distortion Vector Bias", Float) = -1
        _DistortionBlurScale("Distortion Blur Scale", Float) = 1
        _DistortionBlurRemapMin("Distortion Blur Remap Min", Float) = 0.0
        _DistortionBlurRemapMax("Distortion Blur Remap Max", Float) = 1.0
        // PURR (not in HDRP): the vertex colour's alpha weighs the distortion (particles fading it out)
        [ToggleUI] _DistortionVertexColor("Distortion Vertex Color Alpha", Float) = 0.0
        [HideInInspector] _ZTestModeDistortion("_ZTestModeDistortion", Int) = 4

        // surface options
        [ToggleUI] _AlphaCutoffEnable("Alpha Cutoff Enable", Float) = 0.0
        _AlphaCutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        _TransparentSortPriority("Sorting Priority", Float) = 0
        [HideInInspector] _SurfaceType("Surface Type", Float) = 0.0
        [HideInInspector] _BlendMode("Blend Mode", Float) = 0.0
        [ToggleUI] _TransparentZWrite("Transparent Depth Write", Float) = 0.0
        [ToggleUI] _EnableFogOnTransparent("Enable Fog", Float) = 0.0
        [ToggleUI] _DoubleSidedEnable("Double Sided", Float) = 0.0

        // render states (PurrUnlitShaderGUI.ValidateMaterial sets them from the options)
        [HideInInspector] _SrcBlend("__src", Float) = 1.0
        [HideInInspector] _DstBlend("__dst", Float) = 0.0
        [HideInInspector] _AlphaSrcBlend("__alphaSrc", Float) = 1.0
        [HideInInspector] _AlphaDstBlend("__alphaDst", Float) = 0.0
        [HideInInspector] _ZWrite("__zw", Float) = 1.0
        [HideInInspector] _CullMode("__cullmode", Float) = 2.0
        [HideInInspector] _AddPrecomputedVelocity("_AddPrecomputedVelocity", Float) = 0.0

        // the lightmapper reads these names (HDRP's GI hack)
        [HideInInspector] _EmissionColor("Color", Color) = (1, 1, 1)
        [HideInInspector] _MainTex("Albedo", 2D) = "white" {}
        [HideInInspector] _Color("Color", Color) = (1, 1, 1, 1)
        [HideInInspector] _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "IgnoreProjector" = "True"
            "UniversalMaterialType" = "Unlit"
            "RenderPipeline" = "UniversalPipeline"
        }
        LOD 100

        // HDRP's ForwardOnly pass (forward, Forward+ and deferred: forward-only materials draw after the lighting)
        Pass
        {
            Name "ForwardOnly"
            Tags { "LightMode" = "UniversalForwardOnly" }

            Blend [_SrcBlend] [_DstBlend], [_AlphaSrcBlend] [_AlphaDstBlend]
            ZWrite [_ZWrite]
            Cull [_CullMode]

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex PurrUnlitVert
            #pragma fragment PurrUnlitFrag

            #pragma shader_feature_local_fragment _SURFACE_TYPE_TRANSPARENT
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _EMISSIVE_COLOR_MAP
            #pragma shader_feature_local_fragment _ENABLE_FOG_ON_TRANSPARENT

            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrUnlitInput.hlsl"
            #if defined(LOD_FADE_CROSSFADE)
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float fogCoord    : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings PurrUnlitVert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                output.fogCoord = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 PurrUnlitFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 uv = TRANSFORM_TEX(input.uv, _UnlitColorMap);
                half4 texel = SAMPLE_TEXTURE2D(_UnlitColorMap, sampler_UnlitColorMap, uv);
                half3 color = texel.rgb * _UnlitColor.rgb;
                half alpha = lerp(_AlphaRemapMin, _AlphaRemapMax, texel.a) * _UnlitColor.a;
            #if defined(_ALPHATEST_ON)
                clip(alpha - _AlphaCutoff);
            #endif
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(input.positionCS);
            #endif

                // HDRP's emission, pre-exposed like the lights by the exposure weight (0: the value as is on screen)
                half3 emissive = _EmissiveColor.rgb;
            #if defined(_EMISSIVE_COLOR_MAP)
                emissive *= SAMPLE_TEXTURE2D(_EmissiveColorMap, sampler_EmissiveColorMap, TRANSFORM_TEX(input.uv, _EmissiveColorMap)).rgb;
            #endif
                color += emissive * lerp(1.0, PurrExposure(), _EmissiveExposureWeight);

            #if defined(_SURFACE_TYPE_TRANSPARENT)
                bool additive = _BlendMode > 0.5 && _BlendMode < 1.5;
                #if defined(_ENABLE_FOG_ON_TRANSPARENT)
                color = additive ? MixFogColor(color, half3(0.0, 0.0, 0.0), input.fogCoord) : MixFog(color, input.fogCoord);
                #endif
                // HDRP's ApplyBlendMode: Alpha and Additive multiply by the opacity here (blend One / OneMinusSrcAlpha or
                // One / One), Premultiply (4) keeps the colour as it is
                if (_BlendMode < 3.5)
                    color *= alpha;
                return half4(color, alpha);
            #else
                color = MixFog(color, input.fogCoord);
                return half4(color, 1.0);
            #endif
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R
            Cull [_CullMode]

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrUnlitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormalsOnly"
            Tags { "LightMode" = "DepthNormalsOnly" }

            ZWrite On
            Cull [_CullMode]

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT // forward-only variant
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrUnlitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/UnlitDepthNormalsPass.hlsl"
            ENDHLSL
        }

        // HDRP's Unlit casts shadows
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_CullMode]

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrUnlitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        // HDRP's DistortionVectors pass: the screen offset and blur into PURR Distortion's buffer (transparent materials
        // with Distortion on; the depth test is the shader's own, _DistortionDepthTest)
        Pass
        {
            Name "DistortionVectors"
            Tags { "LightMode" = "DistortionVectors" }

            Blend [_DistortionSrcBlend] [_DistortionDstBlend], [_DistortionBlurSrcBlend] [_DistortionBlurDstBlend]
            BlendOp Add, [_DistortionBlurBlendOp]
            ZTest Always
            ZWrite Off
            Cull [_CullMode]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PurrDistortionVert
            #pragma fragment PurrDistortionFrag
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrUnlitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrDistortion.hlsl"
            ENDHLSL
        }

        // lightmap baking only
        Pass
        {
            Name "Meta"
            Tags { "LightMode" = "Meta" }

            Cull Off

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex UniversalVertexMeta
            #pragma fragment UniversalFragmentMetaUnlit
            #pragma shader_feature EDITOR_VISUALIZATION
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrUnlitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/UnlitMetaPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG
            Cull [_CullMode]

            HLSLPROGRAM
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma shader_feature_local_vertex _ADD_PRECOMPUTED_VELOCITY
            #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrUnlitInput.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ObjectMotionVectors.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
    CustomEditor "UnityEditor.Rendering.Universal.ShaderGUI.PurrUnlitShaderGUI"
}
