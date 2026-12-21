using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Monteverso.Games;
using Monteverso.Games.Dixit;
using Monteverso.Platform;
using Monteverso.Platform.Matches.Application;
using Xunit;

namespace Monteverso.Integration;

public sealed partial class OnlineGameTests
{
    [Fact]
    public async Task DixitRoomAndQueueRespectTargetsCancellationAndAbandonmentRating()
    {
        await using var host = await TestHost.StartAsync();
        await OpenSeason(host);
        var (clients, ids, _) = await Players(host, "Ana", "Bia", "Caio", "Duda");
        try
        {
            var a = clients[0];
            var custom = new { game = "dixit", mode = "ranqueada-tempo-45", seats = 8, @public = false };
            await Send(a, HttpMethod.Post, "/api/lobby/queue", custom, status: 400);
            var lobby = await Send(a, HttpMethod.Post, "/api/lobby/rooms", custom);
            foreach (var guest in clients[1..3])
                await Send(guest, HttpMethod.Post, $"/api/lobby/rooms/{lobby["room"]!["code"]}/join");
            await Send(a, HttpMethod.Post, "/api/lobby/room/start");
            await Send(clients[1], HttpMethod.Post, "/api/lobby/ready");
            var path = Started(await Send(clients[2], HttpMethod.Post, "/api/lobby/ready"));
            var first = await Send(a, HttpMethod.Get, path);
            Assert.Equal(45, first["state"]!["targetScore"]!.GetValue<int>());
            Assert.Equal("colors", first["state"]!["phase"]!.GetValue<string>());
            await Task.WhenAll(clients[..3].Select((player, color) =>
                Send(player, HttpMethod.Post, path + "/actions", new { action = new { kind = "color", color } })));
            await Send(a, HttpMethod.Post, path + "/actions", new { action = new { kind = "color", color = 1 } }, 409);
            host.Clock.Advance(TimeSpan.FromSeconds(30));
            var dealing = await Send(a, HttpMethod.Get, path);
            Assert.Equal([0, 1, 2], Column(dealing, "colors").Order());
            Assert.Equal("deal", dealing["state"]!["phase"]!.GetValue<string>());
            Assert.All(Clocks(dealing), Assert.Null);
            host.Clock.Advance(TimeSpan.FromSeconds(5));
            var views = await Task.WhenAll(clients[..3].Select(player => Send(player, HttpMethod.Get, path)));
            var storyteller = Array.FindIndex(views, view => view["seat"]!.GetValue<int>() == view["state"]!["narrator"]!.GetValue<int>());
            var hand = Column(views[storyteller], "hand");
            Assert.Equal(7, hand.Length);
            await Send(clients[storyteller], HttpMethod.Post, path + "/actions", new { action = new { kind = "clue", cards = hand.Take(1), clue = "tempo" } });
            var second = await Send(clients[(storyteller + 1) % 3], HttpMethod.Get, path);
            Assert.Empty(Column(second, "hand").Intersect(hand));
            Assert.Empty(Column(second, "table"));
            Assert.Equal("tempo", second["state"]!["clue"]!.GetValue<string>());
            var clueAt = second["state"]!["plays"]![0]!["at"]!.GetValue<string>();
            var voters = Enumerable.Range(0, 3).Where(i => i != storyteller).ToArray();
            object Play(int i, string at) => new { action = new { kind = "play", cards = Column(views[i], "hand").Take(2), clueAt = at } };
            await Send(clients[voters[0]], HttpMethod.Post, path + "/actions", Play(voters[0], first["serverNow"]!.GetValue<string>()), 409);
            await Task.WhenAll(voters.Select(i => Send(clients[i], HttpMethod.Post, path + "/actions", Play(i, clueAt))));
            await Task.WhenAll(voters.Select(i => Send(clients[i], HttpMethod.Post, path + "/actions",
                new { action = new { kind = "vote", card = hand[0], clueAt } })));
            var result = await Send(a, HttpMethod.Get, path);
            Assert.Equal("reveal", result["state"]!["phase"]!.GetValue<string>());
            Assert.Equal([0, 2, 2], Column(result, "scores").Order());
            foreach (var player in clients[..2]) Assert.Null((await Send(player, HttpMethod.Post, path + "/draw"))["finishedAt"]);
            var cancelled = await Send(clients[2], HttpMethod.Post, path + "/draw");
            Assert.Equal("Desistência coletiva", cancelled["reason"]!.GetValue<string>());
            Assert.False(await host.Schema.Ratings.AnyAsync());

            foreach (var player in clients)
                await Send(player, HttpMethod.Post, "/api/lobby/queue", new { game = "dixit", mode = "ranqueada" });
            foreach (var player in clients[..3]) await Send(player, HttpMethod.Post, "/api/lobby/ready");
            path = Started(await Send(clients[3], HttpMethod.Post, "/api/lobby/ready"));
            Assert.Equal(30, (await Send(a, HttpMethod.Get, path))["state"]!["targetScore"]!.GetValue<int>());
            var ended = await Send(a, HttpMethod.Post, path + "/resign");
            Assert.True(ended["rating"]!["abandoned"]!.GetValue<bool>());
            Assert.Equal("loss", SeatOf(ended, ids["Ana"])["outcome"]!.GetValue<string>());
            Assert.Equal(3, Standing(ended).Count(p => p == (1, "win")));
            Assert.Equal(4, await host.Schema.Ratings.CountAsync(r => r.Game == "dixit" && r.Category == "Geral" && r.Games == 1));
        }
        finally { foreach (var client in clients) client.Dispose(); }
    }
}

public sealed class DixitTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    static readonly IGame Game = new DixitGame();

    static MatchTable Create(int count, string mode = "casual", string? offline = null, bool opening = false)
    {
        var random = new HighestRandom();
        var settings = Game.Info.Mode(mode)!;
        var match = MatchTable.Create(Game, settings, Enumerable.Range(0, count).Select(i => $"p{i}").ToArray(), random, Now);
        var table = new MatchTable(match, Game, settings, random, (user, _) => user == offline ? Now : null);
        if (!opening)
        {
            Advance(table);
            Advance(table);
        }
        return table;
    }

    static void Advance(MatchTable table) => Assert.True(table.Settle(table.Limit()!.Value.At));

    static void Act(MatchTable table, int seat, object action, int? seconds = null) =>
        table.Act(table.Seats[seat], JsonSerializer.SerializeToElement(action),
            seconds is int at ? Now.AddSeconds(at) : table.Match.TurnStartedAt);

    static JsonElement View(MatchTable table, int? seat) => JsonSerializer.SerializeToElement(Game.View(
        new(table.Match.StateJson, table.Mode, seat, table.Seats.Count, table.Awaiting, table.Finished)));

    static DixitState State(MatchTable table) => JsonSerializer.Deserialize<DixitState>(table.Match.StateJson)!;

    [Fact]
    public void ColorsAreExclusiveAndExchangeableForThirtySecondsBeforeDealingFromTheDrawnNarrator()
    {
        var t = Create(4, "casual-tempo", opening: true);
        Assert.Equal(3, State(t).Narrator);
        Assert.All(State(t).Hands, Assert.Empty);
        Assert.Throws<PlayException>(() => Act(t, 0, new { kind = "color", color = -1 }));
        for (var i = 0; i < 4; i++) Act(t, i, new { kind = "color", color = i });
        Assert.False(t.Settle(Now.AddSeconds(29)));
        Assert.Throws<PlayException>(() => Act(t, 1, new { kind = "color", color = 0 }, 29));
        Act(t, 0, new { kind = "color", color = 4 }, 29);
        Act(t, 1, new { kind = "color", color = 0 }, 29);
        Assert.Equal([4, 0, 2, 3], View(t, 2).GetProperty("Colors").Deserialize<int?[]>());
        Assert.True(t.Settle(Now.AddSeconds(30)));
        var deal = State(t).Deal!;
        Assert.Equal(Enumerable.Range(0, 24).Select(i => (i + 3) % 4), deal.Order);
        Assert.Equal([84, 80, 76, 72, 68, 64], State(t).Hands[3]);
        Assert.Empty(t.Awaiting);
        Assert.All(t.Seats, seat => Assert.Null(seat.ClockMs));
        Assert.False(t.Settle(deal.EndsAt.AddMilliseconds(-1)));
        Assert.Throws<PlayException>(() => Act(t, 3, new { kind = "clue", cards = new[] { 84 }, clue = "cedo" }));
        Assert.True(t.Settle(deal.EndsAt));
        Assert.Equal([3], t.Awaiting);
        Assert.Equal(90_000, t.Balance(t.Seats[3], deal.EndsAt));
        Assert.Throws<PlayException>(() => Act(t, 0, new { kind = "clue", cards = new[] { 83 }, clue = "não" }));
        Assert.Throws<PlayException>(() => Act(t, 3, new { kind = "color", color = 5 }));

        var idle = Create(8, opening: true);
        Act(idle, 5, new { kind = "color", color = 9 });
        Advance(idle);
        var colors = State(idle).Colors;
        Assert.Equal(9, colors[5]);
        Assert.Equal(8, colors.Distinct().Count());
        Assert.All(colors, color => Assert.InRange(color!.Value, 0, 9));
    }

    [Fact]
    public void ThreePlayersUseFiveCardsAndPrivateVotesThenRevealBonuses()
    {
        var t = Create(3);
        var hands = State(t).Hands;
        Assert.All(hands, hand => Assert.Equal(7, hand.Count));
        var answer = hands[2][0];
        Act(t, 2, new { kind = "clue", clue = "o céu", cards = new[] { answer } });
        Assert.Throws<PlayException>(() => Act(t, 1, new { kind = "play", cards = new[] { hands[1][0], hands[1][0] } }));
        Act(t, 0, new { kind = "play", cards = hands[0].Take(2) });
        var hidden = View(t, 1);
        Assert.Empty(hidden.GetProperty("Table").EnumerateArray());
        Assert.Empty(hidden.GetProperty("Own").EnumerateArray());
        Assert.Equal(hands[1], hidden.GetProperty("Hand").Deserialize<int[]>());
        Assert.Equal([5, 7, 6], hidden.GetProperty("HandCounts").Deserialize<int[]>()!);
        Act(t, 1, new { kind = "play", cards = hands[1].Take(2) });
        Assert.Equal(5, View(t, 0).GetProperty("Table").GetArrayLength());
        Assert.Throws<PlayException>(() => Act(t, 0, new { kind = "vote", card = hands[0][1] }));
        Assert.Throws<PlayException>(() => Act(t, 2, new { kind = "vote", card = hands[1][1] }));
        Act(t, 0, new { kind = "vote", card = answer });
        Assert.Equal(JsonValueKind.Null, View(t, 1).GetProperty("Vote").ValueKind);
        Assert.Empty(View(t, 1).GetProperty("History").EnumerateArray());
        Assert.Throws<PlayException>(() => Act(t, 0, new { kind = "vote", card = answer }));
        Act(t, 1, new { kind = "vote", card = hands[0][1] });
        var result = State(t);
        Assert.Equal([5, 0, 4], result.Scores);
        Assert.Equal([answer, hands[0][1], null], result.Previous!.Votes);
        Assert.Equal([1, 0, 0], Assert.Single(result.History).Bonuses!);
        Assert.Empty(t.Awaiting);
        var reveal = result.Reveal!;
        Assert.Equal([0, 1], reveal.Order);
        Assert.True(reveal.ResultsAt > reveal.StartedAt);
        Assert.Equal(reveal.ResultsAt.AddSeconds(10), t.Limit()!.Value.At);
        Assert.False(t.Settle(reveal.ResultsAt.AddMilliseconds(9999)));
        Assert.Equal(5, View(t, 2).GetProperty("Table").GetArrayLength());
        Assert.Throws<PlayException>(() => Act(t, 1, new { kind = "vote", card = answer }));
        Assert.True(t.Settle(reveal.EndsAt));
        var next = State(t);
        Assert.Equal(0, next.Narrator);
        Assert.Equal([0, 1, 2, 0, 1], next.Deal!.Order);
        Assert.Equal(5, next.Discard.Count);
        Assert.All(next.Hands, hand => Assert.Equal(7, hand.Count));
        Advance(t);
        Assert.Equal([0], t.Awaiting);
        Assert.Null(t.Limit());
    }

    [Theory]
    [InlineData(0, 0, 4, 3, 2)]
    [InlineData(1, 3, 5, 0, 0)]
    [InlineData(3, 0, 2, 2, 2)]
    public void ScoresEveryVoteEvenWhenNobodyGuesses(int hits, int a, int b, int c, int d)
    {
        var t = Create(4);
        var cards = State(t).Hands.Select(hand => hand[0]).ToArray();
        Act(t, 3, new { kind = "clue", clue = "viagem", cards = new[] { cards[3] } });
        for (var i = 0; i < 3; i++) Act(t, i, new { kind = "play", cards = new[] { cards[i] } });
        for (var i = 0; i < 3; i++) Act(t, i, new { kind = "vote", card = cards[i < hits ? 3 : i == 0 ? 1 : 0] });
        Assert.Equal([b, c, d, a], State(t).Scores);
    }

    static void PlayRound(MatchTable t, bool split = false)
    {
        var s = State(t);
        var narrator = s.Narrator!.Value;
        var answer = s.Hands[narrator][0];
        Act(t, narrator, new { kind = "clue", clue = "sonho", cards = new[] { answer } });
        foreach (var seat in t.Awaiting) Act(t, seat, new { kind = "play", cards = new[] { s.Hands[seat][0] } });
        foreach (var seat in t.Awaiting) Act(t, seat, new { kind = "vote", card = split && seat != 0 ? s.Hands[0][0] : answer });
    }

    [Fact]
    public void CrossingTheLineTogetherTiesDifferentTotalsAndKeepsEveryRound()
    {
        var t = Create(4, "casual-20");
        for (var i = 0; i < 12; i++)
        {
            PlayRound(t);
            Advance(t);
            Advance(t);
        }
        PlayRound(t, split: true);
        Assert.True(t.Finished);
        Assert.Equal([23, 18, 18, 21], State(t).Scores);
        Assert.Equal([1, 3, 3, 1], t.Seats.Select(seat => seat.Place));
        Assert.Equal(Enumerable.Range(1, 13), State(t).History.Select(r => r.Round));
        Assert.Equal(4, View(t, null).GetProperty("Table").GetArrayLength());
        Assert.Empty(View(t, null).GetProperty("Hand").EnumerateArray());
    }

    [Fact]
    public void EightPlayersCanReachOneHundredRecyclingOnlyDiscards()
    {
        var t = Create(8, "casual-100");
        var shuffled = false;
        while (!t.Finished)
        {
            var s = State(t);
            Assert.InRange(s.Round, 1, 60);
            Assert.Equal(Enumerable.Range(1, 84), s.Hands.SelectMany(h => h).Concat(s.Deck).Concat(s.Discard).Order());
            PlayRound(t);
            if (t.Finished) break;
            Advance(t);
            if (State(t).Deal is { ShuffleAfter: int after } deal)
            {
                Assert.Equal(s.Deck.Count, after);
                Assert.Equal(s.Discard.Count + 8, deal.Recycled);
                shuffled = true;
            }
            Advance(t);
        }
        Assert.True(shuffled);
        Assert.Equal(100, State(t).Scores.Max());
        Assert.Equal(7, t.Seats.Count(s => s.Outcome == GameOutcome.Win));
        Assert.Empty(View(t, null).GetProperty("Hand").EnumerateArray());
    }

    [Fact]
    public void SimultaneousDeadlinesDoNotEliminateOrRestartOtherClocks()
    {
        var t = Create(4, "casual-tempo");
        Assert.Equal([3], t.Awaiting);
        Assert.Equal(90_000, t.Seats[3].ClockMs);
        var cards = State(t).Hands.Select(hand => hand[0]).ToArray();
        Act(t, 3, new { kind = "clue", clue = "luz", cards = new[] { cards[3] } }, 110);
        Act(t, 0, new { kind = "play", cards = new[] { cards[0] } }, 120);
        Assert.Equal(50_000, t.Seats[1].ClockMs);
        Assert.True(t.Settle(Now.AddSeconds(170)));
        Assert.Equal([1, 2], State(t).Late.Keys);
        Assert.Null(t.Limit());
        Act(t, 0, new { kind = "warn", target = 1 }, 171);
        Act(t, 0, new { kind = "open", target = 1 }, 186);
        Act(t, 1, new { kind = "play", cards = new[] { cards[1] } }, 187);
        Assert.Null(State(t).Ballot);
        Act(t, 2, new { kind = "play", cards = new[] { cards[2] } }, 188);
        Assert.All(t.Playing.Take(3), seat => Assert.Equal(45_000, seat.ClockMs));
        Assert.Empty(State(t).Late);
    }

    [Fact]
    public void OfflineVoteRequiresWarningAndCooldownThenReducedMajorityEndsRankedGame()
    {
        var t = Create(4, "ranqueada", "p2");
        Act(t, 3, new { kind = "clue", clue = "longe", cards = State(t).Hands[3].Take(1) }, 40);
        Assert.False(t.Settle(Now.AddSeconds(99)));
        Assert.True(t.Settle(Now.AddSeconds(100)));
        Assert.False(t.Finished);
        var warn = new { kind = "warn", target = 2 };
        var open = new { kind = "open", target = 2 };
        Act(t, 0, warn, 100);
        Assert.Throws<PlayException>(() => Act(t, 0, open, 114));
        Act(t, 0, open, 115);
        Assert.Throws<PlayException>(() => Act(t, 2, new { kind = "ballot", target = 2, yes = false }, 116));
        Assert.False(t.Settle(Now.AddSeconds(129)));
        Assert.True(t.Settle(Now.AddSeconds(130)));
        Assert.Throws<PlayException>(() => Act(t, 1, warn, 189));
        Act(t, 1, warn, 190);
        Act(t, 1, open, 205);
        Assert.True(t.Finished);
        Assert.True(t.Seats[2].Abandoned);
        Assert.Equal(4, t.Seats[2].Place);
        Assert.All(t.Playing, s => Assert.Equal((1, GameOutcome.Win), (s.Place, s.Outcome)));
    }

    [Fact]
    public void CasualDepartureNeedsMajorityToContinueAndLaterExitsAreFree()
    {
        var t = Create(4, opening: true);
        t.Leave(t.Seats[2], false, Now);
        Assert.True(t.Seats[2].Abandoned);
        Act(t, 0, new { kind = "ballot", yes = true });
        Assert.NotNull(State(t).Ballot);
        Act(t, 1, new { kind = "ballot", yes = true });
        Assert.Null(State(t).Ballot);
        Assert.Equal(Now.AddSeconds(30), t.Limit()!.Value.At);
        Advance(t);
        Advance(t);
        var s = State(t);
        Assert.All(t.Playing, seat => Assert.Equal(7, s.Hands[seat.Seat].Count));
        Assert.Empty(s.Hands[2]);
        t.Leave(t.Seats[3], false, t.Match.TurnStartedAt);
        Assert.True(t.Finished);
        Assert.False(t.Seats[3].Abandoned);
        Assert.NotEqual(GameOutcome.Loss, t.Seats[3].Outcome);

        var idle = Create(5, opening: true);
        idle.Leave(idle.Seats[0], false, Now);
        Assert.False(idle.Settle(Now.AddSeconds(29)));
        Assert.True(idle.Settle(Now.AddSeconds(30)));
        Assert.True(idle.Finished);
        Assert.All(idle.Playing, seat => Assert.Equal(GameOutcome.Win, seat.Outcome));
    }

    [Fact]
    public void LeavingDuringRevealDoesNotScoreTheRoundAgainOrSkipTheNextNarrator()
    {
        var t = Create(5);
        PlayRound(t);
        t.Leave(t.Seats[0], false, t.Match.TurnStartedAt.AddSeconds(3));
        foreach (var seat in new[] { 1, 2, 3 }) Act(t, seat, new { kind = "ballot", yes = true });
        Advance(t);
        var s = State(t);
        Assert.Equal(2, s.Round);
        Assert.Single(s.History);
        Assert.Equal([1], t.Awaiting);
        Assert.Equal([2, 2, 2, 2, 0], s.Scores);
        Assert.Equal(Enumerable.Range(1, 84), s.Hands.SelectMany(h => h).Concat(s.Deck).Concat(s.Discard).Order());
    }
}
