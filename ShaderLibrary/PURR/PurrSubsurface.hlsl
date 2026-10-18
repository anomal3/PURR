#ifndef PURR_SUBSURFACE_INCLUDED
#define PURR_SUBSURFACE_INCLUDED

// PURR Subsurface Scattering: HDRP's diffusion profiles (DiffusionProfile.hlsl, SubsurfaceScattering.hlsl) - the profiles of
// the PURR/Subsurface Scattering volume (PurrSubsurfaceScatteringPass.SetGlobals; index 0: neutral, no scattering)

#define PURR_SSS_PROFILE_COUNT 16

float4 _PurrSssShapeParams[PURR_SSS_PROFILE_COUNT];   // RGB: S = 1 / D, A: d = RgbMax(D)
float4 _PurrSssScaleParams[PURR_SSS_PROFILE_COUNT];   // X: meters per world unit, Y: filter radius (mm), ZW: thickness remap start, range
float4 _PurrSssBorderAndHash[PURR_SSS_PROFILE_COUNT]; // RGB: transmission tint / 4, A: the profile's hash (asfloat)
float4 _PurrSssGlobals;                               // X: profile count, Y: bits 0-15 post-scatter texturing, 16-31 thick
                                                      // transmission (asfloat), Z: sample budget, W: 1 (3: debug)

// the profile's index from the material's hash; 0 (neutral) when the volume does not list it
uint PurrSssProfileIndex(float hash)
{
    uint h = asuint(hash);
    uint count = (uint)_PurrSssGlobals.x;
    uint index = 0;
    if (h != 0)
    {
        for (uint i = 1; i < count; i++)
        {
            if (asuint(_PurrSssBorderAndHash[i].a) == h)
            {
                index = i;
                break;
            }
        }
    }
    return index;
}

// HDRP's texturing modes: post-scatter (the albedo applied after the blur, its detail stays sharp) or pre- and
// post-scatter (sqrt(albedo) before and after, softer)
bool PurrSssPostScatter(uint profileIndex)
{
    return ((asuint(_PurrSssGlobals.y) >> profileIndex) & 1u) != 0;
}

// the albedo applied after the blur
float3 PurrSssPostAlbedo(uint profileIndex, float3 albedo)
{
    return PurrSssPostScatter(profileIndex) ? albedo : sqrt(albedo);
}

// lit SSS pixels are never black in the irradiance texture (HDRP's TagLightingForSSS): its blue channel tells them apart
float3 PurrSssTag(float3 irradiance)
{
    irradiance.b = max(irradiance.b, HALF_MIN);
    return irradiance;
}

bool PurrSssTest(float3 irradiance)
{
    return irradiance.b > 0.0;
}

// ---- transmission (HDRP's FillMaterialTransmission) ----

// the pixel's transmittance for the lights from behind (Lighting.hlsl PurrTransmission)
static float3 purrTransmittance = float3(0.0, 0.0, 0.0);
static bool purrTransmissionThick = false;

// HDRP's ComputeTransmittanceDisney: the fraction of light through thickness t (mm); volumeAlbedo premultiplied by 1/4
float3 PurrComputeTransmittanceDisney(float3 S, float3 volumeAlbedo, float thickness)
{
    float3 exp_13 = exp2(((LOG2_E * (-1.0 / 3.0)) * thickness) * S); // Exp[-S * t / 3]
    return volumeAlbedo * (exp_13 * (exp_13 * exp_13 + 3));
}

// sets purrTransmittance from the material's profile (hash) and thickness 0..1 (remapped by the profile to mm)
void PurrSetupTransmission(float hash, float thickness)
{
    uint profileIndex = PurrSssProfileIndex(hash);
    float2 remap = _PurrSssScaleParams[profileIndex].zw;
    purrTransmittance = PurrComputeTransmittanceDisney(_PurrSssShapeParams[profileIndex].rgb, _PurrSssBorderAndHash[profileIndex].rgb,
                                                       remap.x + remap.y * thickness);
    purrTransmissionThick = ((asuint(_PurrSssGlobals.y) >> (16u + profileIndex)) & 1u) != 0;
}

// ---- HDRP's DiffusionProfile.hlsl ----

// Evaluates the Normalized Burley diffusion profile (to multiply by the albedo)
float3 PurrEvalBurleyDiffusionProfile(float r, float3 S)
{
    float3 exp_13 = exp2(((LOG2_E * (-1.0 / 3.0)) * r) * S); // Exp[-S * r / 3]
    float3 expSum = exp_13 * (1 + exp_13 * exp_13);         // Exp[-S * r / 3] + Exp[-S * r]
    return (S * rcp(8 * PI)) * expSum;                       // S / (8 * Pi) * (Exp[-S * r / 3] + Exp[-S * r])
}

// Samples the Normalized Burley diffusion profile in polar coordinates (https://zero-radiance.github.io/post/sampling-diffusion/):
// u = the CDF's value [0, 1), rcpS = the scattering distance; r = the radial distance, rcpPdf = 1 / its PDF
void PurrSampleBurleyDiffusionProfile(float u, float rcpS, out float r, out float rcpPdf)
{
    u = 1 - u; // CDF -> CCDF
    float g = 1 + (4 * u) * (2 * u + sqrt(1 + (4 * u) * u));
    float n = exp2(log2(g) * (-1.0 / 3.0));                  // g^(-1/3)
    float p = (g * n) * n;                                   // g^(+1/3)
    float c = 1 + p + n;                                     // 1 + g^(+1/3) + g^(-1/3)
    float d = (3 / LOG2_E * 2) + (3 / LOG2_E) * log2(u);     // 3 * Log[4 * u]
    float x = (3 / LOG2_E) * log2(c) - d;                    // 3 * Log[c / (4 * u)]
    float rcpExp = ((c * c) * c) * rcp((4 * u) * ((c * c) + (4 * u) * (4 * u)));
    r = x * rcpS;
    rcpPdf = (8 * PI * rcpS) * rcpExp;
}

#endif
