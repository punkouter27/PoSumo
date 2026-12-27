using UnityEngine;

namespace PoSumo
{
    /// Picks which two characters fight in this scene. Assign two character
    /// assets and the fighters are rebuilt as those characters — physique,
    /// brain, colour, face and name all follow from the asset.
    ///
    /// Execution order matters: Agent_Biped and Agent_BipedBody both read their
    /// `character` field during their own Awake (the body builds its ragdoll
    /// from the physique scales there). This component therefore runs at -500 so
    /// the assignment lands BEFORE those Awakes; doing it from a Start() would
    /// leave the body already built at the wrong size.
    [DefaultExecutionOrder(-500)]
    public sealed class Systems_MatchRoster : MonoBehaviour
    {
        [Tooltip("Character for the team-0 fighter (left). Leave empty to keep whatever the scene already has.")]
        [SerializeField] private Agent_CharacterDefinition _characterA;
        [Tooltip("Character for the team-1 fighter (right). Leave empty to keep whatever the scene already has.")]
        [SerializeField] private Agent_CharacterDefinition _characterB;

        private void Awake()
        {
            // A tournament match overrides the scene's own roster; a Quick Match
            // picker launch overrides it when no tournament is active.
            bool tournament = Systems_TournamentState.Active;
            bool quick = !tournament && Systems_MatchMode.QuickMatchActive;
            Agent_CharacterDefinition slotA = tournament ? Systems_TournamentState.CurrentA
                : (quick && Systems_MatchMode.QuickFighterA != null ? Systems_MatchMode.QuickFighterA : _characterA);
            Agent_CharacterDefinition slotB = tournament ? Systems_TournamentState.CurrentB
                : (quick && Systems_MatchMode.QuickFighterB != null ? Systems_MatchMode.QuickFighterB : _characterB);

            // A MIRROR match: both sides drew the same character asset.
            //
            // The BRACKET can no longer produce one: since 2026-10-04 it seeds every
            // fighter exactly once and fills the spare slots with byes. This stays
            // for EXHIBITION use — assign the same asset to both sides of this
            // component and the two fighters render the same colour with the same
            // face, and the scorebug reads "NICK 1 : 1 NICK", so nobody watching
            // can tell which side is which. (That was measured in a bracket final
            // on 2026-08-25, back when the draw seeded fighters twice.)
            //
            // Compared by REFERENCE, not by behaviorName: a mirror is the same
            // ScriptableObject instance on both sides, not two assets that happen
            // to agree.
            bool mirror = slotA != null && slotA == slotB;

            var agents = FindObjectsByType<Agent_Biped>(FindObjectsInactive.Include);
            for (int agentIndex = 0; agentIndex < agents.Length; agentIndex++)
            {
                Agent_Biped agent = agents[agentIndex];
                Agent_CharacterDefinition wanted = agent.teamId == 0 ? slotA : slotB;
                if (wanted == null)
                {
                    continue;
                }
                Apply(agent, wanted);

                // Only side B moves, so the fighter a player already recognises keeps
                // its own colour and name and the CHALLENGER is the one marked.
                if (mirror && agent.teamId != 0)
                {
                    MarkMirrorSide(agent, wanted);
                }
            }

            if (tournament && FindAnyObjectByType<Systems_TournamentReporter>() == null)
            {
                var go = new GameObject("TournamentReporter");
                go.transform.SetParent(transform, false);
                go.AddComponent<Systems_TournamentReporter>();
            }

            // The reporter used to call this from its own Start, and nothing
            // ordered that Start against the manager's. Whoever spawns the
            // reporter is the component that KNOWS this is not an exhibition, and
            // this one runs at -500 — before every Awake and every Start in the
            // scene — so setting it here makes `_bracketBout` true from the first
            // frame instead of "reliably by the time a match has been decided".
            // Both `Update`'s tap-to-continue and the result card's buttons can
            // therefore trust it unconditionally.
            if (tournament)
            {
                var manager = FindAnyObjectByType<Systems_GameMatchManager>();
                if (manager != null)
                {
                    manager.MarkBracketBout();
                }
            }
        }

        private static void Apply(Agent_Biped agent, Agent_CharacterDefinition character)
        {
            agent.character = character;
            // The brain travels with the character; clear any scene-serialized
            // model so Agent_Biped picks up the character's own inferenceModel.
            agent.inferenceModel = null;

            // Without a model the agent has no policy and simply collapses as a
            // ragdoll, with nothing in the log to explain why.
            //
            // Unconditional again since 2026-10-04. It carried a `useBot` exemption
            // while the roster held a hand-coded heuristic fighter that needed no
            // ONNX; that fighter was removed at the user's request and every entry
            // is an RL-trained brain now, so a missing model is always a fault.
            if (character.inferenceModel == null)
            {
                Debug.LogError($"Systems_MatchRoster: character '{character.behaviorName}' has no " +
                               $"inferenceModel — {agent.name} will have no brain and will not fight. " +
                               "Deploy a trained ONNX to that character asset.");
            }

            Agent_BipedBody body = agent.GetComponent<Agent_BipedBody>();
            if (body != null)
            {
                body.character = character;
            }
        }

        /// Makes the second side of a mirror match tellable from the first.
        ///
        /// Runs BEFORE `Agent_BipedBody.Awake` (this component is at -500), which is
        /// the only window in which the colour override lands — the body reads its
        /// colour once, while building the ragdoll, and every part's SpriteRenderer
        /// is tinted from it there.
        ///
        /// The shift is a HUE ROTATION rather than a fixed second colour, so it works
        /// for whichever fighter drew itself: a fixed "mirror blue" would collide
        /// with Nick's own blue in exactly the case that matters most. Saturation and
        /// value are pinned near the original so the challenger still reads as a lit
        /// body under the same rig rather than a flat swatch.
        private static void MarkMirrorSide(Agent_Biped agent, Agent_CharacterDefinition character)
        {
            Color.RGBToHSV(character.teamColor, out float h, out float s, out float v);
            Color shifted = Color.HSVToRGB(Mathf.Repeat(h + MIRROR_HUE_SHIFT, 1f),
                                           Mathf.Clamp01(s * 0.92f),
                                           Mathf.Clamp01(v));

            Agent_BipedBody body = agent.GetComponent<Agent_BipedBody>();
            if (body != null)
            {
                body.teamColorOverride = shifted;
                // The outfit gets the same treatment, plus a darkening, because a
                // hue rotation cannot tell two identical grey sweatpants apart —
                // see Agent_BipedBody.GarmentColor.
                body.clothingMirrorShift = MIRROR_HUE_SHIFT;
            }

            // The scorebug, the result card and the DOMINANCE bar all read this
            // through Systems_GameMatchManager.AdoptCharacterIdentity.
            agent.displayNameOverride = character.behaviorName + " II";

            Systems_Log.Info($"[ROSTER] mirror match — side B recoloured and renamed " +
                             $"'{agent.displayNameOverride}' so the two sides are tellable apart.");
        }

        /// Far enough round the wheel to be unmistakable at a glance, short of the
        /// complement — which on a warm fighter lands on a sickly green.
        private const float MIRROR_HUE_SHIFT = 0.38f;
    }
}
