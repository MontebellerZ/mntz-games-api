using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Lobby;

namespace Monteverso.Platform.Matches.Application;

/// <summary>A finished match from the profile owner's perspective.</summary>
public sealed record HistoryEntry(Guid Id, string GameName, string Rhythm, string OpponentId, string Opponent, string? OpponentAvatarUrl,
    string? Result, DateTimeOffset? FinishedAt, string Side);

/// <summary>Filters and one-based page number for a player's finished matches.</summary>
public sealed record HistoryQuery
{
    [Range(1, int.MaxValue / 10)]
    public int Page { get; init; } = 1;
    [StringLength(80)]
    public string? Game { get; init; }
    [StringLength(80)]
    public string? Search { get; init; }
    public bool AgainstMe { get; init; }
}

/// <summary>A page of up to ten matches and whether another page exists.</summary>
public sealed record HistoryPageResponse(IReadOnlyList<HistoryEntry> Items, bool HasNext);

public static class MatchHistory
{
    // The matches table currently stores only Brazilian checkers.
    private const string GameName = Rhythm.Game;

    /// <summary>Latest finished matches of a player, seen from that player's side.</summary>
    public static Task<IReadOnlyList<HistoryEntry>> For(AppDbContext db, string user, CancellationToken ct) =>
        Read(db, user, null, null, 0, 50, ct);

    public static async Task<HistoryPageResponse> PageFor(AppDbContext db, string user, string viewer, HistoryQuery query, CancellationToken ct)
    {
        const int pageSize = 10;
        if (!string.IsNullOrEmpty(query.Game) && query.Game != GameName)
            return new([], false);

        var matches = await Read(db, user, query.AgainstMe ? viewer : null, query.Search?.Trim(),
            (query.Page - 1) * pageSize, pageSize + 1, ct);
        return new(matches.Take(pageSize).ToList(), matches.Count > pageSize);
    }

    private static async Task<IReadOnlyList<HistoryEntry>> Read(AppDbContext db, string user, string? opponentId,
        string? search, int skip, int take, CancellationToken ct)
    {
        var matches = await (from m in db.Matches.AsNoTracking()
                             where (m.WhiteId == user || m.BlackId == user) && m.FinishedAt != null
                             join opponent in db.Users on (m.WhiteId == user ? m.BlackId : m.WhiteId) equals opponent.Id
                             where (opponentId == null || opponent.Id == opponentId)
                                 && (string.IsNullOrEmpty(search) || opponent.DisplayName.Contains(search))
                             orderby m.FinishedAt descending, m.Id descending
                             select new { m.Id, m.Rhythm, Opponent = opponent.DisplayName, OpponentId = opponent.Id,
                                 opponent.AvatarId, m.Result, m.FinishedAt, Side = m.WhiteId == user ? "white" : "black" })
            .Skip(skip).Take(take).ToListAsync(ct);
        return matches.Select(match => new HistoryEntry(match.Id, GameName, match.Rhythm, match.OpponentId, match.Opponent,
            AvatarUrls.For(match.OpponentId, match.AvatarId), match.Result, match.FinishedAt, match.Side)).ToList();
    }
}
