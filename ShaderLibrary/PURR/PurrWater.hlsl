// PURR Water (Runtime/PURR/Water): HDRP's water on URP. The High quality samples HDRP's FFT simulation (up to three bands
// of a Phillips spectrum, PurrWaterSimulation.compute + PurrWaterFFT.compute): displacement in the vertex shader, surface
// gradients and the Jacobian (foam) per pixel; the Mobile quality sums four Gerstner waves (no compute, no textures but
// a generated normal map). Lighting follows HDRP's water BSDF (Material/Water/Water.hlsl): Fresnel 0.02, GGX, the
// scattering colour of the water body (ambient + height + displacement scattering), the tip / body scattering of the
// lights (Cornette-Shanks phase), refraction with absorption (ComputeWaterRefractionParams) and caustics.
#ifndef PURR_WATER_INCLUDED
#define PURR_WATER_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/NormalSurfaceGradient.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/VolumeRendering.hlsl"

#define PURR_WATER_CHOPPINESS 2.25
#define PURR_WATER_IOR 1.3333
#define PURR_WATER_INV_IOR (1.0 / 1.3333)
#define PURR_WATER_FRESNEL0 0.02037318784 // IorToFresnel0(1.333)
#define PURR_WATER_GRAVITY 9.81
#define PURR_WATER_DEEP_FOAM_JACOBIAN_OVER_ESTIMATION 1.03
#define PURR_WATER_AMBIENT_SCATTERING_INTENSITY 0.25
#define PURR_WATER_HEIGHT_SCATTERING_INTENSITY 0.25
#define PURR_WATER_DISPLACEMENT_SCATTERING_INTENSITY 0.25
#define PURR_WATER_BACKGROUND_ABSORPTION_DISTANCE 1000.0
#define PURR_WATER_TIP_ANISOTROPY 1.0
#define PURR_WATER_BODY_ANISOTROPY 0.5
#define PURR_WATER_NORMAL_REDIRECTION_FACTOR 0.2

// ---- per surface (PurrWaterSystem.SetSurfaceProperties) ----
float4 _PurrWaterOrigin;       // xyz: the surface's position (its water level), w: 1 = finite surface (an extent)
float4 _PurrWaterAxes;         // xy: the surface's right axis (world xz), zw: its forward axis
float4 _PurrWaterExtent;       // xy: half size (m) of a finite surface, z: depth of its water volume below the level (m), w: edge fade (m)
float4 _PurrWaterBand0;        // x: 1 / patch size, yz: offset (current), w: amplitude multiplier
float4 _PurrWaterBand1;
float4 _PurrWaterBand2;
float4 _PurrWaterFadeA;        // per band: the distance fade saturate(d * A + B) (HDRP's patch fade)
float4 _PurrWaterFadeB;
float4 _PurrWaterSim;          // x: bands, y: band resolution, z: simulation time (s), w: max wave height (m)
float4 _PurrWaterOrientation;  // x: band 0's orientation (rad), y: scattering wave height (m), z: foam amount (Jacobian offset), w: foam intensity
float4 _PurrWaterFoam;         // x: foam tiling, y: foam current influence, z: foam smoothness, w: foam brightness
float4 _PurrWaterScattering;   // rgb: scattering colour (albedo), w: ambient scattering
float4 _PurrWaterScattering2;  // x: height scattering, y: displacement scattering, z: tip scattering, w: body scattering
float4 _PurrWaterExtinction;   // rgb: extinction (1/m), w: max refraction distance (m)
float4 _PurrWaterSmoothness;   // x: smoothness near, y: far, z: fade start (m), w: 1 / fade distance
float4 _PurrWaterCaustics;     // x: intensity, y: 1 / region size, z: plane blend distance, w: env roughness (perceptual)
float4 _PurrWaterWaves[4];     // Mobile: per Gerstner wave xy: direction (water space), z: wave number k (rad/m), w: amplitude (m)
float4 _PurrWaterWaveQ;        // Mobile: the waves' steepness Q
float4 _PurrWaterDetail;       // Mobile: x: normal map tiling (1/m), y: second layer's tiling, z: scroll speed (m/s), w: strength

TEXTURE2D_ARRAY(_PurrWaterDisplacement);
TEXTURE2D_ARRAY(_PurrWaterAdditional);
TEXTURE2D(_PurrWaterCausticsTexture);
TEXTURE2D(_PurrWaterFoamTexture);
TEXTURE2D(_PurrWaterNormalMap);
SAMPLER(s_purr_water_linear_repeat_sampler);
SAMPLER(s_purr_water_trilinear_repeat_sampler);

// ---- water space: x along the surface's right axis, z along its forward axis, y up (relative to the water level) ----
float2 PurrWaterLocalXZ(float3 positionWS)
{
    float2 d = positionWS.xz - _PurrWaterOrigin.xz;
    return float2(dot(d, _PurrWaterAxes.xy), dot(d, _PurrWaterAxes.zw));
}

float3 PurrWaterLocalToWorldDir(float3 v)
{
    return float3(v.x * _PurrWaterAxes.x + v.z * _PurrWaterAxes.z, v.y, v.x * _PurrWaterAxes.y + v.z * _PurrWaterAxes.w);
}

float3 PurrWaterLocalToWorld(float3 local)
{
    return PurrWaterLocalToWorldDir(local) + _PurrWaterOrigin.xyz;
}

// inside a finite surface's extent (infinite surfaces: everywhere)
bool PurrWaterInside(float2 xz, float margin)
{
    return _PurrWaterOrigin.w < 0.5 || all(abs(xz) <= _PurrWaterExtent.xy + margin);
}

// ---- PURR Water Decals (PurrWaterDecalSystem): the deformation and foam of the decal region (world x, z) ----
float4 _PurrWaterDecalRegion;  // xy: the region's centre (world x, z), zw: 1 / its size (m)
float4 _PurrWaterDecalParams;  // x: 1 = deformation, y: 1 = decal foam, z: the decals' largest amplitude (m)
TEXTURE2D(_PurrWaterDeformation);    // R: height (m)
TEXTURE2D(_PurrWaterDeformationSG);  // RG: its surface gradient (dh/dx, dh/dz; world axes)
TEXTURE2D(_PurrWaterFoamRegion);     // R: surface foam, G: deep foam
SAMPLER(s_purr_water_linear_clamp_sampler);

// the decal region's uv at a water-space position; false outside the region
bool PurrWaterDecalUV(float2 xz, out float2 uv)
{
    float2 d = float2(xz.x * _PurrWaterAxes.x + xz.y * _PurrWaterAxes.z, xz.x * _PurrWaterAxes.y + xz.y * _PurrWaterAxes.w);
    uv = (_PurrWaterOrigin.xz + d - _PurrWaterDecalRegion.xy) * _PurrWaterDecalRegion.zw + 0.5;
    return all(uv == saturate(uv));
}

// the decals' deformation (m) at a water-space position (HDRP's EvaluateWaterDeformation)
float PurrWaterDeformation(float2 xz)
{
    float2 uv;
    if (_PurrWaterDecalParams.x < 0.5 || !PurrWaterDecalUV(xz, uv))
        return 0.0;
    return SAMPLE_TEXTURE2D_LOD(_PurrWaterDeformation, s_purr_water_linear_clamp_sampler, uv, 0).r;
}

// the deformation's surface gradient in water space (added to the waves')
float2 PurrWaterDeformationGradient(float2 xz)
{
    float2 uv;
    if (_PurrWaterDecalParams.x < 0.5 || !PurrWaterDecalUV(xz, uv))
        return 0.0;
    float2 g = SAMPLE_TEXTURE2D_LOD(_PurrWaterDeformationSG, s_purr_water_linear_clamp_sampler, uv, 0).rg;
    return float2(dot(g, _PurrWaterAxes.xy), dot(g, _PurrWaterAxes.zw));
}

// the decals' foam: x surface, y deep (HDRP's foam region)
float2 PurrWaterDecalFoam(float2 xz)
{
    float2 uv;
    if (_PurrWaterDecalParams.y < 0.5 || !PurrWaterDecalUV(xz, uv))
        return 0.0;
    return saturate(SAMPLE_TEXTURE2D_LOD(_PurrWaterFoamRegion, s_purr_water_linear_clamp_sampler, uv, 0).rg);
}

// ---- High: HDRP's FFT bands ----
float4 PurrWaterBand(int b)
{
    float4 band = _PurrWaterBand0;
    if (b == 1)
        band = _PurrWaterBand1;
    if (b == 2)
        band = _PurrWaterBand2;
    return band;
}

// HDRP's DistanceFade: per band, smoothed
float PurrWaterFade(float distanceToCamera, int b)
{
    float fade = saturate(distanceToCamera * _PurrWaterFadeA[b] + _PurrWaterFadeB[b]);
    return Smoothstep01(fade * fade);
}

// displacement of the surface at a water-space position: horizontal (choppiness) and vertical, all bands
float3 PurrWaterDisplacementFFT(float2 xz, float distanceToCamera)
{
    float3 result = 0.0;
    int bands = (int)_PurrWaterSim.x;
    UNITY_UNROLL
    for (int b = 0; b < 3; b++)
    {
        if (b < bands)
        {
            float4 band = PurrWaterBand(b);
            float fade = PurrWaterFade(distanceToCamera, b);
            if (fade > 0.0)
            {
                float2 uv = xz * band.x - band.yz;
                float3 raw = SAMPLE_TEXTURE2D_ARRAY_LOD(_PurrWaterDisplacement, s_purr_water_linear_repeat_sampler, uv, b, 0).xyz * (band.w * fade);
                result += float3(-PURR_WATER_CHOPPINESS * raw.y, raw.x, -PURR_WATER_CHOPPINESS * raw.z);
            }
        }
    }
    return result;
}

// the low-frequency height (bands 0 and 1) remapped to [0, 1] by the scattering wave height (HDRP's lowFrequencyHeight)
float PurrWaterLowFrequencyHeight(float verticalDisplacement)
{
    return saturate(verticalDisplacement / max(_PurrWaterOrientation.y, 1e-3) * 0.5 + 0.5);
}

// per pixel: the surface gradients (all bands, the low frequency ones) and the Jacobian of the surface and deep foam
void PurrWaterAdditionalFFT(float2 xz, float distanceToCamera, out float2 surfaceGradient, out float2 lowFrequencyGradient, out float jacobianSurface, out float jacobianDeep)
{
    surfaceGradient = 0.0;
    lowFrequencyGradient = 0.0;
    jacobianSurface = 0.0;
    jacobianDeep = 0.0;
    int bands = (int)_PurrWaterSim.x;
    UNITY_UNROLL
    for (int b = 2; b >= 0; b--)
    {
        if (b < bands)
        {
            float4 band = PurrWaterBand(b);
            float2 uv = xz * band.x - band.yz;
            float4 data = SAMPLE_TEXTURE2D_ARRAY(_PurrWaterAdditional, s_purr_water_trilinear_repeat_sampler, uv, b);
            float fade = PurrWaterFade(distanceToCamera, b);
            // each band roughly has a maximum Jacobian of 4 (HDRP): faded bands count as calm water
            jacobianSurface += lerp(4.0, data.z, fade);
            jacobianDeep += lerp(4.0 * PURR_WATER_DEEP_FOAM_JACOBIAN_OVER_ESTIMATION, data.z, fade);
            float2 g = data.xy * fade;
            surfaceGradient += g;
            if (b < 2)
                lowFrequencyGradient += g;
        }
    }
}

// ---- Mobile: Gerstner waves (GPU Gems 1, chapter 1) ----
void PurrWaterGerstner(float2 xz, float time, out float3 displacement, out float3 normalLocal, out float jacobian)
{
    displacement = 0.0;
    float3 n = float3(0.0, 1.0, 0.0);
    float jxx = 1.0, jzz = 1.0, jxz = 0.0;
    UNITY_UNROLL
    for (int i = 0; i < 4; i++)
    {
        float4 w = _PurrWaterWaves[i];
        float q = _PurrWaterWaveQ[i];
        float k = w.z;
        float omega = sqrt(PURR_WATER_GRAVITY * k);
        float f = k * dot(w.xy, xz) - omega * time;
        float s, c;
        sincos(f, s, c);
        float a = w.w;
        displacement += float3(q * a * w.x * c, a * s, q * a * w.y * c);
        float wa = k * a;
        n.x -= w.x * wa * c;
        n.z -= w.y * wa * c;
        n.y -= q * wa * s;
        jxx -= q * wa * w.x * w.x * s;
        jzz -= q * wa * w.y * w.y * s;
        jxz -= q * wa * w.x * w.y * s;
    }
    normalLocal = normalize(n);
    jacobian = jxx * jzz - jxz * jxz;
}

// ---- the surface's height at a world position (underwater tests): the displacement's fixed point under the point ----
float PurrWaterSurfaceHeight(float3 positionWS)
{
    float2 target = PurrWaterLocalXZ(positionWS);
    float2 p = target;
    float3 d = 0.0;
    UNITY_UNROLL
    for (int i = 0; i < 3; i++)
    {
#if defined(PURR_WATER_MOBILE)
        float3 nrm; float jac;
        PurrWaterGerstner(p, _PurrWaterSim.z, d, nrm, jac);
#else
        d = PurrWaterDisplacementFFT(p, 0.0);
#endif
        p = target - d.xz;
    }
#if defined(PURR_WATER_MOBILE)
    float3 nrm2; float jac2;
    PurrWaterGerstner(p, _PurrWaterSim.z, d, nrm2, jac2);
#else
    d = PurrWaterDisplacementFFT(p, 0.0);
#endif
    return _PurrWaterOrigin.y + d.y + PurrWaterDeformation(p);
}

// a world position lies in the water body (below the surface, above the volume's bottom, inside a finite extent)
bool PurrWaterIsUnderwater(float3 positionWS)
{
    float2 xz = PurrWaterLocalXZ(positionWS);
    if (!PurrWaterInside(xz, 0.0))
        return false;
    if (positionWS.y < _PurrWaterOrigin.y - _PurrWaterExtent.z)
        return false;
    if (positionWS.y > _PurrWaterOrigin.y + _PurrWaterSim.w * 1.5 + 0.05)
        return false;
    return positionWS.y < PurrWaterSurfaceHeight(positionWS);
}

// ---- HDRP's foam erosion (FoamUtilities.hlsl) ----
float PurrWaterFoamErosion(float foamTime, float2 position, bool isSurfaceFoam, float lod)
{
    float2 currentDirection = float2(cos(_PurrWaterOrientation.x), sin(_PurrWaterOrientation.x)) * 3.0;
    float2 lerpFactors = frac(_PurrWaterSim.z * 0.5 * _PurrWaterFoam.y + float2(0.0, 0.5));
    float2 uvA = position - currentDirection * lerpFactors.x;
    float2 uvB = position - currentDirection * lerpFactors.y;
    float lerpFactor = _PurrWaterFoam.y > 0.0 ? pow(cos(lerpFactors.x * PI), 2) : 0.0;

    float4 masksA, masksB = 0.0;
    if (isSurfaceFoam)
    {
        masksA = SAMPLE_TEXTURE2D(_PurrWaterFoamTexture, s_purr_water_trilinear_repeat_sampler, uvA * _PurrWaterFoam.x);
        if (_PurrWaterFoam.y > 0.0)
            masksB = SAMPLE_TEXTURE2D(_PurrWaterFoamTexture, s_purr_water_trilinear_repeat_sampler, uvB * _PurrWaterFoam.x);
    }
    else
    {
        masksA = SAMPLE_TEXTURE2D_LOD(_PurrWaterFoamTexture, s_purr_water_trilinear_repeat_sampler, uvA * _PurrWaterFoam.x, lod);
        if (_PurrWaterFoam.y > 0.0)
            masksB = SAMPLE_TEXTURE2D_LOD(_PurrWaterFoamTexture, s_purr_water_trilinear_repeat_sampler, uvB * _PurrWaterFoam.x, lod);
    }
    float4 masks = lerp(masksA, masksB, lerpFactor);

    float microDistanceField = masks.r;
    float temporalNoise = masks.g;
    float foamNoise = saturate(masks.b);
    float macroDistanceField = masks.a;

    foamTime = saturate(foamTime);
    float initialFoamTime = pow(foamTime, 32);
    float microInfluence = lerp(0.05, 0.6, foamTime);
    float temporalInfluence = lerp(0.1, 0.2, foamTime);
    float erosion = saturate(temporalNoise * temporalInfluence + microDistanceField * microInfluence);
    foamTime -= erosion;
    foamTime = smoothstep(0.1, 0.9, foamTime);

    float alpha = 0.0, distanceFieldInAlpha = 0.0;
    if (isSurfaceFoam)
    {
        alpha = Remap(foamTime, 1.0, 0.0, 1.0, macroDistanceField);
        alpha = saturate(alpha * lerp(5.0, 0.1, foamTime));
        distanceFieldInAlpha = 1.0 - 0.45 * lerp(macroDistanceField, microDistanceField, 0.5);
    }
    foamTime += initialFoamTime;
    float fadeOverTime = saturate(1.0 - foamTime);
    return isSurfaceFoam ? alpha * distanceFieldInAlpha * foamNoise * fadeOverTime : fadeOverTime;
}

// ---- HDRP's scattering of the water body ----
float PurrWaterHeightScattering(float lowFrequencyHeight, float distanceToCamera)
{
    lowFrequencyHeight = lerp(0.5, lowFrequencyHeight, PurrWaterFade(distanceToCamera * 2.0, 0));
    return lerp(0.0, PURR_WATER_HEIGHT_SCATTERING_INTENSITY, lowFrequencyHeight) * _PurrWaterScattering2.x;
}

float PurrWaterDisplacementScattering(float horizontalDisplacement)
{
    float scattering = PURR_WATER_DISPLACEMENT_SCATTERING_INTENSITY * horizontalDisplacement / max(_PurrWaterOrientation.y * PURR_WATER_CHOPPINESS, 1e-3);
    return scattering * _PurrWaterScattering2.y;
}

// the water body's colour where light scatters back (HDRP's EvaluateScatteringColor)
float3 PurrWaterScatteringColor(float distanceToCamera, float lowFrequencyHeight, float horizontalDisplacement, float3 absorptionTint, float deepFoam)
{
    float terms = saturate(PURR_WATER_AMBIENT_SCATTERING_INTENSITY * _PurrWaterScattering.w +
                           PurrWaterHeightScattering(lowFrequencyHeight, distanceToCamera) +
                           PurrWaterDisplacementScattering(horizontalDisplacement));
    return _PurrWaterScattering.rgb * terms * (1.0 - absorptionTint) * (1.0 + deepFoam);
}

// HDRP's tip thickness: thin wave crests let the light through
float PurrWaterTipThickness(float3 V, float3 lowFrequencyNormal, float lowFrequencyHeight)
{
    float tipHeight = saturate(lowFrequencyHeight * 2.0 - 1.0);
    float3 refracted = refract(-V, lowFrequencyNormal, PURR_WATER_INV_IOR);
    float h = saturate(max(0.01, tipHeight));
    return 1.0 - saturate(1.0 + refracted.y - 0.2) * (h * h) / 0.4;
}

// HDRP's GetPhaseTerm: the light scattered through the waves towards the camera
float PurrWaterPhase(float3 L, float3 V, float3 lowFrequencyNormal, float tipThickness)
{
    float3 biased = L;
    biased.y -= (1.0 - PURR_WATER_INV_IOR) * 2.0;
    biased = normalize(biased);
    float3 ray = refract(-V, lowFrequencyNormal, PURR_WATER_INV_IOR);
    float cos0RL = dot(ray, biased);
    float anisotropy = lerp(PURR_WATER_TIP_ANISOTROPY, PURR_WATER_BODY_ANISOTROPY, tipThickness);
    return CornetteShanksPhasePartVarying(anisotropy, cos0RL) * lerp(_PurrWaterScattering2.z, _PurrWaterScattering2.w, tipThickness);
}

// Karis' analytic environment BRDF (mobile): the specular reflectance of the water's F0 at a roughness
float PurrWaterEnvSpecular(float NdotV, float perceptualRoughness)
{
    const float4 c0 = float4(-1.0, -0.0275, -0.572, 0.022);
    const float4 c1 = float4(1.0, 0.0425, 1.04, -0.04);
    float4 r = perceptualRoughness * c0 + c1;
    float a004 = min(r.x * r.x, exp2(-9.28 * NdotV)) * r.x + r.y;
    float2 ab = float2(-1.04, 1.04) * a004 + r.zw;
    return PURR_WATER_FRESNEL0 * ab.x + ab.y;
}

// the caustics of the surface on what lies below it (High: the caustics texture of the simulation, planar from above)
float PurrWaterCausticsAt(float3 positionWS, float depthBelowSurface)
{
    if (_PurrWaterCaustics.x <= 0.0)
        return 1.0;
    float weight = saturate(depthBelowSurface / max(_PurrWaterCaustics.z, 1e-3));
    float2 uv = PurrWaterLocalXZ(positionWS) * _PurrWaterCaustics.y + 0.5;
    float sharpness = (1.0 - weight) * 3.0;
    float c = SAMPLE_TEXTURE2D_BIAS(_PurrWaterCausticsTexture, s_purr_water_trilinear_repeat_sampler, uv, sharpness).x;
    return 1.0 + c * weight * _PurrWaterCaustics.x;
}

// procedural caustics (Mobile, and when the simulation has none)
float PurrWaterCausticsProcedural(float2 p, float t)
{
    float2 q = p * 0.45;
    float c = 0.0;
    UNITY_UNROLL
    for (int i = 0; i < 3; i++)
    {
        q = float2(q.x * 1.6 - q.y * 1.2, q.x * 1.2 + q.y * 1.6) * 0.9 + t * 0.18;
        c += abs(sin(q.x + sin(q.y + t * 0.6)) * cos(q.y * 1.1 + sin(q.x * 0.9 - t * 0.5)));
    }
    c /= 3.0;
    return pow(saturate(1.0 - c), 6.0) * 4.0;
}

#endif
