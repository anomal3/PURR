#ifndef PHRR_GI_HIT_SHADING_INCLUDED
#define PHRR_GI_HIT_SHADING_INCLUDED

// PHRR GI: the radiance a ray brings back from PHRR's ray tracing scene - shared by the probe rays (PhrrGIRays.compute) and
// the screen probes (PhrrGIScreenProbes.compute). The hit is lit by the sun (a shadow ray), the local lights (one of them
// with a shadow ray, PhrrRtLights.hlsl), PHRR GI's probes (multi-bounce through last frame's irradiance) and its
// emission; a miss returns the sky (HDRP's diffuse ambient probe). The including compute shader includes PhrrRtScene.hlsl,
// PhrrRtLights.hlsl, PhrrGI.hlsl and EntityLighting.hlsl first.

float4 _PhrrGISunDir;          // xyz: towards the sun
float4 _PhrrGISunRadiance;     // rgb: sun illuminance (lux x colour) / PI, w: 1 = multi-bounce through the probes
StructuredBuffer<float4> _PhrrGIAmbientProbe; // the scene's ambient probe (7 packed SH float4, SampleSH9)
TEXTURECUBE(_PhrrGISkyCube);   // the sky's reflection cubemap (ReflectionProbe.defaultTexture: convolved mips, physical units)
float4 _PhrrGISkyHDR;          // its HDR decode values
SAMPLER(s_PhrrGI_trilinear_clamp_sampler);
float4 _PhrrGISkyParams;       // x: sky cubemap mip (< 0: the ambient probe only), y: intensity

#define PHRR_GI_ALBEDO_MIP 3.0 // 16 x 16 of the 128 x 128 base maps: GI needs the colour of the neighbourhood

// The sky's radiance along an escaping ray: HDRP's sky cubemap at a blurred mip. The ambient probe alone (irradiance: the
// sky convolved with a cosine lobe) blends everything within 90 degrees - a ray escaping just above the rooftops brought
// back half of the HDRI's lower hemisphere (the photographed ground: bright and warm), which lit shaded facades of open
// squares 1.7 x brighter and greyer than a path tracer (Bistro, sky only). An HDRI's own sun is capped at 8 x the sky's
// mean radiance: the scene's sun is its directional light, the HDRI's (another direction, 0.5 degrees) only flickered.
float3 PhrrGISkyRadiance(float3 dir)
{
    float4 sh[7];
    [unroll] for (int k = 0; k < 7; ++k)
        sh[k] = _PhrrGIAmbientProbe[k];
    if (_PhrrGISkyParams.x < 0.0)
        return max(SampleSH9(sh, dir), 0.0) * _PhrrGISkyParams.y;
    float3 sky = DecodeHDREnvironment(SAMPLE_TEXTURECUBE_LOD(_PhrrGISkyCube, s_PhrrGI_trilinear_clamp_sampler, dir, _PhrrGISkyParams.x), _PhrrGISkyHDR);
    float cap = 8.0 * max(dot(max(SampleSH9(sh, float3(0.0, 1.0, 0.0)), 0.0), float3(0.2126, 0.7152, 0.0722)), 1e-4);
    float l = dot(sky, float3(0.2126, 0.7152, 0.0722));
    if (l > cap)
        sky *= cap / l;
    return sky * _PhrrGISkyParams.y;
}

// radiance along `dir` towards `origin`; hitT: the hit's distance (1e5: a miss); backFace: the ray hit the back of a
// single-sided surface (radiance 0 - the origin may sit inside geometry)
float3 PhrrGIRayRadiance(float3 origin, float3 dir, float tMin, uint seed, out float hitT, out bool backFace)
{
    backFace = false;
    PhrrRtHit hit;
    if (!PhrrRtTraceClosest(origin, dir, tMin, 100000.0, PHRR_GI_ALBEDO_MIP, hit))
    {
        hitT = 1e5;
        return PhrrGISkyRadiance(dir);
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
    float ndl = dot(n, _PhrrGISunDir.xyz);
    if (ndl > 0.0 && !PhrrRtOccluded(pos + n * 0.02, _PhrrGISunDir.xyz, 0.01, 100000.0))
        irradiance += _PhrrGISunRadiance.rgb * ndl;
    irradiance += PhrrRtLocalLights(pos, n, seed);
    float3 indirect;
    if (_PhrrGISunRadiance.w > 0.5 && PhrrGIIrradiance(pos, n, -dir, indirect))
        irradiance += indirect;
    return hit.albedo * irradiance + hit.emission;
}

#endif
