using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Lobby;
using Monteverso.Platform.Matches;

namespace Monteverso.Platform.Ratings;

/// <summary>Current public progress for each time category of a game.</summary>
public sealed record PlayerRanksResponse(SeasonResponse? Season, string Game, IReadOnlyList<RankResponse> Ranks);

/// <summary>Public leaderboard row, without account details or matchmaking data.</summary>
public sealed record StandingResponse(int Position, string Id, string Name, string? AvatarUrl, RankResponse Rank);

/// <summary>A page of placed players ordered by visible rank only.</summary>
public sealed record StandingsResponse(SeasonResponse? Season, string Game, string[] Categories,
    IReadOnlyList<StandingResponse> Items, bool HasNext);

public interface IRatingService
{
    Task Record(Match match, bool abandonment, CancellationToken ct);
    Task<LobbyTicket?> Opponent(LobbyTicket player, DateTimeOffset now, CancellationToken ct);
    Task<PlayerRanksResponse> Profile(string user, CancellationToken ct);
    Task<StandingsResponse> Standings(string category, int page, CancellationToken ct);
}

internal sealed record MatchRatings(RatingResultResponse White, RatingResultResponse Black)
{
    public static RatingResultResponse? For(Match match, string? side)
    {
        if (side is null || match.RatingJson is null) return null;
        var ratings = JsonSerializer.Deserialize<MatchRatings>(match.RatingJson)
            ?? throw new InvalidDataException("Resultado competitivo inválido.");
        return side == "white" ? ratings.White : ratings.Black;
    }
}

public sealed class RatingService(AppDbContext db, ISeasons seasons) : IRatingService
{
    // Called only on the unfinished -> finished transition, inside the match transaction and lock.
    public async Task Record(Match match, bool abandonment, CancellationToken ct)
    {
        if (await seasons.At(match.FinishedAt!.Value, ct) is not int season) return;
        var category = Rhythm.Find(match.Rhythm).Category;
        var participants = db.Ratings.Where(r => r.UserId == match.WhiteId || r.UserId == match.BlackId);
        var experience = await participants.GroupBy(r => r.UserId)
            .Select(g => new { Id = g.Key, Games = g.Sum(r => r.Games) }).ToDictionaryAsync(x => x.Id, x => x.Games, ct);
        var ratings = await participants.Where(r => r.Game == Rhythm.Game && r.Category == category && r.SeasonId <= season)
            .GroupBy(r => r.UserId).Select(g => g.OrderByDescending(r => r.SeasonId).First()).ToListAsync(ct);
        PlayerRating Get(string user)
        {
            var last = ratings.SingleOrDefault(r => r.UserId == user);
            if (last?.SeasonId == season) return last;
            var current = PlayerRating.Begin(user, Rhythm.Game, category, season, last);
            db.Ratings.Add(current);
            return current;
        }
        var white = Get(match.WhiteId);
        var black = Get(match.BlackId);
        var whiteMmr = white.Mmr;
        var score = match.Result switch
        {
            "white" => 1d, "black" => 0d, "draw" => .5d,
            _ => throw new InvalidDataException("Resultado de partida inválido.")
        };
        var a = white.Play(black.Mmr, score, experience.GetValueOrDefault(white.UserId), abandonment && score == 0);
        var b = black.Play(whiteMmr, 1 - score, experience.GetValueOrDefault(black.UserId), abandonment && score == 1);
        match.RatingJson = JsonSerializer.Serialize(new MatchRatings(a, b));
    }

    public async Task<LobbyTicket?> Opponent(LobbyTicket player, DateTimeOffset now, CancellationToken ct)
    {
        var candidates = await db.Tickets.Where(t => t.InviteCode == null && t.Rhythm == player.Rhythm
            && t.UserId != player.UserId && t.ExpiresAt > now).OrderBy(t => t.CreatedAt).ThenBy(t => t.UserId).ToListAsync(ct);
        if (candidates.Count == 0 || await seasons.At(now, ct) is not int season) return candidates.FirstOrDefault();
        var category = Rhythm.Find(player.Rhythm).Category;
        var ids = candidates.Select(t => t.UserId).Append(player.UserId).ToArray();
        var latest = await db.Ratings.AsNoTracking()
            .Where(r => ids.Contains(r.UserId) && r.Game == Rhythm.Game && r.Category == category && r.SeasonId <= season)
            .GroupBy(r => r.UserId).Select(g => g.OrderByDescending(r => r.SeasonId)
                .Select(r => new { r.UserId, r.Mmr, r.SeasonId }).First()).ToListAsync(ct);
        var skills = latest.ToDictionary(r => r.UserId, r => PlayerRating.Reset(r.Mmr, season - r.SeasonId));
        var mmr = skills.GetValueOrDefault(player.UserId, RatingRules.BaseMmr);
        double Gap(LobbyTicket t) => Math.Abs(mmr - skills.GetValueOrDefault(t.UserId, RatingRules.BaseMmr));
        bool Eligible(LobbyTicket t)
        {
            var waited = now - (t.CreatedAt < player.CreatedAt ? t.CreatedAt : player.CreatedAt);
            return waited.TotalSeconds >= 90 || Gap(t) <= 100 + 5 * waited.TotalSeconds;
        }
        return candidates.Where(Eligible).MinBy(Gap);
    }

    public async Task<PlayerRanksResponse> Profile(string user, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Id == user, ct)) throw new PlayException(404, "Jogador não encontrado.");
        var season = (await seasons.Current(ct)).Season;
        if (season is null) return new(null, Rhythm.Game, []);
        var ratings = await db.Ratings.AsNoTracking()
            .Where(r => r.SeasonId == season.Id && r.UserId == user && r.Game == Rhythm.Game)
            .ToDictionaryAsync(r => r.Category, ct);
        var ranks = Rhythm.Categories.Select(category => (ratings.GetValueOrDefault(category)
            ?? PlayerRating.Begin(user, Rhythm.Game, category, season.Id, null)).Visible()).ToArray();
        return new(season, Rhythm.Game, ranks);
    }

    public async Task<StandingsResponse> Standings(string category, int page, CancellationToken ct)
    {
        const int limit = 20;
        if (!Rhythm.Categories.Contains(category)) throw new PlayException(400, "Categoria de tempo desconhecida.");
        var season = (await seasons.Current(ct)).Season;
        if (season is null) return new(null, Rhythm.Game, Rhythm.Categories, [], false);
        var skip = (page - 1) * limit;
        var rows = await (from r in db.Ratings.AsNoTracking()
                          where r.SeasonId == season.Id && r.Game == Rhythm.Game && r.Category == category
                              && r.Games >= RatingRules.PlacementGames
                          join player in db.Users on r.UserId equals player.Id
                          orderby r.Tier descending, (r.SeriesWins != null) descending,
                              (r.SeriesWins == null ? r.Points : 0) descending, player.DisplayName
                          select new { Rank = r, player.DisplayName, player.AvatarId })
            .Skip(skip).Take(limit + 1).ToListAsync(ct);
        var items = rows.Take(limit).Select((row, i) => new StandingResponse(skip + i + 1, row.Rank.UserId,
            row.DisplayName, AvatarUrls.For(row.Rank.UserId, row.AvatarId), row.Rank.Visible())).ToArray();
        return new(season, Rhythm.Game, Rhythm.Categories, items, rows.Count > limit);
    }
}
