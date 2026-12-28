using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PoSumo
{
    /// Compact 8-fighter Tournament ELO leaderboard shown in the bracket's ELO tab.
    /// Reads live ratings and titles straight from Systems_TournamentElo (matching
    /// the numbers on the bracket chips) and W-L records from Systems_CareerStats.
    public sealed class Systems_CareerScreen
    {
        private const int COL_PLACE = 36;
        private const int COL_ELO = 76;
        private const int COL_RECORD = 78;
        private const int COL_TITLES = 64;

        private readonly Agent_CharacterDefinition[] _roster;
        private readonly VisualElement _view;

        private sealed class RowData
        {
            public string Name;
            public Color Color;
            public float Elo;
            public int Titles;
            public int Wins;
            public int Losses;
        }

        public Systems_CareerScreen(VisualElement host, Agent_CharacterDefinition[] roster = null)
        {
            _roster = roster;
            _view = Systems_UiKit.Column();
            _view.style.flexShrink = 0;
            host.Add(_view);
            Rebuild();
        }

        public void Rebuild()
        {
            _view.Clear();

            List<RowData> rows = BuildRows();
            if (rows.Count == 0)
            {
                _view.Add(Systems_UiKit.Caption("no fighters available",
                                                Systems_UiKit.FONT_BODY, Systems_UiKit.TextLow));
                return;
            }

            VisualElement card = Systems_UiKit.Card(Systems_UiKit.Ink, Systems_UiKit.RADIUS_SM);
            card.Pad(Systems_UiKit.SPACE_3, Systems_UiKit.SPACE_2);
            _view.Add(card);

            VisualElement header = Systems_UiKit.Row();
            header.style.paddingTop = 2;
            header.style.paddingBottom = Systems_UiKit.SPACE_1;
            header.style.borderBottomWidth = 1;
            header.style.borderBottomColor = Systems_UiKit.Track;
            header.Add(FixedCell("#", COL_PLACE, TextAnchor.MiddleLeft, Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow, true));
            header.Add(FlexNameCell("FIGHTER", Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow, true));
            header.Add(FixedCell("ELO", COL_ELO, TextAnchor.MiddleRight, Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow, true));
            header.Add(FixedCell("W-L", COL_RECORD, TextAnchor.MiddleRight, Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow, true));
            header.Add(FixedCell("TITLES", COL_TITLES, TextAnchor.MiddleRight, Systems_UiKit.FONT_MICRO, Systems_UiKit.TextLow, true));
            card.Add(header);

            for (int i = 0; i < rows.Count; i++)
            {
                RowData item = rows[i];
                bool leader = i == 0;

                VisualElement row = Systems_UiKit.Row();
                row.style.marginTop = 2;
                row.style.paddingTop = 4;
                row.style.paddingBottom = 4;

                row.Add(FixedCell($"#{i + 1}", COL_PLACE, TextAnchor.MiddleLeft,
                                  Systems_UiKit.FONT_SMALL, leader ? Systems_UiKit.Gold : Systems_UiKit.TextLow, leader));
                row.Add(FlexNameCell(item.Name.ToUpperInvariant(),
                                     Systems_UiKit.FONT_SMALL, item.Color, true));
                row.Add(FixedCell(Mathf.RoundToInt(item.Elo).ToString(), COL_ELO, TextAnchor.MiddleRight,
                                  Systems_UiKit.FONT_SMALL, Systems_UiKit.Gold, true));
                row.Add(FixedCell($"{item.Wins}-{item.Losses}", COL_RECORD, TextAnchor.MiddleRight,
                                  Systems_UiKit.FONT_SMALL, Systems_UiKit.TextMid, false));
                row.Add(FixedCell(item.Titles > 0 ? item.Titles.ToString() : "—", COL_TITLES, TextAnchor.MiddleRight,
                                  Systems_UiKit.FONT_SMALL, item.Titles > 0 ? Systems_UiKit.TextHi : Systems_UiKit.TextLow, false));
                card.Add(row);
            }
        }

        private List<RowData> BuildRows()
        {
            var rows = new List<RowData>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (_roster != null && _roster.Length > 0)
            {
                for (int i = 0; i < _roster.Length; i++)
                {
                    Agent_CharacterDefinition fighter = _roster[i];
                    if (fighter == null || string.IsNullOrEmpty(fighter.behaviorName)) continue;
                    if (!seen.Add(fighter.behaviorName)) continue;
                    Systems_CareerStats.Record rec = Systems_CareerStats.Get(fighter.behaviorName);
                    rows.Add(new RowData
                    {
                        Name = fighter.behaviorName,
                        Color = fighter.teamColor,
                        Elo = Systems_TournamentElo.Get(fighter.behaviorName),
                        Titles = Systems_TournamentElo.Titles(fighter.behaviorName),
                        Wins = rec.matchWins,
                        Losses = rec.matchLosses
                    });
                }
            }
            else
            {
                List<Systems_CareerStats.Record> ranked = Systems_CareerStats.Ranked();
                for (int i = 0; i < ranked.Count; i++)
                {
                    Systems_CareerStats.Record rec = ranked[i];
                    if (string.IsNullOrEmpty(rec.fighter) || !seen.Add(rec.fighter)) continue;
                    rows.Add(new RowData
                    {
                        Name = rec.fighter,
                        Color = Systems_UiKit.TextHi,
                        Elo = Systems_TournamentElo.Get(rec.fighter),
                        Titles = Systems_TournamentElo.Titles(rec.fighter),
                        Wins = rec.matchWins,
                        Losses = rec.matchLosses
                    });
                }
            }

            rows.Sort((a, b) =>
            {
                int eloCmp = b.Elo.CompareTo(a.Elo);
                if (eloCmp != 0) return eloCmp;
                int titleCmp = b.Titles.CompareTo(a.Titles);
                if (titleCmp != 0) return titleCmp;
                int winCmp = b.Wins.CompareTo(a.Wins);
                if (winCmp != 0) return winCmp;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            return rows;
        }

        private static Label FixedCell(string text, int width, TextAnchor align, int fontSize, Color color, bool bold)
        {
            Label label = Systems_UiKit.Text(text, fontSize, color, bold);
            label.style.width = width;
            label.style.flexShrink = 0;
            label.style.unityTextAlign = align;
            if (align == TextAnchor.MiddleRight)
            {
                label.style.marginLeft = Systems_UiKit.SPACE_2;
            }
            return label;
        }

        private static Label FlexNameCell(string text, int fontSize, Color color, bool bold)
        {
            Label label = Systems_UiKit.Text(text, fontSize, color, bold);
            label.style.flexGrow = 1;
            label.style.flexShrink = 1;
            label.style.overflow = Overflow.Hidden;
            label.style.unityTextAlign = TextAnchor.MiddleLeft;
            return label;
        }
    }
}
