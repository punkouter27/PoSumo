// Persistent GPU 2D Clay Heightfield Stamp & Shaded Overlay (item #6).
// Pass 0 "Render": renders directional micro-normal shading of carved clay wear on the dohyo.
// Pass 1 "Stamp": stamps heel ruts and impact craters into a persistent heightfield RenderTexture.
Shader "PoSumo/ClayField"
{
    Properties
    {
        _MainTex ("Heightfield", 2D) = "black" {}
        _ClayTint ("Clay Darkening", Color) = (0.24, 0.14, 0.08, 0.72)
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        ZWrite Off
        Cull Off

        Pass
        {
            Name "Render"
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_TexelSize;
            half4 _ClayTint;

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
                half h = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).r;
                half hx = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv + float2(_MainTex_TexelSize.x, 0)).r;
                half hy = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv + float2(0, _MainTex_TexelSize.y)).r;
                half hxNeg = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv - float2(_MainTex_TexelSize.x, 0)).r;
                half hyNeg = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv - float2(0, _MainTex_TexelSize.y)).r;
                half bevel = saturate((hx - hxNeg) * 2.5h + (hy - hyNeg) * 1.8h);
                half rimHighlight = saturate((max(hx, hxNeg) + max(hy, hyNeg)) * 0.5h - h) * 3.5h;
                half troughDark = saturate(h * 1.15h);
                half3 baseCol = lerp(_ClayTint.rgb * 1.12h, _ClayTint.rgb * 0.72h, troughDark);
                half3 col = baseCol + half3(0.24h, 0.19h, 0.12h) * (bevel * 0.65h + rimHighlight * 0.55h);
                return half4(col, saturate(h * _ClayTint.a * 1.15h + rimHighlight * 0.25h));
            }
            ENDHLSL
        }

        Pass
        {
            Name "Stamp"
            Blend One Zero

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _StampRect;
            float4 _StampMeta;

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
                half prev = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).r * (half)_StampMeta.y;
                float2 d = (i.uv - _StampRect.xy) / max(float2(0.002, 0.002), _StampRect.zw);
                float dist2 = dot(d, d);
                half stamp = dist2 < 1.0 ? (half)((1.0 - dist2) * _StampMeta.x) : 0.0h;
                half h = saturate(prev + stamp);
                return half4(h, h, h, 1.0h);
            }
            ENDHLSL
        }
    }
}
