using UnityEngine;

namespace PoSumo
{
    /// Writes the "how this bout has gone" terms into one wrestler's
    /// PoSumo/BodyLit material: `_Sweat` (a wet specular band down the lit
    /// centreline), `_Dirt` (clay staining that climbs from the feet up), `_Wet`
    /// (sweat beads joined into a sheet) and `_Flash` (the white pulse on the
    /// frame a limb is struck). It also writes `_Detail` and `_BackLight` once in
    /// Start — those are a look rather than a state.
    ///
    /// The flash lives here rather than in Systems_ImpactFx, which is the other
    /// companion that watches `Sensor_Impact.AnyImpact`, for an architectural
    /// reason: a companion must not reach across into another companion, and the
    /// per-fighter material is owned here. Both subscribe to the same static
    /// event independently, which is the sanctioned shape.
    ///
    /// The shader has implemented both since the realism pass, and its header has
    /// always credited this class for driving them — but the class did not exist,
    /// so `_Dirt` was never written by anything and `_Sweat` was only ever forced
    /// to zero by the flat-shading path in Systems_ArenaLighting. Both terms cost
    /// no extra texture fetch (they read the same cylinder normal map the lighting
    /// already samples), so this is free once something bothers to set them.
    ///
    /// One instance per fighter, spawned by Systems_GameMatchManager, because
    /// `Agent_BipedBody.BodyMaterial` is per-fighter — writing a shared material
    /// would make the opponent sweat in sympathy.
    public sealed class Systems_BodySurface : MonoBehaviour
    {
        public Agent_BipedBody body;

        [Header("Sweat")]
        [Tooltip("Exertion (mean joint angular speed, rad/s) that counts as flat out.")]
        public float exertionForFull = 9f;
        [Tooltip("How fast the sheen catches up to hard work. Sweat appears over seconds, not frames.")]
        public float sweatRise = 0.22f;
        [Tooltip("How fast it fades when a wrestler stops working. Slower than the rise — nobody dries off instantly.")]
        public float sweatFall = 0.07f;
        // 0.85 -> 0.4 on 2026-10-04, with maxWet 0.8 -> 0.4. Both were tuned while
        // the shader's capsule normal capped z at 0.707, which put the specular
        // band at pow(0.707, 20) = 0.001 - i.e. these ceilings were set against a
        // highlight nobody could see. With the normal corrected a sweat of 0.2
        // already draws a clear pale band down every limb, and 0.85 would be a
        // white stripe.
        [Range(0f, 1f)] public float maxSweat = 0.4f;

        [Header("Clay")]
        [Tooltip("Clay picked up per m/s of arena contact. Accumulates across the whole match.\n\nCut 0.018 -> 0.005 with maxDirt on 2026-10-04: these gaits touch the mat constantly, so at 0.018 a fighter reached the ceiling within seconds of the first bell and the term stopped being a record of the bout.")]
        public float dirtPerImpactSpeed = 0.005f;
        [Tooltip("Contacts below this are footsteps, not falls, and stain far less.")]
        public float dirtMinSpeed = 1.2f;
        [Tooltip("Ceiling on clay staining.\n\nCut 0.7 -> 0.28 on 2026-10-04. MEASURED at 0.70 seconds into a live bout on both fighters: the shader lerps the lower ~60% of every part up to 0.8 x _Dirt toward the clay colour, so at 0.7 more than half of each garment was tan. Tan over navy, over dark red and over brown all land on the same lavender-pink, which is why Matt and Nick were reported as rendering alike and why dark shoes came out pale grey. The stain is a detail on a fighter; it must not outvote the team colour.")]
        [Range(0f, 1f)] public float maxDirt = 0.28f;

        [Header("Wetness")]
        [Tooltip("Sweat level at which beads join up into a sheet of water. Below this _Wet stays 0 — a lightly working fighter is shiny, not soaked.")]
        [Range(0f, 1f)] public float wetOnsetSweat = 0.25f;
        [Range(0f, 1f)] public float maxWet = 0.4f;
        [Tooltip("Maximum subtle sweat-diluted blood soak blended into PoSumo/BodyLit.")]
        [Range(0f, 1f)] public float maxBloodStain = 0.30f;

        [Header("Fatigue")]
        [Tooltip("Sheen a fully spent fighter carries even while standing still. Stamina is the body's own fatigue state (1 fresh, 0 spent), so this is the visible half of a number that already decides how hard the fighter can push.")]
        [Range(0f, 1f)] public float fatigueSweat = 0.3f;
        [Tooltip("Wetness a fully spent fighter carries. Below maxWet on purpose: exhaustion should read as a duller, wetter body, not as a second hit flash.")]
        [Range(0f, 1f)] public float fatigueWet = 0.3f;
        [Tooltip("Fatigue (1 - stamina) below which nothing shows. A fresh fighter must look fresh.")]
        [Range(0f, 1f)] public float fatigueOnset = 0.15f;

        [Header("Hit flash")]
        [Tooltip("Contact speed (m/s) that produces a full-strength flash. Measured strike speeds in this project run 3.9-5.3 m/s and knockbacks reach 8.8, so this sits inside the distribution rather than above it — the mistake Systems_StrikeImpulse's curve made once already.")]
        public float flashFullSpeed = 6f;
        [Tooltip("Contacts below this do not flash at all, or a fighter standing still would strobe from foot contacts.")]
        public float flashMinSpeed = 2.5f;
        // 0 = OFF (2026-10-05, at the player's request). With belt grips and lunges the
        // bodies are in near-constant hard contact, so the white pulse fired over and
        // over and read as the fighters flickering. Was 0.7.
        [Range(0f, 1f)] public float maxFlash = 0f;
        [Tooltip("Flash decay per second. A hit flash is one or two frames of impression, not a glow.")]
        public float flashDecay = 4.5f;

        [Header("Static shading")]
        [Tooltip("Procedural muscle banding along each limb's long axis. Written once in Start - it is a look, not a state.\n\nDEFAULT 0, i.e. OFF, after being measured twice on live close-ups. The term works exactly as designed; the PRIMITIVES defeat it. Every part is a plain ellipse or box sprite with no anatomical UV layout, and the trunk is four separate spine segments each carrying its own copy of the wave - so any amplitude high enough to read as form also reads as horizontal stripes across the belly. Tried at 0.35 (caterpillar segmentation), then at 0.22 with the frequency bug fixed (still banded). Raise it only once the bodies carry real authored art; the shader side is correct and costs nothing while this is 0.")]
        [Range(0f, 1f)] public float detail = 0f;
        [Tooltip("Muscle bellies along each limb. The shader folds the wave with abs(), so the visible count is TWICE this - 1.6 gives about three bellies per limb. The first pass used 7, i.e. fourteen bands, and read as segmentation.")]
        [Range(0.5f, 8f)] public float detailScale = 1.6f;
        [Tooltip("Broad warm silhouette wrap that separates two clinched bodies. Written once in Start.")]
        [Range(0f, 2f)] public float backLight = 0.35f;
        [Tooltip("Blend the shared cylinder normal map toward a per-part PROCEDURAL capsule normal, computed in the shader from each part's UV and world aspect. 1 = fully procedural: a thigh lights as a tube, the trunk as a rounded slab, the head as a ball, instead of every part lighting as the same tube. Costs no texture fetch and no per-part material, so SRP batching is untouched. Written once in Start.")]
        [Range(0f, 1f)] public float proceduralNormals = 1f;

        // Writing a float into a material every frame is a CPU-side property-block
        // update and a shader constant upload; below this delta nobody can see the
        // difference, so it is not worth paying for.
        private const float WRITE_EPSILON = 0.002f;

        private static readonly int SweatId = Shader.PropertyToID("_Sweat");
        private static readonly int DirtId = Shader.PropertyToID("_Dirt");
        private static readonly int WetId = Shader.PropertyToID("_Wet");
        private static readonly int FlashId = Shader.PropertyToID("_Flash");
        private static readonly int DetailId = Shader.PropertyToID("_Detail");
        private static readonly int DetailScaleId = Shader.PropertyToID("_DetailScale");
        private static readonly int BackLightId = Shader.PropertyToID("_BackLight");
        private static readonly int NormalProcId = Shader.PropertyToID("_NormalProc");
        private static readonly int ExertionId = Shader.PropertyToID("_Exertion");
        private static readonly int BloodStainId = Shader.PropertyToID("_BloodStain");

        private Material _material;
        private Systems_GameMatchManager _manager;
        private Systems_BodyDamage _damage;
        private ParticleSystem _sweatParticles;
        private Material _steamMaterial;
        private MeshRenderer _steamQuad;
        private static Texture2D _sweatDropletTex;
        private static readonly int SteamIntensityId = Shader.PropertyToID("_Intensity");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSurfaceStatics()
        {
            _sweatDropletTex = null;
        }

        /// Soft radial 32x32 droplet texture so sweat bursts never render as pale squares.
        public static Texture2D SweatDropletTexture()
        {
            if (_sweatDropletTex != null) return _sweatDropletTex;
            const int S = 32;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = "PoSumo_SweatDroplet",
            };
            var centre = new Vector2(S * 0.5f, S * 0.5f);
            float radius = S * 0.46f;
            for (int y = 0; y < S; y++)
            {
                for (int x = 0; x < S; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), centre) / radius;
                    float a = Mathf.Clamp01(1f - d);
                    a *= a;
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            tex.Apply();
            _sweatDropletTex = tex;
            return _sweatDropletTex;
        }
        private bool _hasSweat;
        private bool _hasDirt;
        private bool _hasWet;
        private bool _hasFlash;
        private bool _hasExertion;
        private bool _hasBloodStain;

        private float _sweat;
        private float _dirt;
        private float _wet;
        private float _flash;
        private float _exertion;
        private float _bloodStain;
        private float _fatigueWet;
        private float _writtenSweat = -1f;
        private float _writtenDirt = -1f;
        private float _writtenWet = -1f;
        private float _writtenFlash = -1f;
        private float _writtenExertion = -1f;
        private float _writtenBloodStain = -1f;
        private float _nextSweatBurstTime;

        private void Start()
        {
            // Only write sweat and clay into a material that carries the shaded
            // treatment (normal map + rim/wrap/sweat terms); on an unshaded tube a
            // sweat highlight reads as a stripe. Always true since the flat-body
            // path was removed, but the gate stays so a future flat look cannot
            // half-enable this behind its back.
            if (!Systems_ArenaLighting.BodyShadingActive)
            {
                enabled = false;
                return;
            }
            if (body == null)
            {
                enabled = false;
                return;
            }

            _material = body.BodyMaterial;
            if (_material == null)
            {
                enabled = false;
                return;
            }

            // The material falls back to the plain lit sprite shader when
            // PoSumo/BodyLit is missing or stripped from a build, and that one has
            // neither property. Checking once beats a HasProperty call per frame.
            _hasSweat = _material.HasProperty(SweatId);
            _hasDirt = _material.HasProperty(DirtId);
            _hasWet = _material.HasProperty(WetId);
            _hasFlash = _material.HasProperty(FlashId);
            _hasExertion = _material.HasProperty(ExertionId);
            _hasBloodStain = _material.HasProperty(BloodStainId);
            if (!_hasSweat && !_hasDirt && !_hasWet && !_hasFlash && !_hasExertion && !_hasBloodStain)
            {
                enabled = false;
                return;
            }
            BuildSweatParticles();
            BuildHeatSteam();

            // Muscle detail and back light are a LOOK, not a state — they never
            // change during a bout, so they are written once here rather than
            // re-uploaded every frame alongside the four animated terms.
            if (_material.HasProperty(DetailId))
            {
                _material.SetFloat(DetailId, detail);
            }
            if (_material.HasProperty(DetailScaleId))
            {
                _material.SetFloat(DetailScaleId, detailScale);
            }
            if (_material.HasProperty(BackLightId))
            {
                _material.SetFloat(BackLightId, backLight);
            }
            if (_material.HasProperty(NormalProcId))
            {
                _material.SetFloat(NormalProcId, proceduralNormals);
            }

            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            SubscribeMatchReset();
        }

        // The manager is only known after Start's lookup, so the first OnEnable
        // cannot subscribe; Start does, and any later re-enable finds _manager set
        // and subscribes here. The flag keeps a Start-after-OnEnable pair from
        // subscribing twice.
        private bool _resetSubscribed;

        private void OnEnable()
        {
            Sensor_Impact.AnyImpact += OnImpact;
            SubscribeMatchReset();
        }

        private void OnDisable()
        {
            Sensor_Impact.AnyImpact -= OnImpact;
            if (_manager != null && _resetSubscribed)
            {
                _manager.MatchReset -= OnMatchReset;
                _resetSubscribed = false;
            }
        }

        private void SubscribeMatchReset()
        {
            if (_manager == null || _resetSubscribed) return;
            _manager.MatchReset += OnMatchReset;
            _resetSubscribed = true;
        }

        /// A fresh match is a fresh wrestler: dry, clean of the last bout's clay,
        /// and not mid-flash from the blow that ended the previous round.
        private void OnMatchReset()
        {
            _sweat = 0f;
            _dirt = 0f;
            _wet = 0f;
            _flash = 0f;
            _exertion = 0f;
            _bloodStain = 0f;
            _fatigueWet = 0f;
        }

        private void BuildSweatParticles()
        {
            var go = new GameObject("SweatSpray");
            go.transform.SetParent(transform, false);
            _sweatParticles = go.AddComponent<ParticleSystem>();
            var main = _sweatParticles.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.28f, 0.55f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.9f, 2.6f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.018f, 0.036f);
            main.startColor = new Color(0.92f, 0.96f, 1f, 0.68f);
            main.gravityModifier = 0.95f;
            main.maxParticles = 48;
            var emission = _sweatParticles.emission;
            emission.enabled = false;
            var rend = go.GetComponent<ParticleSystemRenderer>();
            Shader sh = Shader.Find("Sprites/Default");
            if (sh != null)
            {
                var mat = new Material(sh) { name = "PoSumo_SweatMat" };
                mat.mainTexture = SweatDropletTexture();
                rend.sharedMaterial = mat;
            }
            rend.sortingOrder = 6;
        }

        private void EmitSweatBurst(Vector2 worldPos, int count)
        {
            if (_sweatParticles == null || _sweat < 0.15f) return;
            _sweatParticles.transform.position = new Vector3(worldPos.x, worldPos.y, -0.04f);
            _sweatParticles.Emit(count);
        }

        private void BuildHeatSteam()
        {
            Shader sh = Resources.Load<Shader>("Shaders/PoSumo_HeatShimmer") ?? Shader.Find("PoSumo/HeatShimmer");
            if (sh == null) return;
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = "ThermalSweatSteam";
            Collider col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);
            go.transform.SetParent(transform, false);
            go.transform.localScale = new Vector3(0.75f, 1.05f, 1f);
            _steamMaterial = new Material(sh);
            _steamMaterial.SetFloat(SteamIntensityId, 0f);
            _steamQuad = go.GetComponent<MeshRenderer>();
            _steamQuad.sharedMaterial = _steamMaterial;
            _steamQuad.sortingOrder = 5;
        }

        private void OnDestroy()
        {
            if (_steamMaterial != null) Destroy(_steamMaterial);
        }

        /// Two separate consequences of one contact, and they deliberately do NOT
        /// share a gate:
        ///
        /// - clay transfers on contact with the ARENA only — a shoulder to the
        ///   chest does not make either fighter dirtier;
        /// - the hit flash fires on ANY contact hard enough, and a strike from the
        ///   opponent is precisely the case it exists for. Gating it behind the
        ///   clay checks (as the single early-return here used to) would have made
        ///   the flash fire on everything except being hit.
        private void OnImpact(Sensor_Impact sensor, Collision2D collision)
        {
            if (sensor == null || sensor.owner != body)
            {
                return;
            }

            float speed = collision.relativeVelocity.magnitude;

            if (_hasFlash && speed > flashMinSpeed)
            {
                float strength = Mathf.Clamp01((speed - flashMinSpeed)
                                               / Mathf.Max(0.01f, flashFullSpeed - flashMinSpeed));
                // Max, not add: two limbs landing on the same frame is one blow as
                // far as the eye is concerned, and summing them blows out to white.
                _flash = Mathf.Max(_flash, strength * maxFlash);
            }

            if (_dirt >= maxDirt || speed < dirtMinSpeed)
            {
                return;
            }
            if (collision.collider.GetComponentInParent<Agent_BipedBody>() != null)
            {
                if (speed > 3.5f && collision.contactCount > 0)
                {
                    EmitSweatBurst(collision.GetContact(0).point, 5);
                }
                return;
            }
            _dirt = Mathf.Min(maxDirt, _dirt + (speed - dirtMinSpeed) * dirtPerImpactSpeed);
        }

        private void Update()
        {
            // Start disables this component on every unusable path, but a caller
            // that re-enables it later would resume Update against a half-set-up
            // instance — Start does not run twice. Cheaper to re-check than to
            // trust nobody ever toggles it.
            if (_material == null || body == null)
            {
                return;
            }

            // Fatigue is a FLOOR under the exertion term, not an addition to it:
            // a spent fighter standing still stays shiny, and one working flat out
            // is no shinier for also being tired.
            float fatigue = Mathf.InverseLerp(fatigueOnset, 1f, 1f - Mathf.Clamp01(body.Stamina));
            float target = Mathf.Max(Mathf.Clamp01(Exertion() / exertionForFull) * maxSweat,
                                     fatigue * fatigueSweat);
            // Asymmetric: sweat builds under load and lingers afterwards.
            float rate = target > _sweat ? sweatRise : sweatFall;
            _sweat = Mathf.MoveTowards(_sweat, target, rate * Time.deltaTime);

            // Wetness is a consequence of sweat, not an independent state: beads
            // join into a sheet only once a fighter is genuinely working. It
            // therefore inherits sweat's asymmetric rise and fall for free.
            _wet = Mathf.Clamp01(Mathf.InverseLerp(wetOnsetSweat, maxSweat, _sweat)) * maxWet;
            // The fatigue floor again, eased toward rather than written, so the
            // sheet of water creeps in over the round instead of tracking the
            // per-joint fatigue integrator step for step.
            _fatigueWet = Mathf.MoveTowards(_fatigueWet, fatigue * fatigueWet, sweatRise * Time.deltaTime);
            _wet = Mathf.Max(_wet, _fatigueWet);

            if (_flash > 0f)
            {
                _flash = Mathf.MoveTowards(_flash, 0f, flashDecay * Time.deltaTime);
            }

            if (_hasSweat && Mathf.Abs(_sweat - _writtenSweat) > WRITE_EPSILON)
            {
                _material.SetFloat(SweatId, _sweat);
                _writtenSweat = _sweat;
            }
            if (_hasDirt && Mathf.Abs(_dirt - _writtenDirt) > WRITE_EPSILON)
            {
                _material.SetFloat(DirtId, _dirt);
                _writtenDirt = _dirt;
            }
            if (_hasWet && Mathf.Abs(_wet - _writtenWet) > WRITE_EPSILON)
            {
                _material.SetFloat(WetId, _wet);
                _writtenWet = _wet;
            }
            if (_hasFlash && Mathf.Abs(_flash - _writtenFlash) > WRITE_EPSILON)
            {
                _material.SetFloat(FlashId, _flash);
                _writtenFlash = _flash;
            }

            // Compute exertion flush from mean powered joint load + fatigue.
            float loadSum = 0f;
            int powered = Agent_Biped.MotorCount;
            for (int j = 0; j < powered; j++) loadSum += body.JointLoad01(j);
            float targetExertion = Mathf.Clamp01((loadSum / Mathf.Max(1, powered)) * 0.85f + fatigue * 0.45f);
            _exertion = Mathf.MoveTowards(_exertion, targetExertion, 1.8f * Time.deltaTime);
            if (_hasExertion && Mathf.Abs(_exertion - _writtenExertion) > WRITE_EPSILON)
            {
                _material.SetFloat(ExertionId, _exertion);
                _writtenExertion = _exertion;
            }

            if (_hasBloodStain)
            {
                if (_damage == null) _damage = Systems_BodyDamage.For(body);
                float targetBlood = _damage != null ? _damage.BloodSoak01 * maxBloodStain : 0f;
                _bloodStain = Mathf.MoveTowards(_bloodStain, targetBlood, 0.45f * Time.deltaTime);
                if (Mathf.Abs(_bloodStain - _writtenBloodStain) > WRITE_EPSILON)
                {
                    _material.SetFloat(BloodStainId, _bloodStain);
                    _writtenBloodStain = _bloodStain;
                }
            }

            // Update rising thermal sweat-steam shimmer when stamina drops below 0.35.
            if (_steamQuad != null && _steamMaterial != null && body.Chest != null)
            {
                float stamina = Mathf.Clamp01(body.Stamina);
                float steamAmt = Mathf.InverseLerp(0.35f, 0.05f, stamina);
                _steamQuad.enabled = steamAmt > 0.02f;
                if (_steamQuad.enabled)
                {
                    _steamQuad.transform.position = (Vector3)body.Chest.position + new Vector3(0f, 0.52f, -0.02f);
                    _steamMaterial.SetFloat(SteamIntensityId, steamAmt);
                }
            }

            // Fling fine sweat droplets from rapidly whipping limbs when already sweaty.
            if (_sweat > 0.15f && Time.time >= _nextSweatBurstTime && body.Parts != null)
            {
                for (int p = 10; p <= 13 && p < body.Parts.Length; p++)
                {
                    Rigidbody2D rb = body.Parts[p];
                    if (rb != null && Mathf.Abs(rb.angularVelocity) > 380f)
                    {
                        EmitSweatBurst(rb.position, 2);
                        _nextSweatBurstTime = Time.time + 0.18f;
                        break;
                    }
                }
            }
        }

        /// Mean absolute angular speed across the ragdoll. Angular rather than
        /// linear because a wrestler locked chest-to-chest is working hardest
        /// precisely when nothing is travelling anywhere.
        private float Exertion()
        {
            Rigidbody2D[] parts = body.Parts;
            if (parts == null || parts.Length == 0)
            {
                return 0f;
            }
            float total = 0f;
            int counted = 0;
            for (int partIndex = 0; partIndex < parts.Length; partIndex++)
            {
                Rigidbody2D part = parts[partIndex];
                if (part == null)
                {
                    continue;
                }
                total += Mathf.Abs(part.angularVelocity) * Mathf.Deg2Rad;
                counted++;
            }
            return counted == 0 ? 0f : total / counted;
        }
    }
}
