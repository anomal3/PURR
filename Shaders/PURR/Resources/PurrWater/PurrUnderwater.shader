// PURR Underwater (PurrUnderwaterPass): the view from inside a PURR Water Surface's water body, per pixel - a pixel whose
// near-plane point lies under the surface sees through water: HDRP's underwater absorption (the surface's extinction,
// in-scattered light of its scattering colour lit by the ambient probe and the sun, HDRP's underwater colour) along the
// view up to the scene or to the surface above (found by stepping the height field), caustics on the underwater
// geometry, light shafts, a wobble and a vignette (PURR/Underwater). The water line cuts through the picture where the
// camera is half submerged. Before post-processing.
Shader "Hidden/PURR/Underwater"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "PURR Underwater"
            Cull Off ZWrite Off ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local _ PURR_WATER_MOBILE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrWater.hlsl"

            TEXTURE2D_X(_PurrUnderwaterSource);
            float4 _PurrUnderwaterParams;   // x: intensity, y: distortion, z: light shafts, w: caustics
            float4 _PurrUnderwaterParams2;  // x: vignette, y: visibility multiplier, z: 1 = the surface's caustics texture, w: time (s)
            float4 _PurrUnderwaterParams3;  // x: exposure multiplier under water

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                Varyings o;
                o.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
                o.uv = GetFullScreenTriangleTexCoord(vertexID);
                return o;
            }

            float3 Source(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X_LOD(_PurrUnderwaterSource, sampler_LinearClamp, uv, 0).rgb;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 uv = input.uv;
                float t = _PurrUnderwaterParams2.w;
                float intensity = _PurrUnderwaterParams.x;
                float3 original = Source(uv);

                // where this pixel's view starts: under the surface?
                float3 nearWS = ComputeWorldSpacePosition(uv, UNITY_NEAR_CLIP_VALUE, UNITY_MATRIX_I_VP);
                float2 local = PurrWaterLocalXZ(nearWS);
                if (!PurrWaterInside(local, 0.0) || nearWS.y < _PurrWaterOrigin.y - _PurrWaterExtent.z)
                    return half4(original, 1.0);
                float h = PurrWaterSurfaceHeight(nearWS);
                float lineMask = 1.0 - 0.55 * (1.0 - smoothstep(0.0, 0.025, abs(nearWS.y - h))) * intensity;
                if (nearWS.y >= h)
                    return half4(original * lineMask, 1.0);

                // the image through moving water
                float distortion = _PurrUnderwaterParams.y * intensity;
                float2 wobble = float2(sin(uv.y * 24.0 + t * 2.3), cos(uv.x * 21.0 + t * 1.9)) * 0.0035 +
                                float2(sin(uv.y * 7.0 - t * 1.1), cos(uv.x * 6.0 + t * 0.8)) * 0.0025;
                float2 duv = saturate(uv + wobble * distortion);
                float3 scene = Source(duv);

                float raw = SampleSceneDepth(duv);
                bool sky = raw == UNITY_RAW_FAR_CLIP_VALUE;
                float3 positionWS = ComputeWorldSpacePosition(duv, raw, UNITY_MATRIX_I_VP);
                float3 farWS = ComputeWorldSpacePosition(duv, UNITY_RAW_FAR_CLIP_VALUE, UNITY_MATRIX_I_VP);
                float3 dir = normalize((sky ? farWS : positionWS) - nearWS);
                float sceneDistance = sky ? 1e6 : length(positionWS - nearWS);

                // the surface above along the view (the height field, a few steps)
                float surfaceDistance = 1e7;
                if (dir.y > 1e-3)
                {
                    float tt = (h - nearWS.y) / dir.y;
                    UNITY_UNROLL
                    for (int i = 0; i < 3; i++)
                    {
                        float3 p = nearWS + dir * tt;
                        tt = max(tt + (PurrWaterSurfaceHeight(p) - p.y) / dir.y, 0.0);
                    }
                    surfaceDistance = tt;
                }
                bool seesSurface = surfaceDistance < sceneDistance;
                float distance = min(sceneDistance, surfaceDistance);

                // HDRP's underwater absorption and in-scattering
                float3 extinction = _PurrWaterExtinction.rgb / max(_PurrUnderwaterParams2.y, 1e-3);
                float3 transmittance = exp(-distance * extinction);
                Light sun = GetMainLight();
                float3 ambient = max(SampleSH(float3(0.0, 1.0, 0.0)), 0.0) * PurrExposure();
                float cameraDepth = max(h - nearWS.y, 0.0);
                float3 depthLight = exp(-cameraDepth * extinction * 0.5);
                float3 waterLight = _PurrWaterScattering.rgb * (ambient + sun.color * 0.25) * depthLight;

                // caustics on the geometry under water, brighter near the surface
                if (!sky && !seesSurface)
                {
                    float below = max(_PurrWaterOrigin.y - positionWS.y, 0.0);
                    float caustics;
                    if (_PurrUnderwaterParams2.z > 0.5)
                        caustics = PurrWaterCausticsAt(positionWS, below);
                    else
                        caustics = 1.0 + PurrWaterCausticsProcedural(positionWS.xz, t) * 0.25;
                    float sunlit = saturate(dot(sun.color, float3(0.2126, 0.7152, 0.0722)) / max(dot(ambient + sun.color, float3(0.2126, 0.7152, 0.0722)), 1e-4));
                    scene *= 1.0 + (caustics - 1.0) * _PurrUnderwaterParams.w * exp(-below * 0.08) * sunlit;
                }

                float3 color = scene * transmittance + waterLight * (1.0 - transmittance);

                // shafts of light from the surface
                float angle = atan2(dir.x, dir.z);
                float rays = pow(saturate(sin(angle * 23.0 + t * 0.35) * 0.5 + 0.5), 6.0) * 0.6 +
                             pow(saturate(sin(angle * 37.0 - t * 0.27 + 1.3) * 0.5 + 0.5), 8.0) * 0.4;
                rays *= smoothstep(-0.1, 0.7, dir.y) * (1.0 - dot(transmittance, 1.0 / 3.0)) * exp(-cameraDepth * 0.03);
                color += normalize(_PurrWaterScattering.rgb + 0.05) * sun.color * rays * 0.15 * _PurrUnderwaterParams.z;

                // darker towards the edges; the eye adapted to the dimmer light
                float2 centred = uv - 0.5;
                color *= (1.0 - dot(centred, centred) * 0.9 * _PurrUnderwaterParams2.x) * _PurrUnderwaterParams3.x;

                return half4(lerp(original, color, intensity) * lineMask, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
