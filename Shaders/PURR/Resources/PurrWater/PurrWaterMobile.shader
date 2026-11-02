// PURR Water, Mobile quality (PurrWaterPass): one forward pass, no compute shaders and no copy of the camera colour -
// four Gerstner waves in the vertex shader (their analytic normal and Jacobian: foam on the crests), two scrolling layers
// of a generated normal map (pass 1 bakes it once), Fresnel reflection of the reflection probe / PURR Sky, GGX sun
// highlight, the scattering colour of the water body lit by the sun and the ambient probe, and - where the camera has a
// depth texture - absorption by the water's depth (transparent shallows) and foam along the shore. Blended
// (premultiplied alpha) over what lies below. Back faces: the surface seen from below (Snell's window).
Shader "Hidden/PURR/WaterMobile"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-100" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        ENDHLSL

        Pass
        {
            Name "PURR Water Mobile"
            Cull Off ZWrite On ZTest LEqual
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fog

            #define PURR_WATER_MOBILE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrFog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrWater.hlsl"

            float4 _PurrWaterMobile; // x: unused, y: shore foam width (m), z: wave fade distance (m), w: foam threshold (Jacobian)
            float _PurrWaterHasDepth; // 1: the camera's depth texture is there (PurrWaterPass)
            float _PurrWaterDebug;    // tools: 1 reflection, 2 body, 6 normal, 8 specular FGD, 9 body alpha, 10 ripple slopes

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float4 data : TEXCOORD1;      // xy: water-space position before the displacement, z: Jacobian (foam), w: fog factor
                float3 normalLocal : TEXCOORD2; // the waves' normal (water space)
            };

            Varyings Vert(Attributes input)
            {
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float2 local = PurrWaterLocalXZ(positionWS);
                float edge = 1.0;
                if (_PurrWaterOrigin.w > 0.5 && _PurrWaterOrigin.w < 1.5)
                {
                    local = clamp(local, -_PurrWaterExtent.xy, _PurrWaterExtent.xy);
                    float2 toEdge = _PurrWaterExtent.xy - abs(local);
                    edge = saturate(min(toEdge.x, toEdge.y) / max(_PurrWaterExtent.w, 1e-3));
                    positionWS = PurrWaterLocalToWorld(float3(local.x, 0.0, local.y));
                }
                else if (_PurrWaterOrigin.w < 0.5)
                {
                    positionWS.y = _PurrWaterOrigin.y;
                }
                float fade = saturate(1.0 - length(positionWS - _WorldSpaceCameraPos) / max(_PurrWaterMobile.z, 1.0));
                float3 displacement, normalLocal;
                float jacobian;
                PurrWaterGerstner(local, _PurrWaterSim.z, displacement, normalLocal, jacobian);
                displacement *= fade;
                displacement.xz *= edge;
                displacement.y += PurrWaterDeformation(local); // PURR Water Decals

                Varyings output;
                output.positionWS = positionWS + PurrWaterLocalToWorldDir(displacement);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.data = float4(local, lerp(1.0, jacobian, fade), ComputeFogFactor(output.positionCS.z));
                output.normalLocal = normalize(lerp(float3(0.0, 1.0, 0.0), normalLocal, fade));
                return output;
            }

            // the sky's reflection (PURR Sky / the environment cubemap): DrawMesh has no reflection probe of its own
            float3 SkyReflection(float3 R, float perceptualRoughness)
            {
                half4 encoded = SAMPLE_TEXTURECUBE_LOD(_GlossyEnvironmentCubeMap, sampler_GlossyEnvironmentCubeMap, R, PerceptualRoughnessToMipmapLevel(perceptualRoughness));
                return DecodeHDREnvironment(encoded, _GlossyEnvironmentCubeMap_HDR) * PurrExposure();
            }

            float2 DetailSlope(float2 xz, float distanceToCamera)
            {
                float t = _PurrWaterSim.z * _PurrWaterDetail.z;
                float2 dir = float2(cos(_PurrWaterOrientation.x), sin(_PurrWaterOrientation.x));
                float2 uv1 = xz * _PurrWaterDetail.x + dir * t * _PurrWaterDetail.x;
                float2 uv2 = xz * _PurrWaterDetail.y + float2(-dir.y, dir.x) * t * _PurrWaterDetail.y * 0.7;
                float2 s = SAMPLE_TEXTURE2D(_PurrWaterNormalMap, s_purr_water_trilinear_repeat_sampler, uv1).xy +
                           SAMPLE_TEXTURE2D(_PurrWaterNormalMap, s_purr_water_trilinear_repeat_sampler, uv2).xy * 0.6;
                return s * _PurrWaterDetail.w * saturate(1.0 - distanceToCamera / max(_PurrWaterMobile.z * 2.0, 1.0));
            }

            half4 Frag(Varyings input, bool frontFace : SV_IsFrontFace) : SV_Target
            {
                float3 positionWS = input.positionWS;
                float3 toCamera = _WorldSpaceCameraPos - positionWS;
                float distanceToCamera = length(toCamera);
                float3 V = toCamera / max(distanceToCamera, 1e-4);
                float2 xz = input.data.xy;
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);

                float2 slope = DetailSlope(xz, distanceToCamera);
                float2 deformationSG = PurrWaterDeformationGradient(xz); // PURR Water Decals
                float3 nLocal = normalize(input.normalLocal + float3(-slope.x - deformationSG.x, 0.0, -slope.y - deformationSG.y));
                float3 N = normalize(PurrWaterLocalToWorldDir(nLocal));
                float smoothness = lerp(_PurrWaterSmoothness.x, _PurrWaterSmoothness.y, saturate((distanceToCamera - _PurrWaterSmoothness.z) * _PurrWaterSmoothness.w));
                float perceptualRoughness = max(PerceptualSmoothnessToPerceptualRoughness(smoothness), _PurrWaterCaustics.w);
                float roughness = max(PerceptualRoughnessToRoughness(perceptualRoughness), 2e-3);

                // foam on the folding crests (the waves' Jacobian) and along the shore
                float foamTexture = SAMPLE_TEXTURE2D(_PurrWaterFoamTexture, s_purr_water_trilinear_repeat_sampler, xz * _PurrWaterFoam.x).b;
                float foam = saturate((_PurrWaterMobile.w - input.data.z) * 4.0) * _PurrWaterOrientation.w;

                Light sun = GetMainLight(TransformWorldToShadowCoord(positionWS));
                float3 sunRadiance = sun.color * (sun.distanceAttenuation * sun.shadowAttenuation);
                float3 ambient = max(SampleSH(float3(0.0, 1.0, 0.0)), 0.0) * PurrExposure();
                float3 deep = _PurrWaterScattering.rgb * (ambient + sun.color * 0.25);

                float4 result;
                if (frontFace)
                {
                    float NdotV = saturate(dot(N, V));
                    float3 R = reflect(-V, N);
                    R.y = abs(R.y);
                    float specularFGD = PurrWaterEnvSpecular(NdotV, perceptualRoughness);
                    float3 reflection = SkyReflection(R, perceptualRoughness);

                    // GGX highlight of the sun
                    float3 H = normalize(sun.direction + V);
                    float NdotH = saturate(dot(N, H));
                    float NdotL = saturate(dot(N, sun.direction));
                    float LdotH = saturate(dot(sun.direction, H));
                    float D = D_GGX(NdotH, roughness);
                    float vis = 0.25 / max(LdotH * LdotH * (1.0 + roughness), 0.1);
                    float3 specular = sunRadiance * (D * vis * F_Schlick(PURR_WATER_FRESNEL0, LdotH) * NdotL * PI);

                    // the water body: scattering colour lit by the ambient probe and the sun through the waves
                    float wrapped = ComputeWrappedDiffuseLighting(dot(N, sun.direction), 1.2);
                    float tip = saturate(dot(-V, sun.direction) * 0.5 + 0.5) * saturate(1.0 - V.y) * _PurrWaterScattering2.z;
                    float scatterTerms = saturate(PURR_WATER_AMBIENT_SCATTERING_INTENSITY * _PurrWaterScattering.w + 0.15 + tip * 0.5);
                    float3 body = _PurrWaterScattering.rgb * scatterTerms * (ambient + sunRadiance * wrapped * (1.0 + tip * 2.0));

                    // how much of the bottom shows through: the water's depth along the view (depth texture)
                    float bodyAlpha = 1.0;
                    if (_PurrWaterHasDepth > 0.5)
                    {
                        float raw = SampleSceneDepth(screenUV);
                        float sceneEye = LinearEyeDepth(raw, _ZBufferParams);
                        float surfaceEye = LinearEyeDepth(input.positionCS.z, _ZBufferParams);
                        float thickness = max(sceneEye - surfaceEye, 0.0) * distanceToCamera / max(surfaceEye, 1e-3);
                        float3 transmittance = exp(-thickness * _PurrWaterExtinction.rgb);
                        bodyAlpha = 1.0 - dot(transmittance, 1.0 / 3.0);
                        float verticalDepth = max(sceneEye - surfaceEye, 0.0) * saturate(V.y + 0.05);
                        foam = max(foam, saturate(1.0 - verticalDepth / max(_PurrWaterMobile.y, 1e-3)) * _PurrWaterOrientation.w);
                    }
                    foam *= saturate(foamTexture * 1.5);
                    // the PURR Water Decals' foam, broken up by the foam texture
                    float2 decalFoam = PurrWaterDecalFoam(xz);
                    foam = saturate(foam + (decalFoam.x + decalFoam.y * 0.5) * saturate(foamTexture * 1.5 + 0.2));
                    float3 foamColor = foam * _PurrWaterFoam.w * (ambient + sunRadiance * saturate(dot(N, sun.direction) * 0.5 + 0.5));

                    float transmit = (1.0 - specularFGD) * (1.0 - foam);
                    result.rgb = body * bodyAlpha * transmit + reflection * specularFGD + specular + foamColor;
                    result.a = 1.0 - (1.0 - bodyAlpha) * transmit;
                    int debugMode = (int)_PurrWaterDebug;
                    if (debugMode == 1) result = float4(reflection, 1.0);
                    if (debugMode == 2) result = float4(body, 1.0);
                    if (debugMode == 6) result = float4(N * 0.5 + 0.5, 1.0);
                    if (debugMode == 8) result = float4(specularFGD.xxx, 1.0);
                    if (debugMode == 9) result = float4(bodyAlpha.xxx, 1.0);
                    if (debugMode == 10) result = float4(slope * 0.5 + 0.5, 0.0, 1.0);
                }
                else
                {
                    // from below: total internal reflection outside Snell's window
                    float3 Nb = -N;
                    float3 refracted = refract(-V, Nb, PURR_WATER_IOR);
                    float3 color = deep;
                    if (dot(refracted, refracted) > 1e-6)
                    {
                        float cosT = saturate(-dot(refracted, Nb));
                        float F = PURR_WATER_FRESNEL0 + (1.0 - PURR_WATER_FRESNEL0) * pow(1.0 - cosT, 5.0);
                        float3 above = SkyReflection(refracted, 0.0);
                        color = above * (1.0 - F) + deep * F;
                    }
                    // the sun through the waves and the ripples' light pattern seen from below
                    float3 sunDown = refract(-sun.direction, N, PURR_WATER_INV_IOR);
                    float glint = pow(saturate(dot(sunDown, V)), 300.0) * 40.0 + pow(saturate(dot(sunDown, V)), 24.0) * 0.6;
                    float ripple = saturate(0.5 + (slope.x + slope.y) * 1.5);
                    color = color * lerp(0.75, 1.35, ripple) + sun.color * glint;
                    result = float4(color + foam * foamTexture * deep * 4.0, 1.0);
                }

                float4 fog = PurrFogEvaluateScreen(screenUV, -V, distanceToCamera);
                result.rgb = result.rgb * fog.a + fog.rgb * result.a;
                result.rgb = MixFogColor(result.rgb, unity_FogColor.rgb * result.a, input.data.w);
                return half4(result);
            }
            ENDHLSL
        }

        Pass
        {
            Name "PURR Water Bake Normal Map"
            Cull Off ZWrite Off ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex BakeVert
            #pragma fragment BakeFrag

            struct BakeVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            BakeVaryings BakeVert(uint vertexID : SV_VertexID)
            {
                BakeVaryings o;
                o.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
                o.uv = GetFullScreenTriangleTexCoord(vertexID);
                return o;
            }

            float Hash(float n)
            {
                return frac(sin(n * 12.9898) * 43758.5453);
            }

            // a tileable field of ripples: waves with integer wave vectors over the unit square, Phillips-like amplitudes
            // (1 / k^1.5) slightly biased along +x (the wind), random phases - the slopes (dh/dx, dh/dz) in rg
            float4 BakeFrag(BakeVaryings input) : SV_Target
            {
                float2 slope = 0.0;
                float energy = 0.0;
                UNITY_LOOP
                for (int i = 0; i < 64; i++)
                {
                    float r0 = Hash(i * 3.17 + 0.5), r1 = Hash(i * 7.31 + 1.7), r2 = Hash(i * 1.93 + 4.1);
                    float kx = floor(lerp(-14.0, 14.0, r0) + 0.5);
                    float ky = floor(lerp(-14.0, 14.0, r1) + 0.5);
                    if (kx == 0.0 && ky == 0.0)
                        kx = 1.0;
                    float2 k = TWO_PI * float2(kx, ky);
                    float kl = length(k);
                    float2 dir = k / kl;
                    float amplitude = (0.35 + 0.65 * saturate(dir.x * 0.5 + 0.5)) / pow(kl, 1.5);
                    float phase = r2 * TWO_PI;
                    slope += k * amplitude * cos(dot(k, input.uv) + phase);
                    energy += kl * kl * amplitude * amplitude;
                }
                // normalised: the slopes' RMS is 0.2 (detail strength 1)
                return float4(slope * (0.2 / sqrt(max(energy * 0.5, 1e-8))), 0.0, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
