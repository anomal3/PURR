// PURR Sun Shadows (Runtime/PURR/Shadows/PurrSunShadow.cs): the main light's shadow per pixel into URP's screen-space
// shadow texture - URP's cascades (URP's own filter), the sun shadow provider's (VGeo's clipmap: its alone where it has a
// page, or the darker of both) and PURR Contact Shadows (HDRP's contact shadows: a ray towards the light marched through the
// depth buffer). Positions come from the camera depth; the provider's normal offset uses the geometry's normal rebuilt from
// the depth buffer (the neighbour with the smaller depth step per axis), turned towards the light as HDRP does.
Shader "Hidden/PURR/SunShadows"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        HLSLINCLUDE

        // Keep the compiler quiet about Shadows.hlsl (as URP's ScreenSpaceShadows.shader)
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ImageBasedLighting.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Random.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
        #ifdef PURR_SUN_PROVIDER
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrSunShadow.hlsl"
        #endif

        float4 _PurrSunShadowParams;      // x: frame index of the filters' noise (0 without TAA), y: debug mode
        float4 _PurrContactShadowParams0; // x: length (m), y: distance scale factor, z: fade end (m), w: 1 / fade range
        float4 _PurrContactShadowParams1; // x: min distance (m), y: fade-in end (m), z: ray bias, w: thickness
        float4 _PurrContactShadowParams2; // x: samples, y: opacity
        TEXTURE2D(_PurrRtShadowTexture);    // PURR Ray-Traced Shadows (PurrRtShadowsPass): visibility (x)
        float _PurrRtShadowMode;            // 0: none, 1: it replaces the shadow maps, 2: the darker of both
        TEXTURE2D(_PurrCloudShadowTexture); // PURR Volumetric Clouds' shadow (PurrCloudShadowPass)
        SAMPLER(sampler_PurrCloudShadowTexture);
        float4 _PurrCloudShadowOrigin;    // xyz: the shadow's centre, w: 1 / its size (m)
        float4 _PurrCloudShadowRight;     // xyz: the light's right axis, w: 1 = the clouds shadow this camera
        float4 _PurrCloudShadowUp;        // xyz: the light's up axis

        // PURR Volumetric Clouds' shadow at a world position, fading out at the edge of its square
        float PurrCloudShadow(float3 positionWS)
        {
            if (_PurrCloudShadowRight.w <= 0.0)
                return 1.0;
            float3 d = positionWS - _PurrCloudShadowOrigin.xyz;
            float2 uv = float2(dot(d, _PurrCloudShadowRight.xyz), dot(d, _PurrCloudShadowUp.xyz)) * _PurrCloudShadowOrigin.w + 0.5;
            float edge = saturate(min(min(uv.x, uv.y), min(1.0 - uv.x, 1.0 - uv.y)) * 10.0);
            float shadow = SAMPLE_TEXTURE2D_LOD(_PurrCloudShadowTexture, sampler_PurrCloudShadowTexture, saturate(uv), 0).r;
            return lerp(1.0, shadow, edge);
        }

        // absolute world position of screen uv at a depth buffer value
        float3 PurrPositionWS(float2 uv, float deviceDepth)
        {
        #if !UNITY_REVERSED_Z
            deviceDepth = deviceDepth * 2.0 - 1.0;
        #endif
            return ComputeWorldSpacePosition(uv, deviceDepth, UNITY_MATRIX_I_VP);
        }

        // screen uv and depth buffer value of an absolute world position (the inverse of PurrPositionWS)
        float3 PurrScreenPosition(float3 positionWS)
        {
            float3 ndc = ComputeNormalizedDeviceCoordinatesWithZ(positionWS, UNITY_MATRIX_VP);
        #if !UNITY_REVERSED_Z
            ndc.z = ndc.z * 0.5 + 0.5;
        #endif
            return ndc;
        }

        float PurrLoadDepth(int2 pixel)
        {
            return LoadSceneDepth((uint2)clamp(pixel, 0, (int2)_ScreenSize.xy - 1));
        }

        // the geometry's normal from the depth buffer: per axis the neighbour with the smaller depth step (not across an
        // edge), facing the camera; duv = uv per pixel (signed)
        float3 PurrDepthNormal(int2 pixel, float2 uv, float2 duv, float depth, float3 P)
        {
            float dl = PurrLoadDepth(pixel + int2(-1, 0));
            float dr = PurrLoadDepth(pixel + int2(1, 0));
            float du = PurrLoadDepth(pixel + int2(0, -1));
            float dd = PurrLoadDepth(pixel + int2(0, 1));
            float3 dx = abs(dr - depth) < abs(dl - depth) ? PurrPositionWS(uv + float2(duv.x, 0.0), dr) - P : P - PurrPositionWS(uv - float2(duv.x, 0.0), dl);
            float3 dy = abs(dd - depth) < abs(du - depth) ? PurrPositionWS(uv + float2(0.0, duv.y), dd) - P : P - PurrPositionWS(uv - float2(0.0, duv.y), du);
            float3 toCamera = _WorldSpaceCameraPos - P;
            float3 n = cross(dy, dx);
            float len = length(n);
            if (!(len > 1e-12))
                return normalize(toCamera);
            n /= len;
            return dot(n, toCamera) < 0.0 ? -n : n;
        }

        // PURR Contact Shadows: HDRP's ScreenSpaceShadowRayCast (ContactShadows.compute) on URP's depth texture, full
        // resolution, towards a light (L: direction, normalised); the occlusion x the fades (0: lit)
        float PurrContactRay(float3 positionWS, float linearDepth, float2 pixel, float3 L)
        {
            float fadeEnd = _PurrContactShadowParams0.z;
            if (linearDepth < _PurrContactShadowParams1.x || linearDepth - fadeEnd > 1.0)
                return 0.0;
            float rayLength = _PurrContactShadowParams0.x * max(0.5, linearDepth * _PurrContactShadowParams0.y);
            float3 rayStartWS = positionWS - (positionWS - _WorldSpaceCameraPos) * _PurrContactShadowParams1.z;
            float3 start = PurrScreenPosition(rayStartWS);
            float3 end = PurrScreenPosition(rayStartWS + L * rayLength);
            // the depth threshold from a ray along the view axis: less dependent on the ray's slope (HDRP)
            float3 ortho = PurrScreenPosition(rayStartWS - GetViewForwardDir() * rayLength);
            float3 dir = end - start;

            int samples = (int)_PurrContactShadowParams2.x;
            float stepT = 1.0 / (float)samples;
            float compareThreshold = abs(ortho.z - start.z) * _PurrContactShadowParams1.w * max(0.07, stepT);
            float dither = InterleavedGradientNoise(pixel, (int)_PurrSunShadowParams.x) - 0.5;
            float t = stepT * dither + stepT;
            float occluded = 0.0;
            [loop]
            for (int i = 0; i < samples; ++i)
            {
                float3 s = start + t * dir;
                if (any(s.xy < 0.0) || any(s.xy > 1.0))
                    break;
                float depthDiff = SampleSceneDepth(s.xy) - s.z;
            #if !UNITY_REVERSED_Z
                depthDiff = -depthDiff;
                bool inFront = s.z < 1.0;
            #else
                bool inFront = s.z > 0.0;
            #endif
                if (depthDiff > 0.0 && abs(compareThreshold - depthDiff) < compareThreshold && inFront)
                {
                    occluded = 1.0;
                    break;
                }
                t += stepT;
            }
            // off-screen masking, fade in and out
            float2 vignette = max(6.0 * abs((start.xy + dir.xy * t) * 2.0 - 1.0) - 5.0, 0.0);
            float fade = occluded * saturate(1.0 - dot(vignette, vignette));
            fade *= saturate((linearDepth - _PurrContactShadowParams1.x) * rcp(_PurrContactShadowParams1.y));
            fade *= saturate((fadeEnd - linearDepth) * _PurrContactShadowParams0.w);
            return fade;
        }

        // the main light's contact shadow: 1 - opacity x fade where the ray hits
        float PurrContactShadow(float3 positionWS, float linearDepth, float2 pixel)
        {
            return 1.0 - PurrContactRay(positionWS, linearDepth, pixel, _MainLightPosition.xyz) * _PurrContactShadowParams2.y;
        }

        // PURR Contact Shadows of point and spot lights (PurrLightContactShadowsPass, HDRP's DeferredContactShadow punctual
        // loop): per opted-in light in range a ray towards its position; x: the occluded lights' bits (slot i: 2^i, an
        // integer in a float - up to 24 lights), y: the largest fade (HDRP's PackContactShadowData)
        float4 _PurrContactLights[24]; // xyz: absolute position, w: range^2
        float _PurrContactLightCount;

        float2 LightContactFragment(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            int2 pixel = (int2)input.positionCS.xy;
            float depth = LoadSceneDepth((uint2)pixel);
            if (depth == UNITY_RAW_FAR_CLIP_VALUE)
                return 0.0;
            float3 P = PurrPositionWS(input.texcoord.xy, depth);
            float linearDepth = LinearEyeDepth(depth, _ZBufferParams);
            float mask = 0.0;
            float fade = 0.0;
            int count = (int)_PurrContactLightCount;
            [loop]
            for (int i = 0; i < count; ++i)
            {
                float3 toLight = _PurrContactLights[i].xyz - P;
                float d2 = dot(toLight, toLight);
                if (d2 < _PurrContactLights[i].w && d2 > 1e-8)
                {
                    float f = PurrContactRay(P, linearDepth, input.positionCS.xy, toLight * rsqrt(d2));
                    if (f > 0.0)
                    {
                        mask += exp2((float)i);
                        fade = max(fade, f);
                    }
                }
            }
            return float2(mask, fade);
        }

        half4 Fragment(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

            int2 pixel = (int2)input.positionCS.xy;
            float2 uv = input.texcoord.xy;
            float2 duv = float2(ddx(uv.x), ddy(uv.y));
            float depth = LoadSceneDepth((uint2)pixel);
            if (depth == UNITY_RAW_FAR_CLIP_VALUE)
                return 1.0;
            float3 P = PurrPositionWS(uv, depth);

            // only what the result needs (Nsight: this pass is register-bound, every lookup it skips is time): ray-traced
            // shadows that replace the shadow maps skip them all, the provider's shadow where it replaces skips URP's cascades
            bool debugProvider = _PurrSunShadowParams.y > 0.5 && _PurrSunShadowParams.y < 1.5;
            bool rtReplaces = _PurrRtShadowMode > 0.5 && _PurrRtShadowMode < 1.5 && !debugProvider;
            half visibility = 1.0;
            if (!rtReplaces)
            {
                bool cascades = true;
                bool providerHit = false;
                float providerVisibility = 1.0;
        #ifdef PURR_SUN_PROVIDER
                float3 N = PurrDepthNormal(pixel, uv, duv, depth, P);
                float3 L = _MainLightPosition.xyz;
                N *= FastSign(dot(N, L)); // HDRP: the bias side of back faces is the light's
                float noise = InterleavedGradientNoise(input.positionCS.xy, (int)_PurrSunShadowParams.x);
                if (_PurrSunShadowParams.y > 1.5)
                    N = 0.0; // debugging (debugMode 2): no normal offset
                providerHit = PurrSunProviderShadow(P, N, noise, providerVisibility);
                if (providerHit)
                {
                    providerVisibility = LerpWhiteTo(providerVisibility, GetMainLightShadowParams().x); // the light's shadow strength
                    cascades = !PurrSunProviderReplaces();
                }
                if (debugProvider) // debugging (PurrSunShadow.debugMode 1): 0.5 = no provider page, else its visibility x 0.4
                    return providerHit ? providerVisibility * 0.4 : 0.5;
        #endif
                // URP's cascades
                visibility = providerHit ? providerVisibility : 1.0;
                if (cascades)
                    visibility = min(visibility, MainLightRealtimeShadow(TransformWorldToShadowCoord(P)));
                // the fade at the shadow distance here (URP's lighting does it for the cascades; the screen-space path reads
                // this as it is)
                visibility = lerp(visibility, 1.0, GetMainLightShadowFade(P));
            }
            // the ray-traced shadow (any distance), contact shadows and the clouds' shadow, which reach farther
            if (_PurrRtShadowMode > 0.5)
            {
                half rt = LOAD_TEXTURE2D(_PurrRtShadowTexture, pixel).x;
                visibility = rtReplaces ? rt : min(visibility, rt);
            }
        #ifdef PURR_CONTACT_SHADOWS
            visibility = min(visibility, PurrContactShadow(P, LinearEyeDepth(depth, _ZBufferParams), input.positionCS.xy));
        #endif
            return visibility * PurrCloudShadow(P);
        }

        ENDHLSL

        Pass
        {
            Name "PURR Sun Shadows"
            ZTest Always
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma multi_compile _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_local_fragment _ PURR_SUN_PROVIDER
            #pragma multi_compile_local_fragment _ PURR_CONTACT_SHADOWS

            #pragma vertex   Vert
            #pragma fragment Fragment
            ENDHLSL
        }

        Pass
        {
            Name "PURR Light Contact Shadows"
            ZTest Always
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex   Vert
            #pragma fragment LightContactFragment
            ENDHLSL
        }
    }
}
