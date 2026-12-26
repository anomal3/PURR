#ifndef PURR_LIT_BRDF_INCLUDED
#define PURR_LIT_BRDF_INCLUDED

// PURR: HDRP Lit's specular for URP's lighting (BRDF.hlsl includes this file after BRDFData; render feature HDRP Lit BRDF).
// URP approximates it for phones: its reflections of the surroundings are up to twice too bright at grazing angles (every
// rough surface gets the pale sheen of plastic), its highlights up to 10 x too weak under a low sun and 1.5 x too bright
// head-on. Not on mobile (Quest, Android, iOS): URP's formulas.
#if !defined(SHADER_API_MOBILE) && !defined(UNITY_PLATFORM_META_QUEST)
#define PURR_LIT_BRDF 1
#else
#define PURR_LIT_BRDF 0
#endif

// PurrGlobalsPass, per camera. x: 1 HDRP Lit's specular (0: URP's), y: PURR Micro Shadowing's opacity, z: Sky Reflection
// Occlusion. Never set (2D renderer, tools): 0, URP as it is.
float4 _PurrLitParams;

// The preintegrated GGX reflectance (HDRP reads it from a table, PreIntegratedFGD), fitted: x the part of F90, y the whole
// lobe's reflectance (F0 = F90 = 1). Against the integral over roughness 0..1, N.V 0.03..1: rms 0.0025 at F0 = 0.04
// (URP's EnvironmentBRDF: 0.06), no poles.
float2 PurrPreintegratedFGD(float NoV, float perceptualRoughness)
{
    float r = perceptualRoughness;
    float s = sqrt(clamp(NoV, 0.03, 1.0));
    float3 rr = float3(1.0, r, r * r);
    float3 ss = float3(1.0, s, s * s);
    const float3x3 num = float3x3(1.09556, -2.44861, 1.36291, -1.56858, 3.75891, -2.21652, 0.78341, -2.01179, 1.24927);
    const float3x3 den = float3x3(1.0, -1.99897, 3.88909, 2.05916, -13.00646, 8.23959, 2.07685, 17.20661, -16.79059);
    const float3x3 loss = float3x3(1.76602, -0.10114, -2.91024, -5.12062, 6.89092, 2.52669, 3.32802, -5.79866, 0.11835);
    float whole = saturate(1.0 - rr.z * dot(rr, mul(loss, ss)));
    float edge = dot(rr, mul(num, ss)) / dot(rr, mul(den, ss));
    return float2(clamp(edge, 0.0, whole), whole);
}

// F90: 1, less for materials with (almost) no specular at all (HDRP's ComputeF90)
float PurrF90(float3 f0)
{
    return saturate(50.0 * Max3(f0.r, f0.g, f0.b));
}

// The light a single-scattering GGX lobe loses between the microfacets of rough metal, given back (HDRP's energy compensation)
float3 PurrEnergyCompensation(float3 f0, float wholeFGD)
{
    return 1.0 + f0 * (1.0 / max(wholeFGD, 0.1) - 1.0);
}

// Reflections of the surroundings
half3 PurrEnvironmentSpecular(BRDFData brdfData, float NoV)
{
    float3 f0 = brdfData.specular;
    float2 fgd = PurrPreintegratedFGD(NoV, brdfData.perceptualRoughness);
    return half3((f0 * (fgd.y - fgd.x) + PurrF90(f0) * fgd.x) * PurrEnergyCompensation(f0, fgd.y));
}

// A light's highlight: GGX, height-correlated Smith, Schlick. URP's convention: x pi, N.L left out, the specular colour in.
half3 PurrLitSpecular(BRDFData brdfData, half3 normalWS, half3 lightDirectionWS, half3 viewDirectionWS)
{
    float3 N = normalWS, L = lightDirectionWS, V = viewDirectionWS;
    float3 H = SafeNormalize(L + V);
    float NoL = saturate(dot(N, L));
    float NoV = max(dot(N, V), 1e-4);
    float NoH = saturate(dot(N, H));
    float LoH = saturate(dot(L, H));
    float a2 = brdfData.roughness2;
    float d = (NoH * a2 - NoH) * NoH + 1.0;
    float smith = NoL * sqrt((NoV - NoV * a2) * NoV + a2) + NoV * sqrt((NoL - NoL * a2) * NoL + a2);
    float dv = 0.5 * a2 / max(d * d * smith, 1e-7);
    float3 f0 = brdfData.specular;
    float3 F = f0 + (PurrF90(f0) - f0) * pow(1.0 - LoH, 5.0);
    float3 specular = dv * F * PurrEnergyCompensation(f0, PurrPreintegratedFGD(NoV, brdfData.perceptualRoughness).y);
#if REAL_IS_HALF
    specular = min(specular, 1000.0);
#endif
    return half3(specular);
}

#endif
