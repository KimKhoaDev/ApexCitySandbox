Shader "ApexCity/URP/IronManArmor"
{
    Properties
    {
        _BaseColor ("Armor Primary (Crimson Titanium)", Color) = (0.68, 0.05, 0.06, 1)
        _TrimColor ("Armor Trim (Gold Alloy)", Color) = (0.88, 0.68, 0.24, 1)
        _BaseMap ("Albedo Map", 2D) = "white" {}
        _MaskMap ("Mask (R:Metallic G:AO B:TrimMask A:Smoothness)", 2D) = "white" {}
        _EmissionMap ("Emissive Mask (Arc Reactor / Eyes / Repulsors)", 2D) = "black" {}
        [HDR] _EmissionColor ("Emissive HDR Color", Color) = (0.35, 2.2, 4.5, 1)
        _EmissionPulse ("Arc Pulse Speed", Float) = 3.0
        _BrushedScale ("Brushed Metal Grain", Float) = 42.0
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }
        LOD 200

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            TEXTURE2D(_MaskMap); SAMPLER(sampler_MaskMap);
            TEXTURE2D(_EmissionMap); SAMPLER(sampler_EmissionMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _TrimColor;
                float4 _BaseMap_ST;
                float4 _EmissionColor;
                half _EmissionPulse;
                float _BrushedScale;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                half3 viewDirWS : TEXCOORD2;
                float2 uv : TEXCOORD3;
                half fogCoord : TEXCOORD4;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
                VertexPositionInputs posInputs = GetVertexPositionInputs(IN.positionOS.xyz);
                OUT.positionCS = posInputs.positionCS;
                OUT.positionWS = posInputs.positionWS;
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.viewDirWS = GetWorldSpaceNormalizeViewDir(posInputs.positionWS);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                OUT.fogCoord = ComputeFogFactor(posInputs.positionCS.z);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                half3 N = normalize(IN.normalWS);
                half3 V = normalize(IN.viewDirWS);

                half4 albedoTex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv);
                half4 mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, IN.uv);
                half emMask = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, IN.uv).r;

                // Procedural anisotropic brushed-titanium micro-variation
                half grain = sin(IN.uv.y * _BrushedScale * 6.2831) * 0.04h;
                half3 alloy = lerp(_BaseColor.rgb, _TrimColor.rgb, mask.b) * albedoTex.rgb;
                half metallic = saturate(0.92h * mask.r);
                half smoothness = saturate(0.84h * mask.a + grain);
                half ao = mask.g;

                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half3 L = normalize(mainLight.direction);
                half3 H = normalize(L + V);

                half NdotL = saturate(dot(N, L));
                half NdotV = saturate(dot(N, V));
                half NdotH = saturate(dot(N, H));

                half specPow = exp2(7.5h * smoothness + 2.0h);
                half3 spec = pow(NdotH, specPow) * alloy * mainLight.color * mainLight.shadowAttenuation;
                half3 env = GlossyEnvironmentReflection(reflect(-V, N), 1.0h - smoothness, ao);
                half fresnel = pow(1.0h - NdotV, 3.5h);

                half pulse = 0.88h + 0.12h * sin(_Time.y * _EmissionPulse);
                half3 emission = _EmissionColor.rgb * emMask * pulse;

                half3 color = SampleSH(N) * alloy * 0.25h * ao
                            + alloy * (1.0h - metallic) * NdotL * mainLight.color
                            + spec
                            + env * alloy * lerp(0.45h, 1.0h, fresnel)
                            + emission;

                color = MixFog(color, IN.fogCoord);
                return half4(color, 1.0h);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
    }
}
