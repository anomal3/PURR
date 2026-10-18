// PURR Subsurface Scattering (Runtime/PURR/Subsurface/PurrSubsurfaceScatteringPass.cs): the scattered colour of the SSS
// materials' pixels (PurrSubsurfaceScattering.compute) written into the camera colour; the other pixels stay.
Shader "Hidden/PURR/SubsurfaceComposite"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "PURR Subsurface Composite"
            ZTest Always ZWrite Off Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            Texture2D<float4> _PurrSssIrradiance;
            Texture2D<float4> _PurrSssOutput;
            float _PurrSssDebug; // 1: the irradiance (PurrSubsurfaceScatteringPass.debugView)

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                uint2 pixel = (uint2)input.positionCS.xy;
                float3 irradiance = _PurrSssIrradiance[pixel].rgb;
                if (!(irradiance.b > 0.0))
                    discard;
                if (_PurrSssDebug > 0.5)
                    return float4(irradiance, 1.0);
                return float4(_PurrSssOutput[pixel].rgb, 1.0);
            }
            ENDHLSL
        }
    }
}
