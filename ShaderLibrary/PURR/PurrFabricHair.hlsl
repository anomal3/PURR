#ifndef PURR_FABRIC_HAIR_INCLUDED
#define PURR_FABRIC_HAIR_INCLUDED

// PURR/Lit's Material Types Fabric Cotton/Wool, Fabric Silk and Hair (HDRP's Fabric and Hair - Kajiya-Kay - BSDFs), in URP's
// lighting units (HDRP's BSDF x PI: URP's lights carry no 1/PI). Keywords _PURR_FABRIC_COTTON, _PURR_FABRIC_SILK,
// _PURR_HAIR (PURR/Lit's shader_feature); the material's inputs are PURR/Lit's (PurrLitInput.hlsl: _SpecularColor,
// _Anisotropy, _SecondarySpecularColor, _SpecularShift, _SecondarySpecularShift, _SecondarySmoothness, _TransmissionColor,
// _RimTransmissionIntensity). Lighting.hlsl's LightingPhysicallyBased and GlobalIllumination call it.
// Cotton / wool: Charlie sheen (D_Charlie x V_Ashikhmin, the specular colour as the sheen's tint, no Fresnel) + HDRP's fabric
// Lambert; its environment term from the sheen's directional albedo (the table below: HDRP's Charlie FGD texture,
// integrated offline). Silk: anisotropic GGX (Smith joint) + Disney diffuse, the environment through HDRP's stretched
// normal. Hair: Kajiya-Kay's two shifted lobes (primary: specular colour, secondary: secondary colour, smoothness), the
// scatter / rim transmission hack, Lambert diffuse; the strand runs along the UV's v (HDRP's default (0, -1, 0)).
// Hair Marschner (_PURR_HAIR_MARSCHNER, HDRP's Physical hair without its LUTs): the R, TT and TRT paths - HDRP's Gaussian
// longitudinal scattering (cuticle tilt; widths roughness x 1 / 0.5 / 2 as Karis') and attenuations (Fresnel, absorption from the base
// colour by Chiang's mapping), Karis' fits for the azimuthal terms ("Physically Based Hair Shading in Unreal", in place of
// HDRP's preintegrated azimuthal texture) and Karis' multiple scattering approximation (wrapped Kajiya-Kay diffuse,
// sqrt(base colour), tinted in the shadow; _HairScatter). No diffuse lobe.

#if defined(_PURR_FABRIC_COTTON) || defined(_PURR_FABRIC_SILK) || defined(_PURR_HAIR) || defined(_PURR_HAIR_MARSCHNER)
#define PURR_SPECIAL_BSDF

static float3 purrTangentWS = float3(1.0, 0.0, 0.0);
static float3 purrBitangentWS = float3(0.0, 0.0, 1.0);
static float3 purrGeomNormalWS = float3(0.0, 1.0, 0.0);

// the tangent frame around the shading normal (UniversalFragmentPBR, before the lights)
void PurrSetupSpecialFrame(float3x3 tangentToWorld, float3 normalWS)
{
    float3 t = tangentToWorld[0];
    t = t - normalWS * dot(t, normalWS);
    purrTangentWS = SafeNormalize(t);
    float s = dot(cross(normalWS, purrTangentWS), tangentToWorld[1]) < 0.0 ? -1.0 : 1.0;
    purrBitangentWS = cross(normalWS, purrTangentWS) * s;
    float3 g = tangentToWorld[2];
    float g2 = dot(g, g);
    purrGeomNormalWS = g2 > 1e-8 ? g * rsqrt(max(g2, 1e-8)) : normalWS;
}

float PurrBlinnPhongExponent(float perceptualRoughness)
{
    float r = max(PerceptualRoughnessToRoughness(perceptualRoughness), 1e-3);
    return clamp(2.0 * rcp(r * r) - 2.0, FLT_EPS, rcp(FLT_EPS));
}

// Karis' analytic environment BRDF (mobile approximation of the split-sum GGX FGD)
float3 PurrEnvBRDFApprox(float3 f0, float perceptualRoughness, float NdotV)
{
    const float4 c0 = float4(-1.0, -0.0275, -0.572, 0.022);
    const float4 c1 = float4(1.0, 0.0425, 1.04, -0.04);
    float4 r = perceptualRoughness * c0 + c1;
    float a004 = min(r.x * r.x, exp2(-9.28 * NdotV)) * r.x + r.y;
    float2 ab = float2(-1.04, 1.04) * a004 + r.zw;
    return f0 * ab.x + ab.y;
}

#if defined(_PURR_FABRIC_COTTON)
// directional albedo of the cotton sheen (F = 1): rows perceptual roughness (j + 0.5) / 16, columns NdotV (i + 0.5) / 16
static const float k_PurrCharlieFGD[256] =
{
    2.7970, 0.1839, 0.0070, 0.0001, 0.0000, 0.0000, 0.0000, 0.0000, 0.0000, 0.0000, 0.0000, 0.0000, 0.0000, 0.0000, 0.0000, 0.0000,
    2.3461, 0.9560, 0.3978, 0.1583, 0.0586, 0.0198, 0.0059, 0.0016, 0.0003, 0.0001, 0.0000, 0.0000, 0.0000, 0.0000, 0.0000, 0.0000,
    1.7538, 1.0006, 0.5954, 0.3537, 0.2064, 0.1170, 0.0638, 0.0332, 0.0163, 0.0074, 0.0030, 0.0011, 0.0003, 0.0001, 0.0000, 0.0000,
    1.4013, 0.9255, 0.6373, 0.4422, 0.3053, 0.2082, 0.1394, 0.0910, 0.0576, 0.0351, 0.0202, 0.0109, 0.0054, 0.0023, 0.0008, 0.0001,
    1.1765, 0.8438, 0.6295, 0.4745, 0.3577, 0.2681, 0.1989, 0.1453, 0.1041, 0.0728, 0.0492, 0.0318, 0.0194, 0.0108, 0.0052, 0.0018,
    1.0233, 0.7738, 0.6072, 0.4819, 0.3835, 0.3044, 0.2401, 0.1875, 0.1445, 0.1094, 0.0809, 0.0581, 0.0399, 0.0258, 0.0151, 0.0073,
    0.9139, 0.7167, 0.5822, 0.4786, 0.3950, 0.3257, 0.2676, 0.2184, 0.1765, 0.1408, 0.1104, 0.0846, 0.0629, 0.0447, 0.0296, 0.0174,
    0.8328, 0.6707, 0.5586, 0.4709, 0.3989, 0.3381, 0.2859, 0.2406, 0.2010, 0.1663, 0.1358, 0.1090, 0.0854, 0.0648, 0.0468, 0.0311,
    0.7710, 0.6335, 0.5376, 0.4619, 0.3989, 0.3450, 0.2981, 0.2566, 0.2198, 0.1868, 0.1571, 0.1304, 0.1063, 0.0845, 0.0648, 0.0470,
    0.7230, 0.6032, 0.5194, 0.4528, 0.3969, 0.3487, 0.3062, 0.2683, 0.2342, 0.2031, 0.1748, 0.1488, 0.1249, 0.1029, 0.0825, 0.0636,
    0.6848, 0.5784, 0.5038, 0.4442, 0.3940, 0.3504, 0.3118, 0.2770, 0.2453, 0.2162, 0.1894, 0.1645, 0.1413, 0.1195, 0.0991, 0.0799,
    0.6542, 0.5579, 0.4904, 0.4365, 0.3908, 0.3510, 0.3156, 0.2834, 0.2540, 0.2268, 0.2015, 0.1778, 0.1555, 0.1344, 0.1144, 0.0953,
    0.6291, 0.5409, 0.4790, 0.4295, 0.3876, 0.3510, 0.3182, 0.2884, 0.2610, 0.2355, 0.2117, 0.1892, 0.1679, 0.1476, 0.1282, 0.1096,
    0.6085, 0.5266, 0.4693, 0.4234, 0.3845, 0.3505, 0.3200, 0.2922, 0.2665, 0.2426, 0.2201, 0.1989, 0.1786, 0.1592, 0.1406, 0.1225,
    0.5912, 0.5145, 0.4609, 0.4180, 0.3817, 0.3498, 0.3213, 0.2952, 0.2711, 0.2485, 0.2273, 0.2072, 0.1879, 0.1694, 0.1515, 0.1342,
    0.5767, 0.5042, 0.4537, 0.4133, 0.3791, 0.3491, 0.3221, 0.2976, 0.2748, 0.2535, 0.2334, 0.2143, 0.1960, 0.1784, 0.1613, 0.1446
};

float PurrCharlieFGD(float NdotV, float perceptualRoughness)
{
    float2 p = saturate(float2(NdotV, perceptualRoughness)) * 16.0 - 0.5;
    float2 f = frac(p);
    int2 i0 = clamp((int2)floor(p), 0, 15);
    int2 i1 = min(i0 + 1, 15);
    float a = lerp(k_PurrCharlieFGD[i0.y * 16 + i0.x], k_PurrCharlieFGD[i0.y * 16 + i1.x], f.x);
    float b = lerp(k_PurrCharlieFGD[i1.y * 16 + i0.x], k_PurrCharlieFGD[i1.y * 16 + i1.x], f.x);
    return lerp(a, b, f.y);
}
#endif

#if defined(_PURR_HAIR_MARSCHNER)
// HDRP's Gaussian: beta is the variance (roughness = perceptual^2)
float3 PurrHairGaussian(float3 thetaH, float3 beta)
{
    beta = max(beta, 1e-5);
    return rsqrt(TWO_PI * beta) * exp(-thetaH * thetaH / (2.0 * beta));
}

// Chiang et al. 2016 (HDRP's AbsorptionFromReflectance): absorption from the hair's colour, radial roughness beta
float3 PurrHairAbsorption(float3 color, float beta)
{
    float d = (((((0.245 * beta) + 5.574) * beta - 10.73) * beta + 2.532) * beta - 0.215) * beta + 5.969;
    float3 l = log(max(color, 1e-3)) / d;
    return l * l;
}

// R + TT + TRT (+ multiple scattering) for light L and view V around the strand T; skipTT for the environment (HDRP)
float3 PurrMarschner(float3 V, float3 L, float3 T, float3 color, float perceptualRoughness, float shadow, bool skipTT)
{
    float sinThetaO = clamp(dot(T, V), -1.0, 1.0);
    float sinThetaI = clamp(dot(T, L), -1.0, 1.0);
    float thetaO = FastASin(sinThetaO);
    float thetaI = FastASin(sinThetaI);
    float thetaH = (thetaI + thetaO) * 0.5;
    float cosThetaD = cos((thetaO - thetaI) * 0.5);
    float cosThetaO = cos(thetaO);
    float3 vp = V - sinThetaO * T;
    float3 lp = L - sinThetaI * T;
    float cosPhi = dot(lp, vp) * rsqrt(dot(lp, lp) * dot(vp, vp) + 1e-5);
    float sinThetaT = sinThetaO / 1.55;
    float cosThetaT = sqrt(saturate(1.0 - sinThetaT * sinThetaT));

    float cuticle = radians(_CuticleAngle);
    float3 alpha = float3(-cuticle, cuticle * 0.5, cuticle * 1.5);
    // longitudinal widths as Karis': the standard deviation = roughness (R), / 2 (TT), x 2 (TRT) - HDRP's variance =
    // roughness spread R's highlight over ~17 degrees at smoothness 0.7: no visible band on dark hair
    float roughness = PerceptualRoughnessToRoughness(perceptualRoughness);
    float3 sigma = max(float3(roughness, roughness * 0.5, roughness * 2.0), 0.02);
    float3 M = PurrHairGaussian(thetaH - alpha, sigma * sigma);
    float etaPrime = 1.19 / cosThetaD + 0.36 * cosThetaD; // Karis' modified index for IOR 1.55
    float3 mu = PurrHairAbsorption(color, 1.0 - _RadialSmoothness);
    const float f0 = 0.0465;

    // R
    float3 S = M.x * 0.25 * sqrt(saturate(0.5 + 0.5 * cosPhi)) * F_Schlick(f0, sqrt(saturate(0.5 + 0.5 * dot(L, V))));
    // TT (h = 0)
    if (!skipTT)
    {
        float F = F_Schlick(f0, cosThetaO);
        float3 Tr = exp(-mu * (2.0 / max(cosThetaT, 1e-3)));
        S += M.y * exp(-3.65 * cosPhi - 3.98) * (1.0 - F) * (1.0 - F) * Tr;
    }
    // TRT (h = sqrt(3) / 2)
    {
        float F = F_Schlick(f0, cosThetaO * 0.5);
        float sinGammaT = 0.86602540378 / etaPrime;
        float cosGammaT = sqrt(saturate(1.0 - sinGammaT * sinGammaT));
        float3 Tr = exp(-mu * (2.0 * cosGammaT / max(cosThetaT, 1e-3)));
        S += M.z * exp(17.0 * cosPhi - 16.78) * (1.0 - F) * (1.0 - F) * F * Tr * Tr;
    }
    S = max(S, 0.0);
    // Karis' multiple scattering: wrapped diffuse around the fibre, tinted where the light is shadowed
    float kajiya = 1.0 - abs(sinThetaI);
    float3 fakeNormal = SafeNormalize(V - T * sinThetaO);
    float wrapNdotL = saturate((dot(fakeNormal, L) + 1.0) * 0.25);
    float luma = max(dot(color, float3(0.2126, 0.7152, 0.0722)), 1e-4);
    float3 scatterTint = pow(max(color / luma, 1e-4), 1.0 - saturate(shadow));
    S += INV_PI * lerp(wrapNdotL, kajiya, 0.33) * _HairScatter * sqrt(max(color, 0.0)) * scatterTint;
    return S * PI; // URP's lights carry no 1 / PI
}
#endif

// direct light: (diffuse + specular) x the light, N.L included (URP's LightingPhysicallyBased)
half3 PurrSpecialBSDF(BRDFData brdfData, half3 lightColor, half3 L, float attenuation, half3 N, half3 V)
{
    float NdotL = dot(N, L);
    float NdotV = dot(N, V);
    float clampedNdotV = max(NdotV, 1e-4);
    float clampedNdotL = saturate(NdotL);
    float3 H = SafeNormalize(float3(L) + float3(V));
    float NdotH = saturate(dot(N, H));
    float LdotH = saturate(dot(L, H));
    float LdotV = dot(L, V);
    float perceptualRoughness = brdfData.perceptualRoughness;
    float3 diffuse;
    float3 specular;
#if defined(_PURR_FABRIC_COTTON)
    float roughness = max(PerceptualRoughnessToRoughness(perceptualRoughness), 1e-3);
    specular = _SpecularColor.rgb * (D_Charlie(NdotH, roughness) * V_Ashikhmin(clampedNdotL, clampedNdotV) * PI * clampedNdotL);
    diffuse = brdfData.diffuse * (FabricLambertNoPI(roughness) * clampedNdotL);
#elif defined(_PURR_FABRIC_SILK)
    float roughnessT, roughnessB;
    ConvertAnisotropyToRoughness(perceptualRoughness, _Anisotropy, roughnessT, roughnessB);
    roughnessT = max(roughnessT, 1e-3);
    roughnessB = max(roughnessB, 1e-3);
    float3 T = purrTangentWS, B = purrBitangentWS;
    float partLambdaV = GetSmithJointGGXAnisoPartLambdaV(dot(T, V), dot(B, V), clampedNdotV, roughnessT, roughnessB);
    float DV = DV_SmithJointGGXAniso(dot(T, H), dot(B, H), NdotH, clampedNdotV, dot(T, L), dot(B, L), abs(NdotL), roughnessT, roughnessB, partLambdaV);
    specular = F_Schlick(_SpecularColor.rgb, LdotH) * (DV * PI * clampedNdotL);
    diffuse = brdfData.diffuse * (DisneyDiffuseNoPI(clampedNdotV, abs(NdotL), LdotV, perceptualRoughness) * clampedNdotL);
#elif defined(_PURR_HAIR_MARSCHNER)
    // the light's shadow inside the attenuation (multiple scattering's tint)
    specular = PurrMarschner(V, L, -purrBitangentWS, brdfData.albedo, perceptualRoughness, attenuation, false);
    diffuse = 0.0;
#else // _PURR_HAIR
    float3 T = -purrBitangentWS; // the strand: root to tip along -v (HDRP's default (0, -1, 0))
    float3 t1 = ShiftTangent(T, N, _SpecularShift);
    float3 t2 = ShiftTangent(T, N, _SecondarySpecularShift);
    float e1 = PurrBlinnPhongExponent(perceptualRoughness);
    float e2 = PurrBlinnPhongExponent(1.0 - _SecondarySmoothness);
    float3 lobes = _SpecularColor.rgb * D_KajiyaKay(t1, H, e1) + _SecondarySpecularColor.rgb * D_KajiyaKay(t2, H, e2);
    float geomNdotV = dot(purrGeomNormalWS, V);
    float F = F_Schlick(0.0465, LdotH); // HDRP's DEFAULT_HAIR_SPECULAR_VALUE
    specular = 0.25 * F * lobes * (PI * clampedNdotL * saturate(geomNdotV * FLT_MAX));
    // Yibing's and Morten's scatter: light through the hair from behind, the rim
    float scatter1 = pow(saturate(-LdotV), 9.0) * pow(saturate(1.0 - geomNdotV * geomNdotV), 12.0);
    float scatter2 = saturate(PositivePow(1.0 - geomNdotV, 20.0));
    specular += (scatter1 + _RimTransmissionIntensity * scatter2) * _TransmissionColor.rgb * PI;
    diffuse = brdfData.diffuse * clampedNdotL;
#endif
    half3 radiance = lightColor * attenuation;
#if defined(PURR_SPLIT_DIFFUSE)
    purrSplitDiffuse += diffuse * radiance;
#endif
    return half3((diffuse + specular) * radiance);
}

// the environment: the reflection direction and roughness to sample (silk: HDRP's stretched normal; hair: its secondary lobe)
void PurrSpecialReflection(half3 normalWS, half3 viewDirectionWS, float perceptualRoughness, out half3 reflectVector, out float iblPerceptualRoughness)
{
    float3 iblN = normalWS;
    iblPerceptualRoughness = perceptualRoughness;
#if defined(_PURR_FABRIC_SILK)
    float r;
    GetGGXAnisotropicModifiedNormalAndRoughness(purrBitangentWS, purrTangentWS, normalWS, viewDirectionWS, _Anisotropy, perceptualRoughness, iblN, r);
    iblPerceptualRoughness = r;
#elif defined(_PURR_HAIR)
    iblPerceptualRoughness = 1.0 - _SecondarySmoothness;
#elif defined(_PURR_HAIR_MARSCHNER)
    iblPerceptualRoughness = saturate(perceptualRoughness + 0.1); // HDRP: R and TRT 0.1 rougher for the environment
#endif
    reflectVector = reflect(-viewDirectionWS, iblN);
}

// the environment's specular FGD and the diffuse FGD (HDRP's preintegrated terms; Marschner: HDRP's BSDF with the light
// along the normal, without TT - per unit of radiance)
float3 PurrSpecialSpecularFGD(float NdotV, float perceptualRoughness, BRDFData brdfData, float3 N, float3 V)
{
#if defined(_PURR_HAIR_MARSCHNER)
    return PurrMarschner(V, N, -purrBitangentWS, brdfData.albedo, saturate(perceptualRoughness + 0.1), 1.0, true) * INV_PI;
#elif defined(_PURR_FABRIC_COTTON)
    return _SpecularColor.rgb * PurrCharlieFGD(NdotV, perceptualRoughness);
#elif defined(_PURR_FABRIC_SILK)
    return PurrEnvBRDFApprox(_SpecularColor.rgb, perceptualRoughness, NdotV);
#else
    return PurrEnvBRDFApprox(0.0465, 1.0 - _SecondarySmoothness, NdotV) * _SecondarySpecularColor.rgb;
#endif
}

float PurrSpecialDiffuseFGD(float perceptualRoughness)
{
#if defined(_PURR_FABRIC_COTTON)
    return FabricLambertNoPI(PerceptualRoughnessToRoughness(perceptualRoughness));
#elif defined(_PURR_HAIR_MARSCHNER)
    return _HairScatter; // the ambient's multiple scattering (HDRP skips the indirect diffuse of Marschner hair)
#else
    return 1.0;
#endif
}

#endif
#endif
