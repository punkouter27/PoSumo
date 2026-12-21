using NUnit.Framework;
using PoSumo;

namespace PoSumo.Tests
{
    public sealed class KimariteTests
    {
        private const float RING = 3.5f;

        private static Systems_Kimarite.Input Out(
            float edge = 3.4f, float sinceContact = 0.05f, bool arms = false,
            float speed = 2.0f, float winnerHeight = 0.7f, bool fellInward = false) =>
            new Systems_Kimarite.Input(Systems_GameMatchManager.RoundOutcome.RingOut,
                edge, RING, false, sinceContact, arms, speed, winnerHeight, fellInward);

        private static Systems_Kimarite.Input Down(
            float sinceContact = 0.05f, bool arms = false,
            float speed = 2.0f, float winnerHeight = 0.7f, bool fellInward = false) =>
            new Systems_Kimarite.Input(Systems_GameMatchManager.RoundOutcome.DownOut,
                1.0f, RING, true, sinceContact, arms, speed, winnerHeight, fellInward);

        [Test]
        public void TrunkRingOuts_ClassifyCorrectly()
        {
            var low = Systems_Kimarite.Classify(Out(arms: false, winnerHeight: 0.6f));
            Assert.AreEqual("YORIKIRI", low.Name);
            Assert.IsTrue(low.IsTechnique);
            Assert.AreEqual("OSHIDASHI", Systems_Kimarite.Classify(Out(arms: false, winnerHeight: 1.0f)).Name);
        }

        [Test]
        public void ArmRingOuts_AndStrikeThreshold_ClassifyCorrectly()
        {
            Assert.AreEqual("TSUKIDASHI", Systems_Kimarite.Classify(Out(arms: true, speed: 5.0f)).Name);
            Assert.AreEqual("OSHIDASHI", Systems_Kimarite.Classify(Out(arms: true, speed: 1.5f)).Name);
            Assert.AreEqual("OSHIDASHI", Systems_Kimarite.Classify(Out(arms: true, speed: 3.8f)).Name);
            Assert.AreEqual("TSUKIDASHI", Systems_Kimarite.Classify(Out(arms: true, speed: 4.5f)).Name);
        }

        [Test]
        public void NonContactRingOuts_ClassifyCorrectly()
        {
            Assert.AreEqual("ISAMIASHI", Systems_Kimarite.Classify(Out(edge: 3.45f, sinceContact: 2f)).Name);
            Assert.AreEqual("JIBASON", Systems_Kimarite.Classify(Out(edge: 1.0f, sinceContact: 2f)).Name);
        }

        [Test]
        public void Knockdowns_ClassifyCorrectly()
        {
            Assert.AreEqual("HATAKIKOMI", Systems_Kimarite.Classify(Down(arms: true, fellInward: true)).Name);
            Assert.AreEqual("HIKIOTOSHI", Systems_Kimarite.Classify(Down(arms: false, fellInward: true)).Name);
            Assert.AreEqual("YORITAOSHI", Systems_Kimarite.Classify(Down(winnerHeight: 0.6f, speed: 2f)).Name);
            Assert.AreEqual("TSUKIHIZA", Systems_Kimarite.Classify(Down(sinceContact: 5f)).Name);
        }

        [Test]
        public void DrawAndDecision_AreNotTechniques()
        {
            var draw = Systems_Kimarite.Classify(new Systems_Kimarite.Input(
                Systems_GameMatchManager.RoundOutcome.TimeoutDraw, 0f, RING, false, 999f, false, 0f, 0f, false));
            Assert.IsFalse(draw.IsTechnique);
            var decision = Systems_Kimarite.Classify(new Systems_Kimarite.Input(
                Systems_GameMatchManager.RoundOutcome.TimeoutDecision, 0.2f, RING, false, 1f, false, 0f, 0.9f, false));
            Assert.IsFalse(decision.IsTechnique);
        }

        [Test]
        public void EveryRoundOutcome_ProducesANamedResult()
        {
            foreach (Systems_GameMatchManager.RoundOutcome outcome in
                     System.Enum.GetValues(typeof(Systems_GameMatchManager.RoundOutcome)))
            {
                var r = Systems_Kimarite.Classify(new Systems_Kimarite.Input(
                    outcome, 2f, RING, false, 0.1f, false, 2f, 0.8f, false));
                Assert.IsFalse(string.IsNullOrEmpty(r.Name), $"{outcome} produced no name");
                Assert.IsFalse(string.IsNullOrEmpty(r.Gloss), $"{outcome} produced no gloss");
            }
        }
    }
}
