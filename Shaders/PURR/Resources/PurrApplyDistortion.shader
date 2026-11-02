// PURR Distortion (Runtime/PURR/Distortion/PurrDistortionPass.cs): HDRP's ApplyDistortion.shader - the camera's colour
// shifted by the distortion buffer's offsets (pixels) and blurred from its mips (the colour pyramid); pixels no distortion
// covers keep their colour (HDRP's stencil test).
Shader "Hidden/PURR/ApplyDistortion"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "PURR Apply Distortion"
            ZTest Always ZWrite Off Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            Texture2D<float4> _PurrDistortionBuffer;   // HDRP's EncodeDistortion: offset (xy, pixels), source (z), blur (w)
            TEXTURE2D(_PurrDistortionColor);           // the camera's colour with mips
            SAMPLER(sampler_PurrDistortion_trilinear_clamp);
            float4 _PurrDistortionSize;                // width, height, 1 / width, 1 / height
            float4 _PurrDistortionParams;              // x: the colour's mip count

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                int2 pixel = int2(input.positionCS.xy);
                float4 encoded = _PurrDistortionBuffer[pixel];
                // HDRP's stencil: only pixels a distortion source covers
                if (encoded.z == 0.0)
                    return LOAD_TEXTURE2D_LOD(_PurrDistortionColor, pixel, 0);

                // HDRP: a bias when fetching the source pixels avoids artefacts where an opaque object overlaps a distortion
                const float fetchBias = 0.9;
                float2 distortion = encoded.xy;
                float distortionBlur = encoded.w;

                int2 distortedId = pixel + int2(distortion);
                // out of the buffer: keep the blur, no offset
                if (any(distortedId < 0) || any(distortedId >= int2(_PurrDistortionSize.xy)))
                    distortion = 0.0;
                // the pixel the offset fetches must be behind a distortion source too (else an object in front of the
                // distortion would be pulled into it)
                else if (_PurrDistortionBuffer[distortedId].z == 0.0)
                    distortion = 0.0;

                float2 uv = (input.positionCS.xy + distortion * fetchBias) * _PurrDistortionSize.zw;
                float mip = (_PurrDistortionParams.x - 1.0) * saturate(distortionBlur);
                uint mipCeiled = (uint)ceil(mip);
                int2 mipSize = max(int2(_PurrDistortionSize.xy) >> mipCeiled, 1);
                // clamp to the size that is safe on the lowest mip, half a texel in (bilinear)
                float2 maxCoord = float2(mipSize << mipCeiled) * _PurrDistortionSize.zw - 0.5 * rcp(float2(mipSize));
                uv = min(uv, maxCoord);
                return SAMPLE_TEXTURE2D_LOD(_PurrDistortionColor, sampler_PurrDistortion_trilinear_clamp, uv, mip);
            }
            ENDHLSL
        }
    }
}
