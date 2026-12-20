using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Monteverso.Games.Checkers;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Lobby;
using Monteverso.Platform.Matches;
using Monteverso.Platform.Ratings;
using Xunit;

namespace Monteverso.Integration;

public sealed partial class OnlineGameTests
{
    static void AssertPublicRank(JsonNode rank)
    {
        string[] fields = ["category", "division", "games", "league", "pdl", "seriesLosses", "seriesWins", "shields"];
        Assert.Equal(fields, rank.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task MigrationRestoresWhenPlayersLastReachedTheirVisibleResultWithoutChangingHistory()
    {
        await using var scratch = await ScratchDatabase.CreateAsync();
        var db = scratch.Context;
        const string baseline = "20261215214713_CompetitiveRatings";
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(baseline);
        var start = DateTimeOffset.UtcNow.AddDays(-2);
        db.Seasons.Add(new Season { Id = 1, StartsAt = start });
        db.Users.AddRange(new AppUser { Id = "a", DisplayName = "Alice" }, new AppUser { Id = "b", DisplayName = "Beto" });
        await db.SaveChangesAsync();
        for (var games = 5; games <= 9; games++)
        {
            var a = new RankResponse("Blitz", games, "Prata", 3, games == 6 ? 98 : 99, null, null, games == 9 ? 0 : 1);
            var b = new RankResponse("Blitz", games, "Prata", 3, null, games < 8 ? 0 : 1, 1, 0);
            var white = new RatingResultResponse(1, games % 2 == 0 ? a : b, null, false);
            var black = new RatingResultResponse(1, games % 2 == 0 ? b : a, null, false);
            await InsertLegacy(db, new LegacyMatch
            {
                WhiteId = games % 2 == 0 ? "a" : "b", BlackId = games % 2 == 0 ? "b" : "a", Rhythm = "5+0",
                FinishedAt = start.AddMinutes(games), Result = "draw",
                RatingJson = JsonSerializer.Serialize(new { White = white, Black = black })
            });
        }
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Ratings (UserId, Game, Category, SeasonId, Mmr, Games, Tier, Points, Shields, SeriesWins, SeriesLosses, RetryAdvantage)
            VALUES ('a', 'Damas', 'Blitz', 1, 1100, 9, 11, 99, 0, NULL, NULL, 0),
                   ('b', 'Damas', 'Blitz', 1, 1300, 9, 11, 130, 0, 1, 1, 0),
                   ('a', 'Damas', 'Bullet', 1, 750, 4, 0, 0, 0, NULL, NULL, 0)
            """);
        var snapshots = await LegacyMatches(db);
        await RunScript(db, migrator.GenerateScript(baseline, "20261216155927_RatingCentersAndStandings",
            MigrationsSqlGenerationOptions.Idempotent), times: 2);
        var rows = await db.Ratings.Where(r => r.Category == "Blitz").ToDictionaryAsync(r => r.UserId);
        Assert.Equal(start.AddMinutes(7), rows["a"].RankedAt);
        Assert.Equal(start.AddMinutes(8), rows["b"].RankedAt);
        Assert.Equal((1100d, 1300d), (rows["a"].Mmr, rows["b"].Mmr));
        Assert.Null((await db.Ratings.SingleAsync(r => r.Category == "Bullet")).RankedAt);
        Assert.Equal(snapshots, await LegacyMatches(db));
    }

    [Fact]
    public async Task StandingsPageByVisibleRankOnlyAndNeverRevealPlacementOrSeriesInternals()
    {
        await using var host = await TestHost.StartAsync();
        using var http = host.Client();
        using var anonymous = host.Client();
        await SignUp(host, http, "Alice");
        var db = host.Schema;
        var now = host.Clock.GetUtcNow();
        db.Seasons.AddRange(new Season { Id = 1, StartsAt = now.AddDays(-1) }, new Season { Id = 2, StartsAt = now });
        for (var i = 0; i < 24; i++)
        {
            var id = $"user{i:D2}";
            db.Users.Add(new AppUser { Id = id, DisplayName = $"Player {i:D2}" });
            var rank = i switch
            {
                0 or 9 => SeedRank(id, 11, 99, season: 2),
                1 or 2 or 6 or 7 or 8 => SeedRank(id, 11, i == 2 ? 66 : 173, season: 2),
                3 => SeedRank(id, 21, 140, season: 2),
                4 => SeedRank(id, 21, 141, season: 2),
                5 => SeedRank(id, 12, 0, season: 2),
                23 => SeedRank(id, 0, 0, games: 4, season: 2),
                _ => SeedRank(id, 9, 90, season: 2)
            };
            rank.Mmr = 400 + 100 * i;
            rank.RankedAt = now.AddMinutes(-i);
            if (i is 1 or 2) (rank.SeriesWins, rank.SeriesLosses) = (0, 1);
            if (i == 6) (rank.SeriesWins, rank.SeriesLosses) = (1, 0);
            if (i == 7) (rank.SeriesWins, rank.SeriesLosses) = (0, 0);
            if (i == 8) (rank.SeriesWins, rank.SeriesLosses) = (1, 1);
            if (i is 12 or 13) rank.RankedAt = now.AddMinutes(-13);
            db.Ratings.Add(rank);
        }
        db.Ratings.AddRange(SeedRank("user23", 21, 999), SeedRank("user23", 21, 800, season: 2, game: "Outro"),
            SeedRank("user23", 21, 500, season: 2, category: "Rápidas"));
        await db.SaveChangesAsync();
        var ranking = $"/api/games/{Damas}/ranking";
        foreach (var path in new[] { ranking, "/api/seasons/current", $"/api/players/user23/ratings/{Damas}" })
            await Send(anonymous, HttpMethod.Get, path, status: 401);
        foreach (var query in new[] { "page=0", "page=-1", "page=2147483647", "category=Inválida", "category=" + new string('B', 25) })
            await Send(http, HttpMethod.Get, ranking + "?" + query, status: 400);
        await Send(http, HttpMethod.Get, $"/api/players/unknown/ratings/{Damas}", status: 404);
        Assert.Empty((await Send(http, HttpMethod.Get, ranking))["items"]!.AsArray());
        var first = await Send(http, HttpMethod.Get, ranking + "?category=Blitz");
        var next = await Send(http, HttpMethod.Get, ranking + "?category=Blitz&page=2");
        Assert.True(first["hasNext"]!.GetValue<bool>());
        Assert.False(next["hasNext"]!.GetValue<bool>());
        Assert.Equal(20, first["items"]!.AsArray().Count);
        Assert.Equal(3, next["items"]!.AsArray().Count);
        var entries = first["items"]!.AsArray().Concat(next["items"]!.AsArray()).ToArray();
        int[] order = [4, 3, 5, 6, 8, 7, 2, 1, 9, 0, 22, 21, 20, 19, 18, 17, 16, 15, 14, 12, 13, 11, 10];
        var expected = order.Select(i => $"user{i:D2}");
        Assert.Equal(expected, entries.Select(row => row!["id"]!.GetValue<string>()));
        Assert.Equal(Enumerable.Range(1, 23), entries.Select(row => row!["position"]!.GetValue<int>()));
        foreach (var row in entries)
        {
            Assert.Equal(["avatarUrl", "id", "name", "position", "rank"],
                row!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
            AssertPublicRank(row["rank"]!);
        }
        Assert.Equal(141, entries[0]!["rank"]!["pdl"]!.GetValue<int>());
        Assert.Null(entries[0]!["rank"]!["division"]);
        Assert.Null(entries[3]!["rank"]!["pdl"]);
        Assert.Null(entries[4]!["rank"]!["pdl"]);
        Assert.Empty((await Send(http, HttpMethod.Get, ranking + "?category=Blitz&page=3"))["items"]!.AsArray());
        var rapid = await Send(http, HttpMethod.Get, ranking + "?category=R%C3%A1pidas");
        Assert.Equal("user23", Assert.Single(rapid["items"]!.AsArray())!["id"]!.GetValue<string>());
        var profile = await Send(http, HttpMethod.Get, $"/api/players/user23/ratings/{Damas}");
        Assert.Equal(["Bullet", "Blitz", "Rápidas", "Clássicas"],
            profile["ranks"]!.AsArray().Select(r => r!["category"]!.GetValue<string>()));
        var blitz = profile["ranks"]!.AsArray().Single(r => r!["category"]!.GetValue<string>() == "Blitz")!;
        AssertPublicRank(blitz);
        Assert.Equal(4, blitz["games"]!.GetValue<int>());
        Assert.Null(blitz["league"]);
        Assert.Null(blitz["division"]);
        Assert.Null(blitz["pdl"]);
        Assert.DoesNotContain("mmr", profile.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DrawAtNinetyNineKeepsPriorityButOpeningAndWinningASeriesGameRestampIt()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        var (alice, beto) = await TwoPlayers(host, a, b);
        var db = host.Schema;
        var now = host.Clock.GetUtcNow();
        db.Seasons.Add(new Season { Id = 1, StartsAt = now.AddDays(-1) });
        var later = SeedRank(alice, 11, 99, 1200);
        var earlier = SeedRank(beto, 11, 99, 1210);
        later.RankedAt = now.AddMinutes(-1);
        earlier.RankedAt = now.AddMinutes(-2);
        db.Ratings.AddRange(later, earlier);
        await db.SaveChangesAsync();

        var path = await Pair(a, b);
        await Send(a, HttpMethod.Post, path + "/draw");
        await Send(b, HttpMethod.Post, path + "/draw");
        var ranking = await Send(a, HttpMethod.Get, $"/api/games/{Damas}/ranking?category=Blitz");
        Assert.Equal(beto, ranking["items"]![0]!["id"]!.GetValue<string>());
        var tied = await db.Ratings.AsNoTracking().ToDictionaryAsync(r => r.UserId);
        Assert.NotEqual(earlier.Mmr, tied[beto].Mmr);
        Assert.Equal((99, earlier.RankedAt), (tied[beto].Points, tied[beto].RankedAt));
        Assert.Equal((99, later.RankedAt), (tied[alice].Points, tied[alice].RankedAt));

        for (var wins = 0; wins <= 1; wins++)
        {
            host.Clock.Advance(TimeSpan.FromSeconds(1));
            var next = await Pair(a, b);
            await Send(a, HttpMethod.Post, next + "/resign");
            var series = await db.Ratings.AsNoTracking().SingleAsync(r => r.UserId == beto);
            Assert.Equal(wins, series.SeriesWins);
            Assert.Equal(host.Clock.GetUtcNow(), series.RankedAt);
        }
    }

    [Theory]
    [InlineData(false, 60, -60, 10, 20, "a+b")]
    [InlineData(true, 60, 70, 10, 20, "a+b")]
    [InlineData(true, 60, -60, 10, 20, "U+b")]
    [InlineData(true, 60, -60, 20, 20, "U+a")]
    [InlineData(true, 0, 0, 20, 10, "a+b")]
    [InlineData(true, 150, 900, 10, 2, "U+a")]
    [InlineData(true, 151, 900, 10, 2, null)]
    [InlineData(true, 700, -900, 89, 2, null)]
    [InlineData(true, 700, -900, 90, 2, "U+a")]
    public async Task QueueGroupsOnlyLiveTicketsOfTheSameModeByCurrentMmrAndAge(bool rated, int gapA, int gapB,
        int ageA, int ageB, string? expected)
    {
        await using var host = await TestHost.StartAsync();
        using var client = host.Client();
        await SignUp(host, client, "Alice");
        var db = host.Schema;
        var now = host.Clock.GetUtcNow();
        var user = await db.Users.Select(u => u.Id).SingleAsync();
        if (rated) db.Seasons.Add(new Season { Id = 1, StartsAt = now.AddDays(-1) });
        void Ticket(string id, int gap, int age, string game = Damas, string mode = "5+0", bool expired = false)
        {
            db.Users.Add(new AppUser { Id = id, DisplayName = "Player " + id });
            db.Tickets.Add(new LobbyTicket { UserId = id, Game = game, Mode = mode, QueuedAt = now.AddSeconds(-age),
                ExpiresAt = expired ? now : now.AddSeconds(30) });
            if (rated) db.Ratings.Add(SeedRank(id, id == "a" ? 21 : 0, 0, 1000 + gap));
        }
        // Alice's MMR is 1000: each distractor would take her seat (or the oldest one) if the queue accepted it.
        Ticket("expired", 0, 120, expired: true);
        Ticket("p1", 0, 110);
        Ticket("p2", 4000, 109);
        Ticket("other", 0, 100, mode: "3+2");
        Ticket("x1", 0, 99, game: "outro");
        Ticket("x2", 4000, 98, game: "outro");
        Ticket("b", gapB, ageB);
        Ticket("a", gapA, ageA);
        var checking = new LobbyRoom
        {
            Code = new string('c', 48), Game = Damas, Mode = "5+0", Capacity = 2, CreatedAt = now, CheckDeadline = now.AddSeconds(30),
            Members = [new RoomMember { UserId = "p1", JoinedAt = now, ExpiresAt = now.AddSeconds(30) },
                new RoomMember { UserId = "p2", JoinedAt = now, ExpiresAt = now.AddSeconds(30) }]
        };
        db.Rooms.Add(checking);
        if (rated) db.Ratings.AddRange(SeedRank(user, 0, 0), SeedRank("a", 10, 0, 200, category: "Rápidas"),
            SeedRank("b", 10, 0, 1000, game: "outro"));
        await db.SaveChangesAsync();

        var lobby = await Send(client, HttpMethod.Post, "/api/lobby/queue", new { game = Damas, mode = "5+0" });
        var formed = await db.Rooms.AsNoTracking().Where(r => r.Id != checking.Id)
            .Select(r => new { r.HostId, r.Capacity, r.CheckDeadline, Members = r.Members.Select(m => m.UserId).ToList() })
            .ToListAsync();
        string[] pairs = expected is null ? [] : [expected];
        Assert.Equal(pairs, formed.Select(r => string.Join('+', r.Members.Select(id => id == user ? "U" : id).Order(StringComparer.Ordinal))));
        Assert.All(formed, r =>
        {
            Assert.Null(r.HostId);
            Assert.Equal(2, r.Capacity);
            Assert.Equal(now.AddSeconds(60), r.CheckDeadline);
        });
        Assert.Equal(2, await db.RoomMembers.CountAsync(m => m.RoomId == checking.Id));
        Assert.False(await db.Tickets.AnyAsync(t => t.UserId == "expired"));
        Assert.Equal(Damas, lobby["queue"]!["game"]!.GetValue<string>());
        Assert.Equal("5+0", lobby["queue"]!["mode"]!.GetValue<string>());
        Assert.Null(lobby["matchId"]);
        if (expected?.StartsWith('U') != true)
        {
            Assert.Null(lobby["room"]);
            return;
        }

        var proposal = lobby["room"]!;
        Assert.True(proposal["proposal"]!.GetValue<bool>());
        Assert.Null(proposal["code"]);
        Assert.Empty(proposal["members"]!.AsArray());
        var partner = expected[2..];
        await db.RoomMembers.Where(m => m.UserId == partner).ExecuteUpdateAsync(s => s.SetProperty(m => m.Ready, true));
        var path = Started(await Send(client, HttpMethod.Post, "/api/lobby/ready"));
        var result = await Send(client, HttpMethod.Post, path + "/resign");
        Assert.Equal("Blitz", result["category"]!.GetValue<string>());
        Assert.NotNull(result["rating"]);
    }

    [Fact]
    public async Task QueueAndResultApplyAllSkippedResetsWithoutWritingInactiveSeasons()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        var (alice, beto) = await TwoPlayers(host, a, b);
        var db = host.Schema;
        var now = host.Clock.GetUtcNow();
        for (var i = 1; i <= 3; i++) db.Seasons.Add(new Season { Id = i, StartsAt = now.AddDays(i - 3) });
        db.Ratings.AddRange(SeedRank(alice, 12, 30, 1225), SeedRank(beto, 7, 60, 775),
            SeedRank(beto, 10, 60, 1000, season: 3), SeedRank(beto, 0, 0, 1700, games: 4, season: 2),
            SeedRank(alice, 18, 10, 1900, season: 2, game: "Outro"),
            SeedRank(alice, 20, 10, 2000, season: 2, category: "Rápidas"));
        await db.SaveChangesAsync();
        var path = await Pair(a, b);
        Assert.Equal(6, await db.Ratings.CountAsync());
        var centers = await db.RatingCenters.OrderBy(c => c.SeasonId).Select(c => c.Mmr).ToArrayAsync();
        Assert.Equal([1000d, 1000d], centers);
        await Send(a, HttpMethod.Post, path + "/draw");
        var draw = await Send(b, HttpMethod.Post, path + "/draw");
        Assert.Equal(3, draw["rating"]!["pdlChange"]!.GetValue<int>());
        var rows = await db.Ratings.AsNoTracking().Where(r => r.UserId == alice && r.Game == Damas && r.Category == "Blitz")
            .OrderBy(r => r.SeasonId).ToArrayAsync();
        Assert.Equal(2, rows.Length);
        Assert.Equal((1, 1225d, 30), (rows[0].SeasonId, rows[0].Mmr, rows[0].Points));
        Assert.Equal((3, 1, 12), (rows[1].SeasonId, rows[1].Games, rows[1].PreviousTier));
        Assert.Equal(1083.1922000236539, rows[1].Mmr, 8);
    }

    [Fact]
    public async Task SingleRatingGameUsesItsOwnClassifiedMediansInSeasonOrder()
    {
        await using var host = await TestHost.StartAsync();
        var db = host.Schema;
        for (var i = 1; i <= 4; i++)
            db.Seasons.Add(new Season { Id = i, StartsAt = host.Clock.GetUtcNow().AddDays(i - 4) });
        foreach (var id in new[] { "a", "b", "c", "d" })
            db.Users.Add(new AppUser { Id = id, DisplayName = "Player " + id });
        PlayerRating Rank(string id, int season, double mmr, int games = 5) =>
            SeedRank(id, 0, 0, mmr, games, season, "Única", "Outro");
        db.Ratings.AddRange(Rank("a", 1, 1400), Rank("b", 1, 800), Rank("c", 1, 400), Rank("d", 1, 1800, 4),
            Rank("b", 2, 900), Rank("c", 2, 1101), Rank("b", 3, 1900, 4), Rank("c", 4, 2200),
            SeedRank("a", 21, 10, 2500, 500, category: "Única"), SeedRank("a", 21, 10, 2500, 500, game: "Outro"));
        await db.SaveChangesAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var players = await RatingHistory.Load(db, "Outro", "Única", 4, ["a", "b", "c", "d"], CancellationToken.None);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        var centers = await db.RatingCenters.OrderBy(c => c.SeasonId).Select(c => c.Mmr).ToArrayAsync();
        Assert.Equal([800d, 1000.5, 1000.5], centers);
        Assert.Equal(5, players["a"].Games);
        Assert.Equal((2 * ((2 * 1200 + 1000.5) / 3) + 1000.5) / 3, players["a"].State.Mmr, 9);
        Assert.Equal((2 * 1900 + 1000.5) / 3, players["b"].State.Mmr, 9);
        Assert.Equal(2200, players["c"].State.Mmr);
        Assert.Equal(0, players["d"].State.Games);
    }

    [Fact]
    public async Task PreviousDeadlinesMustSettleBeforeConcurrentRequestsFreezeOneCenter()
    {
        await using var scratch = await ScratchDatabase.CreateAsync();
        var db = scratch.Context;
        await db.Database.MigrateAsync();
        var start = DateTimeOffset.UtcNow;
        db.Seasons.AddRange(new Season { Id = 1, StartsAt = start.AddDays(-1) }, new Season { Id = 2, StartsAt = start });
        db.Users.AddRange(new AppUser { Id = "a", DisplayName = "Alice" }, new AppUser { Id = "b", DisplayName = "Beto" });
        var late = new Match
        {
            Game = Damas, Mode = "3+2", Category = "Blitz", StateJson = "{}", CreatedAt = start.AddHours(-1),
            TurnStartedAt = start.AddHours(-1), Deadline = start.AddTicks(-1), DeadlineSeat = 0,
            Seats = [new MatchSeat { Seat = 0, UserId = "a" }, new MatchSeat { Seat = 1, UserId = "b" }]
        };
        db.Matches.Add(late);
        var alice = SeedRank("a", 12, 50, 1200);
        db.Ratings.Add(alice);
        await db.SaveChangesAsync();
        async Task<double> Load()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(scratch.ConnectionString).Options;
            await using var context = new AppDbContext(options);
            await using var tx = await context.Database.BeginTransactionAsync();
            var ratings = new MatchRatings(context, new Seasons(context, new Clock()));
            var history = await ratings.Load(Damas, "Blitz", 2, ["a"], CancellationToken.None);
            await context.SaveChangesAsync();
            await tx.CommitAsync();
            return history["a"].State.Mmr;
        }
        var pending = await Assert.ThrowsAsync<PlayException>(Load);
        Assert.Equal(503, pending.Status);
        Assert.Empty(await db.RatingCenters.ToListAsync());
        late.FinishedAt = late.Deadline;
        late.Deadline = null;
        late.DeadlineSeat = null;
        alice.Mmr = 1185;
        await db.SaveChangesAsync();
        var results = await Task.WhenAll(Load(), Load(), Load());
        Assert.All(results, mmr => Assert.Equal(1185, mmr));
        Assert.Equal(1185, (await db.RatingCenters.SingleAsync()).Mmr);
    }
}
