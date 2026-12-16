using Monteverso.Platform.Lobby;
using Monteverso.Platform.Ratings;
using Xunit;

namespace Monteverso.Integration;

public sealed class RatingTests
{
    [Theory]
    [InlineData(2, 1, "Bullet")]
    [InlineData(3, 0, "Blitz")]
    [InlineData(5, 3, "Blitz")]
    [InlineData(2, 12, "Rápidas")]
    [InlineData(10, 0, "Rápidas")]
    [InlineData(60, 0, "Rápidas")]
    [InlineData(0, 0, "Clássicas")]
    public void UsesFortyIncrements(int minutes, int increment, string expected) =>
        Assert.Equal(expected, new Rhythm("test", minutes, increment).Category);

    [Fact]
    public void PairwiseEloUsesPreMatchRatingsAndPlatformExperience()
    {
        Assert.Equal(1020, RatingRules.MmrAfter(1000, [(1000, 1)], 19, false, false));
        Assert.Equal(988, RatingRules.MmrAfter(1000, [(1000, 0)], 20, false, false));
        Assert.Equal(965, RatingRules.MmrAfter(1000, [(1000, 0)], 50, true, true));
        Assert.Equal(1000, RatingRules.MmrAfter(1000, [(1000, 1), (1000, 0)], 0, false, false));
        Assert.Equal(1000 + 40 * (.5 - 1d / 11), RatingRules.MmrAfter(1000, [(1400, .5)], 0, false, false), 8);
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
        var rating = Placed(8, 0);
        rating.Shields = 1;
        Assert.Equal(-15, RatingRules.Pdl(1600, 800, 900, .5, false));
        Assert.Equal(15, RatingRules.Pdl(900, 800, 1600, .5, false));
        Assert.Equal(3, RatingRules.Pdl(900, 800, 1000, .5, false));
        rating.Play(750, .5, 20, false);
        Assert.Equal((8, 0, 1), (rating.Tier, rating.Points, rating.Shields));
    }

    [Fact]
    public void ExcessCarriesOnPromotionAndFailedSeriesCapsAtNinety()
    {
        var rank = Placed(10, 98);
        rank.Progress(13, 1);
        Assert.Equal((11, 11), (rank.Tier, rank.Points));
        rank.Points = 99;
        rank.Progress(35, 1);
        rank.Progress(-5, 0);
        rank.Progress(-5, 0);
        Assert.Equal(90, rank.Visible().Pdl);
        rank.Progress(10, 1);
        rank.Progress(-45, 0);
        rank.Progress(5, 1);
        Assert.Equal((12, 5, 3), (rank.Tier, rank.Points, rank.Shields));
    }

    static PlayerRating Placed(int tier, int points) => new()
    {
        SeasonId = 1, UserId = "a", Game = "Damas", Category = "Blitz", Games = 5, Tier = tier, Points = points
    };

    [Fact]
    public void SeriesHidesPointsAndRemembersFailureThroughDivisionDrop()
    {
        var rank = Placed(11, 92);
        rank.Progress(17, 1);
        Assert.Null(rank.Visible().Pdl);
        Assert.Equal(109, rank.Points);
        rank.Progress(-5, .5);
        Assert.Equal(0, rank.SeriesLosses);
        rank.Progress(-35, 0);
        rank.Progress(-45, 0);
        Assert.Equal(60, rank.Visible().Pdl);
        rank.Progress(-35, 0);
        rank.Progress(-35, 0);
        Assert.Equal((11, 0), (rank.Tier, rank.Points));
        rank.Progress(-5, 0);
        Assert.Equal((10, 75, 1), (rank.Tier, rank.Points, rank.Shields));
        rank.Progress(25, 1);
        Assert.Equal((11, 5), (rank.Tier, rank.Points));
        rank.Progress(35, 1);
        rank.Progress(35, 1);
        rank.Progress(30, 1);
        Assert.Equal(1, rank.SeriesWins);
        rank.Progress(15, 1);
        Assert.Equal((12, 20, 3), (rank.Tier, rank.Points, rank.Shields));
        rank.Progress(-25, 0);
        rank.Progress(-5, .5);
        Assert.Equal((0, 3), (rank.Points, rank.Shields));
        for (var i = 0; i < 3; i++) rank.Progress(-20, 0);
        Assert.Equal((12, 0), (rank.Tier, rank.Shields));
        rank.Progress(-20, 0);
        Assert.Equal((11, 75, 1), (rank.Tier, rank.Points, rank.Shields));
        rank.Progress(25, 1);
        Assert.Equal(0, rank.SeriesWins);
    }

    [Fact]
    public void ChampionHasNoCeilingAndWoodHasAFloor()
    {
        var rank = Placed(20, 99);
        rank.Progress(35, 1);
        rank.Progress(35, 1);
        rank.Progress(35, 1);
        Assert.Equal(("Campeão", 104), (rank.Visible().League, rank.Visible().Pdl));
        Assert.Null(rank.Visible().Division);
        rank.Progress(-45, 0);
        Assert.Equal(59, rank.Points);
        var wood = Placed(0, 0);
        wood.Progress(-45, 0);
        Assert.Equal((0, 0), (wood.Tier, wood.Points));
    }

    [Theory]
    [InlineData(17, 100, 14)]
    [InlineData(13, 2000, 13)]
    [InlineData(21, 100, 18)]
    [InlineData(1, -600, 0)]
    public void RepositioningHidesRankForFourGamesThenClamps(int tier, double mmr, int expected)
    {
        var old = Placed(tier, 75);
        old.Mmr = mmr;
        var next = PlayerRating.Begin("a", "Damas", "Blitz", 2, old);
        Assert.Equal((2 * mmr + 1000) / 3, next.Mmr, 8);
        for (var i = 0; i < 5; i++)
        {
            Assert.Null(next.Visible().League);
            Assert.Null(next.Visible().Pdl);
            next.Play(next.Mmr, .5, 35, false);
        }
        Assert.Equal((expected, 10), (next.Tier, next.Points));
    }
}
