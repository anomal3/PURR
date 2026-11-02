#ifndef PURR_UNLIT_INPUT_INCLUDED
#define PURR_UNLIT_INPUT_INCLUDED
// URP's Unlit pass files include UnlitInput.hlsl: this file stands in for it
#define UNIVERSAL_UNLIT_INPUT_INCLUDED

// PURR/Unlit: HDRP Unlit's material (_UnlitColor, _UnlitColorMap, _EmissiveColor, _EmissiveColorMap, _AlphaCutoff,
// _SurfaceType, _BlendMode, HDRP's distortion inputs) on URP's passes, so an HDRP/Unlit material becomes a PURR one by
// switching its shader (PurrMaterialConverter).

// URP's pass files read these names: the HDRP ones stand behind them
#define _BaseMap                _UnlitColorMap
#define sampler_BaseMap         sampler_UnlitColorMap
#define _BaseMap_ST             _UnlitColorMap_ST
#define _BaseMap_TexelSize      _UnlitColorMap_TexelSize
#define _BaseColor              _UnlitColor
#define _Cutoff                 _AlphaCutoff
#define _Surface                _SurfaceType

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/DebugMipmapStreamingMacros.hlsl"

// NOTE: Do not ifdef the properties here as SRP batcher can not handle different layouts.
CBUFFER_START(UnityPerMaterial)
float4 _UnlitColorMap_ST;
float4 _UnlitColorMap_TexelSize;
half4 _UnlitColor;
float4 _EmissiveColor;
float4 _EmissiveColorMap_ST;
half _EmissiveExposureWeight;
half _AlphaCutoff;
half _AlphaRemapMin;
half _AlphaRemapMax;
half _SurfaceType;
half _BlendMode;
// HDRP's distortion (ShaderLibrary/PURR/PurrDistortion.hlsl)
float4 _DistortionVectorMap_ST;
float _DistortionScale;
float _DistortionVectorScale;
float _DistortionVectorBias;
float _DistortionBlurScale;
float _DistortionBlurRemapMin;
float _DistortionBlurRemapMax;
float _DistortionEnable;
float _DistortionDepthTest;
float _DistortionVertexColor;
UNITY_TEXTURE_STREAMING_DEBUG_VARS;
CBUFFER_END

#ifdef UNITY_DOTS_INSTANCING_ENABLED
UNITY_DOTS_INSTANCING_START(MaterialPropertyMetadata)
    UNITY_DOTS_INSTANCED_PROP(float4, _UnlitColor)
    UNITY_DOTS_INSTANCED_PROP(float4, _EmissiveColor)
    UNITY_DOTS_INSTANCED_PROP(float , _AlphaCutoff)
UNITY_DOTS_INSTANCING_END(MaterialPropertyMetadata)

static float4 unity_DOTS_Sampled_UnlitColor;
static float4 unity_DOTS_Sampled_EmissiveColor;
static float  unity_DOTS_Sampled_AlphaCutoff;

void SetupDOTSPurrUnlitMaterialPropertyCaches()
{
    unity_DOTS_Sampled_UnlitColor    = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float4, _UnlitColor);
    unity_DOTS_Sampled_EmissiveColor = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float4, _EmissiveColor);
    unity_DOTS_Sampled_AlphaCutoff   = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _AlphaCutoff);
}

#undef UNITY_SETUP_DOTS_MATERIAL_PROPERTY_CACHES
#define UNITY_SETUP_DOTS_MATERIAL_PROPERTY_CACHES() SetupDOTSPurrUnlitMaterialPropertyCaches()

#define _UnlitColor     unity_DOTS_Sampled_UnlitColor
#define _EmissiveColor  unity_DOTS_Sampled_EmissiveColor
#define _AlphaCutoff    unity_DOTS_Sampled_AlphaCutoff
#endif

// URP 17.6: IsSurfaceTypeTransparent() - the _SURFACE_TYPE_TRANSPARENT keyword or, without it, _Surface (_SurfaceType) > 0
#include "Packages/com.unity.render-pipelines.universal/Shaders/Utils/SurfaceType.hlsl"

TEXTURE2D(_EmissiveColorMap);   SAMPLER(sampler_EmissiveColorMap);

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrExposure.hlsl"

// HDRP Unlit's opacity: the map's alpha remapped, times the colour's
half PurrUnlitAlpha(float2 uv)
{
    half a = SAMPLE_TEXTURE2D(_UnlitColorMap, sampler_UnlitColorMap, uv).a;
    return lerp(_AlphaRemapMin, _AlphaRemapMax, a) * _UnlitColor.a;
}

// the distortion pass's hooks (PurrDistortion.hlsl)
#define PURR_DISTORTION_ALPHA(uv)   PurrUnlitAlpha(uv)
#define PURR_DISTORTION_MAIN_ST     _UnlitColorMap_ST

#endif // PURR_UNLIT_INPUT_INCLUDED
