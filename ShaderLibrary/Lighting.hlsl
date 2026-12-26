#ifndef UNIVERSAL_LIGHTING_INCLUDED
#define UNIVERSAL_LIGHTING_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/BRDF.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Debug/Debugging3D.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GlobalIllumination.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RealtimeLights.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/AmbientOcclusion.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DBuffer.hlsl"

#if defined(LIGHTMAP_ON)
    #define DECLARE_LIGHTMAP_OR_SH(lmName, shName, index) float2 lmName : TEXCOORD##index
    #define OUTPUT_LIGHTMAP_UV(lightmapUV, lightmapScaleOffset, OUT) OUT.xy = lightmapUV.xy * lightmapScaleOffset.xy + lightmapScaleOffset.zw;
    #define OUTPUT_SH4(absolutePositionWS, normalWS, viewDir, OUT, OUT_OCCLUSION)
    #define OUTPUT_SH(normalWS, OUT)
#else
    #define DECLARE_LIGHTMAP_OR_SH(lmName, shName, index) half3 shName : TEXCOORD##index
    #define OUTPUT_LIGHTMAP_UV(lightmapUV, lightmapScaleOffset, OUT)
    #ifdef USE_APV_PROBE_OCCLUSION
        #define OUTPUT_SH4(absolutePositionWS, normalWS, viewDir, OUT, OUT_OCCLUSION) OUT.xyz = SampleProbeSHVertex(absolutePositionWS, normalWS, viewDir, OUT_OCCLUSION)
    #else
        #define OUTPUT_SH4(absolutePositionWS, normalWS, viewDir, OUT, OUT_OCCLUSION) OUT.xyz = SampleProbeSHVertex(absolutePositionWS, normalWS, viewDir)
    #endif
    // Note: This is the legacy function, which does not support APV.
    // Kept to avoid breaking shaders still calling it (UUM-37723)
    #define OUTPUT_SH(normalWS, OUT) OUT.xyz = SampleSHVertex(normalWS)
#endif

///////////////////////////////////////////////////////////////////////////////
//                      Lighting Functions                                   //
///////////////////////////////////////////////////////////////////////////////
half3 LightingLambert(half3 lightColor, half3 lightDir, half3 normal)
{
    half NdotL = saturate(dot(normal, lightDir));
    return lightColor * NdotL;
}

half3 LightingSpecular(half3 lightColor, half3 lightDir, half3 normal, half3 viewDir, half4 specular, half smoothness)
{
    float3 halfVec = SafeNormalize(float3(lightDir) + float3(viewDir));
    half NdotH = half(saturate(dot(normal, halfVec)));
    half modifier = pow(float(NdotH), float(smoothness)); // Half produces banding, need full precision
    // NOTE: In order to fix internal compiler error on mobile platforms, this needs to be float3
    float3 specularReflection = specular.rgb * modifier;
    return lightColor * specularReflection;
}

half3 LightingPhysicallyBased(BRDFData brdfData, BRDFData brdfDataClearCoat,
    half3 lightColor, half3 lightDirectionWS, float lightAttenuation,
    half3 normalWS, half3 viewDirectionWS,
    half clearCoatMask, bool specularHighlightsOff)
{
#if defined(PURR_SPECIAL_BSDF)
    // PURR: fabric / hair (PurrFabricHair.hlsl)
    return PurrSpecialBSDF(brdfData, lightColor, lightDirectionWS, lightAttenuation, normalWS, viewDirectionWS);
#endif
#if (UNITY_PLATFORM_META_QUEST)
    half NdotL = dot(normalWS, lightDirectionWS);
#else
    half NdotL = saturate(dot(normalWS, lightDirectionWS));
#endif

#if (UNITY_PLATFORM_META_QUEST)
    [branch]
    if (NdotL > 0.0)
    {    
        half3 radiance = lightColor * (lightAttenuation * saturate(NdotL));
#else
        half3 radiance = lightColor * (lightAttenuation * NdotL);
#endif
        half3 brdf = brdfData.diffuse;
#if defined(PURR_SPLIT_DIFFUSE)
        purrSplitDiffuse += brdfData.diffuse * radiance;
#endif
#ifndef _SPECULARHIGHLIGHTS_OFF
        [branch]
        if (!specularHighlightsOff)
        {
            brdf += PurrDirectSpecular(brdfData, normalWS, lightDirectionWS, viewDirectionWS); // PURR

#if defined(_CLEARCOAT) || defined(_CLEARCOATMAP)
            // Clear coat evaluates the specular a second time and has some common terms with the base specular.
            // We rely on the compiler to merge these and compute them only once.
            half brdfCoat = PurrDirectSpecular(brdfDataClearCoat, normalWS, lightDirectionWS, viewDirectionWS).r; // PURR

            // Mix clear coat and base layer using khronos glTF recommended formula
            // https://github.com/KhronosGroup/glTF/blob/master/extensions/2.0/Khronos/KHR_materials_clearcoat/README.md
            // Use NoV for direct too instead of LoH as an optimization (NoV is light invariant).
            half NoV = saturate(dot(normalWS, viewDirectionWS));
            // Use slightly simpler fresnelTerm (Pow4 vs Pow5) as a small optimization.
            // It is matching fresnel used in the GI/Env, so should produce a consistent clear coat blend (env vs. direct)
            half coatFresnel = kDielectricSpec.x + kDielectricSpec.a * Pow4(1.0 - NoV);

            brdf = brdf * (1.0 - clearCoatMask * coatFresnel) + brdfCoat * clearCoatMask;
#endif // _CLEARCOAT
        }
#endif // _SPECULARHIGHLIGHTS_OFF
        return brdf * radiance;
#if (UNITY_PLATFORM_META_QUEST)
    }
#endif
    return 0.0;
}

// PURR: Light Radius Specular - a lamp's sphere (Light.shapeRadius) seen from the surface widens the GGX lobe by half the
// angle it subtends, added in quadrature to the roughness (a mirror's reflection of a sphere of angular radius t is a disc
// of radius t / 2 in half-vector space; the lobe stays normalised). A punctual light's highlight on smooth glass and metal
// is a sub-pixel point: bottles and stemware under the café's lamps sparkled as the camera moved.
void PurrWidenForSourceAngle(inout BRDFData brdfData, half sourceAngle)
{
    if (sourceAngle <= 0.0)
        return;
    half a2 = min(brdfData.roughness2 + 0.25 * sourceAngle * sourceAngle, 1.0);
    brdfData.roughness2 = a2;
    brdfData.roughness = sqrt(a2);
    brdfData.roughness2MinusOne = a2 - 1.0;
    brdfData.normalizationTerm = brdfData.roughness * 4.0 + 2.0;
}

half3 LightingPhysicallyBased(BRDFData brdfData, BRDFData brdfDataClearCoat, Light light, half3 normalWS, half3 viewDirectionWS, half clearCoatMask, bool specularHighlightsOff)
{
    PurrWidenForSourceAngle(brdfData, light.purrSourceAngle); // PURR
    PurrWidenForSourceAngle(brdfDataClearCoat, light.purrSourceAngle);
    return LightingPhysicallyBased(brdfData, brdfDataClearCoat, light.color, light.direction, light.distanceAttenuation * light.shadowAttenuation, normalWS, viewDirectionWS, clearCoatMask, specularHighlightsOff);
}

// Backwards compatibility
half3 LightingPhysicallyBased(BRDFData brdfData, Light light, half3 normalWS, half3 viewDirectionWS)
{
    #ifdef _SPECULARHIGHLIGHTS_OFF
    bool specularHighlightsOff = true;
#else
    bool specularHighlightsOff = false;
#endif
    const BRDFData noClearCoat = (BRDFData)0;
    return LightingPhysicallyBased(brdfData, noClearCoat, light, normalWS, viewDirectionWS, 0.0, specularHighlightsOff);
}

half3 LightingPhysicallyBased(BRDFData brdfData, half3 lightColor, half3 lightDirectionWS, float lightAttenuation, half3 normalWS, half3 viewDirectionWS)
{
    Light light;
    light.color = lightColor;
    light.direction = lightDirectionWS;
    light.distanceAttenuation = lightAttenuation;
    light.shadowAttenuation   = 1;
    light.purrSourceAngle     = 0; // PURR
    return LightingPhysicallyBased(brdfData, light, normalWS, viewDirectionWS);
}

half3 LightingPhysicallyBased(BRDFData brdfData, Light light, half3 normalWS, half3 viewDirectionWS, bool specularHighlightsOff)
{
    const BRDFData noClearCoat = (BRDFData)0;
    return LightingPhysicallyBased(brdfData, noClearCoat, light, normalWS, viewDirectionWS, 0.0, specularHighlightsOff);
}

half3 LightingPhysicallyBased(BRDFData brdfData, half3 lightColor, half3 lightDirectionWS, float lightAttenuation, half3 normalWS, half3 viewDirectionWS, bool specularHighlightsOff)
{
    Light light;
    light.color = lightColor;
    light.direction = lightDirectionWS;
    light.distanceAttenuation = lightAttenuation;
    light.shadowAttenuation   = 1;
    light.purrSourceAngle     = 0; // PURR
    return LightingPhysicallyBased(brdfData, light, viewDirectionWS, specularHighlightsOff, specularHighlightsOff);
}

half3 VertexLighting(float3 positionWS, half3 normalWS)
{
    half3 vertexLightColor = half3(0.0, 0.0, 0.0);

#ifdef _ADDITIONAL_LIGHTS_VERTEX
    uint lightsCount = GetAdditionalLightsCount();
    uint meshRenderingLayers = GetMeshRenderingLayer();

    LIGHT_LOOP_BEGIN(lightsCount)
        Light light = GetAdditionalLight(lightIndex, positionWS);

#ifdef _LIGHT_LAYERS
    if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
#endif
    {
#if defined(UNITY_PLATFORM_META_QUEST)
        if(light.distanceAttenuation > 0.0)
#endif
        {
            half3 lightColor = light.color * light.distanceAttenuation;
            vertexLightColor += LightingLambert(lightColor, light.direction, normalWS);
        }
    }

    LIGHT_LOOP_END
#endif

    return vertexLightColor;
}

struct LightingData
{
    half3 giColor;
    half3 mainLightColor;
    half3 additionalLightsColor;
    half3 vertexLightingColor;
    half3 emissionColor;
};

half3 CalculateLightingColor(LightingData lightingData, half3 albedo)
{
    half3 lightingColor = 0;

    if (IsOnlyAOLightingFeatureEnabled())
    {
        return lightingData.giColor; // Contains white + AO
    }

    if (IsLightingFeatureEnabled(DEBUGLIGHTINGFEATUREFLAGS_GLOBAL_ILLUMINATION))
    {
        lightingColor += lightingData.giColor;
    }

    if (IsLightingFeatureEnabled(DEBUGLIGHTINGFEATUREFLAGS_MAIN_LIGHT))
    {
        lightingColor += lightingData.mainLightColor;
    }

    if (IsLightingFeatureEnabled(DEBUGLIGHTINGFEATUREFLAGS_ADDITIONAL_LIGHTS))
    {
        lightingColor += lightingData.additionalLightsColor;
    }

    if (IsLightingFeatureEnabled(DEBUGLIGHTINGFEATUREFLAGS_VERTEX_LIGHTING))
    {
        lightingColor += lightingData.vertexLightingColor;
    }

    lightingColor *= albedo;

    if (IsLightingFeatureEnabled(DEBUGLIGHTINGFEATUREFLAGS_EMISSION))
    {
        lightingColor += lightingData.emissionColor;
    }

    return lightingColor;
}

half4 CalculateFinalColor(LightingData lightingData, half alpha)
{
    half3 finalColor = CalculateLightingColor(lightingData, 1);

    return half4(finalColor, alpha);
}

half4 CalculateFinalColor(LightingData lightingData, half3 albedo, half alpha, float fogCoord)
{
    half fogFactor = 0;
    #if defined(_FOG_FRAGMENT)
    bool anyFogEnabled = false;
    
    #if defined(FOG_LINEAR_KEYWORD_DECLARED)
    if (FOG_LINEAR)
        anyFogEnabled = true;
    #endif
    
    #if defined(FOG_EXP_KEYWORD_DECLARED)
    if (FOG_EXP)
        anyFogEnabled = true;
    #endif
    
    #if defined(FOG_EXP2_KEYWORD_DECLARED)
    if (FOG_EXP2)
        anyFogEnabled = true;
    #endif
    
    if (anyFogEnabled)
    {
        float viewZ = -fogCoord;
        float nearToFarZ = max(viewZ - _ProjectionParams.y, 0);
        fogFactor = ComputeFogFactorZ0ToFar(nearToFarZ);
    }
    #else  // #if defined(_FOG_FRAGMENT)
    fogFactor = fogCoord;
    #endif // #if defined(_FOG_FRAGMENT)
    half3 lightingColor = CalculateLightingColor(lightingData, albedo);
    half3 finalColor = MixFog(lightingColor, fogFactor);

    return half4(finalColor, alpha);
}

LightingData CreateLightingData(InputData inputData, SurfaceData surfaceData)
{
    LightingData lightingData;

    lightingData.giColor = inputData.bakedGI;
    lightingData.emissionColor = surfaceData.emission;
    lightingData.vertexLightingColor = 0;
    lightingData.mainLightColor = 0;
    lightingData.additionalLightsColor = 0;

    return lightingData;
}

half3 CalculateBlinnPhong(Light light, InputData inputData, SurfaceData surfaceData)
{
    half3 attenuatedLightColor = light.color * (light.distanceAttenuation * light.shadowAttenuation);
    half3 lightDiffuseColor = LightingLambert(attenuatedLightColor, light.direction, inputData.normalWS);

    half3 lightSpecularColor = half3(0,0,0);
    #if defined(_SPECGLOSSMAP) || defined(_SPECULAR_COLOR)
    half smoothness = exp2(10 * surfaceData.smoothness + 1);

    lightSpecularColor += LightingSpecular(attenuatedLightColor, light.direction, inputData.normalWS, inputData.viewDirectionWS, half4(surfaceData.specular, 1), smoothness);
    #endif

#if _ALPHAPREMULTIPLY_ON
    return lightDiffuseColor * surfaceData.albedo * surfaceData.alpha + lightSpecularColor;
#else
    return lightDiffuseColor * surfaceData.albedo + lightSpecularColor;
#endif
}

///////////////////////////////////////////////////////////////////////////////
//                      Fragment Functions                                   //
//       Used by ShaderGraph and others builtin renderers                    //
///////////////////////////////////////////////////////////////////////////////

// PURR: back face shadowing - geometry facing away from a light is in its own shadow, whatever its normal map says: a shadow
// map holds no occluder for a surface's own back face (culled casters, nothing behind a facade shell), so the upper lips of
// a wall's normal-mapped joints lit up in the shade of its own building (bright lines on walls facing away from the sun).
// Faded to 0 over _PurrBackFaceShadow of N.L below 0 (render feature Back Face Shadowing, 0: off); the vertex normal is
// the tangent frame's (none without a normal map: no effect).
float _PurrBackFaceShadow;

half PurrLightFacing(float3 vertexNormalWS, half3 lightDirectionWS)
{
    float len2 = dot(vertexNormalWS, vertexNormalWS);
    if (_PurrBackFaceShadow <= 0.0 || !(len2 > 1e-8))
        return half(1.0);
    return half(saturate(1.0 + dot(vertexNormalWS, (float3)lightDirectionWS) * rsqrt(len2) / _PurrBackFaceShadow));
}

// PURR: HDRP's transmission (Lit's EvaluateBSDF diffT) - light from behind through the material, the transmittance x the
// wrapped N.L of the flipped normal (15 degrees of wrap) x the diffuse colour. Thin objects (leaves, paper, ears): the
// light's shadow taken from its shadow map 5 cm towards the light (HDRP's thin mode biases the lookup the other way: the
// surface's own shadow - the leaf shadowing itself - stays out, occluders between it and the light count; the screen-space
// shadow of the pixel is the leaf's self-shadow). Thick objects: no shadow (HDRP measures their thickness in the shadow
// map; PURR uses the baked thickness for every light). Evaluated before back face shadowing darkens the light.
#if defined(_MATERIAL_FEATURE_TRANSMISSION)
// lightIndex: -1 the main light, else the visible light's index
half PurrTransmissionShadow(int lightIndex, float3 positionWS, half3 lightDirection)
{
    half shadow = half(1.0);
    if (!purrTransmissionThick)
    {
        float3 p = positionWS + lightDirection * 0.05;
        if (lightIndex < 0)
        {
#if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
            float4 shadowCoord = mul(_MainLightWorldToShadow[(int)ComputeCascadeIndex(p)], float4(p, 1.0));
            shadow = half(SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture, sampler_LinearClampCompare, shadowCoord.xyz));
            shadow = LerpWhiteTo(shadow, GetMainLightShadowParams().x);
            shadow = lerp(shadow, half(1.0), GetMainLightShadowFade(p));
#endif
        }
        else
        {
            shadow = AdditionalLightRealtimeShadow(lightIndex, p, lightDirection);
        }
    }
    return shadow;
}

half3 PurrTransmission(BRDFData brdfData, Light light, half3 normalWS, float3 positionWS, int lightIndex)
{
    const float w = 0.258819; // cos(PI / 2 - PI / 12): HDRP's TRANSMISSION_WRAP_LIGHT
    float flipped = saturate((w - dot(normalWS, light.direction)) / ((1.0 + w) * (1.0 + w)));
    half3 t = half3(0.0, 0.0, 0.0);
    if (flipped > 0.0)
    {
        float shadow = PurrTransmissionShadow(lightIndex, positionWS, light.direction);
        t = half3(brdfData.diffuse * purrTransmittance * light.color * (flipped * light.distanceAttenuation * shadow));
    }
#if defined(PURR_SPLIT_DIFFUSE)
    purrSplitDiffuse += t; // HDRP blurs the transmitted light with the rest
#endif
    return t;
}
#if USE_CLUSTER_LIGHT_LOOP
#define PURR_VISIBLE_LIGHT_INDEX(i) ((int)(i))
#else
#define PURR_VISIBLE_LIGHT_INDEX(i) GetPerObjectLightIndex(i)
#endif
#define PURR_TRANSMISSION_MAIN(light) PurrTransmission(brdfData, light, inputData.normalWS, inputData.positionWS, -1)
#define PURR_TRANSMISSION(light, index) PurrTransmission(brdfData, light, inputData.normalWS, inputData.positionWS, PURR_VISIBLE_LIGHT_INDEX(index))
#else
#define PURR_TRANSMISSION_MAIN(light) half3(0.0, 0.0, 0.0)
#define PURR_TRANSMISSION(light, index) half3(0.0, 0.0, 0.0)
#endif

////////////////////////////////////////////////////////////////////////////////
/// PBR lighting...
////////////////////////////////////////////////////////////////////////////////
half4 UniversalFragmentPBR(InputData inputData, SurfaceData surfaceData)
{
    #if defined(_SPECULARHIGHLIGHTS_OFF)
    bool specularHighlightsOff = true;
    #else
    bool specularHighlightsOff = false;
    #endif
    BRDFData brdfData;

    // NOTE: can modify "surfaceData"...
    InitializeBRDFData(surfaceData, brdfData);

    #if defined(DEBUG_DISPLAY)
    half4 debugColor;

    if (CanDebugOverrideOutputColor(inputData, surfaceData, brdfData, debugColor))
    {
        return debugColor;
    }
    #endif

    // Clear-coat calculation...
    BRDFData brdfDataClearCoat = CreateClearCoatBRDFData(surfaceData, brdfData);
#if defined(PURR_SPECIAL_BSDF)
    PurrSetupSpecialFrame(inputData.tangentToWorld, inputData.normalWS); // PURR: fabric / hair's tangent frame
#endif
    half4 shadowMask = CalculateShadowMask(inputData);
    AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(inputData, surfaceData);
    uint meshRenderingLayers = GetMeshRenderingLayer();

#if (UNITY_PLATFORM_META_QUEST)
    if (dot(GetMainLight().direction, inputData.normalWS) <= 0.0)
    {
        inputData.shadowCoord.z = -1; // Force outside of shadowmap
    }
#endif
    
    Light mainLight = GetMainLight(inputData, shadowMask, aoFactor);
    half3 mainTransmission = PURR_TRANSMISSION_MAIN(mainLight); // PURR
    mainLight.shadowAttenuation *= PurrLightFacing(inputData.tangentToWorld[2], mainLight.direction); // PURR
#if PURR_LIT_BRDF
    // PURR Micro Shadowing (HDRP's): the material's occlusion map also shades the sun where it comes in at an angle
    mainLight.shadowAttenuation *= half(ComputeMicroShadowing(surfaceData.occlusion, saturate(dot(inputData.normalWS, mainLight.direction)), _PurrLitParams.y));
#endif

    // NOTE: We don't apply AO to the GI here because it's done in the lighting calculation below...
    MixRealtimeAndBakedGI(mainLight, inputData.normalWS, inputData.bakedGI);

    LightingData lightingData = CreateLightingData(inputData, surfaceData);

    // PURR: specular horizon occlusion against the vertex normal (the tangent frame's; none without a normal map)
    lightingData.giColor = GlobalIllumination(brdfData, brdfDataClearCoat, surfaceData.clearCoatMask,
                                              inputData.bakedGI, aoFactor.indirectAmbientOcclusion, inputData.positionWS,
                                              inputData.normalWS, inputData.viewDirectionWS, inputData.normalizedScreenSpaceUV,
                                              PurrHorizonOcclusion(inputData.viewDirectionWS, inputData.normalWS, inputData.tangentToWorld[2]));
#ifdef _LIGHT_LAYERS
    if (IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers))
#endif
    {
        lightingData.mainLightColor = LightingPhysicallyBased(brdfData, brdfDataClearCoat,
                                                              mainLight,
                                                              inputData.normalWS, inputData.viewDirectionWS,
                                                              surfaceData.clearCoatMask, specularHighlightsOff) + mainTransmission;
    }

    #if defined(_ADDITIONAL_LIGHTS)
    uint pixelLightCount = GetAdditionalLightsCount();

    #if USE_CLUSTER_LIGHT_LOOP
    [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
    {
        CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK

        Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
        half3 transmission = PURR_TRANSMISSION(light, lightIndex); // PURR
        light.shadowAttenuation *= PurrLightFacing(inputData.tangentToWorld[2], light.direction); // PURR

#ifdef _LIGHT_LAYERS
        if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
#endif
        {
            lightingData.additionalLightsColor += LightingPhysicallyBased(brdfData, brdfDataClearCoat, light,
                                                                          inputData.normalWS, inputData.viewDirectionWS,
                                                                          surfaceData.clearCoatMask, specularHighlightsOff) + transmission;
        }
    }
    #endif

    LIGHT_LOOP_BEGIN(pixelLightCount)
        Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
        half3 transmission = PURR_TRANSMISSION(light, lightIndex); // PURR
        light.shadowAttenuation *= PurrLightFacing(inputData.tangentToWorld[2], light.direction); // PURR

#ifdef _LIGHT_LAYERS
        if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
#endif
        {
#if defined(UNITY_PLATFORM_META_QUEST)
            if(light.distanceAttenuation > 0.0)
#endif
            lightingData.additionalLightsColor += LightingPhysicallyBased(brdfData, brdfDataClearCoat, light,
                                                                          inputData.normalWS, inputData.viewDirectionWS,
                                                                          surfaceData.clearCoatMask, specularHighlightsOff) + transmission;
        }
    LIGHT_LOOP_END
    #endif

    #if defined(_ADDITIONAL_LIGHTS_VERTEX)
    lightingData.vertexLightingColor += inputData.vertexLighting * brdfData.diffuse;
    #if defined(PURR_SPLIT_DIFFUSE)
    purrSplitDiffuse += inputData.vertexLighting * brdfData.diffuse;
    #endif
    #endif

#if REAL_IS_HALF && !defined(UNITY_PLATFORM_META_QUEST) // This is platform specific change targeting performance only
    // Clamp any half.inf+ to HALF_MAX
    return min(CalculateFinalColor(lightingData, surfaceData.alpha), HALF_MAX);
#else
    return CalculateFinalColor(lightingData, surfaceData.alpha);
#endif
}

// Deprecated: Use the version which takes "SurfaceData" instead of passing all of these arguments...
half4 UniversalFragmentPBR(InputData inputData, half3 albedo, half metallic, half3 specular,
    half smoothness, half occlusion, half3 emission, half alpha)
{
    SurfaceData surfaceData;

    surfaceData.albedo = albedo;
    surfaceData.specular = specular;
    surfaceData.metallic = metallic;
    surfaceData.smoothness = smoothness;
    surfaceData.normalTS = half3(0, 0, 1);
    surfaceData.emission = emission;
    surfaceData.occlusion = occlusion;
    surfaceData.alpha = alpha;
    surfaceData.clearCoatMask = 0;
    surfaceData.clearCoatSmoothness = 1;

    return UniversalFragmentPBR(inputData, surfaceData);
}

////////////////////////////////////////////////////////////////////////////////
/// Phong lighting...
////////////////////////////////////////////////////////////////////////////////
half4 UniversalFragmentBlinnPhong(InputData inputData, SurfaceData surfaceData)
{
    #if defined(DEBUG_DISPLAY)
    half4 debugColor;

    if (CanDebugOverrideOutputColor(inputData, surfaceData, debugColor))
    {
        return debugColor;
    }
    #endif

    uint meshRenderingLayers = GetMeshRenderingLayer();
    half4 shadowMask = CalculateShadowMask(inputData);
    AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(inputData, surfaceData);
    Light mainLight = GetMainLight(inputData, shadowMask, aoFactor);

    MixRealtimeAndBakedGI(mainLight, inputData.normalWS, inputData.bakedGI, aoFactor);

    inputData.bakedGI *= surfaceData.albedo;

    LightingData lightingData = CreateLightingData(inputData, surfaceData);
#ifdef _LIGHT_LAYERS
    if (IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers))
#endif
    {
        lightingData.mainLightColor += CalculateBlinnPhong(mainLight, inputData, surfaceData);
    }

    #if defined(_ADDITIONAL_LIGHTS)
    uint pixelLightCount = GetAdditionalLightsCount();

    #if USE_CLUSTER_LIGHT_LOOP
    [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
    {
        CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK

        Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
#ifdef _LIGHT_LAYERS
        if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
#endif
        {
            lightingData.additionalLightsColor += CalculateBlinnPhong(light, inputData, surfaceData);
        }
    }
    #endif

    LIGHT_LOOP_BEGIN(pixelLightCount)
        Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
#ifdef _LIGHT_LAYERS
        if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
#endif
        {
#if defined(UNITY_PLATFORM_META_QUEST)
            if(light.distanceAttenuation > 0.0)
#endif
            lightingData.additionalLightsColor += CalculateBlinnPhong(light, inputData, surfaceData);
        }
    LIGHT_LOOP_END
    #endif

    #if defined(_ADDITIONAL_LIGHTS_VERTEX)
    lightingData.vertexLightingColor += inputData.vertexLighting * surfaceData.albedo;
    #endif

    return CalculateFinalColor(lightingData, surfaceData.alpha);
}

// Deprecated: Use the version which takes "SurfaceData" instead of passing all of these arguments...
half4 UniversalFragmentBlinnPhong(InputData inputData, half3 diffuse, half4 specularGloss, half smoothness, half3 emission, half alpha, half3 normalTS)
{
    SurfaceData surfaceData;

    surfaceData.albedo = diffuse;
    surfaceData.alpha = alpha;
    surfaceData.emission = emission;
    surfaceData.metallic = 0;
    surfaceData.occlusion = 1;
    surfaceData.smoothness = smoothness;
    surfaceData.specular = specularGloss.rgb;
    surfaceData.clearCoatMask = 0;
    surfaceData.clearCoatSmoothness = 1;
    surfaceData.normalTS = normalTS;

    return UniversalFragmentBlinnPhong(inputData, surfaceData);
}

////////////////////////////////////////////////////////////////////////////////
/// Unlit
////////////////////////////////////////////////////////////////////////////////
half4 UniversalFragmentBakedLit(InputData inputData, SurfaceData surfaceData)
{
    #if defined(DEBUG_DISPLAY)
    half4 debugColor;

    if (CanDebugOverrideOutputColor(inputData, surfaceData, debugColor))
    {
        return debugColor;
    }
    #endif

    AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(inputData, surfaceData);
    LightingData lightingData = CreateLightingData(inputData, surfaceData);

    if (IsLightingFeatureEnabled(DEBUGLIGHTINGFEATUREFLAGS_AMBIENT_OCCLUSION))
    {
        lightingData.giColor *= aoFactor.indirectAmbientOcclusion;
    }

    return CalculateFinalColor(lightingData, surfaceData.albedo, surfaceData.alpha, inputData.fogCoord);
}

// Deprecated: Use the version which takes "SurfaceData" instead of passing all of these arguments...
half4 UniversalFragmentBakedLit(InputData inputData, half3 color, half alpha, half3 normalTS)
{
    SurfaceData surfaceData;

    surfaceData.albedo = color;
    surfaceData.alpha = alpha;
    surfaceData.emission = half3(0, 0, 0);
    surfaceData.metallic = 0;
    surfaceData.occlusion = 1;
    surfaceData.smoothness = 1;
    surfaceData.specular = half3(0, 0, 0);
    surfaceData.clearCoatMask = 0;
    surfaceData.clearCoatSmoothness = 1;
    surfaceData.normalTS = normalTS;

    return UniversalFragmentBakedLit(inputData, surfaceData);
}

#endif
