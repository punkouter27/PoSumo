using NUnit.Framework;
using PoSumo;

namespace PoSumo.Tests
{
    public sealed class CareerLadderTests
    {
        private static Systems_CareerStats.Record Rated(float elo, int titles = 0)
        {
            return new Systems_CareerStats.Record
            {
                fighter = "Test",
                elo = elo,
                titles = titles,
                matchWins = 1,
            };
        }

        [Test]
        public void LadderFloorsAscendAndClamp()
        {
            for (int rungIndex = 1; rungIndex < Systems_CareerLadder.RungCount; rungIndex++)
            {
                Assert.Less(Systems_CareerLadder.RungAt(rungIndex - 1).EloFloor,
                            Systems_CareerLadder.RungAt(rungIndex).EloFloor,
                            $"rung {rungIndex} does not sit above rung {rungIndex - 1}");
            }
            Assert.AreEqual(Systems_CareerLadder.RungAt(0).Name, Systems_CareerLadder.RungAt(-5).Name);
            Assert.AreEqual(Systems_CareerLadder.RungAt(Systems_CareerLadder.RungCount - 1).Name, Systems_CareerLadder.RungAt(999).Name);
        }

        [Test]
        public void UnrankedCasesAreSafeAndNonNegative()
        {
            var record = new Systems_CareerStats.Record { fighter = "Test", elo = 1000f };
            Assert.AreEqual(Systems_CareerLadder.UNRANKED, Systems_CareerLadder.IndexFor(record));
            Assert.AreEqual("UNRANKED", Systems_CareerLadder.NameFor(record));
            Assert.AreEqual(Systems_CareerLadder.UNRANKED, Systems_CareerLadder.IndexFor(null));
            Assert.AreEqual("UNRANKED", Systems_CareerLadder.NameFor(null));

            float progress = Systems_CareerLadder.ProgressToNext(record, out string requirement);
            Assert.IsFalse(float.IsNaN(progress), "progress must never be NaN");
            Assert.AreEqual(0f, progress);
            Assert.IsNotNull(requirement);
            Assert.GreaterOrEqual(Systems_CareerLadder.EloToNext(record), 0);
        }

        [Test]
        public void RatingPlacementAndInclusiveFloors()
        {
            Assert.AreEqual("MAKUSHITA", Systems_CareerLadder.NameFor(Rated(1000f)));
            Assert.AreEqual(3, Systems_CareerLadder.IndexFor(Rated(1000f)));
            Assert.AreEqual("JURYO", Systems_CareerLadder.NameFor(Rated(1005f)));
            Assert.AreEqual("MAKUSHITA", Systems_CareerLadder.NameFor(Rated(1004.99f)));
            Assert.AreEqual("JONOKUCHI", Systems_CareerLadder.NameFor(Rated(1f)));
            Assert.AreEqual(0, Systems_CareerLadder.IndexFor(Rated(1f)));
        }

        [Test]
        public void TitleGatesRequireBothRatingAndTitles()
        {
            Assert.AreEqual("SEKIWAKE", Systems_CareerLadder.NameFor(Rated(1200f, titles: 0)));
            Assert.AreEqual("SEKIWAKE", Systems_CareerLadder.NameFor(Rated(1125f, titles: 0)));
            Assert.AreEqual("OZEKI", Systems_CareerLadder.NameFor(Rated(1125f, titles: 1)));
            Assert.AreEqual("OZEKI", Systems_CareerLadder.NameFor(Rated(1160f, titles: 1)));
            Assert.AreEqual("YOKOZUNA", Systems_CareerLadder.NameFor(Rated(1160f, titles: 2)));
            Assert.AreEqual("MAKUSHITA", Systems_CareerLadder.NameFor(Rated(1000f, titles: 5)));
        }

        [Test]
        public void ProgressIsFiniteAndCompleteAtTop()
        {
            for (float elo = 700f; elo <= 1400f; elo += 5f)
            {
                for (int titles = 0; titles <= 2; titles++)
                {
                    float progress = Systems_CareerLadder.ProgressToNext(Rated(elo, titles), out _);
                    Assert.IsFalse(float.IsNaN(progress), $"NaN at elo {elo}, titles {titles}");
                    Assert.GreaterOrEqual(progress, 0f);
                    Assert.LessOrEqual(progress, 1f);
                }
            }
            float top = Systems_CareerLadder.ProgressToNext(Rated(1400f, titles: 3), out string requirement);
            Assert.AreEqual(1f, top);
            Assert.IsNull(requirement);
            Assert.AreEqual(0, Systems_CareerLadder.EloToNext(Rated(1400f, titles: 3)));
        }

        [Test]
        public void ProgressRisesInsideBandAndReportsTitleRequirement()
        {
            float low = Systems_CareerLadder.ProgressToNext(Rated(980f), out _);
            float high = Systems_CareerLadder.ProgressToNext(Rated(1000f), out _);
            Assert.Less(low, high);

            Systems_CareerLadder.ProgressToNext(Rated(1200f, titles: 0), out string gated);
            Assert.IsNotNull(gated);
            Assert.IsTrue(gated.Contains("OZEKI"), $"unexpected requirement: {gated}");

            Systems_CareerLadder.ProgressToNext(Rated(1000f), out string ungated);
            Assert.IsNull(ungated);
        }

        [Test]
        public void RosterBandsAndTopRungReachability()
        {
            Assert.AreEqual("SEKIWAKE", Systems_CareerLadder.NameFor(Rated(1077.2f, titles: 6)));
            Assert.AreEqual("JURYO", Systems_CareerLadder.NameFor(Rated(1020.0f, titles: 5)));
            Assert.AreEqual("JURYO", Systems_CareerLadder.NameFor(Rated(1017.9f, titles: 6)));
            Assert.AreEqual("MAKUSHITA", Systems_CareerLadder.NameFor(Rated(984.2f, titles: 7)));
            Assert.AreEqual("JONIDAN", Systems_CareerLadder.NameFor(Rated(900.7f, titles: 1)));

            float yokozunaFloor = Systems_CareerLadder.RungAt(Systems_CareerLadder.RungCount - 1).EloFloor;
            Assert.Greater(yokozunaFloor, 1077f);
            Assert.Less(yokozunaFloor, 1160f);
        }

        [Test]
        public void EloToNextRoundsUpAndNeverGoesNegative()
        {
            Assert.AreEqual(5, Systems_CareerLadder.EloToNext(Rated(1000f)));
            Assert.AreEqual(1, Systems_CareerLadder.EloToNext(Rated(1004.2f)));
            Assert.AreEqual(0, Systems_CareerLadder.EloToNext(Rated(1200f, titles: 0)));
        }
    }
}
