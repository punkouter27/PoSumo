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
                half rim = saturate((hx - h) * 3.0h + (hy - h) * 2.0h);
                half3 col = _ClayTint.rgb + half3(0.18h, 0.14h, 0.09h) * rim;
                return half4(col, saturate(h * _ClayTint.a));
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
