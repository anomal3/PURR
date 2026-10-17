#ifndef PURR_RT_LIGHTS_INCLUDED
#define PURR_RT_LIGHTS_INCLUDED

// PURR's local lights for ray hits (PurrRtLights.cs): the point and spot lights near the camera light the surfaces the
// rays of PURR GI and PURR Reflections hit - lamp light bounces off walls, floors and ceilings. Needs PurrRtScene.hlsl
// (shadow rays).

struct PurrRtLight
{
    float3 position;
    float range;
    float3 color;       // intensity (cd) x linear colour / PI: irradiance / PI at 1 m
    float minDistance;  // the inverse square law stops here (the light's radius); shadow rays end this far before the light
    float3 direction;   // spot: the light's forward
    float cosOuter;     // spot: cosine of half the outer angle; point: -2
    float cosInner;     // spot: cosine of half the inner angle
    float3 pad;
};

StructuredBuffer<PurrRtLight> _PurrRtLights;
float4 _PurrRtLightParams; // x: lights

// irradiance / PI of one light at a surface point (n: its normal), without its shadow; l / dist: towards the light
float3 PurrRtLightUnshadowed(PurrRtLight light, float3 pos, float3 n, out float3 l, out float dist)
{
    float3 d = light.position - pos;
    float dist2 = dot(d, d);
    float r2 = light.range * light.range;
    dist = sqrt(dist2);
    l = d / max(dist, 1e-4);
    float ndl = dot(n, l);
    if (dist2 >= r2 || ndl <= 0.0)
        return 0.0;
    // inverse square with a smooth window at the range (HDRP's punctual attenuation)
    float f = dist2 / r2;
    float window = saturate(1.0 - f * f);
    float att = window * window / max(dist2, light.minDistance * light.minDistance);
    if (light.cosOuter > -1.5)
    {
        float s = saturate((dot(-l, light.direction) - light.cosOuter) / max(light.cosInner - light.cosOuter, 1e-4));
        att *= s * s;
    }
    return light.color * (att * ndl);
}

// irradiance / PI of the local lights at a surface point with one shadow ray: a light is picked in proportion to its
// unshadowed contribution (a streaming weighted reservoir over the lights in range) and the estimate divided by the
// pick's probability - unbiased; PURR GI's temporal accumulation averages the noise. `seed`: per ray.
float3 PurrRtLocalLights(float3 pos, float3 n, uint seed)
{
    int count = (int)_PurrRtLightParams.x;
    float total = 0.0, pickWeight = 0.0, pickDist = 0.0, pickSkip = 0.0;
    float3 pick = 0.0, pickDir = 0.0;
    uint rng = seed * 747796405u + 2891336453u;
    [loop]
    for (int i = 0; i < count; ++i)
    {
        PurrRtLight light = _PurrRtLights[i];
        float3 l;
        float dist;
        float3 c = PurrRtLightUnshadowed(light, pos, n, l, dist);
        float w = max(c.r, max(c.g, c.b));
        if (w <= 0.0)
            continue;
        // light i stays picked with probability w_i / (sum of all weights)
        total += w;
        rng = rng * 747796405u + 2891336453u;
        if ((float)(rng >> 8) * (1.0 / 16777216.0) * total < w)
        {
            pick = c;
            pickWeight = w;
            pickDir = l;
            pickDist = dist;
            pickSkip = light.minDistance;
        }
    }
    if (pickWeight <= 0.0)
        return 0.0;
    // the shadow ray stops short of the light (its bulb and shade are geometry around it)
    float tMax = pickDist - max(pickSkip, 0.05);
    if (tMax > 0.02) // (nested, not &&: HLSL evaluates every operand)
    {
        if (PurrRtOccluded(pos + n * 0.02, pickDir, 0.01, tMax))
            return 0.0;
    }
    return pick * (total / pickWeight);
}

// all local lights without shadow rays (PURR Reflections: stable in a mirror, at the price of light through walls)
float3 PurrRtLocalLightsUnshadowed(float3 pos, float3 n)
{
    int count = (int)_PurrRtLightParams.x;
    float3 sum = 0.0;
    [loop]
    for (int i = 0; i < count; ++i)
    {
        float3 l;
        float dist;
        sum += PurrRtLightUnshadowed(_PurrRtLights[i], pos, n, l, dist);
    }
    return sum;
}

#endif
