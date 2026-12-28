Shader "ApexCity/UI/LiquidGlass"
{
    Properties
    {
        _Tint ("Glass Tint", Color) = (0.07, 0.11, 0.18, 0.68)
        _BorderColor ("Specular Border", Color) = (0.55, 0.82, 1.0, 0.55)
        _BorderWidth ("Border Thickness", Range(0.002, 0.05)) = 0.012
        _SheenStrength ("Liquid Sheen", Range(0, 1)) = 0.28
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            Name "LiquidGlass"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Tint;
                float4 _BorderColor;
                half _BorderWidth;
                half _SheenStrength;
            CBUFFER_END

            float _ApexPotatoMode;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                // Potato mode fast-path (<0.3ms): crisp semi-transparent dark glass
                if (_ApexPotatoMode > 0.5)
                {
                    return half4(_Tint.rgb, saturate(_Tint.a + 0.14h));
                }

                float2 edgeDist = min(IN.uv, 1.0 - IN.uv);
                half border = 1.0h - smoothstep(0.0, _BorderWidth, min(edgeDist.x, edgeDist.y));
                half diagSheen = saturate(1.0h - abs((IN.uv.x + IN.uv.y) - 1.15h) * 2.5h) * _SheenStrength;

                half3 col = _Tint.rgb + diagSheen * 0.25h;
                col = lerp(col, _BorderColor.rgb, border * _BorderColor.a);
                half alpha = saturate(_Tint.a + border * 0.25h);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}
