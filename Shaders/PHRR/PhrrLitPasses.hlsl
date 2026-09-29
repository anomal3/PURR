#ifndef PHRR_LIT_PASSES_INCLUDED
#define PHRR_LIT_PASSES_INCLUDED

// PHRR/Lit's fragment entry points: URP Lit's passes (PHRR_LIT_FORWARD / PHRR_LIT_GBUFFER / PHRR_LIT_DEPTH_NORMALS picks
// one) with HDRP's double-sided normals - on a back face the normal is flipped (-1, -1, -1), mirrored at the surface
// (1, 1, -1) or kept (1, 1, 1): _DoubleSidedConstants, as HDRP's material stores it

// a detail map without a normal map still needs the tangent frame (URP: _DETAIL)
#if defined(_DETAIL_MAP) && !defined(PHRR_LIT_DEPTH_NORMALS)
#define _DETAIL
#endif

#if defined(PHRR_LIT_FORWARD)
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
#elif defined(PHRR_LIT_GBUFFER)
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitGBufferPass.hlsl"
#elif defined(PHRR_LIT_DEPTH_NORMALS)
#include "Packages/com.unity.render-pipelines.universal/Shaders/LitDepthNormalsPass.hlsl"
#endif

#if defined(_DOUBLESIDED_ON)
    #define PHRR_FACE_PARAM , FRONT_FACE_TYPE phrrFace : FRONT_FACE_SEMANTIC
    #if defined(REQUIRES_WORLD_SPACE_TANGENT_INTERPOLATOR)
        // tangent frame (T, B = w cross(N, T), N) -> (c.x T, c.y B, c.z N): T and w change with it
        #define PHRR_DOUBLE_SIDED(input) \
            if (!IS_FRONT_VFACE(phrrFace, true, false)) \
            { \
                input.normalWS *= _DoubleSidedConstants.z; \
                input.tangentWS.xyz *= _DoubleSidedConstants.x; \
                input.tangentWS.w *= _DoubleSidedConstants.x * _DoubleSidedConstants.y * _DoubleSidedConstants.z; \
            }
    #else
        #define PHRR_DOUBLE_SIDED(input) \
            if (!IS_FRONT_VFACE(phrrFace, true, false)) \
                input.normalWS *= _DoubleSidedConstants.z;
    #endif
#else
    #define PHRR_FACE_PARAM
    #define PHRR_DOUBLE_SIDED(input)
#endif

#if defined(PHRR_LIT_FORWARD)
void PhrrLitPassFragment(
    Varyings input
    PHRR_FACE_PARAM
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    PHRR_DOUBLE_SIDED(input)
    LitPassFragment(input, outColor
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}
#elif defined(PHRR_LIT_GBUFFER)
GBufferFragOutput PhrrLitGBufferPassFragment(Varyings input PHRR_FACE_PARAM)
{
    PHRR_DOUBLE_SIDED(input)
    return LitGBufferPassFragment(input);
}
#elif defined(PHRR_LIT_DEPTH_NORMALS)
void PhrrDepthNormalsFragment(
    Varyings input
    PHRR_FACE_PARAM
    , out half4 outNormalWS : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    PHRR_DOUBLE_SIDED(input)
    DepthNormalsFragment(input, outNormalWS
#ifdef _WRITE_RENDERING_LAYERS
        , outRenderingLayers
#endif
    );
}
#endif

#endif
