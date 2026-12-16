namespace Monteverso.Platform.Ratings;

public static class RatingRules
{
    public const double BaseMmr = 1000;
    public const int PlacementGames = 5;
    public const int Champion = 21;
    public static readonly string[] Leagues = ["Madeira", "Ferro", "Bronze", "Prata", "Ouro", "Platina", "Diamante", "Campeão"];

    public static double MmrAfter(double mmr, IReadOnlyList<(double Mmr, double Score)> opponents,
        int platformGames, bool repositioning, bool abandoned)
    {
        var k = platformGames < 20 || repositioning ? 40 : 24;
        var change = opponents.Average(other =>
            other.Score - 1 / (1 + Math.Pow(10, (other.Mmr - mmr) / 400)));
        return mmr + k * change - (abandoned ? 15 : 0);
    }

    public static int Pdl(double mmr, int visible, double averageOpponent, double score, bool abandoned)
    {
        var difficulty = (averageOpponent - mmr) / 40;
        if (score == .5) return Math.Clamp(Round(difficulty), -15, 15);
        var adjustment = (mmr - visible) / 25 + difficulty;
        if (score == 1) return Math.Clamp(Round(20 + adjustment), 5, 35);
        return -Math.Clamp(Round(20 - adjustment), 5, 35) - (abandoned ? 10 : 0);
    }

    static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
}
