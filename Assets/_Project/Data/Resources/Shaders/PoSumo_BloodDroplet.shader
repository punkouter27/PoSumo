// Blood droplet: one particle of liquid, for the blood ParticleSystem.
//
// Drawn as a stretched billboard (the renderer elongates it along its velocity),
// so the circle below becomes a falling streak at speed and a round bead at
// rest — which is exactly what a real drop looks like on a slow shutter.
//
// Shaded as a tiny lens: a sphere normal from the quad UV gives a dark rim, a
// glowing subsurface core and one hard specular pinpoint. That pinpoint is what
// makes a cloud of red dots read as LIQUID; Sprites/Default could only ever
// draw flat discs.
//
// Particle vertex colour carries the per-droplet red and the fade.

Shader "PoSumo/BloodDroplet"
{
    Properties
    {
        _Gloss("Gloss", Range(0, 2)) = 0.9
        _Glow("Core Glow", Range(0, 2)) = 0.55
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
                float r2 = dot(p, p);
                float r = sqrt(r2);
                float aa = max(fwidth(r), 1e-4);
                half coverage = saturate((1.0 - r) / aa);
                if (coverage <= 0.0h)
                {
                    discard;
                }

                // Sphere normal; light from the upper left of the screen.
                float3 n = float3(p, sqrt(saturate(1.0 - r2)));
                float3 L = normalize(float3(-0.45, 0.7, 0.6));
                float3 H = normalize(L + float3(0.0, 0.0, 1.0));
                half ndl = saturate(dot(n, L));
                half spec = pow(saturate(dot(n, H)), 48.0) * _Gloss;

                half3 base = input.color.rgb;
                // Light passes through the middle of a drop and lights it from
                // inside; the edge is seen through the most liquid and darkens.
                half3 col = base * (0.45h + 0.55h * ndl)
                          + base * _Glow * saturate(1.0h - r) * saturate(1.0h - r)
                          + spec * half3(1.0h, 0.92h, 0.9h);
                return half4(col, coverage * input.color.a);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
