// PURR Fog (Runtime/PURR/Fog/PurrFogPass.cs): HDRP's fog without volumetrics - height fog's optical depth along the view
// ray (Core's OpticalDepthHeightFog), lit by the sky cubemap's colour in the view direction at a mip that sharpens with the
// distance (Uncharted 4's mip sky fog), pre-exposed with PURR's exposure. Hidden/PURR/Fog applies it to the opaque objects
// and the sky before the transparent ones; transparent surfaces fog themselves in their forward passes
// (PurrFogTransparent after URP's MixFog), as HDRP's transparent materials do.
#ifndef PURR_FOG_INCLUDED
#define PURR_FOG_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/VolumeRendering.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ImageBasedLighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Input.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrExposure.hlsl"

float4 _PurrFogParams0; // x: extinction at the base (1 / mean free path; 0: no fog for this camera), y: base height, z: 1 / scale height, w: scale height
float4 _PurrFogParams1; // x: max fog distance, y: mip fog near, z: 1 / (mip fog far - near), w: mip fog max mip
float4 _PurrFogColor;   // rgb: the tint (sky colour) or the colour, w: 1 = sky colour

// the fog between the camera and a point at a distance in a (normalised) direction: rgb the in-scattered light
// (pre-exposed), a the transmittance
float4 PurrFogEvaluate(float3 dir, float distance)
{
    if (_PurrFogParams0.x <= 0.0)
        return float4(0.0, 0.0, 0.0, 1.0);
    float opticalDepth = OpticalDepthHeightFog(_PurrFogParams0.x, _PurrFogParams0.y, _PurrFogParams0.zw, dir.y, _WorldSpaceCameraPos.y, distance);
    float transmittance = TransmittanceFromOpticalDepth(opticalDepth);

    float3 fogColor = _PurrFogColor.rgb;
    if (_PurrFogColor.w > 0.0)
    {
        float mip = (1.0 - _PurrFogParams1.w * saturate((distance - _PurrFogParams1.y) * _PurrFogParams1.z)) * UNITY_SPECCUBE_LOD_STEPS;
        half4 encoded = SAMPLE_TEXTURECUBE_LOD(_GlossyEnvironmentCubeMap, sampler_GlossyEnvironmentCubeMap, dir, mip);
        fogColor *= DecodeHDREnvironment(encoded, _GlossyEnvironmentCubeMap_HDR);
    }
    return float4(fogColor * PurrExposure() * (1.0 - transmittance), transmittance);
}

// A transparent surface's colour (its forward pass's, before the alpha is output) seen through the fog in front of it:
// dimmed by the fog's transmittance plus the fog's light (times the alpha when premultiplied - the background behind the
// surface has its own fog). Opaque, alpha-modulating (multiply) surfaces: unchanged.
half3 PurrFogTransparent(half3 color, half alpha, float3 positionWS)
{
#if defined(_SURFACE_TYPE_TRANSPARENT) && !defined(_ALPHAMODULATE_ON)
    float3 toPixel = positionWS - _WorldSpaceCameraPos;
    float distance = length(toPixel);
    float4 fog = PurrFogEvaluate(toPixel / max(distance, 1e-4), distance);
    #if defined(_ALPHAPREMULTIPLY_ON)
    fog.rgb *= alpha;
    #endif
    color = half3(color * fog.a + fog.rgb);
#endif
    return color;
}

// the same from the fragment's clip-space position (passes without a world position)
half3 PurrFogTransparentCS(half3 color, half alpha, float4 positionCS)
{
#if defined(_SURFACE_TYPE_TRANSPARENT) && !defined(_ALPHAMODULATE_ON)
    color = PurrFogTransparent(color, alpha, ComputeWorldSpacePosition(GetNormalizedScreenSpaceUV(positionCS), positionCS.z, UNITY_MATRIX_I_VP));
#endif
    return color;
}

#endif
