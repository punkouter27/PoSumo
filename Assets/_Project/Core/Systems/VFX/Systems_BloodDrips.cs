using UnityEngine;

namespace PoSumo
{
    /// The running-blood model shared by Systems_BodyDamage (C#) and the
    /// PoSumo/BloodWound shader (HLSL). One wound decal = a blob plus up to three
    /// streams that run "downhill" from it, swell a bead at their tip, and let it
    /// go as a falling drop.
    ///
    /// WHY THE STATE RIDES IN SpriteRenderer.color. A wound decal is a
    /// SpriteRenderer on a 1-unit quad, and every one of them shares ONE material.
    /// Driving them with a MaterialPropertyBlock would take each decal out of the
    /// batch — a fighter can carry dozens of blood marks, so that is dozens of
    /// draw calls on an Android target. The renderer's colour is per-instance and
    /// free, so it carries the four numbers the shader needs instead:
    ///
    ///   r = sqrt(age / AGE_RANGE)      sqrt spends the 8 bits where the run is
    ///                                  still growing (~0.05 s steps at 1 s old)
    ///   g = run direction, 0..1 turn   in the decal's OWN sprite space, so it
    ///                                  stays right under any rotation or shear
    ///   b = (seed + 64 * streams) / 255
    ///   a = strength 0..1
    ///
    /// The shader recomputes the stream geometry from the seed with the SAME hash
    /// and constants as StreamAt below — that is what lets C# know where a tip is
    /// and drop a particle from exactly where the bead was drawn. Change a constant
    /// here and it must change in PoSumo_BloodWound.shader too; the EditMode test
    /// pins the encoding.
    public static class Systems_BloodDrips
    {
        /// Seconds encoded in the red channel. Past this a decal is drawn as old.
        public const float AGE_RANGE = 64f;
        /// Streams keep running and dropping until this age.
        public const float WET_SECONDS = 30f;
        /// Fully dry (dark, matte, frozen) at this age; the decal stops updating.
        public const float DRY_SECONDS = 45f;
        public const int MAX_STREAMS = 3;
        public const int SEED_COUNT = 64;

        /// Wound radius in UV units (the quad is 1 x 1). A streamed wound is small
        /// in its quad so the runs have room to travel; a plain spot fills it.
        public const float STREAMED_WOUND_RADIUS = 0.12f;
        public const float SPOT_WOUND_RADIUS = 0.40f;

        /// Drops released per stream = DROP_RATE * sqrt(seconds since the run
        /// finished). sqrt makes them slow down like a cut clotting: roughly at
        /// 0.8, 3.3, 7.4, 13, 21 and 30 s.
        public const float DROP_RATE = 1.1f;

        /// Geometry of one stream, all in UV units relative to the wound centre.
        public struct Stream
        {
            public float lateral;     // offset across the run direction
            public float start;       // where along the run it leaves the wound
            public float maxLength;   // how far it eventually runs
            public float tau;         // seconds: run length rises as 1 - exp(-t/tau)
            public float width;       // half-width at the wound
        }

        /// Dave Hoskins' hash11 — float-only, so it gives the same answer in C#
        /// and on the GPU (no sin(), whose precision differs per mobile driver).
        public static float Hash11(float p)
        {
            p *= 0.1031f;
            p -= Mathf.Floor(p);
            p *= p + 33.33f;
            p *= p + p;
            return p - Mathf.Floor(p);
        }

        /// Stream `k` of a wound with this seed. Mirrored in the shader's StreamAt.
        public static Stream StreamAt(int seed, int k)
        {
            float n = seed * 17f + k * 5f;
            float rw = STREAMED_WOUND_RADIUS;
            float lateral = (Hash11(n + 1f) - 0.5f) * 1.15f * rw;
            return new Stream
            {
                lateral = lateral,
                start = Mathf.Sqrt(Mathf.Max(rw * rw - lateral * lateral, 0f)) * 0.45f,
                maxLength = Mathf.Lerp(0.22f, 0.35f, Hash11(n + 2f)),
                tau = Mathf.Lerp(0.9f, 2.5f, Hash11(n + 3f)),
                width = rw * Mathf.Lerp(0.068f, 0.118f, Hash11(n + 4f)),
            };
        }

        /// How far the stream has run at this age.
        public static float RunLength(in Stream stream, float age)
        {
            return stream.maxLength * (1f - Mathf.Exp(-Mathf.Max(age, 0f) / stream.tau));
        }

        /// Drops released so far (the integer part) — the fraction is how swollen
        /// the bead at the tip is, which the shader draws.
        public static float DropProgress(in Stream stream, float age)
        {
            float t0 = 2.5f * stream.tau;
            float wetAge = Mathf.Min(age, WET_SECONDS);
            return wetAge > t0 ? DROP_RATE * Mathf.Sqrt(wetAge - t0) : 0f;
        }

        /// The tip of a stream in the decal's local space (sprite units = UV - 0.5).
        public static Vector2 TipLocal(in Stream stream, Vector2 runDirection, float age)
        {
            var across = new Vector2(-runDirection.y, runDirection.x);
            return runDirection * (stream.start + RunLength(stream, age)) + across * stream.lateral;
        }

        /// Pack the decal state into the colour to ASSIGN to the renderer.
        ///
        /// THE PROJECT IS IN LINEAR COLOUR SPACE, and Unity converts a
        /// SpriteRenderer's colour from sRGB to linear before the GPU sees it. A
        /// colour is normally a colour, so that is invisible — but these channels
        /// are NUMBERS, and the conversion scrambled every one: the streams count
        /// decoded as 0 (a face cut drew as a spot the size of the whole face), the
        /// run direction bent, the age shrank. So the wanted values are pushed
        /// through the INVERSE transform here, and the GPU receives exactly
        /// EncodeRaw. Alpha is never converted and is passed straight through.
        public static Color Encode(float age, Vector2 runDirection, int seed, int streams, float strength)
        {
            Color raw = EncodeRaw(age, runDirection, seed, streams, strength);
            if (QualitySettings.activeColorSpace != ColorSpace.Linear)
            {
                return raw;
            }
            return new Color(Mathf.LinearToGammaSpace(raw.r), Mathf.LinearToGammaSpace(raw.g),
                             Mathf.LinearToGammaSpace(raw.b), raw.a);
        }

        /// The values the SHADER must receive. See the class comment.
        public static Color EncodeRaw(float age, Vector2 runDirection, int seed, int streams, float strength)
        {
            float angle = Mathf.Atan2(runDirection.y, runDirection.x) / (2f * Mathf.PI);
            angle -= Mathf.Floor(angle);
            int packed = Mathf.Clamp(seed, 0, SEED_COUNT - 1) + SEED_COUNT * Mathf.Clamp(streams, 0, MAX_STREAMS);
            return new Color(
                Mathf.Sqrt(Mathf.Clamp01(age / AGE_RANGE)),
                angle,
                packed / 255f,
                Mathf.Clamp01(strength));
        }

        /// Inverse of EncodeRaw, as the shader does it. Used by the test.
        public static void Decode(Color colour, out float age, out Vector2 runDirection, out int seed,
                                  out int streams, out float strength)
        {
            age = colour.r * colour.r * AGE_RANGE;
            float angle = colour.g * 2f * Mathf.PI;
            runDirection = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            int packed = Mathf.RoundToInt(colour.b * 255f);
            streams = packed / SEED_COUNT;
            seed = packed - streams * SEED_COUNT;
            strength = colour.a;
        }

        // ----------------------------------------------------------- assets

        private static Material _woundMaterial;
        private static Sprite _quadSprite;
        private static bool _woundShaderMissing;

        /// Domain reload is off: a Material from the last Play session is a dead
        /// native object and renders magenta rather than erroring.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ClearOnPlaySessionStart()
        {
            _woundMaterial = null;
            _quadSprite = null;
            _woundShaderMissing = false;
        }

        /// The one material every wound decal shares, or null if the shader is not
        /// in the build — callers then fall back to the plain tinted blob.
        public static Material WoundMaterial()
        {
            if (_woundMaterial != null || _woundShaderMissing)
            {
                return _woundMaterial;
            }
            Shader shader = Shader.Find("PoSumo/BloodWound");
            if (shader == null)
            {
                shader = Resources.Load<Shader>("Shaders/PoSumo_BloodWound");
            }
            if (shader == null || !shader.isSupported)
            {
                _woundShaderMissing = true;
                Debug.LogWarning("[BLOOD] PoSumo/BloodWound unavailable — wound decals fall back to flat blobs.");
                return null;
            }
            _woundMaterial = new Material(shader) { name = "PoSumo_BloodWound", enableInstancing = true };
            return _woundMaterial;
        }

        /// A plain white 1 x 1 unit quad, pivot centred: sprite-local space is then
        /// exactly UV - 0.5, which is the space TipLocal answers in.
        /// True for a wound decal's carrier quad. The outline mask reads sprite
        /// alpha, and this quad is opaque edge to edge (the shader cuts the blood
        /// shape), so an outlined wound traced a box around the head.
        public static bool IsWoundQuad(Sprite sprite) => _quadSprite != null && sprite == _quadSprite;

        public static Sprite QuadSprite()
        {
            if (_quadSprite != null)
            {
                return _quadSprite;
            }
            const int S = 4;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point,
                name = "PoSumo_BloodQuad",
            };
            var pixels = new Color32[S * S];
            for (int pixelIndex = 0; pixelIndex < pixels.Length; pixelIndex++)
            {
                pixels[pixelIndex] = new Color32(255, 255, 255, 255);
            }
            tex.SetPixels32(pixels);
            tex.Apply();
            _quadSprite = Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), S,
                                        0, SpriteMeshType.FullRect);
            return _quadSprite;
        }
    }
}
