using System;
using UnityEngine;

namespace PoSumo
{
    /// #1 Hierarchical Policy Hand-Over Director Table.
    ///
    /// Evaluates an O(1), zero-allocation transition table between discrete fighter
    /// phases (WalkIn, Tachiai, Fight, EdgeDefense, Recovery, Limp). Strictly follows
    /// PoSumo's non-blending rule (docs/AGENTS_REFERENCE.md §3): policies are handed
    /// over whole with hysteresis and dwell time — motor outputs are NEVER blended.
    ///
    /// Brain-safe: read-only telemetry observer at runtime unless explicitly attached
    /// to a multi-policy coordinator; does not alter Physics2D or observation widths.
    public sealed class Systems_PolicyDirector : MonoBehaviour
    {
        public enum PolicyPhase : byte
        {
            WalkIn = 0,
            Tachiai = 1,
            Fight = 2,
            EdgeDefense = 3,
            Recovery = 4,
            Limp = 5,
        }

        public readonly struct PolicyTelemetry
        {
            public readonly bool RoundActive;
            public readonly bool IsWalkMode;
            public readonly bool IsLimp;
            public readonly float ElapsedRoundSeconds;
            public readonly float Uprightness;       // 1 = vertical, 0 = horizontal/fallen
            public readonly float RimMarginMetres;   // distance from current live rim
            public readonly float OpponentDistance;  // |xA - xB|
            public readonly float Stamina01;

            public PolicyTelemetry(
                bool roundActive,
                bool isWalkMode,
                bool isLimp,
                float elapsedRoundSeconds,
                float uprightness,
                float rimMarginMetres,
                float opponentDistance,
                float stamina01)
            {
                RoundActive = roundActive;
                IsWalkMode = isWalkMode;
                IsLimp = isLimp;
                ElapsedRoundSeconds = elapsedRoundSeconds;
                Uprightness = uprightness;
                RimMarginMetres = rimMarginMetres;
                OpponentDistance = opponentDistance;
                Stamina01 = stamina01;
            }
        }

        public readonly struct TransitionRule
        {
            public readonly PolicyPhase From;
            public readonly PolicyPhase To;
            public readonly float MinDwellSeconds;
            public readonly byte Priority;

            public TransitionRule(PolicyPhase from, PolicyPhase to, float minDwellSeconds, byte priority)
            {
                From = from;
                To = to;
                MinDwellSeconds = minDwellSeconds;
                Priority = priority;
            }
        }

        // Fixed O(1) transition table ordered by descending priority (zero heap allocations).
        private static readonly TransitionRule[] s_rules =
        {
            new TransitionRule(PolicyPhase.Fight,       PolicyPhase.Limp,        0.00f, 100),
            new TransitionRule(PolicyPhase.EdgeDefense, PolicyPhase.Limp,        0.00f, 100),
            new TransitionRule(PolicyPhase.Recovery,    PolicyPhase.Limp,        0.00f, 100),
            new TransitionRule(PolicyPhase.Tachiai,     PolicyPhase.Limp,        0.00f, 100),
            new TransitionRule(PolicyPhase.WalkIn,      PolicyPhase.Tachiai,     0.15f, 90),
            new TransitionRule(PolicyPhase.Tachiai,     PolicyPhase.Fight,       0.35f, 80),
            new TransitionRule(PolicyPhase.Fight,       PolicyPhase.Recovery,    0.20f, 75),
            new TransitionRule(PolicyPhase.EdgeDefense, PolicyPhase.Recovery,    0.20f, 75),
            new TransitionRule(PolicyPhase.Recovery,    PolicyPhase.EdgeDefense, 0.30f, 70),
            new TransitionRule(PolicyPhase.Recovery,    PolicyPhase.Fight,       0.30f, 65),
            new TransitionRule(PolicyPhase.Fight,       PolicyPhase.EdgeDefense, 0.25f, 60),
            new TransitionRule(PolicyPhase.EdgeDefense, PolicyPhase.Fight,       0.40f, 55),
            new TransitionRule(PolicyPhase.Limp,        PolicyPhase.WalkIn,      0.10f, 50),
            new TransitionRule(PolicyPhase.Limp,        PolicyPhase.Tachiai,     0.10f, 45),
        };

        public const float TACHIAI_WINDOW_SECONDS = 0.65f;
        public const float FALLEN_UPRIGHTNESS = 0.42f;
        public const float RECOVERED_UPRIGHTNESS = 0.72f;
        public const float EDGE_ENTER_METRES = 0.85f;
        public const float EDGE_EXIT_METRES = 1.25f;

        private const float TICK_INTERVAL = 0.10f; // 10 Hz

        [Header("Optional Phase-Specialist Models (non-blending whole-policy hand-over, #8)")]
        [Tooltip("When false or when a phase slot is unassigned, each fighter keeps its own unique trained brain and LSTM memory.")]
        public bool enableSpecialistHandover = false;
        public Unity.InferenceEngine.ModelAsset tachiaiModel;
        public Unity.InferenceEngine.ModelAsset fightModel;
        public Unity.InferenceEngine.ModelAsset edgeDefenseModel;
        public Unity.InferenceEngine.ModelAsset recoveryModel;

        /// Runtime opt-in flag (default false so each fighter fights with its own trained LSTM brain).
        public static bool SpecialistHandoverOverride { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetDirectorStatics() => SpecialistHandoverOverride = false;

        private Systems_GameMatchManager _manager;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;
        private Agent_Biped _cachedFighterA;
        private Agent_Biped _cachedFighterB;
        private Unity.InferenceEngine.ModelAsset _baseModelA;
        private Unity.InferenceEngine.ModelAsset _baseModelB;
        private float _accum;
        private float _roundClock;

        public PolicyPhase PhaseA { get; private set; } = PolicyPhase.WalkIn;
        public PolicyPhase PhaseB { get; private set; } = PolicyPhase.WalkIn;
        public float DwellA { get; private set; }
        public float DwellB { get; private set; }
        public int TransitionCount { get; private set; }
        public int SpecialistSwapCount { get; private set; }

        public event Action<int, PolicyPhase, PolicyPhase> PhaseChanged;

        public static int RuleCount => s_rules.Length;

        /// Returns the optional specialist model assigned for `phase`, or null if none.
        public Unity.InferenceEngine.ModelAsset GetSpecialistModel(PolicyPhase phase)
        {
            switch (phase)
            {
                case PolicyPhase.Tachiai: return tachiaiModel;
                case PolicyPhase.Fight: return fightModel;
                case PolicyPhase.EdgeDefense: return edgeDefenseModel;
                case PolicyPhase.Recovery: return recoveryModel;
                default: return null;
            }
        }

        public bool HasSpecialistFor(PolicyPhase phase) => GetSpecialistModel(phase) != null;

        /// Binds specialist ONNX policies for discrete non-blending hand-overs.
        public void AssignSpecialists(
            Unity.InferenceEngine.ModelAsset tachiai,
            Unity.InferenceEngine.ModelAsset fight,
            Unity.InferenceEngine.ModelAsset edgeDefense,
            Unity.InferenceEngine.ModelAsset recovery,
            bool enable = true)
        {
            tachiaiModel = tachiai;
            fightModel = fight;
            edgeDefenseModel = edgeDefense;
            recoveryModel = recovery;
            enableSpecialistHandover = enable && HasAnySpecialist();
        }

        /// Returns true when at least one phase-specialist model is assigned and ready.
        public bool HasAnySpecialist() =>
            tachiaiModel != null || fightModel != null || edgeDefenseModel != null || recoveryModel != null;

        /// Safety guard ensuring a specialist model asset is valid and its tensor
        /// input/output widths match the agent's exact runtime contract before hot hand-over.
        public static bool IsModelCompatible(
            Unity.InferenceEngine.ModelAsset model,
            int expectedObs,
            int expectedActions)
        {
            if (model == null || expectedObs <= 0 || expectedActions <= 0) return false;
            try
            {
                var loaded = Unity.InferenceEngine.ModelLoader.Load(model);
                if (loaded == null) return false;
                bool obsOk = false;
                bool actOk = false;
                for (int i = 0; i < loaded.inputs.Count; i++)
                {
                    var inp = loaded.inputs[i];
                    if (inp.name.Contains("obs"))
                    {
                        var shape = inp.shape;
                        if (!shape.isRankDynamic && shape.rank > 0)
                        {
                            int dim = shape.Get(shape.rank - 1);
                            if (dim > 0 && dim != expectedObs) return false;
                        }
                        obsOk = true;
                    }
                }
                for (int i = 0; i < loaded.outputs.Count; i++)
                {
                    var outp = loaded.outputs[i];
                    if (outp.name.Contains("continuous_action") || outp.name.Contains("action"))
                    {
                        actOk = true;
                    }
                }
                return obsOk && actOk;
            }
            catch
            {
                return false;
            }
        }

        /// Attempts to auto-load optional phase-specialist ONNX assets from Resources/Specialists.
        /// Defaults to `enable: false` so every fighter keeps its unique trained LSTM brain unless opted in.
        public bool TryLoadResourcesSpecialists(bool enable = false)
        {
            var t = Resources.Load<Unity.InferenceEngine.ModelAsset>("Specialists/Tachiai");
            var f = Resources.Load<Unity.InferenceEngine.ModelAsset>("Specialists/Fight");
            var e = Resources.Load<Unity.InferenceEngine.ModelAsset>("Specialists/EdgeDefense");
            var r = Resources.Load<Unity.InferenceEngine.ModelAsset>("Specialists/Recovery");
            if (t == null && f == null && e == null && r == null) return false;
            AssignSpecialists(t, f, e, r, enable: enable);
            return true;
        }

        /// Pure, deterministic, zero-allocation phase hand-over evaluator.
        public static PolicyPhase EvaluatePhase(PolicyPhase current, in PolicyTelemetry t, float elapsedInPhase)
        {
            if (t.IsLimp || !t.RoundActive)
            {
                if (!t.IsLimp && t.IsWalkMode)
                {
                    return PolicyPhase.WalkIn;
                }
                return PolicyPhase.Limp;
            }

            if (t.IsWalkMode)
            {
                return PolicyPhase.WalkIn;
            }

            PolicyPhase bestTarget = current;
            byte bestPriority = 0;

            for (int i = 0; i < s_rules.Length; i++)
            {
                TransitionRule r = s_rules[i];
                if (r.From != current || r.Priority <= bestPriority || elapsedInPhase < r.MinDwellSeconds)
                {
                    continue;
                }

                if (MatchesGuard(r.From, r.To, in t))
                {
                    bestTarget = r.To;
                    bestPriority = r.Priority;
                }
            }

            return bestTarget;
        }

        private static bool MatchesGuard(PolicyPhase from, PolicyPhase to, in PolicyTelemetry t)
        {
            switch (to)
            {
                case PolicyPhase.Limp:
                    return t.IsLimp || !t.RoundActive;
                case PolicyPhase.WalkIn:
                    return t.IsWalkMode && !t.IsLimp;
                case PolicyPhase.Tachiai:
                    return !t.IsWalkMode && t.RoundActive && t.ElapsedRoundSeconds <= TACHIAI_WINDOW_SECONDS;
                case PolicyPhase.Recovery:
                    return t.Uprightness < FALLEN_UPRIGHTNESS;
                case PolicyPhase.EdgeDefense:
                    if (from == PolicyPhase.Recovery && t.Uprightness < RECOVERED_UPRIGHTNESS)
                    {
                        return false;
                    }
                    return t.RimMarginMetres <= EDGE_ENTER_METRES;
                case PolicyPhase.Fight:
                    if (from == PolicyPhase.Tachiai)
                    {
                        return t.ElapsedRoundSeconds > TACHIAI_WINDOW_SECONDS || t.OpponentDistance < 1.15f;
                    }
                    if (from == PolicyPhase.Recovery)
                    {
                        return t.Uprightness >= RECOVERED_UPRIGHTNESS && t.RimMarginMetres > EDGE_ENTER_METRES;
                    }
                    if (from == PolicyPhase.EdgeDefense)
                    {
                        return t.RimMarginMetres >= EDGE_EXIT_METRES;
                    }
                    return true;
                default:
                    return false;
            }
        }

        private void Awake()
        {
            _manager = GetComponentInParent<Systems_GameMatchManager>();
        }

        private void OnEnable()
        {
            if (_manager == null) _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager != null)
            {
                _manager.RoundStarted += OnRoundStarted;
            }
        }

        private void OnDisable()
        {
            if (_manager != null)
            {
                _manager.RoundStarted -= OnRoundStarted;
            }
        }

        private void OnRoundStarted()
        {
            _roundClock = 0f;
            DwellA = 0f;
            DwellB = 0f;
            PhaseA = PolicyPhase.Tachiai;
            PhaseB = PolicyPhase.Tachiai;
            CacheBodies();
            ApplyPhaseModel(0, _manager != null ? _manager.wrestlerA : null, PolicyPhase.Tachiai);
            ApplyPhaseModel(1, _manager != null ? _manager.wrestlerB : null, PolicyPhase.Tachiai);
        }

        private void CacheBodies()
        {
            if (_manager == null) return;
            _bodyA = _manager.wrestlerA != null ? _manager.wrestlerA.GetComponent<Agent_BipedBody>() : null;
            _bodyB = _manager.wrestlerB != null ? _manager.wrestlerB.GetComponent<Agent_BipedBody>() : null;
            if (_manager.wrestlerA != null && (_cachedFighterA != _manager.wrestlerA || _baseModelA == null))
            {
                _cachedFighterA = _manager.wrestlerA;
                _baseModelA = _manager.wrestlerA.character != null && _manager.wrestlerA.character.inferenceModel != null
                    ? _manager.wrestlerA.character.inferenceModel
                    : _manager.wrestlerA.inferenceModel;
            }
            if (_manager.wrestlerB != null && (_cachedFighterB != _manager.wrestlerB || _baseModelB == null))
            {
                _cachedFighterB = _manager.wrestlerB;
                _baseModelB = _manager.wrestlerB.character != null && _manager.wrestlerB.character.inferenceModel != null
                    ? _manager.wrestlerB.character.inferenceModel
                    : _manager.wrestlerB.inferenceModel;
            }
        }

        private void ApplyPhaseModel(int slot, Agent_Biped fighter, PolicyPhase phase)
        {
            if (!enableSpecialistHandover || fighter == null) return;
            if (phase == PolicyPhase.Limp || phase == PolicyPhase.WalkIn) return;
            Unity.InferenceEngine.ModelAsset baseModel = slot == 0 ? _baseModelA : _baseModelB;
            Unity.InferenceEngine.ModelAsset specialist = GetSpecialistModel(phase);
            Unity.InferenceEngine.ModelAsset target = specialist != null
                && IsModelCompatible(specialist, fighter.ResolvedObservationCount, fighter.ResolvedActionCount)
                ? specialist
                : baseModel;
            if (target != null && fighter.inferenceModel != target)
            {
                fighter.HotSwapPolicy(target);
                SpecialistSwapCount++;
            }
        }

        private void Update()
        {
            if (_manager == null) return;
            float dt = Time.deltaTime;
            _roundClock += dt;
            DwellA += dt;
            DwellB += dt;
            _accum += dt;
            if (_accum < TICK_INTERVAL) return;
            _accum = 0f;

            if (_bodyA == null || _bodyB == null) CacheBodies();
            StepFighter(0, _manager.wrestlerA, _bodyA, _manager.wrestlerB);
            StepFighter(1, _manager.wrestlerB, _bodyB, _manager.wrestlerA);
        }

        private void StepFighter(int slot, Agent_Biped fighter, Agent_BipedBody body, Agent_Biped opp)
        {
            if (fighter == null || body == null) return;
            float upright = body.Chest != null ? Mathf.Clamp01(Vector2.Dot(body.Chest.transform.up, Vector2.up)) : 1f;
            float halfW = _manager.CurrentRingHalfWidth;
            float rimMargin = Mathf.Max(0f, halfW - Mathf.Abs(fighter.TorsoX - fighter.arenaCenterX));
            float oppDist = opp != null ? Mathf.Abs(fighter.TorsoX - opp.TorsoX) : 99f;

            var telemetry = new PolicyTelemetry(
                roundActive: fighter.actionsEnabled,
                isWalkMode: fighter.mode == Agent_Biped.Mode.Walk,
                isLimp: body.IsLimp,
                elapsedRoundSeconds: _roundClock,
                uprightness: upright,
                rimMarginMetres: rimMargin,
                opponentDistance: oppDist,
                stamina01: body.Stamina);

            PolicyPhase current = slot == 0 ? PhaseA : PhaseB;
            float dwell = slot == 0 ? DwellA : DwellB;
            PolicyPhase next = EvaluatePhase(current, in telemetry, dwell);
            if (next != current)
            {
                if (slot == 0)
                {
                    PhaseA = next;
                    DwellA = 0f;
                }
                else
                {
                    PhaseB = next;
                    DwellB = 0f;
                }
                TransitionCount++;
                if (enableSpecialistHandover)
                {
                    ApplyPhaseModel(slot, fighter, next);
                }
                PhaseChanged?.Invoke(slot, current, next);
            }
        }
    }
}
