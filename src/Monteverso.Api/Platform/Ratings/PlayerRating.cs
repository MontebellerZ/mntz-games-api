namespace Monteverso.Platform.Ratings;

/// <summary>Only public progress. Placements hide the tier; promotion series hide the accumulator.</summary>
public sealed record RankResponse(string Category, int Games, string? League, int? Division, int? Pdl,
    int? SeriesWins, int? SeriesLosses, int Shields);

/// <summary>The participant's progress at the end of this particular match.</summary>
public sealed record RatingResultResponse(int Season, RankResponse Rank, int? PdlChange, bool Abandoned);

public sealed class PlayerRating
{
    public int Id { get; set; }
    public required string UserId { get; set; }
    public required string Game { get; set; }
    public required string Category { get; set; }
    public int SeasonId { get; set; }
    public double Mmr { get; set; } = RatingRules.BaseMmr;
    public int Games { get; set; }
    public int? PreviousTier { get; set; }
    public int Tier { get; set; }
    public int Points { get; set; }
    public int Shields { get; set; }
    public int? SeriesWins { get; set; }
    public int? SeriesLosses { get; set; }
    public bool RetryAdvantage { get; set; }

    public static double Reset(double mmr, int seasons)
    {
        for (var i = 0; i < seasons; i++) mmr = (2 * mmr + RatingRules.BaseMmr) / 3;
        return mmr;
    }

    public static PlayerRating Begin(string user, string game, string category, int season, PlayerRating? last) => new()
    {
        UserId = user, Game = game, Category = category, SeasonId = season,
        Mmr = last is null ? RatingRules.BaseMmr : Reset(last.Mmr, season - last.SeasonId),
        PreviousTier = last?.Games >= RatingRules.PlacementGames ? last.Tier : last?.PreviousTier
    };

    public RankResponse Visible()
    {
        if (Games < RatingRules.PlacementGames) return new(Category, Games, null, null, null, null, null, 0);
        return new(Category, Games, RatingRules.Leagues[Tier / 3], Tier == RatingRules.Champion ? null : Tier % 3 + 1,
            SeriesWins is null ? Points : null, SeriesWins, SeriesLosses, Shields);
    }

    public RatingResultResponse Play(double opponent, double score, int platformGames, bool abandoned)
    {
        var placing = Games < RatingRules.PlacementGames;
        var change = RatingRules.Pdl(Mmr, Tier * 100 + Points, opponent, score, abandoned);
        Mmr = RatingRules.MmrAfter(Mmr, [(opponent, score)], platformGames, placing && PreviousTier.HasValue, abandoned);
        Games++;
        int? displayedChange = null;
        if (!placing)
        {
            var wasSeries = SeriesWins.HasValue;
            var before = Points;
            var tier = Tier;
            Progress(change, score);
            if (!wasSeries && !SeriesWins.HasValue && Tier >= tier)
                displayedChange = Tier == tier ? Points - before : change;
        }
        else if (Games == RatingRules.PlacementGames)
        {
            var target = Math.Clamp((int)Math.Floor(Mmr / 100), 0, RatingRules.Champion);
            Tier = PreviousTier is int prior ? Math.Clamp(target, Math.Max(0, prior - 3), prior) : target;
            Points = 10;
        }
        return new(SeasonId, Visible(), displayedChange, abandoned);
    }

    public void Progress(int change, double score)
    {
        if (SeriesWins.HasValue)
        {
            Points += change;
            if (score == 1) SeriesWins++;
            if (score == 0) SeriesLosses++;
            if (SeriesWins < 2 && SeriesLosses < 2) return;

            RetryAdvantage = SeriesLosses == 2;
            SeriesWins = SeriesLosses = null;
            if (RetryAdvantage)
            {
                Points = Math.Clamp(Points, 60, 90);
                return;
            }
            Tier++;
            Shields = 3;
            Points = Math.Max(5, Points - 100);
        }
        else if (score == 0 && Points == 0)
        {
            if (Shields > 0) Shields--;
            else if (Tier > 0)
            {
                if (Tier % 3 == 0) RetryAdvantage = false;
                Tier--;
                Points = 75;
                Shields = 1;
            }
            return;
        }
        else Points = Math.Max(0, Points + change);

        // A successful series can itself carry more than a full division of excess.
        while (Tier < RatingRules.Champion && Points >= 100)
        {
            if (Tier % 3 == 2)
            {
                SeriesWins = RetryAdvantage ? 1 : 0;
                SeriesLosses = 0;
                break;
            }
            Tier++;
            Points = Math.Max(5, Points - 100);
        }
    }
}
