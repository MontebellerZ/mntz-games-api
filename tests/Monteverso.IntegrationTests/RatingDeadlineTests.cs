using Microsoft.EntityFrameworkCore;
using Monteverso.Games;
using Monteverso.Platform.Ratings;
using Xunit;

namespace Monteverso.Integration;

public sealed partial class OnlineGameTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkerSettlesAnUntimedTableWithoutAnotherRequestEvenAcrossRollover(bool polling)
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        var (alice, beto) = await TwoPlayers(host, a, b);
        var db = host.Schema;
        var start = host.Clock.GetUtcNow();
        var deadline = start.AddSeconds(polling ? 70 : 60);
        db.Seasons.AddRange(new Season { Id = 1, StartsAt = start }, new Season { Id = 2, StartsAt = deadline.AddMilliseconds(1) });
        db.Ratings.AddRange(SeedRank(alice, 10, 50, category: "Clássicas"), SeedRank(beto, 10, 50, category: "Clássicas"));
        await db.SaveChangesAsync();
        var path = await Pair(a, b, "sem-limite");
        var whiteId = await White(db, path);
        var white = whiteId == alice ? a : b;
        if (polling)
        {
            host.Clock.Advance(TimeSpan.FromSeconds(10));
            var view = await Send(white, HttpMethod.Get, path);
            Assert.Null(view["seats"]![0]!["abandonMs"]);
            Assert.True(view["seats"]![0]!["online"]!.GetValue<bool>());
        }
        Assert.Equal(deadline, await db.Matches.Select(m => m.Deadline).SingleAsync());
        host.Clock.Advance(TimeSpan.FromSeconds(61));
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await db.Matches.AnyAsync(m => m.FinishedAt != null, wait.Token))
            await Task.Delay(100, wait.Token);
        var ended = await db.Matches.AsNoTracking().Include(m => m.Seats).SingleAsync();
        Assert.Equal(("Abandono por desconexão", deadline, 1), (ended.Reason, ended.FinishedAt, ended.Version));
        Assert.True(ended.Deadline is null && ended.DeadlineSeat is null);
        var (gone, kept) = (ended.Seats.Single(s => s.Seat == 0), ended.Seats.Single(s => s.Seat == 1));
        Assert.Equal((2, GameOutcome.Loss, true), (gone.Place, gone.Outcome, gone.Abandoned));
        Assert.Equal(deadline, gone.LeftAt);
        Assert.Equal((1, GameOutcome.Win, false), (kept.Place, kept.Outcome, kept.Abandoned));
        Assert.Null(kept.LeftAt);
        var read = await Send(white, HttpMethod.Get, path);
        var result = read["rating"]!;
        Assert.Equal(1, result["season"]!.GetValue<int>());
        Assert.True(result["abandoned"]!.GetValue<bool>());
        Assert.Equal(-32, result["pdlChange"]!.GetValue<int>());
        var rows = await db.Ratings.AsNoTracking().ToListAsync();
        Assert.Equal(2, rows.Count);
        var loser = rows.Single(r => r.UserId == whiteId);
        var winner = rows.Single(r => r.UserId != whiteId);
        Assert.Equal((21, 970d, 18), (loser.Games, loser.Mmr, loser.Points));
        Assert.Equal((21, 1015d, 68), (winner.Games, winner.Mmr, winner.Points));
        Assert.All(rows, r => Assert.Equal(deadline, r.RankedAt));
        Assert.Empty((await Send(a, HttpMethod.Get, $"/api/games/{Damas}/ranking?category=Cl%C3%A1ssicas"))["items"]!.AsArray());
    }

    [Theory]
    [InlineData(59999, false)]
    [InlineData(60000, true)]
    public async Task OnlyReturningBeforeTheDeadlineLetsThePlayerResignWithoutAPenalty(int elapsed, bool abandoned)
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
        var whiteId = await White(db, path);
        var white = whiteId == alice ? a : b;
        var black = white == a ? b : a;
        var initial = await Send(black, HttpMethod.Get, path);
        Assert.Equal(65000, initial["seats"]![0]!["abandonMs"]!.GetValue<int>());
        Assert.Null(initial["seats"]![1]!["abandonMs"]);
        host.Clock.Advance(TimeSpan.FromMilliseconds(5000 + elapsed));
        var read = await Send(white, HttpMethod.Get, path);
        Assert.Equal(abandoned, read["finishedAt"] != null);
        if (!abandoned)
        {
            Assert.Null(read["seats"]![0]!["abandonMs"]);
            host.Clock.Advance(TimeSpan.FromMilliseconds(2));
            read = await Send(white, HttpMethod.Post, path + "/resign");
        }
        Assert.Equal(abandoned, read["rating"]!["abandoned"]!.GetValue<bool>());
        Assert.Equal(abandoned ? -32 : -22, read["rating"]!["pdlChange"]!.GetValue<int>());
        Assert.Equal(abandoned ? 970 : 985, (await db.Ratings.AsNoTracking().SingleAsync(r => r.UserId == whiteId)).Mmr);
    }

    [Theory]
    [InlineData(59000)]
    [InlineData(60000)]
    public async Task ClockBeforeOrTiedWithAbandonmentScoresOnceEvenWhenManyReadersSettle(int remaining)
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
        var table = await db.Matches.Include(m => m.Seats).SingleAsync();
        var (white, black) = (table.Seats.Single(s => s.Seat == 0), table.Seats.Single(s => s.Seat == 1));
        white.ClockMs = remaining;
        (table.Deadline, table.DeadlineSeat) = (table.TurnStartedAt.AddMilliseconds(remaining), 0);
        await db.SaveChangesAsync();
        host.Clock.Advance(TimeSpan.FromSeconds(70));
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Send(i % 2 == 0 ? a : b, HttpMethod.Get, path)));
        foreach (var view in responses)
        {
            Assert.Equal("Tempo esgotado", view["reason"]!.GetValue<string>());
            Assert.Equal(1, view["version"]!.GetValue<int>());
            Assert.False(view["rating"]!["abandoned"]!.GetValue<bool>());
            Assert.Equal(view["seat"]!.GetValue<int>() == 0 ? -22 : 18, view["rating"]!["pdlChange"]!.GetValue<int>());
            Assert.Equal(("loss", 0L), (view["seats"]![0]!["outcome"]!.GetValue<string>(), view["seats"]![0]!["clockMs"]!.GetValue<long>()));
        }
        var rows = await db.Ratings.AsNoTracking().ToDictionaryAsync(r => r.UserId);
        Assert.Equal((21, 985d, 28), (rows[white.UserId].Games, rows[white.UserId].Mmr, rows[white.UserId].Points));
        Assert.Equal((21, 1015d, 68), (rows[black.UserId].Games, rows[black.UserId].Mmr, rows[black.UserId].Points));
    }
}
