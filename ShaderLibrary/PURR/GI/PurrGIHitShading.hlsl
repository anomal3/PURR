#ifndef PURR_GI_HIT_SHADING_INCLUDED
#define PURR_GI_HIT_SHADING_INCLUDED

// PURR GI: the radiance a ray brings back from PURR's ray tracing scene - shared by the probe rays (PurrGIRays.compute) and
// the screen probes (PurrGIScreenProbes.compute). The hit is lit by the sun (a shadow ray), the local lights (one of them
// with a shadow ray, PurrRtLights.hlsl), PURR GI's probes (multi-bounce through last frame's irradiance) and its
// emission; a miss returns the sky (HDRP's diffuse ambient probe). The including compute shader includes PurrRtScene.hlsl,
// PurrRtLights.hlsl, PurrGI.hlsl and EntityLighting.hlsl first.

float4 _PurrGISunDir;          // xyz: towards the sun
float4 _PurrGISunRadiance;     // rgb: sun illuminance (lux x colour) / PI, w: 1 = multi-bounce through the probes
StructuredBuffer<float4> _PurrGIAmbientProbe; // the scene's ambient probe (7 packed SH float4, SampleSH9)
TEXTURECUBE(_PurrGISkyCube);   // the sky's reflection cubemap (PurrSky.Texture: convolved mips, physical units)
float4 _PurrGISkyHDR;          // its HDR decode values
SAMPLER(s_PurrGI_trilinear_clamp_sampler);
float4 _PurrGISkyParams;       // x: sky cubemap mip (< 0: the ambient probe only), y: intensity

#define PURR_GI_ALBEDO_MIP 3.0 // 16 x 16 of the 128 x 128 base maps: GI needs the colour of the neighbourhood

// The sky's radiance along an escaping ray: HDRP's sky cubemap at a blurred mip. The ambient probe alone (irradiance: the
// sky convolved with a cosine lobe) blends everything within 90 degrees - a ray escaping just above the rooftops brought
// back half of the HDRI's lower hemisphere (the photographed ground: bright and warm), which lit shaded facades of open
// squares 1.7 x brighter and greyer than a path tracer (Bistro, sky only). An HDRI's own sun is capped at 8 x the sky's
// mean radiance: the scene's sun is its directional light, the HDRI's (another direction, 0.5 degrees) only flickered.
float3 PurrGISkyRadiance(float3 dir)
{
    float4 sh[7];
    [unroll] for (int k = 0; k < 7; ++k)
        sh[k] = _PurrGIAmbientProbe[k];
    if (_PurrGISkyParams.x < 0.0)
        return max(SampleSH9(sh, dir), 0.0) * _PurrGISkyParams.y;
    float3 sky = DecodeHDREnvironment(SAMPLE_TEXTURECUBE_LOD(_PurrGISkyCube, s_PurrGI_trilinear_clamp_sampler, dir, _PurrGISkyParams.x), _PurrGISkyHDR);
    float cap = 8.0 * max(dot(max(SampleSH9(sh, float3(0.0, 1.0, 0.0)), 0.0), float3(0.2126, 0.7152, 0.0722)), 1e-4);
    float l = dot(sky, float3(0.2126, 0.7152, 0.0722));
    if (l > cap)
        sky *= cap / l;
    return sky * _PurrGISkyParams.y;
}

// radiance along `dir` towards `origin`; hitT: the hit's distance (1e5: a miss); backFace: the ray hit the back of a
// single-sided surface (radiance 0 - the origin may sit inside geometry)
float3 PurrGIRayRadiance(float3 origin, float3 dir, float tMin, uint seed, out float hitT, out bool backFace)
{
    backFace = false;
    PurrRtHit hit;
    if (!PurrRtTraceClosest(origin, dir, tMin, 100000.0, PURR_GI_ALBEDO_MIP, hit))
    {
        hitT = 1e5;
        return PurrGISkyRadiance(dir);
    }
    hitT = hit.t;
    if (!hit.frontFace)
    {
        backFace = true;
        return 0.0;
    }
    float3 pos = origin + dir * hit.t;
    float3 n = hit.normalWS;
    float3 irradiance = 0.0;
    float ndl = dot(n, _PurrGISunDir.xyz);
    // (nested ifs, not &&: HLSL evaluates every operand - the shadow ray and the lookup would run regardless)
    if (ndl > 0.0)
    {
        if (!PurrRtOccluded(pos + n * 0.02, _PurrGISunDir.xyz, 0.01, 100000.0))
            irradiance += _PurrGISunRadiance.rgb * ndl;
    }
    irradiance += PurrRtLocalLights(pos, n, seed);
    float3 indirect;
    if (_PurrGISunRadiance.w > 0.5)
    {
        if (PurrGIIrradiance(pos, n, -dir, indirect))
            irradiance += indirect;
    }
    return hit.albedo * irradiance + hit.emission;
}

#endif
