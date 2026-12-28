Shader "ApexCity/URP/WetAsphalt"
{
    Properties
    {
        _BaseColor ("Asphalt Tint", Color) = (0.16, 0.17, 0.19, 1)
        _BaseMap ("Asphalt Albedo", 2D) = "white" {}
        _Smoothness ("Dry Smoothness", Range(0, 1)) = 0.18
        _WetSmoothness ("Wet Smoothness", Range(0, 1)) = 0.92
        _PuddleScale ("Puddle Noise Scale", Float) = 0.06
        _LaneColor ("Lane Marking Color", Color) = (0.92, 0.78, 0.22, 1)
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

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _BaseMap_ST;
                float4 _LaneColor;
                half _Smoothness;
                half _WetSmoothness;
                float _PuddleScale;
            CBUFFER_END

            float _ApexRainWetness;
            float _ApexRainIntensity;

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

                // Cheap procedural puddle mask in world space
                float2 p = IN.positionWS.xz * _PuddleScale;
                half puddleNoise = saturate(0.5h + 0.5h * sin(p.x * 2.1) * cos(p.y * 1.9));
                half wetness = saturate(_ApexRainWetness * (0.55h + 0.65h * puddleNoise));

                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv).rgb * _BaseColor.rgb;
                // Wet asphalt darkens albedo while boosting mirror-like grazing reflection
                albedo *= lerp(1.0h, 0.42h, wetness);

                // Dashed center lane marking from UV.x
                half centerLine = smoothstep(0.492h, 0.496h, IN.uv.x) * (1.0h - smoothstep(0.504h, 0.508h, IN.uv.x));
                half dash = step(0.45h, frac(IN.positionWS.z * 0.12));
                albedo = lerp(albedo, _LaneColor.rgb, centerLine * dash * 0.85h);

                half smoothness = lerp(_Smoothness, _WetSmoothness, wetness);

                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half3 L = normalize(mainLight.direction);
                half3 H = normalize(L + V);

                half NdotL = saturate(dot(N, L));
                half NdotV = saturate(dot(N, V));
                half NdotH = saturate(dot(N, H));

                half fresnel = pow(1.0h - NdotV, 4.0h);
                half3 envReflect = GlossyEnvironmentReflection(reflect(-V, N), 1.0h - smoothness, 1.0h);
                half spec = pow(NdotH, exp2(7.0h * smoothness + 2.0h)) * lerp(0.15h, 1.1h, wetness);

                half3 color = SampleSH(N) * albedo
                            + albedo * NdotL * mainLight.color * mainLight.shadowAttenuation
                            + spec * mainLight.color * mainLight.shadowAttenuation
                            + envReflect * wetness * lerp(0.2h, 0.95h, fresnel);

                color = MixFog(color, IN.fogCoord);
                return half4(color, 1.0h);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
    }
}
