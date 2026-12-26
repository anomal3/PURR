// PURR Water, High quality (PurrWaterPass): HDRP's water surface on URP - FFT displacement in the vertex shader, the
// bands' surface gradients and Jacobian per pixel (normals, surface and deep foam), HDRP's water BSDF for the sun and
// the punctual lights (GGX with Fresnel 0.02, wrapped diffuse of the scattering colour with the tip / body phase term),
// the ambient probe, reflections (reflection probes / PURR Sky, PURR planar probes, a screen-space march through the
// depth buffer), refraction of the scene colour behind the surface with HDRP's absorption and caustics, PURR Fog. Back
// faces are the surface seen from below: Snell's window and total internal reflection.
Shader "Hidden/PURR/Water"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-100" }
        Pass
        {
            Name "PURR Water"
            Cull Off ZWrite On ZTest LEqual
            Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma exclude_renderers gles gles3
            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrFog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrSunShadow.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrWater.hlsl"

            TEXTURE2D_X(_PurrWaterSceneColor);   // the camera's colour before the water (PurrWaterPass's copy)
            float4 _PurrWaterSceneColor_TexelSize;
            TEXTURE2D_X(_PurrWaterPlanar);      // screen-space planar reflections of the water plane (PurrWaterSSPR.compute): rgb, a weight
            float4 _PurrWaterPlanarParams;       // x: 1 = there, y: height (m) of what is reflected, for the waves, z: the plane's height (the surfaces at it use it)
            float _PurrWaterDebug;             // tools: 1 env, 2 SSR, 3 transmitted, 4 diffuse + ambient, 5 specular, 6 normal, 7 reflection, 8 specular FGD
            float4 _PurrWaterFrame;              // x: 1 = the sun shadow provider (VGeo's clipmap) is bound, y: screen-space reflection steps (0 off), z: SSR max distance (m), w: SSR thickness (m)

            TEXTURE2D(_PurrCloudShadowTexture);
            float4 _PurrCloudShadowOrigin;       // xyz: the shadow's centre, w: 1 / its size (m)
            float4 _PurrCloudShadowRight;        // xyz: the light's right axis, w: 1 = the clouds shadow this camera
            float4 _PurrCloudShadowUp;

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float4 data : TEXCOORD1;        // xy: water-space position before the displacement, z: low-frequency height [0, 1], w: horizontal displacement (m)
                float fogFactor : TEXCOORD2;
            };

            Varyings Vert(Attributes input)
            {
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float2 local = PurrWaterLocalXZ(positionWS);
                float edge = 1.0;
                if (_PurrWaterOrigin.w > 0.5 && _PurrWaterOrigin.w < 1.5)
                {
                    // finite surface: the grid's vertices outside the extent collapse onto its border
                    local = clamp(local, -_PurrWaterExtent.xy, _PurrWaterExtent.xy);
                    float2 toEdge = _PurrWaterExtent.xy - abs(local);
                    edge = saturate(min(toEdge.x, toEdge.y) / max(_PurrWaterExtent.w, 1e-3));
                    positionWS = PurrWaterLocalToWorld(float3(local.x, 0.0, local.y));
                }
                else if (_PurrWaterOrigin.w < 0.5)
                {
                    positionWS.y = _PurrWaterOrigin.y;
                }
                float distanceToCamera = length(positionWS - _WorldSpaceCameraPos);
                float3 displacement = PurrWaterDisplacementFFT(local, distanceToCamera);
                displacement.xz *= edge;
                displacement.y += PurrWaterDeformation(local); // PURR Water Decals

                Varyings output;
                output.positionWS = positionWS + PurrWaterLocalToWorldDir(displacement);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.data = float4(local, PurrWaterLowFrequencyHeight(displacement.y), length(displacement.xz));
                output.fogFactor = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            // PURR Sun Shadows' visibility at a point of the surface: the provider's (VGeo's clipmap) where it has a page,
            // URP's cascades, PURR Volumetric Clouds' shadow
            float SunShadow(float3 positionWS, float cascades)
            {
                float visibility = cascades;
                if (_PurrWaterFrame.x > 0.5)
                {
                    float provider;
                    if (VgSunShadowPoint(positionWS, 0.0, provider))
                    {
                        if (PurrSunProviderReplaces())
                            visibility = provider;
                        else
                            visibility = min(provider, cascades);
                    }
                }
                if (_PurrCloudShadowRight.w > 0.5)
                {
                    float3 d = positionWS - _PurrCloudShadowOrigin.xyz;
                    float2 uv = float2(dot(d, _PurrCloudShadowRight.xyz), dot(d, _PurrCloudShadowUp.xyz)) * _PurrCloudShadowOrigin.w + 0.5;
                    float edge = saturate(min(min(uv.x, uv.y), min(1.0 - uv.x, 1.0 - uv.y)) * 10.0);
                    float cloud = SAMPLE_TEXTURE2D_LOD(_PurrCloudShadowTexture, sampler_LinearClamp, saturate(uv), 0).r;
                    visibility *= lerp(1.0, cloud, edge);
                }
                return visibility;
            }

            // HDRP's EdgeBlendingFactor: less distortion towards the screen's edges and right in front of the camera
            float EdgeBlendingFactor(float2 screenPosition, float distanceToWaterSurface)
            {
                float2 ndc = screenPosition * 2.0 - 1.0;
                float distanceToEdge = 1.0 - min(1.0 - abs(ndc.x), 1.0 - abs(ndc.y));
                float distAttenuation = 1.0 - saturate((distanceToWaterSurface - 0.75) / 0.25);
                return lerp(saturate((distanceToEdge - 0.8) / 0.2), saturate(distanceToEdge + 0.25), distAttenuation);
            }

            // the depth buffer without derivatives (loops)
            float DepthAt(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_CameraDepthTexture, UnityStereoTransformScreenSpaceTex(uv), 0).r;
            }

            // reflection probes where URP blends them per pixel (probe blending); else the sky's cubemap - DrawMesh
            // has no renderer, so no unity_SpecCube0 of its own
            float3 Environment(float3 R, float3 positionWS, float perceptualRoughness, float2 screenUV)
            {
                // GlobalIllumination.hlsl defines the keyword as 0 when it is off (Forward+ too, without probe blending in the
                // pipeline asset): GlossyEnvironmentReflection would then read unity_SpecCube0 - unbound here, black water
                if (_REFLECTION_PROBE_BLENDING)
                    return GlossyEnvironmentReflection(R, positionWS, perceptualRoughness, 1.0, screenUV);
                half4 encoded = SAMPLE_TEXTURECUBE_LOD(_GlossyEnvironmentCubeMap, sampler_GlossyEnvironmentCubeMap, R, PerceptualRoughnessToMipmapLevel(perceptualRoughness));
                return DecodeHDREnvironment(encoded, _GlossyEnvironmentCubeMap_HDR);
            }

            float3 SceneColor(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X_LOD(_PurrWaterSceneColor, sampler_LinearClamp, uv, 0).rgb;
            }

            // a screen-space march of the reflected ray through the depth buffer: rgb the scene colour it hits
            // (pre-exposed), a its weight
            float4 ScreenSpaceReflection(float3 positionWS, float3 R, float2 screenUV)
            {
                int steps = (int)_PurrWaterFrame.y;
                if (steps <= 0 || R.y < -0.05)
                    return 0.0;
                float maxDistance = _PurrWaterFrame.z;
                float3 endWS = positionWS + R * maxDistance;
                float4 startCS = TransformWorldToHClip(positionWS);
                float4 endCS = TransformWorldToHClip(endWS);
                // keep the ray in front of the near plane
                float nearW = _ProjectionParams.y;
                if (endCS.w < nearW)
                {
                    float t = (startCS.w - nearW) / max(startCS.w - endCS.w, 1e-5);
                    endCS = lerp(startCS, endCS, t);
                }
                float2 startUV = ComputeNormalizedDeviceCoordinates(positionWS, UNITY_MATRIX_VP);
                float2 endUV = endCS.xy / endCS.w * 0.5 + 0.5;
                #if UNITY_UV_STARTS_AT_TOP
                endUV.y = 1.0 - endUV.y;
                #endif
                float startInvW = 1.0 / startCS.w;
                float endInvW = 1.0 / endCS.w;
                float thickness = _PurrWaterFrame.w;
                // about one step per 8 pixels of the ray on screen (short rays: few steps)
                float rayPixels = length((endUV - startUV) * _ScreenParams.xy);
                int count = (int)clamp(rayPixels * 0.125, 6.0, (float)steps);
                float prevT = 0.0;
                bool hit = false;
                float hitT = 0.0;
                [loop]
                for (int i = 1; i <= count; i++)
                {
                    float t = (i - 0.5) / count;
                    t = t * t; // denser near the surface
                    float2 uv = lerp(startUV, endUV, t);
                    if (any(uv < 0.0) || any(uv > 1.0))
                        break;
                    float rayDepth = 1.0 / lerp(startInvW, endInvW, t);
                    float raw = DepthAt(uv);
                    if (raw == UNITY_RAW_FAR_CLIP_VALUE)
                    {
                        prevT = t;
                        continue;
                    }
                    float sceneDepth = LinearEyeDepth(raw, _ZBufferParams);
                    float diff = rayDepth - sceneDepth;
                    // the depth buffer has no water: what lies under the surface cannot be hit by a reflected ray
                    bool candidate = diff > 0.0 && diff < thickness + rayDepth * 0.02;
                    if (candidate)
                        candidate = ComputeWorldSpacePosition(uv, raw, UNITY_MATRIX_I_VP).y > _PurrWaterOrigin.y - 0.2;
                    if (candidate)
                    {
                        // refine between the last miss and this hit
                        float a = prevT, b = t;
                        UNITY_UNROLL
                        for (int r = 0; r < 4; r++)
                        {
                            float m = (a + b) * 0.5;
                            float2 muv = lerp(startUV, endUV, m);
                            float md = 1.0 / lerp(startInvW, endInvW, m);
                            float ms = LinearEyeDepth(DepthAt(muv), _ZBufferParams);
                            if (md > ms)
                                b = m;
                            else
                                a = m;
                        }
                        hitT = b;
                        hit = true;
                        break;
                    }
                    prevT = t;
                }
                if (!hit)
                    return 0.0;
                float2 hitUV = lerp(startUV, endUV, hitT);
                float2 edge = saturate((0.5 - abs(hitUV - 0.5)) * 10.0);
                float weight = edge.x * edge.y * saturate((1.0 - hitT) * 4.0) * saturate(R.y * 10.0 + 1.0);
                return float4(SceneColor(hitUV), weight);
            }

            // the water's own colour lit from all around (HDRP's underwaterColor: albedo x (ambient + sun x isotropic phase))
            float3 UnderwaterColor()
            {
                Light sun = GetMainLight();
                float3 ambient = max(SampleSH(float3(0.0, 1.0, 0.0)), 0.0) * PurrExposure();
                return _PurrWaterScattering.rgb * (ambient + sun.color * (PI / (4.0 * PI)));
            }

            // HDRP's water BSDF for one light: diffuse of the scattering colour (wrapped, low-frequency normal, phase term,
            // foam) and GGX specular. URP's light colours are intensity / pi (PURR: x exposure / pi).
            void WaterLight(float3 L, float3 radiance, float3 N, float3 NLow, float3 V, float roughness, float partLambdaV,
                            float foam, float tip, float3 diffuseColor, float3 foamColor, inout float3 diffuse, inout float3 specular)
            {
                float NdotL_LF = dot(NLow, L);
                float wrapped = ComputeWrappedDiffuseLighting(NdotL_LF, 1.2);
                float NdotV = dot(N, V);
                float clampedNdotV = ClampNdotV(NdotV);
                float NdotL = dot(N, L);
                float LdotV, NdotH, LdotH, invLenLV;
                GetBSDFAngle(V, L, NdotL, NdotV, LdotV, NdotH, LdotH, invLenLV);
                float F = F_Schlick(PURR_WATER_FRESNEL0, LdotH);
                float DV = DV_SmithJointGGX(NdotH, abs(NdotL), clampedNdotV, roughness, partLambdaV);
                float selfOcclusion = saturate(saturate(NdotL_LF) * 5.0);
                specular += radiance * (F * DV * saturate(NdotL) * selfOcclusion * PI);
                float phase = PurrWaterPhase(L, V, NLow, tip);
                diffuse += radiance * lerp(wrapped, 1.0, foam) * ((1.0 + phase) * diffuseColor + foamColor);
            }

            half4 Frag(Varyings input, bool frontFace : SV_IsFrontFace) : SV_Target
            {
                float3 positionWS = input.positionWS;
                float3 toCamera = _WorldSpaceCameraPos - positionWS;
                float distanceToCamera = length(toCamera);
                float3 V = toCamera / max(distanceToCamera, 1e-4);
                float2 xz = input.data.xy;
                float lowFrequencyHeight = input.data.z;
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                float3 up = float3(0.0, 1.0, 0.0);

                // normals and foam from the simulation
                float2 sg, sgLow;
                float jacobianSurface, jacobianDeep;
                PurrWaterAdditionalFFT(xz, distanceToCamera, sg, sgLow, jacobianSurface, jacobianDeep);
                float2 deformationSG = PurrWaterDeformationGradient(xz); // PURR Water Decals
                sg += deformationSG;
                sgLow += deformationSG;
                float3 N = normalize(PurrWaterLocalToWorldDir(SurfaceGradientResolveNormal(up, float3(sg.x, 0.0, sg.y))));
                float3 NLow = normalize(PurrWaterLocalToWorldDir(SurfaceGradientResolveNormal(up, float3(sgLow.x, 0.0, sgLow.y))));
                float foamAmount = _PurrWaterOrientation.z;
                float foamIntensity = _PurrWaterOrientation.w;
                float surfaceFoam = foamIntensity * saturate(-jacobianSurface + foamAmount);
                float deepFoamRaw = 2.0 * foamIntensity * saturate(-jacobianDeep + foamAmount * PURR_WATER_DEEP_FOAM_JACOBIAN_OVER_ESTIMATION);
                // the PURR Water Decals' foam (HDRP's foam region)
                float2 decalFoam = PurrWaterDecalFoam(xz);
                surfaceFoam += decalFoam.x;
                deepFoamRaw += decalFoam.y;
                float foam = 0.0, deepFoam = 0.0;
                if (foamIntensity > 0.0 || decalFoam.x + decalFoam.y > 0.0)
                {
                    foam = PurrWaterFoamErosion(saturate(1.0 - surfaceFoam), xz, true, 0.0);
                    deepFoam = PurrWaterFoamErosion(1.0 - deepFoamRaw, xz, false, 4.0);
                }

                // smoothness: HDRP's fade with the distance, the foam's own
                float smoothness = lerp(_PurrWaterSmoothness.x, _PurrWaterSmoothness.y, saturate((distanceToCamera - _PurrWaterSmoothness.z) * _PurrWaterSmoothness.w));
                smoothness = lerp(smoothness, _PurrWaterFoam.z, saturate(foam));
                float perceptualRoughness = PerceptualSmoothnessToPerceptualRoughness(smoothness);
                float roughness = max(PerceptualRoughnessToRoughness(perceptualRoughness), 1e-4);
                float3 foamColor = foam * _PurrWaterFoam.w;

                float3 color;
                if (frontFace)
                {
                    // ---- refraction (HDRP's ComputeWaterRefractionParams, above water) ----
                    float rawDepth = SampleSceneDepth(screenUV);
                    float3 directPos = ComputeWorldSpacePosition(screenUV, rawDepth, UNITY_MATRIX_I_VP);
                    float underWaterDistance = rawDepth == UNITY_RAW_FAR_CLIP_VALUE ? PURR_WATER_BACKGROUND_ABSORPTION_DISTANCE : length(directPos - positionWS);
                    float3 refractedView = lerp(N, up, EdgeBlendingFactor(screenUV, distanceToCamera)) * (1.0 - up);
                    float3 distortedWS = positionWS + refractedView * min(underWaterDistance, _PurrWaterExtinction.w);
                    float2 distortedUV = saturate(ComputeNormalizedDeviceCoordinates(distortedWS, UNITY_MATRIX_VP));
                    distortedUV = min(distortedUV, 1.0 - _PurrWaterSceneColor_TexelSize.xy);
                    float refractedRaw = SampleSceneDepth(distortedUV);
                    float3 refractedPos = ComputeWorldSpacePosition(distortedUV, refractedRaw, UNITY_MATRIX_I_VP);
                    float refractedDistance = refractedRaw == UNITY_RAW_FAR_CLIP_VALUE ? PURR_WATER_BACKGROUND_ABSORPTION_DISTANCE : length(refractedPos - positionWS);
                    if (dot(refractedPos - positionWS, V) > 0.0)
                    {
                        // the refracted sample lies in front of the surface: no distortion here
                        refractedDistance = underWaterDistance;
                        refractedPos = directPos;
                        distortedUV = screenUV;
                    }
                    float3 absorptionTint = exp(-refractedDistance * _PurrWaterExtinction.rgb);
                    float caustics = PurrWaterCausticsAt(refractedPos, abs(positionWS.y - refractedPos.y));

                    // ---- the water body's scattering colour ----
                    float3 diffuseColor = PurrWaterScatteringColor(distanceToCamera, lowFrequencyHeight, input.data.w, absorptionTint, deepFoam);
                    float tip = PurrWaterTipThickness(V, NLow, lowFrequencyHeight);
                    float clampedNdotV = ClampNdotV(dot(N, V));
                    float partLambdaV = GetSmithJointGGXPartLambdaV(clampedNdotV, roughness);

                    // ---- lights ----
                    float3 diffuse = 0.0, specular = 0.0;
                    float4 shadowCoord = TransformWorldToShadowCoord(positionWS);
                    Light sun = GetMainLight(shadowCoord, positionWS, half4(1, 1, 1, 1));
                    float sunShadow = SunShadow(positionWS, sun.shadowAttenuation);
                    WaterLight(sun.direction, sun.color * (sun.distanceAttenuation * sunShadow), N, NLow, V, roughness, partLambdaV, foam, tip, diffuseColor, foamColor, diffuse, specular);
                    #if defined(_ADDITIONAL_LIGHTS)
                    InputData inputData = (InputData)0;
                    inputData.positionWS = positionWS;
                    inputData.normalizedScreenSpaceUV = screenUV;
                    uint pixelLightCount = GetAdditionalLightsCount();
                    #if USE_CLUSTER_LIGHT_LOOP
                    [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
                    {
                        Light light = GetAdditionalLight(lightIndex, positionWS, half4(1, 1, 1, 1));
                        WaterLight(light.direction, light.color * (light.distanceAttenuation * light.shadowAttenuation), N, NLow, V, roughness, partLambdaV, foam, tip, diffuseColor, foamColor, diffuse, specular);
                    }
                    #endif
                    LIGHT_LOOP_BEGIN(pixelLightCount)
                        Light light = GetAdditionalLight(lightIndex, positionWS, half4(1, 1, 1, 1));
                        WaterLight(light.direction, light.color * (light.distanceAttenuation * light.shadowAttenuation), N, NLow, V, roughness, partLambdaV, foam, tip, diffuseColor, foamColor, diffuse, specular);
                    LIGHT_LOOP_END
                    #endif

                    // ---- ambient (HDRP: the ambient probe x the scattering colour and foam) ----
                    float3 ambient = max(SampleSH(up), 0.0) * PurrExposure() * (diffuseColor + foamColor);

                    // ---- reflection ----
                    float envPerceptualRoughness = max(_PurrWaterCaustics.w, perceptualRoughness);
                    float3 R = reflect(-V, N);
                    float3 attenuation = 1.0;
                    if (R.y < 0.0)
                        attenuation = lerp(1.0, diffuseColor, saturate(-R.y * 2.0));
                    float3 Renv = normalize(R + up * PURR_WATER_NORMAL_REDIRECTION_FACTOR);
                    float3 env = Environment(Renv, positionWS, envPerceptualRoughness, screenUV);
                    float mirror = PurrPlanarBlend(positionWS, N, V, envPerceptualRoughness, env);
                    env *= PurrExposure();
                    float specularFGD = PurrWaterEnvSpecular(clampedNdotV, envPerceptualRoughness);
                    // what stands above the water: the screen-space planar reflection of the water plane (else a march through
                    // the depth buffer, where the reflection shows)
                    float4 ssr = 0.0;
                    if (_PurrWaterPlanarParams.x > 0.5 && abs(_PurrWaterOrigin.y - _PurrWaterPlanarParams.z) < 0.05)
                    {
                        // still water: this pixel. Waves: where the reflected ray reaches the height of what is reflected (y),
                        // mirrored at the plane as the image is; a ray sent down meets the next wave: taken as going up
                        float3 ray = float3(R.x, max(abs(R.y), 0.01), R.z);
                        float3 hit = positionWS + ray * (_PurrWaterPlanarParams.y / ray.y);
                        hit.y = 2.0 * _PurrWaterPlanarParams.z - hit.y;
                        float2 planarUV = saturate(ComputeNormalizedDeviceCoordinates(hit, UNITY_MATRIX_VP));
                        ssr = SAMPLE_TEXTURE2D_X_LOD(_PurrWaterPlanar, sampler_LinearClamp, planarUV, 0);
                    }
                    else if (specularFGD > 0.06)
                    {
                        ssr = ScreenSpaceReflection(positionWS, R, screenUV);
                        ssr.a *= saturate((specularFGD - 0.06) * 10.0);
                    }
                    // a planar probe's mirror shows the same and more (what is off screen or hidden): not laid over it
                    ssr.a *= 1.0 - mirror;
                    env = lerp(env, ssr.rgb, ssr.a);
                    float3 reflection = env * attenuation * specularFGD;

                    // ---- refraction: the scene behind, absorbed down and back up, with the caustics ----
                    float3 transmitted = SceneColor(distortedUV) * (absorptionTint * absorptionTint) * caustics * (1.0 - saturate(foam)) * (1.0 - specularFGD);

                    color = diffuse + specular + ambient + reflection + transmitted;
                    int debugMode = (int)_PurrWaterDebug;
                    if (debugMode == 1) color = env;
                    if (debugMode == 2) color = ssr.rgb * ssr.a;
                    if (debugMode == 3) color = transmitted;
                    if (debugMode == 4) color = diffuse + ambient;
                    if (debugMode == 5) color = specular;
                    if (debugMode == 6) color = N * 0.5 + 0.5;
                    if (debugMode == 7) color = reflection;
                    if (debugMode == 8) color = specularFGD;
                }
                else
                {
                    // ---- the surface from below: Snell's window, total internal reflection outside it ----
                    float3 Nb = -N;
                    float cosI = saturate(dot(Nb, V));
                    float3 refracted = refract(-V, Nb, PURR_WATER_IOR);
                    float3 deep = UnderwaterColor();

                    // the water below mirrored by the surface (total internal reflection outside Snell's window): the
                    // reflected ray down to the water body's depth, looked up in the scene colour, absorbed on its way
                    float3 Rb = reflect(-V, Nb);
                    float floorDepth = _PurrWaterExtent.z < 1e5 ? max(_PurrWaterExtent.z, 0.5) : 8.0;
                    float t = (positionWS.y - (_PurrWaterOrigin.y - floorDepth)) / max(-Rb.y, 0.08);
                    float3 mirrored = positionWS + Rb * t;
                    float2 muv = ComputeNormalizedDeviceCoordinates(mirrored, UNITY_MATRIX_VP);
                    float3 below = deep;
                    if (all(muv > 0.0) && all(muv < 1.0))
                    {
                        float2 edge = saturate(min(muv, 1.0 - muv) * 8.0);
                        float3 transmittance = exp(-t * _PurrWaterExtinction.rgb * 0.15);
                        below = lerp(deep, lerp(deep, SceneColor(muv), transmittance), edge.x * edge.y);
                    }

                    if (dot(refracted, refracted) < 1e-6)
                    {
                        color = below;
                    }
                    else
                    {
                        float cosT = saturate(-dot(refracted, Nb));
                        float F = PURR_WATER_FRESNEL0 + (1.0 - PURR_WATER_FRESNEL0) * pow(1.0 - cosT, 5.0);
                        float3 target = positionWS + refracted * 100.0;
                        float2 uv = ComputeNormalizedDeviceCoordinates(target, UNITY_MATRIX_VP);
                        float3 above;
                        if (all(uv > 0.0) && all(uv < 1.0) && dot(target - _WorldSpaceCameraPos, -V) > 0.0)
                            above = SceneColor(uv);
                        else
                            above = Environment(refracted, positionWS, 0.0, screenUV) * PurrExposure();
                        color = above * (1.0 - F) + below * F;
                    }

                    // the sun seen through the waves: its refracted image dances on the ripples
                    Light sun = GetMainLight();
                    float3 sunDown = refract(-sun.direction, N, PURR_WATER_INV_IOR);
                    float glint = pow(saturate(dot(sunDown, V)), 300.0) * 40.0 + pow(saturate(dot(sunDown, V)), 24.0) * 0.6;
                    // light focused by the curved surface: the ripples' crests brighter from below
                    float focus = saturate(1.0 + (dot(N, sunDown * -1.0) - dot(NLow, sunDown * -1.0)) * 6.0);
                    color = color * lerp(0.75, 1.35, focus) + sun.color * glint * (1.0 - saturate(foam));
                    color += foamColor * deep * 4.0;
                }

                // ---- fog in front of the surface ----
                float4 fog = PurrFogEvaluateScreen(screenUV, -V, distanceToCamera);
                color = color * fog.a + fog.rgb;
                color = MixFog(color, input.fogFactor);
                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
