#ifndef UNIVERSAL_GLOBAL_ILLUMINATION_INCLUDED
#define UNIVERSAL_GLOBAL_ILLUMINATION_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ImageBasedLighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RealtimeLights.hlsl"
// PURR: exposure (ambient and reflections pre-exposed below)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrExposure.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/GI/PurrGI.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/GI/PurrGIScreen.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrReflections.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrPlanar.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrFabricHair.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SampleScreenSpaceReflection.hlsl"

#define AMBIENT_PROBE_BUFFER 0
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/AmbientProbe.hlsl"

#if defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2)
#include "Packages/com.unity.render-pipelines.core/Runtime/Lighting/ProbeVolume/ProbeVolume.hlsl"
#endif
#if USE_CLUSTER_LIGHT_LOOP
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
#endif

#if defined(_SCREEN_SPACE_IRRADIANCE)
TEXTURE2D_X(_ScreenSpaceIrradiance);

half3 SampleScreenSpaceGI(float2 pos)
{
    return LOAD_TEXTURE2D_X(_ScreenSpaceIrradiance, pos).rgb;
}
#endif

// If lightmap is not defined than we evaluate GI (ambient + probes) from SH

// Renamed -> LIGHTMAP_SHADOW_MIXING
#if !defined(_MIXED_LIGHTING_SUBTRACTIVE) && defined(LIGHTMAP_SHADOW_MIXING) && !defined(SHADOWS_SHADOWMASK)
    #define _MIXED_LIGHTING_SUBTRACTIVE
#endif

#if !defined(_REFLECTION_PROBE_BLENDING_KEYWORD_DECLARED) && !defined(_REFLECTION_PROBE_BLENDING)
    #define _REFLECTION_PROBE_BLENDING 0
#endif

#if !defined(_REFLECTION_PROBE_BOX_PROJECTION_KEYWORD_DECLARED) && !defined(_REFLECTION_PROBE_BOX_PROJECTION)
    #define _REFLECTION_PROBE_BOX_PROJECTION 0
#endif

// SH Vertex Evaluation. Depending on target SH sampling might be
// done completely per vertex or mixed with L2 term per vertex and L0, L1
// per pixel. See SampleSHPixel
half3 SampleSHVertex(half3 normalWS)
{
#if defined(EVALUATE_SH_VERTEX)
    return EvaluateAmbientProbeSRGB(normalWS);
#elif defined(EVALUATE_SH_MIXED)
    // no max since this is only L2 contribution
    return SHEvalLinearL2(normalWS, unity_SHBr, unity_SHBg, unity_SHBb, unity_SHC);
#endif

    // Fully per-pixel. Nothing to compute.
    return half3(0.0, 0.0, 0.0);
}

// SH Pixel Evaluation. Depending on target SH sampling might be done
// mixed or fully in pixel. See SampleSHVertex
half3 SampleSHPixel(half3 L2Term, half3 normalWS)
{
#if defined(EVALUATE_SH_VERTEX)
    return L2Term;
#elif defined(EVALUATE_SH_MIXED)
    half3 res = L2Term + SHEvalLinearL0L1(normalWS, unity_SHAr, unity_SHAg, unity_SHAb);
#ifdef UNITY_COLORSPACE_GAMMA
    res = LinearToSRGB(res);
#endif
    return max(half3(0, 0, 0), res);
#endif

    // Default: Evaluate SH fully per-pixel
    return EvaluateAmbientProbeSRGB(normalWS);
}

// APV Prove volume
// Vertex and Mixed both use Vertex sampling

#if (defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2))
half3 SampleProbeVolumeVertex(in float3 absolutePositionWS, in float3 normalWS, in float3 viewDir, out float4 probeOcclusion)
{
    probeOcclusion = 1.0;

#if defined(EVALUATE_SH_VERTEX) || defined(EVALUATE_SH_MIXED)
    half3 bakedGI;
    if (_EnableProbeVolumes)
    {
        EvaluateAdaptiveProbeVolume(absolutePositionWS, normalWS, viewDir, GetMeshRenderingLayer(), bakedGI, probeOcclusion);
    }
    else
    {
        bakedGI = EvaluateAmbientProbe(normalWS);
    }
#ifdef UNITY_COLORSPACE_GAMMA
    bakedGI = LinearToSRGB(bakedGI);
#endif
    return bakedGI;
#else
    return half3(0, 0, 0);
#endif
}

half3 SampleProbeVolumePixel(in half3 vertexValue, in float3 absolutePositionWS, in float3 normalWS, in float3 viewDir, in float2 positionSS, in float4 vertexProbeOcclusion, out float4 probeOcclusion)
{
    probeOcclusion = 1.0;

#if defined(EVALUATE_SH_VERTEX) || defined(EVALUATE_SH_MIXED)
    probeOcclusion = vertexProbeOcclusion;
    return vertexValue;
#elif defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2)
    half3 bakedGI;
    if (_EnableProbeVolumes)
    {
        EvaluateAdaptiveProbeVolume(absolutePositionWS, normalWS, viewDir, positionSS, GetMeshRenderingLayer(), bakedGI, probeOcclusion);
    }
    else
    {
        bakedGI = EvaluateAmbientProbe(normalWS);
    }
#ifdef UNITY_COLORSPACE_GAMMA
        bakedGI = LinearToSRGB(bakedGI);
#endif
    return bakedGI;
#else
    return half3(0, 0, 0);
#endif
}

half3 SampleProbeVolumePixel(in half3 vertexValue, in float3 absolutePositionWS, in float3 normalWS, in float3 viewDir, in float2 positionSS)
{
    float4 unusedProbeOcclusion = 0;
    return SampleProbeVolumePixel(vertexValue, absolutePositionWS, normalWS, viewDir, positionSS, unusedProbeOcclusion, unusedProbeOcclusion);
}
#endif

half3 SampleProbeSHVertex(in float3 absolutePositionWS, in float3 normalWS, in float3 viewDir, out float4 probeOcclusion)
{
    probeOcclusion = 1.0;

#if (defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2))
    return SampleProbeVolumeVertex(absolutePositionWS, normalWS, viewDir, probeOcclusion);
#else
    return SampleSHVertex(normalWS);
#endif
}

half3 SampleProbeSHVertex(in float3 absolutePositionWS, in float3 normalWS, in float3 viewDir)
{
    float4 unusedProbeOcclusion = 0;
    return SampleProbeSHVertex(absolutePositionWS, normalWS, viewDir, unusedProbeOcclusion);
}

#if defined(UNITY_DOTS_INSTANCING_ENABLED) && !defined(USE_LEGACY_LIGHTMAPS)
// ^ GPU-driven rendering is enabled, and we haven't opted-out from lightmap
// texture arrays. This minimizes batch breakages, but texture arrays aren't
// supported in a performant way on all GPUs.
#define LIGHTMAP_NAME unity_Lightmaps
#define LIGHTMAP_INDIRECTION_NAME unity_LightmapsInd
#define LIGHTMAP_SAMPLER_NAME samplerunity_Lightmaps
#define LIGHTMAP_SAMPLE_EXTRA_ARGS staticLightmapUV, unity_LightmapIndex.x
#else
// ^ Lightmaps are not bound as texture arrays, but as individual textures. The
// batch is broken every time lightmaps are changed, but this is well-supported
// on all GPUs.
#define LIGHTMAP_NAME unity_Lightmap
#define LIGHTMAP_INDIRECTION_NAME unity_LightmapInd
#define LIGHTMAP_SAMPLER_NAME samplerunity_Lightmap
#define LIGHTMAP_SAMPLE_EXTRA_ARGS staticLightmapUV
#endif

// Sample baked and/or realtime lightmap. Non-Direction and Directional if available.
half3 SampleLightmap(float2 staticLightmapUV, float2 dynamicLightmapUV, half3 normalWS)
{
    // The shader library sample lightmap functions transform the lightmap uv coords to apply bias and scale.
    // However, universal pipeline already transformed those coords in vertex. We pass half4(1, 1, 0, 0) and
    // the compiler will optimize the transform away.
    half4 transformCoords = half4(1, 1, 0, 0);

    float3 diffuseLighting = 0;

#if defined(LIGHTMAP_ON) && defined(DIRLIGHTMAP_COMBINED)
    diffuseLighting = SampleDirectionalLightmap(TEXTURE2D_LIGHTMAP_ARGS(LIGHTMAP_NAME, LIGHTMAP_SAMPLER_NAME),
        TEXTURE2D_LIGHTMAP_ARGS(LIGHTMAP_INDIRECTION_NAME, LIGHTMAP_SAMPLER_NAME),
        LIGHTMAP_SAMPLE_EXTRA_ARGS, transformCoords, normalWS, true);
#elif defined(LIGHTMAP_ON)
    diffuseLighting = SampleSingleLightmap(TEXTURE2D_LIGHTMAP_ARGS(LIGHTMAP_NAME, LIGHTMAP_SAMPLER_NAME), LIGHTMAP_SAMPLE_EXTRA_ARGS, transformCoords, true);
#endif

#if defined(DYNAMICLIGHTMAP_ON) && defined(DIRLIGHTMAP_COMBINED)
    diffuseLighting += SampleDirectionalLightmap(TEXTURE2D_ARGS(unity_DynamicLightmap, samplerunity_DynamicLightmap),
        TEXTURE2D_ARGS(unity_DynamicDirectionality, samplerunity_DynamicLightmap),
         dynamicLightmapUV, transformCoords, normalWS, false);
#elif defined(DYNAMICLIGHTMAP_ON)
    diffuseLighting += SampleSingleLightmap(TEXTURE2D_ARGS(unity_DynamicLightmap, samplerunity_DynamicLightmap),
         dynamicLightmapUV, transformCoords, false);
#endif

    return diffuseLighting;
}

// Legacy version of SampleLightmap where Realtime GI is not supported.
half3 SampleLightmap(float2 staticLightmapUV, half3 normalWS)
{
    float2 dummyDynamicLightmapUV = float2(0,0);
    half3 result = SampleLightmap(staticLightmapUV, dummyDynamicLightmapUV, normalWS);
    return result;
}

#if defined(_SCREEN_SPACE_IRRADIANCE)
    #if !defined(_SURFACE_TYPE_TRANSPARENT)
        #define SAMPLE_GI(irradianceTex, pos, normal) SampleScreenSpaceGI(pos)
    #else
        #define SAMPLE_GI(irradianceTex, pos, normal) EvaluateAmbientProbe(normal)
    #endif
#elif defined(LIGHTMAP_ON) && defined(DYNAMICLIGHTMAP_ON)
#define SAMPLE_GI(staticLmName, dynamicLmName, shName, normalWSName) SampleLightmap(staticLmName, dynamicLmName, normalWSName)
#elif defined(DYNAMICLIGHTMAP_ON)
#define SAMPLE_GI(staticLmName, dynamicLmName, shName, normalWSName) SampleLightmap(0, dynamicLmName, normalWSName)
#elif defined(LIGHTMAP_ON)
#define SAMPLE_GI(staticLmName, shName, normalWSName) SampleLightmap(staticLmName, 0, normalWSName)
#elif defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2)
    #ifdef USE_APV_PROBE_OCCLUSION
        #define SAMPLE_GI(shName, absolutePositionWS, normalWS, viewDir, positionSS, vertexProbeOcclusion, probeOcclusion) SampleProbeVolumePixel(shName, absolutePositionWS, normalWS, viewDir, positionSS, vertexProbeOcclusion, probeOcclusion)
    #else
        #define SAMPLE_GI(shName, absolutePositionWS, normalWS, viewDir, positionSS, vertexProbeOcclusion, probeOcclusion) SampleProbeVolumePixel(shName, absolutePositionWS, normalWS, viewDir, positionSS)
    #endif
#else
#define SAMPLE_GI(staticLmName, shName, normalWSName) SampleSHPixel(shName, normalWSName)
#endif

float3 GetReflectionProbeCenter(float4 boxMin, float4 boxMax)
{
    return boxMin.xyz + (boxMax.xyz - boxMin.xyz) / 2;
}

float3 GetRotatedPoint(float3 centerPosition, float4 quaternion, float3 pointToRotate)
{
    return RotateVectorByQuat(quaternion, pointToRotate - centerPosition) + centerPosition;
}

half3 BoxProjectedCubemapDirection(half3 reflectionWS, float3 positionWS, float4 cubemapPositionWS, float4 boxMin, float4 boxMax)
{
    // Is this probe using box projection?
    if (cubemapPositionWS.w > 0.0f)
    {
        float3 boxMinMax = (reflectionWS > 0.0f) ? boxMax.xyz : boxMin.xyz;
        half3 rbMinMax = half3(boxMinMax - positionWS) / reflectionWS;

        half fa = half(min(min(rbMinMax.x, rbMinMax.y), rbMinMax.z));

        half3 worldPos = half3(positionWS - cubemapPositionWS.xyz);

        half3 result = worldPos + reflectionWS * fa;
        return result;
    }
    else
    {
        return reflectionWS;
    }
}

half3 BoxProjectedCubemapDirection(float4 rotation, half3 reflectionWS, float3 positionWS, float4 cubemapPositionWS, float4 boxMin, float4 boxMax)
{
    half3 rotReflectVector = RotateVectorByQuat(rotation, reflectionWS);
    float4 inverseRotation = -rotation;
    inverseRotation.w = -inverseRotation.w;

    half3 dir = BoxProjectedCubemapDirection(rotReflectVector, positionWS, cubemapPositionWS, boxMin, boxMax);

    half3 rotatedDir = RotateVectorByQuat(inverseRotation, dir);

    return rotatedDir;

}

float CalculateProbeWeight(float3 positionWS, float4 probeBoxMin, float4 probeBoxMax)
{
    float blendDistance = probeBoxMax.w;
    float3 weightDir = min(positionWS - probeBoxMin.xyz, probeBoxMax.xyz - positionWS) / blendDistance;
    return saturate(min(weightDir.x, min(weightDir.y, weightDir.z)));
}

half CalculateProbeVolumeSqrMagnitude(float4 probeBoxMin, float4 probeBoxMax)
{
    half3 maxToMin = half3(probeBoxMax.xyz - probeBoxMin.xyz);
    return dot(maxToMin, maxToMin);
}

// PURR: Sky Reflection Occlusion - how much of the sky is seen around this pixel by the baked light (GlobalIllumination)
static half purrSkyReflection = half(1.0);

half3 CalculateIrradianceFromReflectionProbes(half3 reflectVector, float3 positionWS, half perceptualRoughness, float2 normalizedScreenSpaceUV)
{
    half3 irradiance = half3(0.0h, 0.0h, 0.0h);
    half mip = PerceptualRoughnessToMipmapLevel(perceptualRoughness);
#if USE_CLUSTER_LIGHT_LOOP && CLUSTER_HAS_REFLECTION_PROBES
    float totalWeight = 0.0f;
    uint probeIndex;
    ClusterIterator it = ClusterInit(normalizedScreenSpaceUV, positionWS, 1);
    [loop] while (ClusterNext(it, probeIndex) && totalWeight < 0.99f)
    {
        probeIndex -= URP_FP_PROBES_BEGIN;

#if defined(REFLECTION_PROBE_ROTATION)
        // We need to rotated positionWS such that we can assume the influence volumes to be axis aligned
        // when calculating the weight and box projection.
        float3 probeCenterPosWS = GetReflectionProbeCenter(urp_ReflProbes_BoxMin[probeIndex], urp_ReflProbes_BoxMax[probeIndex]);
        float3 rotPosWS = GetRotatedPoint(probeCenterPosWS, urp_ReflProbes_Rotation[probeIndex], positionWS);
#else
        float3 rotPosWS = positionWS;
#endif
        float weight = CalculateProbeWeight(rotPosWS, urp_ReflProbes_BoxMin[probeIndex], urp_ReflProbes_BoxMax[probeIndex]);
        weight = min(weight, 1.0f - totalWeight);

        half3 sampleVector = reflectVector;
        if (_REFLECTION_PROBE_BOX_PROJECTION)
        {
            #if defined(REFLECTION_PROBE_ROTATION)
            sampleVector = BoxProjectedCubemapDirection(urp_ReflProbes_Rotation[probeIndex], reflectVector, rotPosWS, urp_ReflProbes_ProbePosition[probeIndex], urp_ReflProbes_BoxMin[probeIndex], urp_ReflProbes_BoxMax[probeIndex]);
            #else
            sampleVector = BoxProjectedCubemapDirection(reflectVector, rotPosWS, urp_ReflProbes_ProbePosition[probeIndex], urp_ReflProbes_BoxMin[probeIndex], urp_ReflProbes_BoxMax[probeIndex]);
            #endif
        }

        uint maxMip = (uint)abs(urp_ReflProbes_ProbePosition[probeIndex].w) - 1;
        half probeMip = min(mip, maxMip);
        float2 uv = saturate(PackNormalOctQuadEncode(sampleVector) * 0.5 + 0.5);

        float mip0 = floor(probeMip);
        float mip1 = mip0 + 1;
        float mipBlend = probeMip - mip0;
        float4 scaleOffset0 = urp_ReflProbes_MipScaleOffset[probeIndex * 7 + (uint)mip0];
        float4 scaleOffset1 = urp_ReflProbes_MipScaleOffset[probeIndex * 7 + (uint)mip1];

        half3 irradiance0 = half4(SAMPLE_TEXTURE2D_LOD(urp_ReflProbes_Atlas, sampler_LinearClamp, uv * scaleOffset0.xy + scaleOffset0.zw, 0.0)).rgb;
        half3 irradiance1 = half4(SAMPLE_TEXTURE2D_LOD(urp_ReflProbes_Atlas, sampler_LinearClamp, uv * scaleOffset1.xy + scaleOffset1.zw, 0.0)).rgb;
        irradiance += weight * lerp(irradiance0, irradiance1, mipBlend);
        totalWeight += weight;
    }
#else
#if defined(REFLECTION_PROBE_ROTATION)
    // We need to rotated positionWS such that we can assume the influence volumes to be axis aligned
    // when calculating the weight and box projection.
    float3 probeCenterPosWS0 = GetReflectionProbeCenter(unity_SpecCube0_BoxMin, unity_SpecCube0_BoxMax);
    float3 rotPosWS0 = GetRotatedPoint(probeCenterPosWS0, unity_SpecCube0_Rotation, positionWS);
    float3 probeCenterPosWS1 = GetReflectionProbeCenter(unity_SpecCube1_BoxMin, unity_SpecCube1_BoxMax);
    float3 rotPosWS1 = GetRotatedPoint(probeCenterPosWS1, unity_SpecCube1_Rotation, positionWS);
#else
    float3 rotPosWS0 = positionWS;
    float3 rotPosWS1 = positionWS;
#endif

    half probe0Volume = CalculateProbeVolumeSqrMagnitude(unity_SpecCube0_BoxMin, unity_SpecCube0_BoxMax);
    half probe1Volume = CalculateProbeVolumeSqrMagnitude(unity_SpecCube1_BoxMin, unity_SpecCube1_BoxMax);

    half volumeDiff = probe0Volume - probe1Volume;
    float importanceSign = unity_SpecCube1_BoxMin.w;

    // A probe is dominant if its importance is higher
    // Or have equal importance but smaller volume
    bool probe0Dominant = importanceSign > 0.0f || (importanceSign == 0.0f && volumeDiff < -0.0001h);
    bool probe1Dominant = importanceSign < 0.0f || (importanceSign == 0.0f && volumeDiff > 0.0001h);

    float desiredWeightProbe0 = CalculateProbeWeight(rotPosWS0, unity_SpecCube0_BoxMin, unity_SpecCube0_BoxMax);
    float desiredWeightProbe1 = CalculateProbeWeight(rotPosWS1, unity_SpecCube1_BoxMin, unity_SpecCube1_BoxMax);

    // Subject the probes weight if the other probe is dominant
    float weightProbe0 = probe1Dominant ? min(desiredWeightProbe0, 1.0f - desiredWeightProbe1) : desiredWeightProbe0;
    float weightProbe1 = probe0Dominant ? min(desiredWeightProbe1, 1.0f - desiredWeightProbe0) : desiredWeightProbe1;

    float totalWeight = weightProbe0 + weightProbe1;

    // If either probe 0 or probe 1 is dominant the sum of weights is guaranteed to be 1.
    // If neither is dominant this is not guaranteed - only normalize weights if totalweight exceeds 1.
    weightProbe0 /= max(totalWeight, 1.0f);
    weightProbe1 /= max(totalWeight, 1.0f);

    // Sample the first reflection probe
    if (weightProbe0 > 0.01f)
    {
        half3 reflectVector0 = reflectVector;
        if (_REFLECTION_PROBE_BOX_PROJECTION)
        {
            #if defined(REFLECTION_PROBE_ROTATION)
            reflectVector0 = BoxProjectedCubemapDirection(unity_SpecCube0_Rotation, reflectVector, rotPosWS0, unity_SpecCube0_ProbePosition, unity_SpecCube0_BoxMin, unity_SpecCube0_BoxMax);
            #else
            reflectVector0 = BoxProjectedCubemapDirection(reflectVector, rotPosWS0, unity_SpecCube0_ProbePosition, unity_SpecCube0_BoxMin, unity_SpecCube0_BoxMax);
             #endif
         }

        half4 encodedIrradiance = half4(SAMPLE_TEXTURECUBE_LOD(unity_SpecCube0, samplerunity_SpecCube0, reflectVector0, mip));

        irradiance += weightProbe0 * DecodeHDREnvironment(encodedIrradiance, unity_SpecCube0_HDR);
    }

    // Sample the second reflection probe
    if (weightProbe1 > 0.01f)
    {
        half3 reflectVector1 = reflectVector;
        if (_REFLECTION_PROBE_BOX_PROJECTION)
        {
            #if defined(REFLECTION_PROBE_ROTATION)
            reflectVector1 = BoxProjectedCubemapDirection(unity_SpecCube1_Rotation, reflectVector, rotPosWS1, unity_SpecCube1_ProbePosition, unity_SpecCube1_BoxMin, unity_SpecCube1_BoxMax);
            #else
            reflectVector1 = BoxProjectedCubemapDirection(reflectVector, rotPosWS1, unity_SpecCube1_ProbePosition, unity_SpecCube1_BoxMin, unity_SpecCube1_BoxMax);
            #endif
        }
        half4 encodedIrradiance = half4(SAMPLE_TEXTURECUBE_LOD(unity_SpecCube1, samplerunity_SpecCube1, reflectVector1, mip));

        irradiance += weightProbe1 * DecodeHDREnvironment(encodedIrradiance, unity_SpecCube1_HDR);
    }
#endif

    // Use any remaining weight to blend to environment reflection cube map
    if (totalWeight < 0.99f)
    {
        half4 encodedIrradiance = half4(SAMPLE_TEXTURECUBE_LOD(_GlossyEnvironmentCubeMap, sampler_GlossyEnvironmentCubeMap, reflectVector, mip));

        irradiance += (1.0f - totalWeight) * DecodeHDREnvironment(encodedIrradiance, _GlossyEnvironmentCubeMap_HDR) * purrSkyReflection; // PURR
    }

    return irradiance;
}

half3 GlossyEnvironmentReflection(half3 reflectVector, float3 positionWS, half perceptualRoughness, half occlusion, float2 normalizedScreenSpaceUV)
{
    half3 irradiance = 0;
    #if defined(_SCREENSPACEREFLECTIONS_OFF)
    half4 ssrColor = 0;
    #else
    half4 ssrColor = GetScreenSpaceReflection(normalizedScreenSpaceUV, positionWS, perceptualRoughness);
    #endif

    // We skip sampling reflection probes if they would be overwritten by SSR anyways.
    // This optimization causes a miscompilation when using FXC, and the rendering path
    // is single pass stereo instancing, so disable it in that path.
    #if !defined(STEREO_INSTANCING_ON) || defined(UNITY_COMPILER_DXC)
    if (ssrColor.a < 1.0)
    #endif
    {
        #if !defined(_ENVIRONMENTREFLECTIONS_OFF)
        if (_REFLECTION_PROBE_BLENDING)
        {
            irradiance = CalculateIrradianceFromReflectionProbes(reflectVector, positionWS, perceptualRoughness, normalizedScreenSpaceUV);
        }
        else
        {
            if (_REFLECTION_PROBE_BOX_PROJECTION)
            {
                #if defined(REFLECTION_PROBE_ROTATION)
                float3 probeCenterPosWS0 = unity_SpecCube0_BoxMin.xyz + (unity_SpecCube0_BoxMax.xyz - unity_SpecCube0_BoxMin.xyz) / 2;
                float3 rotPosWS0 = RotateVectorByQuat(unity_SpecCube0_Rotation, positionWS - probeCenterPosWS0) + probeCenterPosWS0;
                half3 rotReflectVector0 = RotateVectorByQuat(unity_SpecCube0_Rotation, reflectVector);
                float4 inverseRotation0 = -unity_SpecCube0_Rotation;
                inverseRotation0.w = -inverseRotation0.w;
                reflectVector = BoxProjectedCubemapDirection(rotReflectVector0, rotPosWS0, unity_SpecCube0_ProbePosition, unity_SpecCube0_BoxMin, unity_SpecCube0_BoxMax);
                reflectVector = RotateVectorByQuat(inverseRotation0, reflectVector);
                #else
                reflectVector = BoxProjectedCubemapDirection(reflectVector, positionWS, unity_SpecCube0_ProbePosition, unity_SpecCube0_BoxMin, unity_SpecCube0_BoxMax);
                #endif
            }
            half mip = PerceptualRoughnessToMipmapLevel(perceptualRoughness);
            half4 encodedIrradiance = half4(SAMPLE_TEXTURECUBE_LOD(unity_SpecCube0, samplerunity_SpecCube0, reflectVector, mip));

            irradiance = DecodeHDREnvironment(encodedIrradiance, unity_SpecCube0_HDR);
        }
        #else // _ENVIRONMENTREFLECTIONS_OFF
        irradiance = _GlossyEnvironmentColor.rgb;
        #endif // !_ENVIRONMENTREFLECTIONS_OFF
    }

    irradiance = lerp(irradiance.rgb, ssrColor.rgb, ssrColor.a);

    return irradiance * occlusion;
}

#if !USE_CLUSTER_LIGHT_LOOP
half3 GlossyEnvironmentReflection(half3 reflectVector, float3 positionWS, half perceptualRoughness, half occlusion)
{
    return GlossyEnvironmentReflection(reflectVector, positionWS, perceptualRoughness, occlusion, float2(0.0f, 0.0f));
}
#endif

half3 GlossyEnvironmentReflection(half3 reflectVector, half perceptualRoughness, half occlusion)
{
#if !defined(_ENVIRONMENTREFLECTIONS_OFF)
    half3 irradiance;
    half mip = PerceptualRoughnessToMipmapLevel(perceptualRoughness);
    half4 encodedIrradiance = half4(SAMPLE_TEXTURECUBE_LOD(unity_SpecCube0, samplerunity_SpecCube0, reflectVector, mip));

    irradiance = DecodeHDREnvironment(encodedIrradiance, unity_SpecCube0_HDR);

    return irradiance * occlusion;
#else

    return _GlossyEnvironmentColor.rgb * occlusion;
#endif // _ENVIRONMENTREFLECTIONS_OFF
}

half3 SubtractDirectMainLightFromLightmap(Light mainLight, half3 normalWS, half3 bakedGI)
{
    // Let's try to make realtime shadows work on a surface, which already contains
    // baked lighting and shadowing from the main sun light.
    // Summary:
    // 1) Calculate possible value in the shadow by subtracting estimated light contribution from the places occluded by realtime shadow:
    //      a) preserves other baked lights and light bounces
    //      b) eliminates shadows on the geometry facing away from the light
    // 2) Clamp against user defined ShadowColor.
    // 3) Pick original lightmap value, if it is the darkest one.


    // 1) Gives good estimate of illumination as if light would've been shadowed during the bake.
    // We only subtract the main direction light. This is accounted in the contribution term below.
    half shadowStrength = GetMainLightShadowStrength();
    half contributionTerm = saturate(dot(mainLight.direction, normalWS));
    half3 lambert = mainLight.color * contributionTerm;
    half3 estimatedLightContributionMaskedByInverseOfShadow = lambert * (1.0 - mainLight.shadowAttenuation);
    half3 subtractedLightmap = bakedGI - estimatedLightContributionMaskedByInverseOfShadow;

    // 2) Allows user to define overall ambient of the scene and control situation when realtime shadow becomes too dark.
    half3 realtimeShadow = max(subtractedLightmap, _SubtractiveShadowColor.xyz);
    realtimeShadow = lerp(bakedGI, realtimeShadow, shadowStrength);

    // 3) Pick darkest color
    return min(bakedGI, realtimeShadow);
}

// PURR on URP: GlobalIllumination()'s ambient (URP's SH / APV) and sky reflection replaced by PURR GI where it has
// probes - the diffuse irradiance / PI along the normal, the reflection as the probes' radiance around the material's
// dominant reflection direction (HDRP fork: the light loop's sky branch, PHRR Reflections). Physical units: the caller
// pre-exposes.
void PurrGIApply(float3 positionWS, float3 normalWS, float3 viewDirectionWS, float perceptualRoughness, inout float3 indirectDiffuse,
                 inout float3 indirectSpecular)
{
    float3 irradiance;
    bool found = false;
    float3 screenReflection = 0.0;
    bool screenReflectionValid = false;
#if !defined(_SURFACE_TYPE_TRANSPARENT)
    // opaque pixels: the half-resolution resolve where it matches the pixel (PurrGIScreenPass), else the probes; the pixel
    // from the position (the inverse of the resolve's reconstruction: full-screen resolves such as VGeo's pass their own
    // screen coordinates)
    uint2 positionSS = (uint2)(ComputeNormalizedDeviceCoordinates(positionWS, UNITY_MATRIX_VP) * _ScaledScreenParams.xy);
    found = PurrGIScreen(positionSS, -TransformWorldToView(positionWS).z, normalWS, irradiance, screenReflection, screenReflectionValid);
    // debug (PurrGIScreenPass.debugMatch): green where the half-resolution resolve stood for the pixel (blue: its diffuse
    // only - the rough reflection looked up per pixel), red where the probes are looked up per pixel
    if (_PurrGIScreenParams.w > 0.5)
    {
        indirectDiffuse = !found ? float3(2e4, 0.0, 0.0) : screenReflectionValid || _PurrGIReflect.x < 0.5 ? float3(0.0, 2e4, 0.0) : float3(0.0, 0.0, 2e4);
        indirectSpecular = 0.0;
        return;
    }
#endif
    bool probeReflect = _PurrGIReflect.x > 0.5;
    float3 dominant = normalWS;
    if (probeReflect)
    {
        float3 R = reflect(-viewDirectionWS, normalWS);
        dominant = GetSpecularDominantDir(normalWS, R, perceptualRoughness, ClampNdotV(dot(normalWS, viewDirectionWS)));
        float roughness = PerceptualRoughnessToRoughness(perceptualRoughness);
        dominant = normalize(lerp(dominant, R, saturate(smoothstep(0.0, 1.0, roughness * roughness))));
    }
    // the probes: the diffuse where the resolve did not stand for the pixel, the rough reflection where it is wanted and
    // not resolved - ONE lookup for both (shared probe weights). Three lookups here (diffuse + reflection, diffuse,
    // reflection) inlined six copies of the cascade's 8-probe body: PURR/Lit's forward variants took 6 s each to compile,
    // 95 % of it these lookups. Without probe reflections the reflection fetch is wasted (dominant = the normal).
    bool needDiffuse = !found;
    bool needReflection = probeReflect && !screenReflectionValid;
    if (needDiffuse || needReflection)
    {
        float3 e, rr;
        if (PurrGIIrradianceAndReflection(positionWS, normalWS, viewDirectionWS, dominant, e, rr))
        {
            if (needDiffuse)
            {
                irradiance = e;
                found = true;
            }
            if (needReflection)
            {
                screenReflection = rr;
                screenReflectionValid = true;
            }
        }
    }
    if (!found)
        return;
    indirectDiffuse = irradiance;
    if (probeReflect)
    {
        float3 reflection = screenReflection;
        bool reflectionFound = screenReflectionValid;
        if (reflectionFound)
        {
            // smooth surfaces keep the sharp sky reflection, dimmed by how much of the sky the probes see around it
            // (their radiance against the ambient probe's); rough ones take the probes' radiance
            float sky = max(dot(max(SampleSH(dominant), 0.0), float3(0.2126, 0.7152, 0.0722)), 1e-4);
            float occlusion = saturate(dot(reflection, float3(0.2126, 0.7152, 0.0722)) / sky);
            float rough = saturate((perceptualRoughness - 0.25) / 0.35);
            indirectSpecular = lerp(indirectSpecular * occlusion, reflection, rough);
        }
    }
}

// PURR: specular horizon occlusion (HDRP Lit's GetHorizonOcclusion): a normal map's normal can turn the reflection below the
// surface's geometric horizon - the lower lips of a wall's joints mirrored the sunlit street through the wall (bright
// warm lines on walls in the shade). Fades the reflections whose direction points into the surface (render feature
// Specular Horizon Occlusion, _PurrHorizonFade: 0 off, 1 HDRP's default). vertexNormalWS 0 (no tangent frame): no effect.
float _PurrHorizonFade;
float _PurrMultiBounceAO; // 1: the diffuse occlusion with HDRP's multi-bounce approximation (render feature Multi-Bounce AO)

half PurrHorizonOcclusion(half3 viewDirectionWS, half3 normalWS, float3 vertexNormalWS)
{
    float3 R = reflect(-(float3)viewDirectionWS, (float3)normalWS);
    float o = saturate(1.0 + _PurrHorizonFade * dot(R, SafeNormalize(vertexNormalWS)));
    return half(o * o);
}

// PURR Subsurface Scattering: PURR/Lit's pass PurrSubsurface defines PURR_SPLIT_DIFFUSE - the lighting functions add their
// diffuse part (brdfData.diffuse x irradiance) here as well, for the screen-space scattering to blur
#if defined(PURR_SPLIT_DIFFUSE)
static float3 purrSplitDiffuse = float3(0.0, 0.0, 0.0);
#endif

// PURR Subsurface Scattering's transmission (HDRP's): PURR/Lit with _MATERIAL_FEATURE_TRANSMISSION sets the pixel's
// transmittance (PurrSubsurface.hlsl: diffusion profile x thickness) before the lighting; the lights add it from behind
// (Lighting.hlsl PurrTransmission)
#if defined(_MATERIAL_FEATURE_TRANSMISSION)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrSubsurface.hlsl"
#endif

half3 GlobalIllumination(BRDFData brdfData, BRDFData brdfDataClearCoat, float clearCoatMask,
    half3 bakedGI, half occlusion, float3 positionWS,
    half3 normalWS, half3 viewDirectionWS, float2 normalizedScreenSpaceUV, half horizonOcclusion)
{
// Prevent calling 'reflect' from causing NdotV to be computed twice on Adreno GPUs
#if (UNITY_PLATFORM_META_QUEST) // This is platform specific change targeting performance only
    half NdotV = dot(normalWS, viewDirectionWS);
    half NdotV2 = NdotV + NdotV;    // 2.0h * normalWS * NdotV was resulting in promotion to 32 bit precision
    half3 reflectVector = normalWS * NdotV2 - viewDirectionWS;    // reflect(i,n) = i - 2 * n * dot(i n)
                                                                  // reflect(-viewDirection, normalWS) = -viewDirection - 2 * normalWS * dot(-viewDirection, normalWS)
                                                                  //                                   = -viewDirection + 2 * normalWS * dot(viewDirection, normalWS)
                                                                  //                                   = 2 * normalWS * dot(viewDirection, normalWS) - viewDirection
    half NoV = saturate(NdotV);
#else
    half3 reflectVector = reflect(-viewDirectionWS, normalWS);
    half NoV = saturate(dot(normalWS, viewDirectionWS));
#endif
    half fresnelTerm = Pow4(1.0 - NoV);
    float iblPerceptualRoughness = brdfData.perceptualRoughness;
#if defined(PURR_SPECIAL_BSDF)
    // PURR: fabric / hair - HDRP's reflection direction and roughness for their lobes (PurrFabricHair.hlsl)
    PurrSpecialReflection(normalWS, viewDirectionWS, brdfData.perceptualRoughness, reflectVector, iblPerceptualRoughness);
#endif

    half3 iblVector = reflectVector;
#if PURR_LIT_BRDF && !defined(PURR_SPECIAL_BSDF)
    // PURR: a rough lobe's reflection leans towards the normal (HDRP Lit's GetSpecularDominantDir)
    if (_PurrLitParams.x > 0.5)
    {
        float3 dominant = GetSpecularDominantDir(normalWS, reflectVector, brdfData.perceptualRoughness, ClampNdotV(NoV));
        iblVector = half3(lerp(dominant, (float3)reflectVector, saturate(smoothstep(0.0, 1.0, (float)brdfData.roughness2))));
    }
#endif
#if PURR_LIT_BRDF && (defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2) || defined(LIGHTMAP_ON))
    // PURR: Sky Reflection Occlusion - where no reflection probe reaches, a courtyard or the shade under trees reflected the
    // open sky; dimmed by the baked light here against the sky's own (as PURR GI's probes do)
    if (_PurrLitParams.z > 0.0)
    {
        const float3 luminance = float3(0.2126, 0.7152, 0.0722);
        float sky = max(dot(max(SampleSH(normalWS), 0.0), luminance), 1e-4);
        purrSkyReflection = half(lerp(1.0, saturate(dot(bakedGI, luminance) / sky), _PurrLitParams.z));
    }
#endif

    // PURR: ambient and reflections in physical units - PURR GI's probes where they are (not for lightmapped renderers) -
    // pre-exposed (PurrExposure.hlsl)
    float3 indirectDiffuse = bakedGI;
    float3 indirectSpecular = GlossyEnvironmentReflection(iblVector, positionWS, iblPerceptualRoughness, 1.0h, normalizedScreenSpaceUV);
    // PURR GI and PURR Reflections need ray tracing: not on mobile (Quest, Android, iOS), where their code alone - the probe
    // lookup's unrolled loops - took the registers of every lit fragment (Quest 2: a lit ground plane 10.6 ms vs Simple Lit 3.1).
    // PURR_LITE_LIGHTING (define it in the project's copy of com.unity.render-pipelines.universal-config, ShaderConfig.cs.hlsl):
    // a project that uses none of PURR GI, PURR Reflections and planar probes leaves this code out - with the sun provider
    // (Shadows.hlsl) it was ~2/3 of every lit fragment variant's compile time (URP Lit ForwardLit 32 s per variant on D3D)
    // One by one, for a project that needs PURR Reflections or planar probes: PURR_LITE_NO_GI leaves out PURR GI only,
    // PURR_LITE_NO_SUN_PROVIDER the VGeo sun clipmap lookup only (Shadows.hlsl).
#if !defined(SHADER_API_MOBILE) && !defined(PURR_LITE_LIGHTING)
#if !defined(PURR_LITE_NO_GI) && !defined(LIGHTMAP_ON) && !defined(DYNAMICLIGHTMAP_ON)
    PurrGIApply(positionWS, normalWS, viewDirectionWS, brdfData.perceptualRoughness, indirectDiffuse, indirectSpecular);
#endif
    // PURR: a planar reflection probe's capture inside its box (PurrPlanar.hlsl), under PURR Reflections' traced reflection
    PurrPlanarApply(positionWS, normalWS, viewDirectionWS, brdfData.perceptualRoughness, indirectSpecular);
    // PURR: PURR Reflections' traced reflection of this pixel over the probes' (smooth surfaces)
    PurrReflectionsApply(normalizedScreenSpaceUV, positionWS, indirectSpecular);
#endif
    indirectDiffuse *= PurrExposure();
    indirectSpecular *= PurrExposure() * horizonOcclusion;

    // PURR: the diffuse part's occlusion with HDRP's multi-bounce approximation (GTAOMultiBounce of the diffuse colour, render
    // feature Multi-Bounce AO): light bounced inside the occluded crevice brightens it the more, the brighter the surface -
    // URP darkened corners and kerbs of light walls by the plain occlusion. The specular keeps the plain occlusion.
    half3 diffuseOcclusion = _PurrMultiBounceAO > 0.5 ? half3(GTAOMultiBounce(occlusion, brdfData.diffuse)) : half3(occlusion, occlusion, occlusion);
#if defined(PURR_SPECIAL_BSDF)
    half3 color = indirectDiffuse * brdfData.diffuse * diffuseOcclusion * PurrSpecialDiffuseFGD(brdfData.perceptualRoughness) +
                  indirectSpecular * PurrSpecialSpecularFGD(NoV, brdfData.perceptualRoughness, brdfData, normalWS, viewDirectionWS) * occlusion;
#else
    half3 color = indirectDiffuse * brdfData.diffuse * diffuseOcclusion + indirectSpecular * EnvironmentBRDFSpecular(brdfData, fresnelTerm) * occlusion;
#endif
#if defined(PURR_SPLIT_DIFFUSE)
    purrSplitDiffuse += indirectDiffuse * brdfData.diffuse * diffuseOcclusion;
#endif

    if (IsOnlyAOLightingFeatureEnabled())
    {
        color = half3(occlusion, occlusion, occlusion); // "Base white" for AO debug lighting mode
    }

#if defined(_CLEARCOAT) || defined(_CLEARCOATMAP)
    half3 coatIndirectSpecular = GlossyEnvironmentReflection(reflectVector, positionWS, brdfDataClearCoat.perceptualRoughness, 1.0h, normalizedScreenSpaceUV) * PurrExposure() * horizonOcclusion;
    // TODO: "grazing term" causes problems on full roughness
    half3 coatColor = EnvironmentBRDFClearCoat(brdfDataClearCoat, clearCoatMask, coatIndirectSpecular, fresnelTerm);

    // Blend with base layer using khronos glTF recommended way using NoV
    // Smooth surface & "ambiguous" lighting
    // NOTE: fresnelTerm (above) is pow4 instead of pow5, but should be ok as blend weight.
    half coatFresnel = kDielectricSpec.x + kDielectricSpec.a * fresnelTerm;
    return color * (1.0 - coatFresnel * clearCoatMask) + coatColor * occlusion;
#else
    return color;
#endif
}

// PURR: without horizon occlusion
half3 GlobalIllumination(BRDFData brdfData, BRDFData brdfDataClearCoat, float clearCoatMask,
    half3 bakedGI, half occlusion, float3 positionWS,
    half3 normalWS, half3 viewDirectionWS, float2 normalizedScreenSpaceUV)
{
    return GlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, viewDirectionWS, normalizedScreenSpaceUV, half(1.0));
}

#if !USE_CLUSTER_LIGHT_LOOP
half3 GlobalIllumination(BRDFData brdfData, BRDFData brdfDataClearCoat, float clearCoatMask,
    half3 bakedGI, half occlusion, float3 positionWS,
    half3 normalWS, half3 viewDirectionWS)
{
    return GlobalIllumination(brdfData, brdfDataClearCoat, clearCoatMask, bakedGI, occlusion, positionWS, normalWS, viewDirectionWS, float2(0.0f, 0.0f));
}
#endif

// Backwards compatiblity
half3 GlobalIllumination(BRDFData brdfData, half3 bakedGI, half occlusion, float3 positionWS, half3 normalWS, half3 viewDirectionWS)
{
    const BRDFData noClearCoat = (BRDFData)0;
    return GlobalIllumination(brdfData, noClearCoat, 0.0, bakedGI, occlusion, positionWS, normalWS, viewDirectionWS, 0);
}

half3 GlobalIllumination(BRDFData brdfData, BRDFData brdfDataClearCoat, float clearCoatMask,
    half3 bakedGI, half occlusion,
    half3 normalWS, half3 viewDirectionWS)
{
// Prevent calling 'reflect' from causing NdotV to be computed twice on Adreno GPUs
#if (UNITY_PLATFORM_META_QUEST) // This is platform specific change targeting performance only
    half NdotV = dot(normalWS, viewDirectionWS);
    half NdotV2 = NdotV + NdotV;    // 2.0h * normalWS * NdotV was resulting in promotion to 32 bit precision
    half3 reflectVector = normalWS * NdotV2 - viewDirectionWS;    // reflect(i,n) = i - 2 * n * dot(i n)
                                                                  // reflect(-viewDirection, normalWS) = -viewDirection - 2 * normalWS * dot(-viewDirection, normalWS)
                                                                  //                                   = -viewDirection + 2 * normalWS * dot(viewDirection, normalWS)
                                                                  //                                   = 2 * normalWS * dot(viewDirection, normalWS) - viewDirection
    half NoV = saturate(NdotV);
#else
    half3 reflectVector = reflect(-viewDirectionWS, normalWS);
    half NoV = saturate(dot(normalWS, viewDirectionWS));
#endif
    half fresnelTerm = Pow4(1.0 - NoV);

    // PURR: ambient and reflections in physical units, pre-exposed (PurrExposure.hlsl)
    half3 indirectDiffuse = bakedGI * PurrExposure();
    half3 indirectSpecular = GlossyEnvironmentReflection(reflectVector, brdfData.perceptualRoughness, half(1.0)) * PurrExposure();

    half3 color = EnvironmentBRDF(brdfData, indirectDiffuse, indirectSpecular, fresnelTerm);

#if defined(_CLEARCOAT) || defined(_CLEARCOATMAP)
    half3 coatIndirectSpecular = GlossyEnvironmentReflection(reflectVector, brdfDataClearCoat.perceptualRoughness, half(1.0)) * PurrExposure();
    // TODO: "grazing term" causes problems on full roughness
    half3 coatColor = EnvironmentBRDFClearCoat(brdfDataClearCoat, clearCoatMask, coatIndirectSpecular, fresnelTerm);

    // Blend with base layer using khronos glTF recommended way using NoV
    // Smooth surface & "ambiguous" lighting
    // NOTE: fresnelTerm (above) is pow4 instead of pow5, but should be ok as blend weight.
    half coatFresnel = kDielectricSpec.x + kDielectricSpec.a * fresnelTerm;
    return (color * (1.0 - coatFresnel * clearCoatMask) + coatColor) * occlusion;
#else
    return color * occlusion;
#endif
}


half3 GlobalIllumination(BRDFData brdfData, half3 bakedGI, half occlusion, half3 normalWS, half3 viewDirectionWS)
{
    const BRDFData noClearCoat = (BRDFData)0;
    return GlobalIllumination(brdfData, noClearCoat, 0.0, bakedGI, occlusion, normalWS, viewDirectionWS);
}

void MixRealtimeAndBakedGI(inout Light light, half3 normalWS, inout half3 bakedGI)
{
#if defined(LIGHTMAP_ON) && defined(_MIXED_LIGHTING_SUBTRACTIVE)
    bakedGI = SubtractDirectMainLightFromLightmap(light, normalWS, bakedGI);
#endif
}

// Backwards compatibility
void MixRealtimeAndBakedGI(inout Light light, half3 normalWS, inout half3 bakedGI, half4 shadowMask)
{
    MixRealtimeAndBakedGI(light, normalWS, bakedGI);
}

void MixRealtimeAndBakedGI(inout Light light, half3 normalWS, inout half3 bakedGI, AmbientOcclusionFactor aoFactor)
{
    if (IsLightingFeatureEnabled(DEBUGLIGHTINGFEATUREFLAGS_AMBIENT_OCCLUSION))
    {
        bakedGI *= aoFactor.indirectAmbientOcclusion;
    }

    MixRealtimeAndBakedGI(light, normalWS, bakedGI);
}

#endif
