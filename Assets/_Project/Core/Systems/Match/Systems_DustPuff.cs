using UnityEngine;

namespace PoSumo
{
    /// All arena particles, on four pooled ParticleSystems: clay dust, sweat
    /// spray, the ceremonial salt throw, and a slow ambient haze over the dohyo.
    ///
    /// This used to instantiate one GameObject with its own SpriteRenderer PER
    /// PARTICLE and Destroy it a third of a second later — up to 18 allocations
    /// and 18 destroys per shove, in the middle of the fight, which is exactly the
    /// churn .claude/rules/performance.md exists to prevent. The public Burst()
    /// signature is unchanged so Systems_ImpactFx and every other caller keeps
    /// working; only the machinery behind it is different.
    ///
    /// Self-instantiating: the first call to any of the static entry points builds
    /// the systems. Particles run on SCALED time on purpose — dust hanging in the
    /// air during a slow-mo finish is most of why the slow-mo reads as impact.
    public sealed class Systems_DustPuff : MonoBehaviour
    {
        private static Systems_DustPuff _instance;
        private static bool _quitting;

        private ParticleSystem _dust;
        private ParticleSystem _sweat;
        private ParticleSystem _salt;
        private ParticleSystem _haze;
        private ParticleSystem _blood;
        private ParticleSystem _spark;
        private static Texture2D _puffTexture;
        private static Material _particleMaterial;
        private static Material _bloodDropletMaterial;
        private static bool _bloodDropletShaderMissing;

        /// Multiplier on burst counts and particle caps. 1 everywhere except the
        /// desktop quality tier (Systems_DesktopFx), which raises it — Android's
        /// particle budget is never touched.
        private static float _density = 1f;
        private readonly System.Collections.Generic.List<ParticleSystem> _scaledSystems =
            new System.Collections.Generic.List<ParticleSystem>();
        private readonly System.Collections.Generic.List<int> _baseCaps =
            new System.Collections.Generic.List<int>();

        /// Enter Play Mode domain reload is disabled in this project, so a static
        /// instance survives into the next Play session pointing at a destroyed
        /// object. Same treatment as Systems_TournamentState.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ClearOnPlaySessionStart()
        {
            _instance = null;
            _quitting = false;
            _density = 1f;
            // The cached material and texture are native objects owned by a dead
            // session. Holding them would hand the next session a destroyed
            // Material, which renders as magenta rather than erroring.
            _particleMaterial = null;
            _puffTexture = null;
            _bloodDropletMaterial = null;
            _bloodDropletShaderMissing = false;
        }

        private static Systems_DustPuff Instance
        {
            get
            {
                if (_quitting || !Application.isPlaying)
                {
                    return null;
                }
                if (_instance == null)
                {
                    var go = new GameObject("ArenaParticles");
                    _instance = go.AddComponent<Systems_DustPuff>();
                }
                return _instance;
            }
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;

            _dust = BuildDust();
            _sweat = BuildSweat();
            _salt = BuildSalt();
            _haze = BuildHaze();
            _blood = BuildBlood();
            _spark = BuildSpark();
        }

        private void OnApplicationQuit() => _quitting = true;

        /// Raise (never lower below 1) the burst density and particle caps.
        /// Applies to the live systems at once and to any built later.
        public static void SetDensity(float scale)
        {
            _density = Mathf.Clamp(scale, 1f, 4f);
            if (_instance != null)
            {
                _instance.ApplyDensity();
            }
        }

        private void ApplyDensity()
        {
            for (int systemIndex = 0; systemIndex < _scaledSystems.Count; systemIndex++)
            {
                ParticleSystem system = _scaledSystems[systemIndex];
                if (system == null)
                {
                    continue;
                }
                ParticleSystem.MainModule main = system.main;
                main.maxParticles = Mathf.RoundToInt(_baseCaps[systemIndex] * _density);
            }
        }

        private static int Dense(int count) => Mathf.Max(count, Mathf.RoundToInt(count * _density));

        private void OnDestroy()
        {
            if (_instance == this)
            {
                _instance = null;
            }
        }

        // ---------------------------------------------------------------- API

        /// Clay dust at an impact point. Count is the old parameter and still
        /// means "roughly how hard was this".
        public static void Burst(Vector3 position, int count = 14)
        {
            Systems_DustPuff instance = Instance;
            if (instance == null || instance._dust == null)
            {
                return;
            }
            instance._dust.Emit(MakeParams(position, 0.22f), Dense(count));
        }

        /// Sweat flung off a body that just took a hit. Brighter, faster and much
        /// shorter-lived than dust, so the two read as different materials.
        public static void SweatSpray(Vector3 position, Vector2 direction, int count = 6)
        {
            Systems_DustPuff instance = Instance;
            if (instance == null || instance._sweat == null)
            {
                return;
            }
            var emitParams = MakeParams(position, 0.06f);
            Vector2 unit = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector2.up;
            emitParams.velocity = new Vector3(unit.x, unit.y + 0.6f, 0f) * Random.Range(1.4f, 2.6f);
            emitParams.applyShapeToPosition = true;
            instance._sweat.Emit(emitParams, Dense(count));
        }

        /// The "that landed" burst: a hot core plus a ring of shards thrown out
        /// from the contact point. Fired by Systems_ImpactFx only for hits that
        /// beat the running average, so seeing one MEANS something — which is the
        /// entire point of it being a separate system from Burst().
        ///
        /// Two parts, because one alone does not read as an impact:
        /// - the CORE is a handful of big, near-stationary blobs that expand hard
        ///   over ~0.15 s. Expansion is what the eye reads as force; a bright dot
        ///   that merely fades reads as a light being switched off.
        /// - the SHARDS are an evenly-spaced ring, not random angles. Random
        ///   angles clump, and a clumped ring reads as spray rather than a burst.
        ///   The ring is then skewed along `direction` so the blow has a heading
        ///   instead of being an omnidirectional firework.
        ///
        /// No gravity and a very short life on purpose: this is a flash, not
        /// debris. Anything that hangs in the air is dust's job, and dust is
        /// already emitted at the same point by the same hit.
        public static void ImpactFlash(Vector3 position, Vector2 direction, float strength)
        {
            Systems_DustPuff instance = Instance;
            if (instance == null || instance._spark == null)
            {
                return;
            }
            float weight = Mathf.Clamp01(strength);
            Vector2 unit = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector2.up;

            int coreCount = Dense(Mathf.RoundToInt(Mathf.Lerp(3f, 7f, weight)));
            for (int coreIndex = 0; coreIndex < coreCount; coreIndex++)
            {
                ParticleSystem.EmitParams emitParams = MakeParams(position, 0.04f);
                emitParams.velocity = Random.insideUnitCircle * Random.Range(0.2f, 0.9f);
                emitParams.startSize = Random.Range(0.17f, 0.32f) * Mathf.Lerp(0.75f, 1.3f, weight);
                emitParams.startLifetime = Random.Range(0.10f, 0.18f);
                emitParams.applyShapeToPosition = true;
                instance._spark.Emit(emitParams, 1);
            }

            int shardCount = Dense(Mathf.RoundToInt(Mathf.Lerp(10f, 26f, weight)));
            float shardSpeed = Mathf.Lerp(3.5f, 9f, weight);
            for (int shardIndex = 0; shardIndex < shardCount; shardIndex++)
            {
                float angle = (shardIndex / (float)shardCount) * Mathf.PI * 2f
                              + Random.Range(-0.12f, 0.12f);
                var radial = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                Vector2 heading = (radial + unit * 0.55f).normalized;

                ParticleSystem.EmitParams emitParams = MakeParams(position, 0.03f);
                emitParams.velocity = heading * shardSpeed * Random.Range(0.6f, 1.25f);
                emitParams.startSize = Random.Range(0.05f, 0.11f);
                emitParams.startLifetime = Random.Range(0.12f, 0.26f);
                emitParams.applyShapeToPosition = true;
                instance._spark.Emit(emitParams, 1);
            }
        }

        /// The shio-maki: a handful of purifying salt thrown up over the ring
        /// before a bout. Pure ceremony, and the single most recognisable thing
        /// sumo does.
        public static void SaltThrow(Vector3 position, float facingSign, int count = 40)
        {
            Systems_DustPuff instance = Instance;
            if (instance == null || instance._salt == null)
            {
                return;
            }
            int dense = Dense(count);
            for (int countIndex = 0; countIndex < dense; countIndex++)
            {
                var emitParams = MakeParams(position, 0.05f);
                emitParams.velocity = new Vector3(
                    facingSign * Random.Range(0.4f, 2.1f),
                    Random.Range(2.6f, 4.4f),
                    0f);
                emitParams.applyShapeToPosition = true;
                instance._salt.Emit(emitParams, 1);
            }
        }

        /// Blood from a head KO. Heavier and darker than sweat, thrown along the
        /// impact direction, and it falls fast — Systems_BodyDamage separately
        /// paints the lasting stains, because a particle cannot leave a mark.
        ///
        /// `speedScale` is what separates a spatter from a JET. An open artery is
        /// pressurised and the droplets leave in a tight, fast column; a spatter is
        /// slow and wide. At 1 the cone is the original 0.7-radian spatter at
        /// 1.5-4.5 m/s. Above 1 the droplets go faster AND the cone narrows in
        /// proportion, so a severed limb and a neck stump throw a readable arc
        /// across the mat instead of dribbling onto their own feet.
        public static void BloodSpray(Vector3 position, Vector2 direction, int count = 18,
                                      float speedScale = 1f)
        {
            Systems_DustPuff instance = Instance;
            if (instance == null || instance._blood == null)
            {
                return;
            }
            Vector2 unit = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector2.up;
            float speed = Mathf.Max(0.1f, speedScale);
            // Tighter cone the harder it is pumping, floored so even a big jet keeps
            // some spread and does not read as a single rigid line.
            float cone = Mathf.Max(0.18f, 0.7f / speed);
            for (int countIndex = 0; countIndex < count; countIndex++)
            {
                var emitParams = MakeParams(position, 0.045f);
                // Bimodal spray: ~45% fast fine translucent micro-mist, ~55% heavier
                // dark glossy arterial-to-venous droplets.
                bool mist = Random.value < 0.45f;
                float spread = Random.Range(-cone * (mist ? 1.35f : 0.95f), cone * (mist ? 1.35f : 0.95f));
                Vector2 dir = new Vector2(
                    unit.x + spread * unit.y,
                    unit.y - spread * unit.x + 0.5f).normalized;
                float baseSpeed = mist ? Random.Range(2.1f, 5.2f) : Random.Range(1.4f, 4.1f);
                emitParams.velocity = dir * baseSpeed * speed;
                emitParams.startSize = mist ? Random.Range(0.007f, 0.014f) : Random.Range(0.016f, 0.030f);
                emitParams.startColor = mist
                    ? Color.Lerp(new Color(0.76f, 0.038f, 0.032f, 0.78f), new Color(0.52f, 0.018f, 0.020f, 0.66f), Random.value)
                    : Color.Lerp(new Color(0.58f, 0.016f, 0.018f, 0.96f), new Color(0.28f, 0.007f, 0.010f, 0.98f), Random.value);
                emitParams.applyShapeToPosition = true;
                instance._blood.Emit(emitParams, 1);
            }
        }

        /// One drop letting go — off the bead at the end of a running wound
        /// (Systems_BodyDamage). Same particle system as the spray, so it falls
        /// under the same gravity, stretches as it speeds up, splashes where it
        /// lands and leaves a stain on the clay or on whoever it hits.
        public static void BloodDrip(Vector3 position, Vector2 velocity, float size)
        {
            Systems_DustPuff instance = Instance;
            if (instance == null || instance._blood == null)
            {
                return;
            }
            var emitParams = new ParticleSystem.EmitParams
            {
                position = position,
                velocity = velocity,
                startSize = size,
                startLifetime = 1.6f,
                applyShapeToPosition = false,
            };
            instance._blood.Emit(emitParams, 1);
        }

        /// Position and size the standing haze to match the arena.
        public static void ConfigureHaze(Vector3 center, float halfWidth)
        {
            Systems_DustPuff instance = Instance;
            if (instance == null || instance._haze == null)
            {
                return;
            }
            instance._haze.transform.position = center;
            ParticleSystem.ShapeModule shape = instance._haze.shape;
            shape.scale = new Vector3(halfWidth * 2.4f, 1.6f, 1f);
        }

        private static ParticleSystem.EmitParams MakeParams(Vector3 position, float spread)
        {
            return new ParticleSystem.EmitParams
            {
                position = position + new Vector3(
                    Random.Range(-spread, spread),
                    Random.Range(0f, spread),
                    0f),
                applyShapeToPosition = true,
            };
        }

        // ------------------------------------------------------------- Build

        /// A soft radial puff. One 32x32 texture shared by all four systems, so
        /// they batch into a single draw call.
        private static Texture2D PuffTexture()
        {
            if (_puffTexture != null)
            {
                return _puffTexture;
            }
            const int S = 32;
            _puffTexture = new Texture2D(S, S, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = "PoSumo_Puff",
            };
            var center = new Vector2(S * 0.5f, S * 0.5f);
            float radius = S * 0.5f;
            for (int rowIndex = 0; rowIndex < S; rowIndex++)
            {
                for (int columnIndex = 0; columnIndex < S; columnIndex++)
                {
                    float d = Vector2.Distance(new Vector2(columnIndex + 0.5f, rowIndex + 0.5f), center) / radius;
                    float a = Mathf.Clamp01(1f - d);
                    _puffTexture.SetPixel(columnIndex, rowIndex, new Color(1f, 1f, 1f, a * a));
                }
            }
            _puffTexture.Apply();
            return _puffTexture;
        }

        /// Sprites/Default, deliberately NOT "Universal Render Pipeline/Particles/
        /// Unlit". The URP particle shader defaults to an OPAQUE surface type, so
        /// every particle rendered as a hard cream rectangle with its soft alpha
        /// ignored — the dust looked like falling cardboard. Switching that shader
        /// to transparent at runtime means poking _Surface, _Blend, the render
        /// queue and three keywords and hoping they stay stable across URP
        /// versions. Sprites/Default is alpha-blended by definition, always
        /// present, and respects the per-particle vertex colour.
        ///
        /// CACHED and shared by every system here. All six want the identical
        /// shader and texture and none of them writes to the material, so a
        /// material per system was six of the same thing — and per
        /// .claude/rules/performance.md, unique materials are what draw calls are
        /// counted in. Cleared alongside the instance on play-session start,
        /// because domain reload is off and a Material survives into the next
        /// session as a leaked native object.
        private static Material ParticleMaterial()
        {
            if (_particleMaterial != null)
            {
                return _particleMaterial;
            }
            _particleMaterial = new Material(Shader.Find("Sprites/Default")) { name = "PoSumo_Particle" };
            _particleMaterial.mainTexture = PuffTexture();
            return _particleMaterial;
        }

        private ParticleSystem CreateSystem(string name, int maxParticles, int sortingOrder)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var system = go.AddComponent<ParticleSystem>();

            ParticleSystem.MainModule main = system.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = Mathf.RoundToInt(maxParticles * _density);
            _scaledSystems.Add(system);
            _baseCaps.Add(maxParticles);
            main.playOnAwake = false;
            main.loop = true;

            // Emission is driven by explicit Emit() calls, not a rate.
            ParticleSystem.EmissionModule emission = system.emission;
            emission.enabled = false;

            ParticleSystem.ShapeModule shape = system.shape;
            shape.enabled = false;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = ParticleMaterial();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.sortingOrder = sortingOrder;
            renderer.alignment = ParticleSystemRenderSpace.View;

            system.Play();
            return system;
        }

        private ParticleSystem BuildDust()
        {
            ParticleSystem system = CreateSystem("Dust", 220, 5);
            ParticleSystem.MainModule main = system.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.3f, 0.65f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.05f, 0.16f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.6f, 2.0f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.gravityModifier = 0.28f;
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.82f, 0.74f, 0.58f, 0.34f),
                new Color(0.72f, 0.63f, 0.48f, 0.2f));

            // Dust expands and thins as it disperses — the readable difference
            // between a puff of clay and a spark.
            ParticleSystem.SizeOverLifetimeModule size = system.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, Curve(1f, 2.4f));

            ParticleSystem.ColorOverLifetimeModule colour = system.colorOverLifetime;
            colour.enabled = true;
            colour.color = new ParticleSystem.MinMaxGradient(FadeOut(0.15f));

            return system;
        }

        private ParticleSystem BuildSweat()
        {
            ParticleSystem system = CreateSystem("Sweat", 120, 6);
            ParticleSystem.MainModule main = system.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.25f, 0.5f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.014f, 0.032f);
            main.startSpeed = 0f;    // velocity comes from EmitParams
            main.gravityModifier = 1.6f;
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.95f, 0.97f, 1f, 0.75f),
                new Color(0.85f, 0.92f, 1f, 0.5f));

            ParticleSystem.ColorOverLifetimeModule colour = system.colorOverLifetime;
            colour.enabled = true;
            colour.color = new ParticleSystem.MinMaxGradient(FadeOut(0.5f));
            return system;
        }

        private ParticleSystem BuildSalt()
        {
            ParticleSystem system = CreateSystem("Salt", 160, 6);
            ParticleSystem.MainModule main = system.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.9f, 1.5f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.012f, 0.028f);
            main.startSpeed = 0f;
            main.gravityModifier = 1f;
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.99f, 0.95f, 0.95f),
                new Color(0.94f, 0.94f, 0.9f, 0.7f));

            ParticleSystem.ColorOverLifetimeModule colour = system.colorOverLifetime;
            colour.enabled = true;
            colour.color = new ParticleSystem.MinMaxGradient(FadeOut(0.65f));
            return system;
        }

        private ParticleSystem BuildBlood()
        {
            // 200 was sized for impact spatter, then 800 for a decapitation pouring
            // from two wounds at ~12 droplets per 45 ms each (~530/s, ~480 alive at
            // a 0.5-1.3 s lifetime). The neck geyser is now 30 per puff every 30 ms
            // from the stump plus the head's own wound, which is ~1,900/s and ~1,700
            // alive at the peak — and a severed limb can be bleeding underneath it.
            // A budget that is too small does not error, it silently drops emits and
            // the showpiece finish reads as a dribble, so this is sized for the
            // worst case rather than the common one.
            // 5200 -> 12000 for the GIB, which is a far worse worst case than the
            // neck geyser this was originally sized against. One gib takes the whole
            // body apart in a single frame:
            //   - 4 root breaks x 2 cut ends  = 8 sustained bleeders
            //   - decapitation                = 2 more (neck stump + cut face)
            //   - 11 further joints           = one-off bursts, ~36 droplets each
            // So the opening frame throws ~880 (roots) + ~280 (head) + ~400 (joints)
            // at once, and 10 wounds then pump bleedDroplets 16 every 70 ms
            // (~2,290/s, ~2,060 alive at a 0.5-1.3 s lifetime) for bleedSeconds.
            //
            // The failure mode is silent — over budget the system drops emits rather
            // than erroring — so the single most dramatic moment in the game would
            // read as the weakest. Sized for the gib, not the common case.
            ParticleSystem system = CreateSystem("Blood", 12000, 7);
            ParticleSystem.MainModule main = system.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.5f, 1.3f);
            // 0.02-0.055 -> 0.01-0.028 with the droplet shader (2026-12-07). The
            // old soft puff's visible core sat well inside its quad; the lens
            // shader fills the quad edge to edge, and at the old size a spray
            // read as a handful of red grains of rice rather than fine droplets.
            main.startSize = new ParticleSystem.MinMaxCurve(0.01f, 0.028f);
            main.startSpeed = 0f;          // velocity comes from EmitParams
            main.gravityModifier = 2.2f;   // heavy: blood drops, it does not drift
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.55f, 0.03f, 0.03f, 1f),
                new Color(0.32f, 0.01f, 0.02f, 1f));

            // Almost no fade: droplets stay solid and simply fall out of frame,
            // which reads as liquid. Fading them out reads as smoke.
            ParticleSystem.ColorOverLifetimeModule colour = system.colorOverLifetime;
            colour.enabled = true;
            colour.color = new ParticleSystem.MinMaxGradient(FadeOut(0.8f));

            // Droplets now hit the mat instead of falling through it. lifetimeLoss
            // 1 kills the particle on contact, so each one lands exactly once and
            // hands its position to Systems_RingBlood, which stamps the lasting
            // stain — a particle cannot leave a mark by itself.
            ParticleSystem.CollisionModule collision = system.collision;
            collision.enabled = true;
            collision.type = ParticleSystemCollisionType.World;
            collision.mode = ParticleSystemCollisionMode.Collision2D;
            collision.sendCollisionMessages = true;
            collision.lifetimeLoss = 1f;
            collision.bounce = 0f;
            collision.dampen = 1f;
            system.gameObject.AddComponent<Systems_RingBlood>();

            // LIQUID, not dots. With the droplet shader each particle is shaded as
            // a little lens (dark rim, glowing core, one specular pinpoint) and the
            // renderer stretches it along its velocity, so a drop in flight is a
            // streak and a drop hanging at the end of a run is a bead. Falls back
            // to the shared puff material if the shader is missing from the build.
            Material droplet = BloodDropletMaterial();
            if (droplet != null)
            {
                var renderer = system.GetComponent<ParticleSystemRenderer>();
                renderer.sharedMaterial = droplet;
                renderer.renderMode = ParticleSystemRenderMode.Stretch;
                renderer.velocityScale = 0.02f;
                renderer.lengthScale = 1.1f;
                renderer.cameraVelocityScale = 0f;
                AddBloodSplash(system, droplet);
            }
            return system;
        }

        /// A droplet that lands throws a little crown: a Collision sub-emitter, so
        /// the splash happens wherever the PHYSICS put the drop down — on the clay,
        /// on a shoulder, on the other fighter's face — with no bookkeeping here.
        /// Short-lived, no collision of its own and capped, so the worst case (a
        /// gib's opening frame) only ever thins the splashes, never the stains.
        private static void AddBloodSplash(ParticleSystem parent, Material material)
        {
            var go = new GameObject("BloodSplash");
            go.transform.SetParent(parent.transform, false);
            var splash = go.AddComponent<ParticleSystem>();
            splash.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            ParticleSystem.MainModule main = splash.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 3000;
            main.playOnAwake = false;
            main.loop = false;
            main.duration = 1f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.12f, 0.28f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.005f, 0.014f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.5f, 1.7f);
            main.gravityModifier = 2.4f;
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.45f, 0.018f, 0.020f, 0.95f),
                new Color(0.20f, 0.006f, 0.009f, 0.90f));

            ParticleSystem.EmissionModule emission = splash.emission;
            emission.enabled = true;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 2, 5) });

            // Upper half-circle: a crown thrown up off the surface.
            ParticleSystem.ShapeModule shape = splash.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = 0.005f;
            shape.arc = 180f;

            ParticleSystem.ColorOverLifetimeModule colour = splash.colorOverLifetime;
            colour.enabled = true;
            colour.color = new ParticleSystem.MinMaxGradient(FadeOut(0.7f));

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = material;
            renderer.renderMode = ParticleSystemRenderMode.Stretch;
            renderer.velocityScale = 0.025f;
            renderer.lengthScale = 1f;
            renderer.sortingOrder = 7;

            ParticleSystem.SubEmittersModule subEmitters = parent.subEmitters;
            subEmitters.enabled = true;
            subEmitters.AddSubEmitter(splash, ParticleSystemSubEmitterType.Collision,
                                      ParticleSystemSubEmitterProperties.InheritNothing, 0.6f);
        }

        /// The droplet material, or null when the shader is not in the build.
        /// Cached for the same reason as ParticleMaterial: one material, one batch.
        private static Material BloodDropletMaterial()
        {
            if (_bloodDropletMaterial != null || _bloodDropletShaderMissing)
            {
                return _bloodDropletMaterial;
            }
            Shader shader = Shader.Find("PoSumo/BloodDroplet");
            if (shader == null)
            {
                shader = Resources.Load<Shader>("Shaders/PoSumo_BloodDroplet");
            }
            if (shader == null || !shader.isSupported)
            {
                _bloodDropletShaderMissing = true;
                Debug.LogWarning("[BLOOD] PoSumo/BloodDroplet unavailable — blood draws as flat puffs.");
                return null;
            }
            _bloodDropletMaterial = new Material(shader) { name = "PoSumo_BloodDroplet" };
            return _bloodDropletMaterial;
        }

        /// Sorting order 9 — ABOVE blood (7). A flash that a droplet can draw over
        /// is not a flash. Budget: a single burst is at most 7 core + 26 shards,
        /// and the caller's own cooldown keeps them ~3/s, so 320 is roughly 8x the
        /// worst case alive at once. Sized generously because the failure mode of
        /// a small budget is a silently DROPPED emit, not an error — the same trap
        /// documented on the blood system above.
        private ParticleSystem BuildSpark()
        {
            ParticleSystem system = CreateSystem("Spark", 320, 9);
            ParticleSystem.MainModule main = system.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.10f, 0.26f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.05f, 0.20f);
            main.startSpeed = 0f;        // velocity comes from EmitParams
            main.gravityModifier = 0f;   // a flash does not fall
            // Hot white at the centre through to gold: reads as force against the
            // dark arena without straying into the reds the blood system owns.
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.97f, 0.82f, 1f),
                new Color(1f, 0.72f, 0.30f, 0.9f));

            ParticleSystem.SizeOverLifetimeModule size = system.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, Curve(1f, 3.2f));

            // Almost no hold: full brightness for a moment, then gone. A slow fade
            // would leave a lingering glow and blunt the snap.
            ParticleSystem.ColorOverLifetimeModule colour = system.colorOverLifetime;
            colour.enabled = true;
            colour.color = new ParticleSystem.MinMaxGradient(FadeOut(0.1f));
            return system;
        }

        private ParticleSystem BuildHaze()
        {
            ParticleSystem system = CreateSystem("Haze", 60, 4);
            ParticleSystem.MainModule main = system.main;
            main.startLifetime = new ParticleSystem.MinMaxCurve(4f, 8f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.3f, 0.75f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.02f, 0.12f);
            main.gravityModifier = -0.008f;   // motes drift upward through the key light
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.93f, 0.8f, 0.05f),
                new Color(1f, 0.88f, 0.72f, 0.025f));

            // The one system that emits continuously — a standing haze the key
            // light can pick out, rather than an event.
            ParticleSystem.EmissionModule emission = system.emission;
            emission.enabled = true;
            emission.rateOverTime = 7f;

            ParticleSystem.ShapeModule shape = system.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(7f, 1.6f, 1f);

            ParticleSystem.ColorOverLifetimeModule colour = system.colorOverLifetime;
            colour.enabled = true;
            colour.color = new ParticleSystem.MinMaxGradient(FadeInOut());
            return system;
        }

        private static AnimationCurve Curve(float from, float to) =>
            AnimationCurve.EaseInOut(0f, from, 1f, to);

        /// Full alpha until `hold`, then linearly out.
        private static Gradient FadeOut(float hold)
        {
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(1f, 0f),
                    new GradientAlphaKey(1f, Mathf.Clamp01(hold)),
                    new GradientAlphaKey(0f, 1f),
                });
            return gradient;
        }

        private static Gradient FadeInOut()
        {
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(1f, 0.35f),
                    new GradientAlphaKey(0f, 1f),
                });
            return gradient;
        }
    }
}
