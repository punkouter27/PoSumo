using System;

namespace PoSumo
{
    /// Deterministic Elo rating calculator (base 1000, K-factor 32 — unified with
    /// <see cref="Systems_TournamentElo"/>) and boundary guards. Pure, side-effect-free math.
    public static class Systems_EloCalculator
    {
        public const double BASE_RATING = Systems_TournamentElo.START;
        public const double DEFAULT_K = Systems_TournamentElo.K;
        public const double MIN_RATING = 100.0;
        public const double MAX_RATING = 4000.0;

        public readonly struct EloOutcome
        {
            public readonly double NewRatingA;
            public readonly double NewRatingB;
            public readonly double DeltaA;
            public readonly double DeltaB;
            public readonly double ExpectedA;

            public EloOutcome(double newA, double newB, double deltaA, double deltaB, double expectedA)
            {
                NewRatingA = newA;
                NewRatingB = newB;
                DeltaA = deltaA;
                DeltaB = deltaB;
                ExpectedA = expectedA;
            }
        }

        /// Expected score for player A in [0, 1]. Guards NaN/Infinity inputs to BASE_RATING.
        public static double ExpectedScore(double ratingA, double ratingB)
        {
            double a = SanitizeRating(ratingA);
            double b = SanitizeRating(ratingB);
            double diff = Math.Clamp(b - a, -2000.0, 2000.0);
            return 1.0 / (1.0 + Math.Pow(10.0, diff / 400.0));
        }

        /// Computes updated ratings for scoreA in [0, 1] (1 = A win, 0.5 = draw, 0 = B win).
        public static EloOutcome Compute(double ratingA, double ratingB, double scoreA, double kFactor = DEFAULT_K)
        {
            double a = SanitizeRating(ratingA);
            double b = SanitizeRating(ratingB);
            double sA = double.IsNaN(scoreA) || double.IsInfinity(scoreA) ? 0.5 : Math.Clamp(scoreA, 0.0, 1.0);
            double sB = 1.0 - sA;
            double k = double.IsNaN(kFactor) || double.IsInfinity(kFactor) ? DEFAULT_K : Math.Clamp(kFactor, 0.0, 256.0);

            double expA = ExpectedScore(a, b);
            double expB = 1.0 - expA;

            double rawNewA = Math.Clamp(a + k * (sA - expA), MIN_RATING, MAX_RATING);
            double rawNewB = Math.Clamp(b + k * (sB - expB), MIN_RATING, MAX_RATING);

            double newA = Math.Round(rawNewA, 2, MidpointRounding.AwayFromZero);
            double newB = Math.Round(rawNewB, 2, MidpointRounding.AwayFromZero);
            return new EloOutcome(newA, newB, Math.Round(newA - a, 2), Math.Round(newB - b, 2), expA);
        }

        public static double SanitizeRating(double rating)
        {
            if (double.IsNaN(rating) || double.IsInfinity(rating)) return BASE_RATING;
            return Math.Clamp(rating, MIN_RATING, MAX_RATING);
        }
    }
}
