using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Matches.Application;
using Xunit;

namespace Monteverso.Integration;

/// <summary>Polling reads and presence never queue behind the lobby or match application locks.</summary>
public sealed partial class OnlineGameTests
{
    static void WithoutWorker(IServiceCollection s)
    {
        foreach (var worker in s.Where(d => d.ImplementationType == typeof(DeadlineWorker)).ToList()) s.Remove(worker);
    }

    /// <summary>Holds application locks on a separate connection, as a long action or sweep would.</summary>
    static async Task<SqlTransaction> HoldLocks(SqlConnection connection, params string[] resources)
    {
        await connection.OpenAsync();
        var tx = connection.BeginTransaction();
        foreach (var resource in resources)
        {
            await using var command = new SqlCommand(
                "EXEC sys.sp_getapplock @Resource=@r, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=0",
                connection, tx);
            command.Parameters.AddWithValue("@r", resource);
            await command.ExecuteNonQueryAsync();
        }
        return tx;
    }

    /// <summary>
    /// Keeps every application lock held a little longer after it is granted and records which request took it, so
    /// actions occupy the locks the way they do under load and any read that still queued for one is caught.
    /// </summary>
    sealed class SlowLocks(TimeSpan hold) : DbCommandInterceptor
    {
        readonly HttpContextAccessor http = new();
        public ConcurrentQueue<(string Resource, string Request)> Taken { get; } = new();

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("sp_getapplock"))
            {
                var resource = command.Parameters.Cast<DbParameter>().Select(p => p.Value as string).FirstOrDefault(v => v != null);
                var request = http.HttpContext?.Request is { } r ? $"{r.Method} {r.Path}" : "worker";
                Taken.Enqueue((resource ?? "?", request));
                await Task.Delay(hold, ct);
            }
            return result;
        }
    }

    [Fact]
    public async Task ConcurrentReadsAndPresenceDoNotQueueBehindActionsHoldingTheLocks()
    {
        var hold = TimeSpan.FromMilliseconds(40);
        var locks = new SlowLocks(hold);
        await using var host = await TestHost.StartAsync(s =>
        {
            s.AddHttpContextAccessor();
            s.AddDbContext<AppDbContext>(o => o.AddInterceptors(locks));
        });
        using var a = host.Client();
        using var b = host.Client();
        using var c = host.Client();
        var cookieA = await SignUp(host, a, "Alice");
        var cookieB = await SignUp(host, b, "Beto");
        await SignUp(host, c, "Cris");
        var alice = await host.Schema.Users.Where(u => u.DisplayName == "Alice").Select(u => u.Id).SingleAsync();
        var path = await Pair(a, b);
        var (white, black) = await White(host.Schema, path) == alice ? (a, b) : (b, a);
        // Connected as in the frontend, so reads never have to save an abandonment deadline.
        using var wsA = await Connect(a, cookieA);
        using var wsB = await Connect(b, cookieB);
        var first = (await Until(a, path, AllOnline))["version"]!.GetValue<int>();
        // The deadline saved when the match started still counts on an abandonment from before the hub connected; the
        // first read of the player on turn replaces it under the lock, once.
        await Send(white, HttpMethod.Get, path);

        var single = Stopwatch.StartNew();
        await Send(c, HttpMethod.Get, "/api/lobby");
        await Send(black, HttpMethod.Get, path);
        single.Stop();

        var watch = Stopwatch.StartNew();
        using var stop = new CancellationTokenSource();
        var moves = new ConcurrentQueue<TimeSpan>();
        var lobbyChanges = new ConcurrentQueue<TimeSpan>();
        // Real actions keep both locks busy: alternate checkers moves, each sent with the version of the read before it,
        // and a player joining and leaving the queue.
        var playing = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var mover = white;
                var view = await Send(white, HttpMethod.Get, path);
                if (view["state"]!["legalMoves"]!.AsArray().Count == 0)
                    (mover, view) = (black, await Send(black, HttpMethod.Get, path));
                var legal = view["state"]!["legalMoves"]!.AsArray();
                if (view["reason"] is not null || legal.Count == 0) throw new InvalidOperationException($"Sem jogada: {view.ToJsonString()}");
                var move = legal[0]!.AsArray().Select(n => n!.GetValue<int>()).ToArray();
                await Send(mover, HttpMethod.Post, path + "/actions",
                    new { action = new { path = move }, version = view["version"]!.GetValue<int>() });
                moves.Enqueue(watch.Elapsed);
            }
        });
        var queueing = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await Send(c, HttpMethod.Post, "/api/lobby/queue", new { game = Damas, mode = "3+2" });
                await Send(c, HttpMethod.Delete, "/api/lobby/queue");
                lobbyChanges.Enqueue(watch.Elapsed);
            }
        });
        using (var warmup = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            while (moves.IsEmpty || lobbyChanges.IsEmpty) await Task.Delay(10, warmup.Token);

        var players = new[] { a, b };
        var clients = new[] { a, b, c };
        var setup = locks.Taken.Count;
        var started = watch.Elapsed;
        var until = started + TimeSpan.FromSeconds(2);
        var lobbyReads = new ConcurrentQueue<TimeSpan>();
        var matchReads = new ConcurrentQueue<(TimeSpan Latency, int Version)>();
        var heartbeats = 0;
        async Task Poll(Func<Task> read)
        {
            while (watch.Elapsed < until) await read();
        }
        // 40 players polling the lobby and 40 polling the match back to back, plus heartbeats, while the actions go on.
        var readers = Enumerable.Range(0, 40).Select(i => Poll(async () =>
            {
                var latency = Stopwatch.StartNew();
                await Send(clients[i % 3], HttpMethod.Get, "/api/lobby");
                lobbyReads.Enqueue(latency.Elapsed);
            }))
            .Concat(Enumerable.Range(0, 40).Select(i => Poll(async () =>
            {
                var latency = Stopwatch.StartNew();
                var view = await Send(players[i % 2], HttpMethod.Get, path);
                matchReads.Enqueue((latency.Elapsed, view["version"]!.GetValue<int>()));
            })))
            .Append(Poll(async () =>
            {
                await Send(c, HttpMethod.Post, "/api/lobby/presence", status: 204);
                Interlocked.Increment(ref heartbeats);
                await Task.Delay(50);
            }))
            .ToArray();
        await Task.WhenAll(readers);
        var ended = watch.Elapsed;
        await stop.CancelAsync();
        await Task.WhenAll(playing, queueing);
        var last = (await Send(white, HttpMethod.Get, path))["version"]!.GetValue<int>();

        var movesDuring = moves.Count(t => t > started && t < ended);
        var changesDuring = lobbyChanges.Count(t => t > started && t < ended);
        var report = $"Em {(ended - started).TotalMilliseconds:F0} ms: {lobbyReads.Count} leituras do lobby (p95 {P95(lobbyReads):F0} ms), "
            + $"{matchReads.Count} da partida (p95 {P95(matchReads.Select(r => r.Latency)):F0} ms), {heartbeats} presenças, "
            + $"{movesDuring} jogadas e {changesDuring} mudanças de fila; uma leitura isolada de cada levou {single.ElapsedMilliseconds} ms.";
        // Behind locks that every holder keeps for 40 ms, at most 50 reads per lock would fit in 2 s.
        Assert.True(lobbyReads.Count >= 200 && matchReads.Count >= 200 && heartbeats >= 10, report);
        // The actions kept taking the locks and committing while the reads ran.
        Assert.True(movesDuring >= 3 && changesDuring >= 3, report);
        // From the first measured read on, only actions and the worker took the locks; no read or heartbeat did.
        var taken = locks.Taken.Skip(setup).ToList();
        Assert.Contains(taken, t => t.Resource == $"match:{MatchId(path)}" && t.Request.EndsWith("/actions"));
        Assert.Contains(taken, t => t.Resource == "lobby" && t.Request.StartsWith("POST /api/lobby/queue"));
        var queued = taken.Where(t => t.Request.StartsWith("GET ") || t.Request.EndsWith("/presence")).ToList();
        Assert.True(queued.Count == 0, "Leituras que pegaram trava: " + string.Join("; ", queued));
        // Each read saw one committed state between the first and the last version.
        Assert.All(matchReads, r => Assert.InRange(r.Version, first, last));
        Assert.True(last >= first + moves.Count);
    }

    static double P95(IEnumerable<TimeSpan> latencies)
    {
        var sorted = latencies.Order().ToList();
        return sorted.Count == 0 ? 0 : sorted[(int)Math.Ceiling(sorted.Count * 0.95) - 1].TotalMilliseconds;
    }

    [Fact]
    public async Task LobbyReadsHideExpiredEntriesAndPresenceNeverRevivesThem()
    {
        await using var host = await TestHost.StartAsync(WithoutWorker);
        using var a = host.Client();
        await SignUp(host, a, "Alice");
        await Send(a, HttpMethod.Post, "/api/lobby/queue", new { game = Damas, mode = "3+2" });
        host.Clock.Advance(TimeSpan.FromSeconds(60));
        await Send(a, HttpMethod.Post, "/api/lobby/presence", status: 204);
        var renewed = host.Clock.GetUtcNow() + TimeSpan.FromSeconds(90);
        Assert.Equal(renewed, (await host.Schema.Tickets.AsNoTracking().SingleAsync()).ExpiresAt);
        Assert.NotNull((await Send(a, HttpMethod.Get, "/api/lobby"))["queue"]);
        host.Clock.Advance(TimeSpan.FromSeconds(91));
        // Not swept yet: the read hides it and a late heartbeat leaves it expired.
        Assert.Null((await Send(a, HttpMethod.Get, "/api/lobby"))["queue"]);
        await Send(a, HttpMethod.Post, "/api/lobby/presence", status: 204);
        Assert.Equal(renewed, (await host.Schema.Tickets.AsNoTracking().SingleAsync()).ExpiresAt);
        Assert.Null((await Send(a, HttpMethod.Get, "/api/lobby"))["queue"]);
    }

    [Fact]
    public async Task WorkerSweepResolvesReadyChecksWithoutLobbyReads()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        await TwoPlayers(host, a, b);
        await Send(a, HttpMethod.Post, "/api/lobby/queue", new { game = Damas, mode = "3+2" });
        Assert.True((await Send(b, HttpMethod.Post, "/api/lobby/queue", new { game = Damas, mode = "3+2" }))["room"]!["proposal"]!.GetValue<bool>());
        await Send(b, HttpMethod.Post, "/api/lobby/ready");
        host.Clock.Advance(TimeSpan.FromSeconds(61));
        // Only the worker can resolve the check: the ready player goes back to the queue, the other one leaves it.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (await host.Schema.Rooms.AsNoTracking().AnyAsync(limit.Token)) await Task.Delay(100, limit.Token);
        var requeued = await Send(b, HttpMethod.Get, "/api/lobby");
        Assert.Null(requeued["room"]);
        Assert.NotNull(requeued["queue"]);
        Assert.Null((await Send(a, HttpMethod.Get, "/api/lobby"))["queue"]);
    }

    [Fact]
    public async Task MatchReadStillAppliesDueDeadlinesAndStaleVersionsAreRefused()
    {
        await using var host = await TestHost.StartAsync(WithoutWorker);
        using var a = host.Client();
        using var b = host.Client();
        var (alice, _) = await TwoPlayers(host, a, b);
        var path = await Pair(a, b);
        var (white, black) = await White(host.Schema, path) == alice ? (a, b) : (b, a);
        var seen = await Send(white, HttpMethod.Get, path);
        Assert.Equal(0, seen["version"]!.GetValue<int>());
        await Send(black, HttpMethod.Post, path + "/draw");
        var move = seen["state"]!["legalMoves"]![0]!.AsArray().Select(n => n!.GetValue<int>()).ToArray();
        Assert.Equal("A partida mudou. Atualize a mesa.", (await Send(white, HttpMethod.Post, path + "/actions",
            new { action = new { path = move }, version = 0 }, 409))["detail"]!.GetValue<string>());
        var current = (await Send(black, HttpMethod.Get, path))["version"]!.GetValue<int>();
        Assert.Equal(1, current);
        // 5 s of grace and 5 minutes on white's clock: the read itself must settle and save the timeout.
        host.Clock.Advance(TimeSpan.FromSeconds(306));
        var settled = await Send(black, HttpMethod.Get, path);
        Assert.True(settled["version"]!.GetValue<int>() > current);
        Assert.NotNull(settled["reason"]);
        var id = MatchId(path);
        Assert.NotNull((await host.Schema.Matches.AsNoTracking().SingleAsync(m => m.Id == id)).FinishedAt);
    }

    [Fact]
    public async Task ReadThatSettlesADeadlineNotifiesOnlyAfterCommitting()
    {
        await using var host = await TestHost.StartAsync(WithoutWorker);
        using var a = host.Client();
        using var b = host.Client();
        var cookie = await SignUp(host, a, "Alice");
        await SignUp(host, b, "Beto");
        var path = await Pair(a, b);
        using var ws = await Connect(a, cookie);
        var refreshes = new ConcurrentQueue<DateTime>();
        using var stop = new CancellationTokenSource();
        var listener = Task.Run(async () =>
        {
            var buffer = new byte[4096];
            try
            {
                while (true)
                {
                    var read = await ws.ReceiveAsync(buffer.AsMemory(), stop.Token);
                    if (Encoding.UTF8.GetString(buffer, 0, read.Count).Contains("Refresh")) refreshes.Enqueue(DateTime.UtcNow);
                }
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException) { }
        });
        // Let the notifications of the connection itself settle first.
        await Task.Delay(1000);
        var known = refreshes.Count;
        host.Clock.Advance(TimeSpan.FromSeconds(306));

        await using var connection = new SqlConnection(host.Scratch.ConnectionString);
        await using var tx = await HoldLocks(connection, $"match:{MatchId(path)}");
        var read = Send(b, HttpMethod.Get, path);
        await Task.Delay(1000);
        Assert.False(read.IsCompleted);
        Assert.Equal(known, refreshes.Count);
        await tx.RollbackAsync();
        var settled = await read;
        Assert.NotNull(settled["reason"]);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (refreshes.Count == known) await Task.Delay(50, limit.Token);
        await stop.CancelAsync();
        await listener;
    }
}
