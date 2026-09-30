// PURR/Skybox HDRI: an HDRI cubemap in physical units (nits = the cubemap's value x Intensity), pre-exposed by PURR's
// exposure while a camera renders (PurrExposure.hlsl); the ambient probe and reflection probes get it unexposed, as the
// lighting they hold. HDRP's HDRI Sky: its Multiplier (x the HDRI) is Intensity here, its Rotation is Rotation.
Shader "PURR/Skybox HDRI"
{
    Properties
    {
        [NoScaleOffset] _Cubemap("HDRI", Cube) = "grey" {}
        _Intensity("Intensity (nits per unit)", Float) = 1
        _Rotation("Rotation", Range(0, 360)) = 0
        _Tint("Tint", Color) = (1, 1, 1, 1)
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

            TEXTURECUBE(_Cubemap);
            SAMPLER(sampler_Cubemap);
            float4 _Cubemap_HDR;
            float _Intensity;
            float _Rotation;
            float4 _Tint;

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
                float s, c;
                sincos(radians(_Rotation), s, c);
                float3 d = input.positionOS.xyz;
                output.direction = float3(c * d.x + s * d.z, d.y, -s * d.x + c * d.z);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                // the mip of the pixel's footprint: PURR Sky's capture (128 per face from a 2K HDRI) and far-off pixels
                // do not alias
                float3 radiance = SAMPLE_TEXTURECUBE(_Cubemap, sampler_Cubemap, normalize(input.direction)).rgb;
                radiance *= _Tint.rgb * _Intensity * PurrExposure();
                return half4(min(radiance, 65000.0), 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
