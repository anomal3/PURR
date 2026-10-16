// PURR Volumetric Clouds (Runtime/PURR/Clouds/PurrVolumetricCloudsPass.cs): the accumulated clouds (PurrClouds.compute)
// upsampled to the camera's resolution and blended behind the opaque objects - colour x transmittance + the clouds' light.
// Each of the 4 bilinear taps counts only where the scene is not in front of its mean cloud distance (HDRP's manual z test
// per tap): the clouds stop at silhouettes without a halo.
Shader "Hidden/PURR/CloudsComposite"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "PURR Clouds Composite"
            ZTest Always ZWrite Off Cull Off
            Blend One SrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            Texture2D<float4> _PurrCloudsResult;    // (lighting, transmittance), trace resolution
            Texture2D<float2> _PurrCloudsResultAux; // (mean cloud distance, sample count)
            float4 _PurrCloudsCompositeSize;        // xy: trace resolution, zw: full resolution
            float4 _PurrCloudsCompositeProj;        // x: 1 / P00, y: 1 / P11, z: downsample factor, w: far plane

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 pos = input.positionCS.xy;
                float depth = LoadSceneDepth((uint2)pos);
                float eye = LinearEyeDepth(depth, _ZBufferParams);
                bool sky = depth == UNITY_RAW_FAR_CLIP_VALUE || eye >= _PurrCloudsCompositeProj.w * 0.999;
                float2 ndc = pos / _PurrCloudsCompositeSize.zw * 2.0 - 1.0;
                float sceneDistance = sky ? FLT_MAX : eye * length(float3(ndc * _PurrCloudsCompositeProj.xy, 1.0));

                float2 t = pos / _PurrCloudsCompositeProj.z - 0.5;
                int2 base = (int2)floor(t);
                float2 f = t - base;
                int2 maxCoord = (int2)_PurrCloudsCompositeSize.xy - 1;
                float4 sum = 0.0;
                float weightSum = 0.0;
                [unroll] for (int i = 0; i < 4; i++)
                {
                    int2 o = int2(i & 1, i >> 1);
                    int2 c = clamp(base + o, 0, maxCoord);
                    float w = (o.x ? f.x : 1.0 - f.x) * (o.y ? f.y : 1.0 - f.y);
                    float4 clouds = _PurrCloudsResult[c];
                    float distance = _PurrCloudsResultAux[c].x;
                    if (clouds.a < 1.0 && distance > sceneDistance)
                        continue; // the scene is in front of these clouds
                    sum += clouds * w;
                    weightSum += w;
                }
                if (weightSum < 1e-4)
                    return float4(0.0, 0.0, 0.0, 1.0);
                float4 c = sum / weightSum;
                return float4(c.rgb, saturate(c.a));
            }
            ENDHLSL
        }
    }
    Fallback Off
}
