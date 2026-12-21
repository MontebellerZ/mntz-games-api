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
