using UnityEngine;

namespace PoSumo
{
    /// Headless broadcast win-probability & tension engine consumed by the caster
    /// and audio tension rig. Pure logistic blend over dominance, stamina, edge
    /// distance, and career Elo — read-only with respect to physics and ONNX brains.
    public sealed class Systems_TensionEngine : MonoBehaviour
    {
        private const float SAMPLE_INTERVAL = 0.1f;
        private const float SMOOTH_TAU = 1.2f;
        private const float W_DOMINANCE = 1.6f;
        private const float W_STAMINA = 0.9f;
        private const float W_EDGE = 1.1f;
        private const float W_ELO = 0.6f;
        private const float LOGISTIC_GAIN = 2.2f;

        private Systems_GameMatchManager _manager;
        private Systems_FightHud _hud;
        private Agent_BipedBody _bodyA, _bodyB;
        private string _behaviourA, _behaviourB;

        /// 0..1 — A's probability of taking the bout from this position.
        public float WinProbA { get; private set; } = 0.5f;
        public float WinProbB => 1f - WinProbA;

        /// 0 = one side is gone, 1 = coin-flip.
        public float Tension01 => 1f - Mathf.Abs(WinProbA - 0.5f) * 2f;

        private float _sampleLeft;
        private float _eloA = 1000f, _eloB = 1000f;
        private bool _subscribed;

        private void Awake()
        {
            _manager = GetComponentInParent<Systems_GameMatchManager>();
        }

        private void OnEnable() => Subscribe();

        private void Start()
        {
            if (_manager == null) _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            _hud = FindAnyObjectByType<Systems_FightHud>();
            Subscribe();
            RefreshPriors();
        }

        private void OnDisable() => Unsubscribe();

        private void Subscribe()
        {
            if (_manager == null || _subscribed) return;
            _manager.RoundStarted += OnRoundStarted;
            _manager.MatchReset += OnMatchReset;
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (_manager == null || !_subscribed) return;
            _manager.RoundStarted -= OnRoundStarted;
            _manager.MatchReset -= OnMatchReset;
            _subscribed = false;
        }

        private void OnRoundStarted()
        {
            RefreshPriors();
            ResolveBodies();
        }

        private void OnMatchReset()
        {
            WinProbA = 0.5f;
            RefreshPriors();
            ResolveBodies();
        }

        private void RefreshPriors()
        {
            _behaviourA = BehaviourName(_manager != null ? _manager.wrestlerA : null);
            _behaviourB = BehaviourName(_manager != null ? _manager.wrestlerB : null);
            _eloA = _behaviourA != null ? Systems_CareerStats.Get(_behaviourA).elo : 1000f;
            _eloB = _behaviourB != null ? Systems_CareerStats.Get(_behaviourB).elo : 1000f;
        }

        private void ResolveBodies()
        {
            if (_manager == null) return;
            _bodyA = _manager.wrestlerA != null ? _manager.wrestlerA.GetComponent<Agent_BipedBody>() : null;
            _bodyB = _manager.wrestlerB != null ? _manager.wrestlerB.GetComponent<Agent_BipedBody>() : null;
        }

        private void Update()
        {
            if (_manager == null) return;
            if (!(_manager.RoundActive && _manager.ScoringLive)) return;

            if (_bodyA == null || _bodyB == null)
            {
                ResolveBodies();
                if (_bodyA == null || _bodyB == null) return;
            }

            _sampleLeft -= Time.unscaledDeltaTime;
            if (_sampleLeft > 0f) return;
            _sampleLeft = SAMPLE_INTERVAL;

            Step();
        }

        private void Step()
        {
            float x = 0f;
            if (_hud != null)
            {
                x += W_DOMINANCE * (_hud.DominanceA - _hud.DominanceB) / 100f;
            }

            x += W_STAMINA * (Mathf.Clamp01(_bodyA.Stamina) - Mathf.Clamp01(_bodyB.Stamina));

            float ring = Mathf.Max(0.1f, _manager.CurrentRingHalfWidth);
            float centreX = _manager.transform.position.x;
            float edgeA = ring - Mathf.Abs(_bodyA.Torso.position.x - centreX);
            float edgeB = ring - Mathf.Abs(_bodyB.Torso.position.x - centreX);
            x += W_EDGE * (edgeA - edgeB) / ring;
            x += W_ELO * (_eloA - _eloB) / 400f;

            if (!float.IsFinite(x)) x = 0f;

            float target = 1f / (1f + Mathf.Exp(-LOGISTIC_GAIN * x));
            float blend = 1f - Mathf.Exp(-SAMPLE_INTERVAL / SMOOTH_TAU);
            WinProbA = Mathf.Clamp(Mathf.Lerp(WinProbA, target, blend), 0.03f, 0.97f);
        }

        private static string BehaviourName(Agent_Biped fighter) =>
            fighter == null || fighter.character == null ? null : fighter.character.behaviorName;
    }
}
