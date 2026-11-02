// PURR Water Decal: the material of a PURR Water Decal (HDRP's Water Decal Shader Graph, the simple case). Its pass
// "WaterDecal" is rendered once into PURR's water decal atlas over the decal's rectangle (u along the decal's X, v along
// its Z): R the deformation (signed: crests and troughs; x the decal's amplitude), G the surface foam, B the deep foam
// (x the decal's dimmers). Mode Texture: a map holding those channels (a half-float map keeps negative heights); Mode
// Circle: a round swell with a foam ring (the decal's default). _AffectDeformation / _AffectFoam: HDRP's names.
Shader "PURR/Water Decal"
{
    Properties
    {
        [Enum(Texture, 0, Circle, 1)] _Mode("Mode", Float) = 0
        _DeformationMap("Map (R: height, G: surface foam, B: deep foam)", 2D) = "black" {}
        _Deformation("Deformation Multiplier", Float) = 1
        _SurfaceFoam("Surface Foam Multiplier", Float) = 1
        _DeepFoam("Deep Foam Multiplier", Float) = 1
        _CircleFoamRing("Circle: Foam Ring Radius", Range(0, 1)) = 0.8
        [ToggleUI] _AffectDeformation("Affect Deformation", Float) = 1
        [ToggleUI] _AffectFoam("Affect Foam", Float) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "PreviewType" = "Plane" }

        Pass
        {
            Name "WaterDecal"
            Tags { "LightMode" = "PurrWaterDecal" }
            Cull Off ZWrite Off ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_DeformationMap);
            SAMPLER(sampler_DeformationMap);

            CBUFFER_START(UnityPerMaterial)
            float4 _DeformationMap_ST;
            float _Mode;
            float _Deformation;
            float _SurfaceFoam;
            float _DeepFoam;
            float _CircleFoamRing;
            float _AffectDeformation;
            float _AffectFoam;
            CBUFFER_END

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

            float4 Frag(Varyings input) : SV_Target
            {
                float3 value;
                if (_Mode > 0.5)
                {
                    // a round swell, smooth to its edge, foam on a ring and less towards the centre
                    float r = length(input.uv * 2.0 - 1.0);
                    float height = r < 1.0 ? 0.5 + 0.5 * cos(PI * r) : 0.0;
                    float ring = exp(-pow((r - _CircleFoamRing) / 0.08, 2.0)) * saturate((1.0 - r) * 10.0);
                    value = float3(height, ring, ring * 0.5);
                }
                else
                {
                    value = SAMPLE_TEXTURE2D_LOD(_DeformationMap, sampler_DeformationMap, input.uv * _DeformationMap_ST.xy + _DeformationMap_ST.zw, 0).rgb;
                }
                value *= float3(_Deformation * _AffectDeformation, _SurfaceFoam * _AffectFoam, _DeepFoam * _AffectFoam);
                return float4(value, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
