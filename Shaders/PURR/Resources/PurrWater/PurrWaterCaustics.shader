// PURR Water: HDRP's caustics (Water/Shaders/WaterCaustics.shader) - a grid over one patch of the caustics band, each
// vertex refracted by the band's normal down to a virtual plane; the ratio of a triangle's area before and after is the
// light's concentration. Drawn procedurally (no index buffer: the vertex id gives the quad and its corner).
Shader "Hidden/PURR/WaterCaustics"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "Caustics"
            Cull Off ZTest Always ZWrite Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma exclude_renderers gles gles3
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/NormalSurfaceGradient.hlsl"

            #define GRID_SCALE_FACTOR 1.1
            #define WATER_INV_IOR (1.0 / 1.3333)

            TEXTURE2D_ARRAY(_PurrWaterAdditional);
            SAMPLER(s_linear_repeat_sampler);
            int _PurrCausticsResolution;     // quads per side
            float _PurrCausticsPlane;        // virtual plane distance (m)
            float _PurrCausticsRegionSize;   // the band's patch size (m)
            float _PurrCausticsMip;          // normals mip
            int _PurrCausticsBand;

            struct Varyings
            {
                float4 positionCS : SV_Position;
                float3 originalPos : TEXCOORD0;
                float3 refractedPos : TEXCOORD1;
            };

            bool IntersectPlane(float3 origin, float3 dir, float3 pos, float3 normal, out float t)
            {
                float denom = dot(normal, dir);
                t = -1.0;
                if (abs(denom) > 1e-6)
                {
                    t = dot(pos - origin, normal) / denom;
                    return t >= 0.0;
                }
                return false;
            }

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                // two triangles per quad: corners (0,0) (0,1) (1,0) / (1,0) (0,1) (1,1)
                uint quad = vertexID / 6;
                uint corner = vertexID % 6;
                uint2 offset = uint2(corner == 2 || corner == 3 || corner == 5 ? 1 : 0, corner == 1 || corner == 4 || corner == 5 ? 1 : 0);
                uint2 cell = uint2(quad % (uint)_PurrCausticsResolution, quad / (uint)_PurrCausticsResolution) + offset;
                float2 vertexPos = cell / (float)_PurrCausticsResolution;

                float gridSize = _PurrCausticsRegionSize * GRID_SCALE_FACTOR;
                float3 gridPositionWS = float3(vertexPos.x * gridSize, 0, vertexPos.y * gridSize) - float3(gridSize * 0.5, 0, gridSize * 0.5);

                // the band's normal at the vertex
                float2 uv = gridPositionWS.xz / _PurrCausticsRegionSize;
                float4 data = SAMPLE_TEXTURE2D_ARRAY_LOD(_PurrWaterAdditional, s_linear_repeat_sampler, uv, _PurrCausticsBand, _PurrCausticsMip);
                float3 normal = SurfaceGradientResolveNormal(float3(0, 1, 0), float3(data.x, 0, data.y));

                float3 incident = float3(0, -1, 0);
                float3 refracted = refract(incident, normal, WATER_INV_IOR);
                float3 planePos = float3(0, -_PurrCausticsPlane, 0);
                float t, tRef;
                IntersectPlane(gridPositionWS, refracted, planePos, float3(0, 1, 0), t);
                IntersectPlane(gridPositionWS, incident, planePos, float3(0, 1, 0), tRef);

                Varyings output;
                output.originalPos = gridPositionWS + incident * t;
                output.refractedPos = gridPositionWS + refracted * tRef;
                float2 clipPos = output.refractedPos.xz / (_PurrCausticsRegionSize * 0.5);
                #if UNITY_UV_STARTS_AT_TOP
                clipPos.y = -clipPos.y;
                #endif
                output.positionCS = float4(clipPos, UNITY_NEAR_CLIP_VALUE, 1.0);
                return output;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                // https://medium.com/@evanwallace/rendering-realtime-caustics-in-webgl-2a99a29a0b2c
                float initialArea = length(ddx(input.originalPos)) * length(ddy(input.originalPos));
                float refractedArea = length(ddx(input.refractedPos)) * length(ddy(input.refractedPos));
                return float4(clamp(initialArea / max(refractedArea, 1e-8), 0.0, 5.0), 1.0, 0.0, 0.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
