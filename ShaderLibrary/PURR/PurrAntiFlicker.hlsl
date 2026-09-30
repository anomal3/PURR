#ifndef PURR_ANTI_FLICKER_INCLUDED
#define PURR_ANTI_FLICKER_INCLUDED

// PURR Anti-Flicker's specular antialiasing (volume component PurrAntiFlicker, set per camera by PURR's globals pass):
// the variance of the shading normal between the pixel and its neighbours in the 2x2 quad widens the specular lobe -
// Kaplanyan, Hill, Patney, Lefohn, "Filtering Distributions of Normals for Shading Antialiasing" (HPG 2016), in the
// projected-space form of Tokuyoshi, Kaplanyan, "Stable Geometric Specular Antialiasing with Projected-Space NDF
// Filtering" (JCGT 2021). The shading normal includes the normal map, so bumpy glossy surfaces are filtered too; the
// threshold caps what a silhouette's quad (two surfaces) can add. URP Lit's and PURR/Lit's forward and GBuffer passes
// call it (VGeo's resolve runs those passes).

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonMaterial.hlsl"

float4 _PurrSpecularAA; // x: screen-space variance, y: threshold (roughness; 0: off)

half PurrSpecularAA(half smoothness, float3 normalWS)
{
    if (_PurrSpecularAA.y <= 0.0)
        return smoothness;
    return half(ProjectedSpaceGeometricNormalFiltering(smoothness, normalWS, _PurrSpecularAA.x, _PurrSpecularAA.y));
}

#endif
