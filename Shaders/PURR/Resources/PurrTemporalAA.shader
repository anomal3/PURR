// PURR TAA (Runtime/PURR/PostProcess/PurrTemporalAA.cs): HDRP's temporal antialiasing on URP, ShaderLibrary/PURR/
// PurrTemporalAA.hlsl. Writes the result, the next history and (speed rejection) the motion length in one pass.
Shader "Hidden/PURR/TemporalAA"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Blend Off Cull Off

        Pass
        {
            Name "PURR TAA"

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local_fragment _ PURR_TAA_BILINEAR_HISTORY
            #pragma multi_compile_local_fragment _ PURR_TAA_ANTI_RINGING
            #pragma multi_compile_local_fragment _ PURR_TAA_SPEED_REJECTION
            #pragma multi_compile_local_fragment _ PURR_TAA_HISTORY_CONTRAST

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrTemporalAA.hlsl"

            PurrTaaOutput Frag(Varyings input)
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                return PurrTemporalAA(input.texcoord, int2(input.positionCS.xy));
            }
            ENDHLSL
        }
    }
    Fallback Off
}
