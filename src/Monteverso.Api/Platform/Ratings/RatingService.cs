using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Accounts;
using Monteverso.Ratings;

namespace Monteverso.Platform.Ratings;

/// <summary>Current public progress for each rating category defined by the game.</summary>
public sealed record PlayerRanksResponse(SeasonResponse? Season, string Game, IReadOnlyList<RankResponse> Ranks);

/// <summary>Public leaderboard row, without account details or matchmaking data.</summary>
public sealed record StandingResponse(int Position, string Id, string Name, string? AvatarUrl, RankResponse Rank);

/// <summary>A page of placed players ordered by visible rank only.</summary>
public sealed record StandingsResponse(SeasonResponse? Season, string Game, string[] Categories,
    IReadOnlyList<StandingResponse> Items, bool HasNext);

public interface IRatingService
{
    Task<PlayerRanksResponse> Profile(string game, string[] categories, string user, CancellationToken ct);
    Task<StandingsResponse> Standings(string game, string[] categories, string category, int page, CancellationToken ct);
}

public sealed class RatingService(AppDbContext db, ISeasons seasons) : IRatingService
{
    public async Task<PlayerRanksResponse> Profile(string game, string[] categories, string user, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Id == user, ct)) throw new PlayException(404, "Jogador não encontrado.");
        var season = (await seasons.Current(ct)).Season;
        if (season is null) return new(null, game, []);
        var ratings = await db.Ratings.AsNoTracking()
            .Where(r => r.SeasonId == season.Id && r.UserId == user && r.Game == game)
            .ToDictionaryAsync(r => r.Category, ct);
        var ranks = categories.Select(category => RankResponse.From(category,
            ratings.GetValueOrDefault(category)?.Snapshot() ?? new RatingState())).ToArray();
        return new(season, game, ranks);
    }

    public async Task<StandingsResponse> Standings(string game, string[] categories, string category, int page, CancellationToken ct)
    {
        const int limit = 20;
        if (!categories.Contains(category)) throw new PlayException(400, "Categoria de classificação desconhecida.");
        var season = (await seasons.Current(ct)).Season;
        if (season is null) return new(null, game, categories, [], false);
        var skip = (page - 1) * limit;
        var rows = await (from r in db.Ratings.AsNoTracking()
                          where r.SeasonId == season.Id && r.Game == game && r.Category == category
                              && r.Games >= RatingState.PlacementGames
                          join player in db.Users on r.UserId equals player.Id
                          orderby r.Tier descending, (r.SeriesWins != null) descending,
                              r.SeriesWins descending, r.SeriesLosses,
                              (r.SeriesWins == null ? r.Points : 0) descending, r.RankedAt, r.UserId
                          select new { Rank = r, player.DisplayName, player.AvatarId })
            .Skip(skip).Take(limit + 1).ToListAsync(ct);
        var items = rows.Take(limit).Select((row, i) => new StandingResponse(skip + i + 1, row.Rank.UserId,
            row.DisplayName, AvatarUrls.For(row.Rank.UserId, row.AvatarId), RankResponse.From(category, row.Rank.Snapshot()))).ToArray();
        return new(season, game, categories, items, rows.Count > limit);
    }
}
