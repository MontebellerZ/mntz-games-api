using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Lobby.Application;

namespace Monteverso.Platform.Matches.Application;

/// <summary>
/// Settles due deadlines and sweeps the lobby once per second. A failing cycle or match is logged and retried on a later
/// tick: an exception escaping <see cref="ExecuteAsync"/> would stop the whole host (BackgroundServiceExceptionBehavior).
/// </summary>
public sealed class DeadlineWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<DeadlineWorker> log)
    : BackgroundService
{
    // Ready checks are resolved on time; the queue only needs an occasional pass so the matchmaking window can widen.
    const int QueueSweepTicks = 5;
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        var tick = 0;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            tick = (tick + 1) % QueueSweepTicks;
            try
            {
                await Cycle(tick == 0, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                if (ex is PlayException { Status: 503 })
                    log.LogWarning(ex, "Virada de temporada pendente. Nova tentativa no próximo ciclo.");
                else
                {
                    log.LogError(ex, "Falha ao verificar os relógios. Nova tentativa em {Backoff} segundos.",
                        FailureBackoff.TotalSeconds);
                    await Task.Delay(FailureBackoff, clock, stoppingToken);
                }
            }
        }
    }

    async Task Cycle(bool sweepQueue, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        var ids = await db.Matches
            .Where(m => m.Deadline <= now).OrderBy(m => m.Deadline).Take(100)
            .Select(m => m.Id).ToListAsync(ct);
        foreach (var id in ids)
            try
            {
                // A fresh scope per match: a failed attempt must not leave tracked entities behind for the next one.
                using var match = scopes.CreateScope();
                await match.ServiceProvider.GetRequiredService<MatchService>().SettleDeadline(id, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                if (ex is PlayException { Status: 503 })
                    log.LogWarning(ex, "Virada de temporada pendente na partida {MatchId}. Nova tentativa no próximo ciclo.", id);
                else
                    log.LogError(ex, "Falha ao aplicar o prazo da partida {MatchId}. Nova tentativa no próximo ciclo.", id);
            }

        if (await db.Rooms.AnyAsync(r => r.CheckDeadline <= now, ct)
            || (sweepQueue && (await db.Tickets.AnyAsync(ct)
                || await db.RoomMembers.AnyAsync(m => m.ExpiresAt <= now, ct))))
            await scope.ServiceProvider.GetRequiredService<LobbyService>().Sweep(ct);
    }
}
