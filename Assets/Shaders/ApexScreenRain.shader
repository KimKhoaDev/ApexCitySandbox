Shader "ApexCity/URP/ScreenRainOverlay"
{
    Properties
    {
        _DropDensity ("Raindrop Grid Density", Float) = 16.0
        _DropSpeed ("Fall Speed", Float) = 1.4
        _Tint ("Rain Highlight Tint", Color) = (0.78, 0.88, 1.0, 0.35)
    }

    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Overlay" "RenderPipeline"="UniversalPipeline" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        ZTest Always
        Cull Off

        Pass
        {
            Name "ScreenRain"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _DropDensity;
                float _DropSpeed;
                float4 _Tint;
            CBUFFER_END

            float _ApexRainIntensity;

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
                if (_ApexRainIntensity <= 0.01) return half4(0, 0, 0, 0);

                float2 grid = IN.uv * float2(_DropDensity * 1.6, _DropDensity);
                grid.y += _Time.y * _DropSpeed * 3.0;
                float2 id = floor(grid);
                float2 gv = frac(grid) - 0.5;

                float n = frac(sin(dot(id, float2(127.1, 311.7))) * 43758.5453);
                float dropY = sin(_Time.y * 2.5 + n * 6.2831) * 0.25;
                float d = length(gv - float2((n - 0.5) * 0.4, dropY));
                half droplet = smoothstep(0.14, 0.04, d) * step(0.55, n);

                half alpha = droplet * _Tint.a * _ApexRainIntensity;
                return half4(_Tint.rgb, alpha);
            }
            ENDHLSL
        }
    }
}
