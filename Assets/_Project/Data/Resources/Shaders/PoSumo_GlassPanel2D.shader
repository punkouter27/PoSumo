// Physically Plausible Frosted Glass & Edge-Refraction Panel Shader (Polish item #11 + #4).
// Supports optional live _CameraOpaqueTexture backdrop sampling + chromatic edge dispersion.
// Budget: 1 pass, bounded 5-tap Kawase blur + Schlick Fresnel rim sheen.
// Safe for WebGL2, Android, and Desktop URP 2D.
Shader "PoSumo/GlassPanel2D"
{
    Properties
    {
        _MainTex ("Backdrop", 2D) = "white" {}
        _Tint ("Glass Tint", Color) = (0.09, 0.12, 0.20, 0.78)
        _FresnelColor ("Edge Rim Sheen", Color) = (0.58, 0.68, 1.0, 0.45)
        _BlurRadius ("Kawase Radius (px)", Range(0, 4)) = 1.6
        _Refraction ("Edge Refraction", Range(0, 0.03)) = 0.008
        _CornerRadius ("Rounded Corner", Range(0, 0.25)) = 0.06
        _UseSceneBackdrop ("Sample Live Scene Backdrop", Range(0, 1)) = 0
        _ChromaticSplit ("Chromatic Edge Split", Range(0, 0.015)) = 0.004
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        Pass
        {
            Name "GlassPanel"
            Tags { "LightMode" = "Universal2D" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            TEXTURE2D(_CameraOpaqueTexture);
            SAMPLER(sampler_CameraOpaqueTexture);
            float4 _MainTex_TexelSize;

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                half4 _FresnelColor;
                half _BlurRadius;
                half _Refraction;
                half _CornerRadius;
                half _UseSceneBackdrop;
                half _ChromaticSplit;
            CBUFFER_END

            struct Attributes { float4 pos : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 screenPos : TEXCOORD1; };

            Varyings vert(Attributes i)
            {
                Varyings o;
                o.pos = TransformObjectToHClip(i.pos.xyz);
                o.uv = i.uv;
                o.screenPos = ComputeScreenPos(o.pos);
                return o;
            }

            half3 SampleGlassBackdrop(half2 uv, half2 screenUv, half2 stepUv)
            {
                half3 local = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).rgb * 0.40h;
                local += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + half2( stepUv.x,  stepUv.y)).rgb * 0.15h;
                local += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + half2(-stepUv.x,  stepUv.y)).rgb * 0.15h;
                local += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + half2( stepUv.x, -stepUv.y)).rgb * 0.15h;
                local += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + half2(-stepUv.x, -stepUv.y)).rgb * 0.15h;

                half2 split = half2(_ChromaticSplit, 0.0h);
                half3 live = half3(
                    SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, saturate(screenUv + split)).r,
                    SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, saturate(screenUv)).g,
                    SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, saturate(screenUv - split)).b);
                return lerp(local, live, _UseSceneBackdrop);
            }

            half4 frag(Varyings i) : SV_Target
            {
                half2 centered = i.uv - 0.5h;
                half2 q = abs(centered) - (0.5h - _CornerRadius);
                half sdf = length(max(q, 0.0h)) + min(max(q.x, q.y), 0.0h) - _CornerRadius;
                half mask = 1.0h - smoothstep(-0.006h, 0.006h, sdf);
                clip(mask - 0.01h);

                half edgeProx = saturate(1.0h - (-sdf) / 0.14h);
                half2 offset = normalize(centered + 1e-4h) * (_Refraction * edgeProx);
                half2 refrUv = i.uv + offset;
                half2 screenUv = (i.screenPos.xy / max(i.screenPos.w, 1e-4h)) + offset * 0.5h;
                half2 stepUv = _MainTex_TexelSize.xy * _BlurRadius;

                half3 c = SampleGlassBackdrop(refrUv, screenUv, stepUv);
                half fresnel = 0.04h + 0.96h * pow(edgeProx, 4.0h);
                half3 glass = lerp(c, _Tint.rgb, _Tint.a) + _FresnelColor.rgb * (fresnel * _FresnelColor.a);
                return half4(glass, mask * saturate(_Tint.a + fresnel * 0.25h));
            }
            ENDHLSL
        }
    }
    Fallback Off
}
