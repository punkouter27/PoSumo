using UnityEngine;
using UnityEngine.UIElements;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace PoSumo
{
    /// Balance-first human sumo controller for playable 1P & local 2P modes.
    /// At match start human-controlled fighters focus purely on standing balanced
    /// via Agent_BipedBody.DriveHumanBalancePose; Left/Right keys gently glide the
    /// fighter forward and back without tipping, while Drive/Brace/Shove/Throw
    /// layer sumo techniques on top:
    ///   - 1P (team 0): A/D or Left/Right move, W/Up drive, S/Down brace, Space shove, E throw
    ///   - 2P P1 (team 0): A/D move, W drive, S brace, Space shove, E throw
    ///   - 2P P2 (team 1): Left/Right move, Up drive, Down brace, Enter/RCtrl shove, RShift throw
    ///   - Gamepads 0/1 & mobile virtual touch pad feed the exact same pure force pipeline.
    public sealed class Systems_PlayerController : MonoBehaviour
    {
        public struct ControlInput
        {
            public float MoveX;    // -1..+1 horizontal gentle move
            public bool Drive;     // forward surge
            public bool Brace;     // low centre-of-gravity brake
            public bool Shove;     // tsuppari impulse
            public bool Throw;     // rotational clinch throw
        }

        public struct ControlOutput
        {
            public Vector2 TorsoForce;
            public Vector2 ShoveImpulse;
            public float ChestTorque;
            public float StaminaCost;
            public bool TriggeredShove;
            public bool TriggeredThrow;
        }

        public const float MOVE_FORCE = 430f;
        public const float MAX_GENTLE_SPEED = 1.05f;
        public const float DRIVE_FORCE = 260f;
        public const float SHOVE_IMPULSE = 34f;
        public const float THROW_TORQUE = 38f;
        public const float SHOVE_COOLDOWN = 0.55f;
        public const float THROW_COOLDOWN = 0.90f;
        public const float SHOVE_STAMINA = 0.08f;
        public const float THROW_STAMINA = 0.12f;

        private Systems_GameMatchManager _manager;
        private Agent_Biped _agentA;
        private Agent_Biped _agentB;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;
        private readonly ControlInput[] _virtualInput = new ControlInput[2];
        private readonly float[] _nextShoveAt = new float[2];
        private readonly float[] _nextThrowAt = new float[2];
        private readonly float[] _stridePhase = new float[2];

        public int ShoveCountA { get; private set; }
        public int ShoveCountB { get; private set; }
        public int ThrowCountA { get; private set; }
        public int ThrowCountB { get; private set; }

        /// Sets virtual / touch input for teamId (0 = P1, 1 = P2).
        public void SetVirtualInput(int teamId, float moveX, bool drive, bool brace, bool shove, bool throwAction)
        {
            if (teamId < 0 || teamId > 1) return;
            _virtualInput[teamId] = new ControlInput
            {
                MoveX = Mathf.Clamp(moveX, -1f, 1f),
                Drive = drive,
                Brace = brace,
                Shove = shove,
                Throw = throwAction,
            };
        }

        /// Pure directional input resolver: in 1P mode both A/D and Left/Right move P1;
        /// in 2P mode A/D moves P1 and Left/Right moves P2.
        public static float ResolveHorizontalKeys(
            int teamId,
            Systems_MatchMode.PlayMode mode,
            bool aPressed,
            bool dPressed,
            bool leftPressed,
            bool rightPressed)
        {
            float moveX = 0f;
            if (teamId == 0)
            {
                if (aPressed) moveX -= 1f;
                if (dPressed) moveX += 1f;
                if (mode == Systems_MatchMode.PlayMode.OnePlayer)
                {
                    if (leftPressed) moveX -= 1f;
                    if (rightPressed) moveX += 1f;
                }
            }
            else if (teamId == 1)
            {
                if (leftPressed) moveX -= 1f;
                if (rightPressed) moveX += 1f;
            }
            return Mathf.Clamp(moveX, -1f, 1f);
        }

        /// Pure, deterministic force calculator shared by runtime & unit tests.
        public static ControlOutput ComputeControlForces(
            in ControlInput input,
            int facingSign,
            float stamina01,
            bool roundLive,
            bool isLimp,
            bool canShove,
            bool canThrow,
            float currentVelX = 0f)
        {
            var output = new ControlOutput();
            if (!roundLive || isLimp) return output;

            float fSign = facingSign >= 0 ? 1f : -1f;
            float staminaScale = Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(stamina01));
            float moveX = Mathf.Clamp(input.MoveX, -1f, 1f);

            // Soft speed taper prevents flinging at top speed; mild braking boost on reversals
            // keeps Left<->Right direction switches crisp without exceeding MAX_GENTLE_SPEED.
            float speedFactor = 1f;
            if (Mathf.Abs(moveX) > 0.01f)
            {
                if (Mathf.Sign(moveX) == Mathf.Sign(currentVelX))
                {
                    speedFactor = Mathf.Clamp01(1f - Mathf.Abs(currentVelX) / MAX_GENTLE_SPEED);
                }
                else if (Mathf.Abs(currentVelX) > 0.05f)
                {
                    speedFactor = 1.35f;
                }
            }
            float fx = moveX * MOVE_FORCE * staminaScale * speedFactor;

            if (input.Drive)
            {
                float driveFactor = Mathf.Sign(fSign) == Mathf.Sign(currentVelX)
                    ? Mathf.Clamp01(1f - Mathf.Abs(currentVelX) / (MAX_GENTLE_SPEED * 1.45f))
                    : 1f;
                fx += fSign * DRIVE_FORCE * staminaScale * driveFactor;
            }
            float fy = input.Brace ? -110f : 0f;
            output.TorsoForce = new Vector2(fx, fy);

            if (input.Shove && canShove && stamina01 >= SHOVE_STAMINA)
            {
                output.ShoveImpulse = new Vector2(fSign * SHOVE_IMPULSE * staminaScale, 5f);
                output.StaminaCost += SHOVE_STAMINA;
                output.TriggeredShove = true;
            }
            if (input.Throw && canThrow && stamina01 >= THROW_STAMINA)
            {
                output.ChestTorque = fSign * THROW_TORQUE * staminaScale;
                output.StaminaCost += THROW_STAMINA;
                output.TriggeredThrow = true;
            }
            return output;
        }

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager == null) return;
            _agentA = _manager.wrestlerA;
            _agentB = _manager.wrestlerB;
            _bodyA = _agentA != null ? _agentA.GetComponent<Agent_BipedBody>() : null;
            _bodyB = _agentB != null ? _agentB.GetComponent<Agent_BipedBody>() : null;
            AttachHudBadges();
        }

        private void AttachHudBadges()
        {
            var hud = FindAnyObjectByType<Systems_HudRoot>();
            if (hud == null) return;
            if (Systems_MatchMode.IsHumanControlled(0) && hud.TopBarLeft != null)
            {
                hud.TopBarLeft.Add(MakeBadge("PlayerBadgeA", "P1", new Color(0.96f, 0.72f, 0.28f, 1f)));
            }
            if (Systems_MatchMode.IsHumanControlled(1) && hud.TopBarRight != null)
            {
                hud.TopBarRight.Add(MakeBadge("PlayerBadgeB", "P2", new Color(0.39f, 0.72f, 0.98f, 1f)));
            }
        }

        private static Label MakeBadge(string name, string text, Color color)
        {
            var lbl = Systems_UiKit.Caption(text, Systems_UiKit.FONT_SMALL, color, true);
            lbl.name = name;
            lbl.style.backgroundColor = new Color(0.08f, 0.10f, 0.16f, 0.88f);
            lbl.style.paddingLeft = 8f;
            lbl.style.paddingRight = 8f;
            lbl.style.paddingTop = 4f;
            lbl.style.paddingBottom = 4f;
            lbl.Round(6);
            return lbl;
        }

        private void FixedUpdate()
        {
            if (_manager == null || !_manager.RoundActive || !_manager.ScoringLive) return;
            if (Systems_MatchMode.IsHumanControlled(0) && _bodyA != null)
            {
                ControlInput input = MergeInput(0, ReadDeviceInput(0));
                ApplyToBody(0, _agentA, _bodyA, _bodyB, in input);
            }
            if (Systems_MatchMode.IsHumanControlled(1) && _bodyB != null)
            {
                ControlInput input = MergeInput(1, ReadDeviceInput(1));
                ApplyToBody(1, _agentB, _bodyB, _bodyA, in input);
            }
        }

        private ControlInput MergeInput(int teamId, ControlInput hw)
        {
            ControlInput virt = _virtualInput[teamId];
            return new ControlInput
            {
                MoveX = Mathf.Abs(virt.MoveX) > Mathf.Abs(hw.MoveX) ? virt.MoveX : hw.MoveX,
                Drive = hw.Drive || virt.Drive,
                Brace = hw.Brace || virt.Brace,
                Shove = hw.Shove || virt.Shove,
                Throw = hw.Throw || virt.Throw,
            };
        }

        private static ControlInput ReadDeviceInput(int teamId)
        {
            var input = new ControlInput();
#if ENABLE_INPUT_SYSTEM
            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                Systems_MatchMode.PlayMode mode = Systems_MatchMode.ActiveMode;
                input.MoveX = ResolveHorizontalKeys(
                    teamId,
                    mode,
                    kb.aKey.isPressed,
                    kb.dKey.isPressed,
                    kb.leftArrowKey.isPressed,
                    kb.rightArrowKey.isPressed);

                if (teamId == 0)
                {
                    bool onePlayer = mode == Systems_MatchMode.PlayMode.OnePlayer;
                    input.Drive = kb.wKey.isPressed || (onePlayer && kb.upArrowKey.isPressed);
                    input.Brace = kb.sKey.isPressed || (onePlayer && kb.downArrowKey.isPressed);
                    input.Shove = kb.spaceKey.isPressed;
                    input.Throw = kb.eKey.isPressed;
                }
                else
                {
                    input.Drive = kb.upArrowKey.isPressed;
                    input.Brace = kb.downArrowKey.isPressed;
                    input.Shove = kb.enterKey.isPressed || kb.numpadEnterKey.isPressed || kb.rightCtrlKey.isPressed;
                    input.Throw = kb.rightShiftKey.isPressed;
                }
            }

            if (Gamepad.all.Count > teamId)
            {
                Gamepad pad = Gamepad.all[teamId];
                float stickX = pad.leftStick.x.ReadValue();
                if (Mathf.Abs(stickX) > 0.2f) input.MoveX = stickX;
                input.Drive |= pad.leftStick.y.ReadValue() > 0.35f || pad.dpad.up.isPressed;
                input.Brace |= pad.leftStick.y.ReadValue() < -0.35f || pad.dpad.down.isPressed;
                input.Shove |= pad.buttonSouth.isPressed;
                input.Throw |= pad.buttonEast.isPressed || pad.rightShoulder.isPressed;
            }
#endif
            return input;
        }

        private void ApplyToBody(int teamId, Agent_Biped agent, Agent_BipedBody self, Agent_BipedBody opp, in ControlInput input)
        {
            if (self == null || self.Torso == null || self.Chest == null) return;

            // If trained PlayerPilot.onnx is deployed, stream live player commands directly
            // into the 13-joint neural muscle brain and layer only a light upright & footwork
            // stabilizer so every fighter physique stays balanced on 0.55 arena clay.
            if (agent != null && agent.IsPlayerPilotActive)
            {
                agent.SetPlayerPilotCommand(input.MoveX, input.Drive, input.Brace, input.Shove);
                self.ApplyHumanUprightStabilizer(input.MoveX, 1.20f);

                // Grounded biomechanical anti-L-sit & anti-slump guard (zero anti-gravity lift):
                // pure neural muscles step freely when tall & centered; if feet drift ahead of hips
                // or a leg locks straight out in front, knees flex to tuck feet back under hips.
                float hipH = self.Torso.position.y - agent.arenaGroundY;
                if (!input.Brace && !self.IsLimp && self.Chest.transform.up.y > 0.55f)
                {
                    self.GuardHumanLegPosture(hipH, input.MoveX);
                }

                float pilotNow = Time.time;
                float pilotMass = Mathf.Clamp(self.massScale, 0.85f, 1.35f);
                ControlOutput pilotOut = ComputeControlForces(
                    in input,
                    self.facingSign,
                    self.Stamina,
                    roundLive: true,
                    isLimp: self.IsLimp,
                    canShove: pilotNow >= _nextShoveAt[teamId],
                    canThrow: pilotNow >= _nextThrowAt[teamId],
                    currentVelX: self.Torso.linearVelocity.x);

                // Lower-body responsiveness assist alongside the 13 neural muscle joints.
                // Grounded-only stride unweighting (<= 22% body weight) keeps feet planted on clay.
                bool pilotMoving = Mathf.Abs(input.MoveX) > 0.05f || input.Drive;
                float pilotUnweight = (pilotMoving && !input.Brace && (self.FootDownNear || self.FootDownFar))
                    ? 150f * pilotMass
                    : 0f;
                Vector2 assistForce = pilotOut.TorsoForce * pilotMass;
                self.Torso.AddForce(new Vector2(assistForce.x * 0.42f, assistForce.y + pilotUnweight * 0.55f));
                self.Chest.AddForce(new Vector2(assistForce.x * 0.14f, pilotUnweight * 0.45f));
                if (self.Parts != null && self.Parts.Length > 5)
                {
                    if (self.Parts[1] != null) self.Parts[1].AddForce(new Vector2(assistForce.x * 0.13f, 0f));
                    if (self.Parts[4] != null) self.Parts[4].AddForce(new Vector2(assistForce.x * 0.13f, 0f));
                    if (self.Parts[2] != null) self.Parts[2].AddForce(new Vector2(assistForce.x * 0.09f, 0f));
                    if (self.Parts[5] != null) self.Parts[5].AddForce(new Vector2(assistForce.x * 0.09f, 0f));
                }

                if (input.Brace || (!pilotMoving && (self.FootDownNear || self.FootDownFar)))
                {
                    float damp = input.Brace ? 0.84f : 0.78f;
                    self.Torso.linearVelocity = new Vector2(self.Torso.linearVelocity.x * damp, self.Torso.linearVelocity.y);
                    self.Chest.linearVelocity = new Vector2(self.Chest.linearVelocity.x * damp, self.Chest.linearVelocity.y);
                    if (self.Parts != null && self.Parts.Length > 4)
                    {
                        if (self.Parts[1] != null) self.Parts[1].linearVelocity = new Vector2(self.Parts[1].linearVelocity.x * damp, self.Parts[1].linearVelocity.y);
                        if (self.Parts[4] != null) self.Parts[4].linearVelocity = new Vector2(self.Parts[4].linearVelocity.x * damp, self.Parts[4].linearVelocity.y);
                    }
                }

                if (pilotOut.TriggeredShove)
                {
                    _nextShoveAt[teamId] = pilotNow + SHOVE_COOLDOWN;
                    self.Chest.AddForce(pilotOut.ShoveImpulse * 0.65f, ForceMode2D.Impulse);
                    if (opp != null && opp.Torso != null
                        && Vector2.Distance(self.Torso.position, opp.Torso.position) < 1.35f)
                    {
                        opp.Torso.AddForce(pilotOut.ShoveImpulse * 0.65f, ForceMode2D.Impulse);
                    }
                    if (teamId == 0) ShoveCountA++; else ShoveCountB++;
                    Systems_UiAudioCues.PlayTap(0.95f);
                }
                if (pilotOut.TriggeredThrow)
                {
                    _nextThrowAt[teamId] = pilotNow + THROW_COOLDOWN;
                    self.Chest.AddTorque(pilotOut.ChestTorque, ForceMode2D.Impulse);
                    if (opp != null && opp.Chest != null
                        && Vector2.Distance(self.Torso.position, opp.Torso.position) < 1.45f)
                    {
                        opp.Chest.AddTorque(-pilotOut.ChestTorque * 0.85f, ForceMode2D.Impulse);
                        opp.Torso.AddForce(new Vector2(self.facingSign * 16f, 12f), ForceMode2D.Impulse);
                    }
                    if (teamId == 0) ThrowCountA++; else ThrowCountB++;
                    Systems_UiAudioCues.PlayTap(1.05f);
                }
                return;
            }

            // Advance gentle footwork stride only while actively moving left/right.
            if (Mathf.Abs(input.MoveX) > 0.05f || input.Drive)
            {
                _stridePhase[teamId] += Time.fixedDeltaTime * 7.5f;
            }

            // 1. Always focus on standing balanced (no auto-attack/auto-lunge).
            self.DriveHumanBalancePose(input.MoveX, input.Brace, _stridePhase[teamId]);

            float now = Time.time;
            float massFactor = Mathf.Clamp(self.massScale, 0.85f, 1.35f);
            ControlOutput outF = ComputeControlForces(
                in input,
                self.facingSign,
                self.Stamina,
                roundLive: true,
                isLimp: self.IsLimp,
                canShove: now >= _nextShoveAt[teamId],
                canThrow: now >= _nextThrowAt[teamId],
                currentVelX: self.Torso.linearVelocity.x);

            // 2. Apply gentle horizontal movement centered near/below CoM across Pelvis + Legs
            //    + light Chest so the feet travel with the torso with zero tipping moment.
            Vector2 scaledForce = outF.TorsoForce * massFactor;
            bool movingHoriz = Mathf.Abs(input.MoveX) > 0.05f || input.Drive;
            float strideUnweight = (movingHoriz && !input.Brace && (self.FootDownNear || self.FootDownFar))
                ? 195f * massFactor
                : 0f;
            self.Torso.AddForce(new Vector2(scaledForce.x * 0.38f, scaledForce.y + strideUnweight * 0.55f));
            self.Chest.AddForce(new Vector2(scaledForce.x * 0.14f, strideUnweight * 0.45f));
            if (self.Parts != null && self.Parts.Length > 5)
            {
                if (self.Parts[1] != null) self.Parts[1].AddForce(new Vector2(scaledForce.x * 0.14f, 0f));
                if (self.Parts[4] != null) self.Parts[4].AddForce(new Vector2(scaledForce.x * 0.14f, 0f));
                if (self.Parts[2] != null) self.Parts[2].AddForce(new Vector2(scaledForce.x * 0.10f, 0f));
                if (self.Parts[5] != null) self.Parts[5].AddForce(new Vector2(scaledForce.x * 0.10f, 0f));
            }

            // 3. Calm settling brake when no move key is held (or while bracing).
            bool idle = !movingHoriz;
            if (input.Brace || (idle && (self.FootDownNear || self.FootDownFar)))
            {
                float damp = input.Brace ? 0.86f : 0.90f;
                self.Torso.linearVelocity = new Vector2(self.Torso.linearVelocity.x * damp, self.Torso.linearVelocity.y);
                self.Chest.linearVelocity = new Vector2(self.Chest.linearVelocity.x * damp, self.Chest.linearVelocity.y);
            }

            if (outF.TriggeredShove)
            {
                _nextShoveAt[teamId] = now + SHOVE_COOLDOWN;
                self.Chest.AddForce(outF.ShoveImpulse, ForceMode2D.Impulse);
                if (opp != null && opp.Torso != null
                    && Vector2.Distance(self.Torso.position, opp.Torso.position) < 1.35f)
                {
                    opp.Torso.AddForce(outF.ShoveImpulse * 0.72f, ForceMode2D.Impulse);
                }
                if (teamId == 0) ShoveCountA++; else ShoveCountB++;
                Systems_UiAudioCues.PlayTap(0.95f);
            }
            if (outF.TriggeredThrow)
            {
                _nextThrowAt[teamId] = now + THROW_COOLDOWN;
                self.Chest.AddTorque(outF.ChestTorque, ForceMode2D.Impulse);
                if (opp != null && opp.Chest != null
                    && Vector2.Distance(self.Torso.position, opp.Torso.position) < 1.45f)
                {
                    opp.Chest.AddTorque(-outF.ChestTorque * 0.85f, ForceMode2D.Impulse);
                    opp.Torso.AddForce(new Vector2(self.facingSign * 16f, 12f), ForceMode2D.Impulse);
                }
                if (teamId == 0) ThrowCountA++; else ThrowCountB++;
                Systems_UiAudioCues.PlayTap(1.18f);
            }
        }
    }
}
