using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;

namespace Monteverso.Platform.Matches.Application;

public sealed class DeadlineWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<DeadlineWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var now = clock.GetUtcNow();
                var ids = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Matches
                    .Where(m => m.Deadline <= now).OrderBy(m => m.Deadline).Take(100)
                    .Select(m => m.Id).ToListAsync(stoppingToken);
                foreach (var id in ids)
                    await scope.ServiceProvider.GetRequiredService<MatchService>().SettleDeadline(id, stoppingToken);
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
