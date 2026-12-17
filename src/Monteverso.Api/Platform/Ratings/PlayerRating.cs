using Monteverso.Ratings;

namespace Monteverso.Platform.Ratings;

/// <summary>Only public progress. Placements hide the tier; promotion series hide the accumulator.</summary>
public sealed record RankResponse(string Category, int Games, string? League, int? Division, int? Pdl,
    int? SeriesWins, int? SeriesLosses, int Shields)
{
    public static RankResponse From(string category, RatingState state) => new(category, state.Games,
        state.League, state.Division, state.Pdl, state.SeriesWins, state.SeriesLosses, state.Shields);
}

/// <summary>The participant's progress at the end of this particular match.</summary>
public sealed record RatingResultResponse(int Season, RankResponse Rank, int? PdlChange, bool Abandoned);

public sealed class PlayerRating
{
    public int Id { get; set; }
    public required string UserId { get; set; }
    public required string Game { get; set; }
    public required string Category { get; set; }
    public int SeasonId { get; set; }
    public double Mmr { get; set; } = RatingState.BaseMmr;
    public int Games { get; set; }
    public int? PreviousTier { get; set; }
    public DateTimeOffset? RankedAt { get; set; }
    public int Tier { get; set; }
    public int Points { get; set; }
    public int Shields { get; set; }
    public int? SeriesWins { get; set; }
    public int? SeriesLosses { get; set; }
    public bool RetryAdvantage { get; set; }

    public RatingState Snapshot(int inactiveSeasons = 0)
    {
        // Older promotions carried league shields into divisions. Never replenish spent shields on read.
        var shields = Math.Min(Shields, RatingState.ProtectionFor(Tier));
        return new(Mmr, Games, Tier, Points, shields, SeriesWins, SeriesLosses, RetryAdvantage, PreviousTier, inactiveSeasons);
    }

    public void Apply(RatingState state, DateTimeOffset finishedAt)
    {
        if (state.Placed && (Games < RatingState.PlacementGames || Tier != state.Tier ||
            SeriesWins != state.SeriesWins || SeriesLosses != state.SeriesLosses ||
            state.SeriesWins is null && Points != state.Points))
            RankedAt = finishedAt;

        Mmr = state.Mmr;
        Games = state.Games;
        PreviousTier = state.PreviousTier;
        Tier = state.Tier;
        Points = state.Points;
        Shields = state.Shields;
        SeriesWins = state.SeriesWins;
        SeriesLosses = state.SeriesLosses;
        RetryAdvantage = state.RetryAdvantage;
    }
}
