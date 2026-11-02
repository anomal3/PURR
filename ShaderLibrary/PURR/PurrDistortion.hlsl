#ifndef PURR_DISTORTION_INCLUDED
#define PURR_DISTORTION_INCLUDED

// PURR Distortion: the "DistortionVectors" pass of PURR/Unlit and PURR/Lit - HDRP's ShaderPassDistortion.hlsl with
// UnlitData.hlsl's distortion: the vector map's RG remapped (x * _DistortionVectorScale + _DistortionVectorBias) times
// _DistortionScale is the screen offset in pixels, its B times _DistortionBlurScale (0..1, remapped to
// _DistortionBlurRemapMin..Max) the blur; encoded as HDRP's EncodeDistortion (offset, 1 "a source", blur) into PURR's
// distortion buffer (Runtime/PURR/Distortion/PurrDistortionPass.cs) with the material's blend mode.
//
// The including shader declares in its UnityPerMaterial: _DistortionVectorMap_ST, _DistortionScale,
// _DistortionVectorScale, _DistortionVectorBias, _DistortionBlurScale, _DistortionBlurRemapMin, _DistortionBlurRemapMax,
// _DistortionEnable, _DistortionDepthTest, _DistortionVertexColor, _AlphaCutoff, and defines PURR_DISTORTION_ALPHA(uv) (the surface's
// alpha for alpha clipping, _ALPHATEST_ON) and PURR_DISTORTION_MAIN_ST (its main texture's tiling / offset).

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

TEXTURE2D(_DistortionVectorMap);
SAMPLER(sampler_DistortionVectorMap);

struct PurrDistortionAttributes
{
    float4 positionOS : POSITION;
    float2 uv         : TEXCOORD0;
    half4 color       : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct PurrDistortionVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv         : TEXCOORD0;
    half4 color       : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

PurrDistortionVaryings PurrDistortionVert(PurrDistortionAttributes input)
{
    PurrDistortionVaryings output = (PurrDistortionVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
    output.uv = input.uv;
    output.color = input.color;
    return output;
}

float4 PurrDistortionFrag(PurrDistortionVaryings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    // the pass is enabled by default (materials that were never set up): Distortion off draws nothing
    if (_DistortionEnable < 0.5)
        discard;

#if defined(_ALPHATEST_ON)
    clip(PURR_DISTORTION_ALPHA(input.uv * PURR_DISTORTION_MAIN_ST.xy + PURR_DISTORTION_MAIN_ST.zw) - _AlphaCutoff);
#endif

    // HDRP's _DistortionDepthTest (ZTest LEqual against the depth buffer there): against the opaque depth here - the
    // distortion buffer has no depth attachment
    if (_DistortionDepthTest > 0.5)
    {
        float sceneDepth = LoadSceneDepth(uint2(input.positionCS.xy));
#if UNITY_REVERSED_Z
        if (input.positionCS.z < sceneDepth)
            discard;
#else
        if (input.positionCS.z > sceneDepth)
            discard;
#endif
    }

    float3 distortion = SAMPLE_TEXTURE2D(_DistortionVectorMap, sampler_DistortionVectorMap, input.uv * _DistortionVectorMap_ST.xy + _DistortionVectorMap_ST.zw).rgb;
    distortion.rg = distortion.rg * _DistortionVectorScale + _DistortionVectorBias;
    float2 offset = distortion.rg * _DistortionScale;
    float blur = saturate(distortion.b * _DistortionBlurScale) * (_DistortionBlurRemapMax - _DistortionBlurRemapMin) + _DistortionBlurRemapMin;

    // PURR (not in HDRP): the vertex colour's alpha weighs the offset and the blur (particles fading their distortion)
    float weight = lerp(1.0, input.color.a, _DistortionVertexColor);
    offset *= weight;
    blur *= weight;

    // HDRP's EncodeDistortion: the blur in alpha for its own blend mode
    return float4(offset, 1.0, blur);
}

#endif // PURR_DISTORTION_INCLUDED
