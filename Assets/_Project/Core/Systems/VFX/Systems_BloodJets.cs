using UnityEngine;

namespace PoSumo
{
    /// Arterial jets: the continuous squirt out of a severed limb or neck.
    ///
    /// The droplet spray in Systems_DustPuff is a cloud of separate particles, and
    /// a cloud cannot read as a STREAM however dense it is. A jet here is its own
    /// small ParticleSystem whose particles are invisible nodes and whose Ribbon
    /// trail joins them, in emission order, into one column of liquid
    /// (PoSumo/BloodStream). Each node is a real ballistic body:
    ///
    ///   - launched along the wound's outward axis at the CURRENT arterial pressure
    ///     (Pressure below: a heartbeat with a sharp systolic spike, decaying as
    ///     the wound bleeds out), so each beat throws a longer arc than the trough
    ///     between beats and the column visibly pulses;
    ///   - carrying the velocity of the stump it left (the wound's point velocity),
    ///     so a limb tumbling away sprays a spiral and a fighter falling sprays
    ///     along his fall;
    ///   - under gravity, and stopped dead by 2D world collision, so the stream
    ///     breaks on the clay or on the other fighter instead of passing through.
    ///
    /// The lasting stains still come from the droplet system (its collisions feed
    /// Systems_RingBlood and Systems_BodyDamage.SplashAt), driven alongside each
    /// jet by the same pressure. The jet is the shape; the droplets are the mess.
    ///
    /// Pooled: a gib opens ten wounds at once, and building a ParticleSystem per
    /// wound mid-fight is the allocation churn performance.md forbids. Self-
    /// instantiating like Systems_DustPuff, and dies with the arena scene.
    public sealed class Systems_BloodJets : MonoBehaviour
    {
        /// A gib is 4 root breaks x 2 ends + neck stump + loose head = 10.
        private const int POOL_SIZE = 12;
        /// Ribbon nodes per second per jet. Enough that a whipping stump still
        /// draws a smooth curve; each node lives ~1 s, so ~90 alive per jet.
        private const float NODES_PER_SECOND = 90f;
        private const int NODES_PER_JET = 160;
        /// Heart rate under adrenaline, beats per second (~100 bpm).
        private const float HEART_HZ = 1.7f;

        private static Systems_BloodJets _instance;
        private static bool _quitting;
        private static Material _streamMaterial;
        private static bool _streamShaderMissing;

        private ParticleSystem[] _systems;
        private bool[] _inUse;
        private float[] _emitDebt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ClearOnPlaySessionStart()
        {
            _instance = null;
            _quitting = false;
            _streamMaterial = null;
            _streamShaderMissing = false;
        }

        private static Systems_BloodJets Instance
        {
            get
            {
                if (_quitting || !Application.isPlaying)
                {
                    return null;
                }
                if (_instance == null)
                {
                    var go = new GameObject("BloodJets");
                    _instance = go.AddComponent<Systems_BloodJets>();
                }
                return _instance;
            }
        }

        /// Arterial pressure 0..1 for a wound `age` seconds old that bleeds out over
        /// `duration`. A heartbeat — a fast systolic spike decaying through the
        /// beat — riding on a residual flow, all fading as (1 - t)^2 like the rest
        /// of the bleed model.
        public static float Pressure(float age, float duration)
        {
            float t = Mathf.Clamp01(age / Mathf.Max(0.01f, duration));
            float decay = (1f - t) * (1f - t);
            float phase = age * HEART_HZ;
            phase -= Mathf.Floor(phase);
            float systole = Mathf.Exp(-phase * 6f);
            return decay * (0.35f + 0.65f * systole);
        }

        /// Reserve a jet. Returns -1 when every jet is busy (or the stream shader
        /// is missing): the wound then simply bleeds droplets, as it always did.
        public static int Open()
        {
            Systems_BloodJets instance = Instance;
            if (instance == null || instance._systems == null)
            {
                return -1;
            }
            for (int jetIndex = 0; jetIndex < POOL_SIZE; jetIndex++)
            {
                if (!instance._inUse[jetIndex])
                {
                    instance._inUse[jetIndex] = true;
                    instance._emitDebt[jetIndex] = 0f;
                    return jetIndex;
                }
            }
            return -1;
        }

        /// Release a jet. Nodes already in flight finish their arcs.
        public static void Close(int jet)
        {
            if (_instance == null || jet < 0 || jet >= POOL_SIZE)
            {
                return;
            }
            _instance._inUse[jet] = false;
        }

        /// Emit this frame's share of nodes from `origin` along `direction`.
        /// `speed` is the launch speed for this instant, `carry` the velocity of
        /// the stump it leaves, `width` the column's width in metres.
        public static void Drive(int jet, Vector3 origin, Vector2 direction, float speed,
                                 Vector2 carry, float width, float deltaTime)
        {
            if (_instance == null || jet < 0 || jet >= POOL_SIZE || !_instance._inUse[jet])
            {
                return;
            }
            ParticleSystem system = _instance._systems[jet];
            if (system == null)
            {
                return;
            }

            float debt = _instance._emitDebt[jet] + NODES_PER_SECOND * deltaTime;
            int count = Mathf.FloorToInt(debt);
            _instance._emitDebt[jet] = debt - count;

            Vector2 unit = direction.sqrMagnitude > 1e-6f ? direction.normalized : Vector2.up;
            // A jet out of a torn vessel is not laser-straight — but the wander
            // must be SMOOTH in time. The ribbon joins consecutive nodes, so any
            // per-node randomness becomes a saw-tooth: two neighbours launched a
            // few degrees apart are centimetres apart half a second later. A slow
            // two-sine wobble makes the whole column sway instead.
            float time = Time.time;
            float wander = 0.035f * Mathf.Sin(time * 7.1f + jet * 1.7f)
                         + 0.02f * Mathf.Sin(time * 12.3f + jet * 0.9f);
            Vector2 heading = new Vector2(unit.x - wander * unit.y, unit.y + wander * unit.x);
            var emitParams = new ParticleSystem.EmitParams
            {
                position = origin,
                velocity = (Vector3)(heading * speed + carry),
                startSize = width,
                // One lifetime for every node, so the ribbon's tail dies in order
                // rather than losing nodes out of the middle.
                startLifetime = 0.7f,
                applyShapeToPosition = false,
            };
            for (int nodeIndex = 0; nodeIndex < count; nodeIndex++)
            {
                system.Emit(emitParams, 1);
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

            Material material = StreamMaterial();
            if (material == null)
            {
                return;   // Open() returns -1 and wounds fall back to droplets
            }
            _systems = new ParticleSystem[POOL_SIZE];
            _inUse = new bool[POOL_SIZE];
            _emitDebt = new float[POOL_SIZE];
            for (int jetIndex = 0; jetIndex < POOL_SIZE; jetIndex++)
            {
                _systems[jetIndex] = BuildJet(jetIndex, material);
            }
        }

        private void OnApplicationQuit() => _quitting = true;

        private void OnDestroy()
        {
            if (_instance == this)
            {
                _instance = null;
            }
        }

        private static Material StreamMaterial()
        {
            if (_streamMaterial != null || _streamShaderMissing)
            {
                return _streamMaterial;
            }
            Shader shader = Shader.Find("PoSumo/BloodStream");
            if (shader == null)
            {
                shader = Resources.Load<Shader>("Shaders/PoSumo_BloodStream");
            }
            if (shader == null || !shader.isSupported)
            {
                _streamShaderMissing = true;
                Debug.LogWarning("[BLOOD] PoSumo/BloodStream unavailable — wounds bleed droplets only, no jet.");
                return null;
            }
            _streamMaterial = new Material(shader) { name = "PoSumo_BloodStream" };
            return _streamMaterial;
        }

        private ParticleSystem BuildJet(int jetIndex, Material material)
        {
            var go = new GameObject("Jet" + jetIndex);
            go.transform.SetParent(transform, false);
            var system = go.AddComponent<ParticleSystem>();
            // AddComponent<ParticleSystem> starts it playing with defaults; stop
            // before configuring, or Unity refuses to change the duration.
            system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            ParticleSystem.MainModule main = system.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = NODES_PER_JET;
            main.playOnAwake = false;
            main.loop = true;
            main.startSpeed = 0f;
            main.gravityModifier = 1.6f;   // matches the droplets' arcs closely enough to read as one fluid
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.58f, 0.03f, 0.035f, 1f),
                new Color(0.42f, 0.015f, 0.025f, 1f));

            ParticleSystem.EmissionModule emission = system.emission;
            emission.enabled = false;
            ParticleSystem.ShapeModule shape = system.shape;
            shape.enabled = false;

            // The column necks and thins as it travels.
            ParticleSystem.SizeOverLifetimeModule size = system.sizeOverLifetime;
            size.enabled = true;
            var thinning = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.6f, 0.75f), new Keyframe(1f, 0.35f));
            size.size = new ParticleSystem.MinMaxCurve(1f, thinning);

            // Physics: the stream stops where it hits. lifetimeLoss 1 kills the node
            // on contact, so the ribbon ends at the surface instead of tunnelling.
            ParticleSystem.CollisionModule collision = system.collision;
            collision.enabled = true;
            collision.type = ParticleSystemCollisionType.World;
            collision.mode = ParticleSystemCollisionMode.Collision2D;
            collision.lifetimeLoss = 1f;
            collision.bounce = 0f;
            collision.dampen = 1f;
            collision.radiusScale = 0.3f;
            collision.quality = ParticleSystemCollisionQuality.Medium;

            ParticleSystem.TrailModule trails = system.trails;
            trails.enabled = true;
            trails.mode = ParticleSystemTrailMode.Ribbon;
            trails.ribbonCount = 1;
            trails.textureMode = ParticleSystemTrailTextureMode.Stretch;
            trails.sizeAffectsWidth = true;
            trails.inheritParticleColor = true;
            trails.widthOverTrail = new ParticleSystem.MinMaxCurve(1f);
            trails.dieWithParticles = true;
            trails.worldSpace = true;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            // The nodes themselves are never drawn — only the ribbon through them.
            renderer.renderMode = ParticleSystemRenderMode.None;
            renderer.trailMaterial = material;
            // Same layer as the droplets: above faces (5) and head decals (6).
            renderer.sortingOrder = 7;

            system.Play();
            return system;
        }
    }
}
