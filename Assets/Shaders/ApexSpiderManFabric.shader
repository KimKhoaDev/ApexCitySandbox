Shader "ApexCity/URP/SpiderManFabric"
{
    Properties
    {
        _BaseColor ("Suit Primary (Red/Blue)", Color) = (0.82, 0.09, 0.12, 1)
        _SheenColor ("Fabric Sheen Rim", Color) = (0.95, 0.45, 0.48, 1)
        _BaseMap ("Suit Albedo", 2D) = "white" {}
        _NormalMap ("Woven Micro-Normal", 2D) = "bump" {}
        _WeaveTiling ("Weave Micro-Tiling", Float) = 36.0
        _SheenPower ("Fabric Sheen Power", Range(1, 6)) = 2.6
        _SheenIntensity ("Fabric Sheen Intensity", Range(0, 1)) = 0.42
        _Smoothness ("Smoothness", Range(0, 1)) = 0.35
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
            TEXTURE2D(_NormalMap); SAMPLER(sampler_NormalMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _SheenColor;
                float4 _BaseMap_ST;
                float _WeaveTiling;
                half _SheenPower;
                half _SheenIntensity;
                half _Smoothness;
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

                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv).rgb * _BaseColor.rgb;
                // Procedural woven micro-pattern (cheap cloth feel on mobile)
                float2 w = sin(IN.uv * _WeaveTiling * 6.2831);
                half weaveMod = 0.92h + 0.08h * (w.x * w.y);
                albedo *= weaveMod;

                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half3 L = normalize(mainLight.direction);
                half3 H = normalize(L + V);

                half NdotL = saturate(dot(N, L));
                half NdotV = saturate(dot(N, V));
                half NdotH = saturate(dot(N, H));

                // Velvet / woven fabric grazing sheen
                half sheen = pow(1.0h - NdotV, _SheenPower) * _SheenIntensity;
                half spec = pow(NdotH, exp2(4.0h * _Smoothness + 2.0h)) * 0.25h;

                half3 color = SampleSH(N) * albedo
                            + albedo * NdotL * mainLight.color * mainLight.shadowAttenuation
                            + (_SheenColor.rgb * sheen)
                            + spec * mainLight.color * mainLight.shadowAttenuation;

                color = MixFog(color, IN.fogCoord);
                return half4(color, 1.0h);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
    }
}
