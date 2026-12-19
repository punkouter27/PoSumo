using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo
{
    /// Dynamic, zero-layout-shift UI Toolkit Roster Grid (Sections 5.3.1, 5.3.2, 5.3.3).
    /// Populates from validated fighter manifests, renders distinct accessible empty-slot states
    /// (`Unassigned`, `Locked`, `Loading`), and displays live metadata (Elo badge, archetype,
    /// status, and load-validation state) inside fixed-size responsive cards.
    /// <summary>
    /// Planned-feature module (currently test-only; live grid is built by <see cref="Systems_TournamentBracket"/>).
    /// </summary>
    public sealed class Systems_DynamicRosterGrid
    {
        public enum SlotState
        {
            Occupied = 0,
            Unassigned = 1,
            Locked = 2,
            Loading = 3,
        }

        public enum LoadValidationState
        {
            Valid = 0,
            BorrowedBrain = 1,
            MissingModel = 2,
        }

        public sealed class SlotDescriptor
        {
            public SlotState State = SlotState.Unassigned;
            public string AgentId = string.Empty;
            public string DisplayName = string.Empty;
            public string Archetype = "Balanced";
            public double Elo = Systems_EloCalculator.BASE_RATING;
            public string StatusLabel = "READY";
            public LoadValidationState Validation = LoadValidationState.Valid;
        }

        public const float SLOT_WIDTH_PX = 164f;
        public const float SLOT_HEIGHT_PX = 92f;

        public VisualElement Root { get; }
        public IReadOnlyList<VisualElement> SlotElements => _slots;

        private readonly List<VisualElement> _slots = new List<VisualElement>();

        public Systems_DynamicRosterGrid(int totalSlots = 8)
        {
            Root = new VisualElement { name = "DynamicRosterGrid" };
            Root.style.flexDirection = FlexDirection.Row;
            Root.style.flexWrap = Wrap.Wrap;
            Root.style.justifyContent = Justify.FlexStart;
            Root.style.alignContent = Align.FlexStart;

            int count = Mathf.Max(1, totalSlots);
            for (int i = 0; i < count; i++)
            {
                VisualElement card = BuildFixedSlotCard(i);
                _slots.Add(card);
                Root.Add(card);
            }
        }

        /// Populates the grid from descriptors without adding/removing DOM nodes or altering slot
        /// dimensions (strict zero layout shift).
        public void Populate(IReadOnlyList<SlotDescriptor> descriptors)
        {
            for (int i = 0; i < _slots.Count; i++)
            {
                SlotDescriptor desc = (descriptors != null && i < descriptors.Count && descriptors[i] != null)
                    ? descriptors[i]
                    : new SlotDescriptor { State = SlotState.Unassigned };
                BindSlot(_slots[i], desc, i);
            }
        }

        /// Builds validated descriptors directly from PoSumo's `Agent_CharacterDefinition` manifest array.
        public static List<SlotDescriptor> FromManifest(
            IReadOnlyList<Agent_CharacterDefinition> roster,
            Systems_MatchLedgerStore.LedgerDocument ledger = null,
            int totalSlots = 8)
        {
            var list = new List<SlotDescriptor>(Mathf.Max(totalSlots, roster?.Count ?? 0));
            int count = roster != null ? roster.Count : 0;
            for (int i = 0; i < count; i++)
            {
                Agent_CharacterDefinition def = roster[i];
                if (def == null)
                {
                    list.Add(new SlotDescriptor { State = SlotState.Unassigned });
                    continue;
                }

                string id = string.IsNullOrEmpty(def.behaviorName) ? def.name : def.behaviorName;
                double elo = Systems_EloCalculator.BASE_RATING;
                if (ledger != null)
                {
                    Systems_MatchLedgerStore.AgentLedgerEntry entry = ledger.agents.Find(
                        a => string.Equals(a.agentId, id, StringComparison.OrdinalIgnoreCase));
                    if (entry != null) elo = entry.elo;
                }

                LoadValidationState val = def.inferenceModel == null
                    ? LoadValidationState.MissingModel
                    : (!string.IsNullOrEmpty(def.borrowedBrainFrom)
                        ? LoadValidationState.BorrowedBrain
                        : LoadValidationState.Valid);

                string archetype = def.massScale >= 1.25f ? "Heavyweight"
                    : (def.massScale <= 0.92f ? "Agile" : "Balanced");

                list.Add(new SlotDescriptor
                {
                    State = SlotState.Occupied,
                    AgentId = id,
                    DisplayName = id.ToUpperInvariant(),
                    Archetype = archetype,
                    Elo = elo,
                    StatusLabel = val == LoadValidationState.MissingModel ? "NO BRAIN" : "READY",
                    Validation = val,
                });
            }

            while (list.Count < totalSlots)
            {
                list.Add(new SlotDescriptor { State = SlotState.Unassigned });
            }
            return list;
        }

        private static VisualElement BuildFixedSlotCard(int index)
        {
            var card = new VisualElement { name = $"RosterSlot_{index}" };
            // Fixed dimensions guarantee zero layout shift when transitioning Loading -> Occupied.
            card.style.width = SLOT_WIDTH_PX;
            card.style.minWidth = SLOT_WIDTH_PX;
            card.style.height = SLOT_HEIGHT_PX;
            card.style.minHeight = SLOT_HEIGHT_PX;
            card.style.marginRight = 8f;
            card.style.marginBottom = 8f;
            card.style.paddingLeft = 10f;
            card.style.paddingRight = 10f;
            card.style.paddingTop = 8f;
            card.style.paddingBottom = 8f;
            card.style.borderTopLeftRadius = 8f;
            card.style.borderTopRightRadius = 8f;
            card.style.borderBottomLeftRadius = 8f;
            card.style.borderBottomRightRadius = 8f;
            card.style.borderLeftWidth = 1f;
            card.style.borderRightWidth = 1f;
            card.style.borderTopWidth = 1f;
            card.style.borderBottomWidth = 1f;
            card.style.flexDirection = FlexDirection.Column;
            card.style.justifyContent = Justify.SpaceBetween;

            var topRow = new VisualElement { name = "TopRow" };
            topRow.style.flexDirection = FlexDirection.Row;
            topRow.style.justifyContent = Justify.SpaceBetween;

            var title = new Label { name = "SlotTitle" };
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.fontSize = 13f;

            var eloBadge = new Label { name = "EloBadge" };
            eloBadge.style.fontSize = 11f;
            eloBadge.style.paddingLeft = 5f;
            eloBadge.style.paddingRight = 5f;
            eloBadge.style.borderTopLeftRadius = 4f;
            eloBadge.style.borderTopRightRadius = 4f;
            eloBadge.style.borderBottomLeftRadius = 4f;
            eloBadge.style.borderBottomRightRadius = 4f;

            topRow.Add(title);
            topRow.Add(eloBadge);

            var archetype = new Label { name = "SlotArchetype" };
            archetype.style.fontSize = 11f;

            var footer = new Label { name = "SlotStatus" };
            footer.style.fontSize = 10f;

            card.Add(topRow);
            card.Add(archetype);
            card.Add(footer);
            return card;
        }

        private static void BindSlot(VisualElement card, SlotDescriptor desc, int index)
        {
            Label title = card.Q<Label>("SlotTitle");
            Label elo = card.Q<Label>("EloBadge");
            Label arch = card.Q<Label>("SlotArchetype");
            Label status = card.Q<Label>("SlotStatus");

            Color bg, border, fg, muted, badgeBg;
            switch (desc.State)
            {
                case SlotState.Locked:
                    bg = new Color(0.08f, 0.10f, 0.15f, 0.95f);
                    border = new Color(0.26f, 0.28f, 0.36f, 1f);
                    fg = new Color(0.65f, 0.70f, 0.80f, 1f);
                    muted = new Color(0.50f, 0.55f, 0.65f, 1f);
                    badgeBg = new Color(0.18f, 0.20f, 0.28f, 1f);
                    title.text = "LOCKED";
                    elo.text = "--";
                    arch.text = "Unlock via tournament";
                    status.text = "STATE: LOCKED";
                    card.tooltip = $"Slot {index + 1}: Locked fighter slot";
                    break;
                case SlotState.Loading:
                    bg = new Color(0.10f, 0.14f, 0.24f, 0.95f);
                    border = new Color(0.39f, 0.40f, 0.95f, 1f);
                    fg = new Color(0.90f, 0.92f, 0.98f, 1f);
                    muted = new Color(0.66f, 0.72f, 0.88f, 1f);
                    badgeBg = new Color(0.24f, 0.26f, 0.55f, 1f);
                    title.text = "LOADING...";
                    elo.text = "...";
                    arch.text = "Streaming manifest";
                    status.text = "STATE: LOADING";
                    card.tooltip = $"Slot {index + 1}: Loading fighter asset";
                    break;
                case SlotState.Unassigned:
                    bg = new Color(0.06f, 0.08f, 0.13f, 0.90f);
                    border = new Color(0.20f, 0.24f, 0.32f, 1f);
                    fg = new Color(0.62f, 0.67f, 0.76f, 1f);
                    muted = new Color(0.46f, 0.52f, 0.62f, 1f);
                    badgeBg = new Color(0.14f, 0.17f, 0.24f, 1f);
                    title.text = "BYE / OPEN";
                    elo.text = "BYE";
                    arch.text = "Unassigned slot";
                    status.text = "STATE: UNASSIGNED";
                    card.tooltip = $"Slot {index + 1}: Unassigned roster slot";
                    break;
                default:
                    bg = new Color(0.09f, 0.12f, 0.19f, 0.98f);
                    border = desc.Validation == LoadValidationState.MissingModel
                        ? new Color(0.86f, 0.28f, 0.28f, 1f)
                        : new Color(0.39f, 0.40f, 0.95f, 0.9f);
                    fg = new Color(0.90f, 0.91f, 0.95f, 1f); // #e6e9f2 (>= 4.5:1 contrast)
                    muted = new Color(0.60f, 0.64f, 0.71f, 1f); // #9aa3b5
                    badgeBg = new Color(0.22f, 0.25f, 0.54f, 1f);
                    title.text = string.IsNullOrEmpty(desc.DisplayName) ? desc.AgentId : desc.DisplayName;
                    elo.text = $"ELO {Mathf.RoundToInt((float)desc.Elo)}";
                    arch.text = desc.Archetype;
                    string valTag = desc.Validation == LoadValidationState.Valid ? "VALID"
                        : (desc.Validation == LoadValidationState.BorrowedBrain ? "BORROWED" : "MISSING");
                    status.text = $"{desc.StatusLabel} · {valTag}";
                    card.tooltip = $"{title.text} ({desc.Archetype}) — ELO {Mathf.RoundToInt((float)desc.Elo)}, {valTag}";
                    break;
            }

            card.style.backgroundColor = bg;
            card.style.borderLeftColor = border;
            card.style.borderRightColor = border;
            card.style.borderTopColor = border;
            card.style.borderBottomColor = border;
            title.style.color = fg;
            elo.style.color = fg;
            elo.style.backgroundColor = badgeBg;
            arch.style.color = muted;
            status.style.color = muted;
        }
    }
}
