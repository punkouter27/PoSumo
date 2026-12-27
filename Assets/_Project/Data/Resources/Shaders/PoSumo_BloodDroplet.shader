// Blood droplet: one aerodynamic particle of liquid for the blood ParticleSystem.
//
// Drawn as a stretched billboard along velocity; shaped here as a teardrop/comet
// (rounded plump leading nose at +y, tapering slender wake tail at -y) instead
// of a symmetric football/rice grain. Shaded via Beer-Lambert absorption:
// deep dark oxblood through the thick center, translucent ruby-crimson rim, and
// a crisp overhead Fresnel specular pinpoint.

Shader "PoSumo/BloodDroplet"
{
    Properties
    {
        _Gloss("Gloss", Range(0, 2)) = 1.25
        _Glow("Rim Subsurface Glow", Range(0, 2)) = 0.70
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" "PreviewType" = "Plane" }

        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4  color      : COLOR;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                half4  color       : COLOR;
                float2 uv          : TEXCOORD0;
            };

            CBUFFER_START(UnityPerMaterial)
                half _Gloss;
                half _Glow;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                o.positionHCS = TransformObjectToHClip(input.positionOS.xyz);
                o.color = input.color;
                o.uv = input.uv;
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float2 p = input.uv * 2.0 - 1.0;

                // Teardrop profile: plump rounded nose at +y, slender wake tail at -y.
                // Taper widens near leading edge and narrows toward trailing edge.
                float yShift = p.y - 0.16;
                float taper = lerp(0.40, 1.10, smoothstep(-1.0, 0.42, p.y));
                float sway = 0.04 * sin(p.y * 4.5);
                float2 tp = float2((p.x - sway) / max(taper, 0.25), yShift * 0.92);
                float r2 = dot(tp, tp);
                float r = sqrt(r2);

                float aa = max(fwidth(r), 1e-4);
                half coverage = saturate((0.88 - r) / aa);
                if (coverage <= 0.0h)
                {
                    discard;
                }

                // Optical thickness & teardrop normal.
                float depth = sqrt(saturate(1.0 - r2 / (0.88 * 0.88)));
                float3 n = normalize(float3(tp.x * 1.15, tp.y, max(depth, 0.12)));
                float3 L = normalize(float3(-0.42, 0.72, 0.56));
                float3 H = normalize(L + float3(0.0, 0.0, 1.0));
                half ndl = saturate(dot(n, L));
                half spec = pow(saturate(dot(n, H)), 96.0) * _Gloss;

                // Beer-Lambert absorption: dark thick oxblood core, translucent bright rim.
                half3 base = input.color.rgb;
                half3 core = base * 0.42h;
                half3 rimGlow = base * (1.25h + _Glow * 0.4h);
                half rim = saturate(1.0h - (half)depth);
                half3 col = lerp(rimGlow, core, saturate((half)depth * 0.85h));
                col *= (0.58h + 0.52h * ndl);
                col += rim * rim * base * _Glow * 0.35h;
                col += spec * half3(1.0h, 0.90h, 0.86h);

                half alpha = lerp(0.58h, 0.94h, (half)depth) * coverage * input.color.a;
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
