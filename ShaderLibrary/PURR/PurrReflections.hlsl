#ifndef PURR_REFLECTIONS_INCLUDED
#define PURR_REFLECTIONS_INCLUDED

// PURR Reflections (Runtime/PURR/Reflections, Shaders/PURR/Resources/PurrReflections.compute): the reflection of the
// scene along the mirror direction, traced per pixel before the lighting - radiance in physical units (not pre-exposed)
// and its weight in alpha (fading out below the traced smoothness). GlobalIllumination() blends it over the reflection
// probes / PURR GI's reflection: opaque surfaces read the opaque texture (from the depth normals prepass), transparent
// receivers (PURR/Lit's Receive Reflections, glass: PURR_TRANSPARENT_REFLECTIONS) the transparent one where they are the
// frontmost receiver that its prepass traced (the device depths match).

TEXTURE2D(_PurrReflectionTexture);
TEXTURE2D(_PurrReflectionTransparentTexture);
TEXTURE2D_FLOAT(_PurrReflectionTransparentDepth); // the frontmost receiver's device depth (its prepass)
float4 _PurrReflParams; // x: the opaque texture is this camera's, y: the transparent one, zw: its size in pixels

#ifndef PURR_TRANSPARENT_REFLECTIONS
#define PURR_TRANSPARENT_REFLECTIONS false
#endif

// A transparent receiver's fragment behind the frontmost receiver at its pixel is dropped - only the frontmost layer
// of overlapping receivers draws, as with HDRP's transparent depth prepass (without it a bottle sorted after the wine
// glass standing in front of it covered the glass). The receivers' own depth, not the camera's: the camera's depth made
// the transparent pass drop the receivers themselves (the depth normals vertex shader's depth is not the forward one's
// bit for bit).
void PurrReflectionsReceiverClip(float4 positionCS)
{
    if (_PurrReflParams.y > 0.5 && PURR_TRANSPARENT_REFLECTIONS)
    {
        uint2 p = min((uint2)positionCS.xy, (uint2)_PurrReflParams.zw - 1);
        float zFront = LinearEyeDepth(LOAD_TEXTURE2D(_PurrReflectionTransparentDepth, p).r, _ZBufferParams);
        float z = LinearEyeDepth(positionCS.z, _ZBufferParams);
        clip(zFront * 1.01 + 0.002 - z);
    }
}

void PurrReflectionsApply(float2 normalizedScreenSpaceUV, float3 positionWS, inout float3 indirectSpecular)
{
#if defined(_SURFACE_TYPE_TRANSPARENT)
    if (_PurrReflParams.y > 0.5 && PURR_TRANSPARENT_REFLECTIONS)
    {
        uint2 p = min((uint2)(normalizedScreenSpaceUV * _PurrReflParams.zw), (uint2)_PurrReflParams.zw - 1);
        // only the layer the prepass traced: the frontmost receiver (a glass behind another keeps the probes)
        float4 positionCS = TransformWorldToHClip(positionWS);
        float z = LinearEyeDepth(positionCS.z / positionCS.w, _ZBufferParams);
        float zTraced = LinearEyeDepth(LOAD_TEXTURE2D(_PurrReflectionTransparentDepth, p).r, _ZBufferParams);
        if (abs(z - zTraced) <= 0.01 * zTraced + 0.002)
        {
            float4 r = LOAD_TEXTURE2D(_PurrReflectionTransparentTexture, p);
            indirectSpecular = lerp(indirectSpecular, r.rgb, r.a);
        }
    }
#else
    if (_PurrReflParams.x > 0.5)
    {
        uint2 p = min((uint2)(normalizedScreenSpaceUV * _PurrReflParams.zw), (uint2)_PurrReflParams.zw - 1);
        float4 r = LOAD_TEXTURE2D(_PurrReflectionTexture, p);
        indirectSpecular = lerp(indirectSpecular, r.rgb, r.a);
    }
#endif
}

#endif
