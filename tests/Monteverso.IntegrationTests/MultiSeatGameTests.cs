using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monteverso.Games;
using Monteverso.Platform.Ratings;
using Monteverso.Ratings;
using Xunit;

namespace Monteverso.Integration;

/// <summary>The platform hosting a game it knows nothing about: <see cref="BidsGame"/> has 3 to 5 seats and simultaneous turns.</summary>
public sealed partial class OnlineGameTests
{
    const string Lances = BidsGame.GameId;

    static void WithBids(IServiceCollection services)
    {
        services.AddSingleton<IGame, BidsGame>();
        services.RemoveAll<IGameRandom>();
        services.AddSingleton<IGameRandom, HighestRandom>();
    }

    static Task<JsonNode> Bid(HttpClient client, string path, int points, int? version = null, int status = 200) =>
        Send(client, HttpMethod.Post, path + "/actions", new { action = new { points }, version }, status);

    static int?[] Column(JsonNode view, string field) => view["state"]![field]!.AsArray().Select(n => n?.GetValue<int>()).ToArray();

    static long?[] Clocks(JsonNode view) => view["seats"]!.AsArray().Select(s => s!["clockMs"]?.GetValue<long>()).ToArray();

    static bool[] SeatFlags(JsonNode view, string flag) => view["seats"]!.AsArray().Select(s => s![flag]!.GetValue<bool>()).ToArray();

    static (int Place, string Outcome)[] Standing(JsonNode view) => view["seats"]!.AsArray()
        .Select(s => (s!["place"]!.GetValue<int>(), s["outcome"]!.GetValue<string>())).ToArray();

    static string Detail(JsonNode problem) => problem["detail"]!.GetValue<string>();

    static async Task<(HttpClient[] Clients, Dictionary<string, string> Ids, string[] Cookies)> Players(TestHost host, params string[] names)
    {
        var clients = names.Select((_, i) => host.Client($"198.51.100.{i + 1}")).ToArray();
        var cookies = new string[names.Length];
        for (var i = 0; i < names.Length; i++) cookies[i] = await SignUp(host, clients[i], names[i]);
        return (clients, await host.Schema.Users.ToDictionaryAsync(u => u.DisplayName, u => u.Id), cookies);
    }

    static async Task OpenSeason(TestHost host)
    {
        host.Schema.Seasons.Add(new Season { Id = 1, StartsAt = host.Clock.GetUtcNow() });
        await host.Schema.SaveChangesAsync();
    }

    [Fact]
    public async Task QueueSeatsThreeForSecretSimultaneousBidsAndRatesASharedVictory()
    {
        await using var host = await TestHost.StartAsync(WithBids);
        var clock = host.Clock;
        await OpenSeason(host);
        string[] names = ["Ana", "Bia", "Caio", "Duda"];
        var (clients, ids, _) = await Players(host, names);
        try
        {
            var (a, b, c, d) = (clients[0], clients[1], clients[2], clients[3]);

            // The catalog describes the new game without any change to the platform.
            var listed = (await Send(a, HttpMethod.Get, "/api/games")).AsArray();
            Assert.Contains(listed, g => g!["id"]!.GetValue<string>() == Damas);
            var game = listed.Single(g => g!["id"]!.GetValue<string>() == Lances)!;
            Assert.Equal(("Lances", "Variante", false), (game["name"]!.GetValue<string>(), game["modeLabel"]!.GetValue<string>(),
                game["agreedDraws"]!.GetValue<bool>()));
            Assert.Equal(["Geral"], game["categories"]!.AsArray().Select(n => n!.GetValue<string>()));
            var modes = game["modes"]!.AsArray();
            Assert.Equal([BidsGame.Timed, BidsGame.Clocked, BidsGame.Casual], modes.Select(m => m!["id"]!.GetValue<string>()));
            Assert.Equal(("Geral", 3, 5, 3), (modes[0]!["category"]!.GetValue<string>(), modes[0]!["minSeats"]!.GetValue<int>(),
                modes[0]!["maxSeats"]!.GetValue<int>(), modes[0]!["queueSeats"]!.GetValue<int>()));
            Assert.Null(modes[0]!["clock"]);
            Assert.Equal((60_000L, 5_000L), (modes[1]!["clock"]!["initialMs"]!.GetValue<long>(), modes[1]!["clock"]!["incrementMs"]!.GetValue<long>()));
            Assert.Null(modes[2]!["category"]);

            // The queue gathers exactly three players; the fourth keeps waiting.
            Task<JsonNode> Queue(HttpClient client) => Send(client, HttpMethod.Post, "/api/lobby/queue", new { game = Lances, mode = BidsGame.Timed });
            Assert.Null((await Queue(a))["room"]);
            Assert.Null((await Queue(b))["room"]);
            var proposal = (await Queue(c))["room"]!;
            Assert.Equal((true, 3, 3, 3), (proposal["proposal"]!.GetValue<bool>(), proposal["capacity"]!.GetValue<int>(),
                proposal["count"]!.GetValue<int>(), proposal["minSeats"]!.GetValue<int>()));
            Assert.Empty(proposal["members"]!.AsArray());
            var waiting = await Queue(d);
            Assert.Null(waiting["room"]);
            Assert.Equal(BidsGame.Timed, waiting["queue"]!["mode"]!.GetValue<string>());
            Assert.Null((await Send(a, HttpMethod.Post, "/api/lobby/ready"))["matchId"]);
            Assert.Null((await Send(b, HttpMethod.Post, "/api/lobby/ready"))["matchId"]);
            var path = Started(await Send(c, HttpMethod.Post, "/api/lobby/ready"));
            var still = await Send(d, HttpMethod.Get, "/api/lobby");
            Assert.Equal((true, true), (still["queue"] is not null, still["matchId"] is null));
            await Send(d, HttpMethod.Get, path, status: 404);

            var opening = await Send(a, HttpMethod.Get, path);
            Assert.Equal((Lances, "Lances", BidsGame.Timed, "Rápido", "Geral"), (opening["game"]!.GetValue<string>(),
                opening["gameName"]!.GetValue<string>(), opening["mode"]!.GetValue<string>(), opening["modeName"]!.GetValue<string>(),
                opening["category"]!.GetValue<string>()));
            Assert.Equal(5000, opening["graceMs"]!.GetValue<long>());
            Assert.Equal(new long?[] { 30_000, 30_000, 30_000 }, Clocks(opening));
            Assert.Equal([true, true, true], SeatFlags(opening, "awaited"));
            var seated = opening["seats"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()).ToArray();
            var players = seated.Select(id => clients[Array.IndexOf(names, ids.Single(p => p.Value == id).Key)]).ToArray();
            Assert.DoesNotContain(d, players);
            var (p0, p1, p2) = (players[0], players[1], players[2]);

            // Each seat only sees its own secret.
            for (var seat = 0; seat < 3; seat++)
            {
                var own = await Send(players[seat], HttpMethod.Get, path);
                Assert.Equal(seat, own["seat"]!.GetValue<int>());
                Assert.Equal(Enumerable.Range(0, 3).Select(s => s == seat ? s * 1000 + 999 : (int?)null).ToArray(), Column(own, "secrets"));
            }

            // Bidding during the opening grace neither starts the other timers nor shortens their grace.
            clock.Advance(TimeSpan.FromSeconds(2));
            var early = await Bid(p0, path, 2, version: 0);
            Assert.Equal((1, 3000L), (early["version"]!.GetValue<int>(), early["graceMs"]!.GetValue<long>()));
            Assert.Equal(new int?[] { 2, null, null }, Column(early, "bids"));
            Assert.Equal([false, true, true], SeatFlags(early, "awaited"));
            Assert.Equal(new long?[] { 30_000, 30_000, 30_000 }, Clocks(early));
            var hidden = await Send(p1, HttpMethod.Get, path);
            Assert.Equal(new int?[] { null, null, null }, Column(hidden, "bids"));
            Assert.Equal([true, false, false], hidden["state"]!["placed"]!.AsArray().Select(n => n!.GetValue<bool>()));

            Assert.Equal("Você já deu seu lance.", Detail(await Bid(p0, path, 1, status: 409)));
            foreach (var malformed in new object?[] { new { points = "três" }, new { }, null })
                Assert.Equal("Jogada inválida.", Detail(await Send(p1, HttpMethod.Post, path + "/actions", new { action = malformed }, 422)));
            Assert.Equal("O lance deve ser de 1 a 3 pontos.", Detail(await Bid(p1, path, 5, status: 422)));
            Assert.Equal("A partida mudou. Atualize a mesa.", Detail(await Bid(p1, path, 3, version: 0, status: 409)));
            // A malformed step from the game is refused and leaves the table untouched.
            using (var broken = await p1.PostAsJsonAsync(path + "/actions", new { action = new { points = BidsGame.Broken } }))
                Assert.Equal(HttpStatusCode.InternalServerError, broken.StatusCode);
            var intact = await Send(p1, HttpMethod.Get, path);
            Assert.Equal((1, true), (intact["version"]!.GetValue<int>(), intact["seats"]![1]!["awaited"]!.GetValue<bool>()));
            Assert.Equal(new int?[] { null, null, null }, Column(intact, "bids"));

            // Simultaneous timers run together once the grace is over.
            clock.Advance(TimeSpan.FromSeconds(4));
            var second = await Bid(p1, path, 3, version: 1);
            Assert.Equal(new long?[] { 30_000, 29_000, 29_000 }, Clocks(second));
            var round = await Bid(p2, path, 1);
            Assert.Equal(1, round["state"]!["round"]!.GetValue<int>());
            Assert.Equal(new int?[] { 2, 3, 1 }, Column(round, "scores"));
            Assert.Equal(new int?[] { null, null, null }, Column(round, "bids"));
            Assert.Equal(new long?[] { 30_000, 30_000, 30_000 }, Clocks(round));
            Assert.Equal([true, true, true], SeatFlags(round, "awaited"));

            // The last seat runs out of its phase timer and bids nothing: the two leaders share the first place.
            await Bid(p0, path, 3);
            await Bid(p1, path, 2);
            clock.Advance(BidsGame.Phase);
            var final = await Send(p0, HttpMethod.Get, path);
            Assert.Equal("Fim das rodadas", final["reason"]!.GetValue<string>());
            Assert.Equal([(1, "win"), (1, "win"), (3, "loss")], Standing(final));
            Assert.Equal(new int?[] { 3, 2, 0 }, Column(final, "bids"));
            Assert.Equal(new int?[] { 5, 5, 1 }, Column(final, "scores"));
            Assert.Equal(new int?[] { 999, 1999, 2999 }, Column(final, "secrets"));
            Assert.Equal(new long?[] { 30_000, 30_000, 0 }, Clocks(final));
            Assert.Equal([0.5, 0.5, 0], final["seats"]!.AsArray().Select(s => s!["score"]!.GetValue<double>()));
            Assert.Equal(("Geral", 1, false), (final["rating"]!["rank"]!["category"]!.GetValue<string>(),
                final["rating"]!["rank"]!["games"]!.GetValue<int>(), final["rating"]!["abandoned"]!.GetValue<bool>()));
            Assert.Null(final["rating"]!["rank"]!["league"]);

            var spectator = await Send(d, HttpMethod.Get, path);
            Assert.Null(spectator["seat"]);
            Assert.Null(spectator["rating"]);
            Assert.Equal(new int?[] { 999, 1999, 2999 }, Column(spectator, "secrets"));

            // Every seat is rated in the game's own category; the shared victory splits the gains evenly.
            var rows = await host.Schema.Ratings.AsNoTracking().ToListAsync();
            Assert.All(rows, r => Assert.Equal((Lances, "Geral", 1, 1), (r.Game, r.Category, r.SeasonId, r.Games)));
            var mmr = seated.Select(id => rows.Single(r => r.UserId == id).Mmr).ToArray();
            Assert.Equal(mmr[0], mmr[1], 6);
            Assert.True(mmr[0] > RatingState.BaseMmr && mmr[2] < RatingState.BaseMmr, string.Join(", ", mmr));
            Assert.Equal(3 * RatingState.BaseMmr, mmr.Sum(), 6);

            var history = await Send(p2, HttpMethod.Get, $"/api/players/{seated[2]}/history");
            var entry = Assert.Single(history["items"]!.AsArray())!;
            Assert.Equal((Lances, "Lances", "Rápido", 3, "loss"), (entry["game"]!.GetValue<string>(), entry["gameName"]!.GetValue<string>(),
                entry["modeName"]!.GetValue<string>(), entry["place"]!.GetValue<int>(), entry["outcome"]!.GetValue<string>()));
            Assert.Equal([(seated[0], 1, "win"), (seated[1], 1, "win")], entry["opponents"]!.AsArray()
                .Select(o => (o!["id"]!.GetValue<string>(), o["place"]!.GetValue<int>(), o["outcome"]!.GetValue<string>())));
            Assert.Single((await Send(p2, HttpMethod.Get, $"/api/players/{seated[2]}/history?game={Lances}"))["items"]!.AsArray());
            Assert.Empty((await Send(p2, HttpMethod.Get, $"/api/players/{seated[2]}/history?game={Damas}"))["items"]!.AsArray());

            // Placements stay off the leaderboard; the profile shows the game's single category.
            var ranking = await Send(d, HttpMethod.Get, $"/api/games/{Lances}/ranking");
            Assert.Equal(["Geral"], ranking["categories"]!.AsArray().Select(n => n!.GetValue<string>()));
            Assert.Empty(ranking["items"]!.AsArray());
            var rank = Assert.Single((await Send(d, HttpMethod.Get, $"/api/players/{seated[0]}/ratings/{Lances}"))["ranks"]!.AsArray())!;
            Assert.Equal(("Geral", 1), (rank["category"]!.GetValue<string>(), rank["games"]!.GetValue<int>()));
            Assert.Null(rank["league"]);

            // Everyone must ask for the rematch, which rotates the seats.
            foreach (var player in players) await Send(player, HttpMethod.Get, path);
            var asked = await Send(p0, HttpMethod.Post, path + "/rematch");
            Assert.Equal([true, false, false], SeatFlags(asked, "rematch"));
            Assert.Null((await Send(p1, HttpMethod.Post, path + "/rematch"))["rematchId"]);
            var next = "/api/matches/" + (await Send(p2, HttpMethod.Post, path + "/rematch"))["rematchId"]!.GetValue<string>();
            var rematch = await Send(p0, HttpMethod.Get, next);
            Assert.Equal([seated[1], seated[2], seated[0]], rematch["seats"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()));
            Assert.Equal((5000L, 0), (rematch["graceMs"]!.GetValue<long>(), rematch["state"]!["round"]!.GetValue<int>()));

            // With three seats, one resignation lets the others play on; the second leaves a sole winner.
            var resigned = await Send(p0, HttpMethod.Post, next + "/resign");
            Assert.Null(resigned["finishedAt"]);
            Assert.Equal([true, true, false], SeatFlags(resigned, "awaited"));
            Assert.Equal([false, false, true], SeatFlags(resigned, "left"));
            var ended = await Send(p1, HttpMethod.Post, next + "/resign");
            Assert.Equal("Desistência", ended["reason"]!.GetValue<string>());
            Assert.Equal([(2, "loss"), (1, "win"), (2, "loss")], Standing(ended));
            Assert.All(await host.Schema.Ratings.AsNoTracking().ToListAsync(), r => Assert.Equal(2, r.Games));
        }
        finally
        {
            foreach (var client in clients) client.Dispose();
        }
    }

    [Fact]
    public async Task CasualRoomPlaysOnAfterDeparturesAndRanksEveryoneWhoLeftLast()
    {
        await using var host = await TestHost.StartAsync(WithBids);
        var clock = host.Clock;
        await OpenSeason(host);
        var (clients, ids, _) = await Players(host, "Ana", "Bia", "Caio", "Duda", "Eva");
        try
        {
            var (a, b, c, d, e) = (clients[0], clients[1], clients[2], clients[3], clients[4]);
            Assert.Equal("A sala deve ter entre 2 e 4 lugares.", Detail(await Send(a, HttpMethod.Post, "/api/lobby/rooms",
                new { game = Lances, mode = BidsGame.Casual, seats = 5, @public = true }, 400)));
            var room = (await Send(a, HttpMethod.Post, "/api/lobby/rooms", new { game = Lances, mode = BidsGame.Casual, @public = true }))["room"]!;
            Assert.Equal((4, 1, 2), (room["capacity"]!.GetValue<int>(), room["count"]!.GetValue<int>(), room["minSeats"]!.GetValue<int>()));
            var code = room["code"]!.GetValue<string>();
            var open = Assert.Single((await Send(e, HttpMethod.Get, $"/api/lobby/rooms?game={Lances}")).AsArray())!;
            Assert.Equal((code, BidsGame.Casual, 4, 1, "Ana"), (open["code"]!.GetValue<string>(), open["mode"]!.GetValue<string>(),
                open["capacity"]!.GetValue<int>(), open["count"]!.GetValue<int>(), open["host"]!.GetValue<string>()));
            Assert.Empty((await Send(e, HttpMethod.Get, $"/api/lobby/rooms?game={Damas}")).AsArray());
            foreach (var guest in new[] { b, c, d })
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                await Send(guest, HttpMethod.Post, $"/api/lobby/rooms/{code}/join");
            }
            Assert.Empty((await Send(e, HttpMethod.Get, $"/api/lobby/rooms?game={Lances}")).AsArray());
            await Refused(e, $"/api/lobby/rooms/{code}/join", "A sala está cheia.");
            await Send(a, HttpMethod.Post, "/api/lobby/room/start");
            Assert.Null((await Send(b, HttpMethod.Post, "/api/lobby/ready"))["matchId"]);
            Assert.Null((await Send(c, HttpMethod.Post, "/api/lobby/ready"))["matchId"]);
            var path = Started(await Send(d, HttpMethod.Post, "/api/lobby/ready"));

            // Seats follow the order of arrival; a casual mode has no clock, grace or category.
            var opening = await Send(a, HttpMethod.Get, path);
            Assert.Equal(["Ana", "Bia", "Caio", "Duda"], opening["seats"]!.AsArray().Select(s => s!["name"]!.GetValue<string>()));
            Assert.Equal(0, opening["graceMs"]!.GetValue<long>());
            Assert.Null(opening["category"]);
            Assert.Equal(new long?[] { null, null, null, null }, Clocks(opening));
            foreach (var (player, points) in new[] { (a, 1), (b, 2), (c, 3), (d, 1) }) await Bid(player, path, points);

            // A departure in the second round: the game drops the seat and the others keep playing.
            var resigned = await Send(c, HttpMethod.Post, path + "/resign");
            Assert.Null(resigned["finishedAt"]);
            Assert.Equal([true, true, false, true], SeatFlags(resigned, "awaited"));
            Assert.Equal([false, false, true, false], SeatFlags(resigned, "left"));
            Assert.Equal("Você saiu desta partida.", Detail(await Bid(c, path, 1, status: 409)));
            Assert.Null((await Send(c, HttpMethod.Get, "/api/lobby"))["matchId"]);
            Assert.NotNull((await Send(c, HttpMethod.Post, "/api/lobby/queue", new { game = Damas, mode = "5+0" }))["queue"]);
            await Send(c, HttpMethod.Delete, "/api/lobby/queue");
            await Refused(a, path + "/draw", "Este jogo não permite empate por acordo.");
            await Bid(a, path, 3);
            await Bid(d, path, 3);

            // The game's own reconnection window (45 s) decides when the silent seat is gone.
            clock.Advance(BidsGame.Reconnect - TimeSpan.FromSeconds(1));
            var silent = await Send(a, HttpMethod.Get, path);
            Assert.Equal((false, 1000L), (silent["seats"]![1]!["online"]!.GetValue<bool>(), silent["seats"]![1]!["abandonMs"]!.GetValue<long>()));
            Assert.Null(silent["finishedAt"]);
            clock.Advance(TimeSpan.FromSeconds(1));
            var final = await Send(a, HttpMethod.Get, path);

            // Caio had more points than Bia, but everyone who left shares the last place behind those who finished.
            Assert.Equal("Fim das rodadas", final["reason"]!.GetValue<string>());
            Assert.Equal(new int?[] { 4, 2, 3, 4 }, Column(final, "scores"));
            Assert.Equal([(1, "win"), (3, "loss"), (3, "loss"), (1, "win")], Standing(final));
            Assert.Equal([false, true, true, false], SeatFlags(final, "left"));
            Assert.Equal([false, true, false, false], SeatFlags(final, "abandoned"));
            Assert.Equal([0.5, 0, 0, 0.5], final["seats"]!.AsArray().Select(s => s!["score"]!.GetValue<double>()));
            Assert.Null(final["rating"]);
            Assert.Empty(await host.Schema.Ratings.AsNoTracking().ToListAsync());

            var history = await Send(e, HttpMethod.Get, $"/api/players/{ids["Bia"]}/history");
            var entry = Assert.Single(history["items"]!.AsArray())!;
            Assert.Equal((3, "loss"), (entry["place"]!.GetValue<int>(), entry["outcome"]!.GetValue<string>()));
            Assert.Null(entry["category"]);
            Assert.Equal([("Ana", 1, false), ("Caio", 3, true), ("Duda", 1, false)], entry["opponents"]!.AsArray()
                .Select(o => (o!["name"]!.GetValue<string>(), o["place"]!.GetValue<int>(), o["left"]!.GetValue<bool>())));
            Assert.Single((await Send(e, HttpMethod.Get, $"/api/players/{ids["Bia"]}/history?search=Cai"))["items"]!.AsArray());
            Assert.Empty((await Send(e, HttpMethod.Get, $"/api/players/{ids["Bia"]}/history?search=Eva"))["items"]!.AsArray());
        }
        finally
        {
            foreach (var client in clients) client.Dispose();
        }
    }

    [Fact]
    public async Task SharedChessClocksRunTogetherAndEarnTheIncrementAtTheEndOfEachTurn()
    {
        await using var host = await TestHost.StartAsync(WithBids);
        var clock = host.Clock;
        await OpenSeason(host);
        var (clients, ids, cookies) = await Players(host, "Ana", "Bia", "Caio");
        try
        {
            var (a, b, c) = (clients[0], clients[1], clients[2]);
            var room = await Send(a, HttpMethod.Post, "/api/lobby/rooms", new { game = Lances, mode = BidsGame.Clocked, seats = 3, @public = false });
            var code = room["room"]!["code"]!.GetValue<string>();
            foreach (var guest in new[] { b, c })
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                await Send(guest, HttpMethod.Post, $"/api/lobby/rooms/{code}/join");
            }
            await Send(a, HttpMethod.Post, "/api/lobby/room/start");
            await Send(b, HttpMethod.Post, "/api/lobby/ready");
            var path = Started(await Send(c, HttpMethod.Post, "/api/lobby/ready"));
            var opening = await Send(a, HttpMethod.Get, path);
            Assert.Equal(["Ana", "Bia", "Caio"], opening["seats"]!.AsArray().Select(s => s!["name"]!.GetValue<string>()));
            Assert.Equal(5000, opening["graceMs"]!.GetValue<long>());
            Assert.Equal(new long?[] { 60_000, 60_000, 60_000 }, Clocks(opening));

            // Finishing a turn earns the increment, even within the grace, which keeps running for the others.
            clock.Advance(TimeSpan.FromSeconds(2));
            var early = await Bid(a, path, 1);
            Assert.Equal(new long?[] { 65_000, 60_000, 60_000 }, Clocks(early));
            Assert.Equal(3000, early["graceMs"]!.GetValue<long>());
            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.Equal(new long?[] { 65_000, 58_000, 58_000 }, Clocks(await Send(b, HttpMethod.Get, path)));
            Assert.Equal(new long?[] { 65_000, 63_000, 58_000 }, Clocks(await Bid(b, path, 2)));
            clock.Advance(TimeSpan.FromSeconds(3));
            // The last bid of the round also completes a turn, although the next round awaits that seat at once.
            var closed = await Bid(c, path, 3);
            Assert.Equal(1, closed["state"]!["round"]!.GetValue<int>());
            Assert.Equal(new long?[] { 65_000, 63_000, 60_000 }, Clocks(closed));
            Assert.Equal([true, true, true], SeatFlags(closed, "awaited"));
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(new long?[] { 64_000, 62_000, 59_000 }, Clocks(await Send(a, HttpMethod.Get, path)));

            // Caio stays connected, so only his clock can end his turn: with a chess clock, that ends the match.
            using var hub = await Connect(c, cookies[2]);
            await Until(a, path, AllOnline);
            await Bid(a, path, 3);
            await Bid(b, path, 1);
            clock.Advance(TimeSpan.FromSeconds(58));
            var last = await Send(a, HttpMethod.Get, path);
            Assert.Null(last["finishedAt"]);
            Assert.Equal(new long?[] { 69_000, 67_000, 1_000 }, Clocks(last));
            Assert.Null(last["seats"]![2]!["abandonMs"]);
            clock.Advance(TimeSpan.FromSeconds(1));
            var final = await Send(a, HttpMethod.Get, path);

            // Caio led on points, but running out of time puts him last; the pending round is not scored.
            Assert.Equal("Tempo esgotado", final["reason"]!.GetValue<string>());
            Assert.Equal(new int?[] { 1, 2, 3 }, Column(final, "scores"));
            Assert.Equal([(2, "loss"), (1, "win"), (3, "loss")], Standing(final));
            Assert.Equal(new long?[] { 69_000, 67_000, 0 }, Clocks(final));
            Assert.Equal([false, false, false], SeatFlags(final, "abandoned"));
            var ratings = await host.Schema.Ratings.AsNoTracking().ToDictionaryAsync(r => r.UserId, r => r.Mmr);
            var mmr = new[] { "Ana", "Bia", "Caio" }.Select(name => ratings[ids[name]]).ToArray();
            Assert.True(mmr[1] > mmr[0] && mmr[0] > mmr[2], string.Join(", ", mmr));
            Assert.Equal(3 * RatingState.BaseMmr, mmr.Sum(), 6);
        }
        finally
        {
            foreach (var client in clients) client.Dispose();
        }
    }
}
