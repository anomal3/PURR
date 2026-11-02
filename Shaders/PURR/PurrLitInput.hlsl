#ifndef PURR_LIT_INPUT_INCLUDED
#define PURR_LIT_INPUT_INCLUDED
// URP 17.6's LitForwardPass.hlsl includes LitInput.hlsl itself: this file stands in for it (its material, its functions)
#define UNIVERSAL_LIT_INPUT_INCLUDED

// PURR/Lit: URP Lit's passes with HDRP Lit's material - the same property names (_BaseColorMap, _MaskMap, _NormalMap,
// _EmissiveColor, _DetailMap, _AlphaCutoff, _SurfaceType, _DoubleSidedEnable ...) and keywords (_NORMALMAP, _MASKMAP,
// _EMISSIVE_COLOR_MAP, _DETAIL_MAP, _ALPHATEST_ON, _DOUBLESIDED_ON), so an HDRP material becomes a PURR one by switching
// its shader. Mask map as in HDRP: R metallic, G ambient occlusion, B detail mask, A smoothness (each remapped).

// URP's pass files read these names: the HDRP ones stand behind them
#define _BaseMap                _BaseColorMap
#define sampler_BaseMap         sampler_BaseColorMap
#define _BaseMap_ST             _BaseColorMap_ST
#define _BaseMap_TexelSize      _BaseColorMap_TexelSize
#define _BumpMap                _NormalMap
#define sampler_BumpMap         sampler_NormalMap
#define _BumpScale              _NormalScale
#define _EmissionMap            _EmissiveColorMap
#define sampler_EmissionMap     sampler_EmissiveColorMap
#define _Cutoff                 _AlphaCutoff
#define _Surface                _SurfaceType

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonMaterial.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DBuffer.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/DebugMipmapStreamingMacros.hlsl"

// NOTE: Do not ifdef the properties here as SRP batcher can not handle different layouts.
CBUFFER_START(UnityPerMaterial)
float4 _BaseColorMap_ST;
float4 _BaseColorMap_TexelSize;
float4 _DetailMap_ST;
half4 _BaseColor;
half4 _EmissiveColor;
float4 _DoubleSidedConstants;
half _AlphaCutoff;
half _Metallic;
half _Smoothness;
half _MetallicRemapMin;
half _MetallicRemapMax;
half _SmoothnessRemapMin;
half _SmoothnessRemapMax;
half _AORemapMin;
half _AORemapMax;
half _NormalScale;
half _DetailAlbedoScale;
half _DetailNormalScale;
half _DetailSmoothnessScale;
half _AlbedoAffectEmissive;
half _EmissiveExposureWeight;
half _LinkDetailsWithBase;
half _SurfaceType;
half _ReceivesSSRTransparent;
float _DiffusionProfileHash;
half _SubsurfaceMask;
half _Thickness;
float4 _ThicknessRemap;
// Material Types Fabric / Hair (PurrFabricHair.hlsl)
half4 _SpecularColor;
half4 _SecondarySpecularColor;
half4 _TransmissionColor;
half _Anisotropy;
half _SpecularShift;
half _SecondarySpecularShift;
half _SecondarySmoothness;
half _RimTransmissionIntensity;
half _CuticleAngle;
half _RadialSmoothness;
half _HairScatter;
// PURR Distortion: HDRP Lit's distortion (ShaderLibrary/PURR/PurrDistortion.hlsl)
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
    UNITY_DOTS_INSTANCED_PROP(float4, _BaseColor)
    UNITY_DOTS_INSTANCED_PROP(float4, _EmissiveColor)
    UNITY_DOTS_INSTANCED_PROP(float , _AlphaCutoff)
    UNITY_DOTS_INSTANCED_PROP(float , _Metallic)
    UNITY_DOTS_INSTANCED_PROP(float , _Smoothness)
    UNITY_DOTS_INSTANCED_PROP(float , _SurfaceType)
UNITY_DOTS_INSTANCING_END(MaterialPropertyMetadata)

static float4 unity_DOTS_Sampled_BaseColor;
static float4 unity_DOTS_Sampled_EmissiveColor;
static float  unity_DOTS_Sampled_AlphaCutoff;
static float  unity_DOTS_Sampled_Metallic;
static float  unity_DOTS_Sampled_Smoothness;
static float  unity_DOTS_Sampled_SurfaceType;

void SetupDOTSPurrLitMaterialPropertyCaches()
{
    unity_DOTS_Sampled_BaseColor     = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float4, _BaseColor);
    unity_DOTS_Sampled_EmissiveColor = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float4, _EmissiveColor);
    unity_DOTS_Sampled_AlphaCutoff   = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _AlphaCutoff);
    unity_DOTS_Sampled_Metallic      = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _Metallic);
    unity_DOTS_Sampled_Smoothness    = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _Smoothness);
    unity_DOTS_Sampled_SurfaceType   = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _SurfaceType);
}

#undef UNITY_SETUP_DOTS_MATERIAL_PROPERTY_CACHES
#define UNITY_SETUP_DOTS_MATERIAL_PROPERTY_CACHES() SetupDOTSPurrLitMaterialPropertyCaches()

#define _BaseColor      unity_DOTS_Sampled_BaseColor
#define _EmissiveColor  unity_DOTS_Sampled_EmissiveColor
#define _AlphaCutoff    unity_DOTS_Sampled_AlphaCutoff
#define _Metallic       unity_DOTS_Sampled_Metallic
#define _Smoothness     unity_DOTS_Sampled_Smoothness
#define _SurfaceType    unity_DOTS_Sampled_SurfaceType
#endif

// URP 17.6: IsSurfaceTypeTransparent() - the _SURFACE_TYPE_TRANSPARENT keyword or, without it, _Surface (_SurfaceType) > 0
#include "Packages/com.unity.render-pipelines.universal/Shaders/Utils/SurfaceType.hlsl"

TEXTURE2D(_MaskMap);    SAMPLER(sampler_MaskMap);
TEXTURE2D(_DetailMap);  SAMPLER(sampler_DetailMap);
TEXTURE2D(_SubsurfaceMaskMap);  SAMPLER(sampler_SubsurfaceMaskMap);
TEXTURE2D(_ThicknessMap);  SAMPLER(sampler_ThicknessMap);

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrExposure.hlsl"
#if defined(_MATERIAL_FEATURE_TRANSMISSION)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrSubsurface.hlsl"
#endif

// the detail map as HDRP reads it: R albedo, G normal Y, B smoothness, A normal X (albedo and smoothness as -1..1
// overlays around 0.5)
half4 SamplePurrDetail(float2 uv)
{
#if defined(_DETAIL_MAP)
    // HDRP's "Lock to Base Tiling/Offset" (_LinkDetailsWithBase, on by default): the detail's tiling on top of the base's
    float2 detailUv = _LinkDetailsWithBase > 0.5 ? uv : (uv - _BaseColorMap_ST.zw) / _BaseColorMap_ST.xy;
    return SAMPLE_TEXTURE2D(_DetailMap, sampler_DetailMap, detailUv * _DetailMap_ST.xy + _DetailMap_ST.zw);
#else
    return half4(0.5, 0.5, 0.5, 0.5);
#endif
}

half3 PurrDetailNormalTS(half4 detail)
{
    // HDRP packs the detail normal like DXT5nm: x in alpha, y in green
    return UnpackNormalAG(detail, _DetailNormalScale);
}

half PurrDetailMask(float2 uv)
{
#if defined(_DETAIL_MAP) && defined(_MASKMAP)
    return SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, uv).b;
#else
    return half(1.0);
#endif
}

// URP's name: every URP Lit pass (forward, GBuffer, meta) builds its SurfaceData here
inline void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData outSurfaceData)
{
    half4 baseColor = SAMPLE_TEXTURE2D(_BaseColorMap, sampler_BaseColorMap, uv) * _BaseColor;
    outSurfaceData.alpha = AlphaDiscard(baseColor.a, _AlphaCutoff);
    half3 albedo = baseColor.rgb;

#if defined(_MASKMAP)
    half4 mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, uv);
    half metallic = lerp(_MetallicRemapMin, _MetallicRemapMax, mask.r);
    half occlusion = lerp(_AORemapMin, _AORemapMax, mask.g);
    half detailMask = mask.b;
    half smoothness = lerp(_SmoothnessRemapMin, _SmoothnessRemapMax, mask.a);
#else
    half metallic = _Metallic;
    half occlusion = half(1.0);
    half detailMask = half(1.0);
    half smoothness = _Smoothness;
#endif

#if defined(_NORMALMAP)
    half3 normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv), _NormalScale);
#else
    half3 normalTS = half3(0.0, 0.0, 1.0);
#endif

#if defined(_DETAIL_MAP)
    // HDRP's detail: overlays on albedo and smoothness, the normal blended in (LitDataIndividualLayer.hlsl)
    half4 detail = SamplePurrDetail(uv);
    half detailAlbedo = detail.r * 2.0 - 1.0;
    half albedoSpeed = saturate(abs(detailAlbedo) * _DetailAlbedoScale);
    half3 overlay = lerp(sqrt(albedo), detailAlbedo < 0.0 ? half3(0.0, 0.0, 0.0) : half3(1.0, 1.0, 1.0), albedoSpeed * albedoSpeed);
    albedo = lerp(albedo, saturate(overlay * overlay), detailMask);
    half detailSmoothness = detail.b * 2.0 - 1.0;
    half smoothnessSpeed = saturate(abs(detailSmoothness) * _DetailSmoothnessScale);
    half smoothnessOverlay = lerp(smoothness, detailSmoothness < 0.0 ? 0.0 : 1.0, smoothnessSpeed);
    smoothness = lerp(smoothness, saturate(smoothnessOverlay), detailMask);
    normalTS = lerp(normalTS, BlendNormalRNM(normalTS, normalize(PurrDetailNormalTS(detail))), detailMask);
#endif

    outSurfaceData.albedo = AlphaModulate(albedo, outSurfaceData.alpha);
    outSurfaceData.metallic = metallic;
    outSurfaceData.specular = half3(0.0, 0.0, 0.0);
    outSurfaceData.smoothness = smoothness;
    outSurfaceData.normalTS = normalTS;
    outSurfaceData.occlusion = occlusion;

    // HDRP's emission: the color (with its intensity) x the map, optionally x albedo; pre-exposed like the lights by the
    // exposure weight (0: the value as is on screen)
    half3 emission = _EmissiveColor.rgb * lerp(half3(1.0, 1.0, 1.0), baseColor.rgb, _AlbedoAffectEmissive);
#if defined(_EMISSIVE_COLOR_MAP)
    emission *= SAMPLE_TEXTURE2D(_EmissiveColorMap, sampler_EmissiveColorMap, uv).rgb;
#endif
    outSurfaceData.emission = emission * lerp(1.0, PurrExposure(), _EmissiveExposureWeight);

    outSurfaceData.clearCoatMask = half(0.0);
    outSurfaceData.clearCoatSmoothness = half(0.0);

#if defined(_MATERIAL_FEATURE_TRANSMISSION)
    // HDRP Lit's thickness: the map remapped by Thickness Remap, else the value; the profile maps 0..1 to mm
#if defined(_THICKNESSMAP)
    float thickness = lerp(_ThicknessRemap.x, _ThicknessRemap.y, SAMPLE_TEXTURE2D(_ThicknessMap, sampler_ThicknessMap, uv).r);
#else
    float thickness = _Thickness;
#endif
    PurrSetupTransmission(_DiffusionProfileHash, thickness);
#endif
}

// PURR Reflections: the smoothness the depth normals pass writes into the normals texture's alpha (the mask map's,
// remapped; the detail map's overlay is left out) and the transparent receivers (HDRP's Receive SSR Transparent)
#define PURR_DEPTH_NORMALS_SMOOTHNESS
half PurrDepthNormalsSmoothness(float2 uv)
{
#if defined(_MASKMAP)
    return lerp(_SmoothnessRemapMin, _SmoothnessRemapMax, SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, uv).a);
#else
    return _Smoothness;
#endif
}
#define PURR_TRANSPARENT_REFLECTIONS (_ReceivesSSRTransparent > 0.5)

// HDRP Lit's subsurface mask: the material's value x the map's red channel (Material Type Subsurface Scattering)
half PurrSubsurfaceMask(float2 uv)
{
    half mask = _SubsurfaceMask;
#if defined(_SUBSURFACE_MASK_MAP)
    mask *= SAMPLE_TEXTURE2D(_SubsurfaceMaskMap, sampler_SubsurfaceMaskMap, uv).r;
#endif
    return mask;
}

// URP Lit's parallax (not in PURR/Lit)
void ApplyPerPixelDisplacement(half3 viewDirTS, inout float2 uv)
{
}

// PURR Distortion: the DistortionVectors pass's hooks (PurrDistortion.hlsl) - the base map's alpha for alpha clipping
#define PURR_DISTORTION_ALPHA(uv)   (SAMPLE_TEXTURE2D(_BaseColorMap, sampler_BaseColorMap, uv).a * _BaseColor.a)
#define PURR_DISTORTION_MAIN_ST     _BaseColorMap_ST

#endif
