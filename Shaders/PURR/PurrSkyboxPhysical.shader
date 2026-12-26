// PURR/Skybox Physical: a physically based sky (HDRP's Physically Based Sky, UE's Sky Atmosphere) - the sun's light
// scattered by an Earth-like atmosphere (Rayleigh, Mie - HDRP's default aerosols, optical depth 0.012 -, ozone), integrated
// along the view ray: single scattering with the sun's transmittance from Schüler's Chapman function approximation (GPU
// Pro 3) and multiple scattering in closed form (ShaderLibrary/PURR/PurrSkyAtmosphere.hlsl), from a small table that PurrSky
// makes when the sky changes (per pixel without it: 24 steps, 2.5 ms of a 1440p sky in the editor), the ground below the
// horizon lit by the sun and the sky, the sun's disk (not in PURR Sky's capture: the directional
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

            // the scattering table of the lighting settings' skybox (PurrSky; w of the sun: 1 = there is one) and what it was
            // made for: another material's sky (a camera's Skybox, a preview), or no compute shaders: marched per pixel
            TEXTURE2D_ARRAY(_PurrSkyTable);
            SAMPLER(sampler_PurrSkyTable);
            float4 _PurrSkyTableSun;
            float4 _PurrSkyTableRayleigh; // xyz: _RayleighScattering, w: _RayleighHeight
            float4 _PurrSkyTableMie;      // x: _MieScattering, y: _MieAbsorption, z: _MieHeight, w: _Altitude
            float4 _PurrSkyTableOzone;    // xyz: _OzoneAbsorption
            float4 _PurrSkyTableGround;   // rgb: _GroundAlbedo

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrSkyAtmosphere.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 direction : TEXCOORD0;
                nointerpolation float table : TEXCOORD1; // 1: the table is this sky's
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.direction = input.positionOS.xyz;
                output.table = _PurrSkyTableSun.w > 0.5
                    && all(_PurrSkyTableSun.xyz == _PurrSkySun.xyz)
                    && all(_PurrSkyTableRayleigh == float4(_RayleighScattering.xyz, _RayleighHeight))
                    && all(_PurrSkyTableMie == float4(_MieScattering, _MieAbsorption, _MieHeight, _Altitude))
                    && all(_PurrSkyTableOzone.xyz == _OzoneAbsorption.xyz)
                    && all(abs(_PurrSkyTableGround.rgb - _GroundAlbedo.rgb) < 1e-4) ? 1.0 : 0.0;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 d = normalize(input.direction);
                float3 sun = _PurrSkySun.w > 0.5 ? normalize(_PurrSkySun.xyz) : float3(0.0, 1.0, 0.0);
                // the sun at the top of the atmosphere: the light's illuminance x its colour (HDRP), or white (Sun Colour
                // Weight 0: a sun tinted for the ground by hand, the atmosphere not attenuating it)
                float3 sunE = lerp(dot(_PurrSkySunColor.rgb, float3(0.2126, 0.7152, 0.0722)).xxx, _PurrSkySunColor.rgb, _SunColorWeight);

                float r0 = PurrSkyCameraRadius();
                float horizon = PurrSkyHorizon(r0);
                bool ground = d.y < horizon;
                PurrSkyScattering s;
                [branch]
                if (input.table > 0.5)
                {
                    float2 uv = PurrSkyTableUV(d, sun, horizon, ground);
                    float slice = ground ? 3.0 : 0.0;
                    float4 a = SAMPLE_TEXTURE2D_ARRAY_LOD(_PurrSkyTable, sampler_PurrSkyTable, uv, slice, 0.0);
                    float4 b = SAMPLE_TEXTURE2D_ARRAY_LOD(_PurrSkyTable, sampler_PurrSkyTable, uv, slice + 1.0, 0.0);
                    float4 c = SAMPLE_TEXTURE2D_ARRAY_LOD(_PurrSkyTable, sampler_PurrSkyTable, uv, slice + 2.0, 0.0);
                    s.rayleigh = a.rgb;
                    s.mie = b.rgb;
                    s.multiple = c.rgb;
                    s.transmittance = float3(a.a, b.a, c.a);
                }
                else
                    s = PurrSkyMarch(d, sun, ground);

                float cosTheta = dot(d, sun);
                float3 radiance = s.rayleigh * PurrRayleighPhase(cosTheta) + s.mie * PurrMiePhase(cosTheta, _MieAnisotropy)
                                + s.multiple * _MultipleScattering;
                if (ground)
                {
                    // the ground: Lambert in the sun's and the sky's light
                    float3 pg = float3(0.0, r0, 0.0) + d * PurrSkyGroundDistance(r0, d.y);
                    float mug = dot(normalize(pg), sun);
                    radiance += s.transmittance * _GroundAlbedo.rgb / PI * PurrGroundIrradiance(mug, PurrSunTransmittance(PURR_RG, mug));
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
                        radiance += s.transmittance / (PI * rad * rad) * limb;
                    }
                }
                radiance *= sunE * _Intensity * PurrExposure();
                return half4(min(radiance, 65000.0), 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
