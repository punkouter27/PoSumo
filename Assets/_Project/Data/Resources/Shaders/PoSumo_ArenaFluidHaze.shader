// GPU 2D Semi-Lagrangian Fluid Haze & Dust Advection Field (item #6).
// Pass 0 "Display": composites arena dust/haze density over the ring.
// Pass 1 "Advect": steps velocity and density via ping-pong fragment blit.
Shader "PoSumo/ArenaFluidHaze"
{
    Properties
    {
        _MainTex ("Fluid State (RG=vel, B=density)", 2D) = "black" {}
        _HazeColor ("Haze Color", Color) = (0.86, 0.78, 0.66, 0.24)
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        ZWrite Off
        Cull Off

        Pass
        {
            Name "Display"
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            half4 _HazeColor;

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
                half d = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).b;
                half3 incense = half3(0.76h, 0.80h, 0.90h);
                half3 col = lerp(_HazeColor.rgb, incense, saturate(i.uv.y * 0.9h));
                return half4(col, saturate(d * _HazeColor.a * 1.15h));
            }
            ENDHLSL
        }

        Pass
        {
            Name "Advect"
            Blend One Zero

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_TexelSize;
            float4 _FluidStep;
            float4 _ImpulseA;
            float4 _ImpulseB;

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
                // Vorticity-confined semi-Lagrangian 2D advection (1 pass, <= 44 ALU instructions).
                half4 curr = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                float2 vel = (curr.rg - 0.5) * 2.0;

                // Finite-difference curl estimate for swirling clay-dust wakes.
                float2 tx = float2(_MainTex_TexelSize.x, 0.0);
                float2 ty = float2(0.0, _MainTex_TexelSize.y);
                float2 vR = (SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, saturate(i.uv + tx)).rg - 0.5) * 2.0;
                float2 vL = (SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, saturate(i.uv - tx)).rg - 0.5) * 2.0;
                float2 vU = (SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, saturate(i.uv + ty)).rg - 0.5) * 2.0;
                float2 vD = (SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, saturate(i.uv - ty)).rg - 0.5) * 2.0;
                float curl = (vR.y - vL.y) - (vU.x - vD.x);
                vel += float2(-vel.y, vel.x) * clamp(curl * 0.14, -0.35, 0.35);

                float2 backUv = saturate(i.uv - vel * _FluidStep.x * 0.15 - float2(0, _FluidStep.w * _FluidStep.x));
                half4 adv = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, backUv);
                float2 advVel = (adv.rg - 0.5) * 2.0 * _FluidStep.y;
                float edgeFade = smoothstep(0.0, 0.08, i.uv.x) * smoothstep(1.0, 0.92, i.uv.x)
                               * smoothstep(0.0, 0.08, i.uv.y) * smoothstep(1.0, 0.92, i.uv.y);
                float density = adv.b * _FluidStep.z * (0.85 + 0.15 * edgeFade);

                float2 dA = i.uv - _ImpulseA.xy;
                float wA = exp(-dot(dA, dA) * 240.0);
                advVel += _ImpulseA.zw * wA * 0.45;
                density += length(_ImpulseA.zw) * wA * 0.18;

                float2 dB = i.uv - _ImpulseB.xy;
                float wB = exp(-dot(dB, dB) * 240.0);
                advVel += _ImpulseB.zw * wB * 0.45;
                density += length(_ImpulseB.zw) * wB * 0.18;

                return half4(saturate(advVel * 0.5 + 0.5), saturate(density), 1.0);
            }
            ENDHLSL
        }
    }
}
