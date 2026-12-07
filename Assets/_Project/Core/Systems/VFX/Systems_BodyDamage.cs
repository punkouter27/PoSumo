using System.Collections.Generic;
using UnityEngine;

namespace PoSumo
{
    /// Visible damage: darkening bruise decals stamped where a fighter actually
    /// got hit, and a bloody head KO.
    ///
    /// A decal is a small soft dark sprite parented to the part that took the hit,
    /// so it travels and rotates with that limb for the rest of the tournament.
    /// Opacity scales with impact force, and repeated hits to the same area stack
    /// into a genuinely dark patch.
    ///
    /// The KO is PRESENTATION ONLY — it does not end the round. Every shipped brain
    /// was trained by Systems_SumoMatchManager, which has no head rule at all, so
    /// making a head hit a losing condition here would decide matches on a skill no
    /// policy was ever taught (and would re-open the game-vs-training referee
    /// divergence this project has been bitten by before). Instead the fighter goes
    /// limp and bleeds, which in practice means it gets shoved out moments later —
    /// dramatic, and still won by the rule the brains actually know.
    ///
    /// Damage persists across the whole tournament via a static store keyed by
    /// behaviour name; it survives the scene load between bracket matches the same
    /// way Systems_TournamentState does.
    ///
    /// Spawned at runtime by Systems_GameMatchManager, one per fighter.
    public sealed class Systems_BodyDamage : MonoBehaviour
    {
        public Agent_BipedBody body;

        [Header("Bruises")]
        [Tooltip("Impact speed (m/s) below which a contact leaves no mark.")]
        public float minSpeed = 3f;
        [Tooltip("Impact speed treated as a maximum-strength blow.")]
        public float maxSpeed = 9f;
        [Tooltip("Darkness a single maximum-strength hit adds.")]
        [Range(0f, 1f)] public float maxOpacityPerHit = 0.6f;
        [Tooltip("Darkness of the WEAKEST qualifying hit. Must be above zero: most real contacts land just over minSpeed, so a straight strength*max mapping made almost every genuine bruise invisible.")]
        [Range(0f, 1f)] public float minOpacityPerHit = 0.2f;
        [Tooltip("World size of a maximum-strength bruise, in metres.")]
        public float maxSize = 0.16f;
        [Tooltip("Radius in metres around the head centre that head decals are kept within. Loosened now that the SpriteMask hard-clips to the face silhouette: the clamp only has to keep the blob's CENTRE on the head, and the mask trims whatever hangs over the jaw or the hairline. A tighter value bunched every mark in the middle of the face.")]
        public float headDecalRadius = 0.18f;
        [Tooltip("Hard cap on decals per fighter. Oldest are recycled past this.\n\n40 -> 110. This is what a fighter can WEAR, and at 40 it was the binding limit on how bloody anyone could get: a single decapitation splash plus a round of bruising filled the budget, after which every new spot silently erased an older one and a fighter in the final looked no worse than one in the quarters. The decals share one sprite and one material, so they batch — the cost is transform overhead, not draw calls.")]
        public int maxDecals = 110;
        [Tooltip("Minimum gap between marks so one scrum does not paint a fighter black.")]
        public float cooldown = 0.18f;
        [Tooltip("Impact speed against the HEAD below which nothing is marked at all. Far above the general minSpeed: heads are in constant light contact while grappling, and counting those as damage is what made decapitation a once-a-match event no gate could hold back.\n\nSet just under koSpeed (7.5) so the blows that damage a head are the same class of blow that can knock one out.")]
        public float headMinSpeed = 5.5f;
        [Tooltip("Minimum gap between HEAD marks. Much longer than the general cooldown so a single clinch cannot tick head damage several times a second.")]
        public float headCooldown = 0.45f;

        [Header("Head KO")]
        [Tooltip("Impact speed against the HEAD that triggers the KO. Deliberately high — this should be a moment, not a regular event.")]
        public float koSpeed = 7.5f;
        [Tooltip("Seconds the KO'd fighter stays limp. It will usually be pushed out during this.")]
        public float koLimpSeconds = 2.5f;
        [Tooltip("Speed (m/s) the KO'd body is driven backwards by the blow that landed it. Applied as a uniform velocity change across all 14 parts, so the ragdoll travels as one piece instead of the struck head whipping away from the torso.")]
        public float koKnockbackSpeed = 4.5f;
        [Tooltip("Share of the knockback aimed upward. Some lift gets the body off the clay so it is carried toward the edge rather than skidding on friction; all lift would launch it straight up.")]
        [Range(0f, 1f)] public float koKnockbackLift = 0.35f;
        [Tooltip("Minimum gap between blood spots thrown onto this fighter by the other's spray. A KO throws 26 droplets at once, so without a gap one burst would spend the whole decal budget in a single frame.\n\n0.04 -> 0.02. Splashing is the ONLY mechanism that dirties an opponent, and at 0.04 it passed ~25 spots a second while a severed stump was throwing far more than that — so most of a jet aimed at the other fighter was discarded. Halving it doubles what gets through; the raised maxDecals is what stops that eating the budget.")]
        public float splashCooldown = 0.02f;

        [Header("Region damage / dismemberment")]
        [Tooltip("Summed mark strength at which a region reads fully RED on the HUD mannequin. Marks are 0..1 each and cooldown-limited, so this is roughly 'a handful of solid hits to the same limb'.")]
        public float regionRedAt = 2.5f;
        [Tooltip("Multiple of regionRedAt past which an ARM or LEG tears off. Above 1 on purpose: red must be a WARNING the player can act on, not the same instant as losing the limb.\n\n1.6 -> 8 -> 16 -> 3. The climb to 16 (a gate of 40 summed damage) was aimed at a real problem: at 1.6 both fighters were dismembered inside 15 seconds, and a fighter missing a leg can never satisfy IsDown again, so the round always ran the clock out. But 16 overshot into never — a measured 7-match tournament recorded ZERO limb losses, which also meant decapitation was the only bleeding wound in the game and the mat finished a bracket with about four stains on it.\n\nThe stall that justified 16 is now handled twice over and neither fix existed then: downOutSeconds retires a fighter who cannot get up after 3 s, and the shrinking ring takes the floor away entirely. Measured outcomes went from 64% decided on the clock to 6%. So the gate can come back down to where limbs actually come off — 3 = 7.5 summed damage, in the same range head damage reaches in a round, and still roughly twice the original 1.6.\n\n3 -> 6 (gate 7.5 -> 15) on 2026-08-06. 3 was measured over 16 rounds of a played bracket: 4 limbs lost, and the tell was that EVERY one was the same limb (LegNear, torn from Pelvis) crossing at 7.5-8.0 — i.e. the gate sat inside the ordinary damage distribution and popped the instant it was reached, which is the same failure the head tooltip below describes at 0.8. Rounds now end in 3-4 s by downOutSeconds, so a limb coming off in the first bout of a bracket reads as ordinary shoving costing a leg. 6 is the untried middle of the 3/16 span: double the gate that was too generous, well under the one that produced zero. Measure it, do not reason about it — LimbLossCount and the [MATCH] ROUND OUTCOMES line exist for that.\n\nAnd measuring it is what killed 6. A full bracket at 6 recorded 4 limbs over 15 rounds — IDENTICAL to the 4 over 16 rounds that 3 had just produced. Doubling the gate did not halve anything. The reason is visible in the readings: at 3 limbs came off at 7.5-8.0, at 6 they came off at 15.0-15.6. Both sets are CENSORED at their gate, which means limb damage in a clinch routinely runs past wherever the bar is put, so moving the bar only relocates the pop instead of preventing it — the same censoring the head note below warns about, and the reason 8 and 16 could never be interpolated between.\n\n6 -> 10 (gate 15 -> 25) on 2026-08-06. Bracketed between the 6 that measurably changed nothing and the 16 that measurably produced zero. The two useful data points are both endpoints, so this needs a measured bracket of its own; do not assume it landed in the middle.")]
        public float detachAtRedMultiple = 10f;
        [Tooltip("Same, for the HEAD. Far LOWER than the limb figure so decapitation stays the spectacular finish while arms and legs mostly stay on.\n\n0.8 -> 1.2 (gate 2.0 -> 3.0) on 2026-08-05. At 0.8 a measured 7-match tournament produced EIGHT decapitations — 1.1 per match, every one crossing at 2.1-3.0 damage, i.e. squeaking over a gate it was sitting on top of. A head that comes off every match is wallpaper, not a finish.\n\nAn earlier pass tried 1.2 and reported it never crossed, but that was measured on one bout of an older build; the tournament above reached 3.0 repeatedly, so the damage distribution does now reach this gate. Note those 8 readings are CENSORED — they are the damage at the instant 2.0 was crossed, not how far a bout would have gone — so the true rate at 3.0 can only be measured, not predicted. DecapitationCount exists for exactly that: run a tournament and read the summary rather than re-deriving this from first principles.")]
        public float headDetachAtRedMultiple = 1.2f;
        [Tooltip("Minimum seconds between damage applications to the SAME region. 0 restores the old unlimited accumulation.\n\nAdded 2026-08-07 because three successive gate values proved the gate is not the lever. detachAtRedMultiple went 3 -> 6 -> 10 (gates 7.5 -> 15 -> 25) and every measured bracket came back the same shape: 4 limbs over 16 rounds, 4 over 15, then 3 over 3 matches, with the losses CENSORED hard against whatever the gate was — 7.5-8.0, then 15.0-15.6, then 25.2-25.9. Damage in a clinch always ran past the bar, so moving the bar only ever relocated the pop.\n\nThe reason is that this is a CONTACT-COUNT process, not a force process: Sensor_Impact fires per contact at the 50 Hz physics rate, each adding up to 1.0, so a sustained clinch could deliver 50 damage a second to one limb and no threshold survives that. A refractory turns it into a TIME process. At 0.15 a region takes at most ~6.7/s, so the 25 gate needs about 3.75 s of near-continuous punishment to the same limb rather than half a second of grinding — while the head's gate of 3.0 still clears in under half a second, keeping decapitation the common showpiece finish it is supposed to be.\n\nThis shapes the DISTRIBUTION rather than the threshold, which is the thing every previous attempt could not do. Measure it the same way: LimbLossCount, DecapitationCount and the [MATCH] ROUND OUTCOMES line. If limb losses are still censored at 25.x afterwards, raise this, NOT detachAtRedMultiple.")]
        public float regionDamageRefractory = 0.15f;
        [Tooltip("Master switch for dismemberment. Turning this off leaves the mannequin colouring intact, which is the safe fallback if detachment ever proves too swingy.")]
        public bool allowDetach = true;

        [Header("Gib (all four limbs at once)")]
        [Tooltip("Probability that an arm or leg ACTUALLY comes off once it has reached the detach gate. 0.5 = half as likely as before, which is what this was set to on 2026-08-08.\n\nRolled ONCE PER LIMB, not once per blow. A limb that loses its roll is spared for the rest of the tournament and cannot be torn off by damage again, however much more it takes. A per-blow re-roll would be nearly useless: damage keeps arriving after the gate, so the limb would simply come off on the second or third roll and the observed rate would barely move.\n\nThis is a PROBABILITY dial and not a threshold on purpose. Raising detachAtRedMultiple does not reduce how often limbs come off — measured three times (gates 3, 6 and 10 produced losses at 7.5-8.0, 15.0-15.6 and 25.2-25.9), because limb damage in a clinch runs past wherever the bar is put. Moving the bar relocates the pop; only a roll changes the rate.\n\nThe head is deliberately exempt — decapitation is the showpiece finish and keeps its own headDetachAtRedMultiple gate. Measure with LimbLossCount, not by reasoning about this number.")]
        [Range(0f, 1f)]
        public float limbDetachChance = 0.5f;

        [Tooltip("Master switch for the gib. Independent of allowDetach on purpose: the gib is a rare showpiece, and turning ordinary dismemberment off to calm a bout down should not also remove it.")]
        public bool allowGib = true;
        [Tooltip("Impact speed at or above which a hit is eligible to gib. ABOVE koSpeed (7.5), so only the class of blow that could already knock a head out can take every limb off.\n\nThis is an eligibility gate, not the rate — gibChance below is what makes it rare. Two dials rather than one because a pure speed threshold cannot hold a fixed rate: the force distribution moves whenever a brain is retrained or a physique changes, so a bar tuned to fire on 1% of hits today fires on some other fraction tomorrow. Measure with GibCount, not by reasoning about this number.")]
        public float gibSpeed = 11f;
        [Tooltip("Probability that a hit at or above gibSpeed takes all four limbs off. 0.01 = the requested ~1%.\n\nNote this is 1% of QUALIFYING hits, not 1% of all contacts — hits over gibSpeed are already rare, so the observed rate per round is far below 1%. If it never fires, lower gibSpeed before raising this: a higher chance on a bar nothing reaches is still zero.")]
        [Range(0f, 1f)]
        public float gibChance = 0.01f;

        [Header("Dismemberment bleeding")]
        [Tooltip("Droplets in the opening spray from EACH end of the break — the stump left on the body and the cut end of the severed limb. 24 -> 70: the two opposed jets are the whole point of the moment and read as one puff at the old count.")]
        public int severBurstDroplets = 110;
        [Tooltip("Seconds each cut end keeps bleeding after the limb comes off. The droplets that land are what dirties the mat and the bodies, so this is how much blood the break contributes over time.\n\n8 -> 20. A round now typically finishes in 10-19 s (measured), so at 8 s a stump stopped pumping around halfway through and the second half of the bout was fought by a clean-ish fighter with a missing arm. 20 s outlasts the round, which is the point: once you are opened up you bleed until the bell.")]
        public float bleedSeconds = 20f;
        [Tooltip("Seconds between droplet puffs while a cut end bleeds.")]
        public float bleedInterval = 0.07f;
        [Tooltip("Droplets per puff while bleeding. The accumulation over bleedSeconds is what reads, but at 3 a stump was leaking rather than pumping.\n\n9 -> 16. Every droplet that lands becomes a lasting mark — on the clay via Systems_RingBlood, or on whichever fighter it hits via SplashAt — so this number is directly how fast the arena gets dirty.")]
        public int bleedDroplets = 16;
        [Tooltip("Speed multiplier for the jets out of a break — see Systems_DustPuff.BloodSpray. Above 1 the droplets leave faster and in a tighter cone, which is what makes a stump SHOOT rather than dribble down its own limb.")]
        public float severJetSpeed = 2.2f;

        [Header("Decapitation bleeding")]
        [Tooltip("Opening burst from EACH wound the instant the head comes off — the neck stump and the cut face of the head. 40 -> 140: this is the single most spectacular thing that happens in a bout and it was throwing less blood than a scene of it warrants.")]
        public int decapBurstDroplets = 140;
        [Tooltip("Seconds the two wounds pour for. Flow decays as (1-t)^2, so it is a hard pour at the start and a trickle by the end.")]
        public float decapBleedSeconds = 7f;
        [Tooltip("Droplets per puff at full flow. Decays to 1 by decapBleedSeconds. Systems_DustPuff's blood budget is sized against this figure — raising it further without raising that budget silently drops emits.")]
        public int decapPeakDroplets = 30;
        [Tooltip("Seconds between puffs at full flow. Stretches to 4x this as the flow dies.")]
        public float decapPeakInterval = 0.03f;
        [Tooltip("Speed multiplier for the neck geyser. Higher than severJetSpeed: this is the carotid, and it should throw an arc clear of the body rather than run down the chest.")]
        public float decapJetSpeed = 3.2f;

        [Header("Blood from hits (no knockout needed)")]
        [Tooltip("Hard blows draw blood on their own: a face cut whose blood RUNS down the face (PoSumo/BloodWound), a nosebleed on the first one, the odd body cut. PRESENTATION ONLY — damage, the detach gates and every rule are exactly what the same blow did as a bruise. Added 2026-12-07 when blood came back without the head KO, which real sumo rules switched off (and with it, as a side effect, every drop of blood in a normal bout).")]
        public bool bloodOnHits = true;
        [Tooltip("Head impact speed (m/s) at or above which a blow splits the face. Just under the old koSpeed (7.5): the class of blow that used to knock a head out and bloody it.")]
        public float faceCutSpeed = 7f;
        [Tooltip("Once the head has taken this fraction of regionRedAt, ANY marking head blow opens a cut — a battered face bleeds from blows that would not split a fresh one.")]
        [Range(0f, 2f)] public float headCutAtRedFraction = 0.6f;
        [Tooltip("Body impact speed (m/s) at or above which a blow MAY cut (see bodyCutChance). High: a sumo body takes slaps and shoves all bout and almost none of it breaks skin.")]
        public float bodyCutSpeed = 8.5f;
        [Range(0f, 1f)] public float bodyCutChance = 0.3f;
        [Tooltip("Droplets thrown off a face cut. A body cut throws half.")]
        public int faceCutSpray = 8;
        [Tooltip("Chance that a spot of someone else's blood landing on a fighter is big enough to run.")]
        [Range(0f, 1f)] public float splashRunChance = 0.15f;

        [Header("Arterial jets (dismemberment)")]
        [Tooltip("Launch speed of the jet column at the TROUGH and the PEAK of each heartbeat, before the wound's own jet multiplier (severJetSpeed / decapJetSpeed). The pulse between the two is what makes a stump squirt rather than pour.")]
        public float jetSpeedTrough = 0.5f;
        public float jetSpeedPeak = 2.0f;
        [Tooltip("Width of a limb stump's jet column, metres. The neck is wider.")]
        public float limbJetWidth = 0.07f;
        public float neckJetWidth = 0.1f;

        /// Coarse body regions for the HUD mannequin. Six is the useful number on a
        /// portrait phone — the body has 14 parts, but nobody can read 14 swatches.
        public enum Region { Head, Torso, ArmNear, ArmFar, LegNear, LegFar }
        public const int REGION_COUNT = 6;

        /// PART_DEFS index -> region. Index -1 is the head (a compound collider on
        /// Chest, not a part of its own).
        public static Region RegionOf(int partIndex)
        {
            switch (partIndex)
            {
                case -1: return Region.Head;
                case 1: case 2: case 3: case 14: return Region.LegNear;  // thigh, shin, foot, toe
                case 4: case 5: case 6: case 15: return Region.LegFar;
                case 10: case 11: return Region.ArmNear;          // upper arm, forearm
                case 12: case 13: return Region.ArmFar;
                default: return Region.Torso;                     // pelvis, backs, chest
            }
        }

        /// The part a region hangs from, or -1 if the region cannot be severed.
        ///
        /// Torso is the trunk — there is nothing to detach it from. The head is not
        /// here either, but for a different reason: it has no neck joint (it is a
        /// compound collider on Chest), so it does not detach by destroying a hinge.
        /// Agent_BipedBody.DetachHead splits it onto a fresh rigidbody at the moment
        /// of decapitation instead — which keeps an INTACT fighter's mass
        /// distribution, and therefore every trained brain, untouched.
        private static int RootPartOf(Region region)
        {
            switch (region)
            {
                case Region.ArmNear: return 10;   // UArmNear, hangs off the near shoulder
                case Region.ArmFar:  return 12;   // UArmFar
                case Region.LegNear: return 1;    // ThighNear, hangs off the near hip
                case Region.LegFar:  return 4;    // ThighFar
                default: return -1;
            }
        }

        // Kept in its own tournament-persistent store rather than summed from the
        // mark list, because marks are RECYCLED past maxDecals — summing them would
        // make a fighter's damage go DOWN as the oldest bruises scrolled off, and a
        // limb could un-redden. Damage only ever accumulates.
        private static readonly Dictionary<string, float[]> RegionStore =
            new Dictionary<string, float[]>();

        private float[] _regionDamage = new float[REGION_COUNT];

        /// Per-region outcome of the once-per-limb `limbDetachChance` roll:
        /// 0 = not yet rolled, 1 = spared, 2 = cleared to come off.
        ///
        /// Tournament-persistent alongside RegionStore, and for the same reason.
        /// Accumulated damage carries across the bouts of a bracket, so a limb that
        /// has already passed its gate would re-roll on the very next contact of the
        /// next bout — and a limb that gets a fresh roll every bout is not 50% less
        /// likely to come off, it is merely delayed. The verdict has to persist
        /// exactly as long as the damage that triggered it.
        private static readonly Dictionary<string, byte[]> DetachRollStore =
            new Dictionary<string, byte[]>();

        private byte[] _detachRoll = new byte[REGION_COUNT];
        private const byte ROLL_NONE = 0, ROLL_SPARED = 1, ROLL_ALLOWED = 2;

        /// Earliest `Time.time` at which each region may take damage again.
        ///
        /// Deliberately NOT in `RegionStore`: accumulated damage carries across
        /// bouts of a tournament (a bruise persists), but a refractory window is a
        /// property of the last blow, and carrying a stale one over a scene load
        /// would silently make the first contact of a new bout free or blocked
        /// depending on how long the load took.
        private float[] _regionNextDamage = new float[REGION_COUNT];

        /// 0..1 for the HUD: 0 = untouched (green), 1 = fully red. Can exceed 1
        /// internally before a limb tears off, so it is clamped here.
        public float RegionDamage01(Region region) =>
            Mathf.Clamp01(_regionDamage[(int)region] / Mathf.Max(0.01f, regionRedAt));

        /// True once this region has been torn off. The head is not a jointed
        /// part, so it answers from its own flag.
        public bool RegionDetached(Region region)
        {
            if (body == null) return false;
            if (region == Region.Head) return body.HeadDetached;
            int rootPart = RootPartOf(region);
            if (rootPart < 0) return false;
            int joint = Agent_BipedBody.JointIndexForChild(rootPart);
            return joint >= 0 && body.IsDetached(joint);
        }

        /// Fired when a fighter is knocked out by a head blow. Presentation only —
        /// no referee listens to this.
        public static event System.Action<Agent_BipedBody, Vector3> Knockout;

        /// Fired when a limb is torn off. Presentation + HUD; no referee listens.
        public static event System.Action<Agent_BipedBody, Region, Vector3> Dismembered;

        /// Fired when a single blow takes ALL FOUR limbs off at once.
        ///
        /// Unlike Knockout and Dismembered above, THE REFEREE DOES LISTEN to this
        /// one — Systems_GameMatchManager ends the round on it. It is therefore the
        /// second presentation event with a rules consequence, and the same warning
        /// applies: Systems_SumoMatchManager has no equivalent, so no brain has ever
        /// trained against it. That asymmetry is deliberate — the gib is spectacle
        /// layered on the sumo rules, like the 3-KO rule and the tawara band.
        ///
        /// Dismembered still fires once per limb underneath it, so the HUD mannequin
        /// and every other listener need no special case.
        public static event System.Action<Agent_BipedBody, Vector3> Gibbed;

        /// Session tally, for measuring the rate rather than reasoning about it.
        public static int GibCount { get; private set; }

        private struct Mark
        {
            public int partIndex;      // -1 = head
            public Vector2 localPoint; // in that renderer's local space
            public float strength;     // 0..1
            public bool blood;
            // Wound state, so a mark replayed in a later bout is drawn as the SAME
            // wound, already run and dried, rather than bleeding afresh.
            public float bornAt;       // Time.time — continuous across scene loads
            public byte seed;          // stream shapes (Systems_BloodDrips.StreamAt)
            public byte streams;       // 0 = a spot, 1..3 = runs
        }

        /// A wound decal whose blood is still running or drying. Updated every
        /// frame until Systems_BloodDrips.DRY_SECONDS, then left alone for good.
        private struct WetDecal
        {
            public SpriteRenderer renderer;
            public Rigidbody2D part;   // what it rides: drops inherit its velocity
            public float bornAt;
            public float angle;        // run direction, degrees, in decal space
            public float quadSize;     // world metres across the quad
            public float strength;
            public int seed;
            public int streams;
            public bool head;
            public int drops0, drops1, drops2;
        }

        private readonly List<WetDecal> _wet = new List<WetDecal>();
        private bool _nosebleed;
        private Transform _arena;

        /// Arena-local height below which a wound has left the dohyo — the same
        /// line Systems_RingBlood uses to throw away droplets that land in the
        /// crowd pit.
        private const float BELOW_ARENA_LOCAL_Y = -1.2f;

        // Tournament-persistent damage, keyed by behaviour name. Enter Play Mode
        // domain reload is disabled in this project, so this needs the same
        // SubsystemRegistration clear as Systems_TournamentState or a new session
        // starts with the previous one's bruises.
        private static readonly Dictionary<string, List<Mark>> Store =
            new Dictionary<string, List<Mark>>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ClearOnPlaySessionStart()
        {
            Store.Clear();
            RegionStore.Clear();
            DetachRollStore.Clear();
        }

        /// Wipe all accumulated damage. Called when a tournament is reset so a new
        /// bracket starts on clean bodies — and on whole limbs.
        public static void ClearAll()
        {
            Store.Clear();
            RegionStore.Clear();
            DetachRollStore.Clear();
        }

        /// Live damage components, keyed by the body they mark. Systems_RingBlood
        /// needs to go from "a droplet hit this collider" to "paint that fighter",
        /// and the component is spawned under the match manager rather than under
        /// the fighter, so GetComponentInParent cannot find it.
        private static readonly Dictionary<Agent_BipedBody, Systems_BodyDamage> Active =
            new Dictionary<Agent_BipedBody, Systems_BodyDamage>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ClearRegistryOnPlaySessionStart() => Active.Clear();

        public static Systems_BodyDamage For(Agent_BipedBody target)
        {
            if (target == null) return null;
            Active.TryGetValue(target, out Systems_BodyDamage found);
            return found;
        }

        /// Paint a blood spot where a flying droplet actually struck this fighter.
        ///
        /// Called by Systems_RingBlood when a KO spray lands on a BODY instead of
        /// on the clay. The mark goes onto the part that was hit and is stored in
        /// that part's local space, so it rides the limb from then on — which is
        /// the whole difference between blood on a shoulder and a red dot hanging
        /// in the air where the shoulder used to be.
        public void SplashAt(Vector3 worldPoint, Rigidbody2D hitPart)
        {
            if (body == null || _marks == null || Time.time < _nextSplashTime)
            {
                return;
            }
            _nextSplashTime = Time.time + splashCooldown;
            // Droplet spots are small: a full-strength mark is the KO wound
            // itself, not the spatter thrown off it. The odd one is big enough
            // to run.
            AddMark(worldPoint, SplashPartIndex(worldPoint, hitPart),
                    Random.Range(0.1f, 0.35f), blood: true, countsAsDamage: false,
                    streams: Random.value < splashRunChance ? 1 : 0);
        }

        /// Which part a droplet landed on. The head is a compound collider on the
        /// CHEST rigidbody, so a rigidbody lookup alone would paint a face hit
        /// onto the torso — proximity to the head anchor is the only thing that
        /// separates them, exactly as OnImpact has to compare against HeadCollider.
        private int SplashPartIndex(Vector3 worldPoint, Rigidbody2D hitPart)
        {
            if (body.HeadDecalAnchor != null &&
                (worldPoint - body.HeadDecalAnchor.position).sqrMagnitude < 0.0625f)   // 0.25 m
            {
                return -1;
            }
            if (hitPart != null && body.Parts != null)
            {
                for (int partIndex = 0; partIndex < body.Parts.Length; partIndex++)
                {
                    if (body.Parts[partIndex] == hitPart) return partIndex;
                }
            }
            return -1;
        }

        private static Sprite _bruiseSprite;

        private readonly List<GameObject> _decals = new List<GameObject>();
        private List<Mark> _marks;
        private float _nextMarkTime;
        private float _nextSplashTime;
        private float _koUntil;
        private bool _knockedOut;
        // Deliberately NEVER reset — unlike _knockedOut, which expires on a timer.
        // A gib is not a state a fighter recovers from: the four limbs are gone for
        // the rest of this body's life, so a second roll on the same fighter could
        // only fire Gibbed at a referee that has already ended the round.
        private bool _gibbed;
        private Systems_GameMatchManager _manager;

        /// Copies the designer-facing dials from the tuning asset, then applies
        /// the player's REALISTIC MODE on top.
        ///
        /// This component is spawned fresh per match and nothing serializes it,
        /// so until 2026-10-04 its CODE DEFAULTS were what ran and there was no
        /// asset to tune. The fields above are now the fallback for a bout with
        /// no tuning asset assigned — keep them equal to GameTuning's.
        ///
        /// Must run BEFORE ReapplyStandingDismemberment, which reads the gate and
        /// the master switch.
        private void ApplyTuning()
        {
            Systems_GameTuning tuning = _manager != null ? _manager.tuning : null;
            if (tuning != null)
            {
                regionRedAt = tuning.regionRedAt;
                detachAtRedMultiple = tuning.detachAtRedMultiple;
                headDetachAtRedMultiple = tuning.headDetachAtRedMultiple;
                regionDamageRefractory = tuning.regionDamageRefractory;
                allowDetach = tuning.allowDetach;
                limbDetachChance = tuning.limbDetachChance;
                allowGib = tuning.allowGib;
                gibSpeed = tuning.gibSpeed;
                gibChance = tuning.gibChance;
                bloodOnHits = tuning.bloodOnHits;
                if (!tuning.allowKnockout) koSpeed = float.PositiveInfinity;
            }

            // The player's switch wins over the asset, and only ever turns things
            // OFF. Both masters, because the gib is deliberately independent of
            // allowDetach and would otherwise still take all four limbs and the
            // head. Decapitation needs no third switch: it is reached only through
            // the allowDetach gate in AddRegionDamage and through Gib.
            if (Systems_RealisticMode.Enabled)
            {
                allowDetach = false;
                allowGib = false;
            }
        }

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            Systems_SumoArena arena = FindAnyObjectByType<Systems_SumoArena>();
            _arena = arena != null ? arena.transform : null;
            ApplyTuning();
            if (body == null)
            {
                body = GetComponentInParent<Agent_BipedBody>();
            }
            var agent = body != null ? body.GetComponent<Agent_Biped>() : null;
            if (body == null || agent == null || string.IsNullOrEmpty(agent.behaviorName))
            {
                enabled = false;
                return;
            }

            // Keyed by behaviour name so a fighter carries its bruises from bout
            // to bout. A MIRROR bout breaks that: the bracket seeds every
            // character twice, so both slots resolved to one key — and
            // _regionDamage is the live dismemberment gate, not merely a record.
            // Sharing it meant the detach threshold was reached on half the
            // punishment and the limb tore off a fighter who had never been hit
            // there, on both bodies, with rules consequences via OutOfRing's
            // foot test. Mirror bouts get a per-side key; every other pairing is
            // keyed exactly as before.
            string key = DamageKey(agent);
            if (!Store.TryGetValue(key, out _marks))
            {
                _marks = new List<Mark>();
                Store[key] = _marks;
            }
            if (!RegionStore.TryGetValue(key, out _regionDamage))
            {
                _regionDamage = new float[REGION_COUNT];
                RegionStore[key] = _regionDamage;
            }
            if (!DetachRollStore.TryGetValue(key, out _detachRoll))
            {
                _detachRoll = new byte[REGION_COUNT];
                DetachRollStore[key] = _detachRoll;
            }
            Active[body] = this;

            // Replay everything this fighter has taken so far this tournament.
            for (int markIndex = 0; markIndex < _marks.Count; markIndex++)
            {
                Paint(_marks[markIndex]);
            }

            // A limb lost in an earlier bout is still gone. Applied SILENTLY —
            // no spray, no sound, no event — because the moment it came off
            // belonged to the match where it happened; replaying the drama on
            // every subsequent scene load would be absurd.
            ReapplyStandingDismemberment();
        }

        /// Persistent damage-record key for this fighter.
        ///
        /// Behaviour name alone in every normal bout, so nothing about the
        /// existing carry-over changes. Only a mirror bout — where the name
        /// identifies both fighters equally — is split per side, because there
        /// the alternative is one shared mutable array driving two bodies.
        private string DamageKey(Agent_Biped agent)
        {
            if (_manager == null
                || _manager.wrestlerA == null || _manager.wrestlerB == null
                || _manager.wrestlerA.behaviorName != _manager.wrestlerB.behaviorName)
            {
                return agent.behaviorName;
            }
            return agent.teamId == 0 ? agent.behaviorName + "#A" : agent.behaviorName + "#B";
        }

        /// Re-sever anything already past the threshold, without presentation.
        ///
        /// Must honour the spare roll, or the whole mechanism leaks: damage is
        /// tournament-persistent, so a limb spared in the quarter-final is still
        /// past its gate when the semi-final scene loads and this pass would tear it
        /// off with no roll and no log line — turning "50% of limbs survive" into
        /// "50% of limbs survive until the next scene load".
        ///
        /// It re-severs only a limb whose roll came out ALLOWED, not merely one
        /// that was "not spared", and REALISTIC MODE is why the difference
        /// matters. With the mode on, allowDetach is off, so a limb can run far
        /// past its gate with NO roll ever taken (ROLL_NONE) — AddRegionDamage
        /// returns before the roll. Damage is tournament-persistent, so if the
        /// player then switched the mode off, the old "not spared" test would
        /// tear that limb off on the next scene load: no roll, no blow, no log
        /// line. Requiring ALLOWED leaves it attached, and the next real contact
        /// rolls for it in AddRegionDamage the ordinary way.
        ///
        /// With the mode off this is the same set as before: a limb past its gate
        /// has always been rolled, so "not spared" and "allowed" coincide.
        ///
        /// With the mode ON nothing is re-severed at all (allowDetach is false),
        /// so a limb lost in an earlier bout of the bracket is whole again for
        /// this one. The record is not erased — the bruises replay, and the
        /// stored verdict means it comes off again, silently, if the mode is
        /// switched back off — the mode masks dismemberment, it does not heal it.
        private void ReapplyStandingDismemberment()
        {
            if (!allowDetach || body == null) return;
            float limit = regionRedAt * detachAtRedMultiple;
            for (int r = 0; r < REGION_COUNT; r++)
            {
                if (_regionDamage[r] < limit) continue;
                if (_detachRoll == null || _detachRoll[r] != ROLL_ALLOWED) continue;
                int rootPart = RootPartOf((Region)r);
                if (rootPart < 0) continue;
                int joint = Agent_BipedBody.JointIndexForChild(rootPart);
                if (joint >= 0) body.DetachJoint(joint);
            }
        }

        private void OnEnable() => Sensor_Impact.AnyImpact += OnImpact;

        private void OnDisable()
        {
            // Static event: a missed unsubscribe keeps a dead scene's fighter alive.
            Sensor_Impact.AnyImpact -= OnImpact;
            // Hand the pooled jets back; a disabled component cannot drive them.
            for (int bleederIndex = 0; bleederIndex < _bleeders.Count; bleederIndex++)
            {
                Bleeder bleeder = _bleeders[bleederIndex];
                Systems_BloodJets.Close(bleeder.jet);
                bleeder.jet = -1;
                _bleeders[bleederIndex] = bleeder;
            }
            if (body != null && Active.TryGetValue(body, out Systems_BodyDamage registered)
                && registered == this)
            {
                Active.Remove(body);
            }
        }

        private void Update()
        {
            TickBleeders();
            TickWetDecals();

            if (_knockedOut && Time.time >= _koUntil)
            {
                _knockedOut = false;
                // Only hand the body back while a round is actually live. The
                // referee ends a round with both fighters' actions off but their
                // physics still simulating through the announce beat, so an
                // expiring KO restored motors mid-beat and the "unconscious"
                // loser climbed back to his feet under the SCORES! banner.
                // Skipping it is safe: the next round's ResetPose calls
                // RestoreMotors anyway.
                if (_manager != null && !_manager.RoundActive)
                {
                    return;
                }
                if (body != null)
                {
                    body.RestoreMotors();
                }
                var agent = body != null ? body.GetComponent<Agent_Biped>() : null;
                if (agent != null)
                {
                    agent.actionsEnabled = true;
                }
            }
        }

        private void OnImpact(Sensor_Impact sensor, Collision2D collision)
        {
            if (body == null || sensor == null || sensor.owner != body)
            {
                return;   // only damage THIS fighter
            }
            // Struck by the opponent, not by the clay.
            var other = collision.collider.GetComponentInParent<Agent_BipedBody>();
            if (other == null || other == body)
            {
                return;
            }

            float speed = collision.relativeVelocity.magnitude;
            if (speed < minSpeed || collision.contactCount == 0)
            {
                return;
            }

            ContactPoint2D contact = collision.GetContact(0);
            // The head is a compound collider on the CHEST rigidbody, so a head hit
            // arrives here as a Chest collision — the only way to tell is to compare
            // the struck collider against the head's own.
            bool headHit = body.HeadCollider != null && contact.otherCollider == body.HeadCollider;

            // GIB, checked BEFORE the head KO so the rarer, bigger event wins when a
            // single blow qualifies for both. A hit that clears gibSpeed (11) has
            // already cleared koSpeed (7.5), so without this order every candidate
            // gib on a head would return early as an ordinary knockout and the roll
            // would never happen.
            if (allowGib && !_gibbed && speed >= gibSpeed && Random.value < gibChance)
            {
                Gib(contact.point);
                return;   // the gib owns this blow; no bruise on top of four stumps
            }

            if (headHit && speed >= koSpeed && !_knockedOut)
            {
                Knockout?.Invoke(body, contact.point);
                DoKnockout(contact.point, collision.relativeVelocity);
                return;   // the KO paints its own, much heavier marks
            }

            // THE HEAD IS RATE-LIMITED SEPARATELY, and this is what actually
            // governs how often a fighter is decapitated.
            //
            // Two measured attempts at raising headDetachAtRedMultiple (2.0 -> 3.0
            // -> 6.0) barely moved the rate: 1.1 decapitations per match, then
            // 0.86, then 0.86. The readings show why — the damage at which heads
            // came off tracked the gate exactly (4.1-4.2 at a gate of 3.0, then
            // 6.0-7.2 at a gate of 6.0). Head damage in a clinch accumulates
            // without bound, so ANY gate is eventually crossed and raising it only
            // postpones the moment. The gate was never the lever.
            //
            // The cause is that heads touch constantly while grappling, and at the
            // shared 3 m/s threshold with a 0.18 s cooldown every one of those
            // touches was a damage tick — up to ~5.5 per second. A decapitation
            // should be the product of a few genuine BLOWS, so the head takes a
            // much higher speed threshold and a much longer cooldown; incidental
            // contact now leaves nothing at all.
            float markMinSpeed = headHit ? headMinSpeed : minSpeed;
            if (speed < markMinSpeed)
            {
                return;
            }
            if (Time.time < _nextMarkTime)
            {
                return;
            }
            _nextMarkTime = Time.time + (headHit ? headCooldown : cooldown);

            float strength = Mathf.Clamp01((speed - markMinSpeed) / Mathf.Max(0.01f, maxSpeed - markMinSpeed));
            int partIndex = headHit ? -1 : PartIndexOf(sensor.transform);

            // Does this blow break the skin? Decided AFTER every gate above, so a
            // cut is a bruise that bleeds: same strength, same region damage, same
            // detach gates — blood here can never move a rule.
            bool cut = false;
            if (bloodOnHits)
            {
                cut = headHit
                    ? speed >= faceCutSpeed
                      || _regionDamage[(int)Region.Head] >= regionRedAt * headCutAtRedFraction
                    : speed >= bodyCutSpeed && Random.value < bodyCutChance;
            }
            if (!cut)
            {
                AddMark(contact.point, partIndex, strength, blood: false);
                return;
            }
            OpenCut(contact.point, partIndex, strength, collision.relativeVelocity, headHit);
        }

        /// A blow that split the skin: the wound (which runs), a spray thrown off
        /// along the blow, a little spatter around it, and — on the first face cut
        /// of a bout — a nosebleed.
        private void OpenCut(Vector3 point, int partIndex, float strength, Vector2 relativeVelocity,
                             bool headHit)
        {
            AddMark(point, partIndex, strength, blood: true,
                    streams: headHit ? Random.Range(2, 4) : Random.Range(1, 3));
            Systems_DustPuff.BloodSpray(point, -relativeVelocity, headHit ? faceCutSpray : faceCutSpray / 2);
            if (!headHit)
            {
                return;
            }

            for (int spatterIndex = 0; spatterIndex < 1; spatterIndex++)
            {
                Vector3 offset = point + (Vector3)(Random.insideUnitCircle * 0.1f);
                AddMark(offset, -1, Random.Range(0.3f, 0.6f), blood: true, countsAsDamage: false);
            }

            // The nose is the first thing to go in a head clash. Centre-low on the
            // face; the runs pass over the mouth and drip off the chin.
            if (!_nosebleed && body.HeadDecalAnchor != null)
            {
                _nosebleed = true;
                Vector3 nose = body.HeadDecalAnchor.TransformPoint(
                    new Vector3(Random.Range(-0.02f, 0.02f), -0.04f, 0f));
                AddMark(nose, -1, 0.7f, blood: true, countsAsDamage: false, streams: 2);
            }
        }

        private void DoKnockout(Vector3 point, Vector2 impactVelocity)
        {
            _knockedOut = true;
            _koUntil = Time.time + koLimpSeconds;

            // Limp, not dead: the fighter flops and will almost certainly be pushed
            // out, but the referee decides the round exactly as it always did.
            var agent = body.GetComponent<Agent_Biped>();
            if (agent != null)
            {
                agent.actionsEnabled = false;
            }
            body.GoLimp();
            ApplyKnockback(impactVelocity);

            Systems_DustPuff.BloodSpray(point, -impactVelocity, 26);

            // Stains: a heavy dark mark on the head plus spatter around it. These
            // are permanent for the tournament — the particles fall away, the
            // staining is what makes a KO still visible three matches later.
            // The wound itself is the damage; the spatter around it is the same
            // blow drawn wider, so only the first mark scores. Otherwise one KO
            // would add ~3.4 to the head and redline it in a single hit.
            AddMark(point, -1, 1f, blood: true, streams: 3);
            for (int index = 0; index < 4; index++)
            {
                Vector3 offset = point + (Vector3)(Random.insideUnitCircle * 0.12f);
                AddMark(offset, -1, Random.Range(0.4f, 0.8f), blood: true, countsAsDamage: false);
            }
        }

        /// Drives the whole limp body backwards along the line of the blow.
        ///
        /// Without this a knockout only removes the fighter's motors, so a clean
        /// head shot dropped him more or less where he stood and the moment read
        /// as a stumble. Sending him travelling sells the hit and — since he is
        /// limp and cannot recover for koLimpSeconds — often carries him toward
        /// the edge, which is what actually decides the round.
        ///
        /// The impulse is scaled by each part's own mass, so every part gains the
        /// SAME velocity and the ragdoll translates as a unit. A flat impulse
        /// would move the 0.9 kg foot five times faster than the 13 kg chest and
        /// tear the body into a starfish.
        private void ApplyKnockback(Vector2 impactVelocity)
        {
            if (body.Parts == null || koKnockbackSpeed <= 0f)
            {
                return;
            }

            // Collision2D.relativeVelocity points against the blow, so its
            // negation is the direction the blow was travelling — the way the
            // head was driven. Only its sign is used: the magnitude is whatever
            // the scrum happened to produce, and a KO should always land with the
            // same weight. Facing is the fallback for a dead-on vertical hit,
            // since a fighter always faces its opponent.
            float blowX = -impactVelocity.x;
            float backwards = Mathf.Abs(blowX) > 0.01f ? Mathf.Sign(blowX) : -body.facingSign;
            Vector2 direction = new Vector2(backwards, koKnockbackLift).normalized;

            for (int partIndex = 0; partIndex < body.Parts.Length; partIndex++)
            {
                Rigidbody2D part = body.Parts[partIndex];
                if (part == null)
                {
                    continue;
                }
                part.AddForce(direction * (koKnockbackSpeed * part.mass), ForceMode2D.Impulse);
            }
        }

        /// PART_DEFS index of the transform that reported the hit, or -1.
        private int PartIndexOf(Transform partTransform)
        {
            if (body.Parts == null)
            {
                return -1;
            }
            for (int partIndex = 0; partIndex < body.Parts.Length; partIndex++)
            {
                if (body.Parts[partIndex] != null && body.Parts[partIndex].transform == partTransform)
                {
                    return partIndex;
                }
            }
            return -1;
        }

        /// countsAsDamage distinguishes a mark this fighter EARNED from one merely
        /// painted on it. Blood thrown off the other fighter's knockout lands here
        /// too, and being spattered by someone else's wound must not cost you a limb.
        private void AddMark(Vector3 worldPoint, int partIndex, float strength, bool blood,
                             bool countsAsDamage = true, int streams = 0)
        {
            SpriteRenderer host = RendererFor(partIndex);
            if (host == null)
            {
                return;
            }
            var mark = new Mark
            {
                partIndex = partIndex,
                // Stored in the host's LOCAL space so it survives the fighter being
                // respawned somewhere else next round, and CLAMPED to the drawn
                // sprite so a mark can never hang in the air beside the art.
                //
                // This matters most on the head: its hitbox is a 0.5 m circle while
                // the face photo draws only ~0.39 m wide, so a genuine head contact
                // routinely lands outside the visible face and the blood appeared to
                // float in front of it. Clamping paints onto the texture instead of
                // at the raw physics point.
                localPoint = LocalPointFor(partIndex, host, worldPoint),
                strength = Mathf.Clamp01(strength),
                blood = blood,
                bornAt = Time.time,
                seed = (byte)Random.Range(0, Systems_BloodDrips.SEED_COUNT),
                streams = (byte)(blood ? Mathf.Clamp(streams, 0, Systems_BloodDrips.MAX_STREAMS) : 0),
            };
            _marks.Add(mark);
            if (_marks.Count > maxDecals)
            {
                _marks.RemoveAt(0);
            }
            Paint(mark);

            if (countsAsDamage)
            {
                AccumulateDamage(RegionOf(partIndex), strength, worldPoint);
            }
        }

        /// Add to a region's running total and tear the limb off if it goes past
        /// the threshold.
        private void AccumulateDamage(Region region, float strength, Vector3 worldPoint)
        {
            if (_regionDamage == null) return;

            // Per-region refractory. Without it this is a contact-COUNT process at
            // the 50 Hz physics rate, and a clinch can push one limb past any gate
            // in a fraction of a second — which is why three separate threshold
            // values all produced identically censored limb losses. See the
            // tooltip on regionDamageRefractory.
            if (_regionNextDamage != null)
            {
                if (Time.time < _regionNextDamage[(int)region]) return;
                _regionNextDamage[(int)region] = Time.time + regionDamageRefractory;
            }

            _regionDamage[(int)region] += Mathf.Clamp01(strength);

            if (!allowDetach || body == null) return;

            // The head has its own, much lower threshold: it is the showpiece
            // finish, while arms and legs are meant to survive most bouts.
            float multiple = region == Region.Head ? headDetachAtRedMultiple : detachAtRedMultiple;
            if (_regionDamage[(int)region] < regionRedAt * multiple) return;

            if (region == Region.Head)
            {
                DecapitateHead(worldPoint);   // the head is exempt from the spare roll
                return;
            }

            // Once-per-limb spare roll — see limbDetachChance. Rolled HERE, at the
            // moment the gate is first cleared, and remembered: damage keeps
            // arriving after the gate, so re-rolling per blow would only delay the
            // loss by a contact or two instead of preventing it.
            int regionIndex = (int)region;
            if (_detachRoll == null) return;
            if (_detachRoll[regionIndex] == ROLL_NONE)
            {
                bool allowed = Random.value < limbDetachChance;
                _detachRoll[regionIndex] = allowed ? ROLL_ALLOWED : ROLL_SPARED;
                if (!allowed)
                {
                    Systems_Log.Info($"[DAMAGE] {name} SPARED {region} at " +
                                     $"{_regionDamage[regionIndex]:F1} damage — detach roll failed");
                }
            }
            if (_detachRoll[regionIndex] == ROLL_SPARED) return;

            if (DetachRegion(region, worldPoint))
            {
                Systems_Log.Info($"[DAMAGE] {name} lost {region} at {_regionDamage[(int)region]:F1} damage");
            }
        }

        /// Tears one arm or leg off at its root joint and opens both cut ends.
        /// Returns false if the region cannot come off (torso) or already has.
        ///
        /// Shared by the damage-threshold path above and the gib below, so the two
        /// cannot drift apart in how a break is resolved, bled or announced.
        private bool DetachRegion(Region region, Vector3 worldPoint)
        {
            int rootPart = RootPartOf(region);
            if (rootPart < 0) return false;                  // the torso cannot come off
            int joint = Agent_BipedBody.JointIndexForChild(rootPart);
            if (joint < 0) return false;

            // Resolve the break geometry BEFORE detaching: DetachJoint destroys the
            // HingeJoint2D, and the joint is the only thing that knows where the two
            // parts were actually joined and which bodies they were. Afterwards
            // there is nothing left to ask.
            Rigidbody2D limbPart = null, parentPart = null;
            Vector3 breakPoint = worldPoint;
            HingeJoint2D hinge = (body.Joints != null && joint < body.Joints.Length) ? body.Joints[joint] : null;
            if (hinge != null)
            {
                limbPart = hinge.attachedRigidbody;      // the piece that comes away
                parentPart = hinge.connectedBody;        // the piece it hung from
                breakPoint = hinge.transform.TransformPoint(hinge.anchor);
            }

            if (!body.DetachJoint(joint)) return false;         // false = already gone

            // Sell it: blood out of BOTH ends of the break, and both ends keep
            // bleeding for a few seconds as they move. The HUD mannequin turns that
            // region to a stump on its next repaint.
            OpenBleed(parentPart, breakPoint);
            OpenBleed(limbPart, breakPoint);
            // The socket itself is a wound: blood wells around it and runs down
            // whatever the stump is attached to.
            int stumpIndex = parentPart != null ? PartIndexOf(parentPart.transform) : -1;
            if (stumpIndex >= 0)
            {
                AddMark(breakPoint, stumpIndex, 0.9f, blood: true, countsAsDamage: false, streams: 2);
            }
            Dismembered?.Invoke(body, region, breakPoint);
            LimbLossCount++;
            return true;
        }

        /// Takes ALL FOUR limbs off on one blow and hands the round to the referee.
        ///
        /// The limbs are not thrown anywhere: DetachJoint destroys the hinge and
        /// leaves the part as a free rigidbody carrying the velocity it already had,
        /// so they separate under the momentum of the hit and fall to the mat.
        /// Agent_BipedBody disables intra-biped collisions pairwise, so a loose limb
        /// passes through the torso it came from but still lands on the clay.
        private void Gib(Vector3 point)
        {
            if (_gibbed || body == null) return;
            _gibbed = true;

            // 1. The four limbs come off at their ROOTS first, through the shared
            //    path, so the HUD mannequin gets its four Dismembered events and
            //    each root break bleeds from both ends like an ordinary tear.
            int limbs = 0;
            for (int r = 0; r < GibRegions.Length; r++)
            {
                if (DetachRegion(GibRegions[r], point)) limbs++;
            }

            // 2. Then EVERY remaining hinge, so nothing is left joined: elbows,
            //    knees, ankles, toes and the three spine joints. Detaching only the
            //    roots left four intact limb chains and a whole torso — five pieces,
            //    which reads as dismemberment rather than disintegration.
            //
            //    These get a one-off spray, NOT an OpenBleed. Every OpenBleed is a
            //    sustained pump for bleedSeconds, and the four root breaks already
            //    run eight of them; adding a further eleven joints x 2 ends would be
            //    30 sustained wounds against a budget sized for ten, and the whole
            //    pour would silently thin out. A burst at the break reads as the
            //    part being torn away without competing for that budget.
            int joints = 0;
            if (body.Joints != null)
            {
                for (int j = 0; j < body.Joints.Length; j++)
                {
                    // IsDetached BEFORE touching the hinge. The root pass above
                    // called Destroy on four of these, and reading .transform off a
                    // component destroyed earlier in the same frame is exactly the
                    // destroyed-object access the project's Unity rules warn about.
                    if (body.IsDetached(j)) continue;
                    HingeJoint2D hinge = body.Joints[j];
                    if (hinge == null) continue;
                    Vector3 breakPoint = hinge.transform.TransformPoint(hinge.anchor);
                    if (!body.DetachJoint(j)) continue;
                    Systems_DustPuff.BloodSpray(breakPoint, Random.insideUnitCircle.normalized,
                                                severBurstDroplets / 3, severJetSpeed);
                    joints++;
                }
            }

            // 3. And the head, through the existing decapitation path so the neck
            //    stump and the head's own cut face both pour as they always have.
            DecapitateHead(point);

            GibCount++;
            Systems_Log.Info($"[DAMAGE] {name} GIBBED — {limbs} limbs + {joints} further joints + head, " +
                      $"in one blow at {point}");
            Gibbed?.Invoke(body, point);
        }

        /// The four detachable limbs, in the order they come off. Head and torso are
        /// excluded: the head has its own showpiece at a far lower gate, and the
        /// torso is what everything else hangs from.
        private static readonly Region[] GibRegions =
        {
            Region.ArmNear, Region.ArmFar, Region.LegNear, Region.LegFar,
        };

        /// Takes the head off and bleeds both the neck stump and the loose head.
        private void DecapitateHead(Vector3 worldPoint)
        {
            Rigidbody2D head = body.DetachHead();
            if (head == null) return;                       // already off

            // The neck is where the head sat, not wherever the last punch landed.
            Vector3 neck = body.Chest != null
                ? body.Chest.transform.TransformPoint(new Vector3(0f, 0.25f, 0f))
                : worldPoint;

            // Both wounds pour: the neck stump on the body, and the CUT FACE of the
            // head — the bottom of the sphere, not its centre. Stored in each part's
            // local space, so the head's jet stays pointed out of its own neck-hole
            // however it tumbles.
            // Built in WORLD units on purpose. DetachHead gives the freed head the
            // art transform's lossyScale, so TransformPoint(0, -r, 0) would scale
            // the offset and put the jet somewhere inside the skull instead of on
            // its bottom edge. Stepping down the head's own up-axis by the real
            // radius is scale-independent; OpenBleed converts to local space itself.
            float headRadius = 0.5f * body.headDiameter;
            Vector3 headCut = head.transform.position - head.transform.up * headRadius;
            Vector2 headCutDir = -head.transform.up;

            // The neck hole faces along the CHEST's own up axis, not world up. A
            // world-up geyser looks right only while the torso is upright, and a
            // decapitated fighter is on the clay within a second or two — after
            // which the blood was fountaining out of the fighter's shoulder.
            Vector2 neckDir = body.Chest != null ? (Vector2)body.Chest.transform.up : Vector2.up;

            OpenBleed(body.Chest, neck, neckDir,
                      decapBurstDroplets, decapBleedSeconds, decapPeakDroplets, decapPeakInterval,
                      decapJetSpeed, neckJetWidth);
            OpenBleed(head, headCut, headCutDir,
                      decapBurstDroplets, decapBleedSeconds, decapPeakDroplets, decapPeakInterval,
                      decapJetSpeed, neckJetWidth);

            Dismembered?.Invoke(body, Region.Head, neck);
            DecapitationCount++;
            Systems_Log.Info($"[DAMAGE] {name} DECAPITATED at {_regionDamage[(int)Region.Head]:F1} damage — neck at {neck}");
        }

        /// Decapitations this session, across every match.
        ///
        /// Static, and cleared on SubsystemRegistration like the other session
        /// statics here, because the interesting number is a RATE across a whole
        /// tournament — each bout builds fresh damage components, so a per-instance
        /// counter could only ever say "0 or 1" and never "1.1 per match", which is
        /// the figure that showed the gate was mistuned.
        public static int DecapitationCount { get; private set; }

        /// Arms and legs torn off this session. Same reasoning as the decapitation
        /// counter, and it exists because the honest answer to "how often do limbs
        /// come off" was ZERO for a long time and nothing said so.
        public static int LimbLossCount { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetDamageCounters()
        {
            DecapitationCount = 0;
            LimbLossCount = 0;
        }

        /// One bleeding cut end. Stored in the PART's local space, not world space,
        /// so the spray origin rides the stump as the fighter moves and rides the
        /// severed limb as it tumbles away — a world-space origin would leave both
        /// jets hanging in the air where the limb used to be.
        private struct Bleeder
        {
            public Rigidbody2D part;
            public Vector2 localPoint;
            public Vector2 localDir;
            public float startTime;
            public float duration;
            public float nextEmit;
            public int peakDroplets;    // per puff at t=0
            public float peakInterval;  // seconds between puffs at t=0
            public float jetSpeed;      // droplet speed multiplier at full flow
            public float jetWidth;      // metres, the arterial column at full pressure
            public int jet;             // Systems_BloodJets handle, -1 = droplets only
        }

        private readonly List<Bleeder> _bleeders = new List<Bleeder>();

        /// Opens one end of a break: an immediate spray, then a timed bleed.
        ///
        /// Direction is centre-of-mass -> break point, so each end sprays AWAY from
        /// its own body. Applied to the stump and the severed limb separately, that
        /// gives the two opposed jets: the body sprays out of its socket, the loose
        /// limb sprays out of its cut.
        private void OpenBleed(Rigidbody2D part, Vector3 breakPoint)
        {
            OpenBleed(part, breakPoint, Vector2.zero, severBurstDroplets, bleedSeconds,
                      bleedDroplets, bleedInterval, severJetSpeed, limbJetWidth);
        }

        /// Opens one cut end: an immediate burst, then a bleed that DECAYS from a
        /// hard pour to a trickle over `duration`.
        ///
        /// `dirOverride` is for cuts whose outward direction is not simply
        /// centre-of-mass -> break point — a severed head's wound faces its own
        /// local down, wherever the head has tumbled to.
        private void OpenBleed(Rigidbody2D part, Vector3 breakPoint, Vector2 dirOverride,
                               int burst, float duration, int peakDroplets, float peakInterval,
                               float jetSpeed, float jetWidth)
        {
            if (part == null) return;

            Vector2 outward = dirOverride;
            if (outward.sqrMagnitude < 1e-6f)
            {
                outward = (Vector2)breakPoint - part.worldCenterOfMass;
                if (outward.sqrMagnitude < 1e-6f) outward = Vector2.up;
            }
            outward.Normalize();

            // Step the mouth of the wound OUT of the part's own colliders. A joint
            // anchor sits inside the parent's collider (the shoulder is inside the
            // chest box), and a particle born inside a collider hits it on its first
            // step: the jet would die at birth and every droplet would splash back
            // onto the stump. The part is rigid, so the offset is computed once and
            // stored in its local space.
            Vector3 mouth = breakPoint;
            for (int step = 0; step < 16 && part.OverlapPoint(mouth); step++)
            {
                mouth += (Vector3)(outward * 0.01f);
            }

            Systems_DustPuff.BloodSpray(mouth, outward, burst, jetSpeed);

            _bleeders.Add(new Bleeder
            {
                jetSpeed = jetSpeed,
                jetWidth = jetWidth,
                jet = Systems_BloodJets.Open(),
                part = part,
                localPoint = part.transform.InverseTransformPoint(mouth),
                localDir = part.transform.InverseTransformDirection(outward),
                startTime = Time.time,
                duration = duration,
                nextEmit = Time.time + peakInterval,
                peakDroplets = peakDroplets,
                peakInterval = peakInterval,
            });
        }

        /// Drives every open cut end. Droplets that land are stamped permanently by
        /// Systems_RingBlood — on the mat if they hit the clay, on the struck part
        /// via SplashAt if they hit a fighter — so the mess accumulates on both.
        private void TickBleeders()
        {
            for (int bleederIndex = _bleeders.Count - 1; bleederIndex >= 0; bleederIndex--)
            {
                Bleeder bleeder = _bleeders[bleederIndex];
                float age = Time.time - bleeder.startTime;
                if (bleeder.part == null || age >= bleeder.duration)
                {
                    Systems_BloodJets.Close(bleeder.jet);
                    _bleeders.RemoveAt(bleederIndex);
                    continue;
                }

                Transform partTransform = bleeder.part.transform;
                Vector3 mouth = partTransform.TransformPoint(bleeder.localPoint);
                Vector2 outward = partTransform.TransformDirection(bleeder.localDir);

                // A limb kicked off the dohyo keeps its clock but stops spraying:
                // below the mat there is nothing for the stream to land on, so its
                // nodes free-fall their whole lifetime and drew metre-long strings
                // down through the crowd.
                if (_arena != null && _arena.InverseTransformPoint(mouth).y < BELOW_ARENA_LOCAL_Y)
                {
                    continue;
                }

                // Arterial pressure: a heartbeat riding the (1-t)^2 decay. It drives
                // BOTH the jet column and the droplets, so the squirt and the mess
                // it makes pulse together.
                float pressure = Systems_BloodJets.Pressure(age, bleeder.duration);

                // The jet is driven EVERY frame — it is a continuous column whose
                // nodes must leave the wound as it moves, or a swinging stump would
                // draw a dotted line.
                if (bleeder.jet >= 0)
                {
                    float speed = Mathf.Lerp(jetSpeedTrough, jetSpeedPeak, pressure) * bleeder.jetSpeed;
                    float width = bleeder.jetWidth * (0.55f + 0.6f * pressure);
                    Systems_BloodJets.Drive(bleeder.jet, mouth, outward, speed,
                                            bleeder.part.GetPointVelocity(mouth) * 0.9f,
                                            width, Time.deltaTime);
                }

                if (Time.time < bleeder.nextEmit) continue;

                // Squared falloff: it pours hard, drops off fast, then tails to a
                // trickle rather than stopping dead. Linear decay still read as a
                // steady leak for most of its life.
                float t = Mathf.Clamp01(age / Mathf.Max(0.01f, bleeder.duration));
                float flow = (1f - t) * (1f - t);

                int droplets = Mathf.Max(1, Mathf.RoundToInt(Mathf.Lerp(1f, bleeder.peakDroplets, pressure)));
                // Puffs also thin out, so the very end is the odd drop, not a
                // metronome of one-droplet bursts.
                float interval = Mathf.Lerp(bleeder.peakInterval * 4f, bleeder.peakInterval, flow);

                bleeder.nextEmit = Time.time + interval;
                _bleeders[bleederIndex] = bleeder;

                // Droplets leave at the same pulsing pressure as the column, so on
                // each beat the spray shoots and between beats it dribbles.
                float jet = Mathf.Lerp(1f, Mathf.Max(1f, bleeder.jetSpeed), pressure);
                Systems_DustPuff.BloodSpray(mouth, outward, droplets, jet);
            }
        }

        /// Drives every wound decal whose blood is still running or drying: steers
        /// its runs toward the CURRENT downhill while wet (a fighter who goes over
        /// has his blood run the new way, slowly, as liquid would), releases a drop
        /// from each run's bead on the schedule the shader is drawing, and writes
        /// the state back into the renderer colour. A dry decal is frozen and
        /// dropped from the list — it never costs another frame.
        private void TickWetDecals()
        {
            float now = Time.time;
            float steer = 1f - Mathf.Exp(-Time.deltaTime * 2.5f);
            for (int wetIndex = _wet.Count - 1; wetIndex >= 0; wetIndex--)
            {
                WetDecal wet = _wet[wetIndex];
                if (wet.renderer == null)
                {
                    _wet.RemoveAt(wetIndex);
                    continue;
                }
                float age = now - wet.bornAt;
                Transform decal = wet.renderer.transform;
                if (age < Systems_BloodDrips.WET_SECONDS)
                {
                    wet.angle = Mathf.LerpAngle(wet.angle, DownhillAngle(decal), steer);
                }
                float radians = wet.angle * Mathf.Deg2Rad;
                var runDirection = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
                wet.renderer.color = Systems_BloodDrips.Encode(age, runDirection, wet.seed, wet.streams, wet.strength);

                bool attached = !(wet.head && body != null && body.HeadDetached);
                if (wet.streams > 0 && age < Systems_BloodDrips.WET_SECONDS && attached)
                {
                    ReleaseDrops(ref wet, age, runDirection, decal);
                }

                if (age >= Systems_BloodDrips.DRY_SECONDS)
                {
                    _wet.RemoveAt(wetIndex);
                }
                else
                {
                    _wet[wetIndex] = wet;
                }
            }
        }

        /// World "down" expressed in the decal's own sprite space, as an angle.
        /// The FULL world-to-local matrix, scale and shear included, because that
        /// is the space the shader's UVs live in: a run drawn along this direction
        /// in UV comes out pointing straight down on screen however the limb is
        /// rotated or stretched.
        private static float DownhillAngle(Transform decal)
        {
            Vector3 down = decal.worldToLocalMatrix.MultiplyVector(Vector3.down);
            return Mathf.Atan2(down.y, down.x) * Mathf.Rad2Deg;
        }

        /// One drop off each run whose bead has filled since the last frame.
        private void ReleaseDrops(ref WetDecal wet, float age, Vector2 runDirection, Transform decal)
        {
            for (int streamIndex = 0; streamIndex < wet.streams; streamIndex++)
            {
                Systems_BloodDrips.Stream stream = Systems_BloodDrips.StreamAt(wet.seed, streamIndex);
                int due = Mathf.FloorToInt(Systems_BloodDrips.DropProgress(stream, age));
                int released = streamIndex == 0 ? wet.drops0 : streamIndex == 1 ? wet.drops1 : wet.drops2;
                if (due <= released)
                {
                    continue;
                }
                if (streamIndex == 0) wet.drops0 = due;
                else if (streamIndex == 1) wet.drops1 = due;
                else wet.drops2 = due;

                Vector3 tip = decal.TransformPoint(Systems_BloodDrips.TipLocal(stream, runDirection, age));
                // Let go from just BELOW the body it is running on: a drop born
                // inside its own part's collider would hit it on the first step and
                // splash straight back where it started.
                if (wet.part != null)
                {
                    for (int step = 0; step < 24 && wet.part.OverlapPoint(tip); step++)
                    {
                        tip.y -= 0.01f;
                    }
                }
                Vector2 carry = wet.part != null ? wet.part.GetPointVelocity(tip) : Vector2.zero;
                float size = Mathf.Clamp(stream.width * 2f * wet.quadSize * 1.3f, 0.016f, 0.05f);
                Systems_DustPuff.BloodDrip(tip, carry + new Vector2(0f, -0.25f), size);
            }
        }

        /// Convert a world hit into the space the decal will be parented in.
        ///
        /// Head marks go on Agent_BipedBody.HeadDecalAnchor, whose world scale is 1,
        /// so its local units are METRES and the clamp is a plain radius. Limb and
        /// torso marks go on the part's art transform, whose units are the sprite's,
        /// so those clamp against the sprite rect instead.
        private Vector2 LocalPointFor(int partIndex, SpriteRenderer host, Vector3 worldPoint)
        {
            Transform anchor = AnchorFor(partIndex, host);
            Vector2 local = anchor.InverseTransformPoint(worldPoint);
            if (partIndex < 0)
            {
                // Keep it on the face: the head hitbox is a good deal wider than the
                // drawn photo, so raw contacts land beside it.
                return Vector2.ClampMagnitude(local, headDecalRadius);
            }
            return ClampToSprite(host, local);
        }

        /// Where a decal for this part gets parented.
        private Transform AnchorFor(int partIndex, SpriteRenderer host)
        {
            if (partIndex < 0 && body.HeadDecalAnchor != null)
            {
                return body.HeadDecalAnchor;
            }
            return host.transform;
        }

        /// Pull a local-space point inside the host sprite's own rect.
        ///
        /// `inset` keeps the blob's CENTRE away from the very edge so the decal sits
        /// on the art rather than half-hanging off it. Sprite bounds are in the
        /// sprite's own units before the transform's scale, which is exactly the
        /// space localPosition is expressed in, so no scale conversion is needed.
        private static Vector2 ClampToSprite(SpriteRenderer host, Vector2 local)
        {
            if (host.sprite == null)
            {
                return local;
            }
            const float INSET = 0.72f;
            Vector3 extents = host.sprite.bounds.extents;
            return new Vector2(
                Mathf.Clamp(local.x, -extents.x * INSET, extents.x * INSET),
                Mathf.Clamp(local.y, -extents.y * INSET, extents.y * INSET));
        }

        private SpriteRenderer RendererFor(int partIndex)
        {
            if (partIndex < 0)
            {
                return body.HeadRenderer;
            }
            if (body.ArtRenderers == null || partIndex >= body.ArtRenderers.Length)
            {
                return null;
            }
            return body.ArtRenderers[partIndex];
        }

        private void Paint(Mark mark)
        {
            SpriteRenderer host = RendererFor(mark.partIndex);
            if (host == null)
            {
                return;
            }

            // Recycle rather than grow without bound — a long tournament would
            // otherwise leave hundreds of renderers on a body.
            while (_decals.Count >= maxDecals && _decals.Count > 0)
            {
                GameObject oldest = _decals[0];
                _decals.RemoveAt(0);
                if (oldest != null)
                {
                    Destroy(oldest);
                }
            }

            Transform anchor = AnchorFor(mark.partIndex, host);
            var go = new GameObject(mark.blood ? "Blood" : "Bruise");
            go.transform.SetParent(anchor, false);
            go.transform.localPosition = new Vector3(mark.localPoint.x, mark.localPoint.y, 0f);
            go.transform.localRotation = Quaternion.Euler(0f, 0f, Random.Range(0f, 360f));

            // Body parts carry extreme non-uniform scale (a shin is 0.11 x 0.38), so
            // a uniform local scale would smear the decal into a streak. Divide the
            // wanted world size back out through the host's own scale to keep it round.
            float size = Mathf.Lerp(maxSize * 0.45f, maxSize, mark.strength);
            Material wound = mark.blood ? Systems_BloodDrips.WoundMaterial() : null;
            if (wound != null)
            {
                // The wound is drawn small in its quad so the runs have room: the
                // quad is the wound's diameter divided by its UV diameter. A plain
                // spot fills its quad and is drawn a little tighter than the old
                // soft blob, whose visible edge sat well inside its sprite.
                float uvRadius = mark.streams > 0
                    ? Systems_BloodDrips.STREAMED_WOUND_RADIUS
                    : Systems_BloodDrips.SPOT_WOUND_RADIUS;
                if (mark.streams == 0) size *= 0.75f;
                size /= 2f * uvRadius;
                // NOT randomly rotated, unlike a bruise. A rotated child of a
                // non-uniformly scaled part (a shin is 0.11 x 0.38) is SHEARED, and
                // dividing the size by lossyScale only squares it up when the axes
                // line up. On a small soft bruise the skew never showed; on a wound
                // quad several times the wound's size it turned the stump on a
                // pelvis into a 1.3 x 0.6 m smear of red shards. Variety comes from
                // the seed, and the run direction from gravity, so nothing is lost.
                go.transform.localRotation = Quaternion.identity;
            }
            Vector3 lossy = anchor.lossyScale;
            go.transform.localScale = new Vector3(
                Mathf.Approximately(lossy.x, 0f) ? size : size / Mathf.Abs(lossy.x),
                Mathf.Approximately(lossy.y, 0f) ? size : size / Mathf.Abs(lossy.y),
                1f);

            var renderer = go.AddComponent<SpriteRenderer>();
            renderer.sprite = BruiseSprite();
            renderer.sharedMaterial = host.sharedMaterial;
            renderer.sortingOrder = host.sortingOrder + 1;

            // Head decals are clipped to the face's own alpha silhouette. The
            // face photo is a cut-out with transparent margins and its hitbox is
            // wider than the drawing, so an unclipped blob landing near the edge
            // rendered over empty space and read as blood floating beside the
            // head. Clamping the position helped but could not fix it: the head
            // is not a circle, and the clamp radius that keeps a blob inside the
            // jaw also keeps it off the cheekbones.
            if (mark.partIndex < 0 && body.HeadMask != null)
            {
                renderer.maskInteraction = SpriteMaskInteraction.VisibleInsideMask;
            }
            _decals.Add(go);

            if (wound != null)
            {
                PaintWound(mark, renderer, wound, size);
                return;
            }
            renderer.color = mark.blood
                // Blood: dark red, nearly opaque, and it stays.
                ? new Color(0.42f, 0.02f, 0.03f, Mathf.Lerp(0.5f, 0.92f, mark.strength))
                // Bruise: pure darkening, no hue of its own, so it works on every
                // fighter colour and on the photographic faces alike.
                : new Color(0.05f, 0.02f, 0.05f,
                            Mathf.Lerp(minOpacityPerHit, maxOpacityPerHit, mark.strength));
        }

        /// A blood mark as a PoSumo/BloodWound decal. The renderer colour carries
        /// its state (Systems_BloodDrips.Encode); a wound still wet is handed to
        /// TickWetDecals. A REPLAYED mark keeps its original birth time, so a cut
        /// from the quarter-final shows up in the semi already run and dried
        /// instead of bleeding again.
        private void PaintWound(Mark mark, SpriteRenderer renderer, Material wound, float quadSize)
        {
            renderer.sprite = Systems_BloodDrips.QuadSprite();
            renderer.sharedMaterial = wound;

            Transform decal = renderer.transform;
            float angle = DownhillAngle(decal);
            float age = Time.time - mark.bornAt;
            float radians = angle * Mathf.Deg2Rad;
            renderer.color = Systems_BloodDrips.Encode(age, new Vector2(Mathf.Cos(radians), Mathf.Sin(radians)),
                                                       mark.seed, mark.streams, mark.strength);
            if (age >= Systems_BloodDrips.DRY_SECONDS)
            {
                return;
            }

            bool head = mark.partIndex < 0;
            Rigidbody2D part = head
                ? body.Chest
                : (body.Parts != null && mark.partIndex < body.Parts.Length ? body.Parts[mark.partIndex] : null);
            // Drops already released before a replay stay released.
            int already = 0;
            if (mark.streams > 0)
            {
                already = Mathf.FloorToInt(Systems_BloodDrips.DropProgress(
                    Systems_BloodDrips.StreamAt(mark.seed, 0), age));
            }
            _wet.Add(new WetDecal
            {
                renderer = renderer,
                part = part,
                bornAt = mark.bornAt,
                angle = angle,
                quadSize = quadSize,
                strength = mark.strength,
                seed = mark.seed,
                streams = mark.streams,
                head = head,
                drops0 = already,
                drops1 = already,
                drops2 = already,
            });
        }

        /// Soft radial blob with a slightly bitten edge — a clean circle reads as a
        /// sticker rather than a mark under the skin.
        private static Sprite BruiseSprite()
        {
            if (_bruiseSprite != null)
            {
                return _bruiseSprite;
            }
            const int S = 64;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = "PoSumo_Bruise",
            };
            var centre = new Vector2(S * 0.5f, S * 0.5f);
            float radius = S * 0.5f;
            for (int rowIndex = 0; rowIndex < S; rowIndex++)
            {
                for (int columnIndex = 0; columnIndex < S; columnIndex++)
                {
                    var p = new Vector2(columnIndex + 0.5f, rowIndex + 0.5f);
                    Vector2 d = p - centre;
                    float angle = Mathf.Atan2(d.y, d.x);
                    // Wobble the radius so the outline is irregular.
                    float wobble = 1f + 0.16f * Mathf.Sin(angle * 3f) + 0.1f * Mathf.Sin(angle * 5f + 1.3f);
                    float dist = d.magnitude / (radius * wobble);
                    float a = Mathf.Clamp01(1f - dist);
                    // Squared falloff: dense core, soft edge.
                    tex.SetPixel(columnIndex, rowIndex, new Color(1f, 1f, 1f, a * a));
                }
            }
            tex.Apply();
            _bruiseSprite = Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), S,
                                          0, SpriteMeshType.FullRect);
            return _bruiseSprite;
        }
    }
}
