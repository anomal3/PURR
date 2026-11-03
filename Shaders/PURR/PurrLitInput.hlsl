#ifndef PURR_LIT_INPUT_INCLUDED
#define PURR_LIT_INPUT_INCLUDED
// URP 17.6's LitForwardPass.hlsl includes LitInput.hlsl itself: this file stands in for it (its material, its functions)
#define UNIVERSAL_LIT_INPUT_INCLUDED

// PURR/Lit: URP Lit's passes with HDRP Lit's material - the same property names (_BaseColorMap, _MaskMap, _NormalMap,
// _EmissiveColor, _DetailMap, _AlphaCutoff, _SurfaceType, _DoubleSidedEnable ...) and keywords (_NORMALMAP, _MASKMAP,
// _EMISSIVE_COLOR_MAP, _DETAIL_MAP, _ALPHATEST_ON, _DOUBLESIDED_ON), so an HDRP material becomes a PURR one by switching
// its shader. Mask map as in HDRP: R metallic, G ambient occlusion, B detail mask, A smoothness (each remapped).
// Height map, displacement (_HEIGHTMAP, _VERTEX_DISPLACEMENT, _PIXEL_DISPLACEMENT, _TESSELLATION_DISPLACEMENT), normal
// maps in object space (_NormalMapSpace) and the hooks for own shaders (below) are in this file; see PurrLitPasses.hlsl for
// the passes.
//
// Hooks for shaders that inherit PURR/Lit or PURR/LitTessellation (HDRP's LitDataMeshModification / post surface data).
// Recipe: copy PurrLit.shader (or PurrLitTessellation.shader); in every pass, before the PurrLitInput.hlsl include, define
// what the shader uses; declare the functions after PurrLitInput.hlsl (or before it, including it yourself first - it has
// an include guard), before PurrLitPasses.hlsl / PurrLitMotionVectors.hlsl:
//
//   #define HAVE_MESH_MODIFICATION      // PurrAttributesMesh ApplyMeshModification(PurrAttributesMesh input, float3 timeParameters)
//                                       //   object space, before the displacement (timeParameters: _Time.xyz)
//   #define HAVE_VERTEX_MODIFICATION    // void ApplyVertexModification(inout PurrAttributesMesh input, float3 timeParameters)
//                                       //   object space, after the displacement
//   #define PURR_MESH_UV1               // PurrAttributesMesh.uv1 (float4, the mesh's TEXCOORD1) - HDRP's ATTRIBUTES_NEED_TEXCOORD1
//   #define PURR_MESH_UV2               // PurrAttributesMesh.uv2 (float4, TEXCOORD2)              - ATTRIBUTES_NEED_TEXCOORD2
//   #define PURR_MESH_UV3               // PurrAttributesMesh.uv3 (float4, TEXCOORD3)              - ATTRIBUTES_NEED_TEXCOORD3
//   #define PURR_MESH_COLOR             // PurrAttributesMesh.color (float4, the vertex colour)    - ATTRIBUTES_NEED_COLOR
//   #define HAVE_SURFACE_MODIFICATION   // void ApplySurfaceModification(inout SurfaceData surfaceData, inout InputData inputData,
//                                       //   float3 positionWS, half3 normalWS, float2 uv)
//
// The mesh hooks run in every vertex function (forward, subsurface, GBuffer, depth, depth normals, shadows, motion vectors -
// current and previous position - and, with PURR/LitTessellation, on the domain stage's interpolated point, whose control
// points carry uv1..uv3 and the colour too). The modified positionOS, normalOS, tangentOS and uv0 go on into the pass
// (uv0 into the material's UVs); uv1..uv3 and the colour are inputs only (their changes are dropped). PURR_MESH_UV1 /
// PURR_MESH_UV2 widen the forward and GBuffer passes' lightmap UVs to float4 (their xy stay the lightmap UVs: a mesh that
// stores its own data there should not be lightmapped). Without these defines the Attributes of the passes (and URP Lit's,
// which share the pass files) stay as they are.
//
// The surface hook runs in the forward pass (Forward and Forward+), the GBuffer pass (Deferred) and the PURR Subsurface pass,
// after InitializeStandardLitSurfaceData, InitializeInputData and the DBuffer decals, before the baked GI, the specular
// antialiasing and the lighting (HDRP: after the decals in GetSurfaceAndBuiltinData). Change surfaceData.albedo /
// metallic / smoothness / occlusion / emission / alpha and the shading normal inputData.normalWS (world space;
// surfaceData.normalTS is already consumed). positionWS: inputData.positionWS; normalWS: the interpolated vertex normal
// (normalized, after the double-sided flip - the geometric normal); uv: the base map's UV (input.uv, tiled). The
// depth normals pass does not run it (its normals are the material's: a hook that bends the normal shows in the lighting,
// not in SSAO / PURR Reflections), nor do the shadow, depth and meta passes.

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

// PURR: the hooks the URP pass files call (their defaults are in the files; PURR's are these)
#define PURR_VERTEX_MODIFY                                  // PurrModifyVertex in the vertex functions
#define PURR_NORMAL_MAP_TS(uv, scale)       PurrNormalMapSample(uv, scale)
#define PURR_NORMAL_TS_TO_WS(normalTS, tbn) PurrNormalTSToWS(normalTS, tbn)
// PURR: pixel displacement is URP's parallax (the view direction in tangent space, ApplyPerPixelDisplacement)
#if defined(_PIXEL_DISPLACEMENT)
#define _PARALLAXMAP
#endif

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonMaterial.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ParallaxMapping.hlsl" // as LitInput.hlsl: GetViewDirectionTangentSpace for pixel displacement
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
half _NormalMapSpace;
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
// Height map and displacement (HDRP's: _HeightAmplitude / _HeightCenter are computed by PurrLitShaderGUI from the MinMax or
// Amplitude parametrization, or the Pixel amplitude; the amplitudes in metres, the offset in centimetres)
float _HeightAmplitude;
float _HeightCenter;
float _HeightOffset;
float _HeightMin;
float _HeightMax;
float _HeightTessAmplitude;
float _HeightTessCenter;
float _HeightPoMAmplitude;
float _DisplacementMode;
float _DisplacementLockObjectScale;
float _DisplacementLockTilingScale;
// Tessellation (PURR/LitTessellation)
float _TessellationMode;
float _TessellationFactor;
float _TessellationFactorMinDistance;
float _TessellationFactorMaxDistance;
float _TessellationFactorTriangleSize;
float _TessellationShapeFactor;
float _TessellationBackFaceCullEpsilon;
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
TEXTURE2D(_NormalMapOS);  SAMPLER(sampler_NormalMapOS);
TEXTURE2D(_HeightMap);  SAMPLER(sampler_HeightMap);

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

// PURR: the normal map as sampled: tangent space (_NormalMap, scaled) or, with _NormalMapSpace ObjectSpace, the object-space
// normal map (_NormalMapOS; HDRP forbids its scale). Object space: the surface's normalTS holds the object-space normal
// (PurrNormalTSToWS transforms it), so no detail normal is blended in (HDRP's detail normal lives in tangent space)
half3 PurrNormalMapSample(float2 uv, half scale)
{
    if (_NormalMapSpace > 0.5)
        return UnpackNormalRGB(SAMPLE_TEXTURE2D(_NormalMapOS, sampler_NormalMapOS, uv), 1.0);
    return UnpackNormalScale(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv), scale);
}

// PURR: the normal of a sampled normal map in world space (URP's TransformTangentToWorld, or object to world)
half3 PurrNormalTSToWS(half3 normalTS, half3x3 tangentToWorld)
{
    if (_NormalMapSpace > 0.5)
        return TransformObjectToWorldNormal(normalTS);
    return TransformTangentToWorld(normalTS, tangentToWorld);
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
    half3 normalTS = PurrNormalMapSample(uv, _NormalScale);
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
    if (_NormalMapSpace < 0.5) // PURR: not in object space (see PurrNormalMapSample)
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

///////////////////////////////////////////////////////////////////////////////
//                  Displacement (HDRP's LitDataDisplacement.hlsl)            //
///////////////////////////////////////////////////////////////////////////////

// HDRP's Lock Tiling Scale: the height x 2 / (|tiling x| + |tiling y|) of the base map
float PurrHeightTileScale()
{
    float2 tiling = abs(_BaseColorMap_ST.xy);
    return (_DisplacementLockTilingScale > 0.5 && tiling.x + tiling.y > 0.0) ? 2.0 / (tiling.x + tiling.y) : 1.0;
}

// the scale of the object's x axis (HDRP's GetDisplacementObjectScale): Lock Object Scale keeps the height in the object
float PurrObjectScale()
{
    return max(length(float3(UNITY_MATRIX_M._m00, UNITY_MATRIX_M._m01, UNITY_MATRIX_M._m02)), 1e-4);
}

// the height in metres of the vertex at texcoord (UV0; the height map uses the base map's tiling): (value - center) x
// amplitude + offset; 0 without a height map. Vertex and tessellation displacement (HDRP's ComputePerVertexDisplacement)
float PurrDisplacementMeters(float2 texcoord)
{
#if defined(_HEIGHTMAP)
    float2 uv = texcoord * _BaseColorMap_ST.xy + _BaseColorMap_ST.zw;
    float height = (SAMPLE_TEXTURE2D_LOD(_HeightMap, sampler_HeightMap, uv, 0).r - _HeightCenter) * _HeightAmplitude;
    return (height + _HeightOffset * 0.01) * PurrHeightTileScale();
#else
    return 0.0;
#endif
}

// displaces the object-space position along the normal: with Lock Object Scale the height is in object units (it grows with
// the object), else it is the same in the world (HDRP's objectScale)
void PurrDisplaceVertex(inout float3 positionOS, float3 normalOS, float2 texcoord)
{
    float height = PurrDisplacementMeters(texcoord);
    if (_DisplacementLockObjectScale < 0.5)
        height /= PurrObjectScale();
    positionOS += normalOS * height;
}

// Pixel displacement: parallax occlusion mapping (HDRP's ApplyPerPixelDisplacement, URP's ApplyPerPixelDisplacement hook).
// The height map 1 is the top, 0 the bottom, the depth is the amplitude (metres) and one metre is one UV0 unit (the base map's
// tiling scales it); the linear search and the interpolation between its last two samples
void ApplyPerPixelDisplacement(half3 viewDirTS, inout float2 uv)
{
#if defined(_PIXEL_DISPLACEMENT) && defined(_HEIGHTMAP)
    const int kSteps = 16;
    float depth = abs(_HeightAmplitude) * PurrHeightTileScale();
    // the ray goes into the surface: -V in the tangent plane, per unit of depth (the uv of the tile)
    float2 uvPerDepth = -viewDirTS.xy / max(viewDirTS.z, 0.1) * _BaseColorMap_ST.xy;
    float stepH = 1.0 / kSteps;
    float2 uvStep = uvPerDepth * depth * stepH;

    float rayH = 1.0;
    float2 cur = uv;
    float curH = SAMPLE_TEXTURE2D_LOD(_HeightMap, sampler_HeightMap, cur, 0).r;
    float2 prev = cur;
    float prevH = curH;
    float prevRay = rayH;
    for (int i = 0; i < kSteps && curH < rayH; ++i)
    {
        prev = cur;
        prevH = curH;
        prevRay = rayH;
        rayH -= stepH;
        cur += uvStep;
        curH = SAMPLE_TEXTURE2D_LOD(_HeightMap, sampler_HeightMap, cur, 0).r;
    }
    float before = prevH - prevRay;
    float after = curH - rayH;
    float denom = before - after;
    float t = abs(denom) > 1e-5 ? saturate(before / denom) : 1.0;
    uv = lerp(prev, cur, t);
#endif
}

// PURR's mesh modification (HDRP's AttributesMesh / ApplyMeshModification, ApplyVertexModification): the attributes of the
// vertex stage in object space - see the recipe at the top of this file. uv1..uv3 and color exist with their PURR_MESH_*
// defines only (HDRP's AttributesMesh has them with ATTRIBUTES_NEED_TEXCOORD1..3 / ATTRIBUTES_NEED_COLOR).
struct PurrAttributesMesh
{
    float3 positionOS;
    float3 normalOS;
    float4 tangentOS;   // w: the sign
    float2 uv0;
#if defined(PURR_MESH_UV1)
    float4 uv1;
#endif
#if defined(PURR_MESH_UV2)
    float4 uv2;
#endif
#if defined(PURR_MESH_UV3)
    float4 uv3;
#endif
#if defined(PURR_MESH_COLOR)
    float4 color;
#endif
};

#if defined(HAVE_MESH_MODIFICATION)
PurrAttributesMesh ApplyMeshModification(PurrAttributesMesh input, float3 timeParameters);
#endif
#if defined(HAVE_VERTEX_MODIFICATION)
void ApplyVertexModification(inout PurrAttributesMesh input, float3 timeParameters);
#endif
#if defined(HAVE_SURFACE_MODIFICATION)
void ApplySurfaceModification(inout SurfaceData surfaceData, inout InputData inputData, float3 positionWS, half3 normalWS, float2 uv);
#endif

// the mesh's extra channels as PurrModifyVertex's trailing arguments: a pass calls PurrModifyVertex(..., texcoord
// PURR_MESH_ARGS(uv1, uv2, uv3, color)) with its Attributes' fields; the ones without their PURR_MESH_* define are dropped
// (their fields need not exist)
#if defined(PURR_MESH_UV1)
    #define PURR_MESH_ARG_UV1(x) , x
    #define PURR_MESH_COPY_UV1(dst, src) dst = src;
#else
    #define PURR_MESH_ARG_UV1(x)
    #define PURR_MESH_COPY_UV1(dst, src)
#endif
#if defined(PURR_MESH_UV2)
    #define PURR_MESH_ARG_UV2(x) , x
    #define PURR_MESH_COPY_UV2(dst, src) dst = src;
#else
    #define PURR_MESH_ARG_UV2(x)
    #define PURR_MESH_COPY_UV2(dst, src)
#endif
#if defined(PURR_MESH_UV3)
    #define PURR_MESH_ARG_UV3(x) , x
    #define PURR_MESH_COPY_UV3(dst, src) dst = src;
#else
    #define PURR_MESH_ARG_UV3(x)
    #define PURR_MESH_COPY_UV3(dst, src)
#endif
#if defined(PURR_MESH_COLOR)
    #define PURR_MESH_ARG_COLOR(x) , x
    #define PURR_MESH_COPY_COLOR(dst, src) dst = src;
#else
    #define PURR_MESH_ARG_COLOR(x)
    #define PURR_MESH_COPY_COLOR(dst, src)
#endif
#define PURR_MESH_ARGS(uv1, uv2, uv3, color) PURR_MESH_ARG_UV1(uv1) PURR_MESH_ARG_UV2(uv2) PURR_MESH_ARG_UV3(uv3) PURR_MESH_ARG_COLOR(color)
// copies the extra channels between two structs (the tessellation control point and a pass's Attributes)
#define PURR_MESH_COPY(dstUv1, dstUv2, dstUv3, dstColor, srcUv1, srcUv2, srcUv3, srcColor) \
    PURR_MESH_COPY_UV1(dstUv1, srcUv1) PURR_MESH_COPY_UV2(dstUv2, srcUv2) PURR_MESH_COPY_UV3(dstUv3, srcUv3) PURR_MESH_COPY_COLOR(dstColor, srcColor)

// called by the URP pass files' vertex functions (PURR_VERTEX_MODIFY): the mesh modification, then the vertex displacement,
// then the vertex modification. The modified uv0 is written back into texcoord; the extra channels are inputs only.
void PurrModifyVertex(inout float3 positionOS, inout float3 normalOS, inout float4 tangentOS, inout float2 texcoord
#if defined(PURR_MESH_UV1)
    , float4 uv1
#endif
#if defined(PURR_MESH_UV2)
    , float4 uv2
#endif
#if defined(PURR_MESH_UV3)
    , float4 uv3
#endif
#if defined(PURR_MESH_COLOR)
    , float4 color
#endif
    )
{
    PurrAttributesMesh v;
    v.positionOS = positionOS;
    v.normalOS = normalOS;
    v.tangentOS = tangentOS;
    v.uv0 = texcoord;
#if defined(PURR_MESH_UV1)
    v.uv1 = uv1;
#endif
#if defined(PURR_MESH_UV2)
    v.uv2 = uv2;
#endif
#if defined(PURR_MESH_UV3)
    v.uv3 = uv3;
#endif
#if defined(PURR_MESH_COLOR)
    v.color = color;
#endif

#if defined(HAVE_MESH_MODIFICATION)
    v = ApplyMeshModification(v, _Time.xyz);
#endif
#if defined(_VERTEX_DISPLACEMENT)
    PurrDisplaceVertex(v.positionOS, v.normalOS, texcoord); // the height map at the mesh's uv0
#endif
#if defined(HAVE_VERTEX_MODIFICATION)
    ApplyVertexModification(v, _Time.xyz);
#endif

    positionOS = v.positionOS;
    normalOS = v.normalOS;
    tangentOS = v.tangentOS;
    texcoord = v.uv0;
}

// PURR Distortion: the DistortionVectors pass's hooks (PurrDistortion.hlsl) - the base map's alpha for alpha clipping
#define PURR_DISTORTION_ALPHA(uv)   (SAMPLE_TEXTURE2D(_BaseColorMap, sampler_BaseColorMap, uv).a * _BaseColor.a)
#define PURR_DISTORTION_MAIN_ST     _BaseColorMap_ST

#endif
