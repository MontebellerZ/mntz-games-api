namespace Monteverso.Ratings;

public sealed record RatingState(double Mmr = RatingState.BaseMmr, int Games = 0, int Tier = 0, int Points = 0,
    int Shields = 0, int? SeriesWins = null, int? SeriesLosses = null, bool RetryAdvantage = false,
    int? PreviousTier = null, int InactiveSeasons = 0)
{
    public const double BaseMmr = 800;
    public const int PlacementGames = 5;
    public const int Champion = 21;
    const int DiamondOne = 18;
    static readonly string[] Leagues = ["Madeira", "Ferro", "Bronze", "Prata", "Ouro", "Platina", "Diamante", "Campeão"];

    public bool Placed => Games >= PlacementGames;
    public string? League => Placed ? Leagues[Tier / 3] : null;
    public int? Division => Placed && Tier != Champion ? Tier % 3 + 1 : null;
    public int? Pdl => Placed && SeriesWins is null ? Points : null;

    public static int ProtectionFor(int tier) => tier switch
    {
        < 0 or > Champion => throw new ArgumentOutOfRangeException(nameof(tier)),
        0 => 0,
        _ => tier % 3 == 0 ? 3 : 1
    };

    internal bool IsValid()
    {
        if (!double.IsFinite(Mmr) || Games < 0 || InactiveSeasons < 0 || PreviousTier is < 0 or > Champion ||
            Tier is < 0 or > Champion || Shields < 0 || Shields > ProtectionFor(Tier)) return false;
        if (!Placed) return Tier == 0 && Points == 0 && Shields == 0 && !RetryAdvantage &&
            SeriesWins is null && SeriesLosses is null;
        if (SeriesWins is not null || SeriesLosses is not null)
            return Division == 3 && SeriesWins is 0 or 1 && SeriesLosses is 0 or 1;
        return Points >= 0 && (Tier == Champion || Points < 100);
    }

    /// <summary>One center per completed season, oldest first, including seasons without games.</summary>
    public static double Reset(double mmr, ReadOnlySpan<double> centers)
    {
        if (!double.IsFinite(mmr)) throw new ArgumentOutOfRangeException(nameof(mmr));
        foreach (var center in centers)
        {
            if (!double.IsFinite(center)) throw new ArgumentOutOfRangeException(nameof(centers));
            var sum = 2 * mmr + center;
            mmr = double.IsFinite(sum) ? sum / 3 : mmr * (2d / 3) + center / 3;
        }
        return mmr;
    }

    public RatingState NextSeason(ReadOnlySpan<double> centers)
    {
        if (centers.IsEmpty) throw new ArgumentException("At least one season must have elapsed.", nameof(centers));
        if (!IsValid()) throw new InvalidOperationException("Invalid rating for previous season.");
        var inactive = Games > 0 ? centers.Length - 1 : checked(InactiveSeasons + centers.Length);
        return new(Reset(Mmr, centers), PreviousTier: Placed ? Tier : PreviousTier, InactiveSeasons: inactive);
    }

    RatingState Enter(int tier, int points) => this with
    {
        Tier = tier,
        Points = points,
        Shields = ProtectionFor(tier)
    };

    internal RatingState Place()
    {
        var tier = (int)Math.Clamp(Math.Floor(Mmr / 100), 0, DiamondOne);
        if (PreviousTier is int prior)
        {
            var floor = (int)Math.Max(0, prior - 3L * (1L + InactiveSeasons));
            tier = Math.Clamp(tier, floor, prior);
        }
        return Enter(tier, 10);
    }

    internal RatingState Progress(int change, Outcome outcome)
    {
        if (SeriesWins is int wins && SeriesLosses is int losses)
        {
            var points = checked(Points + change);
            if (outcome == Outcome.Win) wins++;
            if (outcome == Outcome.Loss) losses++;
            if (wins < 2 && losses < 2)
                return this with { Points = points, SeriesWins = wins, SeriesLosses = losses };

            var current = this with { SeriesWins = null, SeriesLosses = null, RetryAdvantage = losses == 2 };
            if (losses == 2) return current with { Points = Math.Clamp(points, 60, 90) };
            return current.Enter(Tier + 1, Excess(points)).Promote();
        }
        if (outcome == Outcome.Loss && Points == 0)
        {
            if (Shields > 0) return this with { Shields = Shields - 1 };
            if (Tier == 0) return this;
            return Enter(Tier - 1, Math.Clamp(100 + change, 60, 90)) with
            {
                RetryAdvantage = Tier % 3 != 0 && RetryAdvantage
            };
        }
        return (this with { Points = Math.Max(0, checked(Points + change)) }).Promote();
    }

    static int Excess(int points) => points <= 105 ? 5 : points - 100;

    RatingState Promote()
    {
        // A long series with draws can carry more than one division of excess.
        if (Tier == Champion || Points < 100) return this;
        if (Tier % 3 == 2) return this with { SeriesWins = RetryAdvantage ? 1 : 0, SeriesLosses = 0 };
        return Enter(Tier + 1, Excess(Points)).Promote();
    }
}
