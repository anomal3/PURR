#ifndef PHRR_GI_INCLUDED
#define PHRR_GI_INCLUDED

// PHRR GI (P3): irradiance from the probe cascades (PhrrGIProbes.hlsl) for the lighting - the stored value is the
// cosine-weighted mean radiance (irradiance / PI), the convention of baked diffuse lighting (URP: GlobalIllumination()). Textures only (no
// buffers): unbound, the lookup reads defaults and is switched off by _PhrrGIParams.x anyway.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PHRR/GI/PhrrGIProbes.hlsl"

TEXTURE2D_ARRAY(_PhrrGIIrradiance); // rgb: irradiance / PI, a: probe state (PhrrGIState); the presented copy for the lighting
TEXTURE2D_ARRAY(_PhrrGIDistance);   // r: mean distance, g: mean squared distance
float4 _PhrrGIAtlas;                // xy: 1 / irradiance atlas size, zw: 1 / distance atlas size
float4 _PhrrGIReflect;              // PHRR P4, x: 1 = the light loop's sky reflection comes from the probes (PHRR Reflections)
float4 _PhrrGICenter;               // xyz: the camera position the cascade windows follow (absolute world)
SAMPLER(s_PhrrGI_linear_clamp_sampler);

// probes over which a cascade fades into the next one at the border of its range
#define PHRR_GI_BLEND_PROBES 2.0

float3 PhrrGISampleCascade(int c, float3 p, float3 n, float3 v, out float weightSum)
{
    float spacing = _PhrrGICascade[c].w;
    float3 biased = p + (n * _PhrrGIParams.z + v * _PhrrGIParams.w) * spacing;
    float3 local = biased / spacing;
    int3 base = (int3)floor(local);
    float3 a = local - (float3)base;
    float3 sum = 0.0;
    weightSum = 0.0;
    [unroll]
    for (int i = 0; i < 8; ++i)
    {
        int3 o = int3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
        int3 g = base + o;
        int3 rel = g - (int3)_PhrrGIScroll[c].xyz;
        if (any(rel < 0) || any(rel >= (int3)_PhrrGIGrid.xyz))
            continue;
        int3 st = PhrrGIWrap(g);
        float3 probe = (float3)g * spacing;
        float3 toProbe = normalize(probe - p);
        float wrap = (dot(toProbe, n) + 1.0) * 0.5;
        float w = wrap * wrap + 0.2;
        // visibility: Chebyshev bound of the distance moments towards the (biased) point
        float3 fromProbe = biased - probe;
        float dist = length(fromProbe);
        float3 dir = fromProbe / max(dist, 1e-4);
        float2 uvd = ((float2)PhrrGIDistBlockOf(st) + 1.0 + PhrrOctEncode(dir) * PHRR_GI_DIST) * _PhrrGIAtlas.zw;
        float2 m = SAMPLE_TEXTURE2D_ARRAY_LOD(_PhrrGIDistance, s_PhrrGI_linear_clamp_sampler, uvd, c, 0).rg;
        float cheb = 1.0;
        if (dist > m.x)
        {
            float variance = abs(m.y - m.x * m.x);
            float d = dist - m.x;
            cheb = variance / (variance + d * d);
            cheb = cheb * cheb * cheb;
        }
        w *= max(0.05, cheb);
        float2 uvi = ((float2)PhrrGIIrrBlockOf(st) + 1.0 + PhrrOctEncode(n) * PHRR_GI_IRR) * _PhrrGIAtlas.xy;
        float4 irr = SAMPLE_TEXTURE2D_ARRAY_LOD(_PhrrGIIrradiance, s_PhrrGI_linear_clamp_sampler, uvi, c, 0);
        if (!PhrrGIUsable(irr.a))
            continue; // inside geometry, or new (not traced yet)
        float3 t = lerp(1.0 - a, a, (float3)o);
        w *= t.x * t.y * t.z;
        sum += w * irr.rgb;
        weightSum += w;
    }
    return weightSum > 0.0 ? sum / weightSum : 0.0;
}

// irradiance / PI at an absolute world position, its normal and the direction towards the viewer (PHRR P4: with a
// reflection direction as the normal, the cosine-weighted mean radiance around it - the reflection of rough surfaces);
// false: no cascade
bool PhrrGIIrradiance(float3 positionAbs, float3 normalWS, float3 towardsViewer, out float3 result)
{
    result = 0.0;
    if (_PhrrGIParams.x < 0.5)
        return false;
    int cascades = (int)_PhrrGIParams.y;
    for (int c = 0; c < cascades; ++c)
    {
        float spacing = _PhrrGICascade[c].w;
        // distance in probes to the border of the cascade's range around the camera - continuous in the camera's
        // position: the window scrolls by whole probes (round(camera / spacing) - n / 2), but always contains
        // [camera - (n/2 - 0.5), camera + (n/2 - 1.5)] probes, so a point inside that range (less half a probe for the
        // normal / view bias) has its 8 probes. A border measured on the discrete window moved by a whole probe with
        // every scroll: the fade into the next cascade stepped, and GI-lit surfaces 15-25 m ahead popped every 1.5 m of
        // camera motion (Bistro streets; seen as shadows appearing in jerks)
        float3 halfGrid = (float3)(int3)_PhrrGIGrid.xyz * 0.5;
        float3 rel = (positionAbs - _PhrrGICenter.xyz) / spacing;
        float3 inside = min(rel + (halfGrid - 1.0), (halfGrid - 2.0) - rel);
        float border = min(inside.x, min(inside.y, inside.z));
        if (border <= 0.0)
            continue;
        float w0;
        float3 e0 = PhrrGISampleCascade(c, positionAbs, normalWS, towardsViewer, w0);
        if (w0 <= 0.0)
            continue;
        float blend = saturate(border / PHRR_GI_BLEND_PROBES);
        if (blend < 1.0 && c + 1 < cascades)
        {
            float w1;
            float3 e1 = PhrrGISampleCascade(c + 1, positionAbs, normalWS, towardsViewer, w1);
            if (w1 > 0.0)
                e0 = lerp(e1, e0, blend);
        }
        result = e0;
        return true;
    }
    return false;
}

#endif
