// PURR Fog (Runtime/PURR/Fog/PurrFogPass.cs): HDRP's fog without volumetrics (AtmosphericScattering.hlsl, the "distant
// fallback fog") over the opaque objects and the sky - height fog's optical depth along the view ray (Core's
// OpticalDepthHeightFog), lit by the sky cubemap's colour in the view direction at a mip that sharpens with the distance
// (Uncharted 4's mip sky fog), pre-exposed with PURR's exposure. Blended as colour * transmittance + in-scattered light.
Shader "Hidden/PURR/Fog"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "PURR Fog"
            ZTest Always ZWrite Off Cull Off
            Blend One SrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/VolumeRendering.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ImageBasedLighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PURR/PurrExposure.hlsl"

            float4 _PurrFogParams0; // x: extinction at the base (1 / mean free path), y: base height, z: 1 / scale height, w: scale height
            float4 _PurrFogParams1; // x: max fog distance, y: mip fog near, z: 1 / (mip fog far - near), w: mip fog max mip
            float4 _PurrFogColor;   // rgb: the tint (sky colour) or the colour, w: 1 = sky colour

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord.xy;
                float depth = LoadSceneDepth((uint2)input.positionCS.xy);
                bool isSky = depth == UNITY_RAW_FAR_CLIP_VALUE;
                float3 positionWS = ComputeWorldSpacePosition(uv, isSky ? UNITY_NEAR_CLIP_VALUE : depth, UNITY_MATRIX_I_VP);
                float3 toPixel = positionWS - _WorldSpaceCameraPos;
                float3 dir = normalize(toPixel);
                float distance = isSky ? _PurrFogParams1.x : length(toPixel);

                float opticalDepth = OpticalDepthHeightFog(_PurrFogParams0.x, _PurrFogParams0.y, _PurrFogParams0.zw, dir.y, _WorldSpaceCameraPos.y, distance);
                float transmittance = TransmittanceFromOpticalDepth(opticalDepth);

                float3 fogColor = _PurrFogColor.rgb;
                if (_PurrFogColor.w > 0.0)
                {
                    float mip = (1.0 - _PurrFogParams1.w * saturate((distance - _PurrFogParams1.y) * _PurrFogParams1.z)) * UNITY_SPECCUBE_LOD_STEPS;
                    half4 encoded = SAMPLE_TEXTURECUBE_LOD(_GlossyEnvironmentCubeMap, sampler_GlossyEnvironmentCubeMap, dir, mip);
                    fogColor *= DecodeHDREnvironment(encoded, _GlossyEnvironmentCubeMap_HDR);
                }
                fogColor *= PurrExposure();
                return float4(fogColor * (1.0 - transmittance), transmittance);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
