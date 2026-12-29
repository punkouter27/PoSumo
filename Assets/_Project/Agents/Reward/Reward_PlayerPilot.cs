using UnityEngine;

namespace PoSumo
{
    /// Goal-conditioned reward provider for `PlayerPilot.onnx` — a muscle-driven
    /// active-ragdoll policy controlled by live 1P/2P player inputs (MoveX, Drive,
    /// Brace, Shove).
    ///
    /// Designed to train across 4 curriculum stages (balance & push recovery ->
    /// gentle forward/backward suri-ashi walking & reversals -> brace/drive/shove
    /// commands -> live contact sparring) while adhering to Po Game Standard
    /// smoothness penalties (joint torque^2, joint velocity^2, action rate^2, foot slip).
    public sealed class Reward_PlayerPilot
    {
        public struct PilotCommand
        {
            public float MoveX;   // world-space -1..+1
            public bool Drive;
            public bool Brace;
            public bool Shove;
        }

        public const float GENTLE_WALK_SPEED = 1.10f;
        public const float DRIVE_SPEED = 1.85f;
        public const float TARGET_HEIGHT_STAND = 0.96f;
        public const float TARGET_HEIGHT_BRACE = 0.72f;
        public const float TARGET_HEIGHT_DRIVE = 0.84f;

        private float _wVelTrack = 0.0080f;
        private float _wUpright = 0.0040f;
        private float _wHeight = 0.0030f;
        private float _wBalance = 0.0025f;
        private float _wCadence = 0.0025f;
        private float _wStillness = 0.0025f;
        private float _wBrace = 0.0030f;
        private float _wShove = 0.0045f;
        private float _wDrivePush = 0.0035f;

        private float _pEffort = 0.0004f;
        private float _pSlip = 0.0006f;
        private float _pJerk2 = 0.0003f;
        private float _pJointTorque = 0.0003f;
        private float _pJointVelocity = 0.00015f;
        private float _pActionRate = 0.0003f;

        public void OverridePenalties(
            float slip,
            float jerk2,
            float jointTorque,
            float jointVelocity,
            float actionRate,
            float effort)
        {
            _pSlip = slip;
            _pJerk2 = jerk2;
            _pJointTorque = jointTorque;
            _pJointVelocity = jointVelocity;
            _pActionRate = actionRate;
            _pEffort = effort;
        }

        /// Facing-local target horizontal speed (m/s) for a player command.
        public static float TargetFacingSpeed(in PilotCommand cmd, float facingSign)
        {
            if (cmd.Brace) return 0f;
            if (cmd.Drive) return DRIVE_SPEED;
            return Mathf.Clamp(cmd.MoveX, -1f, 1f) * facingSign * GENTLE_WALK_SPEED;
        }

        /// Target torso height above the clay (m) for a player command.
        public static float TargetTorsoHeight(in PilotCommand cmd)
        {
            if (cmd.Brace) return TARGET_HEIGHT_BRACE;
            if (cmd.Drive) return TARGET_HEIGHT_DRIVE;
            return TARGET_HEIGHT_STAND;
        }

        /// Pure, unit-testable reward calculation for one decision step.
        public float EvaluatePure(
            in PilotCommand cmd,
            in Reward_Context ctx,
            float comOffsetNorm,
            bool bothFeetDown,
            float chestAngVelDeg,
            float forearmForwardVel,
            float cadenceReward)
        {
            float vxFacing = Reward_Context.San(ctx.TorsoVelocity.x) * ctx.FacingSign;
            float vTarget = TargetFacingSpeed(in cmd, ctx.FacingSign);
            float velErr = vxFacing - vTarget;

            // 1. Velocity tracking (Gaussian kernel: peaks cleanly at vTarget, works for 0, +, and -).
            float velKernel = Mathf.Exp(-(velErr * velErr) / (2f * 0.45f * 0.45f));
            float total = velKernel * _wVelTrack;

            // 2. Upright posture (quadratic so leaning 25-30 deg loses meaningful reward).
            float upright = Mathf.Clamp01(ctx.Upright);
            total += (upright * upright) * _wUpright;

            // 3. Target hip height above mat (tall athletic stand vs low rooted brace).
            float height = Reward_Context.San(ctx.TorsoPosition.y) - ctx.ArenaGroundY;
            float hErr = height - TargetTorsoHeight(in cmd);
            total += Mathf.Exp(-(hErr * hErr) / (2f * 0.18f * 0.18f)) * _wHeight;

            // 4. Center of mass over midfoot (encourages real stepping instead of leaning).
            float com = Reward_Context.San(comOffsetNorm);
            total += Mathf.Exp(-(com * com) / (2f * 0.45f * 0.45f)) * _wBalance;

            // 5. Stepping cadence when moving vs calm planted balance when standing still.
            if (Mathf.Abs(vTarget) > 0.25f)
            {
                total += cadenceReward;
            }
            else
            {
                float angRad = Reward_Context.San(chestAngVelDeg) * Mathf.Deg2Rad;
                float calm = Mathf.Exp(-(angRad * angRad) / 0.5f);
                total += (bothFeetDown ? 1f : 0.25f) * calm * _wStillness;
            }

            // 6. Action-specific shaping (Brace, Shove, Drive).
            if (cmd.Brace)
            {
                float lowRooted = bothFeetDown ? Mathf.Clamp01(1f - Mathf.Abs(hErr) / 0.25f) : 0f;
                total += lowRooted * _wBrace;
            }
            if (cmd.Shove)
            {
                float thrust = Mathf.Clamp01(Reward_Context.San(forearmForwardVel) / 2.0f);
                float hitBonus = Mathf.Clamp01(ctx.PendingImpact * 0.35f);
                total += (thrust * 0.65f + hitBonus * 0.35f) * _wShove;
            }
            if (cmd.Drive && ctx.HasOpponent)
            {
                total += Mathf.Clamp(ctx.PushAdvantageDelta * 25f, -1f, 1f) * _wDrivePush;
            }

            // 7. Po Game Standard smoothness & efficiency penalties.
            total -= ctx.Effort * _pEffort;
            total -= ctx.Slip * _pSlip;
            total -= ctx.Jerk2 * _pJerk2;
            total -= ctx.JointTorque2 * _pJointTorque;
            total -= ctx.JointVelocity2 * _pJointVelocity;
            total -= ctx.ActionRate2 * _pActionRate;

            return Reward_Context.San(total);
        }

        /// Full evaluation reading live body kinematics & step cadence.
        public float Evaluate(
            Agent_BipedBody body,
            Reward_StepCadence cadence,
            in PilotCommand cmd,
            in Reward_Context ctx,
            float comOffsetNorm)
        {
            if (body == null) return 0f;
            float vTarget = TargetFacingSpeed(in cmd, ctx.FacingSign);
            float cadenceReward = (cadence != null && Mathf.Abs(vTarget) > 0.25f)
                ? cadence.Evaluate(body, ctx.ArenaGroundY, _wCadence)
                : 0f;

            float forearmVel = 0f;
            if (cmd.Shove)
            {
                float vn = body.ForearmNear != null ? body.ForearmNear.linearVelocity.x * ctx.FacingSign : 0f;
                float vf = body.ForearmFar != null ? body.ForearmFar.linearVelocity.x * ctx.FacingSign : 0f;
                forearmVel = Mathf.Max(vn, vf);
            }

            bool bothFeetDown = body.FootDownNear && body.FootDownFar;
            float chestAngVel = body.Chest != null ? body.Chest.angularVelocity : 0f;
            return EvaluatePure(in cmd, in ctx, comOffsetNorm, bothFeetDown, chestAngVel, forearmVel, cadenceReward);
        }
    }
}
