using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;

namespace Monteverso.Platform.Ratings;

public sealed class Season
{
    public int Id { get; set; }
    public DateTimeOffset StartsAt { get; set; }
}

/// <summary>The last day is inclusive in Brasília, even when the API runs elsewhere.</summary>
public sealed record SeasonResponse(int Id, DateOnly StartsOn, DateOnly? EndsOn);

/// <summary>Current competition and the earliest day an administrator can select.</summary>
public sealed record SeasonStatusResponse(SeasonResponse? Season, DateOnly Today);

public interface ISeasons
{
    Task<int?> At(DateTimeOffset instant, CancellationToken ct);
    Task<SeasonStatusResponse> Current(CancellationToken ct);
    Task<SeasonResponse> Start(CancellationToken ct);
    Task<SeasonResponse> Schedule(int id, DateOnly lastDay, CancellationToken ct);
}

public sealed class Seasons(AppDbContext db, TimeProvider clock) : ISeasons
{
    static readonly TimeZoneInfo Brasilia = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    static DateOnly Day(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Brasilia).DateTime);

    public Task<int?> At(DateTimeOffset instant, CancellationToken ct) => db.Seasons
        .Where(s => s.StartsAt <= instant).MaxAsync(s => (int?)s.Id, ct);

    public async Task<SeasonStatusResponse> Current(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var recent = await db.Seasons.AsNoTracking().OrderByDescending(s => s.Id).Take(2).ToListAsync(ct);
        var current = recent.FirstOrDefault(s => s.StartsAt <= now);
        var next = recent.FirstOrDefault(s => s.StartsAt > now);
        return new(current is null ? null : new(current.Id, Day(current.StartsAt),
            next is null ? null : Day(next.StartsAt).AddDays(-1)), Day(now));
    }

    public Task<SeasonResponse> Start(CancellationToken ct) => DbRetry.OnDeadlock(db, () => StartOnce(ct), ct);

    async Task<SeasonResponse> StartOnce(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DbLock.Acquire(db, "seasons", ct);
        if (await db.Seasons.AnyAsync(ct)) throw new PlayException(409, "Já há uma temporada em andamento.");
        var now = clock.GetUtcNow();
        db.Seasons.Add(new Season { Id = 1, StartsAt = now });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(1, Day(now), null);
    }

    public Task<SeasonResponse> Schedule(int id, DateOnly lastDay, CancellationToken ct) =>
        DbRetry.OnDeadlock(db, () => ScheduleOnce(id, lastDay, ct), ct);

    async Task<SeasonResponse> ScheduleOnce(int id, DateOnly lastDay, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DbLock.Acquire(db, "seasons", ct);
        var status = await Current(ct);
        if (status.Season is not { } season || season.Id != id)
            throw new PlayException(409, "Essa temporada não está em andamento. Atualize a página.");
        if (lastDay < status.Today || lastDay == DateOnly.MaxValue)
            throw new PlayException(400, "Escolha uma data de término válida a partir de hoje.");
        // Store the successor up front. Midnight needs neither a running API nor a scheduled job.
        var next = await db.Seasons.FindAsync([id + 1], ct);
        if (next is null) db.Seasons.Add(next = new Season { Id = id + 1 });
        next.StartsAt = TimeZoneInfo.ConvertTimeToUtc(lastDay.AddDays(1).ToDateTime(TimeOnly.MinValue), Brasilia);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return season with { EndsOn = lastDay };
    }
}
