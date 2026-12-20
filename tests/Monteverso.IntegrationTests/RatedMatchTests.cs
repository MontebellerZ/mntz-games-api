using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Monteverso.Games.Checkers;
using Monteverso.Games.Checkers.Domain;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Ratings;
using Xunit;

namespace Monteverso.Integration;

public sealed partial class OnlineGameTests
{
    const string Damas = CheckersGame.Id;

    static PlayerRating SeedRank(string user, int tier, int points, double mmr = 1000, int games = 20,
        int season = 1, string category = "Blitz", string game = Damas) => new()
    {
        UserId = user, Game = game, Category = category, SeasonId = season,
        Mmr = mmr, Games = games, Tier = tier, Points = points
    };

    static string Started(JsonNode lobby)
    {
        Assert.Null(lobby["room"]);
        Assert.Null(lobby["queue"]);
        return "/api/matches/" + lobby["matchId"]!.GetValue<string>();
    }

    /// <summary>Both queue for the same mode and confirm the proposal; returns the match path.</summary>
    static async Task<string> Pair(HttpClient a, HttpClient b, string mode = "5+0")
    {
        await Send(a, HttpMethod.Post, "/api/lobby/queue", new { game = Damas, mode });
        var proposal = (await Send(b, HttpMethod.Post, "/api/lobby/queue", new { game = Damas, mode }))["room"]!;
        Assert.True(proposal["proposal"]!.GetValue<bool>());
        Assert.Null((await Send(a, HttpMethod.Post, "/api/lobby/ready"))["matchId"]);
        return Started(await Send(b, HttpMethod.Post, "/api/lobby/ready"));
    }

    /// <summary>The host opens a private room, the guest joins by its link and confirms the start.</summary>
    static async Task<string> RoomPair(HttpClient host, HttpClient guest, string mode)
    {
        var room = await Send(host, HttpMethod.Post, "/api/lobby/rooms", new { game = Damas, mode, @public = false });
        await Send(guest, HttpMethod.Post, $"/api/lobby/rooms/{room["room"]!["code"]!.GetValue<string>()}/join");
        await Send(host, HttpMethod.Post, "/api/lobby/room/start");
        return Started(await Send(guest, HttpMethod.Post, "/api/lobby/ready"));
    }

    static JsonNode SeatOf(JsonNode view, string user) =>
        view["seats"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == user)!;

    static Guid MatchId(string path) => Guid.Parse(path[(path.LastIndexOf('/') + 1)..]);

    /// <summary>Seats are shuffled when a match starts; seat 0 plays white.</summary>
    static Task<string> White(AppDbContext db, string path)
    {
        var id = MatchId(path);
        return db.MatchSeats.Where(s => s.MatchId == id && s.Seat == CheckersGame.White).Select(s => s.UserId).SingleAsync();
    }

    static async Task<(string Alice, string Beto)> TwoPlayers(TestHost host, HttpClient a, HttpClient b)
    {
        await SignUp(host, a, "Alice");
        await SignUp(host, b, "Beto");
        var ids = await host.Schema.Users.ToDictionaryAsync(u => u.DisplayName, u => u.Id);
        return (ids["Alice"], ids["Beto"]);
    }

    [Fact]
    public async Task LegacyExcessLeagueShieldsAreCappedWithoutRegrantingSpentProtection()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        var (alice, beto) = await TwoPlayers(host, a, b);
        var db = host.Schema;
        Assert.False(db.Database.HasPendingModelChanges());
        db.Seasons.Add(new Season { Id = 1, StartsAt = host.Clock.GetUtcNow() });
        var legacy = SeedRank(alice, 13, 0);
        legacy.Shields = 3;
        legacy.RankedAt = host.Clock.GetUtcNow().AddHours(-1);
        db.Ratings.AddRange(legacy, SeedRank(beto, 13, 0));
        await db.SaveChangesAsync();
        var profile = await Send(a, HttpMethod.Get, $"/api/players/{alice}/ratings/{Damas}");
        Assert.Equal(Damas, profile["game"]!.GetValue<string>());
        var blitz = profile["ranks"]!.AsArray().Single(r => r!["category"]!.GetValue<string>() == "Blitz")!;
        Assert.Equal(1, blitz["shields"]!.GetValue<int>());
        var path = await Pair(a, b);
        await Send(a, HttpMethod.Post, path + "/resign");
        var after = await db.Ratings.AsNoTracking().ToDictionaryAsync(r => r.UserId);
        Assert.Equal((13, 0, 0), (after[alice].Tier, after[alice].Points, after[alice].Shields));
        Assert.Equal(legacy.RankedAt, after[alice].RankedAt);
        Assert.Equal(host.Clock.GetUtcNow(), after[beto].RankedAt);
        Assert.Equal(0, after[beto].Shields);
    }

    [Fact]
    public async Task SeriesDrawAndFinishPersistPrivatePointsButHistoricalSnapshotNeverChanges()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        using var visitor = host.Client();
        var (alice, beto) = await TwoPlayers(host, a, b);
        await SignUp(host, visitor, "Cris");
        var db = host.Schema;
        db.Seasons.Add(new Season { Id = 1, StartsAt = host.Clock.GetUtcNow() });
        var first = SeedRank(alice, 11, 111, 1200);
        var second = SeedRank(beto, 11, 119, 1240);
        first.SeriesWins = second.SeriesWins = 1;
        first.SeriesLosses = second.SeriesLosses = 1;
        first.RankedAt = second.RankedAt = host.Clock.GetUtcNow().AddMinutes(-10);
        db.Ratings.AddRange(first, second);
        await db.SaveChangesAsync();
        var path = await Pair(a, b);
        var offer = await Send(a, HttpMethod.Post, path + "/draw");
        Assert.Null(offer["rating"]);
        Assert.True(SeatOf(offer, alice)["drawOffered"]!.GetValue<bool>());
        var draw = await Send(b, HttpMethod.Post, path + "/draw");
        Assert.Equal("Empate por acordo", draw["reason"]!.GetValue<string>());
        Assert.All(draw["seats"]!.AsArray(), s => Assert.Equal(("draw", 1), (s!["outcome"]!.GetValue<string>(), s["place"]!.GetValue<int>())));
        var snapshot = draw["rating"]!;
        AssertPublicRank(snapshot["rank"]!);
        Assert.Null(snapshot["pdlChange"]);
        Assert.Null(snapshot["rank"]!["pdl"]);
        Assert.Equal(1, snapshot["rank"]!["seriesWins"]!.GetValue<int>());
        Assert.Equal(1, snapshot["rank"]!["seriesLosses"]!.GetValue<int>());
        var series = await db.Ratings.AsNoTracking().ToDictionaryAsync(r => r.UserId);
        Assert.Equal((112, 118), (series[alice].Points, series[beto].Points));
        Assert.All(series.Values, row => Assert.Equal(first.RankedAt, row.RankedAt));
        var drawId = MatchId(path);
        Task<List<string>> Snapshots() => db.MatchSeats.AsNoTracking().Where(s => s.MatchId == drawId).OrderBy(s => s.Seat)
            .Select(s => s.RatingJson!).ToListAsync();
        var saved = await Snapshots();
        Assert.Equal(2, saved.Count);
        Assert.All(saved, json =>
        {
            Assert.DoesNotContain("mmr", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("points", json, StringComparison.OrdinalIgnoreCase);
        });
        var thirdParty = await Send(visitor, HttpMethod.Get, path);
        Assert.Null(thirdParty["seat"]);
        Assert.Null(thirdParty["rating"]);
        Assert.False(thirdParty["canRematch"]!.GetValue<bool>());

        await Send(a, HttpMethod.Post, path + "/rematch");
        var accepted = await Send(b, HttpMethod.Post, path + "/rematch");
        var next = $"/api/matches/{accepted["rematchId"]!.GetValue<string>()}";
        var loss = (await Send(b, HttpMethod.Post, next + "/resign"))["rating"]!;
        var win = (await Send(a, HttpMethod.Get, next))["rating"]!;
        Assert.Null(loss["pdlChange"]);
        Assert.Null(win["pdlChange"]);
        Assert.Equal("Ouro", win["rank"]!["league"]!.GetValue<string>());
        Assert.Equal(3, win["rank"]!["shields"]!.GetValue<int>());
        Assert.Equal("Prata", loss["rank"]!["league"]!.GetValue<string>());
        Assert.Equal(90, loss["rank"]!["pdl"]!.GetValue<int>());
        var after = await db.Ratings.AsNoTracking().ToDictionaryAsync(r => r.UserId);
        Assert.True(after[beto].RetryAdvantage);
        Assert.False(after[alice].RetryAdvantage);
        Assert.All(after.Values, row => {
            Assert.Equal(22, row.Games);
            Assert.Equal(host.Clock.GetUtcNow(), row.RankedAt);
            Assert.Null(row.SeriesWins);
            Assert.Null(row.SeriesLosses);
        });
        Assert.Equal(snapshot.ToJsonString(), (await Send(b, HttpMethod.Get, path))["rating"]!.ToJsonString());
        Assert.Equal(saved, await Snapshots());
    }

    [Fact]
    public async Task IncompleteSeasonAndDebutIgnoreOtherGamesAndCategories()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        var (alice, beto) = await TwoPlayers(host, a, b);
        var db = host.Schema;
        db.Seasons.AddRange(new Season { Id = 1, StartsAt = host.Clock.GetUtcNow().AddDays(-1) },
            new Season { Id = 2, StartsAt = host.Clock.GetUtcNow() });
        db.Ratings.AddRange(SeedRank(alice, 0, 0, 800, games: 4), SeedRank(alice, 12, 31, category: "Rápidas"),
            SeedRank(beto, 15, 60, game: "Outro jogo"));
        await db.SaveChangesAsync();

        var first = await Pair(a, b);
        await Send(b, HttpMethod.Post, first + "/resign");
        async Task<PlayerRating> Current(string id) => await db.Ratings.AsNoTracking().SingleAsync(r =>
            r.UserId == id && r.SeasonId == 2 && r.Game == Damas && r.Category == "Blitz");
        Assert.Equal(860, (await Current(alice)).Mmr);
        Assert.Equal(740, (await Current(beto)).Mmr);
        Assert.Null((await Current(alice)).RankedAt);
        Assert.Equal(800, await db.RatingCenters.Select(c => c.Mmr).SingleAsync());
        var second = await RoomPair(a, b, "3+2");
        await Send(a, HttpMethod.Post, second + "/resign");
        var expected = 860 - 120 / (1 + Math.Pow(10, -120d / 400));
        Assert.Equal(expected, (await Current(alice)).Mmr, 9);
        Assert.Equal(2, (await Current(alice)).Games);
        Assert.Equal(4, (await db.Ratings.AsNoTracking().SingleAsync(r =>
            r.UserId == alice && r.Category == "Blitz" && r.SeasonId == 1)).Games);
    }

    [Fact]
    public async Task TwentiethGameCountsOnlyThisRatingAcrossSeasonsAndSharedRhythms()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        var (alice, beto) = await TwoPlayers(host, a, b);
        var db = host.Schema;
        db.Seasons.AddRange(new Season { Id = 1, StartsAt = host.Clock.GetUtcNow().AddDays(-1) },
            new Season { Id = 2, StartsAt = host.Clock.GetUtcNow() });
        db.Ratings.AddRange(SeedRank(alice, 10, 50, games: 14), SeedRank(beto, 10, 50, games: 15),
            SeedRank(alice, 0, 0, games: 5, season: 2), SeedRank(beto, 0, 0, games: 5, season: 2),
            SeedRank(alice, 21, 120, 2250, 500, category: "Clássicas"),
            SeedRank(alice, 21, 220, 2300, 500, game: "Outro jogo"));
        await db.SaveChangesAsync();
        async Task<PlayerRating> Current(string id, string category = "Blitz") =>
            await db.Ratings.AsNoTracking().SingleAsync(r => r.UserId == id && r.SeasonId == 2 &&
                r.Game == Damas && r.Category == category);

        var first = await Pair(a, b, "3+0");
        await Send(b, HttpMethod.Post, first + "/resign");
        var twentieth = await Current(alice);
        Assert.Equal((1060d, 60, 6), (twentieth.Mmr, twentieth.Points, twentieth.Games));
        Assert.Equal(985, (await Current(beto)).Mmr);
        var second = await Pair(a, b, "5+3");
        await Send(a, HttpMethod.Post, second + "/resign");
        var next = await Current(alice);
        Assert.Equal(1060 - 30 / (1 + Math.Pow(10, -75d / 400)), next.Mmr, 9);
        Assert.Equal(7, next.Games);

        var rapid = await Pair(a, b, "10+0");
        await Send(b, HttpMethod.Post, rapid + "/resign");
        var debut = await Current(alice, "Rápidas");
        Assert.Equal((860d, 1, 0), (debut.Mmr, debut.Games, debut.Points));
        Assert.Null(debut.PreviousTier);
        Assert.Equal(next.Mmr, (await Current(alice)).Mmr);
    }

    [Fact]
    public async Task OnlyFullyInactiveSeasonsIncreaseTheDropAcrossFiveSeparateRequests()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        var (alice, beto) = await TwoPlayers(host, a, b);
        var db = host.Schema;
        for (var i = 1; i <= 3; i++)
            db.Seasons.Add(new Season { Id = i, StartsAt = host.Clock.GetUtcNow().AddDays(i - 3) });
        var incomplete = SeedRank(beto, 0, 0, 800, 1, season: 2);
        incomplete.PreviousTier = 17;
        db.Ratings.AddRange(SeedRank(alice, 17, 90, 800), SeedRank(beto, 17, 75, 800), incomplete,
            SeedRank(alice, 21, 300, 2400, season: 2, category: "Rápidas"));
        await db.SaveChangesAsync();
        for (var i = 1; i <= 5; i++)
        {
            var path = await Pair(a, b);
            await Send(a, HttpMethod.Post, path + "/draw");
            await Send(b, HttpMethod.Post, path + "/draw");
            var rows = await db.Ratings.AsNoTracking().Where(r => r.SeasonId == 3).ToDictionaryAsync(r => r.UserId);
            Assert.All(rows.Values, r => Assert.Equal((800d, i, 17), (r.Mmr, r.Games, r.PreviousTier)));
            if (i < 5) Assert.All(rows.Values, r => Assert.Null(r.RankedAt));
            else
            {
                Assert.Equal(11, rows[alice].Tier);
                Assert.Equal(14, rows[beto].Tier);
                Assert.All(rows.Values, r => Assert.Equal((10, host.Clock.GetUtcNow()), (r.Points, r.RankedAt)));
            }
        }
    }

    [Fact]
    public async Task PromotionAndPlacementAwardProtectionBeforeTheFirstLossAtZero()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        var (alice, beto) = await TwoPlayers(host, a, b);
        var db = host.Schema;
        db.Seasons.Add(new Season { Id = 1, StartsAt = host.Clock.GetUtcNow() });
        db.Ratings.AddRange(SeedRank(alice, 9, 95, 1070), SeedRank(beto, 0, 0, 1070, games: 4));
        await db.SaveChangesAsync();
        var game = await Pair(a, b);
        await Send(b, HttpMethod.Post, game + "/resign");
        var ranks = await db.Ratings.AsNoTracking().ToDictionaryAsync(r => r.UserId);
        Assert.Equal((10, 1), (ranks[alice].Tier, ranks[alice].Shields));
        Assert.Equal((10, 10, 1), (ranks[beto].Tier, ranks[beto].Points, ranks[beto].Shields));
        for (var i = 0; i < 3; i++)
        {
            var path = await RoomPair(a, b, "5+0");
            var result = await Send(b, HttpMethod.Post, path + "/resign");
            var rank = result["rating"]!["rank"]!;
            Assert.Equal(i == 2 ? 1 : 2, rank["division"]!.GetValue<int>());
            Assert.Equal(i == 2 ? 82 : 0, rank["pdl"]!.GetValue<int>());
            Assert.Equal(new[] { 1, 0, 3 }[i], rank["shields"]!.GetValue<int>());
        }
    }

    [Fact]
    public async Task FailedWriteRollsBackBothRatingsAndFinishingMoveThenRetryScoresOnce()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        var (alice, beto) = await TwoPlayers(host, a, b);
        var db = host.Schema;
        db.Seasons.Add(new Season { Id = 1, StartsAt = host.Clock.GetUtcNow() });
        db.Ratings.AddRange(SeedRank(alice, 10, 50), SeedRank(beto, 10, 50));
        await db.SaveChangesAsync();
        var path = await Pair(a, b);
        var match = await db.Matches.SingleAsync();
        var board = new string('.', 64).ToCharArray();
        board[42] = 'w';
        board[35] = 'b';
        match.StateJson = JsonSerializer.Serialize(new CheckersMatch(new CheckersState(new string(board), true), []));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var whiteId = await White(db, path);
        var blackId = whiteId == alice ? beto : alice;
        var white = whiteId == alice ? a : b;
        var move = new { action = new { path = new[] { 42, 28 } }, version = 0 };
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE Ratings ADD CONSTRAINT RejectProgress CHECK (Games <= 20)");
        using (var rejected = await white.PostAsJsonAsync(path + "/actions", move))
            Assert.Equal(HttpStatusCode.InternalServerError, rejected.StatusCode);
        var pending = await db.Matches.AsNoTracking().Include(m => m.Seats).SingleAsync();
        Assert.Null(pending.FinishedAt);
        Assert.Null(pending.Reason);
        Assert.Equal(0, pending.Version);
        Assert.All(pending.Seats, s => Assert.True(s.Place is null && s.Outcome is null && s.RatingJson is null));
        Assert.Empty(JsonSerializer.Deserialize<CheckersMatch>(pending.StateJson)!.Moves);
        Assert.All(await db.Ratings.AsNoTracking().ToListAsync(), r => Assert.Equal((20, 1000d, 50), (r.Games, r.Mmr, r.Points)));
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE Ratings DROP CONSTRAINT RejectProgress");
        var won = await Send(white, HttpMethod.Post, path + "/actions", move);
        Assert.Equal(("win", 1), (SeatOf(won, whiteId)["outcome"]!.GetValue<string>(), SeatOf(won, whiteId)["place"]!.GetValue<int>()));
        Assert.Equal(("loss", 2), (SeatOf(won, blackId)["outcome"]!.GetValue<string>(), SeatOf(won, blackId)["place"]!.GetValue<int>()));
        Assert.Equal(1, won["version"]!.GetValue<int>());
        Assert.Equal(18, won["rating"]!["pdlChange"]!.GetValue<int>());
        await Send(white, HttpMethod.Post, path + "/actions", move, 409);
        var after = await db.Ratings.AsNoTracking().ToDictionaryAsync(r => r.UserId);
        Assert.Equal((21, 1015d, 68), (after[whiteId].Games, after[whiteId].Mmr, after[whiteId].Points));
        Assert.Equal((21, 985d, 28), (after[blackId].Games, after[blackId].Mmr, after[blackId].Points));
    }
}
