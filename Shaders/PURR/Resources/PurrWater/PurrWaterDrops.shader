// PURR Water Drops (PurrWaterDropsPass): drops on the lens - a grid of cells with a drop each that refracts the picture
// and runs down leaving a wet trail, a finer drizzle on top, the glass between them slightly misted. No textures: hashes.
Shader "Hidden/PURR/WaterDrops"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off ZTest Always Cull Off Blend Off

        Pass
        {
            Name "PURR Water Drops"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float4 _PurrDropsParams; // x: strength, y: size, z: speed, w: time (s)

            float2 Hash2(float2 p)
            {
                p = float2(dot(p, float2(127.1, 311.7)), dot(p, float2(269.5, 183.3)));
                return frac(sin(p) * 43758.5453);
            }

            // one grid of drops: the refraction offset (xy) and the drop's wetness (z)
            float3 DropLayer(float2 uv, float cells, float speed, float size, float seed)
            {
                float2 grid = uv * cells + seed;
                float2 cell = floor(grid);
                float2 local = frac(grid) - 0.5;
                float2 random = Hash2(cell);
                float life = frac(random.x + _PurrDropsParams.w * speed * _PurrDropsParams.z * (0.5 + random.y));
                float fall = life * life;
                float2 center = float2((random.x - 0.5) * 0.6, 0.35 - fall * 0.9);
                float radius = size * (0.55 + random.y * 0.75) * (1.0 - fall * 0.35);
                float distance = length((local - center) * float2(1.0, 1.25));
                float drop = smoothstep(radius, radius * 0.25, distance);
                float trail = smoothstep(radius * 0.55, 0.0, abs(local.x - center.x)) * smoothstep(0.0, 0.45, local.y - center.y) * 0.35;
                float2 offset = (local - center) * drop;
                return float3(offset, saturate(drop + trail * drop));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                float s = saturate(_PurrDropsParams.x);
                float aspect = _ScreenParams.x / max(_ScreenParams.y, 1.0);
                float2 dropUV = float2(uv.x * aspect, uv.y) / max(_PurrDropsParams.y, 0.1);

                float3 big = DropLayer(dropUV, 7.0, 0.14, 0.22, 0.0);
                float3 small = DropLayer(dropUV, 15.0, 0.22, 0.16, 5.7);
                float2 refraction = (big.xy * 0.10 + small.xy * 0.05) * s * float2(1.0 / aspect, 1.0);
                float wet = saturate(big.z + small.z * 0.7);

                half4 color = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv - refraction);
                float blur = 0.0035 * s;
                half4 blurred = color;
                blurred += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + float2(blur, 0));
                blurred += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv - float2(blur, 0));
                blurred += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + float2(0, blur));
                blurred += SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv - float2(0, blur));
                blurred *= 0.2;
                color = lerp(color, blurred, s * 0.5);
                color.rgb = lerp(color.rgb, color.rgb * half3(0.92, 0.98, 1.06) + 0.04, wet * s);
                return color;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
