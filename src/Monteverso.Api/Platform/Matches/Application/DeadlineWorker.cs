using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Lobby.Application;

namespace Monteverso.Platform.Matches.Application;

public sealed class DeadlineWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<DeadlineWorker> log)
    : BackgroundService
{
    // Ready checks are resolved on time; the queue only needs an occasional pass so the matchmaking window can widen.
    const int QueueSweepTicks = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        var tick = 0;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = clock.GetUtcNow();
                var ids = await db.Matches
                    .Where(m => m.Deadline <= now).OrderBy(m => m.Deadline).Take(100)
                    .Select(m => m.Id).ToListAsync(stoppingToken);
                foreach (var id in ids)
                    await scope.ServiceProvider.GetRequiredService<MatchService>().SettleDeadline(id, stoppingToken);

                tick = (tick + 1) % QueueSweepTicks;
                if (await db.Rooms.AnyAsync(r => r.CheckDeadline <= now, stoppingToken)
                    || (tick == 0 && (await db.Tickets.AnyAsync(stoppingToken)
                        || await db.RoomMembers.AnyAsync(m => m.ExpiresAt <= now, stoppingToken))))
                    await scope.ServiceProvider.GetRequiredService<LobbyService>().Sweep(stoppingToken);
            }
            catch (PlayException ex) when (ex.Status == 503)
            {
                log.LogWarning(ex, "Virada de temporada pendente. Nova tentativa no próximo ciclo.");
            }
            catch (SqlException ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Não foi possível verificar os relógios no SQL Server. Nova tentativa em 10 segundos.");
                await Task.Delay(TimeSpan.FromSeconds(10), clock, stoppingToken);
            }
        }
    }
}
