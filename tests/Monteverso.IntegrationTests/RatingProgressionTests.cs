using Monteverso.Ratings;
using Xunit;
using static Monteverso.Ratings.Outcome;

namespace Monteverso.Integration;

public sealed partial class RatingTests
{
    [Theory]
    [InlineData(94, 5, 99, false)]
    [InlineData(95, 5, 5, true)]
    [InlineData(96, 5, 5, true)]
    [InlineData(95, 10, 5, true)]
    [InlineData(99, 35, 34, true)]
    public void DivisionThresholdsAcrossEveryLeague(int initial, int gain, int expected, bool promoted)
    {
        foreach (var tier in Enumerable.Range(0, 21).Where(t => t % 3 != 2))
        {
            var before = Placed(tier, initial) with { Shields = tier == 12 ? 3 : 0 };
            var next = before.Progress(gain, Win);
            Assert.Equal(promoted ? tier + 1 : tier, next.Tier);
            Assert.Equal(expected, next.Pdl);
            Assert.Equal(promoted ? 1 : before.Shields, next.Shields);
            Assert.Null(next.SeriesWins);
        }
    }

    [Fact]
    public void PlacementsUseTheUpdatedMmrAndGiveProtectionForTheDestinationAtEveryTier()
    {
        string[] leagues = ["Madeira", "Ferro", "Bronze", "Prata", "Ouro", "Platina", "Diamante", "Campeão"];
        for (var target = 0; target <= 22; target++)
        {
            var mmr = target * 100 - 60;
            var result = Duel(new(mmr, Games: 4), Win, mmr, experience: 4);
            var placed = result.State;
            var tier = Math.Min(target, 18);
            Assert.Equal(target * 100, placed.Mmr);
            Assert.Equal(tier, placed.Tier);
            Assert.Equal(leagues[tier / 3], placed.League);
            Assert.Equal(tier % 3 + 1, placed.Division);
            Assert.Equal(tier switch { 0 => 0, _ when tier % 3 == 0 => 3, _ => 1 }, placed.Shields);
            Assert.Equal(10, placed.Pdl);
            Assert.Null(result.PdlChange);
        }
    }

    [Theory]
    [InlineData(5, 90)]
    [InlineData(7, 90)]
    [InlineData(10, 90)]
    [InlineData(19, 81)]
    [InlineData(25, 75)]
    [InlineData(35, 65)]
    [InlineData(40, 60)]
    [InlineData(45, 60)]
    [InlineData(90, 60)]
    public void UnprotectedDemotionCarriesTheLossAtEveryBoundary(int loss, int expected)
    {
        for (var tier = 1; tier <= 21; tier++)
        {
            var rank = Placed(tier, 1).Progress(-loss, Loss);
            Assert.Equal((tier, 0), (rank.Tier, rank.Points));
            var down = rank.Progress(-loss, Loss);
            Assert.Equal((tier - 1, expected), (down.Tier, down.Points));
            Assert.Equal(tier == 1 ? 0 : tier % 3 == 1 ? 3 : 1, down.Shields);
        }
    }

    [Fact]
    public void AbandonmentCountsTowardTheLossCarriedIntoThePreviousDivision()
    {
        var atZero = Placed(13, 0) with { Mmr = 1325 };
        Assert.Equal(81, Duel(atZero, Loss, 1325).State.Pdl);
        Assert.Equal(71, Duel(atZero, Loss, 1325, true).State.Pdl);
        Assert.Equal(0, Duel(atZero with { Shields = 1 }, Loss, 1325, true).State.Pdl);
    }

    [Fact]
    public void GoldTwoToGoldOneReplacesOneShieldWithThreeUntilDemotionToSilverThree()
    {
        var rank = Placed(12, 99).Progress(6, Win);
        Assert.Equal(("Ouro", 2, 5, 1), (rank.League, rank.Division, rank.Pdl, rank.Shields));
        rank = rank.Progress(-45, Loss);
        Assert.Equal((0, 1), (rank.Pdl, rank.Shields));
        for (var i = 0; i < 30; i++)
            rank = rank.Progress(5, Win).Progress(-5, Loss).Progress(-1, Draw);
        Assert.Equal(1, rank.Shields);
        rank = rank.Progress(-20, Loss).Progress(20, Win).Progress(-20, Loss);
        Assert.Equal((13, 0, 0), (rank.Tier, rank.Pdl, rank.Shields));
        rank = rank.Progress(-20, Loss);
        Assert.Equal(("Ouro", 1, 80, 3), (rank.League, rank.Division, rank.Pdl, rank.Shields));
        rank = rank.Progress(-45, Loss).Progress(-45, Loss);
        for (var left = 2; left >= 0; left--)
        {
            rank = rank.Progress(-45, Loss);
            Assert.Equal((12, 0, left), (rank.Tier, rank.Pdl, rank.Shields));
        }
        rank = rank.Progress(-45, Loss);
        Assert.Equal(("Prata", 3, 60, 1), (rank.League, rank.Division, rank.Pdl, rank.Shields));
    }

    [Fact]
    public void FallingAcrossLeagueBoundaryClearsActualRetryAndChampionDropsToDiamondThree()
    {
        var failed = Placed(14, 95).Progress(5, Win).Progress(-25, Loss).Progress(-25, Loss);
        Assert.True(failed.RetryAdvantage);
        var rank = failed;
        foreach (var tier in new[] { 13, 12, 11 })
        {
            rank = rank.Progress(-45, Loss).Progress(-45, Loss);
            for (var shields = rank.Shields; shields > 0; shields--) rank = rank.Progress(-10, Loss);
            rank = rank.Progress(-10, Loss);
            Assert.Equal(tier, rank.Tier);
            Assert.Equal(tier != 11, rank.RetryAdvantage);
        }
        Assert.Equal(0, rank.Progress(25, Win).SeriesWins);
        var champion = Placed(21, 0).Progress(-5, Loss);
        Assert.Equal(("Diamante", 3, 90, 1), (champion.League, champion.Division, champion.Pdl, champion.Shields));
    }

    [Theory]
    [InlineData("WW", 12, 40)]
    [InlineData("WLW", 12, 20)]
    [InlineData("LWW", 12, 20)]
    [InlineData("LL", 11, 60)]
    [InlineData("WLL", 11, 80)]
    [InlineData("LWL", 11, 80)]
    public void SeriesStartsAfterTheTriggerAndDrawsOnlyChangeTheAccumulator(string order, int tier, int points)
    {
        var rank = Placed(11, 95).Progress(5, Draw);
        Assert.Equal((0, 0, 100), (rank.SeriesWins, rank.SeriesLosses, rank.Points));
        foreach (var round in order)
        {
            Assert.Null(rank.Pdl);
            var draw = rank.Progress(7, Draw);
            Assert.Equal(rank with { Points = rank.Points + 7 }, draw);
            rank = draw.Progress(-7, Draw);
            rank = round == 'W' ? rank.Progress(20, Win) : rank.Progress(-20, Loss);
        }
        Assert.Equal((tier, points), (rank.Tier, rank.Pdl));
        Assert.Null(rank.SeriesWins);
        Assert.Null(rank.SeriesLosses);
        Assert.Equal(tier == 11, rank.RetryAdvantage);
    }

    [Theory]
    [InlineData(199, 12, 99, 3)]
    [InlineData(200, 13, 5, 1)]
    [InlineData(206, 13, 6, 1)]
    [InlineData(315, 14, 15, 1)]
    public void SeriesExcessCanSkipDivisionsWithoutStackingShields(int total, int tier, int pdl, int shields)
    {
        var rank = Placed(11, total - 20) with { SeriesWins = 1, SeriesLosses = 0 };
        var final = rank.Progress(20, Win);
        Assert.Equal((tier, pdl, shields), (final.Tier, final.Pdl, final.Shields));
    }

    [Fact]
    public void LongSeriesCanOpenAnotherSeriesOrRecoverFromNegativeAccumulation()
    {
        var rank = Placed(11, 95).Progress(5, Win);
        for (var i = 0; i < 18; i++) rank = rank.Progress(15, Draw);
        rank = rank.Progress(20, Win).Progress(20, Win);
        Assert.Equal((14, 110, 0, 0), (rank.Tier, rank.Points, rank.SeriesWins, rank.SeriesLosses));
        Assert.Null(rank.Pdl);
        for (var i = 0; i < 10; i++) rank = rank.Progress(-15, Draw);
        Assert.Equal(-40, rank.Points);
        Assert.Null(rank.Pdl);
        rank = rank.Progress(10, Win).Progress(10, Win);
        Assert.Equal((15, 5, 3), (rank.Tier, rank.Pdl, rank.Shields));
    }

    [Theory]
    [InlineData(17, 1, 100, 14)]
    [InlineData(17, 2, 100, 11)]
    [InlineData(17, 3, 100, 8)]
    [InlineData(17, 7, -100, 0)]
    [InlineData(21, 1, 2500, 18)]
    [InlineData(21, 2, 100, 15)]
    [InlineData(20, 1, 2500, 18)]
    [InlineData(12, 4, 2500, 12)]
    public void PlacementBoundsOnlyAffectVisibleRank(int prior, int resets, int mmr, int expected)
    {
        var old = Placed(prior, 70) with { Mmr = mmr };
        var state = old.NextSeason(Enumerable.Repeat((double)mmr, resets).ToArray());
        for (var i = 0; i < 5; i++)
            state = Duel(state, Draw, mmr, experience: 40 + i).State;
        Assert.Equal((expected, 10, (double)mmr), (state.Tier, state.Pdl, state.Mmr));
        if (expected == 18) Assert.Equal(19, state.Progress(90, Win).Tier);
    }

    [Fact]
    public void ResetsApplyEachCenterInOrderEvenIfFirstOneLeavesMmrUnchanged()
    {
        var state = Placed(13, 50) with { Mmr = 1400 };
        var skipped = state.NextSeason([1400, 800, 900]);
        var sequential = state.NextSeason([1400]).NextSeason([800]).NextSeason([900]);
        Assert.Equal(1100, skipped.Mmr);
        Assert.Equal(2, skipped.InactiveSeasons);
        Assert.Equal(skipped, sequential);
    }

    [Fact]
    public void ReturningPlayerKeepsLastCompletedTierAfterMissedAndIncompleteSeasons()
    {
        var first = Placed(17, 112) with { SeriesWins = 1, SeriesLosses = 1, RetryAdvantage = true, Mmr = 1675 };
        var next = first.NextSeason([1000, 1000, 1000]);
        Assert.Equal(new RatingState(1200, PreviousTier: 17, InactiveSeasons: 2), next);
        var incomplete = Duel(next, Loss, 1200, abandoned: true, experience: 99);
        Assert.Equal((1125d, 1, 0), (incomplete.State.Mmr, incomplete.State.Games, incomplete.State.Points));
        Assert.Null(incomplete.PdlChange);
        var again = incomplete.State.NextSeason([900]);
        Assert.Equal(1050, again.Mmr);
        Assert.Equal(0, again.InactiveSeasons);
        Assert.Equal(17, again.PreviousTier);
        for (var i = 0; i < 5; i++) again = Duel(again, Draw, 1050, experience: 100 + i).State;
        Assert.Equal((14, 10, 1), (again.Tier, again.Pdl, again.Shields));
        Assert.Equal((1675d, 112, 1, 1), (first.Mmr, first.Points, first.SeriesWins, first.SeriesLosses));
    }

    [Fact]
    public void IncompleteFirstSeasonStillGrantsFiveAndOnlyFiveRecalibrationGames()
    {
        var state = new RatingState(Games: 2).NextSeason([800]);
        for (var i = 0; i < 5; i++)
        {
            Assert.Null(state.Division);
            Assert.Null(state.Pdl);
            Assert.Null(state.League);
            var result = Duel(state, Win, state.Mmr, experience: 50 + i);
            Assert.Null(result.PdlChange);
            Assert.Equal(state.Mmr + 60, result.State.Mmr);
            state = result.State;
        }
        Assert.Equal((11, 10, 1), (state.Tier, state.Pdl, state.Shields));
        Assert.Equal(1115, Duel(state, Win, 1100, experience: 55).State.Mmr);
    }
}
