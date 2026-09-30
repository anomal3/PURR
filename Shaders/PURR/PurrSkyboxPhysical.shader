// PURR/Skybox Physical: a physically based sky (HDRP's Physically Based Sky, UE's Sky Atmosphere) - the sun's light
// scattered by an Earth-like atmosphere (Rayleigh, Mie - HDRP's default aerosols, optical depth 0.012 -, ozone), integrated along the view ray per pixel: single scattering
// with the sun's transmittance from Schüler's Chapman function approximation (GPU Pro 3) and an isotropic multiple
// scattering term, the ground below the horizon lit by the sun, the sun's disk (not in PURR Sky's capture: the directional
// light lights the scene, PURR GI and reflections see the sky without it). Physical units: the sun's illuminance at the
// top of the atmosphere is the sun light's (lux, its colour and temperature: _PurrSkySun*, set by PurrSky), pre-exposed
// by PURR's exposure while a camera renders. Attenuate Sun Light: directional lights reach the scene through this
// atmosphere (PurrSky.SunTransmittance: URP's light constants, PURR GI, PURR Reflections), as HDRP's.
Shader "PURR/Skybox Physical"
{
    Properties
    {
        _Intensity("Intensity", Float) = 1
        _SunColorWeight("Sun Colour Weight", Range(0, 1)) = 1
        _RayleighScattering("Rayleigh Scattering (1/Mm)", Vector) = (5.802, 13.558, 33.1, 0)
        _RayleighHeight("Rayleigh Scale Height (m)", Float) = 8000
        _MieScattering("Mie Scattering (1/Mm)", Float) = 9
        _MieAbsorption("Mie Absorption (1/Mm)", Float) = 1
        _MieHeight("Mie Scale Height (m)", Float) = 1200
        _MieAnisotropy("Mie Anisotropy", Range(0, 0.99)) = 0.8
        _OzoneAbsorption("Ozone Absorption (1/Mm)", Vector) = (0.65, 1.881, 0.085, 0)
        _MultipleScattering("Multiple Scattering", Range(0, 4)) = 1
        _GroundAlbedo("Ground Albedo", Color) = (0.35, 0.3, 0.25, 1)
        _Altitude("Camera Altitude (m)", Float) = 50
        [Toggle] _SunDisk("Sun Disk", Float) = 1
        _SunAngularRadius("Sun Angular Radius (deg)", Float) = 0.2665
        [Toggle] _AttenuateSun("Attenuate Sun Light", Float) = 1
    }

    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrExposure.hlsl"

            #define PURR_RG 6360000.0
            #define PURR_RT 6460000.0
            #define PURR_SKY_STEPS 24

            CBUFFER_START(UnityPerMaterial)
            float _Intensity;
            float _SunColorWeight;
            float4 _RayleighScattering;
            float _RayleighHeight;
            float _MieScattering;
            float _MieAbsorption;
            float _MieHeight;
            float _MieAnisotropy;
            float4 _OzoneAbsorption;
            float _MultipleScattering;
            float4 _GroundAlbedo;
            float _Altitude;
            float _SunDisk;
            float _SunAngularRadius;
            float _AttenuateSun;
            CBUFFER_END

            float4 _PurrSkySun;       // xyz: towards the sun, w: 1 = set (PurrSky)
            float4 _PurrSkySunColor;  // rgb: the sun's illuminance (lux) x its colour
            float _PurrSkyCapture;    // 1 while PurrSky renders its cubemap (no sun disk)

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 direction : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.direction = input.positionOS.xyz;
                return output;
            }

            // (near, far) distances of a ray from o along d to a sphere of radius R around the planet's centre; far < 0: none
            float2 RaySphere(float3 o, float3 d, float R)
            {
                float b = dot(o, d);
                float c = dot(o, o) - R * R;
                float disc = b * b - c;
                if (disc < 0.0)
                    return float2(-1.0, -1.0);
                float s = sqrt(disc);
                return float2(-b - s, -b + s);
            }

            // Schüler's approximation of the Chapman function: optical depth in scale heights of an exponential layer along a ray
            // from altitude h (scale heights) at zenith cosine coschi to space; X = the planet's radius in scale heights
            float ChapmanDepth(float X, float h, float coschi)
            {
                float c = sqrt(X + h);
                if (coschi >= 0.0)
                    return c / (c * coschi + 1.0) * exp(-h);
                float x0 = sqrt(1.0 - coschi * coschi) * (X + h);
                float c0 = sqrt(x0);
                return 2.0 * c0 * exp(X - x0) - c / (1.0 - c * coschi) * exp(-h);
            }

            // the sun's transmittance from a point at radius r (sun at zenith cosine mu there)
            float3 SunTransmittance(float r, float mu)
            {
                float h = max(r - PURR_RG, 0.0);
                float sinZ2 = saturate(1.0 - mu * mu);
                if (mu < 0.0 && r * r * sinZ2 < PURR_RG * PURR_RG)
                    return 0.0; // the planet is in the way
                float3 betaR = _RayleighScattering.rgb * 1e-6;
                float betaM = (_MieScattering + _MieAbsorption) * 1e-6;
                float3 tau = betaR * _RayleighHeight * ChapmanDepth(PURR_RG / _RayleighHeight, h / _RayleighHeight, mu)
                           + betaM * _MieHeight * ChapmanDepth(PURR_RG / _MieHeight, h / _MieHeight, mu)
                           + _OzoneAbsorption.rgb * 1e-6 * 15000.0 * rsqrt(mu * mu + 0.01); // the ozone layer's column, slanted
                return exp(-tau);
            }

            float RayleighPhase(float c) { return 3.0 / (16.0 * PI) * (1.0 + c * c); }

            float MiePhase(float c, float g) // Cornette-Shanks
            {
                float g2 = g * g;
                return 3.0 / (8.0 * PI) * (1.0 - g2) * (1.0 + c * c) / ((2.0 + g2) * pow(max(1.0 + g2 - 2.0 * g * c, 1e-4), 1.5));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 d = normalize(input.direction);
                float3 sun = _PurrSkySun.w > 0.5 ? normalize(_PurrSkySun.xyz) : float3(0.0, 1.0, 0.0);
                // the sun at the top of the atmosphere: the light's illuminance x its colour (HDRP), or white (Sun Colour
                // Weight 0: a sun tinted for the ground by hand, the atmosphere not attenuating it)
                float3 sunE = lerp(dot(_PurrSkySunColor.rgb, float3(0.2126, 0.7152, 0.0722)).xxx, _PurrSkySunColor.rgb, _SunColorWeight);

                float3 o = float3(0.0, PURR_RG + max(_Altitude, 1.0), 0.0);
                float2 top = RaySphere(o, d, PURR_RT);
                float2 ground = RaySphere(o, d, PURR_RG);
                bool hitsGround = ground.x > 0.0;
                float tMax = hitsGround ? ground.x : top.y;

                float cosTheta = dot(d, sun);
                float phaseR = RayleighPhase(cosTheta);
                float phaseM = MiePhase(cosTheta, _MieAnisotropy);
                float3 betaR = _RayleighScattering.rgb * 1e-6;
                float betaMs = _MieScattering * 1e-6, betaMe = (_MieScattering + _MieAbsorption) * 1e-6;
                float3 betaO = _OzoneAbsorption.rgb * 1e-6;

                float3 radiance = 0.0, transmittance = 1.0;
                float tPrev = 0.0;
                [loop]
                for (int i = 0; i < PURR_SKY_STEPS; ++i)
                {
                    // samples denser near the camera (the haze towards the horizon)
                    float u = (i + 1.0) / PURR_SKY_STEPS;
                    float t = tMax * u * u;
                    float dt = t - tPrev;
                    float3 p = o + d * (0.5 * (t + tPrev));
                    tPrev = t;
                    float r = length(p);
                    float h = r - PURR_RG;
                    float dR = exp(-h / _RayleighHeight), dM = exp(-h / _MieHeight);
                    float dO = max(0.0, 1.0 - abs(h - 25000.0) / 15000.0);
                    float3 scatterR = betaR * dR;
                    float scatterM = betaMs * dM;
                    float3 extinction = scatterR + betaMe * dM + betaO * dO;
                    float mu = dot(p / r, sun);
                    float3 sunT = SunTransmittance(r, mu);
                    // single scattering, and the light scattered more than once as an isotropic term (the sky's own light
                    // at the point, ~ a fifth of the sun's where it is up)
                    float3 source = sunT * (scatterR * phaseR + scatterM * phaseM)
                                  + (scatterR + scatterM) * (_MultipleScattering * 0.2 / (4.0 * PI)) * SunTransmittance(PURR_RG, mu) * saturate(mu * 2.0 + 0.3);
                    float3 stepT = exp(-extinction * dt);
                    radiance += transmittance * source * (1.0 - stepT) / max(extinction, 1e-12);
                    transmittance *= stepT;
                }
                radiance *= sunE;

                if (hitsGround)
                {
                    // the ground: Lambert in the sun (the sky's light on it left out)
                    float3 pg = o + d * ground.x;
                    float mug = dot(normalize(pg), sun);
                    radiance += transmittance * _GroundAlbedo.rgb / PI * sunE * SunTransmittance(PURR_RG, mug) * saturate(mug);
                }
                else if (_SunDisk > 0.5 && _PurrSkyCapture < 0.5)
                {
                    // the sun's disk (limb darkened), its illuminance through the atmosphere
                    float rad = radians(_SunAngularRadius);
                    float cosR = cos(rad);
                    if (cosTheta > cosR)
                    {
                        float x = saturate((1.0 - cosTheta) / (1.0 - cosR));
                        float limb = 1.0 - 0.6 * (1.0 - sqrt(1.0 - x));
                        radiance += transmittance * sunE / (PI * rad * rad) * limb;
                    }
                }
                radiance *= _Intensity * PurrExposure();
                return half4(min(radiance, 65000.0), 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
