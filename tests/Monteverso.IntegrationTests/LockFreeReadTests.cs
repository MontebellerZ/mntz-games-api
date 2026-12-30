using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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

    [Fact]
    public async Task ConcurrentReadsAndPresenceDoNotWaitForTheLobbyOrMatchLock()
    {
        await using var host = await TestHost.StartAsync();
        using var a = host.Client();
        using var b = host.Client();
        using var c = host.Client();
        var (alice, _) = await TwoPlayers(host, a, b);
        await SignUp(host, c, "Cris");
        var path = await Pair(a, b);
        var black = await White(host.Schema, path) == alice ? b : a;
        await Send(c, HttpMethod.Post, "/api/lobby/queue", new { game = Damas, mode = "3+2" });
        var before = await Send(black, HttpMethod.Get, path);

        await using var connection = new SqlConnection(host.Scratch.ConnectionString);
        await using var tx = await HoldLocks(connection, "lobby", $"match:{MatchId(path)}");
        // A lobby change still waits for the lock, proving it is held while the reads run.
        var change = Send(c, HttpMethod.Delete, "/api/lobby/queue");
        var clients = new[] { a, b, c };
        var watch = Stopwatch.StartNew();
        var reads = Enumerable.Range(0, 200).Select(i => Send(clients[i % 3], HttpMethod.Get, "/api/lobby"))
            .Concat(Enumerable.Range(0, 200).Select(_ => Send(black, HttpMethod.Get, path)))
            .Concat(Enumerable.Range(0, 20).Select(_ => Send(c, HttpMethod.Post, "/api/lobby/presence", status: 204)))
            .ToArray();
        var views = await Task.WhenAll(reads);
        watch.Stop();
        // Under the locks they would queue and fail after the 5 s lock timeout instead.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"420 leituras levaram {watch.Elapsed}.");
        Assert.False(change.IsCompleted);
        Assert.All(views.Skip(200).Take(200), v => Assert.Equal(before["version"]!.GetValue<int>(), v["version"]!.GetValue<int>()));
        var ticket = await host.Schema.Tickets.AsNoTracking().SingleAsync();
        Assert.Equal(host.Clock.GetUtcNow() + TimeSpan.FromSeconds(90), ticket.ExpiresAt);
        await tx.RollbackAsync();
        Assert.Null((await change)["queue"]);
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
