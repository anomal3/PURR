// PURR Water Decals (PurrWaterDecalSystem): HDRP's WaterDecal.shader and WaterDeformation / WaterFoam compute shaders as
// raster passes (Mobile quality too). The decals - quads of their region size, turned by their yaw - are drawn into a
// surface's decal region (world x, z around the anchor) from their place in the decal atlas (R: deformation, G: surface
// foam, B: deep foam): their deformation x amplitude is summed (pass 0), then filtered and its surface gradients taken
// (passes 4, 5); their foam x dimmers x delta time accumulates (pass 1) in a buffer that fades every frame (pass 2) and
// follows the region when it moves (pass 3).
Shader "Hidden/PURR/WaterDecalComposite"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        #define PURR_DECAL_BATCH 64

        float4 _PurrDecalData0[PURR_DECAL_BATCH]; // xy: position (world x, z), z: rotation (rad), w: deep foam dimmer
        float4 _PurrDecalData1[PURR_DECAL_BATCH]; // xy: size (m), z: amplitude (m), w: surface foam dimmer
        float4 _PurrDecalData2[PURR_DECAL_BATCH]; // the decal's place in the atlas: xy scale, zw offset (x < 0: none)
        float4 _PurrDecalRegion;      // xy: the region's centre (world x, z), zw: 1 / its size (m)
        float4 _PurrDecalPrevRegion;  // the same, last frame's foam region
        float4 _PurrDecalAtlasTexel;  // xy: 1 / atlas size
        float4 _PurrDecalFrame;       // x: delta time (s), y: foam decay this frame, z: 1 / region resolution, w: region resolution

        TEXTURE2D(_PurrDecalAtlas);
        TEXTURE2D(_PurrDecalSource);
        SAMPLER(s_purr_decal_linear_clamp_sampler);
        SAMPLER(s_purr_decal_point_clamp_sampler);

        struct DecalVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            float4 scaleOffset : TEXCOORD1;
            float3 data : TEXCOORD2; // deformation: x amplitude; foam: x surface, y deep dimmer, z delta time
        };

        DecalVaryings DecalVert(uint vertexID, uint instanceID, out float4 d0, out float4 d1)
        {
            d0 = _PurrDecalData0[instanceID];
            d1 = _PurrDecalData1[instanceID];
            uint corner = vertexID % 6u;
            // two triangles: (0,0) (1,0) (0,1) / (1,0) (1,1) (0,1)
            float2 uv = float2(corner == 1u || corner == 3u || corner == 4u ? 1.0 : 0.0, corner == 2u || corner == 4u || corner == 5u ? 1.0 : 0.0);
            float2 positionOS = (uv - 0.5) * d1.xy;
            float s, c;
            sincos(d0.z, s, c);
            float2 positionWS = d0.xy + float2(positionOS.x * c - positionOS.y * s, positionOS.x * s + positionOS.y * c);
            float2 regionUV = (positionWS - _PurrDecalRegion.xy) * _PurrDecalRegion.zw + 0.5;
            float2 clip = regionUV * 2.0 - 1.0;
            #if UNITY_UV_STARTS_AT_TOP
            clip.y = -clip.y;
            #endif
            DecalVaryings o;
            o.positionCS = float4(clip, 0.5, 1.0);
            o.uv = uv;
            o.scaleOffset = _PurrDecalData2[instanceID];
            o.data = 0.0;
            if (o.scaleOffset.x < 0.0)
                o.positionCS = float4(-2.0, -2.0, 0.5, 1.0); // not in the atlas: collapsed off the target
            return o;
        }

        // the decal's place in the atlas, half a texel in from its border (no bleeding)
        float4 SampleAtlas(float2 uv, float4 scaleOffset)
        {
            float2 border = _PurrDecalAtlasTexel.xy * 0.5;
            float2 atlasUV = clamp(uv * scaleOffset.xy, border, scaleOffset.xy - border) + scaleOffset.zw;
            return SAMPLE_TEXTURE2D_LOD(_PurrDecalAtlas, s_purr_decal_linear_clamp_sampler, atlasUV, 0);
        }

        struct FullscreenVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        FullscreenVaryings FullscreenVert(uint vertexID : SV_VertexID)
        {
            FullscreenVaryings o;
            o.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
            o.uv = GetFullScreenTriangleTexCoord(vertexID);
            return o;
        }

        float LoadSource(float2 uv)
        {
            return SAMPLE_TEXTURE2D_LOD(_PurrDecalSource, s_purr_decal_point_clamp_sampler, uv, 0).r;
        }

        bool OnBorder(float2 uv)
        {
            float2 texel = floor(uv * _PurrDecalFrame.w);
            return any(texel <= 0.0) || any(texel >= _PurrDecalFrame.w - 1.0);
        }
        ENDHLSL

        // 0: the decals' deformation x amplitude, summed
        Pass
        {
            Name "Deformation"
            Cull Off ZWrite Off ZTest Always
            Blend One One

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            DecalVaryings Vert(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                float4 d0, d1;
                DecalVaryings o = DecalVert(vertexID, instanceID, d0, d1);
                o.data = float3(d1.z, 0.0, 0.0);
                if (d1.z == 0.0)
                    o.positionCS = float4(-2.0, -2.0, 0.5, 1.0);
                return o;
            }

            float4 Frag(DecalVaryings input) : SV_Target
            {
                return float4(SampleAtlas(input.uv, input.scaleOffset).r * input.data.x, 0.0, 0.0, 0.0);
            }
            ENDHLSL
        }

        // 1: the decals' foam x dimmers x delta time, accumulated (HDRP's FoamDecal)
        Pass
        {
            Name "Foam"
            Cull Off ZWrite Off ZTest Always
            Blend One One

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            DecalVaryings Vert(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                float4 d0, d1;
                DecalVaryings o = DecalVert(vertexID, instanceID, d0, d1);
                o.data = float3(d1.w, d0.w, _PurrDecalFrame.x);
                if (d1.w <= 0.0 && d0.w <= 0.0)
                    o.positionCS = float4(-2.0, -2.0, 0.5, 1.0);
                return o;
            }

            float4 Frag(DecalVaryings input) : SV_Target
            {
                float2 foam = SampleAtlas(input.uv, input.scaleOffset).gb;
                return float4(max(foam, 0.0) * input.data.xy * input.data.z, 0.0, 0.0);
            }
            ENDHLSL
        }

        // 2: the foam fades (HDRP's FoamAttenuation: exp(-dt x persistence x 0.5))
        Pass
        {
            Name "Foam Attenuation"
            Cull Off ZWrite Off ZTest Always
            Blend Zero SrcAlpha

            HLSLPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Frag

            float4 Frag(FullscreenVaryings input) : SV_Target
            {
                return float4(0.0, 0.0, 0.0, _PurrDecalFrame.y);
            }
            ENDHLSL
        }

        // 3: the foam of last frame's region where this frame's region lies (HDRP's ReprojectFoam), faded
        Pass
        {
            Name "Foam Reprojection"
            Cull Off ZWrite Off ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Frag

            float4 Frag(FullscreenVaryings input) : SV_Target
            {
                float2 positionWS = (input.uv - 0.5) / _PurrDecalRegion.zw + _PurrDecalRegion.xy;
                float2 previousUV = (positionWS - _PurrDecalPrevRegion.xy) * _PurrDecalPrevRegion.zw + 0.5;
                float2 foam = 0.0;
                if (all(previousUV == saturate(previousUV)))
                    foam = saturate(SAMPLE_TEXTURE2D_LOD(_PurrDecalSource, s_purr_decal_linear_clamp_sampler, previousUV, 0).rg) * _PurrDecalFrame.y;
                return float4(foam, 0.0, 0.0);
            }
            ENDHLSL
        }

        // 4: the deformation filtered (3 x 3 Gaussian), none on the region's border (HDRP's FilterDeformation)
        Pass
        {
            Name "Deformation Filter"
            Cull Off ZWrite Off ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Frag

            float4 Frag(FullscreenVaryings input) : SV_Target
            {
                if (OnBorder(input.uv))
                    return float4(0.0, 0.0, 0.0, 0.0);
                float texel = _PurrDecalFrame.z;
                float total = 0.0, weights = 0.0;
                UNITY_UNROLL
                for (int y = -1; y <= 1; y++)
                {
                    UNITY_UNROLL
                    for (int x = -1; x <= 1; x++)
                    {
                        float r = sqrt((float)(x * x + y * y)) / 0.8;
                        float w = exp(-r * r);
                        total += LoadSource(input.uv + float2(x, y) * texel) * w;
                        weights += w;
                    }
                }
                return float4(total / weights, 0.0, 0.0, 0.0);
            }
            ENDHLSL
        }

        // 5: the deformation's surface gradient (dh/dx, dh/dz; world axes) (HDRP's EvaluateDeformationSurfaceGradient)
        Pass
        {
            Name "Deformation Gradient"
            Cull Off ZWrite Off ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Frag

            float4 Frag(FullscreenVaryings input) : SV_Target
            {
                if (OnBorder(input.uv))
                    return float4(0.0, 0.0, 0.0, 0.0);
                float texel = _PurrDecalFrame.z;
                float2 metres = 2.0 * texel / _PurrDecalRegion.zw; // two texels (m) along x and z
                float hx = LoadSource(input.uv + float2(texel, 0.0)) - LoadSource(input.uv - float2(texel, 0.0));
                float hz = LoadSource(input.uv + float2(0.0, texel)) - LoadSource(input.uv - float2(0.0, texel));
                return float4(hx / metres.x, hz / metres.y, 0.0, 0.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
