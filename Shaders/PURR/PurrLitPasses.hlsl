#ifndef PURR_LIT_PASSES_INCLUDED
#define PURR_LIT_PASSES_INCLUDED

// PURR/Lit's fragment entry points: URP Lit's passes (PURR_LIT_FORWARD / PURR_LIT_GBUFFER / PURR_LIT_DEPTH_NORMALS picks
// one; PURR_LIT_TRANSPARENT_REFLECTIONS with it: PURR Reflections' transparent receivers) with HDRP's double-sided normals - on a back face the normal is flipped (-1, -1, -1), mirrored at the surface
// (1, 1, -1) or kept (1, 1, 1): _DoubleSidedConstants, as HDRP's material stores it

// a detail map without a normal map still needs the tangent frame (URP: _DETAIL)
#if defined(_DETAIL_MAP) && !defined(PURR_LIT_DEPTH_NORMALS)
#define _DETAIL
#endif
// fabric and hair need the tangent frame (silk's anisotropy, the hair strand, the geometric normal)
#if (defined(_PURR_FABRIC_COTTON) || defined(_PURR_FABRIC_SILK) || defined(_PURR_HAIR) || defined(_PURR_HAIR_MARSCHNER)) && !defined(_DETAIL) && defined(PURR_LIT_FORWARD)
#define _DETAIL
#endif

#if defined(PURR_LIT_FORWARD) || defined(PURR_LIT_SUBSURFACE)
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
#elif defined(PURR_LIT_GBUFFER)
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitGBufferPass.hlsl"
#elif defined(PURR_LIT_DEPTH_NORMALS)
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitDepthNormalsPass.hlsl"
#endif

#if defined(_DOUBLESIDED_ON)
    #define PURR_FACE_PARAM , FRONT_FACE_TYPE purrFace : FRONT_FACE_SEMANTIC
    #if defined(REQUIRES_WORLD_SPACE_TANGENT_INTERPOLATOR)
        // tangent frame (T, B = w cross(N, T), N) -> (c.x T, c.y B, c.z N): T and w change with it
        #define PURR_DOUBLE_SIDED(input) \
            if (!IS_FRONT_VFACE(purrFace, true, false)) \
            { \
                input.normalWS *= _DoubleSidedConstants.z; \
                input.tangentWS.xyz *= _DoubleSidedConstants.x; \
                input.tangentWS.w *= _DoubleSidedConstants.x * _DoubleSidedConstants.y * _DoubleSidedConstants.z; \
            }
    #else
        #define PURR_DOUBLE_SIDED(input) \
            if (!IS_FRONT_VFACE(purrFace, true, false)) \
                input.normalWS *= _DoubleSidedConstants.z;
    #endif
#else
    #define PURR_FACE_PARAM
    #define PURR_DOUBLE_SIDED(input)
#endif

#if defined(PURR_LIT_FORWARD)
void PurrLitPassFragment(
    Varyings input
    PURR_FACE_PARAM
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
#if defined(_SURFACE_TYPE_TRANSPARENT)
    // PURR Reflections: overlapping transparent receivers draw their frontmost layer only
    PurrReflectionsReceiverClip(input.positionCS);
#endif
    PURR_DOUBLE_SIDED(input)
    LitPassFragment(input, outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}
#elif defined(PURR_LIT_SUBSURFACE)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrSubsurface.hlsl"
// PURR Subsurface Scattering: the forward pass's diffuse lighting once more (UniversalFragmentPBR with PURR_SPLIT_DIFFUSE
// adds it up in purrSplitDiffuse; the rest of its result is unused and compiled out) - divided by the albedo applied after
// the blur: the scattering pass adds post-albedo x (blurred - unblurred) to the colour. Fog scales it as it scaled the
// forward pass's. Pixels without a listed profile or with mask 0 stay out (irradiance 0: the colour stays as it is).
void PurrSubsurfaceFragment(
    Varyings input
    PURR_FACE_PARAM
    , out float4 outIrradiance : SV_Target0
    , out half4 outProfile : SV_Target1)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    PURR_DOUBLE_SIDED(input)

    uint profileIndex = PurrSssProfileIndex(_DiffusionProfileHash);
    half mask = PurrSubsurfaceMask(input.uv);
    clip(profileIndex > 0 && mask > 0.0 ? 1.0 : -1.0);

    SurfaceData surfaceData;
    InitializeStandardLitSurfaceData(input.uv, surfaceData);
#ifdef LOD_FADE_CROSSFADE
    LODFadeCrossFade(input.positionCS);
#endif
    InputData inputData;
    InitializeInputData(input, surfaceData.normalTS, inputData);
#if defined(_DBUFFER)
    ApplyDecalToSurfaceData(input.positionCS, surfaceData, inputData);
#endif
    InitializeBakedGIData(input, inputData);
    surfaceData.smoothness = PurrSpecularAA(surfaceData.smoothness, inputData.normalWS);

    half4 unused = UniversalFragmentPBR(inputData, surfaceData);
    float3 diffuse = MixFog(purrSplitDiffuse, inputData.fogCoord) - MixFog(half3(0.0, 0.0, 0.0), inputData.fogCoord);

    float3 post = PurrSssPostAlbedo(profileIndex, surfaceData.albedo);
    float3 irradiance = diffuse / max(post, 1e-4);
    outIrradiance = float4(PurrSssTag(max(irradiance, 0.0)), mask);
    // the post-scatter albedo as sqrt (precision of dark colours in 8 bits), the profile index in alpha
    outProfile = half4(sqrt(post), (profileIndex + 0.5) / PURR_SSS_PROFILE_COUNT);
}
#elif defined(PURR_LIT_GBUFFER)
GBufferFragOutput PurrLitGBufferPassFragment(Varyings input PURR_FACE_PARAM)
{
    PURR_DOUBLE_SIDED(input)
    return LitGBufferPassFragment(input);
}
#elif defined(PURR_LIT_TRANSPARENT_REFLECTIONS)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
// PURR Reflections' transparent receivers: normal + smoothness (the depth normals pass's output) and the device depth,
// into PURR's own targets with a depth buffer of their own (the frontmost receiver wins; the camera's depth stays as it
// is) - receivers behind the opaque depth are clipped here
void PurrTransparentReflectionsFragment(
    Varyings input
    PURR_FACE_PARAM
    , out half4 outNormalWS : SV_Target0
    , out float outDepth : SV_Target1)
{
    // the instance first: under DOTS instancing (BatchRendererGroup: VGeo) _SurfaceType is the per-instance cache it fills
    UNITY_SETUP_INSTANCE_ID(input);
    clip(_SurfaceType > 0.5 && _ReceivesSSRTransparent > 0.5 ? 1.0 : -1.0);
    float opaqueDepth = LoadSceneDepth((uint2)input.positionCS.xy);
#if UNITY_REVERSED_Z
    clip(input.positionCS.z - opaqueDepth);
#else
    clip(opaqueDepth - input.positionCS.z);
#endif
    PURR_DOUBLE_SIDED(input)
    DepthNormalsFragment(input, outNormalWS);
    outDepth = input.positionCS.z;
}
#elif defined(PURR_LIT_DEPTH_NORMALS)
void PurrDepthNormalsFragment(
    Varyings input
    PURR_FACE_PARAM
    , out half4 outNormalWS : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    PURR_DOUBLE_SIDED(input)
    DepthNormalsFragment(input, outNormalWS
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}
#endif

#endif
