// PURR shadow cache (Runtime/PURR/Shadows/PurrShadowCache.cs): clears one slice of a cached additional light shadow atlas
// (the viewport) to the far plane before it is drawn again - the rest of the atlas keeps the maps of earlier frames. HDRP's
// ShadowClear.
Shader "Hidden/PURR/ShadowSliceClear"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "PurrShadowSliceClear"
            ZTest Always
            ZWrite On
            Cull Off
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

            float4 Vert(uint vertexID : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(vertexID, UNITY_RAW_FAR_CLIP_VALUE);
            }

            void Frag() { }
            ENDHLSL
        }
    }
    Fallback Off
}
