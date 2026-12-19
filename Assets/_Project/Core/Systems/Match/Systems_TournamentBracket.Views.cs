using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace PoSumo
{
    public sealed partial class Systems_TournamentBracket : MonoBehaviour
    {
        /// Builds the columns, from each half's quarterfinal seeds through the
        /// semifinal winners to the final in the center.
        /// Each column spreads its chips with SpaceAround inside the same height,
        /// which puts every winner chip EXACTLY between the two chips that feed it
        /// (chip j of an n-chip column sits at (j+0.5)/n of the height, the mean of
        /// chips 2j and 2j+1 of the 2n-chip column beside it) — the bracket reads
        /// as a tree with no connector lines to compute.
        private void BuildTree()
        {
            int rounds = Systems_TournamentState.ROUND_COUNT;
            int half = Systems_TournamentState.SEED_COUNT / 2;

            _tree = Systems_UiKit.Column();
            _tree.style.flexGrow = 1;
            _tree.style.minHeight = 0;
            _paneBracket.Add(_tree);

            VisualElement headers = Systems_UiKit.Row();
            headers.style.marginBottom = Systems_UiKit.SPACE_1;
            _tree.Add(headers);

            VisualElement body = Systems_UiKit.Row(Align.Stretch);
            body.style.flexGrow = 1;
            body.style.minHeight = 0;
            _tree.Add(body);

            // LEFT half, outermost column first.
            for (int round = 0; round < rounds - 1; round++)
            {
                headers.Add(TreeHeader(ShortRound(round)));
                body.Add(TreeColumn(round, leftSide: true, half));
            }

            headers.Add(TreeHeader("FINAL"));
            body.Add(CentreColumn());

            // RIGHT half, innermost column first, so the outer seeds end at the edge.
            for (int round = rounds - 2; round >= 0; round--)
            {
                headers.Add(TreeHeader(ShortRound(round)));
                body.Add(TreeColumn(round, leftSide: false, half));
            }
        }

        private static string ShortRound(int round)
        {
            int fromEnd = Systems_TournamentState.ROUND_COUNT - 1 - round;
            switch (fromEnd)
            {
                case 1: return "SF";
                case 2: return "QF";
                default: return "R" + (Systems_TournamentState.SEED_COUNT >> round);
            }
        }

        private static Label TreeHeader(string text)
        {
            Label label = Systems_UiKit.Caption(text, TREE_FONT_ELO, Systems_UiKit.TextLow, true);
            label.style.flexGrow = 1;
            label.style.flexBasis = 0;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            return label;
        }

        /// One column of one half. Round 0 is the SEEDS (draggable); later rounds
        /// show the winners of the round before.
        private VisualElement TreeColumn(int round, bool leftSide, int half)
        {
            VisualElement column = Systems_UiKit.Column(Align.Stretch);
            column.style.flexGrow = 1;
            column.style.flexBasis = 0;
            column.style.justifyContent = Justify.SpaceAround;
            column.style.paddingLeft = 1;
            column.style.paddingRight = 1;

            if (round == 0)
            {
                int firstSeed = leftSide ? 0 : half;
                for (int seed = firstSeed; seed < firstSeed + half; seed++)
                {
                    column.Add(MakeTreeSeedSlot(seed));
                }
                return column;
            }

            // Winners of the PREVIOUS round, restricted to this half.
            int previous = round - 1;
            int firstMatch = Systems_TournamentState.FirstMatchOfRound(previous);
            int count = Systems_TournamentState.MatchesInRound(previous);
            int start = leftSide ? firstMatch : firstMatch + count / 2;
            for (int match = start; match < start + count / 2; match++)
            {
                column.Add(MakeTreeWinnerSlot(match, TREE_FACE));
            }
            return column;
        }

        /// The centre: both finalists, and the champion under a gold caption.
        private VisualElement CentreColumn()
        {
            int final = Systems_TournamentState.FINAL_MATCH;
            int semiFirst = Systems_TournamentState.FirstMatchOfRound(Systems_TournamentState.ROUND_COUNT - 2);

            VisualElement column = Systems_UiKit.Column(Align.Stretch);
            column.style.flexGrow = 1.25f;
            column.style.flexBasis = 0;
            column.style.justifyContent = Justify.Center;
            column.style.paddingLeft = 2;
            column.style.paddingRight = 2;

            column.Add(MakeTreeWinnerSlot(semiFirst, TREE_FACE));
            Label versus = Systems_UiKit.Text("v", TREE_FONT_NAME, Systems_UiKit.TextLow);
            versus.style.unityTextAlign = TextAnchor.MiddleCenter;
            column.Add(versus);
            column.Add(MakeTreeWinnerSlot(semiFirst + 1, TREE_FACE));

            Label caption = Systems_UiKit.Caption("CHAMPION", TREE_FONT_ELO, Systems_UiKit.Gold, true);
            caption.style.unityTextAlign = TextAnchor.MiddleCenter;
            caption.style.marginTop = Systems_UiKit.SPACE_4;
            column.Add(caption);
            VisualElement champion = MakeTreeWinnerSlot(final, TREE_FACE_CHAMPION);
            champion.style.borderTopWidth = 2;
            champion.style.borderBottomWidth = 2;
            champion.style.borderLeftWidth = 2;
            champion.style.borderRightWidth = 2;
            champion.style.borderTopColor = Systems_UiKit.Gold;
            champion.style.borderBottomColor = Systems_UiKit.Gold;
            champion.style.borderLeftColor = Systems_UiKit.Gold;
            champion.style.borderRightColor = Systems_UiKit.Gold;
            column.Add(champion);
            return column;
        }

        private VisualElement MakeTreeSeedSlot(int seedIndex)
        {
            VisualElement slot = MakeTreeChip(TREE_FACE);
            slot.userData = seedIndex;
            _seedSlots.Add(slot);
            int captured = seedIndex;
            slot.RegisterCallback<PointerDownEvent>(evt =>
                BeginDrag(evt, captured, Systems_TournamentState.GetSeed(captured)));
            return slot;
        }

        /// Several chips show the SAME match (a semifinal winner is also a
        /// finalist), so `_winnerSlots` holds one entry per CHIP and Refresh reads
        /// each chip's match from its userData. Keying by match would orphan the
        /// duplicate and it would never repaint.
        private VisualElement MakeTreeWinnerSlot(int matchIndex, int faceSize)
        {
            VisualElement slot = MakeTreeChip(faceSize);
            slot.userData = matchIndex;
            _winnerSlots.Add(slot);
            return slot;
        }

        /// Portrait over name over Elo. Children: [0] face, [1] name, [2] Elo.
        private static VisualElement MakeTreeChip(int faceSize)
        {
            VisualElement chip = Systems_UiKit.Column(Align.Center);
            chip.style.flexShrink = 0;
            chip.style.paddingTop = 2;
            chip.style.paddingBottom = 2;
            chip.style.marginTop = 1;
            chip.style.marginBottom = 1;
            chip.style.backgroundColor = Systems_UiKit.Chip;
            chip.style.overflow = Overflow.Hidden;
            chip.Round(Systems_UiKit.RADIUS_SM);
            chip.style.borderLeftWidth = 0;

            var face = new VisualElement();
            face.style.width = faceSize;
            face.style.height = faceSize;
            face.style.flexShrink = 0;
            face.Round(faceSize / 2);
            face.NoPick();
            chip.Add(face);

            Label name = Systems_UiKit.Text("", TREE_FONT_NAME, Systems_UiKit.TextHi, true);
            name.style.unityTextAlign = TextAnchor.MiddleCenter;
            name.NoPick();
            chip.Add(name);

            Label elo = Systems_UiKit.Text("", TREE_FONT_ELO, Systems_UiKit.TextLow);
            elo.style.unityTextAlign = TextAnchor.MiddleCenter;
            elo.NoPick();
            chip.Add(elo);
            return chip;
        }

        /// Repaint one tree chip in place (rebuilding would lose its drag callback).
        /// `match` is the decided match a WINNER chip reports, for its Elo gain; -1
        /// for a seed chip.
        private static void ApplyTreeChip(VisualElement chip, Agent_CharacterDefinition character,
                                          string emptyLabel, int match)
        {
            chip.style.opacity = character != null ? 1f : 0.5f;
            VisualElement face = chip[0];
            var name = (Label)chip[1];
            var elo = (Label)chip[2];

            face.style.backgroundColor = character != null && character.headSprite == null
                ? character.teamColor
                : (character != null ? Color.clear : new Color(0.25f, 0.23f, 0.24f));
            face.style.backgroundImage = character != null && character.headSprite != null
                ? new StyleBackground(character.headSprite)
                : new StyleBackground();
            name.text = ChipName(character, emptyLabel);
            name.style.color = character != null ? character.teamColor : Systems_UiKit.TextLow;

            if (character == null)
            {
                elo.text = string.Empty;
                return;
            }
            int rating = Mathf.RoundToInt(Systems_TournamentElo.Get(character.behaviorName));
            float gained = match >= 0 && Systems_TournamentState.WasBout(match)
                ? Systems_TournamentState.EloDelta(match) : 0f;
            elo.text = gained > 0.5f ? $"{rating} +{Mathf.RoundToInt(gained)}" : rating.ToString();
            elo.style.color = gained > 0.5f ? Systems_UiKit.Good : Systems_UiKit.TextLow;
        }


        /// The main-menu 2x4 grid: tile (row r, column c) is seed r*4+c+1, so the
        /// top row is the four top seeds. A tile shows the seed number, face, name
        /// and tournament Elo; a slot with nobody in it is a BYE tile. Built once,
        /// repainted by Refresh (seeding, a swap, a result all move it).
        private void BuildGrid()
        {
            _gridTiles.Clear();
            Label caption = Systems_UiKit.Caption("8 SLOTS · SEEDED BY TOURNAMENT ELO",
                                                  Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow, true);
            caption.style.unityTextAlign = TextAnchor.MiddleCenter;
            caption.style.marginBottom = Systems_UiKit.SPACE_2;
            _paneGrid.Add(caption);

            VisualElement grid = Systems_UiKit.Column(Align.Stretch);
            grid.style.flexGrow = 1;
            grid.style.minHeight = 0;
            _paneGrid.Add(grid);
            for (int row = 0; row < Systems_TournamentState.SEED_COUNT / GRID_SIDE; row++)
            {
                VisualElement line = Systems_UiKit.Row(Align.Stretch);
                line.style.flexGrow = 1;
                line.style.flexBasis = 0;
                grid.Add(line);
                for (int column = 0; column < GRID_SIDE; column++)
                {
                    line.Add(MakeGridTile(row * GRID_SIDE + column + 1));
                }
            }
        }

        /// Children: [0] seed number, [1] face, [2] name, [3] Elo. userData = seed.
        private VisualElement MakeGridTile(int seed)
        {
            VisualElement tile = Systems_UiKit.Column(Align.Center);
            tile.userData = seed;
            tile.style.flexGrow = 1;
            tile.style.flexBasis = 0;
            tile.style.justifyContent = Justify.Center;
            tile.style.marginLeft = 2;
            tile.style.marginRight = 2;
            tile.style.marginTop = 2;
            tile.style.marginBottom = 2;
            tile.style.backgroundColor = Systems_UiKit.Chip;
            tile.style.overflow = Overflow.Hidden;
            tile.Round(Systems_UiKit.RADIUS_SM);

            Label number = Systems_UiKit.Caption("#" + seed, TREE_FONT_ELO, Systems_UiKit.TextLow, true);
            number.NoPick();
            tile.Add(number);

            var face = new VisualElement();
            face.style.width = GRID_FACE;
            face.style.height = GRID_FACE;
            face.style.flexShrink = 0;
            face.Round(GRID_FACE / 2);
            face.NoPick();
            tile.Add(face);

            Label name = Systems_UiKit.Text("", TREE_FONT_NAME + 2, Systems_UiKit.TextHi, true);
            name.style.unityTextAlign = TextAnchor.MiddleCenter;
            name.NoPick();
            tile.Add(name);

            Label elo = Systems_UiKit.Text("", TREE_FONT_ELO, Systems_UiKit.TextLow);
            elo.style.unityTextAlign = TextAnchor.MiddleCenter;
            elo.NoPick();
            tile.Add(elo);

            _gridTiles.Add(tile);
            return tile;
        }

        private void RefreshGrid()
        {
            for (int tileIndex = 0; tileIndex < _gridTiles.Count; tileIndex++)
            {
                VisualElement tile = _gridTiles[tileIndex];
                int seed = (int)tile.userData;
                int slot = Systems_TournamentState.SlotOfSeed(seed);
                Agent_CharacterDefinition character = slot >= 0 ? Systems_TournamentState.GetSeed(slot) : null;
                VisualElement face = tile[1];
                var name = (Label)tile[2];
                var elo = (Label)tile[3];

                tile.style.opacity = character != null ? 1f : 0.5f;
                tile.style.borderTopWidth = character != null ? 3 : 0;
                tile.style.borderTopColor = character != null ? character.teamColor : Systems_UiKit.Chip;
                face.style.backgroundColor = character != null && character.headSprite == null
                    ? character.teamColor
                    : (character != null ? Color.clear : new Color(0.25f, 0.23f, 0.24f));
                face.style.backgroundImage = character != null && character.headSprite != null
                    ? new StyleBackground(character.headSprite)
                    : new StyleBackground();
                name.text = ChipName(character, EMPTY_BYE);
                name.style.color = character != null ? character.teamColor : Systems_UiKit.TextLow;
                elo.text = character != null
                    ? Mathf.RoundToInt(Systems_TournamentElo.Get(character.behaviorName)).ToString()
                    : string.Empty;
            }
        }

        /// Gold outline on the chips that ARE the current bout — its two seeds in
        /// the first round, or the two winner chips that feed it later on.
        private void HighlightCurrentBout()
        {
            int current = Systems_TournamentState.Active ? Systems_TournamentState.CurrentMatch : -1;
            int round = current >= 0 ? Systems_TournamentState.RoundOf(current) : -1;
            int feederA = -1;
            if (round > 0)
            {
                int first = Systems_TournamentState.FirstMatchOfRound(round);
                int previousFirst = Systems_TournamentState.FirstMatchOfRound(round - 1);
                feederA = previousFirst + (current - first) * 2;
            }

            for (int seedSlotIndex = 0; seedSlotIndex < _seedSlots.Count; seedSlotIndex++)
            {
                int seed = (int)_seedSlots[seedSlotIndex].userData;
                Outline(_seedSlots[seedSlotIndex], round == 0 && seed / 2 == current);
            }
            for (int winnerSlotIndex = 0; winnerSlotIndex < _winnerSlots.Count; winnerSlotIndex++)
            {
                VisualElement chip = _winnerSlots[winnerSlotIndex];
                int match = (int)chip.userData;
                if (match == Systems_TournamentState.FINAL_MATCH)
                {
                    continue;   // the champion chip keeps its own gold frame
                }
                // Each match's winner is drawn in exactly one column, so this
                // outlines exactly the two chips that feed the bout.
                Outline(chip, feederA >= 0 && (match == feederA || match == feederA + 1));
            }
        }

        private static void Outline(VisualElement chip, bool on)
        {
            float width = on ? 2f : 0f;
            chip.style.borderTopWidth = width;
            chip.style.borderBottomWidth = width;
            chip.style.borderLeftWidth = width;
            chip.style.borderRightWidth = width;
            if (on)
            {
                chip.style.borderTopColor = Systems_UiKit.Gold;
                chip.style.borderBottomColor = Systems_UiKit.Gold;
                chip.style.borderLeftColor = Systems_UiKit.Gold;
                chip.style.borderRightColor = Systems_UiKit.Gold;
            }
        }

        /// "MATT def. TONG  ·  ELO +16" for the bout just decided.
        private void RefreshBoutNews()
        {
            if (_boutNews == null)
            {
                return;
            }
            int match = Systems_TournamentState.LastDecidedMatch;
            if (match < 0 || !Systems_TournamentState.WasBout(match))
            {
                _boutNews.style.display = DisplayStyle.None;
                return;
            }
            Systems_TournamentState.GetEntrants(match, out Agent_CharacterDefinition a, out Agent_CharacterDefinition b);
            Agent_CharacterDefinition winner = Systems_TournamentState.GetWinner(match);
            Agent_CharacterDefinition loser = winner == a ? b : a;
            if (winner == null || loser == null)
            {
                _boutNews.style.display = DisplayStyle.None;
                return;
            }
            int delta = Mathf.RoundToInt(Systems_TournamentState.EloDelta(match));
            int winnerElo = Mathf.RoundToInt(Systems_TournamentElo.Get(winner.behaviorName));
            int loserElo = Mathf.RoundToInt(Systems_TournamentElo.Get(loser.behaviorName));
            _boutNews.text = $"{winner.behaviorName.ToUpperInvariant()} def. {loser.behaviorName.ToUpperInvariant()}"
                             + $"  ·  ELO +{delta} ({winnerElo})  /  -{delta} ({loserElo})";
            _boutNews.style.color = winner.teamColor;
            _boutNews.style.display = DisplayStyle.Flex;
        }

        // --- spotlight ------------------------------------------------------

        private void BuildSpotlight()
        {
            _spotlight = Systems_UiKit.ElevatedCard(
                Systems_UiKit.Elevation.Raised, Systems_UiKit.RADIUS_MD).NoPick();
            _spotlight.Pad(Systems_UiKit.SPACE_3, Systems_UiKit.SPACE_3);
            _spotlight.style.display = DisplayStyle.None;
            _paneBracket.Add(_spotlight);

            _spotlightCaption = Systems_UiKit.Caption("", Systems_UiKit.FONT_SMALL,
                                                      Systems_UiKit.Gold, true);
            _spotlightCaption.style.unityTextAlign = TextAnchor.MiddleCenter;
            _spotlightCaption.style.marginBottom = Systems_UiKit.SPACE_2;
            _spotlight.Add(_spotlightCaption);

            VisualElement row = Systems_UiKit.Row(Align.FlexStart);
            row.style.justifyContent = Justify.Center;
            row.style.flexShrink = 0;
            _spotlight.Add(row);

            row.Add(BuildSpotlightSide(0));
            _spotlightVs = Systems_UiKit.Text("v", Systems_UiKit.FONT_LEAD, Systems_UiKit.TextLow);
            _spotlightVs.style.flexShrink = 0;
            // Level with the faces, not with the whole column of text under them.
            _spotlightVs.style.marginTop = SPOTLIGHT_FACE / 2 - Systems_UiKit.FONT_LEAD / 2;
            row.Add(_spotlightVs);
            row.Add(BuildSpotlightSide(1));
        }

        /// One fighter in the spotlight: face over name over rank over record.
        /// Built once; RefreshSpotlight only writes text and style into it.
        private VisualElement BuildSpotlightSide(int side)
        {
            VisualElement column = Systems_UiKit.Column(Align.Center);
            // Equal shares, like the chips: with an `auto` basis the side holding
            // the longer name would push the "v" off centre.
            column.style.flexGrow = 1;
            column.style.flexBasis = 0;

            var face = new VisualElement();
            face.style.width = SPOTLIGHT_FACE;
            face.style.height = SPOTLIGHT_FACE;
            face.style.flexShrink = 0;
            face.Round(SPOTLIGHT_FACE / 2);
            column.Add(face);

            Label name = Systems_UiKit.Text("", Systems_UiKit.FONT_BODY, Systems_UiKit.TextHi, true);
            name.style.marginTop = Systems_UiKit.SPACE_1;
            column.Add(name);
            Label rank = Systems_UiKit.Text("", Systems_UiKit.FONT_MICRO, Systems_UiKit.TextMid);
            column.Add(rank);
            Label record = Systems_UiKit.Text("", Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow);
            column.Add(record);

            _spotlightSide[side] = column;
            _spotlightFace[side] = face;
            _spotlightName[side] = name;
            _spotlightRank[side] = rank;
            _spotlightRecord[side] = record;
            return column;
        }

        /// Decides what the spotlight says, then lets FitSpotlight decide whether
        /// there is room to say it.
        private void RefreshSpotlight()
        {
            if (_spotlight == null)
            {
                return;
            }

            if (Systems_TournamentState.IsComplete)
            {
                _spotlightWanted = true;
                _spotlightCaption.text = "CHAMPION";
                FillSpotlightSide(0, Systems_TournamentState.Champion, true);
                ShowSpotlightSideB(false);
            }
            else if (Systems_TournamentState.Active)
            {
                int match = Systems_TournamentState.CurrentMatch;
                Systems_TournamentState.GetEntrants(match, out Agent_CharacterDefinition a,
                                                    out Agent_CharacterDefinition b);
                _spotlightWanted = a != null && b != null;
                _spotlightCaption.text = "NEXT BOUT  ·  " + Systems_TournamentState.RoundName(match);
                FillSpotlightSide(0, a, false);
                FillSpotlightSide(1, b, false);
                ShowSpotlightSideB(true);
            }
            else
            {
                // Seeding: the palette is up, and that is what this height is for.
                _spotlightWanted = false;
            }
            FitSpotlight();
        }

        private void ShowSpotlightSideB(bool show)
        {
            DisplayStyle display = show ? DisplayStyle.Flex : DisplayStyle.None;
            _spotlightSide[1].style.display = display;
            _spotlightVs.style.display = display;
        }

        private void FillSpotlightSide(int side, Agent_CharacterDefinition character, bool withTitles)
        {
            if (character == null)
            {
                return;
            }
            VisualElement face = _spotlightFace[side];
            if (character.headSprite != null)
            {
                face.style.backgroundImage = new StyleBackground(character.headSprite);
                face.style.backgroundColor = Color.clear;
            }
            else
            {
                face.style.backgroundImage = new StyleBackground();
                face.style.backgroundColor = character.teamColor;
            }
            _spotlightName[side].text = character.behaviorName.ToUpperInvariant();
            _spotlightName[side].style.color = character.teamColor;

            // Read-only: Get hands back the live record, nothing is written here.
            Systems_CareerStats.Record record = Systems_CareerStats.Get(character.behaviorName);
            _spotlightRank[side].text = Systems_CareerLadder.NameFor(record);
            // TOURNAMENT Elo here — this is the bracket screen. The career W-L
            // and rank stay beside it; the career Elo is on the RECORD tab.
            string line = $"{record.matchWins}W-{record.matchLosses}L  ·  "
                          + $"ELO {Systems_TournamentElo.Get(character.behaviorName):F0}";
            if (withTitles)
            {
                int titles = Systems_TournamentElo.Titles(character.behaviorName);
                line += titles == 1 ? "  ·  1 TITLE" : $"  ·  {titles} TITLES";
            }
            if (character.IsPlaceholder)
            {
                line += "  ·  PLACEHOLDER";
            }
            _spotlightRecord[side].text = line;
        }

        private void OnBracketPaneGeometry(GeometryChangedEvent evt) => FitSpotlight();

        /// Shows the spotlight when it is wanted AND the pane has the height for
        /// it; hides it otherwise.
        ///
        /// The room is measured from the OTHER blocks, never from the spotlight
        /// itself, so its own appearing cannot change the answer — a fit test that
        /// includes the thing being fitted flips on and off every layout pass.
        private void FitSpotlight()
        {
            if (_spotlight == null || _paneBracket == null)
            {
                return;
            }
            bool fits = false;
            if (_spotlightWanted)
            {
                float used = 0f;
                bool measured = true;
                for (int childIndex = 0; childIndex < _paneBracket.childCount; childIndex++)
                {
                    VisualElement child = _paneBracket[childIndex];
                    // The INLINE display, not the resolved one: Refresh has just
                    // written it and the resolved value still describes the last
                    // layout pass.
                    if (child == _spotlight || child.style.display == DisplayStyle.None)
                    {
                        continue;
                    }
                    float height = child.layout.height;
                    if (float.IsNaN(height))
                    {
                        measured = false;   // not laid out yet; a later event will be
                        break;
                    }
                    used += height;
                }
                float available = _paneBracket.contentRect.height;
                fits = measured && !float.IsNaN(available)
                       && available - used >= SPOTLIGHT_HEIGHT + Systems_UiKit.SPACE_4;
            }

            // Share the free height only when some exists (see BuildUi). Measured
            // over the blocks WITHOUT the spotlight, like the test above: the
            // spotlight is only ever shown when it leaves slack behind it.
            float stacked = 0f;
            bool known = true;
            for (int childIndex = 0; childIndex < _paneBracket.childCount; childIndex++)
            {
                VisualElement child = _paneBracket[childIndex];
                if (child == _spotlight || child.style.display == DisplayStyle.None)
                {
                    continue;
                }
                if (float.IsNaN(child.layout.height))
                {
                    known = false;
                    break;
                }
                stacked += child.layout.height;
            }
            float paneHeight = _paneBracket.contentRect.height;
            bool slack = known && !float.IsNaN(paneHeight) && paneHeight - stacked > 1f;
            Justify justify = slack ? Justify.SpaceEvenly : Justify.FlexStart;
            if (_paneBracket.style.justifyContent != justify)
            {
                _paneBracket.style.justifyContent = justify;
            }

            DisplayStyle wanted = fits ? DisplayStyle.Flex : DisplayStyle.None;
            if (_spotlight.style.display != wanted)
            {
                _spotlight.style.display = wanted;
                if (fits)
                {
                    _spotlight.FadeIn();
                }
            }
        }

        /// A fighter chip: face sprite when the character has one, otherwise a
        /// colour block (Standard ships without face art), plus the name.
        ///
        /// Elastic: it takes an equal share of whatever its row has left after the
        /// separators, down to SLOT_SIZE. flexBasis 0 is what makes the shares
        /// EQUAL — with the default `auto` basis the row would divide only the
        /// slack, and a chip holding "STANDARD" would end up wider than one holding
        /// "KIM". Use MakeGhostChip for the drag ghost, which has no row.
        private static VisualElement MakeChip(Agent_CharacterDefinition character)
        {
            VisualElement chip = Systems_UiKit.Row();
            chip.style.flexGrow = 1;
            chip.style.flexBasis = 0;
            chip.style.minWidth = SLOT_SIZE;
            // Still comfortably over TOUCH_MIN (44): these are drag handles, not
            // just labels. But 66 -> 48: with the ScrollView gone the palette and
            // ALL THREE round cards share one viewport, and at 4:3 (a 960pt
            // panel) the pre-seed stack measured ~66pt over the line at 66. The
            // chip shrinks so the screen does not overflow — the audit is what
            // says so, and this is the dial it pushed.
            chip.style.height = 48;
            chip.style.backgroundColor = Systems_UiKit.Chip;
            // Belt and braces against a name longer than the chip: clip it here
            // rather than let it spill over the neighbouring slot.
            chip.style.overflow = Overflow.Hidden;
            chip.Round(Systems_UiKit.RADIUS_SM);
            chip.style.borderLeftWidth = 4;
            chip.style.borderLeftColor = character != null ? character.teamColor : Systems_UiKit.Chip;
            chip.style.paddingLeft = Systems_UiKit.SPACE_1;

            // 38, tracking the 48pt chip (see CHIP height above): the portrait
            // gives up 8pt so the pre-seed stack fits one viewport, and the name
            // keeps its ~105pt for STANDARD at FONT_SMALL bold.
            var icon = new VisualElement();
            icon.style.width = 38;
            icon.style.height = 38;
            // The portrait is fixed furniture: it must never be the thing that
            // gives way when a long name overflows the chip. Without this the
            // name wins and the icon collapses to nothing.
            icon.style.flexShrink = 0;
            icon.Round(19);
            icon.style.backgroundColor = character != null
                ? character.teamColor
                : new Color(0.25f, 0.23f, 0.24f);
            if (character != null && character.headSprite != null)
            {
                icon.style.backgroundImage = new StyleBackground(character.headSprite);
                icon.style.backgroundColor = Color.clear;
            }
            chip.Add(icon);

            // FONT_SMALL, not a step up: "STANDARD" bold at 21pt needs ~110pt and
            // the chip only has ~165 after the 50pt portrait and its padding, so
            // the longest name on the roster clipped. The chip gained its emphasis
            // in HEIGHT instead, which costs nothing horizontally.
            Label name = Systems_UiKit.Text(
                ChipName(character, EMPTY_UNDECIDED),
                Systems_UiKit.FONT_SMALL,
                character != null ? character.teamColor : Systems_UiKit.TextLow,
                true);
            name.style.marginLeft = Systems_UiKit.SPACE_1;
            chip.Add(name);
            return chip;
        }

        /// What an EMPTY chip says. A seed slot with nobody in it is a BYE — a
        /// statement about the draw, and a drop target. A winner slot with nobody
        /// in it is simply not decided yet. They were both an em-dash while every
        /// slot always held a fighter; with byes in the draw the difference is the
        /// whole reading of the row ("MATT v BYE -> MATT").
        private const string EMPTY_BYE = "BYE";
        private const string EMPTY_UNDECIDED = "—";

        /// Chip label, with a brainless entrant marked as such.
        ///
        /// A character with no `inferenceModel` has no policy: it collapses as a
        /// ragdoll and its bouts are unrated. Presenting it in the palette and
        /// the draw with the same treatment as a trained fighter would tell the
        /// player it is a peer, and it is not. Nothing in the roster is like this
        /// today (the heuristic Bot entry this was written for was removed on
        /// 2026-10-04); it stays so a fighter whose model was never deployed is
        /// labelled rather than silently limp.
        ///
        /// The separator is the interpunct already used elsewhere on this screen
        /// ("CAREER · BANZUKE"), and the suffix is plain ASCII on purpose: this
        /// project ships no font asset, so an unsupported glyph draws as a box.
        /// The chip clips rather than spills if the suffix does not fit.
        private static string ChipName(Agent_CharacterDefinition character, string emptyLabel)
        {
            if (character == null)
            {
                return emptyLabel;
            }
            string label = character.behaviorName.ToUpperInvariant();
            return character.inferenceModel == null ? label + "  ·  DUMMY" : label;
        }

        /// The floating drag ghost. Absolutely positioned, so it is outside the
        /// flex flow entirely and has to carry a real width — MoveGhost centres it
        /// on the pointer against this same number.
        private static VisualElement MakeGhostChip(Agent_CharacterDefinition character)
        {
            VisualElement chip = MakeChip(character);
            chip.style.position = Position.Absolute;
            chip.style.flexGrow = 0;
            chip.style.width = SLOT_SIZE;
            chip.style.opacity = 0.85f;
            return chip;
        }

        // --- drag and drop -------------------------------------------------

        /// The draw can only be edited BEFORE a tournament starts.
        ///
        /// This used to test `Active` alone, but ReportWinner clears Active on the
        /// final — so a finished bracket became editable again. Dropping a fighter
        /// onto a quarterfinal then left the seed changed and the recorded winner
        /// untouched, giving rows like "STANDARD v NICK -> MATT" with a champion
        /// who was no longer in the draw.
        private static bool BracketLocked =>
            Systems_TournamentState.Active || Systems_TournamentState.IsComplete;

        private void BeginDrag(PointerDownEvent evt, int seedIndex, Agent_CharacterDefinition character)
        {
            if (BracketLocked) return;
            if (character == null) return;
            _dragging = true;
            _dragSeedIndex = seedIndex;
            _dragCharacter = character;
            RebuildGhost(character);
            MoveGhost(evt.position);
            _dragGhost.style.display = DisplayStyle.Flex;
            _root.CapturePointer(evt.pointerId);
            evt.StopPropagation();
        }

        private void RebuildGhost(Agent_CharacterDefinition character)
        {
            _root.Remove(_dragGhost);
            _dragGhost = MakeGhostChip(character);
            _root.Add(_dragGhost);
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            if (!_dragging) return;
            MoveGhost(evt.position);
        }

        private void MoveGhost(Vector3 position)
        {
            _dragGhost.style.left = position.x - SLOT_SIZE * 0.5f;
            // Half the chip height (48), so the ghost sits under the finger —
            // this was 27f, half of a 54pt chip that stopped existing long ago.
            _dragGhost.style.top = position.y - 24f;
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (!_dragging) return;
            _dragging = false;
            _dragGhost.style.display = DisplayStyle.None;
            _root.ReleasePointer(evt.pointerId);

            int target = SeedSlotUnder(evt.position);
            if (target >= 0)
            {
                if (_dragSeedIndex >= 0)
                {
                    Systems_TournamentState.SwapSeeds(_dragSeedIndex, target);
                }
                else
                {
                    // MOVES the fighter: every entrant is in the draw exactly
                    // once, so a palette drop relocates it and whatever was in
                    // the target (a fighter, or a bye) takes its old slot.
                    Systems_TournamentState.PlaceSeed(target, _dragCharacter);
                }
                Refresh();
            }
            _dragSeedIndex = -1;
            _dragCharacter = null;
        }

        private int SeedSlotUnder(Vector2 position)
        {
            for (int seedSlotIndex = 0; seedSlotIndex < _seedSlots.Count; seedSlotIndex++)
            {
                if (_seedSlots[seedSlotIndex].worldBound.Contains(position))
                {
                    return (int)_seedSlots[seedSlotIndex].userData;
                }
            }
            return -1;
        }

        // --- refresh / flow ------------------------------------------------

    }
}
