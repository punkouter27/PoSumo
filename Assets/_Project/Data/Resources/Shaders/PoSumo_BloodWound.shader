// Blood wound decal: a physically grounded laceration or spatter cluster whose
// blood runs, pools, beads, and dries into an oxidized coagulation crust.
//
// Fully procedural on a 1x1 white sprite quad. Two modes controlled by `streams`:
//   - streams >= 1 : Oriented jagged split laceration (torn weeping skin, NOT a
//                    round sticker) with micro-spatter flecks, erythema/bruise
//                    halo, fine meandering capillary rivulets, surface-tension
//                    pinching, a delicate branch trickle, and hanging teardrop
//                    beads that swell and release falling drops.
//   - streams == 0 : Tight irregular directional impact spatter cluster with
//                    stretched satellite droplets and a faint translucent smear.
//
// Optics: Beer-Lambert hemoglobin absorption (bright translucent arterial red
// in thin films -> deep oxblood in thick pools -> near-black clotted fissure),
// central-difference meniscus normals with micro-ripple, dual-lobe wet Fresnel
// specular, and physical drying (gloss dies, color oxidizes, dark coffee-ring
// coagulation crust forms along the edge).
//
// ALL per-decal state arrives in the SpriteRenderer colour, decoded below, so
// every wound shares one material and batches. Systems_BloodDrips (C#) owns the
// encoding and mirrors StreamAt exactly — keep the two in step.
//
// Unlit on purpose, like the face photos it mostly sits on: the 2D light rig
// would wash a dark red out to brown.

Shader "PoSumo/BloodWound"
{
    Properties
    {
        [PerRendererData] _MainTex("Sprite Texture", 2D) = "white" {}
        _ThinColor("Thin Film", Color) = (0.74, 0.032, 0.024, 1)
        _ThickColor("Thick Pool", Color) = (0.29, 0.009, 0.011, 1)
        _CoreColor("Clotted Core", Color) = (0.09, 0.003, 0.005, 1)
        _DriedColor("Dried", Color) = (0.17, 0.022, 0.017, 1)
        _HaloColor("Skin Erythema Halo", Color) = (0.48, 0.045, 0.052, 1)
        _Gloss("Wet Gloss", Range(0, 2)) = 1.45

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
                half4 _CoreColor;
                half4 _DriedColor;
                half4 _HaloColor;
                half _Gloss;
            CBUFFER_END

            // Float-only hashes (no sin(), deterministic across mobile & WebGL).
            float Hash11(float p)
            {
                p = frac(p * 0.1031);
                p *= p + 33.33;
                p *= p + p;
                return frac(p);
            }

            float Hash21(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1.0, 0.0));
                float c = Hash21(i + float2(0.0, 1.0));
                float d = Hash21(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            // Mirrors Systems_BloodDrips.StreamAt + RunLength + DropProgress.
            float4 StreamAt(float seed, float k, float age, out float beadSwell)
            {
                float n = seed * 17.0 + k * 5.0;
                float rw = STREAMED_RADIUS;
                float lateral = (Hash11(n + 1.0) - 0.5) * 1.15 * rw;
                float start = sqrt(max(rw * rw - lateral * lateral, 0.0)) * 0.45;
                float maxLength = lerp(0.22, 0.35, Hash11(n + 2.0));
                float tau = lerp(0.9, 2.5, Hash11(n + 3.0));
                float width = rw * lerp(0.068, 0.118, Hash11(n + 4.0));
                float runLength = maxLength * (1.0 - exp(-max(age, 0.0) / tau));

                float t0 = 2.5 * tau;
                float wetAge = min(age, WET_SECONDS);
                float drops = wetAge > t0 ? DROP_RATE * sqrt(wetAge - t0) : 0.0;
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

            float SegmentSdf(float2 p, float2 a, float2 b)
            {
                float2 pa = p - a;
                float2 ba = b - a;
                float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-6));
                return length(pa - ba * h);
            }

            // One meandering capillary rivulet with surface-tension pinching and
            // a hanging teardrop bead at the tip.
            float StreamSdf(float2 p, float2 dir, float2 across, float4 s, float bead,
                            float seed, float k, float wet)
            {
                float a = dot(p, dir) - s.y;
                float lat = dot(p, across) - s.x;
                float runLength = s.z;
                if (runLength <= 0.008)
                {
                    return 1.0;
                }

                // Multi-harmonic organic wander + gentle noise drift.
                float nDrift = ValueNoise(float2(a * 16.0 + seed * 1.9, k * 4.3 + seed * 0.7)) - 0.5;
                lat -= (0.009 * sin(a * 34.0 + seed * 1.7 + k * 2.1)
                      + 0.0045 * sin(a * 79.0 + seed * 2.9 + k * 3.7)
                      + 0.005 * nDrift) * saturate(a * 9.0);

                float along = clamp(a, 0.0, runLength);
                float u = saturate(along / max(runLength, 1e-3));

                // Surface-tension narrowing + organic pooling bumps along the run.
                float pulse = 0.22 * sin(a * 55.0 + seed * 3.1 + k * 1.8);
                float width = s.w * (1.0 - 0.38 * u + pulse * saturate(u * 3.0));

                // Pinched neck immediately behind the hanging teardrop bead.
                float neckFactor = exp(-pow((a - (runLength - s.w * 2.2)) / max(s.w * 1.9, 0.004), 2.0));
                width *= 1.0 - 0.38 * neckFactor * wet;
                width = max(width, 0.0018);

                float d = length(float2(a - along, lat)) - width;

                // Teardrop bulb at the tip: elongated slightly downward with bead swell.
                float beadR = s.w * lerp(1.05, 1.05 + 0.85 * bead, wet);
                float2 beadOffset = float2((a - (runLength + beadR * 0.15)) * 0.82, lat);
                float dBead = length(beadOffset) - beadR;

                return runLength > 0.015 ? SMin(d, dBead, 0.012) : d;
            }

            // Delicate secondary micro-capillary branching off stream 0 for heavy cuts.
            float BranchTrickleSdf(float2 p, float2 dir, float2 across, float4 s0, float seed)
            {
                float len0 = s0.z;
                if (len0 < 0.09)
                {
                    return 1.0;
                }
                float forkAlong = s0.y + len0 * 0.32;
                float side = Hash11(seed * 9.1 + 3.0) > 0.5 ? 1.0 : -1.0;
                float branchLen = len0 * lerp(0.28, 0.48, Hash11(seed * 11.7 + 1.0));
                float a = dot(p, dir) - forkAlong;
                float lat = dot(p, across) - s0.x;
                float u = clamp(a / max(branchLen, 1e-3), 0.0, 1.0);
                float targetLat = side * (0.018 + 0.014 * u) * sqrt(u);
                float along = clamp(a, 0.0, branchLen);
                float w = s0.w * 0.48 * (1.0 - 0.35 * u);
                return length(float2(a - along, lat - targetLat)) - max(w, 0.0015);
            }

            // Oriented jagged split laceration + micro-spatter flecks around the cut.
            float LacerationSdf(float2 p, float2 dir, float2 across, float rw, float strength, float seed, out float cutCore)
            {
                float cutAng = (Hash11(seed * 7.3 + 1.1) - 0.5) * 1.15;
                float ca = cos(cutAng);
                float sa = sin(cutAng);
                float2 axis = across * ca + dir * sa;
                float2 perp = -across * sa + dir * ca;

                // Asymmetric torn split endpoints.
                float halfLen = rw * lerp(0.55, 0.95, strength);
                float splitW = rw * lerp(0.16, 0.28, strength);
                float2 a = -axis * halfLen * lerp(0.85, 1.1, Hash11(seed * 3.1));
                float2 b =  axis * halfLen * lerp(0.85, 1.1, Hash11(seed * 5.7));

                // Bend the tear slightly so it reads as split skin, not a straight pill.
                float n1 = ValueNoise(p * 32.0 + seed * 4.7) - 0.5;
                float n2 = ValueNoise(p * 74.0 + seed * 9.3) - 0.5;
                float bend = 0.014 * sin(dot(p, axis) * 38.0 + seed * 2.3);
                float2 wp = p + perp * (bend + n1 * 0.014 + n2 * 0.005);

                float segDist = SegmentSdf(wp, a, b);
                // Wider gap in the middle of the laceration, pinched sharp at the ends.
                float alongT = saturate(abs(dot(wp, axis)) / max(halfLen, 1e-3));
                float localW = splitW * lerp(1.05, 0.25, alongT * alongT);
                float dCut = segDist - localW;
                cutCore = segDist - localW * 0.38;

                // Tiny micro-spatter satellite flecks around the cut.
                float d = dCut;
                for (int k = 0; k < 5; k++)
                {
                    float fk = (float)k;
                    float ang = Hash11(seed * 13.7 + fk * 7.9) * TWO_PI_F;
                    float dist = rw * lerp(1.05, 1.85, Hash11(seed * 19.3 + fk * 3.1));
                    float rad = lerp(0.0045, 0.0125, Hash11(seed * 23.1 + fk * 5.3));
                    float2 sp = float2(cos(ang), sin(ang)) * dist;
                    float dFleck = length(p - sp) - rad;
                    d = min(d, dFleck);
                }
                return d;
            }

            // Directional impact spatter cluster: tight jagged core + radial stretched
            // satellite droplets + faint translucent skin smear trail.
            float SpatterSdf(float2 p, float2 dir, float2 across, float rw, float strength, float seed, out float smearMask)
            {
                float sAng = Hash11(seed * 6.7 + 2.3) * TWO_PI_F;
                float2 sDir = float2(cos(sAng), sin(sAng));
                float2 sPerp = float2(-sDir.y, sDir.x);

                // Tight jagged central splat (much smaller than the old 0.40 disc).
                float coreR = rw * lerp(0.28, 0.48, strength);
                float2 cp = p;
                float ang = atan2(cp.y, cp.x);
                float nEdge = ValueNoise(cp * 18.0 + seed * 5.1) - 0.5;
                float nFine = ValueNoise(cp * 44.0 + seed * 11.7) - 0.5;
                float wobble = 1.0 + 0.14 * sin(3.0 * ang + seed * 0.7)
                                   + 0.10 * sin(5.0 * ang + seed * 1.9)
                                   + 0.34 * nEdge + 0.14 * nFine;
                float d = length(cp) - coreR * wobble;

                // 6 deterministic satellite droplets stretched along their radial travel.
                for (int k = 0; k < 6; k++)
                {
                    float fk = (float)k;
                    float spread = (Hash11(seed * 11.3 + fk * 8.1) - 0.5) * 2.4;
                    float rayAng = sAng + spread;
                    float2 ray = float2(cos(rayAng), sin(rayAng));
                    float2 rPerp = float2(-ray.y, ray.x);
                    float dist = lerp(coreR * 1.35, 0.38, Hash11(seed * 17.1 + fk * 4.7));
                    float rad = lerp(0.011, 0.044, Hash11(seed * 29.3 + fk * 6.3)) * lerp(0.75, 1.15, strength);
                    float2 dp = p - ray * dist;
                    float2 stretched = float2(dot(dp, ray) * 0.62, dot(dp, rPerp));
                    float dDrop = length(stretched) - rad;
                    d = min(d, dDrop);
                }

                // Soft translucent directional skin-smear trail behind the splat.
                float smA = dot(p, -sDir);
                float smL = dot(p, sPerp);
                float smNoise = ValueNoise(float2(smA * 14.0 + seed, smL * 32.0 + seed * 2.1));
                float smAlong = saturate(smA / 0.28) * (1.0 - smoothstep(0.05, 0.30, smA));
                float smWidth = exp(-pow(smL / max(coreR * 0.95, 0.03), 2.0));
                smearMask = smAlong * smWidth * smoothstep(0.32, 0.78, smNoise) * 0.42;

                return d;
            }

            float SceneSdf(float2 p, Varyings i, out float cutCore, out float smearMask)
            {
                float2 dir = i.shape.xy;
                float2 across = float2(-dir.y, dir.x);
                float rw = i.shape.z;
                float strength = i.shape.w;
                float streams = i.state.y;
                float seed = i.state.z;
                float wet = 1.0 - saturate((i.state.x - WET_SECONDS) / 4.0);

                cutCore = 1.0;
                smearMask = 0.0;

                if (streams < 0.5)
                {
                    return SpatterSdf(p, dir, across, rw, strength, seed, smearMask);
                }

                float d = LacerationSdf(p, dir, across, rw, strength, seed, cutCore);
                if (streams > 0.5) d = SMin(d, StreamSdf(p, dir, across, i.stream0, i.bead.x, seed, 0.0, wet), 0.016);
                if (streams > 1.5) d = SMin(d, StreamSdf(p, dir, across, i.stream1, i.bead.y, seed, 1.0, wet), 0.016);
                if (streams > 2.5) d = SMin(d, StreamSdf(p, dir, across, i.stream2, i.bead.z, seed, 2.0, wet), 0.016);
                if (strength > 0.55 && streams >= 1.5)
                {
                    d = SMin(d, BranchTrickleSdf(p, dir, across, i.stream0, seed), 0.009);
                }
                return d;
            }

            // Height field wrapper for central-difference normals.
            float LiquidHeight(float2 p, Varyings i, float thickScale)
            {
                float dummyCore, dummySmear;
                float d = SceneSdf(p, i, dummyCore, dummySmear);
                float th = saturate(-d / thickScale);
                float ripple = (ValueNoise(p * 65.0 + i.state.z * 3.7) - 0.5) * 0.07;
                return sqrt(th) + ripple * th;
            }

            half4 WoundFragment(Varyings i) : SV_Target
            {
                float2 p = i.uv - 0.5;
                float cutCore, smearMask;
                float d = SceneSdf(p, i, cutCore, smearMask);

                float strength = i.shape.w;
                float streams = i.state.y;
                float dry = i.state.w;
                float seed = i.state.z;

                float aa = max(fwidth(d), 1e-5);
                float coverage = saturate(0.5 - d / aa);

                // Subtle erythema/bruise halo around fresh lacerations so the cut
                // melts into the skin photo instead of looking pasted on.
                float halo = 0.0;
                if (streams > 0.5 && d > 0.0 && d < 0.048)
                {
                    float ht = 1.0 - saturate(d / 0.048);
                    float hn = 0.65 + 0.35 * ValueNoise(p * 28.0 + seed * 2.3);
                    halo = ht * ht * hn * lerp(0.14, 0.28, strength);
                }

                float totalBgAlpha = max(halo, smearMask * lerp(0.55, 0.85, strength) * (1.0 - dry * 0.35));
                if (coverage <= 0.0 && totalBgAlpha <= 0.005)
                {
                    discard;
                }

                // Background-only pixel (erythema halo or translucent skin smear).
                if (coverage <= 0.001)
                {
                    float3 bgCol = streams > 0.5
                        ? _HaloColor.rgb
                        : lerp(_ThinColor.rgb * 0.75, _DriedColor.rgb, dry * 0.7);
                    return half4(bgCol, totalBgAlpha * _Color.a);
                }

                // Meniscus height & central-difference normal (with subtle micro-ripple).
                float thickScale = streams > 0.5 ? 0.018 : 0.036;
                float th = saturate(-d / thickScale);
                float nCoag = ValueNoise(p * 46.0 + seed * 7.1);
                float h = sqrt(th);

                const float E = 0.0035;
                float hxP = LiquidHeight(p + float2(E, 0.0), i, thickScale);
                float hxM = LiquidHeight(p - float2(E, 0.0), i, thickScale);
                float hyP = LiquidHeight(p + float2(0.0, E), i, thickScale);
                float hyM = LiquidHeight(p - float2(0.0, E), i, thickScale);
                float2 grad = float2(hxP - hxM, hyP - hyM) / (2.0 * E);
                float3 n = normalize(float3(-grad * 0.028, 1.0));

                // Light from world-up-and-across (run direction IS world down).
                float2 dir = i.shape.xy;
                float2 across = float2(-dir.y, dir.x);
                float3 L = normalize(float3(-dir * 0.78 + across * 0.32, 0.42));
                float3 V = float3(0.0, 0.0, 1.0);
                float3 H = normalize(L + V);
                float ndl = saturate(dot(n, L));
                float nh = saturate(dot(n, H));

                // Dual-lobe wet Fresnel specular: razor-sharp pinpoint glint strictly
                // on curved meniscus/beads + soft grazing Fresnel edge sheen.
                float wetness = pow(1.0 - dry, 2.2);
                float fresnel = pow(1.0 - saturate(n.z), 3.0);
                float specSharp = pow(nh, 120.0) * 1.65;
                float specBroad = fresnel * 0.28;
                float spec = (specSharp + specBroad) * wetness * _Gloss;

                // Beer-Lambert hemoglobin absorption: thin film -> thick pool -> clotted fissure.
                float absorption = saturate(h * 0.80 + nCoag * 0.20);
                float3 wetCol = lerp(_ThinColor.rgb, _ThickColor.rgb, smoothstep(0.18, 0.88, absorption));
                float fissureMask = streams > 0.5 ? saturate(1.0 - cutCore / 0.006) : 0.0;
                wetCol = lerp(wetCol, _CoreColor.rgb, fissureMask * 0.78);

                // Drying: oxidize toward dark matte brownish-red with granular variation
                // and a concentrated dark "coffee-ring" coagulation crust at the rim.
                float3 dryCol = _DriedColor.rgb * (0.76 + 0.44 * nCoag);
                float3 col = lerp(wetCol, dryCol, dry * 0.88);
                float ring = smoothstep(0.02, 0.16, th) * (1.0 - smoothstep(0.16, 0.42, th));
                col *= 1.0 - 0.48 * ring * dry;

                // Apply diffuse shading + restrained specular highlight.
                col = col * (0.86 + 0.36 * ndl) + spec * float3(1.0, 0.88, 0.84);

                // Realistic translucency: thin edges show pores/skin beneath;
                // thick fissures, swollen beads, and dried crusts sit nearly opaque.
                float bodyAlpha = lerp(0.46, 0.90, smoothstep(0.02, 0.72, h));
                bodyAlpha = max(bodyAlpha, fissureMask * 0.96);
                bodyAlpha = lerp(bodyAlpha, max(bodyAlpha, 0.88), dry * 0.65);

                float alpha = coverage * bodyAlpha * lerp(0.76, 1.0, strength);
                // Composite halo/smear cleanly underneath antialiased edges.
                if (totalBgAlpha > alpha && coverage < 1.0)
                {
                    float3 bgCol = streams > 0.5 ? _HaloColor.rgb : _ThinColor.rgb * 0.75;
                    col = lerp(bgCol, col, coverage);
                    alpha = max(alpha, totalBgAlpha);
                }

                return half4(col, alpha * _Color.a);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
