using UnityEngine;
using UnityEngine.UIElements;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace PoSumo
{
    /// RL-assisted human sumo technique controller for playable 1P & local 2P modes
    /// (items #3, #16, #17). The fighter's trained ONNX brain keeps balance and footwork
    /// while human input drives high-level sumo techniques:
    ///   - P1 (team 0): A/D move & lean, W tachiai drive, S low brace, Space shove, E throw
    ///   - P2 (team 1): Left/Right, Up drive, Down brace, Enter/RCtrl shove, RShift throw
    ///   - Gamepads 0/1 & mobile virtual touch pad feed the exact same pure force pipeline.
    public sealed class Systems_PlayerController : MonoBehaviour
    {
        public struct ControlInput
        {
            public float MoveX;    // -1..+1 horizontal lean/push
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

        public const float DRIVE_FORCE = 260f;
        public const float MOVE_FORCE = 195f;
        public const float SHOVE_IMPULSE = 38f;
        public const float THROW_TORQUE = 42f;
        public const float SHOVE_COOLDOWN = 0.55f;
        public const float THROW_COOLDOWN = 0.90f;
        public const float SHOVE_STAMINA = 0.08f;
        public const float THROW_STAMINA = 0.12f;

        private Systems_GameMatchManager _manager;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;
        private readonly ControlInput[] _virtualInput = new ControlInput[2];
        private readonly float[] _nextShoveAt = new float[2];
        private readonly float[] _nextThrowAt = new float[2];

        public int ShoveCountA { get; private set; }
        public int ShoveCountB { get; private set; }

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

        /// Pure, deterministic force calculator shared by runtime & unit tests.
        public static ControlOutput ComputeControlForces(
            in ControlInput input,
            int facingSign,
            float stamina01,
            bool roundLive,
            bool isLimp,
            bool canShove,
            bool canThrow)
        {
            var output = new ControlOutput();
            if (!roundLive || isLimp) return output;

            float fSign = facingSign >= 0 ? 1f : -1f;
            float staminaScale = Mathf.Lerp(0.45f, 1f, Mathf.Clamp01(stamina01));
            float fx = Mathf.Clamp(input.MoveX, -1f, 1f) * MOVE_FORCE * staminaScale;

            if (input.Drive)
            {
                fx += fSign * DRIVE_FORCE * staminaScale;
            }
            float fy = input.Brace ? -140f : 0f;
            output.TorsoForce = new Vector2(fx, fy);

            if (input.Shove && canShove && stamina01 >= SHOVE_STAMINA)
            {
                output.ShoveImpulse = new Vector2(fSign * SHOVE_IMPULSE * staminaScale, 6f);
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
            _bodyA = _manager.wrestlerA != null ? _manager.wrestlerA.GetComponent<Agent_BipedBody>() : null;
            _bodyB = _manager.wrestlerB != null ? _manager.wrestlerB.GetComponent<Agent_BipedBody>() : null;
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
                ApplyToBody(0, _bodyA, _bodyB, in input);
            }
            if (Systems_MatchMode.IsHumanControlled(1) && _bodyB != null)
            {
                ControlInput input = MergeInput(1, ReadDeviceInput(1));
                ApplyToBody(1, _bodyB, _bodyA, in input);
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
                if (teamId == 0)
                {
                    if (kb.aKey.isPressed) input.MoveX -= 1f;
                    if (kb.dKey.isPressed) input.MoveX += 1f;
                    input.Drive = kb.wKey.isPressed;
                    input.Brace = kb.sKey.isPressed;
                    input.Shove = kb.spaceKey.isPressed;
                    input.Throw = kb.eKey.isPressed;
                }
                else
                {
                    if (kb.leftArrowKey.isPressed) input.MoveX -= 1f;
                    if (kb.rightArrowKey.isPressed) input.MoveX += 1f;
                    input.Drive = kb.upArrowKey.isPressed;
                    input.Brace = kb.downArrowKey.isPressed;
                    input.Shove = kb.enterKey.isPressed || kb.rightCtrlKey.isPressed;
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

        private void ApplyToBody(int teamId, Agent_BipedBody self, Agent_BipedBody opp, in ControlInput input)
        {
            if (self == null || self.Torso == null || self.Chest == null) return;
            float now = Time.time;
            ControlOutput outF = ComputeControlForces(
                in input,
                self.facingSign,
                self.Stamina,
                roundLive: true,
                isLimp: self.IsLimp,
                canShove: now >= _nextShoveAt[teamId],
                canThrow: now >= _nextThrowAt[teamId]);

            self.Torso.AddForce(outF.TorsoForce);
            if (input.Brace)
            {
                self.Torso.linearVelocity = new Vector2(self.Torso.linearVelocity.x * 0.90f, self.Torso.linearVelocity.y);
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
                Systems_UiAudioCues.PlayTap(1.18f);
            }
        }
    }
}
