// Arterial stream: the ribbon that connects a jet's particles into one column
// of liquid (ParticleSystem trails, Ribbon mode — see Systems_BloodJets).
//
// Calibrated deep arterial/venous palette (replaces the over-bright *1.6 wash),
// 3-harmonic Rayleigh-Plateau surface-tension necking, fraying tail breakup,
// Beer-Lambert cylindrical depth, and a crisp Fresnel wet rim streak.

Shader "PoSumo/BloodStream"
{
    Properties
    {
        _CoreColor("Core", Color) = (0.14, 0.004, 0.006, 1)
        _EdgeColor("Edge", Color) = (0.52, 0.022, 0.02, 1)
        _Gloss("Gloss", Range(0, 2)) = 1.05
        _Beading("Beading", Range(0, 1)) = 0.34
        _BeadFrequency("Bead Frequency", Float) = 28
        _FlowSpeed("Flow Speed", Float) = 10
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4  color      : COLOR;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                half4  color       : COLOR;
                float2 uv          : TEXCOORD0;
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _CoreColor;
                half4 _EdgeColor;
                half _Gloss;
                half _Beading;
                float _BeadFrequency;
                float _FlowSpeed;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionHCS = TransformObjectToHClip(input.positionOS.xyz);
                o.color = input.color;
                o.uv = input.uv;
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float along = input.uv.x;
                float across = input.uv.y * 2.0 - 1.0;

                // 3-harmonic Rayleigh-Plateau breakup: coherent at the wound,
                // necking into irregular beads as the column travels.
                float growth = smoothstep(0.05, 0.65, along);
                float wave1 = sin(along * _BeadFrequency - _Time.y * _FlowSpeed);
                float wave2 = sin(along * _BeadFrequency * 2.31 - _Time.y * _FlowSpeed * 1.72 + 1.3);
                float wave3 = sin(along * _BeadFrequency * 3.77 - _Time.y * _FlowSpeed * 2.35 + 2.8);
                float radius = 1.0 - _Beading * growth * (0.48 + 0.30 * wave1 + 0.14 * wave2 + 0.08 * wave3);
                // Fray cleanly to nothing at the tail.
                radius *= 1.0 - smoothstep(0.76, 1.0, along);

                float a = abs(across);
                float aa = max(fwidth(across), 1e-4);
                half coverage = saturate((radius - a) / aa);
                if (coverage <= 0.0h)
                {
                    discard;
                }

                // Beer-Lambert cylindrical depth: translucent arterial edge -> dark oxblood core.
                float t = saturate(a / max(radius, 1e-3));
                float depth = sqrt(saturate(1.0 - t * t));
                half3 tint = lerp(half3(1.0h, 1.0h, 1.0h), input.color.rgb * 1.15h, 0.45h);
                half3 col = lerp(_EdgeColor.rgb, _CoreColor.rgb, smoothstep(0.05, 0.85, depth)) * tint;

                // Crisp Fresnel wet rim streak down the lit flank.
                float streak = pow(saturate(1.0 - abs(across / max(radius, 1e-3) + 0.42) * 3.2), 6.0);
                float fresnel = pow(1.0 - depth, 2.5);
                col += (streak * 0.72h + fresnel * 0.16h) * _Gloss * half3(1.0h, 0.88h, 0.84h);

                half alpha = coverage * lerp(0.62h, 0.96h, (half)depth) * input.color.a;
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
