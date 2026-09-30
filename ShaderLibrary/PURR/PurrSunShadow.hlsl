#ifndef PURR_SUN_SHADOW_INCLUDED
#define PURR_SUN_SHADOW_INCLUDED

// PURR Sun Shadows: the sun shadow provider's lookup - VGeo's cached clipmap (VGeo/Runtime/ShaderLibrary/VgSunClipmap.hlsl,
// self-contained; its globals are bound by VGeo's provider pass, VgWorld.SunClipmap.cs, dummies in VgSunGlobals.cs), as the
// HDRP fork's PhrrSunShadow.hlsl.
#include "Packages/com.unity.render-pipelines.universal/VGeo/Runtime/ShaderLibrary/VgSunClipmap.hlsl"

// The provider's visibility at an absolute world position (normal: the geometry's, towards the light); false where it has
// no page (URP's cascades there). _VGeoSunParams.x: 1 = the provider's alone where it hits, 2 = the darker of both.
bool PurrSunProviderShadow(float3 positionWS, float3 normalWS, float noise, out float visibility)
{
    return VgSunShadow(positionWS, normalWS, noise, visibility);
}

bool PurrSunProviderReplaces()
{
    return _VGeoSunParams.x < 1.5;
}

#endif
