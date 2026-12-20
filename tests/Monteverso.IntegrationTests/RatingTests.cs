using Monteverso.Games.Checkers;
using Monteverso.Ratings;
using static Monteverso.Ratings.Outcome;
using Xunit;

namespace Monteverso.Integration;

public sealed partial class RatingTests
{
    [Theory]
    [InlineData(2, 1, "Bullet")]
    [InlineData(2, 2, "Blitz")]
    [InlineData(3, 0, "Blitz")]
    [InlineData(5, 3, "Blitz")]
    [InlineData(9, 1, "Blitz")]
    [InlineData(2, 12, "Rápidas")]
    [InlineData(10, 0, "Rápidas")]
    [InlineData(60, 0, "Rápidas")]
    [InlineData(0, 0, "Clássicas")]
    public void UsesFortyIncrements(int minutes, int increment, string expected) => Assert.Equal(expected,
        CheckersGame.Category(minutes == 0 ? null : new(TimeSpan.FromMinutes(minutes), TimeSpan.FromSeconds(increment))));

    [Fact]
    public void PairwiseEloUsesPreMatchRatingsAndAppliesPenaltiesAfterK()
    {
        Assert.Equal(1060, RatingRules.MmrAfter(1000, [(1000, 1)], true, false));
        Assert.Equal(985, RatingRules.MmrAfter(1000, [(1000, 0)], false, false));
        Assert.Equal(925, RatingRules.MmrAfter(1000, [(1000, 0)], true, true));
        Assert.Equal(1000, RatingRules.MmrAfter(1000, [(1000, 1), (1000, 0)], true, false));
        Assert.Equal(1000 + 120 * (.5 - 1d / 11), RatingRules.MmrAfter(1000, [(1400, .5)], true, false), 8);
    }

    [Theory]
    [InlineData(1250, 1250, 1250, 20, -20)]
    [InlineData(1600, 1250, 1580, 34, -7)]
    [InlineData(1100, 1450, 1120, 7, -34)]
    [InlineData(1300, 1300, 1850, 34, -6)]
    [InlineData(2000, 1000, 2000, 35, -5)]
    [InlineData(1000, 2000, 1000, 5, -35)]
    public void PdlUsesConvergenceDifficultyAndPenaltyAfterClamping(int mmr, int visible, int opponent, int win, int loss)
    {
        Assert.Equal(win, RatingRules.Pdl(mmr, visible, opponent, 1, false));
        Assert.Equal(loss, RatingRules.Pdl(mmr, visible, opponent, 0, false));
        Assert.Equal(loss - 10, RatingRules.Pdl(mmr, visible, opponent, 0, true));
    }

    [Fact]
    public void DrawDependsOnlyOnDifficultyAndDoesNotConsumeProtection()
    {
        var rating = Placed(8, 0) with { Shields = 1 };
        Assert.Equal(-15, RatingRules.Pdl(1600, 800, 900, .5, false));
        Assert.Equal(15, RatingRules.Pdl(900, 800, 1600, .5, false));
        Assert.Equal(3, RatingRules.Pdl(900, 800, 1000, .5, false));
        Assert.Equal(-3, RatingRules.Pdl(1000, 800, 900, .5, false));
        rating = Duel(rating, Draw, 750).State;
        Assert.Equal((8, 0, 1), (rating.Tier, rating.Points, rating.Shields));
    }

    [Fact]
    public void ExcessCarriesOnPromotionAndFailedSeriesCapsAtNinety()
    {
        var rank = Placed(10, 98);
        rank = rank.Progress(13, Win);
        Assert.Equal((11, 11, 1), (rank.Tier, rank.Points, rank.Shields));
        rank = (rank with { Points = 99 }).Progress(35, Win).Progress(-5, Loss).Progress(-5, Loss);
        Assert.Equal(90, rank.Pdl);
        rank = rank.Progress(10, Win).Progress(-45, Loss).Progress(5, Win);
        Assert.Equal((12, 5, 3), (rank.Tier, rank.Points, rank.Shields));
    }

    static RatingState Placed(int tier, int points) => new(Mmr: 1000, Games: 5, Tier: tier, Points: points);

    static RatingChange Duel(RatingState state, Outcome outcome, double opponent = 1000, bool abandoned = false,
        int experience = 20)
    {
        var other = outcome switch { Win => Loss, Loss => Win, _ => Draw };
        return RatingEngine.Calculate([
            new("player", state, experience, outcome == Loss ? 2 : 1, outcome, abandoned),
            new("other", new(opponent), 0, other == Loss ? 2 : 1, other)
        ])["player"];
    }

    [Fact]
    public void SeriesHidesPointsAndRemembersFailureThroughDivisionDrop()
    {
        var rank = Placed(11, 92).Progress(17, Win);
        Assert.Null(rank.Pdl);
        Assert.Equal(109, rank.Points);
        rank = rank.Progress(-5, Draw);
        Assert.Equal(0, rank.SeriesLosses);
        rank = rank.Progress(-35, Loss).Progress(-45, Loss);
        Assert.Equal(60, rank.Pdl);
        rank = rank.Progress(-35, Loss).Progress(-35, Loss);
        Assert.Equal((11, 0), (rank.Tier, rank.Points));
        rank = rank.Progress(-5, Loss);
        Assert.Equal((10, 90, 1), (rank.Tier, rank.Points, rank.Shields));
        rank = rank.Progress(10, Win);
        Assert.Equal((11, 5, 1), (rank.Tier, rank.Points, rank.Shields));
        rank = rank.Progress(35, Win).Progress(35, Win).Progress(30, Win);
        Assert.Equal(1, rank.SeriesWins);
        rank = rank.Progress(15, Win);
        Assert.Equal((12, 20, 3), (rank.Tier, rank.Points, rank.Shields));
        rank = rank.Progress(-25, Loss).Progress(-5, Draw);
        Assert.Equal((0, 3), (rank.Points, rank.Shields));
        for (var i = 0; i < 3; i++) rank = rank.Progress(-20, Loss);
        Assert.Equal((12, 0), (rank.Tier, rank.Shields));
        rank = rank.Progress(-20, Loss);
        Assert.Equal((11, 80, 1), (rank.Tier, rank.Points, rank.Shields));
        rank = rank.Progress(20, Win);
        Assert.Equal(0, rank.SeriesWins);
    }

    [Fact]
    public void ChampionHasNoCeilingAndWoodHasAFloor()
    {
        var rank = Placed(20, 99).Progress(35, Win).Progress(35, Win).Progress(35, Win);
        Assert.Equal(("Campeão", 104), (rank.League, rank.Pdl));
        Assert.Null(rank.Division);
        rank = rank.Progress(-45, Loss);
        Assert.Equal(59, rank.Points);
        var wood = Placed(0, 0).Progress(-45, Loss);
        Assert.Equal((0, 0), (wood.Tier, wood.Points));
    }

    [Theory]
    [InlineData(17, 100, 14)]
    [InlineData(13, 2000, 13)]
    [InlineData(21, 100, 18)]
    [InlineData(1, -600, 0)]
    public void RepositioningHidesRankForFourGamesThenClamps(int tier, double mmr, int expected)
    {
        var old = Placed(tier, 75) with { Mmr = mmr };
        var next = old.NextSeason([1000]);
        Assert.Equal((2 * mmr + 1000) / 3, next.Mmr, 8);
        for (var i = 0; i < 5; i++)
        {
            Assert.Null(next.League);
            Assert.Null(next.Pdl);
            next = Duel(next, Draw, next.Mmr, experience: 35).State;
        }
        Assert.Equal((expected, 10), (next.Tier, next.Points));
    }
}
