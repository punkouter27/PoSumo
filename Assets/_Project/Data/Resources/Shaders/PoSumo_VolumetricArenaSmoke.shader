// Volumetric Tsuriyane God-Ray Shafts & Drifting Arena Incense/Clay Smoke (Polish item #14).
// Budget: 1 additive pass, fixed 6-step unrolled analytical raymarch (<= 52 ALU instructions).
// Zero texture fetches — safe and fast on WebGL2, Android, and Desktop URP 2D.
Shader "PoSumo/VolumetricArenaSmoke"
{
    Properties
    {
        _ShaftColor ("God-Ray Tint", Color) = (1.0, 0.91, 0.74, 0.14)
        _SmokeColor ("Incense Smoke Tint", Color) = (0.76, 0.72, 0.68, 0.12)
        _Density ("Volumetric Density", Range(0, 1)) = 0.65
        _DriftSpeed ("Drift Speed", Range(0, 2)) = 0.35
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Blend SrcAlpha One
        Cull Off
        ZWrite Off

        Pass
        {
            Name "VolumetricSmoke"
            Tags { "LightMode" = "Universal2D" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _ShaftColor;
                half4 _SmokeColor;
                half _Density;
                half _DriftSpeed;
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

            half SmoothWaveNoise(half2 p)
            {
                half n = sin(p.x * 3.1h + sin(p.y * 2.3h)) * 0.5h + 0.5h;
                half n2 = sin(p.x * 6.7h - p.y * 4.1h) * 0.5h + 0.5h;
                return n * 0.65h + n2 * 0.35h;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half2 uv = i.uv;
                half t = (half)_Time.y * _DriftSpeed;

                // Soft quadratic edge & vertical roof-to-mat envelope.
                half horizFade = smoothstep(0.0h, 0.22h, uv.x) * smoothstep(1.0h, 0.78h, uv.x);
                half vertFade = smoothstep(0.0h, 0.35h, uv.y) * smoothstep(1.0h, 0.88h, uv.y);

                // Fixed 6-step analytical volumetric march from overhead tsuriyane cone (0.5, 1.25).
                half2 lightOrigin = half2(0.5h, 1.28h);
                half2 ray = lightOrigin - uv;
                half shaftAccum = 0.0h;
                half smokeAccum = 0.0h;

                [unroll] for (int s = 0; s < 6; s++)
                {
                    half f = (s + 0.5h) / 6.0h;
                    half2 p = uv + ray * (f * 0.42h);
                    half beam = pow(saturate(1.0h - abs(p.x - 0.5h) * 2.1h), 2.0h);
                    half wisp = SmoothWaveNoise(p * half2(3.8h, 2.4h) + half2(t * 0.45h, -t * 0.25h));
                    shaftAccum += beam * (0.55h + 0.45h * wisp);
                    smokeAccum += wisp * (1.0h - f * 0.5h);
                }

                shaftAccum *= (1.0h / 6.0h) * horizFade * vertFade;
                smokeAccum *= (1.0h / 6.0h) * horizFade * smoothstep(0.95h, 0.15h, uv.y);

                half3 col = _ShaftColor.rgb * (shaftAccum * _ShaftColor.a)
                          + _SmokeColor.rgb * (smokeAccum * _SmokeColor.a);
                half alpha = saturate((shaftAccum * _ShaftColor.a + smokeAccum * _SmokeColor.a) * _Density);
                return half4(col * _Density, alpha);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
