using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Monteverso.Games;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Matches;
using Monteverso.Ratings;

namespace Monteverso.Platform.Ratings;

/// <summary>Scores finished matches of any game through <see cref="RatingEngine"/>, once per table.</summary>
public sealed class MatchRatings(AppDbContext db, ISeasons seasons)
{
    public static RatingResultResponse? For(MatchSeat? seat) => seat?.RatingJson is { } json
        ? JsonSerializer.Deserialize<RatingResultResponse>(json) ?? throw new InvalidDataException("Resultado competitivo inválido.")
        : null;

    /// <summary>Ratings before a match. Closing a season waits for tables of that category still running past midnight.</summary>
    public Task<Dictionary<string, RatingHistory>> Load(string game, string category, int season, string[] ids, CancellationToken ct) =>
        RatingHistory.Load(db, game, category, season, ids, ct, async () =>
        {
            var start = await db.Seasons.Where(s => s.Id == season).Select(s => s.StartsAt).SingleAsync(ct);
            if (await db.Matches.AnyAsync(m => m.Game == game && m.Category == category && m.Deadline < start, ct))
                throw new PlayException(503, "Finalizando partidas da temporada anterior. Tente novamente em instantes.");
        });

    static Outcome Map(GameOutcome? outcome) => outcome switch
    {
        GameOutcome.Win => Outcome.Win,
        GameOutcome.Draw => Outcome.Draw,
        GameOutcome.Loss => Outcome.Loss,
        _ => throw new InvalidDataException("Assento sem resultado.")
    };

    // Called inside the match lock. MatchService commits the match and every rating row together.
    public async Task Record(Match match, CancellationToken ct)
    {
        var finishedAt = match.FinishedAt ?? throw new InvalidOperationException("Partida em andamento.");
        if (match.Seats.Any(s => s.RatingJson is not null)) throw new InvalidOperationException("Partida já pontuada.");
        if (match.Category is not { } category || await seasons.At(finishedAt, ct) is not int season) return;
        var ratings = await Load(match.Game, category, season, match.Seats.Select(s => s.UserId).ToArray(), ct);

        var players = match.Seats.Select(s => new Participant(s.UserId, ratings[s.UserId].State, ratings[s.UserId].Games,
            s.Place ?? throw new InvalidDataException("Assento sem colocação."), Map(s.Outcome), s.Abandoned)).ToArray();
        var changes = RatingEngine.Calculate(players);

        foreach (var seat in match.Seats)
        {
            var change = changes[seat.UserId];
            var row = ratings[seat.UserId].Current;
            if (row is null)
            {
                row = new PlayerRating { UserId = seat.UserId, Game = match.Game, Category = category, SeasonId = season };
                db.Ratings.Add(row);
            }
            row.Apply(change.State, finishedAt);
            seat.RatingJson = JsonSerializer.Serialize(
                new RatingResultResponse(season, RankResponse.From(category, change.State), change.PdlChange, seat.Abandoned));
        }
    }
}
