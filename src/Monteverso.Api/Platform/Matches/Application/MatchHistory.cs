using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Monteverso.Games;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Games;

namespace Monteverso.Platform.Matches.Application;

/// <param name="Outcome">"win", "draw" or "loss".</param>
public sealed record HistoryPlayer(string Id, string Name, string? AvatarUrl, int Seat, int? Place, string? Outcome, bool Left);

/// <summary>A finished match from the profile owner's perspective. <see cref="Opponents"/> are ordered by seat.</summary>
public sealed record HistoryEntry(Guid Id, string Game, string GameName, string Mode, string ModeName, string? Category,
    int Seat, int? Place, string? Outcome, string? Reason, DateTimeOffset? FinishedAt, IReadOnlyList<HistoryPlayer> Opponents);

/// <summary>Filters and one-based page number for a player's finished matches.</summary>
public sealed record HistoryQuery
{
    [Range(1, int.MaxValue / 10)]
    public int Page { get; init; } = 1;
    /// <summary>Game id.</summary>
    [StringLength(32)]
    public string? Game { get; init; }
    /// <summary>Part of the name of any opponent.</summary>
    [StringLength(80)]
    public string? Search { get; init; }
    /// <summary>Only matches in which the viewer sat against the profile owner.</summary>
    public bool AgainstMe { get; init; }
}

/// <summary>A page of up to ten matches and whether another page exists.</summary>
public sealed record HistoryPageResponse(IReadOnlyList<HistoryEntry> Items, bool HasNext);

public static class MatchHistory
{
    public const int PageSize = 10;

    public static string? Name(GameOutcome? outcome) => outcome?.ToString().ToLowerInvariant();

    public static async Task<HistoryPageResponse> Page(AppDbContext db, GameCatalog catalog, string user, string viewer,
        HistoryQuery query, CancellationToken ct)
    {
        var matches = db.Matches.AsNoTracking().Where(m => m.FinishedAt != null && m.Seats.Any(s => s.UserId == user));
        if (!string.IsNullOrEmpty(query.Game)) matches = matches.Where(m => m.Game == query.Game);
        if (query.AgainstMe)
        {
            if (viewer == user) return new([], false);
            matches = matches.Where(m => m.Seats.Any(s => s.UserId == viewer));
        }
        if (query.Search?.Trim() is { Length: > 0 } search)
            matches = matches.Where(m => m.Seats.Any(s => s.UserId != user
                && db.Users.Any(u => u.Id == s.UserId && u.DisplayName.Contains(search))));

        var rows = await matches.OrderByDescending(m => m.FinishedAt).ThenByDescending(m => m.Id)
            .Skip((query.Page - 1) * PageSize).Take(PageSize + 1)
            .Select(m => new
            {
                m.Id, m.Game, m.Mode, m.Category, m.Reason, m.FinishedAt,
                Seats = m.Seats.Select(s => new { s.Seat, s.UserId, s.Place, s.Outcome, s.LeftAt }).ToList()
            })
            .ToListAsync(ct);

        var ids = rows.SelectMany(r => r.Seats).Select(s => s.UserId).Distinct().ToArray();
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new { u.DisplayName, u.AvatarId }, ct);

        var items = rows.Take(PageSize).Select(row =>
        {
            var registered = catalog.Registered(row.Game, row.Mode);
            var own = row.Seats.Single(s => s.UserId == user);
            var opponents = row.Seats.Where(s => s.UserId != user).OrderBy(s => s.Seat).Select(s => new HistoryPlayer(s.UserId,
                users[s.UserId].DisplayName, AvatarUrls.For(s.UserId, users[s.UserId].AvatarId), s.Seat, s.Place,
                Name(s.Outcome), s.LeftAt is not null)).ToArray();
            return new HistoryEntry(row.Id, row.Game, registered?.Game.Info.Name ?? row.Game, row.Mode,
                registered?.Mode.Name ?? row.Mode, row.Category, own.Seat, own.Place, Name(own.Outcome), row.Reason,
                row.FinishedAt, opponents);
        }).ToArray();
        return new(items, rows.Count > PageSize);
    }
}
