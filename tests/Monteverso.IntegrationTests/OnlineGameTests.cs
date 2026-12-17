using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Ratings;
using SkiaSharp;
using Xunit;

namespace Monteverso.Integration;

public sealed partial class OnlineGameTests
{
    sealed record Mail(string Code, string Token);

    /// <summary>Captures account emails in delivery order (the mail worker is a single FIFO reader).</summary>
    sealed class Mailbox : IAccountEmailSender
    {
        readonly Channel<(string Recipient, string Code, Uri Link)> messages = Channel.CreateUnbounded<(string, string, Uri)>();
        public Task SendAsync(string recipient, AccountEmailKind kind, string code, Uri link, CancellationToken ct) =>
            messages.Writer.WriteAsync((recipient, code, link), ct).AsTask();

        public async Task<Mail> Next(string email, string path)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var (recipient, code, link) = await messages.Reader.ReadAsync(timeout.Token);
            Assert.Equal(email, recipient);
            Assert.Equal(path, link.AbsolutePath);
            // The button carries only an opaque token, never the address.
            var query = QueryHelpers.ParseQuery(link.Query);
            Assert.Equal(["token"], query.Keys);
            Assert.Matches("^[0-9]{6}$", code);
            return new Mail(code, query["token"].ToString());
        }
    }

    /// <summary>A random, empty catalog created by this invocation and dropped on dispose; tests never migrate or drop any other database.</summary>
    sealed class ScratchDatabase : IAsyncDisposable
    {
        public required string ConnectionString { get; init; }
        public required AppDbContext Context { get; init; }

        public static async Task<ScratchDatabase> CreateAsync()
        {
            var server = Environment.GetEnvironmentVariable("MONTEVERSO_TEST_SQL")
                ?? @"Server=.\SQLEXPRESS01;Integrated Security=True;TrustServerCertificate=True";
            var catalog = "Monteverso_Test_" + Guid.NewGuid().ToString("N");
            var cs = new SqlConnectionStringBuilder(server) { InitialCatalog = catalog }.ConnectionString;
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(cs).Options;
            var database = new ScratchDatabase { ConnectionString = cs, Context = new AppDbContext(options) };
            await using var admin = new SqlConnection(new SqlConnectionStringBuilder(server) { InitialCatalog = "master" }.ConnectionString);
            await admin.OpenAsync();
            await using var create = new SqlCommand($"CREATE DATABASE [{catalog}]", admin);
            await create.ExecuteNonQueryAsync();
            return database;
        }

        public async ValueTask DisposeAsync()
        {
            await Context.Database.EnsureDeletedAsync();
            await Context.DisposeAsync();
        }
    }

    /// <summary>API on Kestrel backed by a random, freshly migrated database that is dropped on dispose.</summary>
    sealed class TestHost : IAsyncDisposable
    {
        public Mailbox Mail { get; } = new();
        public Clock Clock { get; } = new();
        public required ScratchDatabase Scratch { get; init; }
        public required string AvatarDirectory { get; init; }
        public AppDbContext Schema => Scratch.Context;
        public WebApplicationFactory<AppDbContext>? Factory { get; private set; }

        public static async Task<TestHost> StartAsync()
        {
            var host = new TestHost
            {
                Scratch = await ScratchDatabase.CreateAsync(),
                AvatarDirectory = Path.Combine(Path.GetTempPath(), "Monteverso_Test_Avatars_" + Guid.NewGuid().ToString("N"))
            };
            try
            {
                await host.Schema.Database.MigrateAsync();
                host.Factory = new WebApplicationFactory<AppDbContext>().WithWebHostBuilder(b => {
                    b.UseEnvironment("Development");
                    b.UseSetting("ConnectionStrings:DefaultConnection", host.Scratch.ConnectionString);
                    b.UseSetting("Storage:AvatarDirectory", host.AvatarDirectory);
                    b.UseSetting("Site:PublicUrl", "http://localhost:5173");
                    b.UseSetting("Email:Host", "smtp.monteverso.invalid");
                    b.UseSetting("Email:UserName", "testes@monteverso.invalid");
                    b.UseSetting("Email:Password", Guid.NewGuid().ToString("N"));
                    b.UseSetting("Email:FromAddress", "testes@monteverso.invalid");
                    b.ConfigureServices(s => {
                        s.RemoveAll<IAccountEmailSender>();
                        s.AddSingleton<IAccountEmailSender>(host.Mail);
                        s.RemoveAll<TimeProvider>();
                        s.AddSingleton<TimeProvider>(host.Clock);
                        s.AddDataProtection().UseEphemeralDataProtectionProvider();
                    });
                });
                host.Factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
                return host;
            }
            catch
            {
                await host.DisposeAsync();
                throw;
            }
        }

        /// <summary>A client; <paramref name="ip"/> simulates a distinct address for the per-IP rate limit.</summary>
        public HttpClient Client(string? ip = null)
        {
            var client = Factory!.CreateClient();
            client.DefaultRequestHeaders.Add("X-Monteverso", "1");
            if (ip != null) client.DefaultRequestHeaders.Add("X-Forwarded-For", ip);
            return client;
        }

        public async ValueTask DisposeAsync()
        {
            Factory?.Dispose();
            await Scratch.DisposeAsync();
            if (Directory.Exists(AvatarDirectory)) Directory.Delete(AvatarDirectory, recursive: true);
        }
    }

    static readonly string Password = "T!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(18)) + "a8";

    sealed class Clock : TimeProvider
    {
        readonly DateTimeOffset initial = DateTimeOffset.UtcNow;
        long offset;
        public override DateTimeOffset GetUtcNow() => initial.AddMilliseconds(Interlocked.Read(ref offset));
        public void Advance(TimeSpan by) => Interlocked.Add(ref offset, (long)by.TotalMilliseconds);
    }

    static async Task<JsonNode> Send(HttpClient client, HttpMethod method, string path, object? body = null, int status = 200)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body != null) request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status,
            $"{method} {path.Split('?')[0]}: expected {status}, got {(int)response.StatusCode}. {text}");
        return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
    }

    /// <summary>Registers, confirms and signs in; returns the session cookie for the realtime hub.</summary>
    static async Task<string> SignUp(TestHost host, HttpClient http, string name)
    {
        var email = name + "@example.test";
        await Send(http, HttpMethod.Post, "/api/accounts/register", new { name, email, password = Password }, 202);
        var sent = await host.Mail.Next(email, "/confirm");
        await Send(http, HttpMethod.Post, "/api/accounts/login", new { email, password = Password }, 401);
        await Send(http, HttpMethod.Post, "/api/accounts/confirm", new { email, code = sent.Code }, 204);
        using var login = await http.PostAsJsonAsync("/api/accounts/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = login.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("monteverso.session=")).Split(';')[0];
        Assert.Equal(name, (await Send(http, HttpMethod.Get, "/api/accounts/me"))["name"]!.GetValue<string>());
        return cookie;
    }

    static async Task<ClientWebSocket> Connect(HttpClient http, string cookie)
    {
        var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Cookie", cookie);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await ws.ConnectAsync(new UriBuilder(http.BaseAddress!) { Scheme = "ws", Path = "/hub/game" }.Uri, timeout.Token);
        await ws.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e").AsMemory(),
            WebSocketMessageType.Text, true, timeout.Token);
        var buffer = new byte[2048];
        var handshake = await ws.ReceiveAsync(buffer.AsMemory(), timeout.Token);
        Assert.Contains("{}\u001e", Encoding.UTF8.GetString(buffer, 0, handshake.Count));
        return ws;
    }

    static async Task Refused(HttpClient client, string path, string detail) =>
        Assert.Equal(detail, (await Send(client, HttpMethod.Post, path, status: 409))["detail"]!.GetValue<string>());

    /// <summary>Hub presence is registered after the handshake, so state that depends on it is polled.</summary>
    static async Task<JsonNode> Until(HttpClient http, string path, Func<JsonNode, bool> done)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var view = await Send(http, HttpMethod.Get, path);
            if (done(view)) return view;
            await Task.Delay(100, limit.Token);
        }
    }

    [Fact]
    public void StartupRejectsUnfilledConfigurationLabels()
    {
        // Production skips appsettings.Development.json, so only the versioned template is loaded.
        using var app = new WebApplicationFactory<AppDbContext>().WithWebHostBuilder(b => b.UseEnvironment("Production"));
        var error = Assert.ThrowsAny<Exception>(() => app.CreateClient());
        Assert.Contains("Substitua os labels de exemplo", error.ToString());
        Assert.Contains("Email:Password", error.ToString());
    }

    [Fact]
    public async Task SeasonsPlacementsRematchesAndMidnightRollover()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        await SignUp(host, a, "Alice");
        await SignUp(host, b, "Beto");
        var user = await host.Schema.Users.AsNoTracking().SingleAsync(u => u.DisplayName == "Alice");
        var profile = $"/api/players/{user.Id}/ratings";
        Assert.Null((await Send(a, HttpMethod.Get, profile))["season"]);
        await Send(b, HttpMethod.Post, "/api/seasons", status: 403);
        await Send(b, HttpMethod.Put, "/api/seasons/1/end", new { endsOn = "2030-01-01" }, 403);
        using (var scope = host.Factory!.Services.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.True((await roles.CreateAsync(new IdentityRole("Admin"))).Succeeded);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var admin = await users.FindByIdAsync(user.Id);
            Assert.True((await users.AddToRoleAsync(admin!, "Admin")).Succeeded);
        }
        var login = await Send(a, HttpMethod.Post, "/api/accounts/login", new { user.Email, password = Password });
        Assert.True(login["isAdmin"]!.GetValue<bool>());
        var today = DateOnly.FromDateTime(host.Clock.GetUtcNow().ToOffset(TimeSpan.FromHours(-3)).DateTime);
        var starts = await Task.WhenAll(a.PostAsync("/api/seasons", null), a.PostAsync("/api/seasons", null));
        Assert.Equal([201, 409], starts.Select(r => (int)r.StatusCode).Order().ToArray());
        foreach (var response in starts) response.Dispose();
        Assert.Equal(1, await host.Schema.Seasons.CountAsync());
        await Send(a, HttpMethod.Post, "/api/seasons", status: 409);
        await Send(a, HttpMethod.Put, "/api/seasons/1/end", new { endsOn = today.AddDays(-1) }, 400);
        await Send(a, HttpMethod.Put, "/api/seasons/1/end", new { endsOn = DateOnly.MaxValue }, 400);
        await Send(a, HttpMethod.Put, "/api/seasons/1/end", new { endsOn = "2030-02-30" }, 400);
        await Send(a, HttpMethod.Put, "/api/seasons/1/end", new { endsOn = today.AddDays(1) });
        await Send(a, HttpMethod.Put, "/api/seasons/1/end", new { endsOn = today });
        var midnight = new DateTimeOffset(today.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3));
        host.Clock.Advance(midnight - host.Clock.GetUtcNow() - TimeSpan.FromSeconds(1));
        Assert.Equal(1, (await Send(a, HttpMethod.Get, "/api/seasons/current"))["season"]!["id"]!.GetValue<int>());
        Task<string> Queue(string rhythm) => Pair(a, b, rhythm);

        var path = await Queue("3+2");
        var first = await Send(b, HttpMethod.Post, path + "/resign");
        Assert.Null(first["rating"]!["rank"]!["league"]);
        Assert.Null(first["rating"]!["pdlChange"]);
        Assert.Empty((await Send(a, HttpMethod.Get, "/api/ranking"))["items"]!.AsArray());
        await Send(a, HttpMethod.Post, path + "/rematch");
        var accepted = await Send(b, HttpMethod.Post, path + "/rematch");
        var second = "/api/matches/" + accepted["rematchId"]!.GetValue<string>();
        await Send(a, HttpMethod.Post, second + "/resign");
        for (var i = 0; i < 3; i++)
        {
            var table = await Queue("5+0");
            await Send(a, HttpMethod.Post, table + "/draw");
            await Send(b, HttpMethod.Post, table + "/draw");
        }
        var placed = await Send(b, HttpMethod.Get, profile);
        Assert.DoesNotContain("mmr", placed.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var blitz = placed["ranks"]!.AsArray().Single(r => r!["category"]!.GetValue<string>() == "Blitz")!;
        Assert.Equal(10, blitz["pdl"]!.GetValue<int>());
        Assert.Equal(5, blitz["games"]!.GetValue<int>());
        var board = await Send(a, HttpMethod.Get, "/api/ranking?category=Blitz&page=1");
        Assert.Equal(2, board["items"]!.AsArray().Count);
        Assert.DoesNotContain("mmr", board.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty((await Send(a, HttpMethod.Get, "/api/ranking?category=Bullet"))["items"]!.AsArray());
        var sixth = await Queue("5+3");
        var result = await Send(b, HttpMethod.Post, sixth + "/resign");
        Assert.Equal(-10, result["rating"]!["pdlChange"]!.GetValue<int>());
        Assert.Equal(1, (await Send(a, HttpMethod.Get, path))["rating"]!["rank"]!["games"]!.GetValue<int>());
        var prior = await host.Schema.Ratings.AsNoTracking().SingleAsync(r => r.UserId == user.Id);
        Assert.Equal(6, prior.Games);
        var rapid = await Queue("10+0");
        using var firstResign = a.PostAsync(rapid + "/resign", null);
        using var repeatResign = a.PostAsync(rapid + "/resign", null);
        var replies = await Task.WhenAll(firstResign, repeatResign);
        Assert.Equal([200, 409], replies.Select(r => (int)r.StatusCode).Order().ToArray());
        foreach (var reply in replies) reply.Dispose();
        var separate = await host.Schema.Ratings.AsNoTracking().SingleAsync(r => r.UserId == user.Id && r.Category == "Rápidas");
        Assert.Equal(1, separate.Games);
        Assert.Equal(740, separate.Mmr);
        var crossing = await InvitePair(a, b, "5+0");
        host.Clock.Advance(TimeSpan.FromMilliseconds(1001));
        var next = await Send(a, HttpMethod.Post, crossing + "/resign");
        Assert.Equal(2, next["rating"]!["season"]!.GetValue<int>());
        Assert.Null(next["rating"]!["rank"]!["pdl"]);
        Assert.Empty((await Send(b, HttpMethod.Get, "/api/ranking"))["items"]!.AsArray());
        var current = await host.Schema.Ratings.SingleAsync(r => r.UserId == user.Id && r.SeasonId == 2 && r.Category == "Blitz");
        Assert.Equal(prior.Tier, current.PreviousTier);
        Assert.Equal(1, current.Games);
        Assert.Equal(6, (await host.Schema.Ratings.SingleAsync(r => r.Id == prior.Id)).Games);
        await Send(a, HttpMethod.Put, "/api/seasons/1/end", new { endsOn = today.AddDays(2) }, 409);
    }

    [Fact]
    public async Task QueueUsesClosestMmrInCategoryThenWidensOnPresence()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        using var c = host.Client();
        await SignUp(host, a, "Alice");
        await SignUp(host, b, "Beto");
        await SignUp(host, c, "Cris");
        var users = await host.Schema.Users.ToDictionaryAsync(u => u.DisplayName, u => u.Id);
        host.Schema.Seasons.Add(new Season { Id = 1, StartsAt = host.Clock.GetUtcNow() });
        foreach (var (name, mmr) in new[] { ("Alice", 700), ("Beto", 1300), ("Cris", 1290) })
            host.Schema.Ratings.Add(new PlayerRating { UserId = users[name], Game = "Damas", Category = "Blitz",
                SeasonId = 1, Games = 20, Tier = 11, Points = 50, Mmr = mmr });
        await host.Schema.SaveChangesAsync();
        var queue = new { rhythm = "5+0" };
        await Send(a, HttpMethod.Post, "/api/lobby/queue", queue);
        Assert.Null((await Send(b, HttpMethod.Post, "/api/lobby/queue", queue))["matchId"]);
        var pair = await Send(c, HttpMethod.Post, "/api/lobby/queue", queue);
        var path = "/api/matches/" + pair["matchId"]!.GetValue<string>();
        var result = await Send(b, HttpMethod.Post, path + "/resign");
        Assert.False(result["rating"]!["abandoned"]!.GetValue<bool>());
        Assert.Null((await Send(a, HttpMethod.Get, path))["rating"]);
        Assert.Null((await Send(b, HttpMethod.Post, "/api/lobby/queue", queue))["matchId"]);
        host.Clock.Advance(TimeSpan.FromSeconds(60));
        foreach (var client in new[] { a, b }) await Send(client, HttpMethod.Post, "/api/lobby/presence", status: 204);
        host.Clock.Advance(TimeSpan.FromSeconds(31));
        await Send(b, HttpMethod.Post, "/api/lobby/presence", status: 204);
        Assert.NotNull((await Send(a, HttpMethod.Get, "/api/lobby"))["matchId"]);
    }

    [Fact]
    public async Task AccountsPairingInvitesAndAuthoritativeMatch()
    {
        await using var host = await TestHost.StartAsync();
        var (clock, schema) = (host.Clock, host.Schema);
        {
            using var a = host.Client();
            using var b = host.Client();
            using var c = host.Client();
            var password = Password;
            await Send(a, HttpMethod.Get, "/api/health");
            await Send(a, HttpMethod.Get, "/api/lobby", status: 401);
            using (var anonymous = host.Factory!.CreateClient())
                await Send(anonymous, HttpMethod.Post, "/api/accounts/logout", status: 403);
            var cookie = await SignUp(host, a, "Alice");
            var betoCookie = await SignUp(host, b, "Beto");
            var crisCookie = await SignUp(host, c, "Cris");
            using var ws = await Connect(a, cookie);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var wsBuffer = new byte[2048];
            var lobby = await Send(a, HttpMethod.Get, "/api/lobby");
            Assert.Equal(7, lobby["rhythms"]!.AsArray().Count);
            Assert.Null(lobby["lastRhythm"]);
            Assert.Contains(lobby["rhythms"]!.AsArray(), item => item!["id"]!.GetValue<string>() == "sem-limite");
            await Send(a, HttpMethod.Post, "/api/lobby/queue", new { rhythm = "1+0" }, 400);
            await Send(a, HttpMethod.Post, "/api/lobby/queue", new { rhythm = "1+1" }, 400);
            await Send(a, HttpMethod.Post, "/api/lobby/queue", new { rhythm = "8+9" }, 400);
            Assert.Null((await Send(a, HttpMethod.Post, "/api/lobby/queue", new { rhythm = "3+2" }))["lastRhythm"]);
            await Send(a, HttpMethod.Post, "/api/lobby/presence", status: 204);
            Assert.Null((await Send(b, HttpMethod.Post, "/api/lobby/queue", new { rhythm = "3+0" }))["matchId"]);
            await Send(b, HttpMethod.Delete, "/api/lobby/queue");
            var paired = await Send(b, HttpMethod.Post, "/api/lobby/queue", new { rhythm = "3+2" });
            Assert.Equal("3+2", paired["lastRhythm"]!.GetValue<string>());
            Assert.Equal("3+2", (await Send(a, HttpMethod.Get, "/api/lobby"))["lastRhythm"]!.GetValue<string>());
            Assert.Null((await Send(c, HttpMethod.Get, "/api/lobby"))["lastRhythm"]);
            var id = paired["matchId"]!.GetValue<string>();
            string signal;
            do
            {
                var read = await ws.ReceiveAsync(wsBuffer.AsMemory(), timeout.Token);
                signal = Encoding.UTF8.GetString(wsBuffer, 0, read.Count);
            } while (!signal.Contains("Refresh"));
            var path = "/api/matches/" + id;
            var snapshot = await Send(a, HttpMethod.Get, path);
            Assert.Equal(64, snapshot["board"]!.GetValue<string>().Length);
            var (white, black) = snapshot["side"]!.GetValue<string>() == "white" ? (a, b) : (b, a);
            var position = await Send(white, HttpMethod.Get, path);
            var move = position["legalMoves"]![0]!.AsArray().Select(n => n!.GetValue<int>()).ToArray();
            await Send(c, HttpMethod.Get, path, status: 404);
            await Send(black, HttpMethod.Post, path + "/moves", new { path = move, version = 0 }, 409);
            await Send(white, HttpMethod.Post, path + "/moves", new { path = new[] { 0, 0 }, version = 0 }, 422);
            // 5 s of grace before the first clock starts, then 1 s of thinking.
            clock.Advance(TimeSpan.FromSeconds(6));
            var requests = Enumerable.Range(0, 2).Select(_ => white.PostAsJsonAsync(path + "/moves", new { path = move, version = 0 }));
            var concurrent = await Task.WhenAll(requests);
            Assert.Equal(new[] { 200, 409 }, concurrent.Select(r => (int)r.StatusCode).Order().ToArray());
            foreach (var response in concurrent) response.Dispose();
            var updated = await Send(black, HttpMethod.Get, path);
            Assert.False(updated["whiteToMove"]!.GetValue<bool>());
            Assert.Equal(181_000, updated["whiteMs"]!.GetValue<long>());
            Assert.Equal(180_000, updated["blackMs"]!.GetValue<long>());
            Assert.NotEqual(position["board"]!.GetValue<string>(), updated["board"]!.GetValue<string>());
            var history = Assert.Single(updated["moves"]!.AsArray())!;
            Assert.Equal(move, history["path"]!.AsArray().Select(n => n!.GetValue<int>()));
            Assert.False(history["capture"]!.GetValue<bool>());
            Assert.Null(updated["score"]);
            Assert.Equal(id, (await Send(a, HttpMethod.Get, "/api/lobby"))["matchId"]!.GetValue<string>());
            await Send(a, HttpMethod.Post, path + "/draw");
            var drawn = await Send(b, HttpMethod.Post, path + "/draw");
            Assert.Null(drawn["rating"]);
            Assert.Equal("draw", drawn["result"]!.GetValue<string>());
            Assert.Equal(0.5, drawn["score"]!["white"]!.GetValue<double>());
            Assert.Equal(0.5, drawn["score"]!["black"]!.GetValue<double>());
            var aliceMatch = Assert.Single((await Send(a, HttpMethod.Get, "/api/matches/history")).AsArray())!;
            Assert.Equal("Damas", aliceMatch["gameName"]!.GetValue<string>());
            var aliceId = (await Send(a, HttpMethod.Get, "/api/accounts/me"))["id"]!.GetValue<string>();
            var betoId = (await Send(b, HttpMethod.Get, "/api/accounts/me"))["id"]!.GetValue<string>();
            Assert.Equal(new[] { aliceId, betoId }.Order(), new[] { drawn["whiteId"]!.GetValue<string>(), drawn["blackId"]!.GetValue<string>() }.Order());
            // Any signed-in player can visit another profile and its history, never the email.
            var betoProfile = await Send(c, HttpMethod.Get, "/api/players/" + betoId);
            Assert.Equal("Beto", betoProfile["name"]!.GetValue<string>());
            Assert.Null(betoProfile["email"]);
            var betoHistory = $"/api/players/{betoId}/history";
            var betoMatch = Assert.Single((await Send(c, HttpMethod.Get, betoHistory))["items"]!.AsArray())!;
            Assert.Equal("Damas", betoMatch["gameName"]!.GetValue<string>());
            Assert.Equal(aliceId, betoMatch["opponentId"]!.GetValue<string>());
            Assert.Equal("Alice", betoMatch["opponent"]!.GetValue<string>());
            Assert.Equal("draw", betoMatch["result"]!.GetValue<string>());
            var watched = await Send(c, HttpMethod.Get, path);
            Assert.Null(watched["side"]);
            Assert.Equal(drawn["board"]!.GetValue<string>(), watched["board"]!.GetValue<string>());
            Assert.Single(watched["moves"]!.AsArray());
            Assert.Empty(watched["legalMoves"]!.AsArray());
            Assert.False(watched["canRematch"]!.GetValue<bool>());
            await Send(c, HttpMethod.Post, path + "/rematch", status: 404);
            await Send(c, HttpMethod.Get, "/api/players/desconhecido", status: 404);
            await Send(c, HttpMethod.Get, "/api/players/desconhecido/history", status: 404);
            using (var anonymous = host.Factory!.CreateClient())
            {
                await Send(anonymous, HttpMethod.Get, "/api/players/" + betoId, status: 401);
                await Send(anonymous, HttpMethod.Get, path, status: 401);
            }
            var invite = await Send(a, HttpMethod.Post, "/api/lobby/invites", new { rhythm = "3+0" });
            Assert.Equal("3+2", invite["lastRhythm"]!.GetValue<string>());
            var details = "/api/lobby/invites/" + invite["invite"]!["code"]!.GetValue<string>();
            var accept = details + "/accept";
            var received = await Send(c, HttpMethod.Get, details);
            Assert.Equal("Alice", received["host"]!.GetValue<string>());
            Assert.Equal("3+0", received["rhythm"]!["id"]!.GetValue<string>());
            Assert.Equal(3, received["rhythm"]!["minutes"]!.GetValue<int>());
            Assert.False(received["own"]!.GetValue<bool>());
            Assert.Null(received["code"]);
            Assert.True((await Send(a, HttpMethod.Get, details))["own"]!.GetValue<bool>());
            await Send(c, HttpMethod.Get, "/api/lobby/invites/desconhecido", status: 410);
            await Send(a, HttpMethod.Post, accept, status: 409);
            var race = await Task.WhenAll(b.PostAsync(accept, null), c.PostAsync(accept, null));
            Assert.Equal(new[] { 200, 410 }, race.Select(r => (int)r.StatusCode).Order().ToArray());
            await Send(c, HttpMethod.Get, details, status: 410);
            var betoJoined = race[0].IsSuccessStatusCode;
            foreach (var response in race) response.Dispose();
            var afterInvite = await Send(a, HttpMethod.Get, "/api/lobby");
            var match2 = afterInvite["matchId"]!.GetValue<string>();
            Assert.Equal("3+0", afterInvite["lastRhythm"]!.GetValue<string>());
            Assert.Equal("3+0", (await Send(betoJoined ? b : c, HttpMethod.Get, "/api/lobby"))["lastRhythm"]!.GetValue<string>());
            using var opponentHub = await Connect(betoJoined ? b : c, betoJoined ? betoCookie : crisCookie);
            await Until(a, "/api/matches/" + match2, view => view["whiteOnline"]!.GetValue<bool>() && view["blackOnline"]!.GetValue<bool>());
            clock.Advance(TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(6));
            var timedId = Guid.Parse(match2);
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                while (!await schema.Matches.AnyAsync(m => m.Id == timedId && m.FinishedAt != null, limit.Token))
                    await Task.Delay(100, limit.Token);
            }
            var expired = await Send(a, HttpMethod.Get, "/api/matches/" + match2);
            Assert.Equal("black", expired["result"]!.GetValue<string>());
            Assert.Equal(0, expired["whiteMs"]!.GetValue<long>());
            var aliceWonTimeout = expired["side"]!.GetValue<string>() == "black";
            var (alicePoints, betoPoints) = (0.5 + (betoJoined && aliceWonTimeout ? 1 : 0), 0.5 + (betoJoined && !aliceWonTimeout ? 1 : 0));
            Assert.Equal((betoJoined ? 0.5 : 0) + (aliceWonTimeout ? 1 : 0),
                expired["score"]![expired["side"]!.GetValue<string>()]!.GetValue<double>());
            var both = await Task.WhenAll(
                Send(a, HttpMethod.Post, "/api/lobby/queue", new { rhythm = "5+0" }),
                Send(b, HttpMethod.Post, "/api/lobby/queue", new { rhythm = "5+0" }));
            Assert.Contains(both, item => item["matchId"] != null);
            var match3 = (await Send(a, HttpMethod.Get, "/api/lobby"))["matchId"]!.GetValue<string>();
            await Send(b, HttpMethod.Post, "/api/matches/" + match3 + "/resign");
            var resigned = await Send(a, HttpMethod.Get, "/api/matches/" + match3);
            var aliceSide = resigned["side"]!.GetValue<string>();
            Assert.Equal(alicePoints + 1, resigned["score"]![aliceSide]!.GetValue<double>());
            Assert.Equal(betoPoints, resigned["score"]![aliceSide == "white" ? "black" : "white"]!.GetValue<double>());
            Assert.Equal("5+0", (await Send(a, HttpMethod.Post, "/api/lobby/invites", new { rhythm = "10+5" }))["lastRhythm"]!.GetValue<string>());
            await Send(a, HttpMethod.Delete, "/api/lobby/invites");
            await Send(a, HttpMethod.Post, "/api/lobby/queue", new { rhythm = "10+0" });
            clock.Advance(TimeSpan.FromMinutes(2));
            Assert.Null((await Send(a, HttpMethod.Get, "/api/lobby"))["queue"]);
            var longInvite = await Send(a, HttpMethod.Post, "/api/lobby/invites", new { rhythm = "5+3" });
            clock.Advance(TimeSpan.FromDays(2));
            await Send(b, HttpMethod.Post, "/api/lobby/invites/" + longInvite["invite"]!["code"] + "/accept", status: 410);
            await Send(a, HttpMethod.Post, "/api/accounts/logout", status: 204);
            await Send(a, HttpMethod.Get, "/api/accounts/me", status: 401);
            const string address = "Alice@example.test";
            await Send(a, HttpMethod.Post, "/api/accounts/resend", new { email = address }, 202);
            await Send(a, HttpMethod.Post, "/api/accounts/forgot", new { email = address }, 202);
            var reset = await host.Mail.Next(address, "/reset");
            await Send(a, HttpMethod.Post, "/api/accounts/reset", new { token = reset.Token, password = password + "N" }, 204);
            await Send(a, HttpMethod.Post, "/api/accounts/login", new { email = address, password }, 401);
            await Send(a, HttpMethod.Post, "/api/accounts/login", new { email = address, password = password + "N" });
            var original = await schema.Matches.AsNoTracking().SingleAsync(m => m.Id == Guid.Parse(id));
            schema.Matches.AddRange(Enumerable.Range(1, 10).Select(n => new Monteverso.Platform.Matches.Match
            {
                WhiteId = original.WhiteId, BlackId = original.BlackId, StateJson = original.StateJson,
                Rhythm = original.Rhythm, Result = original.Result, FinishedAt = original.FinishedAt!.Value.AddSeconds(-n)
            }));
            await schema.SaveChangesAsync();
            var finishedTogether = await schema.Matches.CountAsync(m => m.FinishedAt != null
                && ((m.WhiteId == aliceId && m.BlackId == betoId) || (m.WhiteId == betoId && m.BlackId == aliceId)));
            var first = await Send(a, HttpMethod.Get, betoHistory + "?game=Damas&search=ali&againstMe=true");
            var second = await Send(a, HttpMethod.Get, betoHistory + "?page=2&game=Damas&search=ali&againstMe=true");
            Assert.Equal(10, first["items"]!.AsArray().Count);
            Assert.True(first["hasNext"]!.GetValue<bool>());
            Assert.Equal(finishedTogether - 10, second["items"]!.AsArray().Count);
            Assert.False(second["hasNext"]!.GetValue<bool>());
            Assert.Empty(first["items"]!.AsArray().Select(m => m!["id"]!.GetValue<string>())
                .Intersect(second["items"]!.AsArray().Select(m => m!["id"]!.GetValue<string>())));
            foreach (var filter in new[] { "?againstMe=true", "?search=Cris", "?game=Xadrez" })
                Assert.Empty((await Send(c, HttpMethod.Get, betoHistory + filter))["items"]!.AsArray());
            await Send(c, HttpMethod.Get, betoHistory + "?page=0", status: 400);
            ws.Abort();
        }
    }

    [Fact]
    public async Task UntimedRhythmKeepsPlayingWithoutClockOrDeadline()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        var aCookie = await SignUp(host, a, "Alice");
        var bCookie = await SignUp(host, b, "Beto");
        using var aHub = await Connect(a, aCookie);
        using var bHub = await Connect(b, bCookie);
        await Send(a, HttpMethod.Post, "/api/lobby/queue", new { rhythm = "sem-limite" });
        var paired = await Send(b, HttpMethod.Post, "/api/lobby/queue", new { rhythm = "sem-limite" });
        Assert.Equal("sem-limite", paired["lastRhythm"]!.GetValue<string>());
        Assert.Equal("sem-limite", (await Send(a, HttpMethod.Get, "/api/lobby"))["lastRhythm"]!.GetValue<string>());
        var id = paired["matchId"]!.GetValue<string>();
        var position = await Send(a, HttpMethod.Get, "/api/matches/" + id);
        Assert.Equal("sem-limite", position["rhythm"]!.GetValue<string>());
        Assert.Equal(0, position["whiteMs"]!.GetValue<long>());
        Assert.Equal(0, position["blackMs"]!.GetValue<long>());
        Assert.Equal(0, position["graceMs"]!.GetValue<long>());
        Assert.Null(await host.Schema.Matches.Where(m => m.Id == Guid.Parse(id)).Select(m => m.Deadline).SingleAsync());

        host.Clock.Advance(TimeSpan.FromHours(2));
        var afterWait = await Send(b, HttpMethod.Get, "/api/matches/" + id);
        Assert.Null(afterWait["result"]);
        Assert.Equal(0, afterWait["whiteMs"]!.GetValue<long>());
        Assert.Equal(0, afterWait["blackMs"]!.GetValue<long>());
        Assert.Null(afterWait["abandonMs"]);

        var white = position["side"]!.GetValue<string>() == "white" ? a : b;
        var whitePosition = white == a ? position : await Send(b, HttpMethod.Get, "/api/matches/" + id);
        var path = whitePosition["legalMoves"]![0]!.AsArray().Select(square => square!.GetValue<int>()).ToArray();
        var moved = await Send(white, HttpMethod.Post, "/api/matches/" + id + "/moves",
            new { path, version = whitePosition["version"]!.GetValue<int>() });
        Assert.Null(moved["result"]);
        Assert.Equal(0, moved["whiteMs"]!.GetValue<long>());
        Assert.Equal(0, moved["blackMs"]!.GetValue<long>());
        Assert.Null(await host.Schema.Matches.Where(m => m.Id == Guid.Parse(id)).Select(m => m.Deadline).SingleAsync());
    }

    [Fact]
    public async Task GraceDrawDeclineAbandonmentAndRematch()
    {
        await using var host = await TestHost.StartAsync();
        var clock = host.Clock;
        using var a = host.Client();
        using var b = host.Client();
        var cookies = new Dictionary<HttpClient, string> { [a] = await SignUp(host, a, "Alice"), [b] = await SignUp(host, b, "Beto") };
        host.Schema.Seasons.Add(new Season { Id = 1, StartsAt = clock.GetUtcNow() });
        await host.Schema.SaveChangesAsync();
        using var aliceHub = await Connect(a, cookies[a]);
        using var betoHub = await Connect(b, cookies[b]);
        var invite = await Send(a, HttpMethod.Post, "/api/lobby/invites", new { rhythm = "3+0" });
        await Send(b, HttpMethod.Post, "/api/lobby/invites/" + invite["invite"]!["code"]!.GetValue<string>() + "/accept");
        var id = (await Send(a, HttpMethod.Get, "/api/lobby"))["matchId"]!.GetValue<string>();
        var path = "/api/matches/" + id;

        // Both tables are open: nobody is at risk, and the first clock waits for the grace period.
        var opening = await Until(a, path, v => v["whiteOnline"]!.GetValue<bool>() && v["blackOnline"]!.GetValue<bool>());
        Assert.Equal(5000, opening["graceMs"]!.GetValue<long>());
        Assert.Null(opening["abandonMs"]);
        Assert.Null(opening["rematchBy"]);
        Assert.False(opening["canRematch"]!.GetValue<bool>());
        var (white, black) = opening["side"]!.GetValue<string>() == "white" ? (a, b) : (b, a);
        var (whiteHub, blackHub) = white == a ? (aliceHub, betoHub) : (betoHub, aliceHub);
        var (whiteName, blackName) = (opening["whiteName"]!.GetValue<string>(), opening["blackName"]!.GetValue<string>());
        clock.Advance(TimeSpan.FromSeconds(3));
        var waiting = await Send(white, HttpMethod.Get, path);
        Assert.Equal(2000, waiting["graceMs"]!.GetValue<long>());
        Assert.Equal(180_000, waiting["whiteMs"]!.GetValue<long>());
        clock.Advance(TimeSpan.FromSeconds(4));
        var position = await Send(white, HttpMethod.Get, path);
        Assert.Equal(0, position["graceMs"]!.GetValue<long>());
        Assert.Equal(178_000, position["whiteMs"]!.GetValue<long>());

        await Refused(black, path + "/draw/decline", "Não há proposta de empate para recusar.");
        Assert.Equal("white", (await Send(white, HttpMethod.Post, path + "/draw"))["drawOfferedBy"]!.GetValue<string>());
        await Refused(white, path + "/draw/decline", "Não há proposta de empate para recusar.");
        var declined = await Send(black, HttpMethod.Post, path + "/draw/decline");
        Assert.Null(declined["drawOfferedBy"]);
        Assert.Null(declined["result"]);
        Assert.Equal("black", declined["drawDeclinedBy"]!.GetValue<string>());
        await Refused(white, path + "/draw", "Seu adversário recusou o empate. Proponha de novo depois do próximo lance.");
        var move = position["legalMoves"]![0]!.AsArray().Select(n => n!.GetValue<int>()).ToArray();
        var moved = await Send(white, HttpMethod.Post, path + "/moves", new { path = move, version = declined["version"]!.GetValue<int>() });
        Assert.Null(moved["drawDeclinedBy"]);

        // Black leaves on its own turn: the wait restarts when it comes back and drops again.
        await blackHub.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        var gone = await Until(white, path, v => !v["blackOnline"]!.GetValue<bool>());
        Assert.True(gone["whiteOnline"]!.GetValue<bool>());
        Assert.Equal(60_000, gone["abandonMs"]!.GetValue<long>());
        clock.Advance(TimeSpan.FromSeconds(30));
        using (var back = await Connect(black, cookies[black]))
        {
            Assert.Null((await Until(white, path, v => v["blackOnline"]!.GetValue<bool>()))["abandonMs"]);
            await back.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }
        Assert.Equal(60_000, (await Until(white, path, v => !v["blackOnline"]!.GetValue<bool>()))["abandonMs"]!.GetValue<long>());
        clock.Advance(TimeSpan.FromSeconds(61));
        var matchId = Guid.Parse(id);
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            while (!await host.Schema.Matches.AnyAsync(m => m.Id == matchId && m.FinishedAt != null, limit.Token))
                await Task.Delay(100, limit.Token);
        }
        var abandoned = await Send(white, HttpMethod.Get, path);
        Assert.Equal("white", abandoned["result"]!.GetValue<string>());
        Assert.Equal("Abandono por desconexão", abandoned["reason"]!.GetValue<string>());
        Assert.Equal(725, (await host.Schema.Ratings.AsNoTracking().SingleAsync(r => r.UserId == abandoned["blackId"]!.GetValue<string>())).Mmr);
        Assert.True((await Send(black, HttpMethod.Get, path))["rating"]!["abandoned"]!.GetValue<bool>());
        Assert.False(abandoned["rating"]!["abandoned"]!.GetValue<bool>());
        Assert.Equal(90_000, abandoned["blackMs"]!.GetValue<long>());
        Assert.Null(abandoned["abandonMs"]);
        Assert.True(abandoned["canRematch"]!.GetValue<bool>());

        // The rematch only starts with both players at the table, and the colors swap.
        await Refused(black, path + "/rematch/decline", "Não há pedido de revanche para recusar.");
        Assert.Equal("white", (await Send(white, HttpMethod.Post, path + "/rematch"))["rematchBy"]!.GetValue<string>());
        await Refused(white, path + "/rematch", "Você já pediu revanche.");
        await whiteHub.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await Until(black, path, v => !v["whiteOnline"]!.GetValue<bool>());
        await Refused(black, path + "/rematch", "Seu adversário saiu da mesa. A revanche não pode começar agora.");
        await Send(white, HttpMethod.Get, path);
        var accepted = await Send(black, HttpMethod.Post, path + "/rematch");
        var rematchId = accepted["rematchId"]!.GetValue<string>();
        Assert.Null(accepted["rematchBy"]);
        Assert.False(accepted["canRematch"]!.GetValue<bool>());
        Assert.Equal(rematchId, (await Send(a, HttpMethod.Get, "/api/lobby"))["matchId"]!.GetValue<string>());
        await Refused(white, path + "/rematch", "A revanche já começou.");
        var second = "/api/matches/" + rematchId;
        var rematch = await Send(a, HttpMethod.Get, second);
        Assert.Equal((blackName, whiteName), (rematch["whiteName"]!.GetValue<string>(), rematch["blackName"]!.GetValue<string>()));
        Assert.Equal(5000, rematch["graceMs"]!.GetValue<long>());
        await Refused(a, second + "/rematch", "A partida ainda não terminou.");

        await Send(a, HttpMethod.Post, second + "/resign");
        await Send(a, HttpMethod.Post, second + "/rematch");
        clock.Advance(TimeSpan.FromMinutes(11));
        await Refused(b, second + "/rematch", "O prazo para pedir revanche terminou.");
        var refused = await Send(b, HttpMethod.Post, second + "/rematch/decline");
        Assert.True(refused["rematchDeclined"]!.GetValue<bool>());
        Assert.False(refused["canRematch"]!.GetValue<bool>());
        Assert.Null(refused["rematchBy"]);
        await Refused(a, second + "/rematch", "A revanche foi recusada.");
    }

    [Fact]
    public async Task EmailCodesAndLinksExpireAreLimitedAndSingleUse()
    {
        await using var host = await TestHost.StartAsync();
        var (mail, clock) = (host.Mail, host.Clock);
        using var http = host.Client("203.0.113.10");
        const string confirm = "/api/accounts/confirm", resend = "/api/accounts/resend", forgot = "/api/accounts/forgot";
        const string beto = "Beto@example.test", cris = "Cris@example.test";

        // Code and link expire after 15 minutes; a new email replaces the old one and each one works only once.
        // The link alone identifies the account; repeating a successful confirmation link still succeeds.
        await Send(http, HttpMethod.Post, "/api/accounts/register", new { name = "Beto", email = beto, password = Password }, 202);
        var stale = await mail.Next(beto, "/confirm");
        clock.Advance(TimeSpan.FromMinutes(16));
        await Send(http, HttpMethod.Post, confirm, new { token = stale.Token }, 400);
        await Send(http, HttpMethod.Post, confirm, new { email = beto, code = stale.Code }, 400);
        await Send(http, HttpMethod.Post, resend, new { email = beto }, 202);
        var fresh = await mail.Next(beto, "/confirm");
        await Send(http, HttpMethod.Post, confirm, new { token = stale.Token }, 400);
        await Send(http, HttpMethod.Post, confirm, new { code = fresh.Code }, 400);
        await Send(http, HttpMethod.Post, confirm, new { token = fresh.Token }, 204);
        await Send(http, HttpMethod.Post, confirm, new { token = fresh.Token }, 204);
        await Send(http, HttpMethod.Post, confirm, new { email = beto, code = fresh.Code }, 400);
        await Send(http, HttpMethod.Post, "/api/accounts/login", new { email = beto, password = Password });

        // Five wrong codes burn the challenge, link included, even for the right code afterwards.
        await Send(http, HttpMethod.Post, "/api/accounts/register", new { name = "Cris", email = cris, password = Password }, 202);
        var burned = await mail.Next(cris, "/confirm");
        var wrong = burned.Code == "000000" ? "999999" : "000000";
        for (var i = 0; i < 5; i++)
            await Send(http, HttpMethod.Post, confirm, new { email = cris, code = wrong }, 400);
        await Send(http, HttpMethod.Post, confirm, new { email = cris, code = burned.Code }, 400);
        await Send(http, HttpMethod.Post, confirm, new { token = burned.Token }, 400);
        await Send(http, HttpMethod.Post, confirm, new { email = cris, code = "12345" }, 400);
        await Send(http, HttpMethod.Post, confirm, new { email = cris, code = burned.Code, token = burned.Token }, 400);

        // A resend inside the 60 s cooldown is skipped: the next delivered email is Beto's reset.
        await Send(http, HttpMethod.Post, resend, new { email = cris }, 202);
        await Send(http, HttpMethod.Post, forgot, new { email = beto }, 202);
        var reset = await mail.Next(beto, "/reset");
        clock.Advance(TimeSpan.FromSeconds(61));
        await Send(http, HttpMethod.Post, resend, new { email = cris }, 202);
        var retry = await mail.Next(cris, "/confirm");
        await Send(http, HttpMethod.Post, confirm, new { email = cris, token = burned.Token }, 400);
        await Send(http, HttpMethod.Post, confirm, new { email = cris, code = retry.Code }, 204);
        await Send(http, HttpMethod.Post, confirm, new { email = cris, code = retry.Code }, 400);

        // At most 5 emails per hour for the same account and purpose.
        using var other = host.Client("203.0.113.11");
        for (var sent = 1; sent < 5; sent++)
        {
            clock.Advance(TimeSpan.FromSeconds(61));
            await Send(other, HttpMethod.Post, forgot, new { email = beto }, 202);
            reset = await mail.Next(beto, "/reset");
        }
        clock.Advance(TimeSpan.FromSeconds(61));
        await Send(other, HttpMethod.Post, forgot, new { email = beto }, 202);
        await Send(other, HttpMethod.Post, forgot, new { email = cris }, 202);
        await mail.Next(cris, "/reset");

        // A weak password is rejected before the code is checked, so it does not consume it.
        await Send(other, HttpMethod.Post, confirm, new { token = reset.Token }, 400);
        await Send(other, HttpMethod.Post, "/api/accounts/reset", new { email = beto, code = reset.Code, password = "abcdefgh" }, 400);
        await Send(other, HttpMethod.Post, "/api/accounts/reset", new { email = beto, code = reset.Code, password = Password + "N" }, 204);
        await Send(other, HttpMethod.Post, "/api/accounts/reset", new { email = beto, code = reset.Code, password = Password + "M" }, 400);
        await Send(other, HttpMethod.Post, "/api/accounts/reset", new { token = reset.Token, password = Password + "M" }, 400);
        await Send(other, HttpMethod.Post, "/api/accounts/login", new { email = beto, password = Password + "N" });

        clock.Advance(TimeSpan.FromHours(1));
        await Send(other, HttpMethod.Post, forgot, new { email = beto }, 202);
        await mail.Next(beto, "/reset");
    }

    [Fact]
    public async Task PlayerNamesAreUniqueIgnoringCaseAndCanBeChanged()
    {
        await using var host = await TestHost.StartAsync();
        const string register = "/api/accounts/register", rename = "/api/accounts/name", me = "/api/accounts/me";
        using var ana = host.Client("203.0.113.40");
        using var beto = host.Client("203.0.113.41");
        using var guest = host.Client("203.0.113.42");
        await SignUp(host, ana, "Ana");
        await SignUp(host, beto, "Beto");

        // A taken name is refused whatever its case, spacing or email, so registering never reveals which emails exist.
        foreach (var email in new[] { "Ana@example.test", "outra@example.test" })
            foreach (var name in new[] { "Ana", "ANA", "  ana  " })
                await Send(guest, HttpMethod.Post, register, new { name, email, password = Password }, 409);
        await Send(guest, HttpMethod.Post, register, new { name = "Livre", email = "Ana@example.test", password = Password }, 202);
        foreach (var name in new[] { "A\u200Bna2", "Ana\u0007", "  ", new string('x', 81) })
            await Send(guest, HttpMethod.Post, register, new { name, email = "x@example.test", password = Password }, 400);

        await Send(guest, HttpMethod.Post, rename, new { name = "Nova" }, 401);
        await Send(beto, HttpMethod.Post, rename, new { name = "ana" }, 409);
        await Send(beto, HttpMethod.Post, rename, new { name = " ANA  " }, 409);
        foreach (var name in new[] { "Beto\u200B", "Beto\u202E", "", new string('y', 81) })
            await Send(beto, HttpMethod.Post, rename, new { name }, 400);
        Assert.Equal("Beto", (await Send(beto, HttpMethod.Get, me))["name"]!.GetValue<string>());

        // The own name may change case; whitespace is collapsed; the previous name is released.
        Assert.Equal("ANA", (await Send(ana, HttpMethod.Post, rename, new { name = "ANA" }))["name"]!.GetValue<string>());
        var renamed = await Send(ana, HttpMethod.Post, rename, new { name = "  Ana   Maria " });
        Assert.Equal("Ana Maria", renamed["name"]!.GetValue<string>());
        Assert.Equal("Ana@example.test", renamed["email"]!.GetValue<string>());
        Assert.Equal("Ana Maria", (await Send(ana, HttpMethod.Get, me))["name"]!.GetValue<string>());
        await Send(beto, HttpMethod.Post, rename, new { name = "ana  MARIA" }, 409);
        Assert.Equal("Beto", (await Send(beto, HttpMethod.Post, rename, new { name = "Beto" }))["name"]!.GetValue<string>());
        Assert.Equal("Ana", (await Send(beto, HttpMethod.Post, rename, new { name = "Ana" }))["name"]!.GetValue<string>());

        // Everything that shows the name reads it live.
        var invite = await Send(ana, HttpMethod.Post, "/api/lobby/invites", new { rhythm = "3+0" });
        var details = await Send(beto, HttpMethod.Get, "/api/lobby/invites/" + invite["invite"]!["code"]!.GetValue<string>());
        Assert.Equal("Ana Maria", details["host"]!.GetValue<string>());
    }

    [Fact]
    public async Task EmailChangeIsAppliedOnlyAfterConfirmingTheNewAddress()
    {
        await using var host = await TestHost.StartAsync();
        var (mail, clock) = (host.Mail, host.Clock);
        const string change = "/api/accounts/email", confirm = "/api/accounts/email/confirm", me = "/api/accounts/me";
        const string login = "/api/accounts/login", register = "/api/accounts/register";
        using var ana = host.Client("203.0.113.50");
        using var beto = host.Client("203.0.113.51");
        using var cris = host.Client("203.0.113.52");
        using var guest = host.Client("203.0.113.53");
        await SignUp(host, ana, "Ana");
        await SignUp(host, beto, "Beto");
        await SignUp(host, cris, "Cris");

        // Needs the session, the current password and a different, valid address.
        const string anaNew = "ana.nova@example.test";
        await Send(guest, HttpMethod.Post, change, new { email = anaNew, password = Password }, 401);
        await Send(ana, HttpMethod.Post, change, new { email = anaNew, password = Password + "x" }, 400);
        await Send(ana, HttpMethod.Post, change, new { email = "ANA@example.test", password = Password }, 400);
        await Send(ana, HttpMethod.Post, change, new { email = "sem-arroba", password = Password }, 400);

        // With the right password, an address that already has an account is refused and nothing is sent.
        await Send(ana, HttpMethod.Post, change, new { email = "beto@EXAMPLE.test", password = Password + "x" }, 400);
        var conflict = await Send(ana, HttpMethod.Post, change, new { email = "beto@EXAMPLE.test", password = Password }, 409);
        Assert.Equal("Esse email já está vinculado a outra conta.", conflict["title"]!.GetValue<string>());
        await Send(ana, HttpMethod.Post, change, new { email = anaNew, password = Password }, 202);
        var first = await mail.Next(anaNew, "/email-change");
        Assert.Equal("Ana@example.test", (await Send(ana, HttpMethod.Get, me))["email"]!.GetValue<string>());

        // A request inside the 60 s cooldown sends nothing; the next email replaces the previous code and button.
        await Send(ana, HttpMethod.Post, change, new { email = anaNew, password = Password }, 202);
        clock.Advance(TimeSpan.FromSeconds(61));
        await Send(ana, HttpMethod.Post, change, new { email = anaNew, password = Password }, 202);
        var second = await mail.Next(anaNew, "/email-change");
        await Send(ana, HttpMethod.Post, confirm, new { code = first.Code }, 400);
        await Send(guest, HttpMethod.Post, confirm, new { token = first.Token }, 400);
        await Send(guest, HttpMethod.Post, confirm, new { code = second.Code }, 401);
        await Send(ana, HttpMethod.Post, confirm, new { code = second.Code == "000000" ? "999999" : "000000" }, 400);
        await Send(ana, HttpMethod.Post, confirm, new { code = "12345" }, 400);
        var changed = await Send(ana, HttpMethod.Post, confirm, new { code = second.Code });
        Assert.Equal(anaNew, changed["email"]!.GetValue<string>());
        Assert.Equal("Ana", changed["name"]!.GetValue<string>());
        Assert.Equal(anaNew, (await Send(ana, HttpMethod.Get, me))["email"]!.GetValue<string>());
        await Send(ana, HttpMethod.Post, confirm, new { code = second.Code }, 400);
        using (var again = host.Client("203.0.113.54"))
        {
            await Send(again, HttpMethod.Post, login, new { email = "Ana@example.test", password = Password }, 401);
            await Send(again, HttpMethod.Post, login, new { email = anaNew, password = Password });
        }

        // The button works in any browser because its token identifies the account; repeating it still succeeds.
        const string betoNew = "beto.novo@example.test";
        await Send(beto, HttpMethod.Post, change, new { email = betoNew, password = Password }, 202);
        var link = await mail.Next(betoNew, "/email-change");
        using (var phone = host.Client("203.0.113.55"))
        {
            await Send(phone, HttpMethod.Post, confirm, new { code = link.Code }, 401);
            await Send(phone, HttpMethod.Post, confirm, new { token = link.Token }, 204);
            await Send(phone, HttpMethod.Post, confirm, new { token = link.Token }, 204);
            await Send(phone, HttpMethod.Post, login, new { email = "Beto@example.test", password = Password }, 401);
            await Send(phone, HttpMethod.Post, login, new { email = betoNew, password = Password });
        }
        await Send(beto, HttpMethod.Post, confirm, new { code = link.Code }, 400);
        // Other sessions end once Identity revalidates the security stamp (every 30 minutes).
        clock.Advance(TimeSpan.FromMinutes(31));
        await Send(beto, HttpMethod.Get, me, status: 401);

        // The address is checked again at confirmation: someone may have registered it meanwhile.
        const string taken = "tarde@example.test";
        await Send(cris, HttpMethod.Post, change, new { email = taken, password = Password }, 202);
        var late = await mail.Next(taken, "/email-change");
        await Send(guest, HttpMethod.Post, register, new { name = "Tarde", email = taken, password = Password }, 202);
        await mail.Next(taken, "/confirm");
        await Send(cris, HttpMethod.Post, confirm, new { code = late.Code }, 409);
        Assert.Equal("Cris@example.test", (await Send(cris, HttpMethod.Get, me))["email"]!.GetValue<string>());

        // Code and button expire after 15 minutes.
        const string crisNew = "cris.nova@example.test";
        clock.Advance(TimeSpan.FromSeconds(61));
        await Send(cris, HttpMethod.Post, change, new { email = crisNew, password = Password }, 202);
        var stale = await mail.Next(crisNew, "/email-change");
        clock.Advance(TimeSpan.FromMinutes(16));
        await Send(cris, HttpMethod.Post, confirm, new { code = stale.Code }, 400);
        await Send(guest, HttpMethod.Post, confirm, new { token = stale.Token }, 400);

        // A reset email sent to the previous address stops working once the address changes.
        await Send(guest, HttpMethod.Post, "/api/accounts/forgot", new { email = "Cris@example.test" }, 202);
        var reset = await mail.Next("Cris@example.test", "/reset");
        await Send(cris, HttpMethod.Post, change, new { email = crisNew, password = Password }, 202);
        var valid = await mail.Next(crisNew, "/email-change");
        await Send(cris, HttpMethod.Post, confirm, new { code = valid.Code });
        await Send(guest, HttpMethod.Post, "/api/accounts/reset", new { token = reset.Token, password = Password + "N" }, 400);
        using var finalClient = host.Client("203.0.113.56");
        await Send(finalClient, HttpMethod.Post, login, new { email = crisNew, password = Password });
    }

    [Fact]
    public async Task SignedInPlayerCanChangePasswordWithCurrentPassword()
    {
        await using var host = await TestHost.StartAsync();
        using var player = host.Client("203.0.113.70");
        using var guest = host.Client("203.0.113.71");
        using var otherSession = host.Client("203.0.113.72");
        await SignUp(host, player, "Lia");
        await Send(otherSession, HttpMethod.Post, "/api/accounts/login", new { email = "Lia@example.test", password = Password });
        const string endpoint = "/api/accounts/password";
        var newPassword = Password + "Z";
        await Send(guest, HttpMethod.Post, endpoint, new { currentPassword = Password, newPassword }, 401);
        await Send(player, HttpMethod.Post, endpoint, new { currentPassword = "errada", newPassword }, 400);
        await Send(player, HttpMethod.Post, endpoint, new { currentPassword = Password, newPassword = "fraca" }, 400);
        var samePassword = await Send(player, HttpMethod.Post, endpoint, new { currentPassword = Password, newPassword = Password }, 400);
        Assert.Equal("Escolha uma senha diferente da atual.", samePassword["title"]!.GetValue<string>());

        await Send(guest, HttpMethod.Post, "/api/accounts/forgot", new { email = "Lia@example.test" }, 202);
        var reset = await host.Mail.Next("Lia@example.test", "/reset");
        await Send(player, HttpMethod.Post, "/api/accounts/email", new { email = "nova@example.test", password = Password }, 202);
        var email = await host.Mail.Next("nova@example.test", "/email-change");

        await Send(player, HttpMethod.Post, endpoint, new { currentPassword = Password, newPassword }, 204);
        await Send(player, HttpMethod.Get, "/api/accounts/me");
        await Send(guest, HttpMethod.Post, "/api/accounts/reset", new { token = reset.Token, password = Password + "Y" }, 400);
        await Send(guest, HttpMethod.Post, "/api/accounts/email/confirm", new { token = email.Token }, 400);
        await Send(guest, HttpMethod.Post, "/api/accounts/login", new { email = "Lia@example.test", password = Password }, 401);
        await Send(guest, HttpMethod.Post, "/api/accounts/login", new { email = "Lia@example.test", password = newPassword });
        host.Clock.Advance(TimeSpan.FromMinutes(31));
        await Send(otherSession, HttpMethod.Get, "/api/accounts/me", status: 401);
        await Send(player, HttpMethod.Get, "/api/accounts/me");
        for (var attempt = 0; attempt < 5; attempt++)
            await Send(player, HttpMethod.Post, endpoint, new { currentPassword = "errada", newPassword = Password }, 400);
        await Send(player, HttpMethod.Post, endpoint, new { currentPassword = "errada", newPassword = Password }, 429);
        await Send(player, HttpMethod.Post, endpoint, new { currentPassword = newPassword, newPassword = Password }, 429);
    }

    [Fact]
    public async Task PlayerCanUploadReadAndRemoveProfilePhoto()
    {
        await using var host = await TestHost.StartAsync();
        using var player = host.Client("203.0.113.73");
        using var guest = host.Client("203.0.113.74");
        await SignUp(host, player, "Lia");
        const int mib = 1024 * 1024;
        var image = NoisyPng(1800, 1200);
        Assert.InRange(image.Length, 2 * mib + 1, 10 * mib);

        using (var unauthenticatedUpload = new HttpRequestMessage(HttpMethod.Post, "/api/accounts/avatar")
        {
            Content = AvatarForm(image, "image/png")
        })
        using (var response = await guest.SendAsync(unauthenticatedUpload))
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        var invalid = await UploadAvatar(player, [0x89, 0x50, 0x4e, 0x47], 400);
        Assert.Equal("Envie uma imagem PNG ou JPEG válida, com dimensões de até 4096 × 4096.", invalid["title"]!.GetValue<string>());
        var tooLarge = await UploadAvatar(player, new byte[10 * mib + 1], 400);
        Assert.Equal("Envie um arquivo de até 10 MB.", tooLarge["title"]!.GetValue<string>());

        var profile = await UploadAvatar(player, image);
        var avatarUrl = profile["avatarUrl"]!.GetValue<string>();
        Assert.StartsWith("/api/avatars/", avatarUrl);
        Assert.Equal(avatarUrl, (await Send(player, HttpMethod.Get, "/api/accounts/me"))["avatarUrl"]!.GetValue<string>());

        await AssertOptimizedImage(guest, avatarUrl, new SKSizeI(1024, 683), 2 * mib);

        await Send(player, HttpMethod.Delete, "/api/accounts/avatar");
        var profileWithoutAvatar = await Send(player, HttpMethod.Get, "/api/accounts/me");
        Assert.Null(profileWithoutAvatar["avatarUrl"]?.GetValue<string>());
        await Send(guest, HttpMethod.Get, avatarUrl, status: 404);
    }

    [Fact]
    public async Task PlayerCanReplaceAndRemoveAnOptimizedProfileBanner()
    {
        await using var host = await TestHost.StartAsync();
        using var player = host.Client("203.0.113.75");
        using var guest = host.Client("203.0.113.76");
        await SignUp(host, player, "Lia");
        using var source = new SKBitmap(2000, 1200);
        source.Erase(SKColors.Coral);
        using var jpeg = source.Encode(SKEncodedImageFormat.Jpeg, 90);
        var image = jpeg.ToArray();
        const string endpoint = "/api/accounts/banner";
        await UploadAvatar(guest, image, 401, endpoint);
        await Send(guest, HttpMethod.Delete, endpoint, status: 401);

        var largeImage = NoisyPng(2600, 1500);
        Assert.InRange(largeImage.Length, 10 * 1024 * 1024 + 1, 15 * 1024 * 1024);
        var first = (await UploadAvatar(player, largeImage, 201, endpoint))["bannerUrl"]!.GetValue<string>();
        await AssertOptimizedImage(guest, first, new SKSizeI(1536, 512), 1536 * 1024);
        var second = (await UploadAvatar(player, image, 201, endpoint))["bannerUrl"]!.GetValue<string>();
        Assert.NotEqual(first, second);
        Assert.Equal(second, (await Send(player, HttpMethod.Get, "/api/accounts/me"))["bannerUrl"]!.GetValue<string>());
        await Send(guest, HttpMethod.Get, first, status: 404);
        Assert.Single(Directory.GetFiles(host.AvatarDirectory));

        await Send(player, HttpMethod.Delete, endpoint, status: 204);
        Assert.Null((await Send(player, HttpMethod.Get, "/api/accounts/me"))["bannerUrl"]);
        await Send(guest, HttpMethod.Get, second, status: 404);
        Assert.Empty(Directory.GetFiles(host.AvatarDirectory));
    }

    [Fact]
    public async Task ProfileImagesSaveTheSelectedCropAndRejectInvalidCoordinates()
    {
        await using var host = await TestHost.StartAsync();
        using var player = host.Client("203.0.113.77");
        await SignUp(host, player, "Lia");
        using var bitmap = new SKBitmap(600, 600);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Green);
            using var paint = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, 200, 600, paint);
            paint.Color = SKColors.Blue;
            canvas.DrawRect(400, 0, 200, 600, paint);
        }
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var image = png.ToArray();

        var left = await UploadAvatar(player, image, crop: (0, 500, 3000));
        await AssertCropColor(player, left["avatarUrl"]!.GetValue<string>(), SKColors.Red, new SKSizeI(200, 200));
        var right = await UploadAvatar(player, image, crop: (1000, 500, 3000));
        await AssertCropColor(player, right["avatarUrl"]!.GetValue<string>(), SKColors.Blue, new SKSizeI(200, 200));
        var center = await UploadAvatar(player, image, crop: (500, 500, 3000));
        await AssertCropColor(player, center["avatarUrl"]!.GetValue<string>(), SKColors.Green, new SKSizeI(200, 200));

        var banner = await UploadAvatar(player, image, 201, "/api/accounts/banner", (0, 500, 3000));
        await AssertCropColor(player, banner["bannerUrl"]!.GetValue<string>(), SKColors.Red, new SKSizeI(200, 67));
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        var jpg = jpeg.ToArray();
        byte[] orientation = [
            0xff, 0xe1, 0x00, 0x22, 0x45, 0x78, 0x69, 0x66, 0, 0,
            0x4d, 0x4d, 0, 0x2a, 0, 0, 0, 8, 0, 1, 1, 0x12, 0, 3,
            0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0
        ];
        var rotated = jpg[..2].Concat(orientation).Concat(jpg[2..]).ToArray();
        var top = await UploadAvatar(player, rotated, crop: (500, 0, 3000));
        await AssertCropColor(player, top["avatarUrl"]!.GetValue<string>(), SKColors.Red, new SKSizeI(200, 200));
        var bottom = await UploadAvatar(player, rotated, crop: (500, 1000, 3000));
        await AssertCropColor(player, bottom["avatarUrl"]!.GetValue<string>(), SKColors.Blue, new SKSizeI(200, 200));
        await UploadAvatar(player, image, 400, "/api/accounts/avatar", (-1, 500, 1000));
        await UploadAvatar(player, image, 400, "/api/accounts/avatar", (500, 500, 3001));
        using var partial = AvatarForm(image, "image/png");
        partial.Add(new StringContent("500"), "cropX");
        using var response = await player.PostAsync("/api/accounts/avatar", partial);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    static async Task AssertCropColor(HttpClient client, string path, SKColor expected, SKSizeI size)
    {
        var bytes = await client.GetByteArrayAsync(path);
        using var bitmap = SKBitmap.Decode(bytes);
        Assert.Equal(size, new SKSizeI(bitmap.Width, bitmap.Height));
        var pixel = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
        Assert.InRange(Math.Abs(pixel.Red - expected.Red), 0, 12);
        Assert.InRange(Math.Abs(pixel.Green - expected.Green), 0, 12);
        Assert.InRange(Math.Abs(pixel.Blue - expected.Blue), 0, 12);
    }

    static byte[] NoisyPng(int width, int height)
    {
        using var source = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var noise = new byte[source.ByteCount];
        new Random(42).NextBytes(noise);
        for (var i = 3; i < noise.Length; i += 4) noise[i] = 255;
        System.Runtime.InteropServices.Marshal.Copy(noise, 0, source.GetPixels(), noise.Length);
        using var png = source.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    static async Task AssertOptimizedImage(HttpClient client, string path, SKSizeI expectedSize, int maxBytes)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/webp", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("immutable", response.Headers.CacheControl?.ToString());
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.InRange(bytes.Length, 1, maxBytes - 1);
        using var bitmap = SKBitmap.Decode(bytes);
        Assert.NotNull(bitmap);
        Assert.Equal(expectedSize, new SKSizeI(bitmap.Width, bitmap.Height));
    }

    static MultipartFormDataContent AvatarForm(byte[] bytes, string contentType)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        var form = new MultipartFormDataContent();
        form.Add(content, "image", "avatar.png");
        return form;
    }

    static async Task<JsonNode> UploadAvatar(HttpClient client, byte[] bytes, int status = 200, string path = "/api/accounts/avatar",
        (int X, int Y, int Zoom)? crop = null)
    {
        var form = AvatarForm(bytes, "image/png");
        if (crop is { } selection)
        {
            form.Add(new StringContent(selection.X.ToString()), "cropX");
            form.Add(new StringContent(selection.Y.ToString()), "cropY");
            form.Add(new StringContent(selection.Zoom.ToString()), "cropZoom");
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status,
            $"POST {path}: expected {status}, got {(int)response.StatusCode}. {text}");
        return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
    }

    [Fact]
    public async Task MigrationRenamesLegacyDuplicateNamesWithoutCreatingNewCollisions()
    {
        await using var scratch = await ScratchDatabase.CreateAsync();
        var db = scratch.Context;
        await db.GetService<IMigrator>().MigrateAsync("20261210195624_MatchPresenceRematch");

        // Names were free text before the unique index. In each duplicate group the confirmed account (else the lowest id)
        // keeps its name and the others get the first 8 characters of their id, plus "-2", "-3"... if that name exists.
        var emoji = string.Concat(Enumerable.Repeat("\U0001F600", 40));
        (string Id, string Name, bool Confirmed, string Expected)[] accounts = [
            ("00000000-0000-0000-0000-000000000001", "Ana", true, "Ana"),
            ("5f152842-0000-0000-0000-000000000002", "ANA", false, "ANA 5f152842-2"),
            ("00000000-0000-0000-0000-000000000003", "ANA 5f152842", false, "ANA 5f152842"),
            ("00000000-0000-0000-0000-000000000004", "Bia", false, "Bia"),
            ("abcdef12-0000-0000-0000-000000000005", "BIA", false, "BIA abcdef12"),
            ("abcdef12-0000-0000-0000-000000000006", "bia", false, "bia abcdef12-2"),
            // The suffix must fit nvarchar(80), counted in UTF-16 units and without splitting a surrogate pair.
            ("00000000-0000-0000-0000-000000000007", new string('x', 80), true, new string('x', 80)),
            ("1234abcd-0000-0000-0000-000000000008", new string('X', 80), false, new string('X', 71) + " 1234abcd"),
            ("00000000-0000-0000-0000-000000000009", emoji, true, emoji),
            ("9876fedc-0000-0000-0000-000000000010", emoji, false, string.Concat(Enumerable.Repeat("\U0001F600", 35)) + " 9876fedc"),
            // Names that differ only by accent stay different.
            ("00000000-0000-0000-0000-000000000011", "Jos\u00E9", false, "Jos\u00E9"),
            ("00000000-0000-0000-0000-000000000012", "Jose", false, "Jose"),
        ];
        foreach (var (id, name, confirmed, _) in accounts)
        {
            var email = id + "@example.test";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO AspNetUsers (Id, DisplayName, UserName, NormalizedUserName, Email, NormalizedEmail, EmailConfirmed, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount)
                VALUES ({id}, {name}, {email}, {email.ToUpperInvariant()}, {email}, {email.ToUpperInvariant()}, {confirmed}, 0, 0, 1, 0)
                """);
        }

        await db.Database.MigrateAsync();

        var names = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.DisplayName);
        Assert.Equal(accounts.ToDictionary(a => a.Id, a => a.Expected), names);
    }
}
