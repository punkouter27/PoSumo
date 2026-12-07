// PoSumo 2D Radiance Cascades Global Illumination ("Lumen Lite" for 2D, item #1).
//
// Pass 0 "Radiance": gathers 2D screen-space emissive bounce + analytic lantern/key
//   radiance cascades along 16 angular probe directions at half/quarter resolution.
// Pass 1 "Composite": additively blends soft indirect bounce light onto the arena
//   colour buffer without blowing out highlights.
Shader "PoSumo/RadianceCascades2D"
{
    Properties
    {
        _GIStrength ("GI Strength", Range(0, 1)) = 0.28
        _CascadeRadius ("Cascade Radius", Range(0.05, 0.5)) = 0.22
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        ZWrite Off
        ZTest Always
        Cull Off

        Pass
        {
            Name "Radiance"
            Blend One Zero

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float4 _PoSumoGIParams; // x = strength, y = radius, z = emitter count, w = bounce tint
            float4 _PoSumoGIEmittersPos[8];   // xy = viewport uv, z = radius, w = intensity
            half4  _PoSumoGIEmittersCol[8];   // rgb = color

            half4 frag(Varyings input) : SV_Target
            {
                float2 uv = input.texcoord;
                float radius = max(0.04, _PoSumoGIParams.y);
                int emitterCount = (int)_PoSumoGIParams.z;

                // Cascade 0 + 1: 12-direction screen-space bounce gather (fast on WebGL2 & Android).
                half3 bounce = half3(0, 0, 0);
                // TWO_PI is URP Core's macro (Macros.hlsl); redeclaring it as a const
                // expands to `const float 6.283... = ...` and fails to compile.
                [unroll] for (int d = 0; d < 12; d++)
                {
                    float ang = (d + 0.5) * (TWO_PI / 12.0);
                    float2 dir = float2(cos(ang), sin(ang));
                    half3 s0 = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + dir * (radius * 0.28)).rgb;
                    half3 s1 = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv + dir * (radius * 0.72)).rgb;
                    half lum0 = dot(s0, half3(0.299h, 0.587h, 0.114h));
                    half lum1 = dot(s1, half3(0.299h, 0.587h, 0.114h));
                    // Emphasize bright emissives (lanterns, shockwaves, spotlights) for indirect bounce.
                    bounce += s0 * smoothstep(0.55h, 1.15h, lum0) * 0.65h;
                    bounce += s1 * smoothstep(0.50h, 1.10h, lum1) * 0.35h;
                }
                bounce *= (1.0h / 12.0h);

                // Analytic 2D radiance cascade emitters (lanterns, overhead tsuriyane key, impacts).
                half3 directBounce = half3(0, 0, 0);
                [loop] for (int i = 0; i < emitterCount && i < 8; i++)
                {
                    float4 e = _PoSumoGIEmittersPos[i];
                    float2 delta = uv - e.xy;
                    float dist = length(delta);
                    float atten = 1.0 / (1.0 + (dist / max(0.02, e.z)) * (dist / max(0.02, e.z)) * 4.5);
                    directBounce += _PoSumoGIEmittersCol[i].rgb * (half)(atten * e.w);
                }

                half3 totalGI = (bounce * 0.85h + directBounce * 0.35h) * (half)_PoSumoGIParams.x;
                return half4(totalGI, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Composite"
            Blend One One

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            half4 frag(Varyings input) : SV_Target
            {
                half3 gi = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, input.texcoord).rgb;
                // Soft knee to prevent over-brightening already-lit sprites.
                gi = gi / (1.0h + gi * 1.4h);
                return half4(gi, 1.0h);
            }
            ENDHLSL
        }
    }
}
