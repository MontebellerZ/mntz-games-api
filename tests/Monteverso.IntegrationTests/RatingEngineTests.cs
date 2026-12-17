using Monteverso.Ratings;
using Xunit;
using static Monteverso.Ratings.Outcome;

namespace Monteverso.Integration;

public sealed partial class RatingTests
{
    [Fact]
    public void EngineHasNoDependenciesBeyondTheRuntime()
    {
        var engine = typeof(RatingEngine).Assembly;
        Assert.NotEqual(typeof(Platform.Ratings.PlayerRating).Assembly, engine);
        Assert.All(engine.GetReferencedAssemblies(), dependency =>
            Assert.StartsWith("System.", dependency.Name, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(5, 860)]
    [InlineData(18, 860)]
    [InlineData(19, 860)]
    [InlineData(20, 815)]
    [InlineData(5000, 815)]
    public void EachPlayerUsesTheirOwnRatingExperienceBeforeTheGame(int games, int expected)
    {
        var result = RatingEngine.Calculate([new("a", new(Games: 5), games, 1, Win), new("b", new(), 0, 2, Loss)]);
        Assert.Equal(expected, result["a"].State.Mmr);
        Assert.Equal(740, result["b"].State.Mmr);
        Assert.Null(result["b"].PdlChange);
    }

    [Theory]
    [InlineData(5, 60, -60)]
    [InlineData(19, 60, -60)]
    [InlineData(20, 35, -35)]
    public void OnlyThePdlCeilingChangesDuringCalibration(int games, int win, int loss)
    {
        var behind = Placed(0, 0);
        var ahead = Placed(19, 90) with { Mmr = 990 };
        Assert.Equal(win, Duel(behind, Win, experience: games).PdlChange);
        Assert.Equal(loss, Duel(ahead, Loss, 990, experience: games).PdlChange);
        Assert.Equal(loss - 10, Duel(ahead, Loss, 990, true, games).PdlChange);
        Assert.Equal(5, Duel(ahead, Win, 990, experience: games).PdlChange);
        Assert.Equal(-5, Duel(behind with { Points = 10 }, Loss, experience: games).PdlChange);
        Assert.Equal(15, Duel(behind, Draw, 2000, experience: games).PdlChange);
        Assert.Equal(-15, Duel(ahead, Draw, 0, experience: games).PdlChange);
        var series = Placed(20, 110) with { SeriesWins = 0, SeriesLosses = 0, Mmr = 1110 };
        var result = Duel(series, Loss, 1110, true, games);
        Assert.Null(result.PdlChange);
        Assert.Equal(110 + loss - 10, result.State.Points);
    }

    [Fact]
    public void VisibleProgressNeverEntersEloEvenForAnUpsetDuringASeries()
    {
        var expected = 1000 + 30 * 10d / 11;
        var low = Duel(Placed(1, 50), Win, 1400);
        var high = Duel(Placed(20, 50), Win, 1400);
        var series = Duel(Placed(11, 109) with { SeriesWins = 0, SeriesLosses = 1, Shields = 1 }, Win, 1400);
        Assert.Equal(expected, low.State.Mmr, 10);
        Assert.Equal(expected, high.State.Mmr, 10);
        Assert.Equal(expected, series.State.Mmr, 10);
        Assert.Equal((35, 5), (low.PdlChange, high.PdlChange));
        Assert.Null(series.PdlChange);
        Assert.Equal((131, 1, 1), (series.State.Points, series.State.SeriesWins, series.State.SeriesLosses));
    }

    [Fact]
    public void MultiplayerUsesEachRivalOnlyOnceAndTheGameDecidesPointsForTiedPlaces()
    {
        var start = Placed(9, 50);
        Participant[] players = [
            new("one", start, 25, 1, Win),
            new("two", start, 25, 2, Win),
            new("three", start, 25, 2, Loss),
            new("four", start, 25, 4, Loss, Abandoned: true)
        ];
        var original = players.Select(p => p with { State = p.State with { } }).ToArray();
        var result = RatingEngine.Calculate(players);
        Assert.Equal(4, result.Count);
        Assert.Equal((1015d, 72), (result["one"].State.Mmr, result["one"].State.Pdl));
        Assert.Equal((1000d, 72), (result["two"].State.Mmr, result["two"].State.Pdl));
        Assert.Equal((1000d, 32), (result["three"].State.Mmr, result["three"].State.Pdl));
        Assert.Equal((970d, 22), (result["four"].State.Mmr, result["four"].State.Pdl));
        Assert.Equal(original, players);
        foreach (var p in players) Assert.NotSame(p.State, result[p.Id].State);
    }

    [Fact]
    public void ThreeWayDrawUsesPreMatchMeanExcludingSelfAndPairwiseExpectations()
    {
        Participant[] table = [
            new("low", Placed(7, 50) with { Mmr = 600 }, 20, 1, Draw),
            new("mid", Placed(10, 50), 20, 1, Draw),
            new("high", Placed(12, 50) with { Mmr = 1400 }, 20, 1, Draw)
        ];
        var result = RatingEngine.Calculate(table);
        var gain = 15 * (1 - 1d / 11 - 1d / 101);
        Assert.Equal(600 + gain, result["low"].State.Mmr, 9);
        Assert.Equal(1000, result["mid"].State.Mmr, 9);
        Assert.Equal(1400 - gain, result["high"].State.Mmr, 9);
        Assert.Equal((15, 0, -15), (result["low"].PdlChange, result["mid"].PdlChange, result["high"].PdlChange));
        foreach (var first in table)
        foreach (var second in table.Where(p => p != first))
        {
            var third = table.Single(p => p != first && p != second);
            var permuted = RatingEngine.Calculate([first, second, third]);
            foreach (var p in table) Assert.Equal(result[p.Id], permuted[p.Id]);
        }
    }

    [Fact]
    public void AbandonmentIsChargedAfterClampingIncludingSeriesAndChampionButNeverCreatesNegativePublicPoints()
    {
        foreach (var state in new[] {
            Placed(20, 90), Placed(21, 1000), Placed(20, 125) with { SeriesWins = 1, SeriesLosses = 0 }
        })
        {
            var resigned = Duel(state, Loss);
            var abandoned = Duel(state, Loss, abandoned: true);
            Assert.Equal(985, resigned.State.Mmr);
            Assert.Equal(970, abandoned.State.Mmr);
            Assert.Equal(state.Points - 35, resigned.State.Points);
            Assert.Equal(state.Points - 45, abandoned.State.Points);
            if (state.SeriesWins.HasValue)
            {
                Assert.Equal(1, abandoned.State.SeriesLosses);
                Assert.Null(abandoned.PdlChange);
                Assert.Null(abandoned.State.Pdl);
            }
            else Assert.Equal(-45, abandoned.PdlChange);
        }
        var capped = Duel(Placed(19, 2), Loss, abandoned: true);
        Assert.Equal((19, 0, -2), (capped.State.Tier, capped.State.Pdl, capped.PdlChange));
        var drop = Duel(capped.State, Loss);
        Assert.Equal((18, 65, 3), (drop.State.Tier, drop.State.Pdl, drop.State.Shields));
        Assert.Null(drop.PdlChange);
    }

    [Fact]
    public void InvalidTablesFailBeforeProducingAnUpdate()
    {
        Participant winner = new("a", new(), 10, 1, Win);
        Participant loser = new("b", new(), 10, 2, Loss);
        Assert.Throws<ArgumentNullException>(() => RatingEngine.Calculate(null!));
        Assert.Throws<ArgumentException>(() => RatingEngine.Calculate([]));
        Assert.Throws<ArgumentException>(() => RatingEngine.Calculate([winner]));
        foreach (var invalid in new[] {
            loser with { Id = "a" }, loser with { Id = " " }, loser with { Place = -1 },
            loser with { Place = 3 }, loser with { RatingGames = -1 }, loser with { Outcome = (Outcome)99 },
            loser with { Place = 1 }, loser with { Outcome = Win }, loser with { Abandoned = true, Outcome = Draw }
        }) Assert.ThrowsAny<ArgumentException>(() => RatingEngine.Calculate([winner, invalid]));
        Assert.ThrowsAny<ArgumentException>(() => RatingEngine.Calculate([winner with { Abandoned = true }, loser]));
        Assert.ThrowsAny<ArgumentException>(() => RatingEngine.Calculate([
            winner, loser with { Abandoned = true }, new("c", new(), 0, 3, Loss)]));
        Assert.ThrowsAny<ArgumentException>(() => RatingEngine.Calculate([
            winner with { Place = 2, Outcome = Draw }, loser with { Outcome = Draw }]));
        Assert.ThrowsAny<ArgumentException>(() => RatingEngine.Calculate([winner, null!]));
        Assert.ThrowsAny<ArgumentException>(() => RatingEngine.Calculate([winner, loser with { State = null! }]));
        Assert.Throws<ArgumentException>(() => winner.State.NextSeason([]));
        Assert.Throws<ArgumentOutOfRangeException>(() => winner.State.NextSeason([800, double.NaN]));
    }

    [Fact]
    public void InconsistentStatesAndNonFiniteValuesCannotBePersistedAsResults()
    {
        var rank = Placed(11, 0);
        RatingState[] invalid = [
            new(double.NaN), new(double.PositiveInfinity), new(double.NegativeInfinity),
            new(Games: -1), new(Games: 25), new(Games: 4, Tier: 1), new(Games: 4, Points: 20),
            new(Shields: 1), new(RetryAdvantage: true), new(PreviousTier: 22), new(InactiveSeasons: -1),
            Placed(-1, 0), Placed(22, 0), Placed(20, 100), Placed(21, -1),
            rank with { Shields = -1 }, rank with { Shields = 2 }, rank with { Shields = 4 }, rank with { SeriesWins = 0 },
            rank with { SeriesLosses = 1 }, rank with { SeriesWins = 2, SeriesLosses = 0 },
            rank with { SeriesWins = 1, SeriesLosses = -1 }, rank with { Tier = 10, SeriesWins = 0, SeriesLosses = 0 }
        ];
        foreach (var state in invalid)
            Assert.ThrowsAny<ArgumentException>(() => Duel(state, Draw));
        Assert.Throws<OverflowException>(() => Duel(Placed(21, int.MaxValue), Win));
        Assert.True(double.IsFinite(RatingState.Reset(double.MaxValue, [800])));
    }

    [Theory]
    [InlineData(112358, 2)]
    [InlineData(98371, 3)]
    [InlineData(34567, 8)]
    public void ReproducibleSeasonsPreserveMassAndVisibility(int seed, int size)
    {
        var random = new Random(seed);
        var states = Enumerable.Range(0, size).Select(_ => new RatingState(random.Next(400, 2201))).ToArray();
        for (var round = 0; round < 5000; round++)
        {
            if (round > 0 && round % 250 == 0) states = states.Select(s => s.NextSeason([800])).ToArray();
            var places = Enumerable.Range(1, size).OrderBy(_ => random.Next()).ToArray();
            var draw = random.Next(5) == 0;
            var abandoned = !draw && random.Next(11) == 0;
            var players = states.Select((state, i) => new Participant($"p{i}", state, round, draw ? 1 : places[i],
                draw ? Draw : places[i] == 1 ? Win : Loss, abandoned && places[i] == size)).ToArray();
            var result = RatingEngine.Calculate(players);
            var total = states.Sum(s => s.Mmr) - (abandoned ? 15 : 0);
            var context = $"seed={seed}, round={round}";
            Assert.True(Math.Abs(total - result.Values.Sum(c => c.State.Mmr)) < 1e-8, context);
            for (var i = 0; i < size; i++)
            {
                var before = states[i];
                var change = result[players[i].Id];
                var after = states[i] = change.State;
                Assert.True(after.Games == before.Games + 1 && double.IsFinite(after.Mmr), context);
                Assert.True(after.Tier is >= 0 and <= 21 && after.Shields is >= 0 and <= 3, context);
                Assert.True(after.Tier % 3 == 0 || after.Shields <= 1, context);
                Assert.True((after.League is null) == (after.Games < 5), context);
                Assert.True((after.Pdl is null) == (!after.Placed || after.SeriesWins.HasValue), context);
                Assert.True(after.Pdl is null or >= 0 && (after.Tier == 21 || after.Pdl is null or < 100), context);
                if (before.Pdl is null || after.Pdl is null) Assert.True(change.PdlChange is null, context);
                if (after.Tier < before.Tier)
                    Assert.True(before.Pdl == 0 && before.Shields == 0 && after.Pdl is >= 60 and <= 90 &&
                        after.Tier == before.Tier - 1 && players[i].Outcome == Loss, context);
                if (after.SeriesWins is not null)
                    Assert.True(after.Division == 3 && after.SeriesWins is 0 or 1 && after.SeriesLosses is 0 or 1, context);
            }
        }
    }
}
