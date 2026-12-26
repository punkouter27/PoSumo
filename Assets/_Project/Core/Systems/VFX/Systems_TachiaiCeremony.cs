using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using UnityEngine.UIElements;

namespace PoSumo
{
    /// The tachiai face-off as a TIMELINE (2026-11-10): the camera beats that the
    /// referee's countdown used to hand-code per digit — in on A's face, in on B's,
    /// a tight two-shot "gaze lock" with a tale-of-the-tape card, then the release
    /// wide — sequenced by a `PlayableDirector` over one `Systems_CeremonyTrack`.
    /// After the release it times each fighter OFF THE LINE and posts who was
    /// first, which is the moment a tachiai is actually won.
    ///
    /// Presentation only. It moves the camera and draws two labels; it never
    /// touches a body, an observation or the clock — the referee's countdown is
    /// still what freezes and releases the fighters, so turning this off
    /// (`GameTuning.enableTachiaiCeremony`) restores the old per-digit camera
    /// exactly.
    ///
    /// The referee owns this one directly (`Systems_GameMatchManager._ceremony`):
    /// it starts it from StartCountdown and stops issuing its own camera beats
    /// while `OwnsCamera` is true. That is the one place two systems would
    /// otherwise both steer the camera, so the hand-off is explicit rather than
    /// two writers racing.
    ///
    /// Timeline runs on GAME time (it pauses with the game). Each clip re-issues
    /// its shot every frame, because camera deadlines are realtime.
    public sealed class Systems_TachiaiCeremony : MonoBehaviour
    {
        /// Ortho of the face beats — the referee's introFaceOrtho.
        private const float FACE_ORTHO = 1.2f;
        /// Two-shot ortho for the gaze lock; keepPair floors it at what the pair needs.
        private const float GAZE_ORTHO = 1.6f;
        private const float SHOT_SECONDS = 1.05f;
        private const float BLEND = 18f;
        private const float FACE_CENTERING_Y = 0.82f;
        /// Share of the countdown each beat ends at.
        private const float FACE_A_END = 0.3f, FACE_B_END = 0.6f, GAZE_END = 0.85f;
        /// Torso speed toward the opponent, m/s, that counts as "off the line".
        private const float CHARGE_SPEED = 0.6f;
        /// Give up timing a fighter after this long — he never charged.
        private const float REACTION_CAP_SECONDS = 1.5f;
        private const float READOUT_SECONDS = 2.4f;

        private Systems_GameMatchManager _manager;
        private Systems_CameraFollow _camera;
        private Systems_HudRoot _hud;
        private PlayableDirector _director;
        private TimelineAsset _timeline;
        private float _builtSeconds = -1f;
        private Systems_CeremonyBehaviour.Beat _lastBeat;
        private bool _beatIssued;

        private VisualElement _tapeCard;
        private Label _tapeText;
        private Label _readout;
        private float _readoutHideAt;

        /// Set by Begin, consumed by the release. The Release beat keeps re-issuing
        /// after ScoringLive goes true, so arming off `_beatIssued` timed every
        /// bout twice (the second time as "0 ms").
        private bool _armed;
        private bool _timing;
        private float _releaseTime;
        private float _reactionA, _reactionB;

        // Visual-only background gyoji referee & shio-maki salt throw particles.
        private Transform _gyojiRoot;
        private Transform _gyojiGunbai;
        private ParticleSystem _saltParticles;
        private float _gunbaiTargetAngle;
        private float _gyojiX;

        /// True while the ceremony is steering the camera.
        public bool OwnsCamera => _director != null && _director.state == PlayState.Playing;

        private void OnEnable()
        {
            if (_manager == null) _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager != null)
            {
                _manager.RoundEnded += OnRoundEnded;
                _manager.MatchReset += OnMatchReset;
            }
        }

        private void OnDisable()
        {
            if (_manager != null)
            {
                _manager.RoundEnded -= OnRoundEnded;
                _manager.MatchReset -= OnMatchReset;
            }
            StopCeremony();
        }

        private void OnDestroy()
        {
            if (_timeline != null) Destroy(_timeline);
            if (_gyojiRoot != null) Destroy(_gyojiRoot.gameObject);
            if (_saltParticles != null) Destroy(_saltParticles.gameObject);
        }

        /// Starts the face-off over a countdown of `seconds`. Called by the referee
        /// from StartCountdown — which can run before this component's own Start,
        /// so everything is initialised lazily here.
        public void Begin(float seconds)
        {
            if (seconds <= 0f) return;
            EnsureBuilt(seconds);
            EnsureGyojiAndSalt();
            EmitSaltThrow();
            _gunbaiTargetAngle = 0f;
            _beatIssued = false;
            _timing = false;
            _armed = true;
            HideTape();
            _director.time = 0;
            _director.Play();
        }

        /// One beat's shot, re-issued every frame the clip is live.
        public void ApplyBeat(Systems_CeremonyBehaviour.Beat beat)
        {
            if (_manager == null || _camera == null) return;
            if (!_beatIssued || beat != _lastBeat)
            {
                // Cancel the outgoing shot first: a live wide OUTRANKS a punch-in
                // in Systems_CameraFollow and would swallow it.
                _camera.ClearShots();
                _lastBeat = beat;
                _beatIssued = true;
                if (beat == Systems_CeremonyBehaviour.Beat.GazeLock) ShowTape();
                else HideTape();
            }

            Agent_Biped a = _manager.wrestlerA;
            Agent_Biped b = _manager.wrestlerB;
            switch (beat)
            {
                case Systems_CeremonyBehaviour.Beat.FaceA:
                    if (a != null)
                    {
                        _camera.PunchIn(Systems_CameraFollow.FocusPoint(a), FACE_ORTHO,
                                        SHOT_SECONDS, BLEND, 1f, FACE_CENTERING_Y);
                    }
                    break;
                case Systems_CeremonyBehaviour.Beat.FaceB:
                    if (b != null)
                    {
                        _camera.PunchIn(Systems_CameraFollow.FocusPoint(b), FACE_ORTHO,
                                        SHOT_SECONDS, BLEND, 1f, FACE_CENTERING_Y);
                    }
                    break;
                case Systems_CeremonyBehaviour.Beat.GazeLock:
                    if (a != null)
                    {
                        _camera.PunchIn(Systems_CameraFollow.FocusPoint(a), GAZE_ORTHO,
                                        SHOT_SECONDS, BLEND, 0.5f, FACE_CENTERING_Y, true);
                    }
                    break;
                default:
                    _camera.PullBackWide(SHOT_SECONDS, BLEND);
                    break;
            }
        }

        private void Update()
        {
            if (_readout != null && _readout.style.display == DisplayStyle.Flex
                && Time.realtimeSinceStartup >= _readoutHideAt)
            {
                _readout.style.display = DisplayStyle.None;
            }
            UpdateGyoji();
        }

        private void EnsureGyojiAndSalt()
        {
            if (_gyojiRoot != null || _manager == null) return;
            Vector3 home = _manager.transform.position;
            Material lit = Systems_ArenaLighting.LitSpriteMaterial();
            _gyojiX = home.x;

            var root = new GameObject("GyojiReferee");
            root.transform.SetParent(transform, false);
            root.transform.position = new Vector3(home.x, home.y + 0.04f, 0.05f);
            _gyojiRoot = root.transform;

            var robe = new GameObject("Robe");
            robe.transform.SetParent(_gyojiRoot, false);
            robe.transform.localPosition = new Vector3(0f, 0.52f, 0f);
            robe.transform.localScale = new Vector3(0.40f, 0.82f, 1f);
            var rsr = robe.AddComponent<SpriteRenderer>();
            rsr.sprite = Agent_BipedBody.CircleSprite();
            rsr.color = new Color(0.28f, 0.24f, 0.34f, 0.92f);
            rsr.sortingOrder = -4;
            if (lit != null) rsr.sharedMaterial = lit;

            var head = new GameObject("Head");
            head.transform.SetParent(_gyojiRoot, false);
            head.transform.localPosition = new Vector3(0f, 1.02f, 0f);
            head.transform.localScale = new Vector3(0.20f, 0.21f, 1f);
            var hsr = head.AddComponent<SpriteRenderer>();
            hsr.sprite = Agent_BipedBody.CircleSprite();
            hsr.color = new Color(0.76f, 0.62f, 0.50f, 0.95f);
            hsr.sortingOrder = -4;
            if (lit != null) hsr.sharedMaterial = lit;

            var eboshi = new GameObject("EboshiCap");
            eboshi.transform.SetParent(_gyojiRoot, false);
            eboshi.transform.localPosition = new Vector3(0f, 1.18f, 0f);
            eboshi.transform.localScale = new Vector3(0.14f, 0.19f, 1f);
            var esr = eboshi.AddComponent<SpriteRenderer>();
            esr.sprite = Agent_BipedBody.BoxSprite();
            esr.color = new Color(0.14f, 0.13f, 0.15f, 0.95f);
            esr.sortingOrder = -4;
            if (lit != null) esr.sharedMaterial = lit;

            var fanPivot = new GameObject("GunbaiFan");
            fanPivot.transform.SetParent(_gyojiRoot, false);
            fanPivot.transform.localPosition = new Vector3(-0.14f, 0.78f, -0.01f);
            _gyojiGunbai = fanPivot.transform;
            var fanBlade = new GameObject("Blade");
            fanBlade.transform.SetParent(fanPivot.transform, false);
            fanBlade.transform.localPosition = new Vector3(0f, 0.18f, 0f);
            fanBlade.transform.localScale = new Vector3(0.18f, 0.24f, 1f);
            var fsr = fanBlade.AddComponent<SpriteRenderer>();
            fsr.sprite = Agent_BipedBody.CircleSprite();
            fsr.color = new Color(0.72f, 0.56f, 0.24f, 0.95f);
            fsr.sortingOrder = -3;
            if (lit != null) fsr.sharedMaterial = lit;

            var sgo = new GameObject("ShioMakiSalt");
            sgo.transform.SetParent(transform, false);
            _saltParticles = sgo.AddComponent<ParticleSystem>();
            var main = _saltParticles.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.55f, 1.0f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.8f, 3.6f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.025f, 0.048f);
            main.startColor = new Color(0.97f, 0.97f, 0.99f, 0.90f);
            main.gravityModifier = 0.85f;
            main.maxParticles = 64;
            var emission = _saltParticles.emission;
            emission.enabled = false;
            var rend = sgo.GetComponent<ParticleSystemRenderer>();
            Shader sh = Shader.Find("Sprites/Default");
            if (sh != null) rend.sharedMaterial = new Material(sh);
            rend.sortingOrder = 6;
        }

        private void EmitSaltThrow()
        {
            if (_saltParticles == null || _manager == null) return;
            if (_manager.wrestlerA != null && _manager.wrestlerA.Torso != null)
            {
                Vector2 p = _manager.wrestlerA.Torso.position + new Vector2(0.1f, 0.35f);
                _saltParticles.transform.position = new Vector3(p.x, p.y, -0.02f);
                _saltParticles.Emit(18);
            }
            if (_manager.wrestlerB != null && _manager.wrestlerB.Torso != null)
            {
                Vector2 p = _manager.wrestlerB.Torso.position + new Vector2(-0.1f, 0.35f);
                _saltParticles.transform.position = new Vector3(p.x, p.y, -0.02f);
                _saltParticles.Emit(18);
            }
        }

        private void UpdateGyoji()
        {
            if (_gyojiRoot == null || _manager == null) return;
            float homeX = _manager.transform.position.x;
            float half = Mathf.Max(0.8f, _manager.CurrentRingHalfWidth - 0.35f);
            if (_manager.wrestlerA != null && _manager.wrestlerB != null)
            {
                // Stand visibly to the side of the clinch (never hidden directly behind both wrestlers' legs).
                float midX = (_manager.wrestlerA.TorsoX + _manager.wrestlerB.TorsoX) * 0.5f;
                float sideOffset = midX >= homeX ? -1.45f : 1.45f;
                float targetX = Mathf.Clamp(midX + sideOffset, homeX - half, homeX + half);
                _gyojiX = Mathf.Lerp(_gyojiX, targetX, Time.deltaTime * 2.5f);
            }
            Vector3 pos = _gyojiRoot.position;
            pos.x = _gyojiX;
            pos.y = _manager.transform.position.y + 0.14f;
            _gyojiRoot.position = pos;

            if (_gyojiGunbai != null)
            {
                Quaternion targetRot = Quaternion.Euler(0f, 0f, _gunbaiTargetAngle);
                _gyojiGunbai.localRotation = Quaternion.Slerp(_gyojiGunbai.localRotation, targetRot, Time.deltaTime * 8f);
            }
        }

        private void FixedUpdate()
        {
            if (_manager == null) return;

            // The release is the moment the referee's countdown lets go. The
            // director usually finishes on the same step; the referee's ScoringLive
            // is the authority, not the Timeline's clock.
            if (_armed && _manager.ScoringLive)
            {
                _armed = false;
                _timing = true;
                _releaseTime = Time.fixedTime;
                _reactionA = _reactionB = -1f;
                _gunbaiTargetAngle = -140f; // Hakkeyoi fan drop
            }
            if (!_timing) return;

            float since = Time.fixedTime - _releaseTime;
            if (_reactionA < 0f && Charging(_manager.wrestlerA, _manager.wrestlerB)) _reactionA = since;
            if (_reactionB < 0f && Charging(_manager.wrestlerB, _manager.wrestlerA)) _reactionB = since;
            if ((_reactionA >= 0f && _reactionB >= 0f) || since >= REACTION_CAP_SECONDS)
            {
                _timing = false;
                PostReaction();
            }
        }

        private static bool Charging(Agent_Biped fighter, Agent_Biped opponent)
        {
            if (fighter == null || opponent == null || fighter.Torso == null) return false;
            float toward = Mathf.Sign(opponent.TorsoX - fighter.TorsoX);
            return fighter.Torso.linearVelocity.x * toward > CHARGE_SPEED;
        }

        private void PostReaction()
        {
            string nameA = DisplayName(_manager.wrestlerA);
            string nameB = DisplayName(_manager.wrestlerB);
            Systems_Log.Info($"[TACHIAI] {nameA} {Ms(_reactionA)}, {nameB} {Ms(_reactionB)}");
            if (_readout == null) return;

            string line;
            if (_reactionA < 0f && _reactionB < 0f)
            {
                line = "NEITHER MAN CHARGES";
            }
            else if (_reactionB < 0f || (_reactionA >= 0f && _reactionA < _reactionB))
            {
                line = $"{nameA} FIRST OFF THE LINE · {Ms(_reactionA)}";
            }
            else if (_reactionA < 0f || _reactionB < _reactionA)
            {
                line = $"{nameB} FIRST OFF THE LINE · {Ms(_reactionB)}";
            }
            else
            {
                line = $"DEAD EVEN TACHIAI · {Ms(_reactionA)}";
            }
            _readout.text = line;
            _readout.style.display = DisplayStyle.Flex;
            _readoutHideAt = Time.realtimeSinceStartup + READOUT_SECONDS;
        }

        private static string Ms(float seconds) =>
            seconds < 0f ? "no charge" : $"{Mathf.RoundToInt(seconds * 1000f)} ms";

        private void OnRoundEnded(Agent_Biped winner, Agent_Biped loser)
        {
            _timing = false;
            if (winner != null && _manager != null)
            {
                _gunbaiTargetAngle = winner == _manager.wrestlerA ? 68f : -68f; // Point gunbai to victor
            }
            else
            {
                _gunbaiTargetAngle = 0f;
            }
            StopCeremony();
        }

        private void OnMatchReset()
        {
            _timing = false;
            StopCeremony();
        }

        private void StopCeremony()
        {
            if (_director != null && _director.state == PlayState.Playing) _director.Stop();
            _beatIssued = false;
            _armed = false;
            HideTape();
        }

        private void EnsureBuilt(float seconds)
        {
            if (_manager == null) _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_camera == null) _camera = FindAnyObjectByType<Systems_CameraFollow>();
            if (_hud == null)
            {
                _hud = FindAnyObjectByType<Systems_HudRoot>();
                BuildUi();
            }
            if (_director == null)
            {
                _director = gameObject.AddComponent<PlayableDirector>();
                _director.playOnAwake = false;
                _director.timeUpdateMode = DirectorUpdateMode.GameTime;
                _director.extrapolationMode = DirectorWrapMode.None;
            }
            if (Mathf.Approximately(seconds, _builtSeconds)) return;

            if (_timeline != null) Destroy(_timeline);
            _timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            _timeline.name = "TachiaiCeremony";
            var track = _timeline.CreateTrack<Systems_CeremonyTrack>(null, "Beats");
            AddBeat(track, Systems_CeremonyBehaviour.Beat.FaceA, 0f, FACE_A_END * seconds);
            AddBeat(track, Systems_CeremonyBehaviour.Beat.FaceB, FACE_A_END * seconds, FACE_B_END * seconds);
            AddBeat(track, Systems_CeremonyBehaviour.Beat.GazeLock, FACE_B_END * seconds, GAZE_END * seconds);
            AddBeat(track, Systems_CeremonyBehaviour.Beat.Release, GAZE_END * seconds, seconds);
            _director.playableAsset = _timeline;
            _director.RebuildGraph();
            _builtSeconds = seconds;
        }

        private static void AddBeat(Systems_CeremonyTrack track, Systems_CeremonyBehaviour.Beat beat,
                                    float start, float end)
        {
            TimelineClip clip = track.CreateClip<Systems_CeremonyClip>();
            clip.start = start;
            clip.duration = Mathf.Max(0.05f, end - start);
            clip.displayName = beat.ToString();
            ((Systems_CeremonyClip)clip.asset).beat = beat;
        }

        private void BuildUi()
        {
            if (_hud == null || _hud.Stage == null) return;

            _tapeCard = Systems_UiKit.Card(Systems_UiKit.Panel).NoPick();
            _tapeCard.style.position = Position.Absolute;
            _tapeCard.style.left = Systems_UiKit.SPACE_5;
            _tapeCard.style.right = Systems_UiKit.SPACE_5;
            _tapeCard.style.top = Systems_UiKit.SPACE_5;
            _tapeCard.style.paddingTop = Systems_UiKit.SPACE_3;
            _tapeCard.style.paddingBottom = Systems_UiKit.SPACE_3;
            _tapeText = Systems_UiKit.Text("", Systems_UiKit.FONT_BODY, Systems_UiKit.TextHi, true);
            _tapeText.style.unityTextAlign = TextAnchor.MiddleCenter;
            _tapeText.style.whiteSpace = WhiteSpace.Normal;
            _tapeText.NoPick();
            _tapeCard.Add(_tapeText);
            _tapeCard.style.display = DisplayStyle.None;
            _hud.Stage.Add(_tapeCard);

            _readout = Systems_UiKit.Text("", Systems_UiKit.FONT_LEAD, Systems_UiKit.Gold, true);
            _readout.style.position = Position.Absolute;
            _readout.style.left = 0;
            _readout.style.right = 0;
            _readout.style.top = Systems_UiKit.SPACE_5;
            _readout.style.unityTextAlign = TextAnchor.MiddleCenter;
            _readout.style.whiteSpace = WhiteSpace.Normal;
            _readout.NoPick();
            _readout.style.display = DisplayStyle.None;
            _hud.Stage.Add(_readout);
        }

        private void ShowTape()
        {
            if (_tapeCard == null || _manager == null) return;
            _tapeText.text = $"{Tape(_manager.wrestlerA)}\nvs\n{Tape(_manager.wrestlerB)}";
            _tapeCard.style.display = DisplayStyle.Flex;
        }

        private void HideTape()
        {
            if (_tapeCard != null) _tapeCard.style.display = DisplayStyle.None;
        }

        /// "MATT · ELO 1043 · 5-2" — tournament Elo (the bracket's ladder) and the
        /// career match record. Built once per bout, at the gaze lock.
        private static string Tape(Agent_Biped fighter)
        {
            if (fighter == null) return "—";
            string key = fighter.behaviorName;
            Systems_CareerStats.Record record = Systems_CareerStats.Get(key);
            int elo = Mathf.RoundToInt(Systems_TournamentElo.Get(key));
            string wl = record != null ? $"{record.matchWins}-{record.matchLosses}" : "0-0";
            return $"{DisplayName(fighter)} · ELO {elo} · {wl}";
        }

        private static string DisplayName(Agent_Biped fighter)
        {
            if (fighter == null) return "—";
            if (!string.IsNullOrEmpty(fighter.displayNameOverride)) return fighter.displayNameOverride.ToUpperInvariant();
            string name = fighter.character != null ? fighter.character.behaviorName : fighter.name;
            return name.ToUpperInvariant();
        }
    }
}
