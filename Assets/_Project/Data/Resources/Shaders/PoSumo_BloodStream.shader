// Arterial stream: the ribbon that connects a jet's particles into one column
// of liquid (ParticleSystem trails, Ribbon mode — see Systems_BloodJets).
//
// UV from the ribbon: x runs ALONG the stream (stretched over its whole length,
// 0 at the newest particle = the wound), y runs ACROSS it.
//
// Three things sell it as a liquid jet rather than a red line:
//   - CYLINDER shading across the width: dark core, translucent bright edges and
//     a specular streak running down one side;
//   - RAYLEIGH-PLATEAU breakup: a real jet necks into beads as it travels. The
//     width is modulated by a wave scrolling away from the wound, weak near the
//     cut where the column is still coherent and strong towards the end;
//   - the tail thins and frays into nothing, which is where the droplet particles
//     emitted alongside it take over.
//
// Vertex colour (from the particles, inherited by the ribbon) is the red and the
// pulse — the jet emits brighter, thicker blood on each heartbeat.

Shader "PoSumo/BloodStream"
{
    Properties
    {
        _CoreColor("Core", Color) = (0.50, 0.02, 0.03, 1)
        _EdgeColor("Edge", Color) = (0.85, 0.09, 0.08, 1)
        _Gloss("Gloss", Range(0, 2)) = 0.8
        _Beading("Beading", Range(0, 1)) = 0.3
        _BeadFrequency("Bead Frequency", Float) = 26
        _FlowSpeed("Flow Speed", Float) = 9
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

                // Necking: coherent at the wound, beading further out.
                float growth = smoothstep(0.05, 0.6, along);
                float wave = sin(along * _BeadFrequency - _Time.y * _FlowSpeed);
                float wave2 = sin(along * _BeadFrequency * 2.3 - _Time.y * _FlowSpeed * 1.7 + 1.3);
                float radius = 1.0 - _Beading * growth * (0.5 + 0.35 * wave + 0.15 * wave2);
                // Fray to nothing at the tail.
                radius *= 1.0 - smoothstep(0.82, 1.0, along);

                float a = abs(across);
                float aa = max(fwidth(across), 1e-4);
                half coverage = saturate((radius - a) / aa);
                if (coverage <= 0.0h)
                {
                    discard;
                }

                // Cylinder across the width.
                float t = saturate(a / max(radius, 1e-3));
                float depth = sqrt(saturate(1.0 - t * t));
                half3 col = lerp(_EdgeColor.rgb, _CoreColor.rgb, depth);
                col *= input.color.rgb * 1.6h;
                // Specular streak down one flank.
                float streak = pow(saturate(1.0 - abs(across / max(radius, 1e-3) + 0.4) * 2.6), 4.0);
                col += streak * _Gloss * 0.55h * depth;

                return half4(col, coverage * lerp(0.75, 0.97, depth) * input.color.a);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
