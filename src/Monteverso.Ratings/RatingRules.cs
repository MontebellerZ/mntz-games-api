namespace Monteverso.Ratings;

internal static class RatingRules
{
    public static double MmrAfter(double mmr, IReadOnlyList<(double Mmr, double Score)> opponents,
        bool accelerated, bool abandoned)
    {
        var k = accelerated ? 120 : 30;
        var change = opponents.Average(other =>
            other.Score - 1 / (1 + Math.Pow(10, (other.Mmr - mmr) / 400)));
        return mmr + k * change - (abandoned ? 15 : 0);
    }

    public static int Pdl(double mmr, double visible, double averageOpponent, double score, bool abandoned,
        bool accelerated = false)
    {
        var difficulty = (averageOpponent - mmr) / 40;
        if (score == .5) return Round(difficulty, -15, 15);
        var adjustment = (mmr - visible) / 25 + difficulty;
        var ceiling = accelerated ? double.PositiveInfinity : 35;
        if (score == 1) return Round(20 + adjustment, 5, ceiling);
        return checked(-Round(20 - adjustment, 5, ceiling) - (abandoned ? 10 : 0));
    }

    static int Round(double value, int min, double max) =>
        checked((int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), min, max));
}
