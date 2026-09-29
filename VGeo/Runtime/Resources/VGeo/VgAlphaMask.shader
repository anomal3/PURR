// PHRR P2: the alpha of a material's alpha-test texture at the alpha mask size (VgWorld.PageAlpha.cs).
// One full-screen triangle into a temporary R8 target; the source's mip at the ratio of the sizes is
// the box-filtered alpha. The world reads it back once and builds the mask's mips on the CPU.
Shader "Hidden/VGeo/AlphaMask"
{
    SubShader
    {
        Pass
        {
            ZTest Always ZWrite Off Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

            Texture2D _VgMaskSource;
            SamplerState sampler_VgMaskSource;
            float _VgMaskLod;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(uint id : SV_VertexID)
            {
                Varyings o;
                float2 p = float2((id << 1) & 2, id & 2);
                o.positionCS = float4(p * 2.0 - 1.0, 0.5, 1.0);
                o.uv = p;
            #if UNITY_UV_STARTS_AT_TOP
                o.uv.y = 1.0 - o.uv.y;
            #endif
                return o;
            }

            float Frag(Varyings i) : SV_Target
            {
                return _VgMaskSource.SampleLevel(sampler_VgMaskSource, i.uv, _VgMaskLod).a;
            }
            ENDHLSL
        }
    }
    FallBack Off
}
