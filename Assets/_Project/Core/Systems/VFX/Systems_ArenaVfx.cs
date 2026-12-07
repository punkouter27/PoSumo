using UnityEngine;
using UnityEngine.VFX;

namespace PoSumo
{
    /// GPU-accelerated arena particle & VFX Graph director (item #5).
    /// Drives salt throws, foot-scrape clay plumes, heavy-hit sweat spray, and victory embers via
    /// Unity Visual Effect Graph when compute shaders & a VisualEffectAsset are present, seamlessly
    /// falling back to pooled ParticleSystems on WebGL2 and mobile GPUs. Presentation only.
    public sealed class Systems_ArenaVfx : MonoBehaviour
    {
        [Tooltip("Optional VFX Graph asset for Desktop/WebGPU GPU particles. Falls back to ParticleSystem when null.")]
        public VisualEffectAsset vfxGraphAsset;

        private static readonly int EventPosId = Shader.PropertyToID("EventPosition");
        private static readonly int EventVelId = Shader.PropertyToID("EventVelocity");
        private static readonly int EventCountId = Shader.PropertyToID("EventCount");

        private VisualEffect _vfx;
        private ParticleSystem _sweatPs;
        private ParticleSystem _saltPs;
        private ParticleSystem _emberPs;
        private Systems_GameMatchManager _manager;
        private bool _usingVfxGraph;

        public bool UsingGpuVfxGraph => _usingVfxGraph;

        private void OnEnable() => Sensor_Impact.AnyImpact += OnImpact;

        private void OnDisable()
        {
            Sensor_Impact.AnyImpact -= OnImpact;
            if (_manager != null)
            {
                _manager.RoundStarted -= OnRoundStarted;
                _manager.RoundEnded -= OnRoundEnded;
            }
        }

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager != null)
            {
                _manager.RoundStarted += OnRoundStarted;
                _manager.RoundEnded += OnRoundEnded;
            }

            if (vfxGraphAsset != null && SystemInfo.supportsComputeShaders && !Application.isMobilePlatform)
            {
                var go = new GameObject("ArenaVfxGraph");
                go.transform.SetParent(transform, false);
                _vfx = go.AddComponent<VisualEffect>();
                _vfx.visualEffectAsset = vfxGraphAsset;
                _usingVfxGraph = true;
            }

            int capScale = (Application.isMobilePlatform || Application.platform == RuntimePlatform.WebGLPlayer) ? 1 : 3;
            _sweatPs = CreateFallbackEmitter("SweatSpray", new Color(0.86f, 0.94f, 1f, 0.75f), 0.055f, 0.45f, 1.4f, 40 * capScale);
            _saltPs = CreateFallbackEmitter("SaltArc", new Color(0.98f, 0.98f, 0.96f, 0.9f), 0.045f, 0.9f, 0.9f, 40 * capScale);
            _emberPs = CreateFallbackEmitter("VictoryEmbers", new Color(1f, 0.72f, 0.28f, 0.85f), 0.07f, 1.8f, -0.25f, 40 * capScale);
        }

        private void OnRoundStarted()
        {
            Vector3 home = _manager != null ? _manager.transform.position : Vector3.zero;
            EmitSaltArc(home + new Vector3(-2.1f, 1.1f, 0f), new Vector3(1.6f, 2.6f, 0f));
            EmitSaltArc(home + new Vector3(2.1f, 1.1f, 0f), new Vector3(-1.6f, 2.6f, 0f));
        }

        private void OnRoundEnded(Agent_Biped winner, Agent_Biped loser)
        {
            Vector3 home = _manager != null ? _manager.transform.position : Vector3.zero;
            EmitVictoryEmbers(home + new Vector3(0f, 1.5f, 0f), 36);
        }

        private void OnImpact(Sensor_Impact reporter, Collision2D collision)
        {
            if (collision == null || collision.contactCount == 0 || reporter == null || reporter.isFoot) return;
            float speed = collision.relativeVelocity.magnitude;
            if (speed < 4.2f) return;

            Vector2 pt = collision.GetContact(0).point;
            Vector2 dir = collision.relativeVelocity.normalized;
            int count = Mathf.Clamp(Mathf.RoundToInt(Mathf.InverseLerp(4.2f, 10f, speed) * 18f), 4, 24);
            EmitSweatSpray(new Vector3(pt.x, pt.y, 0f), new Vector3(dir.x, Mathf.Abs(dir.y) + 0.5f, 0f) * speed * 0.45f, count);
        }

        public void EmitSweatSpray(Vector3 worldPos, Vector3 velocity, int count)
        {
            if (_usingVfxGraph && _vfx != null)
            {
                VFXEventAttribute attr = _vfx.CreateVFXEventAttribute();
                attr.SetVector3(EventPosId, worldPos);
                attr.SetVector3(EventVelId, velocity);
                attr.SetFloat(EventCountId, count);
                _vfx.SendEvent("OnSweatSpray", attr);
                return;
            }

            if (_sweatPs == null) return;
            var ep = new ParticleSystem.EmitParams
            {
                position = worldPos,
                velocity = velocity,
            };
            _sweatPs.Emit(ep, count);
        }

        public void EmitSaltArc(Vector3 worldPos, Vector3 velocity)
        {
            if (_usingVfxGraph && _vfx != null)
            {
                VFXEventAttribute attr = _vfx.CreateVFXEventAttribute();
                attr.SetVector3(EventPosId, worldPos);
                attr.SetVector3(EventVelId, velocity);
                _vfx.SendEvent("OnSaltThrow", attr);
                return;
            }

            if (_saltPs == null) return;
            var ep = new ParticleSystem.EmitParams { position = worldPos, velocity = velocity };
            _saltPs.Emit(ep, 22);
        }

        public void EmitVictoryEmbers(Vector3 worldPos, int count)
        {
            if (_usingVfxGraph && _vfx != null)
            {
                VFXEventAttribute attr = _vfx.CreateVFXEventAttribute();
                attr.SetVector3(EventPosId, worldPos);
                attr.SetFloat(EventCountId, count);
                _vfx.SendEvent("OnVictory", attr);
                return;
            }

            if (_emberPs == null) return;
            var ep = new ParticleSystem.EmitParams { position = worldPos };
            _emberPs.Emit(ep, count);
        }

        private ParticleSystem CreateFallbackEmitter(string goName, Color color, float size, float lifetime, float gravity, int maxParticles)
        {
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = lifetime;
            main.startSize = size;
            main.startColor = color;
            main.gravityModifier = gravity;
            main.maxParticles = maxParticles;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.25f;
            var colOverLife = ps.colorOverLifetime;
            colOverLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(color, 0f), new GradientColorKey(color, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(color.a, 0.12f), new GradientAlphaKey(0f, 1f) });
            colOverLife.color = new ParticleSystem.MinMaxGradient(grad);
            var rend = go.GetComponent<ParticleSystemRenderer>();
            if (rend != null)
            {
                Shader sh = Shader.Find("Sprites/Default");
                if (sh != null) rend.sharedMaterial = new Material(sh);
                rend.sortingOrder = 14;
            }
            return ps;
        }
    }
}
