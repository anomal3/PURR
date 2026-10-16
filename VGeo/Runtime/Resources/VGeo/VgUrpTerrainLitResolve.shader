// PURR: visibility-buffer resolve of VGeo terrains on URP, the twin of the HDRP-only Hidden/VGeo/TerrainLitResolve:
// the same material properties (VirtualGeometryTerrain.SetupResolve copies the terrain's layers into them), the splat
// blend of HDRP TerrainLit re-done for URP (4 or 8 layers from _Control0 / _Control1, HDRP's mask maps - R metallic,
// G occlusion, B height, A smoothness - with the layers' remaps, height or linear blending, normal maps in the flat
// terrain frame), the shading normal per pixel from the terrain's heightmap (VgTerrainNormal.hlsl), shaded by URP's
// forward lighting (UniversalFragmentPBR: Forward+ lights, shadows, SSAO / PURR HBAO, PURR GI) inside URP's forward,
// depth and depth normals passes. The terrain UV is the pixel's uv0 (VG_MESH_UV_FROM_XZ).
Shader "Hidden/VGeo/URP/TerrainLitResolve"
{
    Properties
    {
        [HideInInspector] _Control0("Control 0", 2D) = "red" {}
        [HideInInspector] _Control1("Control 1", 2D) = "black" {}
        [HideInInspector] _HeightTransition("Height Transition", Float) = 0
        [HideInInspector][NoScaleOffset] _VgTerrainHeightmap("Heightmap", 2D) = "black" {}
        [HideInInspector] _VgTerrainParams("Heightmap params", Vector) = (1, 1, 1, 1)
        [HideInInspector] _VgTerrainSpacing("Sample spacing", Vector) = (1, 1, 1, 1)
        [HideInInspector] _VgRvtParams("Virtual texture", Vector) = (0, 0, 0, 0)
        [HideInInspector] _Splat0("Layer 0 Albedo", 2D) = "grey" {}
        [HideInInspector][NoScaleOffset] _Normal0("Layer 0 Normal", 2D) = "bump" {}
        [HideInInspector][NoScaleOffset] _Mask0("Layer 0 Mask", 2D) = "grey" {}
        [HideInInspector] _Metallic0("Layer 0 Metallic", Float) = 0
        [HideInInspector] _Smoothness0("Layer 0 Smoothness", Float) = 0.5
        [HideInInspector] _NormalScale0("Layer 0 Normal Scale", Float) = 1
        [HideInInspector] _DiffuseRemapScale0("Layer 0 Diffuse Remap", Vector) = (1, 1, 1, 1)
        [HideInInspector] _MaskMapRemapOffset0("Layer 0 Mask Remap Offset", Vector) = (0, 0, 0, 0)
        [HideInInspector] _MaskMapRemapScale0("Layer 0 Mask Remap Scale", Vector) = (1, 1, 1, 1)
        [HideInInspector] _LayerHasMask0("Layer 0 Has Mask", Float) = 0
        [HideInInspector] _Splat1("Layer 1 Albedo", 2D) = "grey" {}
        [HideInInspector][NoScaleOffset] _Normal1("Layer 1 Normal", 2D) = "bump" {}
        [HideInInspector][NoScaleOffset] _Mask1("Layer 1 Mask", 2D) = "grey" {}
        [HideInInspector] _Metallic1("Layer 1 Metallic", Float) = 0
        [HideInInspector] _Smoothness1("Layer 1 Smoothness", Float) = 0.5
        [HideInInspector] _NormalScale1("Layer 1 Normal Scale", Float) = 1
        [HideInInspector] _DiffuseRemapScale1("Layer 1 Diffuse Remap", Vector) = (1, 1, 1, 1)
        [HideInInspector] _MaskMapRemapOffset1("Layer 1 Mask Remap Offset", Vector) = (0, 0, 0, 0)
        [HideInInspector] _MaskMapRemapScale1("Layer 1 Mask Remap Scale", Vector) = (1, 1, 1, 1)
        [HideInInspector] _LayerHasMask1("Layer 1 Has Mask", Float) = 0
        [HideInInspector] _Splat2("Layer 2 Albedo", 2D) = "grey" {}
        [HideInInspector][NoScaleOffset] _Normal2("Layer 2 Normal", 2D) = "bump" {}
        [HideInInspector][NoScaleOffset] _Mask2("Layer 2 Mask", 2D) = "grey" {}
        [HideInInspector] _Metallic2("Layer 2 Metallic", Float) = 0
        [HideInInspector] _Smoothness2("Layer 2 Smoothness", Float) = 0.5
        [HideInInspector] _NormalScale2("Layer 2 Normal Scale", Float) = 1
        [HideInInspector] _DiffuseRemapScale2("Layer 2 Diffuse Remap", Vector) = (1, 1, 1, 1)
        [HideInInspector] _MaskMapRemapOffset2("Layer 2 Mask Remap Offset", Vector) = (0, 0, 0, 0)
        [HideInInspector] _MaskMapRemapScale2("Layer 2 Mask Remap Scale", Vector) = (1, 1, 1, 1)
        [HideInInspector] _LayerHasMask2("Layer 2 Has Mask", Float) = 0
        [HideInInspector] _Splat3("Layer 3 Albedo", 2D) = "grey" {}
        [HideInInspector][NoScaleOffset] _Normal3("Layer 3 Normal", 2D) = "bump" {}
        [HideInInspector][NoScaleOffset] _Mask3("Layer 3 Mask", 2D) = "grey" {}
        [HideInInspector] _Metallic3("Layer 3 Metallic", Float) = 0
        [HideInInspector] _Smoothness3("Layer 3 Smoothness", Float) = 0.5
        [HideInInspector] _NormalScale3("Layer 3 Normal Scale", Float) = 1
        [HideInInspector] _DiffuseRemapScale3("Layer 3 Diffuse Remap", Vector) = (1, 1, 1, 1)
        [HideInInspector] _MaskMapRemapOffset3("Layer 3 Mask Remap Offset", Vector) = (0, 0, 0, 0)
        [HideInInspector] _MaskMapRemapScale3("Layer 3 Mask Remap Scale", Vector) = (1, 1, 1, 1)
        [HideInInspector] _LayerHasMask3("Layer 3 Has Mask", Float) = 0
        [HideInInspector] _Splat4("Layer 4 Albedo", 2D) = "grey" {}
        [HideInInspector][NoScaleOffset] _Normal4("Layer 4 Normal", 2D) = "bump" {}
        [HideInInspector][NoScaleOffset] _Mask4("Layer 4 Mask", 2D) = "grey" {}
        [HideInInspector] _Metallic4("Layer 4 Metallic", Float) = 0
        [HideInInspector] _Smoothness4("Layer 4 Smoothness", Float) = 0.5
        [HideInInspector] _NormalScale4("Layer 4 Normal Scale", Float) = 1
        [HideInInspector] _DiffuseRemapScale4("Layer 4 Diffuse Remap", Vector) = (1, 1, 1, 1)
        [HideInInspector] _MaskMapRemapOffset4("Layer 4 Mask Remap Offset", Vector) = (0, 0, 0, 0)
        [HideInInspector] _MaskMapRemapScale4("Layer 4 Mask Remap Scale", Vector) = (1, 1, 1, 1)
        [HideInInspector] _LayerHasMask4("Layer 4 Has Mask", Float) = 0
        [HideInInspector] _Splat5("Layer 5 Albedo", 2D) = "grey" {}
        [HideInInspector][NoScaleOffset] _Normal5("Layer 5 Normal", 2D) = "bump" {}
        [HideInInspector][NoScaleOffset] _Mask5("Layer 5 Mask", 2D) = "grey" {}
        [HideInInspector] _Metallic5("Layer 5 Metallic", Float) = 0
        [HideInInspector] _Smoothness5("Layer 5 Smoothness", Float) = 0.5
        [HideInInspector] _NormalScale5("Layer 5 Normal Scale", Float) = 1
        [HideInInspector] _DiffuseRemapScale5("Layer 5 Diffuse Remap", Vector) = (1, 1, 1, 1)
        [HideInInspector] _MaskMapRemapOffset5("Layer 5 Mask Remap Offset", Vector) = (0, 0, 0, 0)
        [HideInInspector] _MaskMapRemapScale5("Layer 5 Mask Remap Scale", Vector) = (1, 1, 1, 1)
        [HideInInspector] _LayerHasMask5("Layer 5 Has Mask", Float) = 0
        [HideInInspector] _Splat6("Layer 6 Albedo", 2D) = "grey" {}
        [HideInInspector][NoScaleOffset] _Normal6("Layer 6 Normal", 2D) = "bump" {}
        [HideInInspector][NoScaleOffset] _Mask6("Layer 6 Mask", 2D) = "grey" {}
        [HideInInspector] _Metallic6("Layer 6 Metallic", Float) = 0
        [HideInInspector] _Smoothness6("Layer 6 Smoothness", Float) = 0.5
        [HideInInspector] _NormalScale6("Layer 6 Normal Scale", Float) = 1
        [HideInInspector] _DiffuseRemapScale6("Layer 6 Diffuse Remap", Vector) = (1, 1, 1, 1)
        [HideInInspector] _MaskMapRemapOffset6("Layer 6 Mask Remap Offset", Vector) = (0, 0, 0, 0)
        [HideInInspector] _MaskMapRemapScale6("Layer 6 Mask Remap Scale", Vector) = (1, 1, 1, 1)
        [HideInInspector] _LayerHasMask6("Layer 6 Has Mask", Float) = 0
        [HideInInspector] _Splat7("Layer 7 Albedo", 2D) = "grey" {}
        [HideInInspector][NoScaleOffset] _Normal7("Layer 7 Normal", 2D) = "bump" {}
        [HideInInspector][NoScaleOffset] _Mask7("Layer 7 Mask", 2D) = "grey" {}
        [HideInInspector] _Metallic7("Layer 7 Metallic", Float) = 0
        [HideInInspector] _Smoothness7("Layer 7 Smoothness", Float) = 0.5
        [HideInInspector] _NormalScale7("Layer 7 Normal Scale", Float) = 1
        [HideInInspector] _DiffuseRemapScale7("Layer 7 Diffuse Remap", Vector) = (1, 1, 1, 1)
        [HideInInspector] _MaskMapRemapOffset7("Layer 7 Mask Remap Offset", Vector) = (0, 0, 0, 0)
        [HideInInspector] _MaskMapRemapScale7("Layer 7 Mask Remap Scale", Vector) = (1, 1, 1, 1)
        [HideInInspector] _LayerHasMask7("Layer 7 Has Mask", Float) = 0
    }

    HLSLINCLUDE
    #pragma target 4.5
    #pragma exclude_renderers gles3 glcore

    #pragma shader_feature_local _TERRAIN_8_LAYERS
    #pragma shader_feature_local _NORMALMAP
    #pragma shader_feature_local _MASKMAP
    #pragma shader_feature_local _TERRAIN_BLEND_HEIGHT

    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

    #define VG_TERRAIN_LAYER_PROPS(i) \
        float4 _Splat##i##_ST; float _Metallic##i; float _Smoothness##i; float _NormalScale##i; float _LayerHasMask##i; \
        float4 _DiffuseRemapScale##i; float4 _MaskMapRemapOffset##i; float4 _MaskMapRemapScale##i;

    // one layout for every variant (BatchRendererGroup / SRP Batcher)
    CBUFFER_START(UnityPerMaterial)
        VG_TERRAIN_LAYER_PROPS(0)
        VG_TERRAIN_LAYER_PROPS(1)
        VG_TERRAIN_LAYER_PROPS(2)
        VG_TERRAIN_LAYER_PROPS(3)
        VG_TERRAIN_LAYER_PROPS(4)
        VG_TERRAIN_LAYER_PROPS(5)
        VG_TERRAIN_LAYER_PROPS(6)
        VG_TERRAIN_LAYER_PROPS(7)
        float4 _Control0_TexelSize;
        float4 _Control1_TexelSize;
        float4 _Control0_ST;
        float4 _Control1_ST;
        float _HeightTransition;
        float4 _VgTerrainParams;  // x: heightmap resolution, y: 1 / resolution, z: world height of a texel value of 1, w: unused
        float4 _VgTerrainSpacing; // x, z: world spacing of heightmap samples
        float4 _VgRvtParams;      // HDRP's virtual texture (unused here)
    CBUFFER_END

    TEXTURE2D(_Control0); SAMPLER(sampler_Control0);
    TEXTURE2D(_Control1);
    TEXTURE2D(_Splat0);
    SAMPLER(sampler_trilinear_repeat_aniso8); // the layers' (an inline state: a pass may not use _Splat0 itself)
    TEXTURE2D(_Splat1); TEXTURE2D(_Splat2); TEXTURE2D(_Splat3); TEXTURE2D(_Splat4); TEXTURE2D(_Splat5); TEXTURE2D(_Splat6); TEXTURE2D(_Splat7);
    TEXTURE2D(_Normal0); TEXTURE2D(_Normal1); TEXTURE2D(_Normal2); TEXTURE2D(_Normal3);
    TEXTURE2D(_Normal4); TEXTURE2D(_Normal5); TEXTURE2D(_Normal6); TEXTURE2D(_Normal7);
    TEXTURE2D(_Mask0); TEXTURE2D(_Mask1); TEXTURE2D(_Mask2); TEXTURE2D(_Mask3);
    TEXTURE2D(_Mask4); TEXTURE2D(_Mask5); TEXTURE2D(_Mask6); TEXTURE2D(_Mask7);

    #include "../../ShaderLibrary/VgTerrainNormal.hlsl"

    struct VgTerrainSurface
    {
        float3 albedo;
        float3 normalWS;
        float metallic, smoothness, occlusion;
    };

    #define VG_TERRAIN_SAMPLE_LAYER(i, w, uv, albedo, normal, mask) \
    { \
        float2 luv = uv * _Splat##i##_ST.xy + _Splat##i##_ST.zw; \
        albedo = SAMPLE_TEXTURE2D(_Splat##i, sampler_trilinear_repeat_aniso8, luv).rgb * _DiffuseRemapScale##i.rgb; \
        normal = UnpackNormalScale(SAMPLE_TEXTURE2D(_Normal##i, sampler_trilinear_repeat_aniso8, luv), _NormalScale##i); \
        mask = _LayerHasMask##i > 0.5 ? SAMPLE_TEXTURE2D(_Mask##i, sampler_trilinear_repeat_aniso8, luv) * _MaskMapRemapScale##i + _MaskMapRemapOffset##i \
                                      : float4(_Metallic##i, 1.0, 0.5, _Smoothness##i); \
    }

    // HDRP TerrainLit's splat blend of the layers at terrain UV `uv`, in the flat terrain frame around the heightmap's normal
    VgTerrainSurface VgTerrainBlend(float2 uv)
    {
        float2 controlUV = (uv * (_Control0_TexelSize.zw - 1.0) + 0.5) * _Control0_TexelSize.xy;
        float4 c0 = SAMPLE_TEXTURE2D(_Control0, sampler_Control0, controlUV);
    #if defined(_TERRAIN_8_LAYERS)
        float4 c1 = SAMPLE_TEXTURE2D(_Control1, sampler_Control0, controlUV);
    #else
        float4 c1 = 0.0;
    #endif
        float w[8] = { c0.x, c0.y, c0.z, c0.w, c1.x, c1.y, c1.z, c1.w };
        float3 albedo[8], normal[8];
        float4 mask[8];
        [unroll] for (int k = 0; k < 8; ++k) { albedo[k] = 0.0; normal[k] = float3(0.0, 0.0, 1.0); mask[k] = float4(0.0, 1.0, 0.0, 0.0); }
        VG_TERRAIN_SAMPLE_LAYER(0, w[0], uv, albedo[0], normal[0], mask[0])
        VG_TERRAIN_SAMPLE_LAYER(1, w[1], uv, albedo[1], normal[1], mask[1])
        VG_TERRAIN_SAMPLE_LAYER(2, w[2], uv, albedo[2], normal[2], mask[2])
        VG_TERRAIN_SAMPLE_LAYER(3, w[3], uv, albedo[3], normal[3], mask[3])
    #if defined(_TERRAIN_8_LAYERS)
        VG_TERRAIN_SAMPLE_LAYER(4, w[4], uv, albedo[4], normal[4], mask[4])
        VG_TERRAIN_SAMPLE_LAYER(5, w[5], uv, albedo[5], normal[5], mask[5])
        VG_TERRAIN_SAMPLE_LAYER(6, w[6], uv, albedo[6], normal[6], mask[6])
        VG_TERRAIN_SAMPLE_LAYER(7, w[7], uv, albedo[7], normal[7], mask[7])
    #endif

    #if defined(_TERRAIN_BLEND_HEIGHT)
        // height blend (HDRP TerrainLit): the layers whose height + weight is within the transition of the highest win
        float top = -1e9;
        [unroll] for (int j = 0; j < 8; ++j)
            top = max(top, w[j] > 0.0 ? mask[j].b + w[j] : -1e9);
        float transition = max(_HeightTransition, 1e-5);
        [unroll] for (int m = 0; m < 8; ++m)
            w[m] = w[m] > 0.0 ? max(mask[m].b + w[m] - (top - transition), 0.0) : 0.0;
    #endif
        float sum = 0.0;
        [unroll] for (int s = 0; s < 8; ++s)
            sum += w[s];
        float inv = 1.0 / max(sum, 1e-5);

        VgTerrainSurface o;
        o.albedo = 0.0;
        float3 n = 0.0;
        float4 mk = 0.0;
        [unroll] for (int b = 0; b < 8; ++b)
        {
            float wb = w[b] * inv;
            o.albedo += wb * albedo[b];
            n += wb * normal[b];
            mk += wb * mask[b];
        }
        o.metallic = saturate(mk.r);
        o.occlusion = saturate(mk.g);
        o.smoothness = saturate(mk.a);

        // the heightmap's normal and the flat terrain frame (HDRP ConstructTerrainTangent)
        float3 up = VgTerrainNormal(uv);
    #if defined(_NORMALMAP)
        float4 t = VgTerrainTangent(up);
        float3 bitangent = t.w * cross(up, t.xyz);
        o.normalWS = normalize(t.xyz * n.x + bitangent * n.y + up * max(n.z, 1e-3));
    #else
        o.normalWS = up;
    #endif
        return o;
    }
    ENDHLSL

    SubShader
    {
        PackageRequirements { "com.unity.render-pipelines.universal" }
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            ZWrite On
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex VgResolveVert
            #pragma fragment VgTerrainForwardFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile_fragment _ _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"

            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrAntiFlicker.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DBuffer.hlsl"
            #include "../../ShaderLibrary/VgUrpResolve.hlsl"

            void VgTerrainForwardFragment(VgResolveVaryings tile, out half4 outColor : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
                , out float outDepth : SV_Depth)
            {
                VgUrpSurface s = VgUrpResolvePixel(tile);
                UNITY_SETUP_INSTANCE_ID(s);
                VgTerrainSurface t = VgTerrainBlend(s.uv0);
            #if defined(_DBUFFER)
                // URP decals (DBuffer), as URP's TerrainLit
                half3 decalAlbedo = t.albedo, decalSpecular = 0.0, decalNormal = t.normalWS;
                half decalMetallic = t.metallic, decalOcclusion = t.occlusion, decalSmoothness = t.smoothness;
                ApplyDecal(s.positionCS, decalAlbedo, decalSpecular, decalNormal, decalMetallic, decalOcclusion, decalSmoothness);
                t.albedo = decalAlbedo;
                t.normalWS = decalNormal;
                t.metallic = decalMetallic;
                t.occlusion = decalOcclusion;
                t.smoothness = decalSmoothness;
            #endif

                InputData inputData = (InputData)0;
                inputData.positionWS = s.positionWS;
                inputData.positionCS = s.positionCS;
                inputData.normalWS = t.normalWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(s.positionWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(s.positionWS);
                inputData.fogCoord = InitializeInputDataFog(float4(s.positionWS, 1.0), 0.0);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(s.positionCS);
                inputData.bakedGI = SampleSH(t.normalWS);
                inputData.shadowMask = half4(1.0, 1.0, 1.0, 1.0);

                SurfaceData surface = (SurfaceData)0;
                surface.albedo = t.albedo;
                surface.metallic = t.metallic;
                surface.smoothness = PurrSpecularAA(t.smoothness, t.normalWS);
                surface.occlusion = t.occlusion;
                surface.alpha = 1.0;
                surface.normalTS = float3(0.0, 0.0, 1.0);

                half4 color = UniversalFragmentPBR(inputData, surface);
                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                outColor = half4(color.rgb, 1.0);
            #ifdef _WRITE_RENDERING_LAYERS
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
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
            #pragma vertex VgResolveVert
            #pragma fragment VgDepthOnlyFragment
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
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
            #pragma vertex VgResolveVert
            #pragma fragment VgDepthNormalsFragment
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
            #include "../../ShaderLibrary/VgUrpResolve.hlsl"

            void VgDepthNormalsFragment(VgResolveVaryings tile, out half4 outNormalWS : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
                , out float outDepth : SV_Depth)
            {
                VgUrpSurface s = VgUrpResolvePixel(tile);
                UNITY_SETUP_INSTANCE_ID(s);
                VgTerrainSurface t = VgTerrainBlend(s.uv0);
            #if defined(_GBUFFER_NORMALS_OCT)
                float2 oct = saturate(PackNormalOctQuadEncode(t.normalWS) * 0.5 + 0.5);
                outNormalWS = half4(PackFloat2To888(oct), 0.0);
            #else
                outNormalWS = half4(t.normalWS, 0.0); // alpha: no PURR Reflections on the terrain
            #endif
            #ifdef _WRITE_RENDERING_LAYERS
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
                outDepth = s.depth;
                VgUrpClip(s);
            }
            ENDHLSL
        }

        // the fallback material's base map (views without the visibility buffer, PURR GI's ray-traced scene): the blended
        // albedo over the whole terrain, one full-screen triangle (VirtualGeometryTerrain.RenderBaseMap)
        Pass
        {
            Name "VgTerrainBaseMap"
            Tags { "LightMode" = "VgTerrainBaseMap" }

            ZTest Always ZWrite Off Cull Off

            HLSLPROGRAM
            #pragma vertex BaseMapVert
            #pragma fragment BaseMapFrag

            struct BaseMapVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            BaseMapVaryings BaseMapVert(uint id : SV_VertexID)
            {
                BaseMapVaryings o;
                float2 p = float2((id << 1) & 2, id & 2);
                o.positionCS = float4(p * 2.0 - 1.0, 0.5, 1.0);
                o.uv = p;
            #if UNITY_UV_STARTS_AT_TOP
                o.uv.y = 1.0 - o.uv.y;
            #endif
                return o;
            }

            float4 BaseMapFrag(BaseMapVaryings i) : SV_Target
            {
                VgTerrainSurface t = VgTerrainBlend(i.uv);
                return float4(t.albedo, t.smoothness);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
