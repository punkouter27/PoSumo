using UnityEngine;

namespace PoSumo
{
    /// One physics step of everything a reward provider is allowed to see.
    ///
    /// Providers read this and the `Agent_BipedBody` they are handed; they never
    /// touch the `Agent` itself. That is the whole point of the split — a provider
    /// cannot call AddReward, SetReward or EndEpisode, so it is structurally
    /// incapable of the bug class where a shaping term quietly ends an episode.
    /// Shaping returns a number; episode control stays in `Agent_Biped`.
    ///
    /// Readonly struct, passed by `in`: this is constructed once per agent per
    /// physics step, so 10 bipeds at 50 Hz would otherwise be 500 heap allocations
    /// a second in the hottest path in the project.
    public readonly struct Reward_Context
    {
        /// Facing sign (+1 / -1). Every directional term is mirrored through this so
        /// one policy works facing either way.
        public readonly float FacingSign;
        /// World Y of the mat surface — what "planted" is measured against.
        public readonly float ArenaGroundY;

        public readonly Vector2 TorsoPosition;
        public readonly Vector2 TorsoVelocity;
        /// Torso Y from the previous step, for the rise-off-the-mat term.
        public readonly float LastTorsoY;

        /// Chest uprightness, 0..1.
        public readonly float Upright;
        /// Mean knee flexion, 0..1. Computed once by the agent because both schools
        /// gate on it.
        public readonly float KneeBend;

        /// Mean |action|, mean action², and mean |Δaction| over the 13 motors.
        public readonly float Energy;
        public readonly float Effort;
        public readonly float Jerk;

        /// Momentum delivered into the opponent since the last step, uncapped.
        public readonly float PendingImpact;

        /// True while a non-foot part is touching the mat.
        public readonly bool IsDown;

        public readonly bool HasOpponent;
        public readonly float OpponentX;
        /// Metres from the torso to the rim BEHIND it (the side away from the
        /// opponent), against the live mat. 0 or less = over the edge.
        /// float.MaxValue when there is no opponent and so no "behind".
        public readonly float EdgeBehind;

        /// Mean |a(t) - 2a(t-1) + a(t-2)| over the 13 motors: the second
        /// difference of the command. 0 on the first two steps of an episode.
        public readonly float Jerk2;
        /// Loaded foot slip this step, sum over both feet of load share x |vx|
        /// (m/s). See Reward_FootSlip.
        public readonly float Slip;
        /// Mean over the powered joints of (applied motor torque / torque cap)^2.
        public readonly float JointTorque2;
        /// Mean over the powered joints of (joint angular speed / 600 deg/s)^2.
        public readonly float JointVelocity2;
        /// Mean over the motors of the squared action change, (a_t - a_{t-1})^2.
        public readonly float ActionRate2;

        // Next-gen cleverness context fields (default 0/false so older call sites remain unchanged).
        public readonly float OpponentY;
        public readonly float OpponentVelX;
        public readonly float OpponentUpright;
        public readonly bool OpponentIsDown;
        /// Positive delta in territorial push advantage this step (from Systems_TacticalPlanner.ComputeRingEscape).
        public readonly float PushAdvantageDelta;

        public Reward_Context(float facingSign, float arenaGroundY, Vector2 torsoPosition,
                              Vector2 torsoVelocity, float lastTorsoY, float upright,
                              float kneeBend, float energy, float effort, float jerk,
                              float pendingImpact, bool isDown, bool hasOpponent,
                              float opponentX, float edgeBehind = float.MaxValue,
                              float jerk2 = 0f, float slip = 0f,
                              float jointTorque2 = 0f, float jointVelocity2 = 0f,
                              float actionRate2 = 0f,
                              float opponentY = 0f, float opponentVelX = 0f,
                              float opponentUpright = 1f, bool opponentIsDown = false,
                              float pushAdvantageDelta = 0f)
        {
            JointTorque2 = jointTorque2;
            JointVelocity2 = jointVelocity2;
            ActionRate2 = actionRate2;
            EdgeBehind = edgeBehind;
            Jerk2 = jerk2;
            Slip = slip;
            FacingSign = facingSign;
            ArenaGroundY = arenaGroundY;
            TorsoPosition = torsoPosition;
            TorsoVelocity = torsoVelocity;
            LastTorsoY = lastTorsoY;
            Upright = upright;
            KneeBend = kneeBend;
            Energy = energy;
            Effort = effort;
            Jerk = jerk;
            PendingImpact = pendingImpact;
            IsDown = isDown;
            HasOpponent = hasOpponent;
            OpponentX = opponentX;
            OpponentY = opponentY;
            OpponentVelX = opponentVelX;
            OpponentUpright = opponentUpright;
            OpponentIsDown = opponentIsDown;
            PushAdvantageDelta = pushAdvantageDelta;
        }

        /// NaN/Inf guard. Duplicated from `Agent_Biped.San` rather than shared,
        /// because every value that reaches a reward must pass one and a provider
        /// must not have to reach back into the agent to find it.
        public static float San(float v) => float.IsFinite(v) ? v : 0f;
    }
}
