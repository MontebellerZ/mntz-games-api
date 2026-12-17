using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Ratings;

namespace Monteverso.Platform.Ratings;

public sealed class RatingCenter
{
    public required string Game { get; init; }
    public required string Category { get; init; }
    public int SeasonId { get; init; }
    public double Mmr { get; init; }
}

/// <summary>Pre-match state and lifetime experience within a single game-defined rating.</summary>
public sealed record RatingHistory(PlayerRating? Current, RatingState State, int Games)
{
    public static async Task<Dictionary<string, RatingHistory>> Load(AppDbContext db, string game, string category,
        int season, string[] ids, CancellationToken ct, Func<Task>? beforeClosing = null)
    {
        var history = await db.Ratings
            .Where(r => r.Game == game && r.Category == category && ids.Contains(r.UserId) && r.SeasonId <= season)
            .GroupBy(r => r.UserId)
            .Select(g => new
            {
                Latest = g.OrderByDescending(r => r.SeasonId).First(),
                Games = g.Sum(r => r.Games),
                Previous = g.Max(r => r.SeasonId < season && r.Games > 0 ? (int?)r.SeasonId : null)
            }).ToListAsync(ct);
        var centers = history.Any(h => h.Latest.SeasonId < season)
            ? await Centers(db, game, category, season, beforeClosing, ct) : [];

        var result = new Dictionary<string, RatingHistory>();
        foreach (var h in history)
        {
            var last = h.Latest;
            var current = last.SeasonId == season;
            var state = current
                ? last.Snapshot(h.Previous is int previous ? season - previous - 1 : 0)
                : last.Snapshot().NextSeason(centers.AsSpan(last.SeasonId - 1));
            result.Add(last.UserId, new(current ? last : null, state, h.Games));
        }
        foreach (var id in ids)
            if (!result.ContainsKey(id)) result.Add(id, new(null, new RatingState(), 0));
        return result;
    }

    sealed record Median(int SeasonId, double Mmr);

    // Both the queue and scoring run inside a transaction. Freeze each finished season only once.
    static async Task<double[]> Centers(AppDbContext db, string game, string category, int season,
        Func<Task>? beforeClosing, CancellationToken ct)
    {
        var saved = db.RatingCenters.Where(c => c.Game == game && c.Category == category && c.SeasonId < season)
            .OrderBy(c => c.SeasonId).Select(c => c.Mmr);
        var centers = await saved.ToListAsync(ct);
        if (centers.Count == season - 1) return centers.ToArray();

        await DbLock.Acquire(db, $"rating-centers:{game}:{category}", ct);
        centers = await saved.ToListAsync(ct);
        if (centers.Count == season - 1) return centers.ToArray();
        if (beforeClosing is not null) await beforeClosing();

        var medians = await db.Database.SqlQuery<Median>($"""
            SELECT DISTINCT SeasonId,
                PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY Mmr) OVER (PARTITION BY SeasonId) AS Mmr
            FROM Ratings
            WHERE Game = {game} AND Category = {category} AND Games >= {RatingState.PlacementGames}
                AND SeasonId > {centers.Count} AND SeasonId < {season}
            """).ToDictionaryAsync(m => m.SeasonId, m => m.Mmr, ct);
        for (var id = centers.Count + 1; id < season; id++)
        {
            var center = medians.GetValueOrDefault(id, centers.Count == 0 ? RatingState.BaseMmr : centers[^1]);
            centers.Add(center);
            db.RatingCenters.Add(new RatingCenter { Game = game, Category = category, SeasonId = id, Mmr = center });
        }
        return centers.ToArray();
    }
}
