// Lightweight Thermal Sweat-Steam & Heat-Haze Shimmer Shader (#4).
// Single-pass UV-wave wisp rising off exhausted wrestlers (zero render-texture cost).
Shader "PoSumo/HeatShimmer"
{
    Properties
    {
        _SteamColor ("Steam Tint", Color) = (0.94, 0.96, 1.0, 0.24)
        _Intensity ("Intensity", Range(0, 1)) = 0
        _Speed ("Rise Speed", Range(0.5, 4)) = 1.8
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        Pass
        {
            Name "HeatShimmer"
            Tags { "LightMode" = "Universal2D" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _SteamColor;
                half _Intensity;
                half _Speed;
            CBUFFER_END

            struct Attributes { float4 pos : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            Varyings vert(Attributes i)
            {
                Varyings o;
                o.pos = TransformObjectToHClip(i.pos.xyz);
                o.uv = i.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float t = _Time.y * _Speed;
                float waveA = sin(i.uv.y * 12.0 - t * 2.4 + sin(i.uv.x * 8.0 + t)) * 0.5 + 0.5;
                float waveB = sin(i.uv.x * 16.0 + t * 1.1 + i.uv.y * 6.0) * 0.5 + 0.5;
                float radial = 1.0 - saturate(abs(i.uv.x - 0.5) * 2.2);
                float vert = smoothstep(0.0, 0.25, i.uv.y) * smoothstep(1.0, 0.15, i.uv.y);
                half alpha = (half)(radial * radial * vert * (waveA * 0.65 + waveB * 0.35)) * _SteamColor.a * _Intensity;
                return half4(_SteamColor.rgb, saturate(alpha));
            }
            ENDHLSL
        }
    }
    Fallback Off
}
