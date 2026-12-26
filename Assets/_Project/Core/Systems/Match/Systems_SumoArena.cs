using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace PoSumo
{
    /// Builds a raised dohyo at this object's position: a small elevated clay
    /// platform (top surface at local y=0) with tawara bales and shikiri-sen,
    /// a lower arena floor with a seated crowd on both sides (where pushed-off
    /// wrestlers land), a warm gridded backdrop, and the hanging tsuriyane roof.
    ///
    /// Scenes are BAKED: an editor pass calls Build() once and saves the
    /// children into the scene (sprites/materials become assets under
    /// Assets/_Project/Environments/Art/Generated), so every piece can be inspected and moved in the
    /// editor. At runtime Awake() only rebinds references when children
    /// already exist; an empty arena object still builds itself as before.
    public sealed partial class Systems_SumoArena : MonoBehaviour
    {
        // Widths doubled with the fighting ring. The dressing built from these
        // (roof, ridge, arena floor, crowd) is BAKED into the scene, so changing
        // them requires re-running Build() and re-saving — SetPlatformHalfWidth
        // only rescales the platform, surface, lip and tawara at runtime.
        public float ringHalfWidth = 4.9f;   // tawara position
        public float groundWidth = 11f;      // platform width (edge = +/- groundWidth/2)
        public float platformDrop = 0.6f;    // how far down the crowd floor sits
        public float floorWidth = 34f;       // lower arena floor span
        public bool showPosts = true;        // tawara + dressing on/off
        public bool deluxe = false;          // full-stadium dressing (SCN_SUMO)
        [Tooltip("Dohyo top-surface friction. Clay is 0.9; the training referee still randomises this per round.")]
        public float surfaceFriction = 0.9f;

        // Tawara bales, kept so width changes reposition them: (transform, side, index).
        private struct TawaraRef { public Transform t; public int side; public int index; }

        /// The crowd-level floor below the dohyo. Both referees hand it to each
        /// fighter's Sensor_HeadContact: a head landing on THIS collider is the
        /// ring-out (2026-08-26). Bound by Build() and by RebindBaked() by name.
        public Collider2D FloorCollider { get; private set; }
        private readonly List<TawaraRef> _tawara = new List<TawaraRef>();
        private Transform _platform, _surface, _baseLip, _topDeck;
        private Transform _shikiriLeft, _shikiriRight;
        private float _currentHalf = -1f;

        /// The dohyo's CURRENT half-width in metres. Anything drawn against the
        /// mat edge has to read this rather than keep its own copy: the manager
        /// sizes the mat from GameTuning after the fighters are built, the
        /// walk-in widens it, and the engage contracts it again.
        public float CurrentHalfWidth => _currentHalf > 0f ? _currentHalf : groundWidth * 0.5f;

        private static readonly Dictionary<string, Sprite> RuntimeSprites = new Dictionary<string, Sprite>();

        /// Physically resizes the dohyo to the given half-width: platform
        /// visuals AND collider change together, and the tawara ride the
        /// moving edge. Used by the training referee's per-round platform
        /// width randomization.
        /// Below this half-width (metres) the mat is WITHDRAWN outright instead
        /// of surviving as a clamp-sized sliver: the platform collider is
        /// disabled and the clay visuals hidden, so anything still balanced on
        /// it drops onto the arena floor and the existing ring-out rules —
        /// foot-below-mat and any-part-floor-contact — end the round physically.
        ///
        /// WHY. The old floor clamp at 0.1 left a 20 cm pillar, and OutOfRing is
        /// purely vertical: two fighters clinched on top of it form a stable
        /// arch, nobody's foot ever goes below the mat surface, the clock is
        /// off, and the round simply cannot end. Measured in play as a permanent
        /// stall with both fighters "floating" over the crowd.
        private const float VANISH_HALF = 0.12f;

        // Shikiri-sen: the two start lines, metres from ring centre / long / deep.
        private const float SHIKIRI_OFFSET = 0.35f;
        private const float SHIKIRI_WIDTH = 0.25f;
        private const float SHIKIRI_DEPTH = 0.03f;

        public void SetPlatformHalfWidth(float half)
        {
            half = Mathf.Clamp(half, 0f, groundWidth * 0.5f);
            bool vanishNow = half < VANISH_HALF;
            bool vanishWas = _currentHalf >= 0f && _currentHalf < VANISH_HALF;
            // Skip only when the change is invisible AND does not cross the
            // vanish boundary — the boundary itself is always applied.
            if (vanishNow == vanishWas && Mathf.Abs(half - _currentHalf) < 0.0005f) return;
            _currentHalf = half;

            float width = Mathf.Max(0.02f, half * 2f);
            if (_platform != null)
            {
                _platform.localScale = new Vector3(width, platformDrop, 1f);
                // THE SUPPORT. Disabled when the clay is gone — that is the whole
                // mechanic: withdraw the floor, let gravity be the referee. Every
                // caller that re-widens the mat (round reset, walk-in widen,
                // training randomization) comes back through here above the
                // threshold, so the floor re-arms itself for free.
                var support = _platform.GetComponent<BoxCollider2D>();
                if (support != null) support.enabled = !vanishNow;
                var supportRenderer = _platform.GetComponent<SpriteRenderer>();
                if (supportRenderer != null) supportRenderer.enabled = !vanishNow;
            }
            if (_surface != null)
            {
                _surface.localScale = new Vector3(width, 0.08f, 1f);
                _surface.gameObject.SetActive(!vanishNow);
            }
            if (_baseLip != null)
            {
                _baseLip.localScale = new Vector3(width + 0.7f, 0.16f, 1f);
                _baseLip.gameObject.SetActive(!vanishNow);
            }
            if (_topDeck != null)
            {
                _topDeck.localScale = new Vector3(width, 0.28f, 1f);
                _topDeck.gameObject.SetActive(!vanishNow);
            }

            // The start lines are paint on the clay, so they go when the clay
            // under them does. Renderer-only objects: nothing physical changes.
            bool linesOnClay = half >= SHIKIRI_OFFSET + SHIKIRI_WIDTH * 0.5f;
            if (_shikiriLeft != null) _shikiriLeft.gameObject.SetActive(linesOnClay);
            if (_shikiriRight != null) _shikiriRight.gameObject.SetActive(linesOnClay);

            EnsureTawaraBands(half);
            if (vanishNow) return;   // no clay left — the bales went with it

            float tawaraHalf = half - 0.3f; // bales stay on the clay, at the edge
            for (int tawaraIndex = 0; tawaraIndex < _tawara.Count; tawaraIndex++)
            {
                var r = _tawara[tawaraIndex];
                var p = r.t.localPosition;
                r.t.localPosition = new Vector3(r.side * (tawaraHalf - r.index * 0.24f), p.y, p.z);
            }
        }

        // --- Sprite / material sources ------------------------------------
        // Edit mode: every generated texture is written to Assets/_Project/Environments/Art/Generated
        // and referenced as a real asset, so baked scenes survive reload.
        // Play mode (unbaked fallback): generated in memory and cached.

        private static Sprite SourceSprite(string name, float ppu, bool repeat, Vector2 pivot, System.Func<Texture2D> gen)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                const string dir = "Assets/_Project/Environments/Art/Generated";
                string path = $"{dir}/{name}.png";
                var existing = AssetDatabase.LoadAssetAtPath<Sprite>(path);
                if (existing != null) return existing;
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllBytes(path, gen().EncodeToPNG());
                AssetDatabase.ImportAsset(path);
                var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                importer.textureType = TextureImporterType.Sprite;
                importer.spritePixelsPerUnit = ppu;
                importer.wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                importer.mipmapEnabled = false;
                var settings = new TextureImporterSettings();
                importer.ReadTextureSettings(settings);
                settings.spriteMeshType = SpriteMeshType.FullRect;
                settings.spriteAlignment = (int)SpriteAlignment.Custom;
                settings.spritePivot = pivot;
                importer.SetTextureSettings(settings);
                importer.SaveAndReimport();
                return AssetDatabase.LoadAssetAtPath<Sprite>(path);
            }
#endif
            if (RuntimeSprites.TryGetValue(name, out var cached) && cached != null) return cached;
            var tex = gen();
            if (repeat) tex.wrapMode = TextureWrapMode.Repeat;
            var sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), pivot, ppu,
                                       0, SpriteMeshType.FullRect);
            RuntimeSprites[name] = sprite;
            return sprite;
        }

        private static PhysicsMaterial2D SourcePhysMat(string name, float friction, float bounciness)
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                const string dir = "Assets/_Project/Environments/Art/Generated";
                string path = $"{dir}/{name}.physicsMaterial2D";
                var existing = AssetDatabase.LoadAssetAtPath<PhysicsMaterial2D>(path);
                if (existing != null) return existing;
                System.IO.Directory.CreateDirectory(dir);
                var created = new PhysicsMaterial2D(name) { friction = friction, bounciness = bounciness };
                AssetDatabase.CreateAsset(created, path);
                return created;
            }
#endif
            return new PhysicsMaterial2D(name) { friction = friction, bounciness = bounciness };
        }

        // Runtime-owned copy of the platform material. Created on first use and
        // reused, so repeated friction changes cost nothing and leak nothing.
        private PhysicsMaterial2D _platformMatInstance;

        /// Sets the dohyo top-surface friction: the training referee's per-round
        /// domain randomization, and the game's one-time apply from GameTuning.
        ///
        /// Mutates an INSTANCE, never the material it was given. In a baked scene
        /// col.sharedMaterial is the project asset Ground_Clay.physicsMaterial2D,
        /// and writing through to it edited the asset itself — during Play mode,
        /// where asset edits are not reverted on exit. That is not theoretical:
        /// Build() writes that asset at the component default 0.9, yet it is
        /// committed at 0.55, which is GameTuning.surfaceFriction, arrived at via
        /// this method.
        public void SetSurfaceFriction(float friction)
        {
            surfaceFriction = friction;
            if (_platform == null) return;
            var col = _platform.GetComponent<BoxCollider2D>();
            if (col == null) return;
#if UNITY_EDITOR
            // Edit mode keeps the shared asset on the collider: Build() bakes that
            // reference into the scene, and swapping in a scene-local instance
            // here would leave the saved scene pointing at nothing after reload.
            // Only Build() authors the material outside Play mode.
            if (!Application.isPlaying) return;
#endif

            if (_platformMatInstance == null)
            {
                _platformMatInstance = new PhysicsMaterial2D("Ground_Clay_Runtime")
                {
                    bounciness = col.sharedMaterial != null ? col.sharedMaterial.bounciness : 0f,
                };
            }
            _platformMatInstance.friction = friction;
            col.sharedMaterial = _platformMatInstance;
        }

        private void OnDestroy()
        {
            // Script-created, so nothing else will ever collect it.
            if (_platformMatInstance != null) Destroy(_platformMatInstance);
            if (_tawaraMatInstance != null) Destroy(_tawaraMatInstance);
        }

        [Tooltip("Width in metres of the slick tawara band at each rim. 0 disables it.")]
        public float tawaraBandWidth = 0.7f;
        [Tooltip("Friction inside the tawara band.")]
        public float tawaraFriction = 0.18f;
        [Tooltip("Metres the band's top stands above the clay. Written by both referees from GameTuning.tawaraHeight.")]
        public float tawaraHeight = 0.005f;

        private Transform _bandLeft, _bandRight;
        private PhysicsMaterial2D _tawaraMatInstance;

        /// The band material, resolved once. In edit mode this is the shared
        /// project asset (so a baked scene keeps referencing it); at runtime it is
        /// a single owned instance whose friction tracks tawaraFriction.
        private PhysicsMaterial2D TawaraMaterial()
        {
            if (_tawaraMatInstance != null)
            {
                _tawaraMatInstance.friction = tawaraFriction;
                return _tawaraMatInstance;
            }
            PhysicsMaterial2D material = SourcePhysMat("Ground_Tawara", tawaraFriction, 0f);
#if UNITY_EDITOR
            if (!Application.isPlaying) return material;   // the shared asset
#endif
            _tawaraMatInstance = material;
            return _tawaraMatInstance;
        }

        /// The bales, as physics rather than decoration.
        ///
        /// A fighter driven to the rim used to plant on the same 0.9-friction clay
        /// as the middle of the ring and simply stop, which is a large part of why
        /// ring-outs never happened. These two strips sit 5 mm proud of the clay at
        /// each edge, so a foot that reaches them contacts the slick material first
        /// and the fighter slides out instead of gripping.
        public void EnsureTawaraBands(float half)
        {
            // No clay, no bales: the vanish path hides them with the mat, and
            // they come back on the next call above the threshold.
            if (half < VANISH_HALF)
            {
                if (_bandLeft != null) _bandLeft.gameObject.SetActive(false);
                if (_bandRight != null) _bandRight.gameObject.SetActive(false);
                return;
            }
            if (tawaraBandWidth <= 0.001f)
            {
                if (_bandLeft != null) _bandLeft.gameObject.SetActive(false);
                if (_bandRight != null) _bandRight.gameObject.SetActive(false);
                return;
            }
            _bandLeft = Band(_bandLeft, "TawaraBandLeft", -1f, half);
            _bandRight = Band(_bandRight, "TawaraBandRight", 1f, half);
        }

        private Transform Band(Transform existing, string name, float side, float half)
        {
            Transform t = existing;
            if (t == null)
            {
                Transform found = transform.Find(name);
                if (found != null)
                {
                    t = found;
                }
                else
                {
                    var go = new GameObject(name);
                    go.transform.SetParent(transform, false);
                    var col = go.AddComponent<BoxCollider2D>();
                    col.size = Vector2.one;
                    t = go.transform;
                }
            }
            t.gameObject.SetActive(true);

            var box = t.GetComponent<BoxCollider2D>();
            if (box != null)
            {
                // Resolved ONCE and cached. At runtime SourcePhysMat takes the
                // `new PhysicsMaterial2D` branch, so calling it per band per call
                // allocated two native objects every time the referee randomized
                // the platform width — every round, per arena, per worker, none of
                // them ever collected in a headless env that never reloads a scene.
                box.sharedMaterial = TawaraMaterial();
            }
            // Centred on the outer band, top edge 5 mm above the clay so it wins the
            // contact against the platform collider it overlaps.
            float centre = side * (half - tawaraBandWidth * 0.5f);
            t.localScale = new Vector3(tawaraBandWidth, 0.08f, 1f);
            t.localPosition = new Vector3(centre, tawaraHeight - 0.04f, 0.01f);
            return t;
        }

        private static Sprite Box() => SourceSprite("Box", 4f, false, new Vector2(0.5f, 0.5f), () =>
        {
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            var px = new Color[16];
            for (int index = 0; index < 16; index++) px[index] = Color.white;
            tex.SetPixels(px);
            tex.Apply();
            return tex;
        });

        private static Sprite Circle() => SourceSprite("Circle", 64f, false, new Vector2(0.5f, 0.5f), () =>
        {
            const int S = 64;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false);
            float r = S / 2f - 1f;
            for (int rowIndex = 0; rowIndex < S; rowIndex++)
                for (int columnIndex = 0; columnIndex < S; columnIndex++)
                {
                    float d = Vector2.Distance(new Vector2(columnIndex + 0.5f, rowIndex + 0.5f), new Vector2(S / 2f, S / 2f));
                    tex.SetPixel(columnIndex, rowIndex, d <= r ? Color.white : Color.clear);
                }
            tex.Apply();
            return tex;
        });

        private Sprite NoiseSprite(Color baseColor, float amount) =>
            SourceSprite("Noise_Clay", 256f, true, new Vector2(0.5f, 0.5f), () =>
        {
            const int S = 256;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false);
            for (int rowIndex = 0; rowIndex < S; rowIndex++)
                for (int columnIndex = 0; columnIndex < S; columnIndex++)
                {
                    float n = Mathf.PerlinNoise(columnIndex * 0.11f, rowIndex * 0.11f)
                            + 0.5f * Mathf.PerlinNoise(columnIndex * 0.31f, rowIndex * 0.31f);
                    float v = 1f + (n / 1.5f - 0.5f) * 2f * amount;
                    tex.SetPixel(columnIndex, rowIndex, new Color(baseColor.r * v, baseColor.g * v, baseColor.b * v, 1f));
                }
            tex.Apply();
            return tex;
        });

        /// Back-wall gradient, brightened on 2026-08-25 from (0.09,0.06,0.07) top /
        /// (0.25,0.17,0.13) bottom.
        ///
        /// The old values made the hall read as a black void behind a lit ring, and
        /// no light setting could rescue it: the wall's own texture was 0.06-0.25,
        /// so even a global of 1.05 left it under a quarter brightness. A tint
        /// cannot fix it either — `SpriteRenderer.color` is a multiplier capped at
        /// 1, and the wall was already tinted ~0.97 white.
        ///
        /// Kept clearly darker than the fighters (whose limbs sit around 0.6-0.9)
        /// so the eye still goes to the bout, and warm rather than neutral so it
        /// reads as a wooden hall under lantern light.
        private static readonly Color WALL_TOP = new Color(0.20f, 0.16f, 0.17f);
        private static readonly Color WALL_BOTTOM = new Color(0.46f, 0.36f, 0.29f);

        private static Sprite GradientSprite(Color top, Color bottom) =>
            SourceSprite(WALL_SPRITE, 128f, false, new Vector2(0.5f, 0.5f),
                         () => GradientTexture(top, bottom));

        private const string WALL_SPRITE = "WallGradient";

        private static Texture2D GradientTexture(Color top, Color bottom)
        {
            // 4 texels wide: it is a vertical gradient, there is nothing to store
            // across it. That makes the SPRITE 4/128 = 0.031 units wide, which is
            // why the wall is sized through SizeToMetres and never by writing a
            // width straight into localScale.
            const int S = 128;
            var tex = new Texture2D(4, S, TextureFormat.RGBA32, false);
            for (int rowIndex = 0; rowIndex < S; rowIndex++)
            {
                var c = Color.Lerp(bottom, top, (float)rowIndex / (S - 1));
                for (int columnIndex = 0; columnIndex < 4; columnIndex++) tex.SetPixel(columnIndex, rowIndex, c);
            }
            tex.Apply();
            return tex;
        }

        /// Scales a renderer's transform so its sprite covers `width` x `height`
        /// metres, whatever size the sprite itself is.
        ///
        /// Every Box-style piece of dressing here is a one-unit sprite, so writing
        /// metres into localScale is right for all of them — and wrong for the
        /// wall, whose gradient is 0.031 units wide. Scaled to `floorWidth` (34)
        /// that way, the "back wall" rendered as a strip **1.06 m wide**
        /// (measured live 2026-10-04: bounds 1.06 x 12.0): one hard-edged column
        /// of warm light behind the fighters, with the camera's clear colour
        /// either side of it. That is the real reason the hall read as a void,
        /// and why the placeholder grid was the only thing that appeared to be
        /// behind the fight at all.
        private static void SizeToMetres(SpriteRenderer renderer, float width, float height)
        {
            Vector2 unit = renderer.sprite != null ? (Vector2)renderer.sprite.bounds.size : Vector2.one;
            renderer.transform.localScale = new Vector3(
                width / Mathf.Max(0.0001f, unit.x), height / Mathf.Max(0.0001f, unit.y), 1f);
        }

#if UNITY_EDITOR
        /// Editor-only: rewrite the baked `WallGradient.png` from the current
        /// constants, in place.
        ///
        /// SourceSprite hands back an EXISTING asset untouched, so a change to
        /// WALL_TOP / WALL_BOTTOM never reaches disk on its own.
        /// The bytes are overwritten rather than the file re-created so the
        /// `.meta` — GUID, sprite import settings, atlas membership — survives
        /// and every baked reference keeps resolving. Called by
        /// PoSumo -> Rebuild Arena (FULL) before it rebuilds.
        public static void RegenerateWallGradient()
        {
            string path = $"Assets/_Project/Environments/Art/Generated/{WALL_SPRITE}.png";
            if (!System.IO.File.Exists(path))
            {
                return;   // first bake: SourceSprite will create and import it
            }
            Texture2D tex = GradientTexture(WALL_TOP, WALL_BOTTOM);
            System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
            DestroyImmediate(tex);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }
#endif

        private static Sprite ConeSprite() =>
            SourceSprite("SpotCone", 128f, false, new Vector2(0.5f, 0f), () =>
        {
            const int S = 128;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false);
            for (int rowIndex = 0; rowIndex < S; rowIndex++)
                for (int columnIndex = 0; columnIndex < S; columnIndex++)
                {
                    // Triangle widening toward the bottom, soft edges, fades upward.
                    float ny = (float)rowIndex / (S - 1);              // 0 bottom, 1 top
                    float halfW = Mathf.Lerp(0.5f, 0.06f, ny);  // wide at bottom
                    float dx = Mathf.Abs((float)columnIndex / (S - 1) - 0.5f);
                    float a = dx < halfW ? (1f - dx / halfW) * (1f - ny) : 0f;
                    tex.SetPixel(columnIndex, rowIndex, new Color(1f, 0.95f, 0.8f, a * 0.16f));
                }
            tex.Apply();
            return tex;
        });

        private Sprite GridSprite() =>
            SourceSprite(deluxe ? "Grid_Deluxe" : "Grid_Plain", 100f, true, new Vector2(0.5f, 0.5f), () =>
        {
            const int PX = 500;
            var tex = new Texture2D(PX, PX, TextureFormat.RGBA32, false);
            var bg = deluxe ? new Color(0f, 0f, 0f, 0f) : new Color(0.17f, 0.13f, 0.12f, 1f);
            var thin = deluxe ? new Color(0.62f, 0.54f, 0.45f, 0.38f) : new Color(0.24f, 0.19f, 0.17f, 1f);
            var heavy = deluxe ? new Color(0.75f, 0.65f, 0.52f, 0.55f) : new Color(0.36f, 0.29f, 0.25f, 1f);
            for (int rowIndex = 0; rowIndex < PX; rowIndex++)
                for (int columnIndex = 0; columnIndex < PX; columnIndex++)
                {
                    bool heavyLine = columnIndex < 3 || rowIndex < 3 || columnIndex >= PX - 3 || rowIndex >= PX - 3;
                    bool thinLine = (columnIndex % 100) < 2 || (rowIndex % 100) < 2;
                    tex.SetPixel(columnIndex, rowIndex, heavyLine ? heavy : (thinLine ? thin : bg));
                }
            tex.Apply();
            return tex;
        });

        private void Awake()
        {
            // Baked scene: the children already exist in the editor — only
            // rebind the references SetVisualRing needs.
            if (transform.childCount > 0)
            {
                RebindBaked();
                ApplyLitMaterial();
                ApplyPaintedLightVisibility();
                return;
            }
            Build();
            ApplyLitMaterial();
            ApplyPaintedLightVisibility();
        }

        /// Painted-on light: the two "Spotlight" cone sprites over the ring and the
        /// five "LanternHalo" glows under the roof. They are scenery, not lights —
        /// soft alpha quads that stand in for a beam and a bulb bloom.
        ///
        /// The two Spotlight cones are RETIRED — hidden unconditionally, the rig's
        /// real lights replace them. Together with the key volumetric they were the
        /// "giant light in the middle of the scene": 3.4 x 6.2 alpha quads at
        /// sortingOrder -2, cast from a roof the gameplay framing never actually
        /// shows, washing out the mat and the crowd behind them. The five
        /// LanternHalo glows stay — they are small, they sit on the lantern sprites
        /// that justify them, and they are not what was complained about.
        ///
        /// Disabled rather than destroyed, and matched by NAME rather than by a
        /// flag, because the arena scenes are BAKED: these children are saved into
        /// SCN_SUMO, so gating them inside Build() would do nothing — Build does not
        /// run on a baked scene. Same reason the switch has to be applied after
        /// RebindBaked as well as after Build.
        private void ApplyPaintedLightVisibility()
        {
            foreach (Transform child in transform)
            {
                if (child.name == "Spotlight")
                {
                    // Retired painted cones — see above. Never shown.
                    child.gameObject.SetActive(false);
                }
                else if (child.name == "LanternHalo")
                {
                    child.gameObject.SetActive(true);
                }
            }
        }

        /// Put every renderer the ARENA owns onto the lit material so the 2D light
        /// rig reaches the dohyo, crowd and backdrop.
        ///
        /// Systems_ArenaLighting used to do this by sweeping every SpriteRenderer in
        /// the scene, which meant it also claimed renderers it did not own — the
        /// wrestlers' body materials and the light shafts both got overwritten, and
        /// each needed an exception carved out. Scoped to this subtree, the arena
        /// owns its own look and nothing else has to defend against it.
        private void ApplyLitMaterial()
        {
            Material lit = Systems_ArenaLighting.LitSpriteMaterial();
            if (lit == null)
            {
                return;
            }
            var renderers = GetComponentsInChildren<SpriteRenderer>(true);
            for (int rendererIndex = 0; rendererIndex < renderers.Length; rendererIndex++)
            {
                renderers[rendererIndex].sharedMaterial = lit;
            }
        }

        private void RebindBaked()
        {
            _tawara.Clear();
            _currentHalf = groundWidth * 0.5f;
            foreach (Transform child in transform)
            {
                string n = child.name;
                if (n.StartsWith("TawaraLeft"))
                {
                    _tawara.Add(new TawaraRef { t = child, side = -1, index = n[n.Length - 1] - '0' });
                }
                else if (n.StartsWith("TawaraRight"))
                {
                    _tawara.Add(new TawaraRef { t = child, side = 1, index = n[n.Length - 1] - '0' });
                }
                else if (n == "ArenaFloor") FloorCollider = child.GetComponent<Collider2D>();
                else if (n == "DohyoPlatform") _platform = child;
                else if (n == "ClaySurface") _surface = child;
                else if (n == "DohyoBase") _baseLip = child;
                else if (n == "DohyoTopDeck") _topDeck = child;
                else if (n == "ShikiriLeft") _shikiriLeft = child;
                else if (n == "ShikiriRight") _shikiriRight = child;
                // The wall is NOT re-assigned here any more. It used to be handed
                // a runtime-generated gradient on every load so that WALL_TOP /
                // WALL_BOTTOM were editable without a re-bake — which took the
                // wall out of ArenaAtlas (a draw call of its own) for a colour
                // that changes about once a quarter. The baked sprite is the
                // atlas one; RegenerateWallGradient + Rebuild Arena (FULL) is how
                // a colour change reaches it.
                //
                // The grid still is: only the non-deluxe arenas carry one now,
                // and those are the training scenes nobody re-bakes.
                else if (n == "Grid")
                {
                    var gridRenderer = child.GetComponent<SpriteRenderer>();
                    if (gridRenderer != null) gridRenderer.sprite = GridSprite();
                }
            }
            if (_topDeck == null)
            {
                BuildTopDeck(new Color(0.8f, 0.66f, 0.47f));
            }
        }

        /// Builds the visual-only 2.5D foreshortened clay top deck and back tawara arc.
        /// Safe to call from both Build() and RebindBaked() so already-baked scenes
        /// (SCN_SUMO) display the deck immediately with zero collider changes.
        private void BuildTopDeck(Color clayLight)
        {
            // Solid 2.5D foreshortened clay top plane (zero collider change): uses Box()
            // with exact localScale so width/height always match the live mat edge.
            const float deckHeight = 0.28f;
            var topDeck = new GameObject("DohyoTopDeck");
            _topDeck = topDeck.transform;
            topDeck.transform.SetParent(transform, false);
            topDeck.transform.localPosition = new Vector3(0f, deckHeight * 0.5f, 0f);
            topDeck.transform.localScale = new Vector3(groundWidth, deckHeight, 1f);
            var tdsr = topDeck.AddComponent<SpriteRenderer>();
            tdsr.sprite = Box();
            // Slightly deeper warm clay than the front lip so the deck recedes in perspective.
            tdsr.color = new Color(clayLight.r * 0.80f, clayLight.g * 0.78f, clayLight.b * 0.74f, 1f);
            tdsr.sortingOrder = -5;

            // Flush rear tawara rim along the back edge of the deck.
            var backArc = new GameObject("DohyoBackArc");
            backArc.transform.SetParent(topDeck.transform, false);
            backArc.transform.localPosition = new Vector3(0f, 0.46f, 0f);
            backArc.transform.localScale = new Vector3(1.005f, 0.14f, 1f);
            var basr = backArc.AddComponent<SpriteRenderer>();
            basr.sprite = Box();
            basr.color = new Color(0.56f, 0.47f, 0.28f, 0.92f);
            basr.sortingOrder = -4;
        }
    }
}
