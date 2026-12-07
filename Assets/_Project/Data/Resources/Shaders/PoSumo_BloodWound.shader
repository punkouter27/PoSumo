// Blood wound decal: a wet cut whose blood RUNS.
//
// Fully procedural on a 1x1 white sprite quad. The geometry is a signed-distance
// field: an irregular wound blob, plus up to three streams that run "downhill"
// out of it, each ending in a bead that swells and lets go. The streams are
// smooth-min'd into the wound so they read as one body of liquid rather than
// lines stuck onto a dot.
//
// Shading treats the SDF as a meniscus height field (thin at the edges, thick in
// the middle), so the same field gives:
//   - colour: thin film is bright arterial red, the thick middle near black-red
//   - a normal (finite differences), hence a hard wet specular glint and a soft
//     sheen, lit from "above" in WORLD terms — the light is built from the run
//     direction, which is world-down by construction
//   - drying: over ~45 s the glint dies, the colour browns, and a darker
//     "coffee ring" forms at the edge where dried blood concentrates
//
// ALL per-decal state arrives in the SpriteRenderer colour, decoded below, so
// every wound shares one material and batches. Systems_BloodDrips (C#) owns the
// encoding and mirrors StreamAt exactly — it emits the falling drop particle
// from the tip this shader draws. Keep the two in step.
//
// Unlit on purpose, like the face photos it mostly sits on: the 2D light rig
// would wash a dark red out to brown.

Shader "PoSumo/BloodWound"
{
    Properties
    {
        [PerRendererData] _MainTex("Sprite Texture", 2D) = "white" {}
        _ThinColor("Thin Film", Color) = (0.78, 0.06, 0.06, 1)
        _ThickColor("Thick Pool", Color) = (0.46, 0.015, 0.03, 1)
        _DriedColor("Dried", Color) = (0.20, 0.045, 0.035, 1)
        _Gloss("Wet Gloss", Range(0, 2)) = 1.1

        [HideInInspector] _Color("Tint", Color) = (1,1,1,1)
        [HideInInspector] _RendererColor("RendererColor", Color) = (1,1,1,1)
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"

            #pragma vertex WoundVertex
            #pragma fragment WoundFragment
            #pragma multi_compile_instancing

            // ---- constants shared with Systems_BloodDrips.cs ----------------
            #define AGE_RANGE        64.0
            #define WET_SECONDS      30.0
            #define DRY_SECONDS      45.0
            #define SEED_COUNT       64.0
            #define STREAMED_RADIUS  0.12
            #define SPOT_RADIUS      0.40
            #define DROP_RATE        1.1
            #define TWO_PI_F         6.2831853

            struct Attributes
            {
                COMMON_2D_INPUTS
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float4 shape      : TEXCOORD1;  // run dir xy, wound radius, strength
                float4 state      : TEXCOORD2;  // age, streams, seed, dry
                float4 stream0    : TEXCOORD3;  // lateral, start, length, width
                float4 stream1    : TEXCOORD4;
                float4 stream2    : TEXCOORD5;
                float3 bead       : TEXCOORD6;  // bead swell 0..1 per stream
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half4 _ThinColor;
                half4 _ThickColor;
                half4 _DriedColor;
                half _Gloss;
            CBUFFER_END

            // Identical to Systems_BloodDrips.Hash11 — float only, no sin().
            float Hash11(float p)
            {
                p = frac(p * 0.1031);
                p *= p + 33.33;
                p *= p + p;
                return frac(p);
            }

            // Mirrors Systems_BloodDrips.StreamAt + RunLength + DropProgress.
            float4 StreamAt(float seed, float k, float age, out float beadSwell)
            {
                float n = seed * 17.0 + k * 5.0;
                float rw = STREAMED_RADIUS;
                float lateral = (Hash11(n + 1.0) - 0.5) * 1.2 * rw;
                float start = sqrt(max(rw * rw - lateral * lateral, 0.0)) * 0.55;
                float maxLength = lerp(0.20, 0.33, Hash11(n + 2.0));
                float tau = lerp(0.9, 2.6, Hash11(n + 3.0));
                float width = rw * lerp(0.09, 0.16, Hash11(n + 4.0));
                float runLength = maxLength * (1.0 - exp(-max(age, 0.0) / tau));

                float t0 = 2.5 * tau;
                float wetAge = min(age, WET_SECONDS);
                float drops = wetAge > t0 ? DROP_RATE * sqrt(wetAge - t0) : 0.0;
                // Swells between releases while wet; a dry bead is a fixed blob.
                beadSwell = age < WET_SECONDS ? frac(drops) : 0.35;
                return float4(lateral, start, runLength, width);
            }

            Varyings WoundVertex(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                SetUpSpriteInstanceProperties();

                o.positionCS = TransformObjectToHClip(input.positionOS);
                o.uv = input.uv;

                // Batched sprites arrive with the colour in the vertex stream,
                // instanced ones in unity_SpriteColor; the product is the
                // renderer's colour either way.
                float4 c = float4(input.color) * float4(unity_SpriteColor);

                float age = c.r * c.r * AGE_RANGE;
                float angle = c.g * TWO_PI_F;
                float packed = round(c.b * 255.0);
                float streams = floor(packed / SEED_COUNT + 1e-3);
                float seed = packed - streams * SEED_COUNT;

                float rw = streams > 0.5 ? STREAMED_RADIUS : SPOT_RADIUS;
                o.shape = float4(cos(angle), sin(angle), rw, c.a);
                o.state = float4(age, streams, seed, saturate((age - 6.0) / (DRY_SECONDS - 6.0)));

                float b0, b1, b2;
                o.stream0 = StreamAt(seed, 0.0, age, b0);
                o.stream1 = StreamAt(seed, 1.0, age, b1);
                o.stream2 = StreamAt(seed, 2.0, age, b2);
                o.bead = float3(b0, b1, b2);
                return o;
            }

            float SMin(float a, float b, float k)
            {
                float h = max(k - abs(a - b), 0.0) / k;
                return min(a, b) - h * h * k * 0.25;
            }

            // One stream: a tapering, slightly meandering run ending in a bead.
            float StreamSdf(float2 p, float2 dir, float2 across, float4 s, float bead,
                            float seed, float k, float wet)
            {
                float a = dot(p, dir) - s.y;
                float lat = dot(p, across) - s.x;
                // A real run wanders; a ruler-straight one reads as paint.
                lat -= 0.010 * sin(a * 42.0 + seed * 1.7 + k * 2.1) * saturate(a * 10.0);
                float runLength = s.z;
                float along = clamp(a, 0.0, runLength);
                float width = s.w * (1.0 - 0.4 * saturate(along / max(runLength, 1e-3)));
                float d = length(float2(a - along, lat)) - width;
                float beadRadius = s.w * lerp(1.0, 0.9 + 0.7 * bead, wet);
                float d_bead = length(float2(a - runLength, lat)) - beadRadius;
                return runLength > 0.015 ? SMin(d, d_bead, 0.02) : d;
            }

            float SceneSdf(float2 p, Varyings i)
            {
                float2 dir = i.shape.xy;
                float2 across = float2(-dir.y, dir.x);
                float rw = i.shape.z;
                float streams = i.state.y;
                float seed = i.state.z;
                float wet = 1.0 - saturate((i.state.x - WET_SECONDS) / 4.0);

                // Irregular blob: three lobes at different rates, phased by seed.
                float r = length(p);
                float ang = atan2(p.y, p.x);
                float ph = seed * 0.37;
                // Irregular, NOT symmetric: one strong 3-lobe term read as a
                // clover and a 13-lobe one as a flower. Mixed low orders with
                // seed-phased offsets read as a splash.
                float wobble = 1.0 + 0.08 * sin(2.0 * ang + ph)
                                   + 0.06 * sin(3.0 * ang + 2.3 * ph)
                                   + 0.035 * sin(5.0 * ang + 3.7 * ph);
                float d = r - rw * wobble;

                if (streams > 0.5) d = SMin(d, StreamSdf(p, dir, across, i.stream0, i.bead.x, seed, 0.0, wet), 0.03);
                if (streams > 1.5) d = SMin(d, StreamSdf(p, dir, across, i.stream1, i.bead.y, seed, 1.0, wet), 0.03);
                if (streams > 2.5) d = SMin(d, StreamSdf(p, dir, across, i.stream2, i.bead.z, seed, 2.0, wet), 0.03);
                return d;
            }

            half4 WoundFragment(Varyings i) : SV_Target
            {
                float2 p = i.uv - 0.5;
                float d = SceneSdf(p, i);

                float aa = max(fwidth(d), 1e-5);
                float coverage = saturate(0.5 - d / aa);
                if (coverage <= 0.0)
                {
                    discard;
                }

                // Meniscus height: thin at the edge, rounded, flat-ish on top.
                float thickScale = i.state.y > 0.5 ? 0.03 : 0.05;
                float th = saturate(-d / thickScale);
                float h = sqrt(th);

                // Normal from the height field (forward differences in UV).
                const float E = 0.004;
                float hx = sqrt(saturate(-SceneSdf(p + float2(E, 0.0), i) / thickScale));
                float hy = sqrt(saturate(-SceneSdf(p + float2(0.0, E), i) / thickScale));
                float2 grad = float2(hx - h, hy - h) / E;
                float3 n = normalize(float3(-grad * 0.035, 1.0));

                // Light from world-up-and-across: the run direction IS world down.
                float2 dir = i.shape.xy;
                float2 across = float2(-dir.y, dir.x);
                // Grazing (z 0.35), so the FLAT top of a pool does not catch the
                // glint: in linear space a +0.06 white wash over the plateau
                // turned deep red into pale pink. Only the curved meniscus,
                // tilted toward the light, should shine.
                float3 L = normalize(float3(-dir * 0.75 + across * 0.35, 0.35));
                float3 H = normalize(L + float3(0.0, 0.0, 1.0));
                float ndl = saturate(dot(n, L));

                float dry = i.state.w;
                float wetness = (1.0 - dry) * (1.0 - dry);
                float nh = saturate(dot(n, H));
                float spec = pow(nh, 80.0) * 1.2 + pow(nh, 30.0) * 0.12;
                spec *= wetness * _Gloss;

                float3 col = lerp(_ThinColor.rgb, _ThickColor.rgb, h);
                col = lerp(col, _DriedColor.rgb * (0.85 + 0.3 * h), dry * 0.85);
                // Coffee ring: dried blood concentrates at the rim.
                float ring = smoothstep(0.02, 0.18, th) * (1.0 - smoothstep(0.18, 0.45, th));
                col *= 1.0 - 0.35 * ring * dry;

                col = col * (0.85 + 0.35 * ndl) + spec * float3(1.0, 0.9, 0.88);

                // Thin film is translucent; a pool, or a dried crust, is nearly
                // opaque. A dried decal at 0.6 alpha over peach skin read as a
                // pale pink scab, not blood.
                float body = lerp(0.86, 0.98, max(h, dry * 0.8));
                float alpha = coverage * body * lerp(0.8, 1.0, i.shape.w) * _Color.a;
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
