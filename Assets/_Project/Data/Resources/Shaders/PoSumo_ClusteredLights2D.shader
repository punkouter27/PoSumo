// PoSumo Clustered 2D Multi-Light Pass ("MegaLights" for 2D, item #2).
//
// Evaluates up to 32 simultaneous dynamic arena lights (crowd camera flashes,
// flickering paper lanterns, tawara ring-shrink warning LEDs, impact flashlights)
// in one GPU screen-space pass with zero per-sprite light count limits.
Shader "PoSumo/ClusteredLights2D"
{
    Properties
    {
        _Intensity ("Global Multiplier", Range(0, 2)) = 1.0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        ZWrite Off
        ZTest Always
        Cull Off

        Pass
        {
            Name "ClusteredLights"
            Blend One One

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float4 _PoSumoMegaLightMeta;      // x = activeCount (0..32), y = aspect, z = globalGain
            float4 _PoSumoMegaLightsPos[32];  // xy = viewport uv, z = radius, w = intensity
            half4  _PoSumoMegaLightsCol[32];  // rgb = color, a = softness

            half4 frag(Varyings input) : SV_Target
            {
                float2 uv = input.texcoord;
                int count = (int)_PoSumoMegaLightMeta.x;
                float aspect = max(0.25, _PoSumoMegaLightMeta.y);
                half globalGain = (half)_PoSumoMegaLightMeta.z;

                half3 accum = half3(0, 0, 0);
                [loop] for (int i = 0; i < count && i < 32; i++)
                {
                    float4 lp = _PoSumoMegaLightsPos[i];
                    float2 d = uv - lp.xy;
                    d.x *= aspect;
                    float r = max(0.005, lp.z);
                    float distSq = dot(d, d);
                    float rSq = r * r;
                    if (distSq < rSq)
                    {
                        float norm = distSq / rSq;
                        float window = (1.0 - norm) * (1.0 - norm);
                        float falloff = window / (1.0 + norm * 6.0);
                        accum += _PoSumoMegaLightsCol[i].rgb * (half)(falloff * lp.w);
                    }
                }

                // Soft-shoulder tone curve so stacked camera flashes feel cinematic, not clipped.
                accum *= globalGain;
                accum = accum / (1.0h + accum * 0.9h);
                return half4(accum, 1.0h);
            }
            ENDHLSL
        }
    }
}
