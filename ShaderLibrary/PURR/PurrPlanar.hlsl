#ifndef PURR_PLANAR_INCLUDED
#define PURR_PLANAR_INCLUDED

// PURR Planar Reflection Probes (Runtime/PURR/Reflections/PurrPlanarReflections.cs): the viewing camera's planar capture
// replaces the reflection probes' and PURR GI's reflection inside the probe's influence box - HDRP's planar SampleEnv: the
// reflected ray intersected with the influence box (HDRP's default proxy), the hit projected into the mirrored camera
// (exact for a flat surface whatever the distance; normal maps distort by the box's size), rough surfaces from the
// capture's mips (URP's roughness -> mip), faded at the box's faces and the capture's edges. Physical units: the capture
// camera is not pre-exposed, the result is exposed with the other reflections. _PurrPlanarParams.x = 0: off.

TEXTURE2D(_PurrPlanarTexture);
float4x4 _PurrPlanarVP;         // world -> the capture's clip space (OpenGL convention: its uv)
float4x4 _PurrPlanarWorldToBox; // world -> the influence box (centred, unscaled)
float4 _PurrPlanarBox;          // xyz: the box's half size (m), w: the capture's last mip
float4 _PurrPlanarParams;       // x: weight (0 off), y: blend distance (m), z: rough reflections, w: least distance of what is reflected (m)

// the share of the mirror in the result (0: none here)
float PurrPlanarBlend(float3 positionWS, float3 normalWS, float3 viewDirectionWS, float perceptualRoughness, inout float3 indirectSpecular)
{
    if (_PurrPlanarParams.x <= 0.0)
        return 0.0;
    float3 local = mul(_PurrPlanarWorldToBox, float4(positionWS, 1.0)).xyz;
    float3 inside = _PurrPlanarBox.xyz - abs(local);
    float weight = saturate(min(inside.x, min(inside.y, inside.z)) / _PurrPlanarParams.y) * _PurrPlanarParams.x;
    if (weight <= 0.0)
        return 0.0;

    // the reflected ray's exit from the box (local space); a wave can send it down to the next wave: taken as going up, the
    // mirror shows nothing below its plane
    float3 dirLocal = mul((float3x3)_PurrPlanarWorldToBox, reflect(-viewDirectionWS, normalWS));
    dirLocal.y = max(abs(dirLocal.y), 0.01);
    float3 safeDir = sign(dirLocal) * max(abs(dirLocal), 1e-5) + (dirLocal == 0.0) * 1e-5;
    float3 tExit = (sign(safeDir) * _PurrPlanarBox.xyz - local) / safeDir;
    float distance = max(min(tExit.x, min(tExit.y, tExit.z)), max(_PurrPlanarParams.w, 0.01));
    float3 hit = positionWS + mul(dirLocal, (float3x3)_PurrPlanarWorldToBox) * distance;

    float4 clip = mul(_PurrPlanarVP, float4(hit, 1.0));
    if (clip.w <= 0.0)
        return 0.0;
    float2 uv = clip.xy / clip.w * 0.5 + 0.5;
    float2 edge = saturate(min(uv, 1.0 - uv) * 20.0);
    weight *= edge.x * edge.y;
    if (weight <= 0.0)
        return 0.0;
    float mip = _PurrPlanarParams.z > 0.5 ? min(PerceptualRoughnessToMipmapLevel(perceptualRoughness), _PurrPlanarBox.w) : 0.0;
    float3 planar = SAMPLE_TEXTURE2D_LOD(_PurrPlanarTexture, sampler_TrilinearClamp, uv, mip).rgb;
    indirectSpecular = lerp(indirectSpecular, planar, weight);
    return weight;
}

void PurrPlanarApply(float3 positionWS, float3 normalWS, float3 viewDirectionWS, float perceptualRoughness, inout float3 indirectSpecular)
{
    PurrPlanarBlend(positionWS, normalWS, viewDirectionWS, perceptualRoughness, indirectSpecular);
}

#endif
