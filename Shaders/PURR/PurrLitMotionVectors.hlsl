#ifndef PURR_LIT_MOTION_VECTORS_INCLUDED
#define PURR_LIT_MOTION_VECTORS_INCLUDED

// PURR/Lit's MotionVectors and XRMotionVectors passes: URP's ObjectMotionVectors.hlsl (its vertex and fragment) with the
// displacement and the mesh modification of PurrLitInput.hlsl (the previous position gets the same modification, at the
// same time: the previous frame's wind is not known here), and the tessellation (PURR_TESSELLATION: the domain stage's
// position is the previous one too, unless the mesh carries positionOld).

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/UnityInput.hlsl"

#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MotionVectorsCommon.hlsl"

// -------------------------------------
// Structs
struct Attributes
{
    float4 position             : POSITION;
    float3 normalOS             : NORMAL;
    float4 tangentOS            : TANGENT;
    float2 uv                   : TEXCOORD0;
    float3 positionOld          : TEXCOORD4;
#if _ADD_PRECOMPUTED_VELOCITY
    float3 alembicMotionVector  : TEXCOORD5;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct Varyings
{
    float4 positionCS                 : SV_POSITION;
    float4 positionCSNoJitter         : POSITION_CS_NO_JITTER;
    float4 previousPositionCSNoJitter : PREV_POSITION_CS_NO_JITTER;
#if _ALPHATEST_ON || APPLICATION_SPACE_WARP_MOTION_TRANSPARENT
    float2 uv                         : TEXCOORD0;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

// the clip positions of a vertex (object space): the current one jittered as the frame, the previous one from positionOld
Varyings PurrMotionVectorsCore(float3 positionOS, float3 positionOldOS, float3 normalOS, float4 tangentOS, float2 uv, float3 alembicVelocity)
{
    Varyings output = (Varyings)0;

    // the same modification as the depth pass: the current and the previous position (time as is)
    float3 prevOS = positionOldOS;
    float3 prevNormalOS = normalOS;
    float4 prevTangentOS = tangentOS;
#if defined(PURR_VERTEX_MODIFY)
    PurrModifyVertex(positionOS, normalOS, tangentOS, uv);
    PurrModifyVertex(prevOS, prevNormalOS, prevTangentOS, uv);
#endif

    const VertexPositionInputs vertexInput = GetVertexPositionInputs(positionOS);

    #if defined(_ALPHATEST_ON) || APPLICATION_SPACE_WARP_MOTION_TRANSPARENT
        output.uv = TRANSFORM_TEX(uv, _BaseMap);
    #endif

#if defined(APPLICATION_SPACE_WARP_MOTION)
    // We do not need jittered position in ASW
    output.positionCSNoJitter = mul(_NonJitteredViewProjMatrix, mul(UNITY_MATRIX_M, float4(positionOS, 1.0)));
    output.positionCS = output.positionCSNoJitter;
#else
    // Jittered. Match the frame.
    output.positionCS = vertexInput.positionCS;
    output.positionCSNoJitter = mul(_NonJitteredViewProjMatrix, mul(UNITY_MATRIX_M, float4(positionOS, 1.0)));
#endif

    float4 prevPos = (unity_MotionVectorsParams.x == 1) ? float4(prevOS, 1) : float4(positionOS, 1);

#if _ADD_PRECOMPUTED_VELOCITY
    prevPos = prevPos - float4(alembicVelocity, 0);
#endif

    output.previousPositionCSNoJitter = mul(_PrevViewProjMatrix, mul(UNITY_PREV_MATRIX_M, prevPos));

    return output;
}

// -------------------------------------
// Vertex
Varyings PurrMotionVectorsVertex(Attributes input)
{
    Varyings output = (Varyings)0;

    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

#if _ADD_PRECOMPUTED_VELOCITY
    float3 alembicVelocity = input.alembicMotionVector;
#else
    float3 alembicVelocity = float3(0.0, 0.0, 0.0);
#endif
    output = PurrMotionVectorsCore(input.position.xyz, input.positionOld, input.normalOS, input.tangentOS, input.uv, alembicVelocity);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    return output;
}

// -------------------------------------
// Fragment
float4 PurrMotionVectorsFragment(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    #if defined(_ALPHATEST_ON)
        Alpha(SampleAlbedoAlpha(input.uv, TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap)).a, _BaseColor, _Cutoff);
    #endif

    #if defined(LOD_FADE_CROSSFADE)
        LODFadeCrossFade(input.positionCS);
    #endif

    #if defined(APPLICATION_SPACE_WARP_MOTION)
        #if APPLICATION_SPACE_WARP_MOTION_TRANSPARENT
        clip((SampleAlbedoAlpha(input.uv, TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap)).a * _BaseColor.a) - 0.001);
        #endif
        return float4(CalcAswNdcMotionVectorFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter), 1);
    #else
        return float4(CalcNdcMotionVectorFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter), 0, 0);
    #endif
}

#if defined(PURR_TESSELLATION)
#include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/PurrLitTessellation.hlsl"

// the tessellation vertex: the control point as it comes (the position as the previous one too)
PurrTessControlPoint PurrTessVertex(Attributes input)
{
    PurrTessControlPoint output = (PurrTessControlPoint)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    output.positionOS = input.position.xyz;
    output.normalOS = input.normalOS;
    output.tangentOS = input.tangentOS;
    output.uv = input.uv;
    return output;
}

Varyings PurrLitVertexFromTess(PurrTessControlPoint p)
{
    // the domain stage's position: the previous one is the current one (a tessellated mesh has no positionOld)
    Varyings output = PurrMotionVectorsCore(p.positionOS, p.positionOS, p.normalOS, p.tangentOS, p.uv, float3(0.0, 0.0, 0.0));
    UNITY_TRANSFER_INSTANCE_ID(p, output);
    return output;
}
#endif

#endif // PURR_LIT_MOTION_VECTORS_INCLUDED
