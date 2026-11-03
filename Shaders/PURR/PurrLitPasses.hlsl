#ifndef PURR_LIT_PASSES_INCLUDED
#define PURR_LIT_PASSES_INCLUDED

// PURR/Lit's fragment entry points: URP Lit's passes (PURR_LIT_FORWARD / PURR_LIT_GBUFFER / PURR_LIT_DEPTH_NORMALS /
// PURR_LIT_SHADOW_CASTER / PURR_LIT_DEPTH_ONLY picks one; PURR_LIT_TRANSPARENT_REFLECTIONS with the depth normals: PURR
// Reflections' transparent receivers) with HDRP's double-sided normals - on a back face the normal is flipped (-1, -1, -1),
// mirrored at the surface (1, 1, -1) or kept (1, 1, 1): _DoubleSidedConstants, as HDRP's material stores it.
// PURR_TESSELLATION (PURR/LitTessellation): each pass's vertex is a pass-through to the hull stage and its domain stage
// (PurrLitTessellation.hlsl) calls the pass's vertex function, see the section at the end.
// The hooks of own shaders (mesh / vertex / surface modification, the PURR_MESH_* channels) are described at the top of
// PurrLitInput.hlsl; the URP pass files call them.

// a detail map without a normal map still needs the tangent frame (URP: _DETAIL)
#if defined(_DETAIL_MAP) && !defined(PURR_LIT_DEPTH_NORMALS)
#define _DETAIL
#endif
// fabric and hair need the tangent frame (silk's anisotropy, the hair strand, the geometric normal)
#if (defined(_PURR_FABRIC_COTTON) || defined(_PURR_FABRIC_SILK) || defined(_PURR_HAIR) || defined(_PURR_HAIR_MARSCHNER)) && !defined(_DETAIL) && defined(PURR_LIT_FORWARD)
#define _DETAIL
#endif

// the URP pass files (their vertex functions call PurrModifyVertex: PURR_VERTEX_MODIFY, their normal maps PURR_NORMAL_*)
#if defined(PURR_LIT_FORWARD) || defined(PURR_LIT_SUBSURFACE)
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
#elif defined(PURR_LIT_GBUFFER)
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitGBufferPass.hlsl"
#elif defined(PURR_LIT_DEPTH_NORMALS)
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitDepthNormalsPass.hlsl"
#elif defined(PURR_LIT_SHADOW_CASTER)
#include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
#elif defined(PURR_LIT_DEPTH_ONLY)
#include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
#endif

#if defined(PURR_TESSELLATION)
#include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitTessellation.hlsl"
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
#if defined(HAVE_SURFACE_MODIFICATION)
    // the surface hook as in the forward pass (PurrLitInput.hlsl): the scattered albedo is the modified one
    ApplySurfaceModification(surfaceData, inputData, inputData.positionWS, normalize(input.normalWS.xyz), input.uv);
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

///////////////////////////////////////////////////////////////////////////////
//                  Tessellation: the vertex stages of the passes            //
///////////////////////////////////////////////////////////////////////////////
// PurrTessVertex: the pass's vertex as a pass-through (PurrTessControlPoint). PurrLitVertexFromTess: the domain stage's
// interpolated control point as the pass's Attributes into its vertex function (the displacement and the mesh modification
// run there, as in a plain vertex)
#if defined(PURR_TESSELLATION)
#if defined(PURR_LIT_FORWARD) || defined(PURR_LIT_SUBSURFACE) || defined(PURR_LIT_GBUFFER)
PurrTessControlPoint PurrTessVertex(Attributes input)
{
    PurrTessControlPoint output;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    output.positionOS = input.positionOS.xyz;
    output.normalOS = input.normalOS;
    output.tangentOS = input.tangentOS;
    output.uv = input.texcoord;
    output.uv1 = input.staticLightmapUV;  // the whole of uv1 / uv2 with PURR_MESH_UV1 / PURR_MESH_UV2
    output.uv2 = input.dynamicLightmapUV;
    PURR_MESH_COPY_UV3(output.uv3, input.purrUV3)
    PURR_MESH_COPY_COLOR(output.color, input.purrColor)
    return output;
}

Varyings PurrLitVertexFromTess(PurrTessControlPoint p)
{
    Attributes input = (Attributes)0;
    UNITY_TRANSFER_INSTANCE_ID(p, input);
    input.positionOS = float4(p.positionOS, 1.0);
    input.normalOS = p.normalOS;
    input.tangentOS = p.tangentOS;
    input.texcoord = p.uv;
    input.staticLightmapUV = p.uv1;
    input.dynamicLightmapUV = p.uv2;
    PURR_MESH_COPY_UV3(input.purrUV3, p.uv3)
    PURR_MESH_COPY_COLOR(input.purrColor, p.color)
#if defined(PURR_LIT_GBUFFER)
    return LitGBufferPassVertex(input);
#else
    return LitPassVertex(input);
#endif
}
#elif defined(PURR_LIT_DEPTH_NORMALS)
PurrTessControlPoint PurrTessVertex(Attributes input)
{
    PurrTessControlPoint output = (PurrTessControlPoint)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    output.positionOS = input.positionOS.xyz;
    output.normalOS = input.normal;
    output.tangentOS = input.tangentOS;
    output.uv = input.texcoord;
    PURR_MESH_COPY(output.uv1, output.uv2, output.uv3, output.color, input.purrUV1, input.purrUV2, input.purrUV3, input.purrColor)
    return output;
}

Varyings PurrLitVertexFromTess(PurrTessControlPoint p)
{
    Attributes input = (Attributes)0;
    UNITY_TRANSFER_INSTANCE_ID(p, input);
    input.positionOS = float4(p.positionOS, 1.0);
    input.normal = p.normalOS;
    input.tangentOS = p.tangentOS;
    input.texcoord = p.uv;
    PURR_MESH_COPY(input.purrUV1, input.purrUV2, input.purrUV3, input.purrColor, p.uv1, p.uv2, p.uv3, p.color)
    return DepthNormalsVertex(input);
}
#elif defined(PURR_LIT_SHADOW_CASTER)
PurrTessControlPoint PurrTessVertex(Attributes input)
{
    PurrTessControlPoint output = (PurrTessControlPoint)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    output.positionOS = input.positionOS.xyz;
    output.normalOS = input.normalOS;
    output.tangentOS = float4(1.0, 0.0, 0.0, 1.0); // not used by the shadow pass (the modification sees a fixed tangent)
    output.uv = input.texcoord;
    PURR_MESH_COPY(output.uv1, output.uv2, output.uv3, output.color, input.purrUV1, input.purrUV2, input.purrUV3, input.purrColor)
    return output;
}

Varyings PurrLitVertexFromTess(PurrTessControlPoint p)
{
    Attributes input = (Attributes)0;
    UNITY_TRANSFER_INSTANCE_ID(p, input);
    input.positionOS = float4(p.positionOS, 1.0);
    input.normalOS = p.normalOS;
    input.texcoord = p.uv;
    PURR_MESH_COPY(input.purrUV1, input.purrUV2, input.purrUV3, input.purrColor, p.uv1, p.uv2, p.uv3, p.color)
    return ShadowPassVertex(input);
}
#elif defined(PURR_LIT_DEPTH_ONLY)
PurrTessControlPoint PurrTessVertex(Attributes input)
{
    PurrTessControlPoint output = (PurrTessControlPoint)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    output.positionOS = input.position.xyz;
    output.normalOS = input.normalOS;
    output.tangentOS = input.tangentOS;
    output.uv = input.texcoord;
    PURR_MESH_COPY(output.uv1, output.uv2, output.uv3, output.color, input.purrUV1, input.purrUV2, input.purrUV3, input.purrColor)
    return output;
}

Varyings PurrLitVertexFromTess(PurrTessControlPoint p)
{
    Attributes input = (Attributes)0;
    UNITY_TRANSFER_INSTANCE_ID(p, input);
    input.position = float4(p.positionOS, 1.0);
    input.normalOS = p.normalOS;
    input.tangentOS = p.tangentOS;
    input.texcoord = p.uv;
    PURR_MESH_COPY(input.purrUV1, input.purrUV2, input.purrUV3, input.purrColor, p.uv1, p.uv2, p.uv3, p.color)
    return DepthOnlyVertex(input);
}
#endif
#endif

#endif
