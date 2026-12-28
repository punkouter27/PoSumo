using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace PoSumo
{
    /// Builds a 14-part 2D ragdoll biped from primitive colliders at runtime.
    /// v02 body: 4-segment articulated torso (pelvis, lower back, upper back,
    /// chest) linked by 3 motorized spine joints, plus legs (hip/knee/ankle)
    /// and arms (shoulder/elbow) — 13 motors total.
    /// Right-facing geometry is defined once; facingSign = -1 mirrors it.
    /// All colliders of the same biped ignore each other (limbs pass through
    /// their own body) but still collide with the ground and the opponent.
    /// Runs BEFORE Agent_Biped (which has no explicit order, so it sits at 0).
    ///
    /// Agent_Biped.Awake ends with base.Awake(), and ML-Agents' Agent.Awake fires
    /// OnEpisodeBegin, which calls ResetPose() on this component. Awake order
    /// between two components on the SAME GameObject is undefined in Unity, so that
    /// only worked by luck: if this component had not built yet, ResetPose walked a
    /// null _thighs and threw. It won in SCN_SUMO opened directly and LOST on the
    /// scene load a tournament match arrives through — two NullReferenceExceptions
    /// per bout, in the path the game actually ships (the build boots into the
    /// bracket). Ordering this first makes Build() finish before any reset can run.
    [DefaultExecutionOrder(-400)]
    public sealed partial class Agent_BipedBody : MonoBehaviour
    {
        [Tooltip("Character sheet; when set, overrides teamColor/headSprite/body scales at Awake.")]
        public Agent_CharacterDefinition character;

        public int facingSign = 1;
        /// One base colour per fighter, taken from the character sheet in Awake, and
        /// used by every body part the character's `clothing` does NOT cover. The
        /// head is the only unconditional exception — it carries that fighter's face
        /// art instead. The per-part `tint` in PART_DEFS only shades this one colour
        /// for near/far depth; it never introduces a second hue, so bare skin always
        /// reads as a single identifiable colour.
        public Color teamColor = new Color(0.85f, 0.25f, 0.2f);

        /// The character's outfit, read once in Awake before Build(). A body with no
        /// character sheet (a bare training-scene biped) stays unclothed. Visual
        /// only: it changes a part's texture and renderer colour and nothing else —
        /// no mass, no collider, no observation — so it cannot invalidate a brain.
        private Agent_ClothingSpec _clothing;

        /// Set by `Systems_MatchRoster` on the second side of a MIRROR match, next
        /// to `teamColorOverride`, so the challenger's outfit tells itself apart from
        /// the original's as well. A hue rotation alone cannot separate two grey
        /// sweatpants (a hue shift on a near-neutral colour is still that colour),
        /// so the mirror side's garments are darkened too — see GarmentColor.
        [System.NonSerialized] public float clothingMirrorShift = 0f;

        /// Wins over `character.teamColor` when set, and set by nothing except
        /// `Systems_MatchRoster` on the second side of a MIRROR match (the bracket
        /// seeds five fighters into eight slots, so a fighter can and does meet
        /// itself — measured as a Nick-v-Nick FINAL on 2026-08-25).
        ///
        /// It has to be an override rather than an edit to the character sheet
        /// because both sides share the same ScriptableObject INSTANCE: writing
        /// `character.teamColor` would recolour the opponent too, and would dirty a
        /// shipped asset on disk in the Editor.
        ///
        /// NonSerialized on purpose — it is a per-bout decision, never scene data.
        [System.NonSerialized] public Color? teamColorOverride;

        private bool _faceArtFacesLeft;

        [Header("Build (1 = Matt's lightweight baseline)")]
        [Tooltip("Multiplies every part's mass. Heavyweight sumo ~2.")]
        public float massScale = 1f;
        [Tooltip("Widens the four torso segments (sumo belly). Heavyweight ~1.3.")]
        public float widthScale = 1f;
        [Tooltip("Multiplies joint motor torque caps to carry the extra mass.")]
        public float torqueScale = 1f;

        /// Whole-body torque multiplier for transient GAME-LAYER effects; 1 is
        /// normal. Written by `Systems_CrowdMomentum` and by nothing else.
        ///
        /// NonSerialized on purpose: it is runtime state, not configuration, and a
        /// serialized copy would be exactly the kind of stale scene value this
        /// project keeps getting bitten by. `ResetPose` does NOT clear it — the
        /// crowd system owns it and restores 1 in its own OnDisable, because a
        /// round boundary is not the same thing as the crowd going quiet.
        ///
        /// The training referee has no equivalent, so no brain has ever trained
        /// against this. Keep the magnitude small; see Systems_CrowdMomentum.
        [System.NonSerialized] public float adrenaline = 1f;

        [Tooltip("Optional face texture for the head (drawn right-facing; auto-flipped when facingSign is -1). Falls back to a plain circle.")]
        public Sprite headSprite;

        [Tooltip("Diameter of the head hitbox in metres, identical for every character regardless of face art. PHYSICS: changing this changes collision geometry and invalidates trained brains — 0.5 is what the previous art-derived collider measured, so it is the value that changes the dynamics least.")]
        public float headDiameter = 0.5f;

        // Dressing. Visual only: no extra rigidbodies, no extra colliders, no extra
        // joints, and nothing that touches a mass or a contact — so it cannot
        // change the dynamics a policy was trained against.
        //
        // The mawashi belt, the sagari cords and the chonmage topknot were built
        // and then REMOVED: at gameplay zoom the verlet cords and the knot read as
        // loose floating beads beside the body rather than as cloth and hair.
        // They are in git history if they get revisited.
        //
        // ShadowCaster2D shadows were removed once too. They are back, with the
        // fix for what made them read badly: every part is enrolled in ONE
        // CompositeShadowCaster2D on the biped root, so the 14 heavily-overlapping
        // parts are a single caster group and stop shadowing each other. Without
        // that grouping the body interior fills with self-shadow and the wrestler
        // reads as a dark blob instead of a lit figure.
        [Header("Dressing (visual only — cannot invalidate a trained brain)")]
        // The soft-tissue torso wobble (Systems_SoftBodyJiggle) was DELETED
        // 2026-08-26. It was the one thing that drew a body part somewhere its
        // collider was not, and it had been off behind a const since 2026-08-02.
        // Scenes may still serialize a stale `enableJiggle: 1`; nothing reads it.

        [Tooltip("Cast 2D shadows onto the dohyo. Needs Systems_ArenaLighting.keyCastsShadows on as well — casters with no casting light do nothing, and a casting light with no casters still allocates a shadow render texture every frame. OFF because measured captures showed no visible shadow at gameplay framing; see the note in Systems_ArenaLighting.")]
        public bool castShadows = false;

        [Header("Realism Physics Opt-Ins (default OFF for shipped brain compatibility)")]
        [Tooltip("Separates the head into its own Rigidbody2D on an unpowered damped neck HingeJoint2D (same total mass & action space).")]
        public bool enablePassiveNeck = false;
        [Tooltip("Enables forearm-vs-leg self-collision (leaves sagittal arm-vs-chest and left-vs-right scissor clear).")]
        public bool enableExtendedSelfCollision = false;
        [Tooltip("Raises static foot friction when planted low-speed and drops toward kinetic slide friction when slipping.")]
        public bool enableStaticKineticFootFriction = false;

        /// Runtime multiplier on fatigue accumulation (used for stalemate exhaustion resolution; 1 = normal).
        [System.NonSerialized] public float fatigueRateMultiplier = 1f;

        /// Opt-in articulated passive neck rigidbody and joint (null when enablePassiveNeck is false).
        public Rigidbody2D HeadRigidbody { get; private set; }
        public HingeJoint2D NeckJoint { get; private set; }

        [HideInInspector] public Rigidbody2D Torso;   // pelvis (root mass, ring-out tracking)
        [HideInInspector] public Rigidbody2D Chest;   // top segment (posture/lean sensing)
        [HideInInspector] public SpriteRenderer HeadRenderer; // face sprite (mood swaps)
        /// Alpha silhouette of the current face, kept in step with HeadRenderer.
        /// Systems_BodyDamage clips head decals against it.
        [HideInInspector] public SpriteMask HeadMask;
        [HideInInspector] public HingeJoint2D[] Joints;   // 10 motors
        [HideInInspector] public Rigidbody2D[] Parts;
        [HideInInspector] public List<Collider2D> AllColliders = new List<Collider2D>();

        /// This wrestler's own PoSumo/BodyLit material. Per-fighter rather than
        /// shared so Systems_BodySurface can write sweat and clay into it without
        /// the opponent getting sweaty too.
        public Material BodyMaterial { get; private set; }

        /// Every limb/torso art renderer, in PART_DEFS order. Head excluded — it
        /// carries face art and is swapped by Systems_FaceMood.
        public SpriteRenderer[] ArtRenderers { get; private set; }

        /// Alpha silhouette masks matching ArtRenderers, used by Systems_BodyDamage
        /// to clip limb/torso decals strictly inside the part's drawn edge.
        public SpriteMask[] ArtMasks { get; private set; }

        /// The head's own collider. The head is a compound child collider on the
        /// CHEST rigidbody and has no Sensor_Impact of its own, so a hit to the head
        /// arrives as a Chest collision — identifying it means comparing against
        /// this. Exposed for Systems_BodyDamage's head-KO check.
        public CircleCollider2D HeadCollider { get; private set; }

        /// One floor-contact sensor per collider (14 parts + the head hitbox), for
        /// the any-part-on-the-floor ring-out. Filled by Build().
        public Sensor_FloorContact[] FloorSensors { get; private set; }

        /// Unit-scale transform riding on the head, immune to face-art rescaling.
        /// Parent head decals here, never to HeadRenderer.transform — local units
        /// are metres.
        public Transform HeadDecalAnchor { get; private set; }

        // Spawn clearance above contact surfaces: enough to avoid frame-0
        // interpenetration, small enough that the feet are effectively already
        // planted when physics starts (a taller drop costs balance).
        private const float SPAWN_CLEARANCE = 0.01f;
        private const float MAX_ANGULAR_VELOCITY = 1080f; // deg/s clamp against physics blow-up
        // Art is drawn at EXACTLY collider size. An earlier version oversized it to
        // hide the seams between segments, but that made the drawing lie about the
        // physics: a limb appeared to touch the opponent while the colliders were
        // still apart. Accuracy wins — the drawn edge is the edge that collides.
        private const float ART_OVERLAP = 1f;

        private float[] _maxSpeed;   // deg/s per joint
        /// Last motor speed COMMAND actually written, deg/s and facing-signed.
        /// Slew-limited toward the action's target so the command cannot invert
        /// in one step - see MOTOR_REVERSAL_SECONDS.
        private float[] _motorSpeedCmd;
        private float[] _maxTorque;
        // Derived from _maxTorque once in Build(). Both are constant for the body's
        // whole life, and FixedUpdate is the hottest path in the project — 13 joints
        // per biped, 10 bipeds in a training scene, 50 Hz — so they are not worth
        // recomputing 6,500 times a second to get the same two numbers back.
        private float[] _passiveStiffness;   // N-m per degree
        private float[] _passiveDamping;     // N-m per deg/s
        private Vector3[] _initialLocalPos;
        private Quaternion[] _initialLocalRot;
        private Vector3 _initialHeadLocalPos;
        private Quaternion _initialHeadLocalRot;
        private PhysicsMaterial2D _footMatNear, _footMatFar;
        private Rigidbody2D[] _thighs;
        private float _headCellW, _headCellH; // chest local scale the head must compensate for

        private static Sprite _boxSprite, _torsoSprite, _circleSprite, _squareSprite;
        private static PhysicsMaterial2D _footMat, _bodyMat;

        /// Passive joint resistance, as a fraction of each joint's own motor
        /// budget. HingeJoint2D has no spring — that is a 3D-joint feature — so it
        /// is applied as an explicit restoring torque each physics step.
        ///
        /// Deliberately weak. This is ligament and antagonist muscle tone, not a
        /// second actuator: it biases the body toward its neutral pose and bleeds
        /// oscillation, without giving the policy something it has to overpower to
        /// move. Before this, every joint was either motor-driven or completely
        /// free, which is why unheld limbs swung like a pendulum.
        private const float PASSIVE_STIFFNESS_FRAC = 0.06f;   // of max torque at 90 deg off neutral
        private const float PASSIVE_DAMPING_FRAC = 0.10f;     // of max torque at 400 deg/s

        /// Hill's a/F0 for mixed skeletal muscle. Shapes how fast concentric torque
        /// falls off with shortening velocity; 0.25 is the textbook value.
        private const float HILL_A_F0 = 0.25f;
        /// Eccentric torque as a multiple of isometric. Real muscle resists a
        /// stretch harder than it shortens, which is what lets a braced fighter
        /// hold a shove without being driven back.
        private const float ECCENTRIC_GAIN = 1.5f;
        /// Muscle activation / deactivation time constants (seconds). Rise is
        /// faster than fall, as in vivo.
        private const float ACT_RISE_TAU = 0.05f;
        private const float ACT_FALL_TAU = 0.07f;

        /// Seconds a joint's motor command needs to travel its FULL range, i.e. to
        /// reverse from -maxSpeed to +maxSpeed.
        ///
        /// This is the other half of the activation dynamics below, and it was
        /// missing. `ApplyMotor` smoothed the TORQUE over 50-70 ms but wrote
        /// `motorSpeed` straight from the action, so the target VELOCITY could
        /// invert between two physics steps. A policy whose output alternates near
        /// the rails — which PPO's are prone to do, and which `jerkPenalty` only
        /// discourages rather than prevents — then whipped a knee across 1000 deg/s
        /// of command in 20 ms. That is the flicker: not the peak speed, but the
        /// instantaneous reversal.
        ///
        /// 0.12 s is roughly how quickly a person can reverse a loaded limb.
        private const float MOTOR_REVERSAL_SECONDS = 0.12f;

        /// Torque budget actually in force at each joint this step, after the
        /// force-velocity scaling and the activation lag. Persisted because the
        /// lag is a first-order filter over time, not a per-step function.
        private float[] _appliedTorque;

        /// PERIPHERAL FATIGUE, per joint, 0 = fresh and 1 = fully fatigued.
        ///
        /// The Hill curve above already makes fast motion weak, but it is memoryless:
        /// a joint that has been driven flat out for fifteen seconds delivers exactly
        /// as much torque as one that just started. That is the last place the body
        /// was an ideal machine rather than a muscle, and it is what let a bout be
        /// decided purely on who could hold full torque longest — which was always
        /// both of them.
        ///
        /// The model is the two-state reduction of Xia's three-compartment muscle
        /// fatigue model: a fraction of the joint's capacity moves from rested to
        /// fatigued at a rate proportional to the load being asked of it, and drains
        /// back at a rate proportional to how much of the capacity is idle. Both
        /// terms are scaled by the remaining pool, so fatigue saturates smoothly at
        /// 1 instead of running off, and recovery cannot overshoot below 0.
        private float[] _fatigue;

        /// Fatigue accumulation rate at full load, per second. The time constant is
        /// 1/rate ≈ 17 s against a 20 s round (`GameTuning.roundTimeoutSeconds`), so a
        /// fighter that holds maximum effort for a whole round arrives at the bell
        /// around 0.70 fatigued and a fighter that paces itself does not. Faster than
        /// this and the round is decided by the clock rather than by the wrestling;
        /// slower and the term may as well not exist.
        private const float FATIGUE_RATE = 0.06f;
        /// Recovery rate at zero load, per second — deliberately slower than a real
        /// unloaded muscle's, because the only genuinely unloaded moments in a bout
        /// are between rounds, and `ResetPose` already clears fatigue outright there.
        /// What this actually governs is how much a joint recovers during the parts of
        /// a bout it is not driving, which is a partial, loaded recovery.
        private const float RECOVERY_RATE = 0.10f;
        /// Fraction of the torque budget that fatigue can take away. At 1.0 a tired
        /// fighter would go completely limp, which is not what happens — a fatigued
        /// muscle loses a large share of its maximum voluntary contraction but keeps
        /// working. 0.35 leaves a fully spent joint at 65% strength.
        private const float FATIGUE_DEPTH = 0.35f;

        /// End-range passive stiffening. Real joints are slack in mid-range and get
        /// very stiff in the last stretch before the stop; a single linear spring
        /// (what this used to be) is equally stiff everywhere and lets limbs park
        /// against their limits. Cubic in the fraction of range used past the knee
        /// point, added on top of the linear term.
        private const float END_RANGE_KNEE = 0.7f;    // fraction of half-range where stiffening starts
        private const float END_RANGE_GAIN = 6f;      // multiple of the linear term at the very stop

        // NOT YET IMPLEMENTED: passive neck.
        //
        // The head is a compound collider on the Chest rigidbody with its 6 kg
        // folded into Chest's 13, so it cannot bob or whip on impact. Making it a
        // real segment needs its own Rigidbody2D and an unpowered hinge — powered
        // is not an option, because Agent_Biped builds observations by looping over
        // ActionCount, so a 14th driven joint would change the action space AND
        // the 44-obs vector, invalidating every brain's input and output layer.
        //
        // The reason it is not done here: the head would have to leave PART_DEFS'
        // parallel arrays, which index ArtRenderers (head is deliberately excluded
        // from those, it carries face art) and back every loop that limps, freezes
        // and resets Parts[]. A neck wired in halfway leaves the head still
        // simulating after the match-end freeze. It needs its own pass.

        /// Head draw order, and the layer table it lives in:
        ///
        ///   far limbs -3/-2, trunk 0, near legs 2, NEAR ARM 3, limb decals 4,
        ///   HEAD 5, head decals 6.
        ///
        /// INVARIANT: the head outranks the largest `sorting` in PART_DEFS **plus
        /// one**, so a fighter's own limbs can never hide its face and neither can
        /// what is painted on them. The plus one is Systems_BodyDamage: a bruise
        /// rides `host.sortingOrder + 1`, so a near-arm decal sits at 4, and a head
        /// at 4 would tie with it — an arm crossing the face would leave its bruise
        /// floating on the photo. Raise a part past 3 and this constant moves too.
        ///
        /// This has now gone both ways and the history is the reason for the rule.
        /// The head sat at 1 under near arms at 3 for most of the project and the
        /// face vanished in every clinch (fixed 2026-09-05 by raising it to 4).
        /// On 2026-09-22 the near arm was then lifted to 6 for a "one arm in front
        /// of the face, one behind" read — which is correct for a figure standing
        /// at ease and wrong for THIS one: a sumo guard carries both hands at
        /// head height for the whole bout, so in live captures the near upper arm
        /// and forearm sat across the face photo almost continuously (measured
        /// 2026-10-04, Nick and Matt both). The face is the only part of a fighter
        /// that says who it is. Restored to 3.
        private const int HEAD_SORTING = 5;

        private struct PartDef
        {
            public string name; public float w, h, mass, x, y;
            public bool circle, isFoot; public int sorting; public float tint;
            public PartDef(string n, float w_, float h_, float m, float x_, float y_,
                           int sort, float tint_, bool circ = false, bool foot = false)
            { name = n; w = w_; h = h_; mass = m; x = x_; y = y_; sorting = sort; tint = tint_; circle = circ; isFoot = foot; }
        }

        private struct JointDef
        {
            public int child, parent; public float ax, ay, min, max, torque, speed;
            /// False for joints the policy does not drive. They still carry limits
            /// and passive resistance, but their motor is DISABLED — leaving it on
            /// would not make them free, it would make them a brake: Build() sets
            /// motorSpeed 0, so an un-driven motor actively holds the joint still at
            /// its full torque budget. Unpowered joints must come AFTER every
            /// powered one, because ApplyMotor indexes 0..ActionCount-1.
            public bool powered;
            public JointDef(int c, int p, float ax_, float ay_, float mn, float mx, float t, float s,
                            bool pow = true)
            { child = c; parent = p; ax = ax_; ay = ay_; min = mn; max = mx; torque = t; speed = s; powered = pow; }
        }

        // Right-facing layout. Heights: ankle 0.10, knee 0.533, hip 0.964,
        // spine joints 1.130 / 1.259 / 1.388, shoulder 1.471, elbow 1.144.
        // 69.6 kg — see the TotalMass property, which is the number to trust.
        //
        // MASSES track Winter's anthropometric fractions and are unchanged:
        // thigh 10.1% (vs 10.0), shin 5.0% (4.65), foot 1.44% (1.45), torso
        // chain 54.6% (57.8); the arms run ~20-28% heavy on purpose.
        //
        // LENGTHS did not, and were re-derived against Winter for a 1.76 m body.
        // Every limb had been 8-18% short — shank 0.38 against 0.246H = 0.433,
        // foot 0.22 against 0.152H = 0.268, upper arm 0.30 against 0.186H = 0.327
        // — while the trunk ran long at 0.55 against 0.288H = 0.507. Short shanks
        // and short feet mean a short stride and a small base of support, which
        // works directly against the sumo stance the shaping now asks for.
        // The legs grew 0.084 m and the trunk gave back 0.043, so standing height
        // rises only ~2%. The whole chain below is derived from those lengths:
        // change a segment and the joint anchors above it must move with it.
        private static readonly PartDef[] PART_DEFS =
        {
            new PartDef("Pelvis",    0.32f,  0.18f,  11f,  0f,    1.054f,  0, 1f),
            new PartDef("ThighNear", 0.14f,  0.431f,  7f,  0f,    0.749f,  2, 0.95f),
            new PartDef("ShinNear",  0.11f,  0.433f,  3.5f, 0f,   0.317f,  2, 0.95f),
            new PartDef("FootNear",  0.20f,  0.08f,   0.8f, 0.026f, 0.04f,  2, 0.95f, false, true),
            new PartDef("ThighFar",  0.14f,  0.431f,  7f,  0f,    0.749f, -2, 0.78f),
            new PartDef("ShinFar",   0.11f,  0.433f,  3.5f, 0f,   0.317f, -2, 0.78f),
            new PartDef("FootFar",   0.20f,  0.08f,   0.8f, 0.026f, 0.04f, -2, 0.78f, false, true),
            new PartDef("LowerBack", 0.30f,  0.14f,   7f,  0f,    1.195f,  0, 0.97f),
            new PartDef("UpperBack", 0.31f,  0.14f,   7f,  0f,    1.324f,  0, 0.99f),
            new PartDef("Chest",     0.34f,  0.18f,  13f,  0f,    1.471f,  0, 1f),
            new PartDef("UArmNear",  0.10f,  0.327f,  2.5f, 0f,   1.308f,  3, 0.9f),
            new PartDef("FArmNear",  0.09f,  0.28f,   1.8f, 0f,   1.004f,  3, 0.9f),
            new PartDef("UArmFar",   0.10f,  0.327f,  2.5f, 0f,   1.308f, -3, 0.76f),
            new PartDef("FArmFar",   0.09f,  0.28f,   1.8f, 0f,   1.004f, -3, 0.76f),
            // TOES (metatarsophalangeal segment). APPENDED, never inserted: Parts[3]
            // and Parts[6] are the feet by index, and Systems_BodyDamage.RegionOf
            // switches on the part index, so renumbering the existing table would
            // silently re-map damage regions and the foot accessors.
            //
            // The feet above were SHORTENED 0.268 -> 0.20 and lightened 1.0 -> 0.8 to
            // pay for these, so total foot length stays at Winter's 0.152H = 0.268 m
            // and total foot mass at 1.0 kg. The heel does not move: it sat at
            // x = 0.06 - 0.268/2 = -0.074, and 0.026 - 0.20/2 is the same -0.074.
            //
            // isFoot MUST be true. Not for the friction material (though they want
            // that too) but because Build() puts a Sensor_BodyPartContact on every
            // NON-foot part, and that sensor is what feeds NonFootGroundContacts ->
            // IsDown. A toe registered as a body part would mean every fighter is
            // permanently "down" from the moment it stands up.
            new PartDef("ToeNear",   0.068f, 0.06f,   0.2f, 0.160f, 0.03f,  2, 0.95f, false, true),
            new PartDef("ToeFar",    0.068f, 0.06f,   0.2f, 0.160f, 0.03f, -2, 0.78f, false, true),
        };

        // child, parent, anchor(x,y in root space), min, max (deg), torque, speed
        //
        // RANGES. The ankle, the three spine joints and the shoulders were SYMMETRIC,
        // which no human joint is. Symmetry was deliberate restraint at the time —
        // the sign convention below had already produced one project-long bug and
        // widen-symmetric is the change that cannot be wrong — with an explicit note
        // to make them asymmetric only after probing the sign. THAT PROBE IS NOW DONE,
        // and its method is recorded here because it is reusable and cheap:
        //
        //   The three measured joints (hip, knee, elbow) give three independent
        //   checks of any candidate rule. Take a joint, rotate the CHILD by theta
        //   (CCW positive) and its up vector becomes (-sin theta, cos theta), so
        //   SignedAngle(parent.up, child.up) = theta and, by the measured -1.00 ratio
        //   below, jointAngle = -theta * facingSign. Ask which way the DISTAL end of
        //   the child moves for the named anatomical action, and the sign falls out.
        //   Run against the knee: flexion takes the heel backward (-x), so the shin's
        //   +y tilts to +x, theta < 0, jointAngle > 0 — and the measured knee range is
        //   (0..150) with flexion positive. Against the elbow: flexion takes the hand
        //   forward (+x), theta > 0, jointAngle < 0 — measured (-150..0). Against the
        //   hip: flexion takes the knee forward (+x), theta > 0, jointAngle < 0 —
        //   measured (-120..30). Three for three, so the rule is sound.
        //
        //   Note jointAngle is FACING-INVARIANT: the raw geometry flips with
        //   facingSign and the formula multiplies it back out, which is why one set of
        //   asymmetric limits serves both facings. That is also why the existing
        //   hip/knee/elbow limits work at all.
        //
        // Applying it to the four unprobed joints:
        //   ankle    +/-35 -> (-20..50). Plantarflexion (toe down) tilts the foot's
        //            +y toward +x, so theta < 0 and PLANTARFLEXION IS POSITIVE. Human
        //            is ~20 dorsi / ~50 plantar; total ROM is unchanged at 70 deg, it
        //            is now in the right place. This matters more than it sounds:
        //            plantarflexion is the drive that pushes a sumo forward off the
        //            mat, and it had 35 deg of a needed 50 while spending 15 deg on a
        //            dorsiflexion nobody uses.
        //   toe(MTP) +/-35 -> (-60..30). Toe-tip up tilts the toe's +y toward -x, so
        //            theta > 0 and EXTENSION IS NEGATIVE. Human ~60 extension / ~30
        //            flexion. Extension is the half that matters — it is what the MTP
        //            does as the heel rises through toe-off.
        //   spine    +/-20 -> (-12..30) each. Trunk flexion takes the segment's top
        //            forward (+x), theta < 0, so FLEXION IS POSITIVE. Human lumbar +
        //            thoracic is ~80-90 flexion against ~30-35 extension; over three
        //            segments that is 90 flexion / 36 extension. The old symmetric
        //            +/-60 total gave a fighter 60 deg of backward bend it has no
        //            business having, and only 60 of the forward fold a sumo drive
        //            posture is built on.
        //   shoulder +/-120 -> (-175..60). Arm forward takes the elbow to +x,
        //            theta > 0, so FLEXION IS NEGATIVE. Human ~180 flexion / ~60
        //            extension; 175 rather than 180 keeps the limit off the wrap
        //            singularity. This buys the overhead reach a real grapple uses and
        //            takes away 60 deg of the backward throw the old range allowed.
        //
        // SIGN CONVENTION — measured, do not re-derive by eye. The three asymmetric
        // joints (hip, knee, elbow) were inverted for the whole life of the project.
        // HingeJoint2D.jointAngle here is the NEGATIVE of the geometric rotation of
        // the child segment relative to its parent: measuring
        //     Vector2.SignedAngle(parent.transform.up, child.transform.up) * facingSign
        // against jointAngle gives a ratio of exactly -1.00 on every joint tested.
        // So a range written as if it were geometric bends the limb the wrong way.
        // The old values gave a bird leg — knee (-150..0) swung the shin FORWARD,
        // elbow (0..150) swung the forearm BACKWARD, and hip (-30..120) gave 120
        // degrees of extension with only 30 of flexion, so the fighter could neither
        // crouch nor drive off a loaded leg. Negated and swapped:
        //   hip   (-30..120) -> (-120..30)  120 flexion / 30 extension
        //   knee  (-150..0)  -> (0..150)    150 flexion, hard stop at straight
        //   elbow (0..150)   -> (-150..0)   150 flexion, hard stop at straight
        // The symmetric joints are unaffected by the sign and keep their values.
        // Agent_Biped.KneeBendFactor() reads knee flexion as POSITIVE jointAngle and
        // must be flipped with these if they ever move again.
        //
        // TORQUE. Legs were already realistic (hip 300, knee 250, ankle 120 N-m
        // against human peaks of ~250-300 / ~250-300 / ~150-200). The upper body
        // was 2-4x human and is brought back: the three spine joints ran 400 N-m
        // EACH against a human trunk-extensor peak of ~300-500 N-m in total, and
        // that surplus is what let the torso catapult the whole body around.
        //   spine    400 -> 180 each (540 total, still generous for a sumo)
        //   shoulder 150 -> 80  (human ~50-100)
        //   elbow    100 -> 60  (human ~50-70)
        private static readonly JointDef[] JOINT_DEFS =
        {
            new JointDef(1, 0,  0f, 0.964f,-120f,  30f, 300f, 260f), // hip near
            new JointDef(2, 1,  0f, 0.533f,   0f, 150f, 250f, 320f), // knee near
            new JointDef(3, 2,  0f, 0.10f,  -20f,  50f, 160f, 220f), // ankle near
            new JointDef(4, 0,  0f, 0.964f,-120f,  30f, 300f, 260f), // hip far
            new JointDef(5, 4,  0f, 0.533f,   0f, 150f, 250f, 320f), // knee far
            new JointDef(6, 5,  0f, 0.10f,  -20f,  50f, 160f, 220f), // ankle far
            new JointDef(7, 0,  0f, 1.130f, -12f,  30f, 180f, 160f), // spine 1 (pelvis->lower back)
            new JointDef(8, 7,  0f, 1.259f, -12f,  30f, 180f, 160f), // spine 2 (lower->upper back)
            new JointDef(9, 8,  0f, 1.388f, -12f,  30f, 180f, 160f), // spine 3 (upper back->chest)
            new JointDef(10, 9, 0f, 1.471f,-175f,  60f,  80f, 320f), // shoulder near (on chest)
            new JointDef(11,10, 0f, 1.144f,-150f,   0f,  60f, 320f), // elbow near
            new JointDef(12, 9, 0f, 1.471f,-175f,  60f,  80f, 320f), // shoulder far (on chest)
            new JointDef(13,12, 0f, 1.144f,-150f,   0f,  60f, 320f), // elbow far
            // MTP (toe) joints — UNPOWERED, and they must stay last. ApplyMotor and
            // CollectObservations both index 0..ActionCount-1, so appending here adds
            // a joint to the body without touching the 13-action / 42-obs contract
            // that every trained brain depends on.
            //
            // Unpowered but not inert: they carry limits and the same passive
            // stiffness and damping as every other joint, which is what a real MTP
            // is during stance — a sprung hinge that stores energy as the heel rises
            // and returns it at toe-off. Before this the foot was one rigid box, so
            // push-off simply stopped at a flat plate and the gait could only shuffle.
            //
            // Anchor sits where the shortened foot now ends: -0.074 + 0.20 = 0.126.
            // Range is symmetric for the same reason the ankle is — the real MTP is
            // asymmetric (~60 extension, ~30 flexion) but the sign has to be measured
            // here, not assumed.
            new JointDef(14, 3, 0.126f, 0.04f, -60f, 30f, 40f, 400f, false), // toe near
            new JointDef(15, 6, 0.126f, 0.04f, -60f, 30f, 40f, 400f, false), // toe far
        };

        private void Awake()
        {
            // Training-only: `-posumoFighter <Name>` swaps the fighter. Inert in the game.
            character = Systems_TrainingFighter.Resolve(character);
            if (character != null)
            {
                teamColor = character.teamColor;
                headSprite = character.headSprite;
                massScale = character.massScale;
                widthScale = character.widthScale;
                torqueScale = character.torqueScale;
                _faceArtFacesLeft = character.faceArtFacesLeft;
            }
            // AFTER the character block, so a mirror match's second side keeps every
            // other property of the shared sheet and changes only its colour.
            if (teamColorOverride.HasValue)
            {
                teamColor = teamColorOverride.Value;
            }
            // After the character block (the outfit lives on the sheet) and after
            // the override block (a mirror challenger shifts its garments too), but
            // before Build(), which is what paints them.
            _clothing = character != null && character.clothing != null
                      ? character.clothing
                      : new Agent_ClothingSpec();
            if (Systems_TrainingFlags.ForcePassiveNeck) enablePassiveNeck = true;
            if (Systems_TrainingFlags.ForceExtendedSelfCollision) enableExtendedSelfCollision = true;
            if (Systems_TrainingFlags.ForceStaticKineticFriction) enableStaticKineticFootFriction = true;
            Build();
        }

        /// Limb sprite: a rounded capsule, not the old 4x4 white square. Parts are
        /// scaled by their transform, so the corner rounding is stretched into an
        /// ellipse per part — which is exactly what a limb end should look like.
        /// Edges are antialiased in the alpha so the silhouette stays smooth at the
        /// large scale factors the body uses.
        /// Limb sprite. Radius 0.5 makes it a true ellipse in local space, which is
        /// exactly the shape a CapsuleCollider2D of size (1,1) takes under the same
        /// non-uniform part scale — so the drawn limb and the colliding limb are the
        /// same shape, and a kick connects where it looks like it connects.
        public static Sprite BoxSprite() => RoundedSprite(ref _boxSprite, 0.5f);

        /// Soft-cornered rectangle. NOT used for body parts any more — see
        /// SquareSprite — but kept for dressing (the mawashi band) that has no
        /// collider and therefore nothing to be accurate to.
        public static Sprite TorsoSprite() => RoundedSprite(ref _torsoSprite, 0.14f);

        /// Exact rectangle for every part that collides with a BoxCollider2D:
        /// the four torso segments and the two feet.
        ///
        /// These were drawn with TorsoSprite's 0.14 corner radius, which insets
        /// the DRAWN edge from the box that actually collides — so a chest-to-chest
        /// shove connected slightly before the art touched, and a foot looked
        /// rounder than the flat sole standing on the clay. The rule this body
        /// already follows for limbs (the drawn edge IS the colliding edge) now
        /// holds for the trunk too.
        ///
        /// Four texels of solid white: the sprite quad's own edge is the silhouette,
        /// so it matches the collider exactly at any non-uniform scale.
        public static Sprite SquareSprite()
        {
            if (_squareSprite == null)
            {
                const int S = 4;
                var tex = new Texture2D(S, S, TextureFormat.RGBA32, false)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
                for (int rowIndex = 0; rowIndex < S; rowIndex++)
                {
                    for (int columnIndex = 0; columnIndex < S; columnIndex++)
                    {
                        tex.SetPixel(columnIndex, rowIndex, Color.white);
                    }
                }
                tex.Apply();
                _squareSprite = Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), S,
                                              0, SpriteMeshType.FullRect);
            }
            return _squareSprite;
        }

        private static Sprite RoundedSprite(ref Sprite cache, float radiusFraction)
        {
            if (cache == null)
            {
                const int S = 128;
                float RADIUS = S * radiusFraction;
                var tex = new Texture2D(S, S, TextureFormat.RGBA32, false)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
                float half = S * 0.5f;
                float inner = half - RADIUS;
                for (int rowIndex = 0; rowIndex < S; rowIndex++)
                {
                    for (int columnIndex = 0; columnIndex < S; columnIndex++)
                    {
                        // Distance to the rounded-rect boundary, in pixels.
                        float dx = Mathf.Max(Mathf.Abs(columnIndex + 0.5f - half) - inner, 0f);
                        float dy = Mathf.Max(Mathf.Abs(rowIndex + 0.5f - half) - inner, 0f);
                        float distance = Mathf.Sqrt(dx * dx + dy * dy);
                        float alpha = Mathf.Clamp01((RADIUS - distance) / 1.5f);
                        tex.SetPixel(columnIndex, rowIndex, new Color(1f, 1f, 1f, alpha));
                    }
                }
                tex.Apply();
                cache = Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), S,
                                      0, SpriteMeshType.FullRect);
            }
            return cache;
        }

        public static Sprite CircleSprite()
        {
            if (_circleSprite == null)
            {
                const int S = 64;
                var tex = new Texture2D(S, S, TextureFormat.RGBA32, false);
                float r = S / 2f - 1f;
                for (int rowIndex = 0; rowIndex < S; rowIndex++)
                    for (int columnIndex = 0; columnIndex < S; columnIndex++)
                    {
                        float d = Vector2.Distance(new Vector2(columnIndex + 0.5f, rowIndex + 0.5f), new Vector2(S / 2f, S / 2f));
                        tex.SetPixel(columnIndex, rowIndex, d <= r ? Color.white : Color.clear);
                    }
                tex.Apply();
                _circleSprite = Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), S);
            }
            return _circleSprite;
        }

        /// Enrols one Art child in this wrestler's shadow caster group.
        /// ShadowCaster2D.Awake derives an empty shape path from the Renderer on
        /// the same GameObject, so no shape has to be authored here — but it means
        /// the component must be added AFTER the SpriteRenderer, which is why this
        /// is a call at the end of the part loop rather than part of the prefab-ish
        /// setup above.
        private void AddShadowCaster(GameObject art)
        {
            if (!castShadows)
            {
                return;
            }
            var caster = art.AddComponent<ShadowCaster2D>();
            // CastShadow, not CastAndSelfShadow: the body is lit by the rig and the
            // BodyLit shader, and self-shadowing on top of that only muddies the
            // limbs. The shadow this wants to sell is the one on the clay.
            caster.castingOption = ShadowCaster2D.ShadowCastingOptions.CastShadow;
            caster.selfShadows = false;
            caster.castsShadows = true;
        }

        private void Build()
        {
            if (_footMat == null)
            {
                _footMat = new PhysicsMaterial2D("Foot") { friction = 0.9f, bounciness = 0f };
                _bodyMat = new PhysicsMaterial2D("Body") { friction = 0.4f, bounciness = 0f };
            }

            int n = PART_DEFS.Length;
            Parts = new Rigidbody2D[n];
            ArtRenderers = new SpriteRenderer[n];
            ArtMasks = new SpriteMask[n];
            BodyMaterial = Systems_ArenaLighting.CreateBodyMaterial($"PoSumo_Body_{name}");
            var thighs = new List<Rigidbody2D>();
            var floorSensors = new List<Sensor_FloorContact>(16);

            // One caster group for the whole wrestler. ShadowCasterGroup2DManager
            // walks up from each ShadowCaster2D to the nearest ShadowCasterGroup2D
            // ancestor, so putting this on the root before the parts are built is
            // what stops the 14 overlapping parts self-shadowing into a dark blob.
            // Same intent as the pairwise collision ignores: a biped is one object.
            if (castShadows)
            {
                gameObject.AddComponent<CompositeShadowCaster2D>();
            }

            for (int index = 0; index < n; index++)
            {
                var d = PART_DEFS[index];
                var go = new GameObject(d.name);
                go.transform.SetParent(transform, false);
                go.transform.localPosition = new Vector3(d.x * facingSign, d.y + SPAWN_CLEARANCE, 0);

                float w = d.w * (IsTorsoPart(d.name) ? widthScale : 1f);
                go.transform.localScale = new Vector3(w, d.h, 1f);

                // The art lives on a child scaled slightly larger than the collider,
                // so neighbouring parts overlap and the body reads as one creature.
                // Drawn at exact collider size, the 4-segment spine and the leg
                // chain show a seam at every joint. Physics is untouched: only this
                // child is oversized.
                var art = new GameObject("Art");
                art.transform.SetParent(go.transform, false);
                art.transform.localScale = new Vector3(ART_OVERLAP, ART_OVERLAP, 1f);

                // Limbs are capsule-shaped; the trunk and the feet stay boxy so their
                // flat faces (chest-to-chest shoving, sole-on-clay) collide flat.
                bool boxy = IsTorsoPart(d.name) || d.isFoot;

                var sr = art.AddComponent<SpriteRenderer>();
                // Drawn shape == colliding shape, part for part. Boxy parts get an
                // exact rectangle (BoxCollider2D); limbs get the ellipse that a
                // unit CapsuleCollider2D becomes under the part's own scale. Only
                // the head is exempt: it carries face art on a CircleCollider2D.
                //
                // Clothing swaps the TEXTURE inside that silhouette and never the
                // silhouette itself: Agent_Fabric draws the same ellipse or
                // rectangle with a weave pattern in its RGB, so no collider moves
                // and no trained brain can be invalidated by what a fighter wears.
                Color partColor = PartColor(index, out Agent_Fabric.Weave weave);
                sr.sprite = weave != Agent_Fabric.Weave.None ? Agent_Fabric.Sprite(weave, boxy)
                          : d.circle ? CircleSprite()
                          : boxy ? SquareSprite()
                          : BoxSprite();
                sr.color = new Color(partColor.r * d.tint, partColor.g * d.tint, partColor.b * d.tint, 1f);
                sr.sortingOrder = d.sorting;
                // This fighter's body material so the light rig shapes the limbs and
                // the sweat/clay terms apply; the per-part tint stays on the
                // renderer, which costs no extra material.
                sr.sharedMaterial = BodyMaterial;
                ArtRenderers[index] = sr;

                // Disjoint per-layer clipping mask so limb/torso decals never hang
                // off a narrow capsule edge into empty air. Unity's custom range
                // is (back, front]: back exclusive, front inclusive.
                var partMask = art.AddComponent<SpriteMask>();
                if (partMask != null)
                {
                    partMask.sprite = sr.sprite;
                    partMask.alphaCutoff = 0.1f;
                    partMask.isCustomRangeActive = true;
                    // Unity clamps back <= front and front >= back, so widen back first
                    // to handle both negative (-3..-2) and positive (5..6) layer ranges.
                    partMask.backSortingOrder = short.MinValue;
                    partMask.frontSortingOrder = d.sorting + 1;
                    partMask.backSortingOrder = d.sorting;
                    ArtMasks[index] = partMask;
                }

                // Shadow shape comes from this renderer's bounds: ShadowCaster2D
                // .Awake fills an empty shape path from the Renderer it sits on, so
                // the caster must go on the Art child (which has the sprite), not on
                // the physics GameObject (which has none).
                AddShadowCaster(art);


                var rb = go.AddComponent<Rigidbody2D>();
                rb.mass = d.mass * SegmentMassScale(d.name);
                // Soft tissue. Real limbs are not frictionless linkages: muscle,
                // fat and skin dissipate energy continuously, which is most of why
                // a living body does not ring like a pendulum. At the old 0.05 the
                // ragdoll had effectively no passive damping and every limb whipped
                // and oscillated, which read as a puppet wearing motors.
                rb.linearDamping = 0.25f;
                // 0.8 was ~16x Unity's default and was doing the job the actuator
                // model should do: bleeding off rotational energy everywhere to stop
                // an ideal servo catapulting the body. With the Hill curve and the
                // activation lag in ApplyMotor that brake is no longer load-bearing,
                // and at 0.8 it also flattened the follow-through a real body has.
                rb.angularDamping = 0.35f;
                rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;

                // Collider shape follows the drawn shape so contacts happen exactly
                // where the art says they should. A capsule limb inside a box
                // collider left a visible gap at the rounded tip — the leg would
                // "kick" the opponent through empty space.
                Collider2D col;
                if (boxy)
                {
                    col = go.AddComponent<BoxCollider2D>();
                }
                else
                {
                    var capsule = go.AddComponent<CapsuleCollider2D>();
                    capsule.size = Vector2.one;                     // scaled to the part by the transform
                    capsule.direction = CapsuleDirection2D.Vertical;
                    col = capsule;
                }
                if (d.isFoot && enableStaticKineticFootFriction)
                {
                    var fm = new PhysicsMaterial2D($"Foot_{name}_{d.name}") { friction = 0.95f, bounciness = 0f };
                    col.sharedMaterial = fm;
                    if (index == 3) _footMatNear = fm;
                    else if (index == 6) _footMatFar = fm;
                }
                else
                {
                    col.sharedMaterial = d.isFoot ? _footMat : _bodyMat;
                }
                AllColliders.Add(col);

                Parts[index] = rb;
                if (d.name.StartsWith("Thigh")) thighs.Add(rb);

                if (index == 0) Torso = rb; // pelvis: root mass, ring-out tracking

                if (d.name == "Chest")
                {
                    Chest = rb;
                    // Head: compound child collider on the chest body (6 kg folded
                    // into the chest's 13 kg). Chest is scaled; compensate so the
                    // head stays round and sits at the neck (world y ~1.64).
                    var head = new GameObject("Head");
                    head.transform.SetParent(go.transform, false);
                    head.transform.localPosition = new Vector3(0f, 0.25f / d.h, 0f);
                    var hsr = head.AddComponent<SpriteRenderer>();
                    // Layering: the head outranks EVERY body part of its own
                    // fighter, near arm included — see HEAD_SORTING for why the
                    // 2026-09-22 "near arm in front of the face" order was undone.
                    //
                    //   far limbs -3/-2 < trunk 0 < near legs 2 < NEAR ARM 3
                    //   < limb decals 4 < HEAD 5 < head decals 6 < foreground haze 20.
                    //
                    // Head damage decals ride host.sortingOrder + 1 and follow it up
                    // automatically; slot 6 is kept clear of body parts so a bruise
                    // never ties with a limb.
                    hsr.sortingOrder = HEAD_SORTING;
                    // UNLIT, unlike every other part. The head carries a photograph
                    // of a face; the rest of the body is flat tinted primitives that
                    // need the rig to read as a body at all. Lighting a correctly
                    // exposed photo with key + global + two rims, and then adding
                    // the BodyLit rim/wrap/sweat terms on top, clips the highlights
                    // and washes the facial detail out. See
                    // Systems_ArenaLighting.UnlitSpriteMaterial.
                    hsr.sharedMaterial = Systems_ArenaLighting.UnlitSpriteMaterial();
                    float parentW = d.w * widthScale;
                    HeadRenderer = hsr;

                    // Alpha silhouette of the face, used to clip damage decals to
                    // the drawn head. It lives on the ART object so it inherits the
                    // same aspect-fit scale and flip the photo gets — a mask that
                    // does not line up with the picture is worse than no mask.
                    // alphaCutoff is low so soft hair edges still count as head.
                    var mask = head.AddComponent<SpriteMask>();
                    if (mask != null)
                    {
                        mask.alphaCutoff = 0.1f;
                        mask.isCustomRangeActive = true;
                        // Unity clamps back <= front and front >= back, so widen back first.
                        mask.backSortingOrder = short.MinValue;
                        mask.frontSortingOrder = HEAD_SORTING + 1;
                        mask.backSortingOrder = HEAD_SORTING;
                        HeadMask = mask;
                    }

                    // The head is the one part whose silhouette a viewer actually
                    // tracks, so it casts too. It joins the same composite group as
                    // the limbs, so it does not shadow the chest it sits on.
                    AddShadowCaster(head);
                    _headCellW = parentW;
                    _headCellH = d.h;
                    if (headSprite != null)
                    {
                        SetHeadSprite(headSprite);
                    }
                    else
                    {
                        hsr.sprite = CircleSprite();
                        hsr.color = new Color(0.95f, 0.8f, 0.65f);
                        // headDiameter, not the old 0.312: CircleSprite is one world
                        // unit across, so this draws the head at exactly the size of
                        // the CircleCollider2D built below. At 0.312 the plain head
                        // was drawn 38% smaller than the thing that gets hit.
                        head.transform.localScale =
                            new Vector3(headDiameter / parentW, headDiameter / d.h, 1f);
                    }
                    // Head hitbox on its OWN child, deliberately NOT the art
                    // transform.
                    //
                    // The collider used to sit on the head art object — the same
                    // object SetHeadSprite rescales to aspect-fit each character's
                    // face photo. So the hitbox inherited the face image's aspect
                    // ratio: measured live it came out 0.519 m across while the
                    // drawn face was only 0.412 m wide, and, worse, a character
                    // whose PNG had a different aspect got a DIFFERENT-SIZED head
                    // to hit. That is a competitive difference between fighters
                    // that nothing in the Inspector shows you.
                    //
                    // This child is scaled to cancel the chest's own scale, so its
                    // world scale is uniform and the circle is a true circle of
                    // headDiameter metres for every character, whatever art they
                    // carry. Swapping a face can no longer change the physics.
                    // Anchor for anything that must STICK to the head without being
                    // rescaled by the face art: damage decals, blood stains.
                    //
                    // SetHeadSprite rescales the head art object to aspect-fit each
                    // character's photo, and Systems_FaceMood swaps that photo
                    // constantly during a match. Anything parented to the art
                    // therefore gets re-scaled mid-fight — which is why blood stains
                    // computed a compensating scale at paint time and then collapsed
                    // to nothing the next time Matt changed expression.
                    //
                    // Scaled to cancel the chest's own scale, so its world scale is
                    // exactly 1: child local units are metres, and nothing that
                    // happens to the face can touch it.
                    var headDecals = new GameObject("HeadDecals");
                    headDecals.transform.SetParent(go.transform, false);
                    headDecals.transform.localPosition = head.transform.localPosition;
                    headDecals.transform.localScale = new Vector3(1f / parentW, 1f / d.h, 1f);
                    HeadDecalAnchor = headDecals.transform;

                    var headHit = new GameObject("HeadHitbox");
                    headHit.transform.SetParent(go.transform, false);
                    headHit.transform.localPosition = head.transform.localPosition;
                    headHit.transform.localScale =
                        new Vector3(headDiameter / parentW, headDiameter / d.h, 1f);
                    var hc = headHit.AddComponent<CircleCollider2D>();
                    hc.radius = 0.5f;                 // unit circle -> headDiameter world
                    hc.sharedMaterial = _bodyMat;
                    AllColliders.Add(hc);
                    HeadCollider = hc;
                    floorSensors.Add(headHit.AddComponent<Sensor_FloorContact>());

                    // Opt-in articulated passive neck joint (preserves total mass and 14/17 action space).
                    if (enablePassiveNeck)
                    {
                        float neckMass = HEAD_MASS * SegmentMassScale("Chest");
                        rb.mass = Mathf.Max(0.5f, rb.mass - neckMass);

                        var headBodyGo = new GameObject("HeadBody");
                        headBodyGo.transform.SetParent(transform, false);
                        Vector3 neckWorld = go.transform.TransformPoint(new Vector3(0f, 0.25f / d.h, 0f));
                        headBodyGo.transform.localPosition = transform.InverseTransformPoint(neckWorld);
                        headBodyGo.transform.localRotation = Quaternion.identity;
                        headBodyGo.transform.localScale = Vector3.one;

                        var hrb = headBodyGo.AddComponent<Rigidbody2D>();
                        hrb.mass = neckMass;
                        hrb.linearDamping = 0.25f;
                        hrb.angularDamping = 0.45f;
                        hrb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
                        HeadRigidbody = hrb;

                        var nj = headBodyGo.AddComponent<HingeJoint2D>();
                        nj.connectedBody = rb;
                        nj.autoConfigureConnectedAnchor = false;
                        Vector2 pivotWorld = go.transform.TransformPoint(new Vector3(0f, 0.11f / d.h, 0f));
                        nj.anchor = headBodyGo.transform.InverseTransformPoint(pivotWorld);
                        nj.connectedAnchor = go.transform.InverseTransformPoint(pivotWorld);
                        nj.useLimits = true;
                        nj.limits = new JointAngleLimits2D
                        {
                            min = facingSign > 0 ? -35f : -40f,
                            max = facingSign > 0 ? 40f : 35f,
                        };
                        nj.useMotor = false; // passive damped spring only — never adds an action
                        NeckJoint = nj;

                        // Reparent head art, decal anchor, and hitbox onto the articulated rigidbody.
                        head.transform.SetParent(headBodyGo.transform, true);
                        headDecals.transform.SetParent(headBodyGo.transform, true);
                        headHit.transform.SetParent(headBodyGo.transform, true);
                        _headCellW = 1f;
                        _headCellH = 1f;
                        if (headSprite != null) SetHeadSprite(headSprite);
                        else head.transform.localScale = new Vector3(headDiameter, headDiameter, 1f);
                        headDecals.transform.localScale = Vector3.one;
                        headHit.transform.localScale = new Vector3(headDiameter, headDiameter, 1f);
                        _initialHeadLocalPos = headBodyGo.transform.localPosition;
                        _initialHeadLocalRot = headBodyGo.transform.localRotation;
                    }
                }
                // (Chest rb mass already includes the head via the def table.)

                // Ground-contact reporter on every non-foot part.
                if (!d.isFoot) go.AddComponent<Sensor_BodyPartContact>();
                // Forearms (PART_DEFS 11 and 13) are the hands that can take a belt.
                if (index == 11 || index == 13) go.AddComponent<Sensor_BeltGrip>();
                // Floor-contact reporter on EVERY part, feet included: a foot on
                // the arena floor is as out as a head on it.
                floorSensors.Add(go.AddComponent<Sensor_FloorContact>());

                // Impact reporter (audio/FX) on every part, feet included.
                var impact = go.AddComponent<Sensor_Impact>();
                impact.owner = this;
                impact.isFoot = d.isFoot;
            }
            _thighs = thighs.ToArray();
            FloorSensors = floorSensors.ToArray();

            // Joints
            Joints = new HingeJoint2D[JOINT_DEFS.Length];
            _maxSpeed = new float[JOINT_DEFS.Length];
            _maxTorque = new float[JOINT_DEFS.Length];
            _passiveStiffness = new float[JOINT_DEFS.Length];
            _passiveDamping = new float[JOINT_DEFS.Length];
            _appliedTorque = new float[JOINT_DEFS.Length];
            _motorSpeedCmd = new float[JOINT_DEFS.Length];
            _fatigue = new float[JOINT_DEFS.Length];
            for (int jointDefIndex = 0; jointDefIndex < JOINT_DEFS.Length; jointDefIndex++)
            {
                var d = JOINT_DEFS[jointDefIndex];
                var child = Parts[d.child];
                var parent = Parts[d.parent];
                var joint = child.gameObject.AddComponent<HingeJoint2D>();
                joint.connectedBody = parent;
                joint.autoConfigureConnectedAnchor = false;
                Vector2 worldAnchor = transform.TransformPoint(
                    new Vector3(d.ax * facingSign, d.ay + SPAWN_CLEARANCE, 0));
                joint.anchor = child.transform.InverseTransformPoint(worldAnchor);
                joint.connectedAnchor = parent.transform.InverseTransformPoint(worldAnchor);
                joint.useLimits = true;
                var lim = new JointAngleLimits2D
                {
                    min = facingSign > 0 ? d.min : -d.max,
                    max = facingSign > 0 ? d.max : -d.min
                };
                joint.limits = lim;
                // An un-driven motor is a BRAKE, not a free joint: motorSpeed 0 with a
                // torque budget actively holds the joint still. Unpowered joints get
                // the motor switched off so they swing on their limits and passive
                // resistance alone.
                joint.useMotor = d.powered;
                if (d.powered)
                {
                    var m = joint.motor; m.maxMotorTorque = d.torque * torqueScale; m.motorSpeed = 0; joint.motor = m;
                }

                Joints[jointDefIndex] = joint;
                _maxSpeed[jointDefIndex] = d.speed;
                _maxTorque[jointDefIndex] = d.torque * torqueScale;
                _passiveStiffness[jointDefIndex] = _maxTorque[jointDefIndex] * PASSIVE_STIFFNESS_FRAC / 90f;
                _passiveDamping[jointDefIndex] = _maxTorque[jointDefIndex] * PASSIVE_DAMPING_FRAC / 400f;
            }

            // Self-pass-through: ignore every collider pair within this biped, then
            // put back the handful that a real body genuinely cannot pass through.
            for (int a = 0; a < AllColliders.Count; a++)
                for (int b = a + 1; b < AllColliders.Count; b++)
                    Physics2D.IgnoreCollision(AllColliders[a], AllColliders[b], true);

            EnableLegTrunkCollisions();
            if (enableExtendedSelfCollision)
            {
                EnableExtendedSelfCollisions();
            }

            // Record spawn pose for resets.
            _initialLocalPos = new Vector3[n];
            _initialLocalRot = new Quaternion[n];
            for (int index = 0; index < n; index++)
            {
                _initialLocalPos[index] = Parts[index].transform.localPosition;
                _initialLocalRot[index] = Parts[index].transform.localRotation;
            }

            // Soft contact shadow so the body reads as grounded.
            var shadow = new GameObject("BlobShadow");
            shadow.transform.SetParent(transform, false);
            var blob = shadow.AddComponent<Systems_BlobShadow>();
            blob.target = Torso;
            blob.baseWidth = 0.9f * widthScale;
            blob.body = this;
        }
    }
}
