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

// PURR Volumetric Fog (PurrVolumetricFog.compute): the fog integrated over a froxel grid up to the volumetric range -
// in-scattered light (pre-exposed) and transmittance at each slice's far end
TEXTURE3D(_PurrVolFogTexture);
SAMPLER(sampler_PurrVolFogTexture);
float4 _PurrVolFogParams;   // x: 1 = volumetric fog for this camera, y: its range (m), z: slices, w: unused
float4 _PurrVolFogEncodeP;  // EncodeLogarithmicDepthGeneralized parameters of the slices
float4 _PurrVolFogUV;       // xy: screen uv -> grid uv (the grid covers whole 8 x 8 pixel columns)

// the analytic fog's light over a ray interval of the given transmittance, at a distance (the sky colour's mip)
float3 PurrFogLight(float3 dir, float distance, float transmittance)
{
    float3 fogColor = _PurrFogColor.rgb;
    if (_PurrFogColor.w > 0.0)
    {
        float mip = (1.0 - _PurrFogParams1.w * saturate((distance - _PurrFogParams1.y) * _PurrFogParams1.z)) * UNITY_SPECCUBE_LOD_STEPS;
        half4 encoded = SAMPLE_TEXTURECUBE_LOD(_GlossyEnvironmentCubeMap, sampler_GlossyEnvironmentCubeMap, dir, mip);
        fogColor *= DecodeHDREnvironment(encoded, _GlossyEnvironmentCubeMap_HDR);
    }
    return fogColor * PurrExposure() * (1.0 - transmittance);
}

float PurrFogOpticalDepth(float3 dir, float distance)
{
    return OpticalDepthHeightFog(_PurrFogParams0.x, _PurrFogParams0.y, _PurrFogParams0.zw, dir.y, _WorldSpaceCameraPos.y, distance);
}

// the fog between the camera and a point at a distance in a (normalised) direction: rgb the in-scattered light
// (pre-exposed), a the transmittance
float4 PurrFogEvaluate(float3 dir, float distance)
{
    if (_PurrFogParams0.x <= 0.0)
        return float4(0.0, 0.0, 0.0, 1.0);
    float transmittance = TransmittanceFromOpticalDepth(PurrFogOpticalDepth(dir, distance));
    return float4(PurrFogLight(dir, distance, transmittance), transmittance);
}

// the same at a screen position (uv of the camera's target): PURR Volumetric Fog up to its range where it runs, the
// analytic fog beyond
float4 PurrFogEvaluateScreen(float2 screenUV, float3 dir, float distance)
{
    if (_PurrFogParams0.x <= 0.0)
        return float4(0.0, 0.0, 0.0, 1.0);
    if (_PurrVolFogParams.x <= 0.0)
        return PurrFogEvaluate(dir, distance);

    float dv = min(distance, _PurrVolFogParams.y);
    float slices = _PurrVolFogParams.z;
    float s = EncodeLogarithmicDepthGeneralized(dv, _PurrVolFogEncodeP) * slices; // texel i holds the fog up to slice i's end (s = i + 1)
    float3 uvw = float3(saturate(screenUV) * _PurrVolFogUV.xy, (max(s, 1.0) - 0.5) / slices);
    float4 v = SAMPLE_TEXTURE3D_LOD(_PurrVolFogTexture, sampler_PurrVolFogTexture, uvw, 0);
    v = lerp(float4(0.0, 0.0, 0.0, 1.0), v, saturate(s)); // in front of slice 0's end: towards the camera's (none)
    if (distance <= dv)
        return v;
    // beyond the range: the analytic fog from there on, behind the volumetric part
    float restTransmittance = TransmittanceFromOpticalDepth(max(PurrFogOpticalDepth(dir, distance) - PurrFogOpticalDepth(dir, dv), 0.0));
    return float4(v.rgb + v.a * PurrFogLight(dir, distance, restTransmittance), v.a * restTransmittance);
}

// A transparent surface's colour (its forward pass's, before the alpha is output) seen through the fog in front of it:
// dimmed by the fog's transmittance plus the fog's light (times the alpha when premultiplied - the background behind the
// surface has its own fog). Opaque, alpha-modulating (multiply) surfaces: unchanged.
half3 PurrFogTransparent(half3 color, half alpha, float3 positionWS)
{
#if defined(_SURFACE_TYPE_TRANSPARENT) && !defined(_ALPHAMODULATE_ON)
    float3 toPixel = positionWS - _WorldSpaceCameraPos;
    float distance = length(toPixel);
    float4 fog = PurrFogEvaluateScreen(ComputeNormalizedDeviceCoordinates(positionWS, GetWorldToHClipMatrix()), toPixel / max(distance, 1e-4), distance);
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
