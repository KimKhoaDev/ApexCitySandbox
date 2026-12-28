Shader "ApexCity/URP/CarClearcoat"
{
    Properties
    {
        _BaseColor ("Paint Base Color", Color) = (0.78, 0.08, 0.12, 1)
        _FlakeColor ("Metallic Flake Tint", Color) = (1.0, 0.42, 0.35, 1)
        _BaseMap ("Albedo Map", 2D) = "white" {}
        _MaskMap ("Mask (R:Metallic G:AO B:Flake A:Smoothness)", 2D) = "white" {}
        _NormalMap ("Flake Normal Map", 2D) = "bump" {}
        _Metallic ("Metallic", Range(0, 1)) = 0.82
        _Smoothness ("Base Smoothness", Range(0, 1)) = 0.78
        _ClearcoatStrength ("Clearcoat Strength", Range(0, 1)) = 0.92
        _ClearcoatSmoothness ("Clearcoat Smoothness", Range(0.5, 1)) = 0.96
        _FresnelPower ("Fresnel Rim Power", Range(1, 8)) = 4.2
        _FlakeScale ("Flake Tiling", Float) = 28.0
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
            TEXTURE2D(_NormalMap); SAMPLER(sampler_NormalMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _FlakeColor;
                float4 _BaseMap_ST;
                half _Metallic;
                half _Smoothness;
                half _ClearcoatStrength;
                half _ClearcoatSmoothness;
                half _FresnelPower;
                float _FlakeScale;
            CBUFFER_END

            float _ApexRainWetness;
            float _ApexPotatoMode;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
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
                VertexNormalInputs normInputs = GetVertexNormalInputs(IN.normalOS, IN.tangentOS);
                OUT.positionCS = posInputs.positionCS;
                OUT.positionWS = posInputs.positionWS;
                OUT.normalWS = normInputs.normalWS;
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

                // Subtle metallic paint flake variation (zero cost on Potato fallback)
                half flake = 0.0h;
                if (_ApexPotatoMode < 0.5)
                {
                    float2 flakeUv = IN.uv * _FlakeScale;
                    flake = frac(sin(dot(floor(flakeUv), float2(12.9898, 78.233))) * 43758.5453) * 0.22h;
                }

                half3 baseAlbedo = lerp(_BaseColor.rgb, _FlakeColor.rgb, flake) * albedoTex.rgb;
                half metallic = saturate(_Metallic * mask.r);
                half ao = mask.g;
                half smoothness = saturate(_Smoothness * mask.a + _ApexRainWetness * 0.14h);

                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half3 L = normalize(mainLight.direction);
                half3 H = normalize(L + V);

                half NdotL = saturate(dot(N, L));
                half NdotV = saturate(dot(N, V));
                half NdotH = saturate(dot(N, H));

                // Dual-lobe specular: base metallic + sharp clearcoat reflection
                half baseSpecPow = exp2(6.0h * smoothness + 2.0h);
                half coatSpecPow = exp2(9.0h * _ClearcoatSmoothness + 2.0h);
                half3 baseSpec = pow(NdotH, baseSpecPow) * lerp(half3(0.04, 0.04, 0.04), baseAlbedo, metallic);
                half3 coatSpec = pow(NdotH, coatSpecPow) * _ClearcoatStrength * 0.85h;

                half fresnel = pow(1.0h - NdotV, _FresnelPower);
                half3 reflectVec = reflect(-V, N);
                half3 envReflect = GlossyEnvironmentReflection(reflectVec, 1.0h - _ClearcoatSmoothness, ao);

                half3 diffuse = baseAlbedo * (1.0h - metallic) * NdotL * mainLight.color * mainLight.shadowAttenuation;
                half3 ambient = SampleSH(N) * baseAlbedo * ao * (1.0h - metallic * 0.6h);
                half3 directSpec = (baseSpec + coatSpec) * mainLight.color * mainLight.shadowAttenuation;
                half3 finalColor = ambient + diffuse + directSpec + envReflect * lerp(0.18h, 0.92h, fresnel) * _ClearcoatStrength;

                finalColor = MixFog(finalColor, IN.fogCoord);
                return half4(finalColor, 1.0h);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
    }
}
