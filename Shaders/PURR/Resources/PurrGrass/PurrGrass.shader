// PURR Grass (PurrGrass.cs): procedural blades drawn with Graphics.RenderPrimitivesIndirect, the colours and wind come from
// the component (a MaterialPropertyBlock), not from material properties. Forward-only (forward, Forward+ and deferred: drawn
// after the deferred lighting like PURR/Unlit), with depth, depth-normals (SSAO, decals), shadow caster and motion vectors.
Shader "Hidden/PURR/Grass"
{
    Properties
    {
        [HideInInspector] _PurrGrassDummy("Dummy", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "RenderPipeline" = "UniversalPipeline"
        }

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/Shaders/PURR/Resources/PurrGrass/PurrGrassCommon.hlsl"
        ENDHLSL

        Pass
        {
            Name "ForwardOnly"
            Tags { "LightMode" = "UniversalForwardOnly" }

            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma vertex PurrGrassForwardVertex
            #pragma fragment PurrGrassForwardFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 groundNormalWS : TEXCOORD2;
                float3 rootWS : TEXCOORD3;
                float4 data : TEXCOORD4; // t, variation, fog factor, -
            };

            Varyings PurrGrassForwardVertex(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                PurrGrassVertex v = PurrGrassBuildVertex(vertexID, instanceID, _Time.y);
                Varyings output;
                output.positionCS = TransformWorldToHClip(v.positionWS);
                output.positionWS = v.positionWS;
                output.normalWS = v.normalWS;
                output.groundNormalWS = v.groundNormalWS;
                output.rootWS = v.rootWS;
                output.data = float4(v.t, v.variation, ComputeFogFactor(output.positionCS.z), 0.0);
                return output;
            }

            half4 PurrGrassForwardFragment(Varyings input, bool frontFace : SV_IsFrontFace) : SV_Target
            {
                float3 normalWS = normalize(input.normalWS) * (frontFace ? 1.0 : -1.0);
                normalWS = normalize(lerp(normalWS, input.groundNormalWS, _PurrGrassShape.w));
                float t = input.data.x;

                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = PurrGrassAlbedo(input.rootWS, t, input.data.y);
                surfaceData.alpha = 1.0;
                surfaceData.metallic = 0.0;
                surfaceData.specular = half3(0.0, 0.0, 0.0);
                surfaceData.smoothness = _PurrGrassSurface.y * saturate(t * 1.5);
                surfaceData.occlusion = 1.0;
                surfaceData.normalTS = half3(0.0, 0.0, 1.0);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = normalWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                inputData.shadowCoord = float4(inputData.normalizedScreenSpaceUV, 0.0, 1.0);
            #else
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
            #endif
                inputData.fogCoord = input.data.z;
                inputData.bakedGI = SampleSH(normalWS);
                inputData.shadowMask = half4(1.0, 1.0, 1.0, 1.0);

                half4 color = UniversalFragmentPBR(inputData, surfaceData);

                // Light through the blade (back-lit grass)
                Light mainLight = GetMainLight(inputData.shadowCoord, input.positionWS, inputData.shadowMask);
                half back = pow(saturate(dot(inputData.viewDirectionWS, -mainLight.direction)), 4.0);
                half through = saturate(dot(-normalWS, mainLight.direction)) * 0.5 + back;
                color.rgb += surfaceData.albedo * mainLight.color * (mainLight.shadowAttenuation * mainLight.distanceAttenuation * through * _PurrGrassSurface.x * saturate(t * 1.5));

                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                return half4(color.rgb, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            Cull Off
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex PurrGrassDepthVertex
            #pragma fragment PurrGrassDepthFragment

            float4 PurrGrassDepthVertex(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID) : SV_POSITION
            {
                return TransformWorldToHClip(PurrGrassBuildVertex(vertexID, instanceID, _Time.y).positionWS);
            }

            half PurrGrassDepthFragment(float4 positionCS : SV_POSITION) : SV_Target
            {
                return positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormalsOnly"
            Tags { "LightMode" = "DepthNormalsOnly" }

            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma vertex PurrGrassDepthNormalsVertex
            #pragma fragment PurrGrassDepthNormalsFragment
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float3 groundNormalWS : TEXCOORD1;
            };

            Varyings PurrGrassDepthNormalsVertex(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                PurrGrassVertex v = PurrGrassBuildVertex(vertexID, instanceID, _Time.y);
                Varyings output;
                output.positionCS = TransformWorldToHClip(v.positionWS);
                output.normalWS = v.normalWS;
                output.groundNormalWS = v.groundNormalWS;
                return output;
            }

            half4 PurrGrassDepthNormalsFragment(Varyings input, bool frontFace : SV_IsFrontFace) : SV_Target0
            {
                float3 normalWS = normalize(input.normalWS) * (frontFace ? 1.0 : -1.0);
                normalWS = normalize(lerp(normalWS, input.groundNormalWS, _PurrGrassShape.w));
            #if defined(_GBUFFER_NORMALS_OCT)
                float2 octNormalWS = PackNormalOctQuadEncode(normalWS);
                float2 remappedOctNormalWS = saturate(octNormalWS * 0.5 + 0.5);
                return half4(PackFloat2To888(remappedOctNormalWS), 0.0);
            #else
                return half4(normalWS, 0.0);
            #endif
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            Cull Off
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex PurrGrassShadowVertex
            #pragma fragment PurrGrassShadowFragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            float4 PurrGrassShadowVertex(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID) : SV_POSITION
            {
                PurrGrassVertex v = PurrGrassBuildVertex(vertexID, instanceID, _Time.y);
            #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                float3 lightDirectionWS = normalize(_LightPosition - v.positionWS);
            #else
                float3 lightDirectionWS = _LightDirection;
            #endif
                float3 normalWS = v.normalWS * (dot(v.normalWS, lightDirectionWS) < 0.0 ? -1.0 : 1.0);
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(v.positionWS, normalWS, lightDirectionWS));
            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                return positionCS;
            }

            half4 PurrGrassShadowFragment() : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        // The wind moves the blades every frame: object motion vectors from the blade at the previous frame's time (TAA,
        // PURR's temporal passes and frame generation do not smear the grass)
        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }

            Cull Off
            ZWrite On
            ColorMask RG

            HLSLPROGRAM
            #pragma vertex PurrGrassMotionVertex
            #pragma fragment PurrGrassMotionFragment

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 currentCS : TEXCOORD0;
                float4 previousCS : TEXCOORD1;
            };

            Varyings PurrGrassMotionVertex(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                float3 current = PurrGrassBuildVertex(vertexID, instanceID, _Time.y).positionWS;
                float3 previous = PurrGrassBuildVertex(vertexID, instanceID, _Time.y - unity_DeltaTime.x).positionWS;
                Varyings output;
                output.positionCS = TransformWorldToHClip(current);
                output.currentCS = mul(_NonJitteredViewProjMatrix, float4(current, 1.0));
                output.previousCS = mul(_PrevViewProjMatrix, float4(previous, 1.0));
                return output;
            }

            float4 PurrGrassMotionFragment(Varyings input) : SV_Target
            {
                float2 currentNDC = input.currentCS.xy / input.currentCS.w;
                float2 previousNDC = input.previousCS.xy / input.previousCS.w;
                float2 velocity = currentNDC - previousNDC;
            #if UNITY_UV_STARTS_AT_TOP
                velocity.y = -velocity.y;
            #endif
                return float4(velocity * 0.5, 0.0, 0.0);
            }
            ENDHLSL
        }
    }
}
