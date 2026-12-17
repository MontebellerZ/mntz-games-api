using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform;
using Monteverso.Platform.Matches;
using Monteverso.Platform.Ratings;
using Monteverso.Ratings;

namespace Monteverso.Games.Checkers;

public sealed class CheckersRatings(AppDbContext db, ISeasons seasons)
{
    sealed record MatchRatings(RatingResultResponse White, RatingResultResponse Black);

    public static RatingResultResponse? For(Match match, string? side)
    {
        if (side is null || match.RatingJson is null) return null;
        var ratings = JsonSerializer.Deserialize<MatchRatings>(match.RatingJson)
            ?? throw new InvalidDataException("Resultado competitivo inválido.");
        return side switch
        {
            "white" => ratings.White,
            "black" => ratings.Black,
            _ => throw new ArgumentOutOfRangeException(nameof(side))
        };
    }

    public Task<Dictionary<string, RatingHistory>> Load(string category, int season, string[] ids, CancellationToken ct) =>
        RatingHistory.Load(db, Rhythm.Game, category, season, ids, ct, async () =>
        {
            // An expired table can still be waiting for the deadline worker after midnight.
            var rhythms = Rhythm.All.Where(r => r.Category == category).Select(r => r.Id).ToArray();
            var start = await db.Seasons.Where(s => s.Id == season).Select(s => s.StartsAt).SingleAsync(ct);
            if (await db.Matches.AnyAsync(m => rhythms.Contains(m.Rhythm) && m.Deadline < start, ct))
                throw new PlayException(503, "Finalizando partidas da temporada anterior. Tente novamente em instantes.");
        });

    // Called inside the match lock. MatchService commits the match and both player rows together.
    public async Task Record(Match match, bool abandonment, CancellationToken ct)
    {
        if (match.RatingJson is not null) throw new InvalidOperationException("Partida já pontuada.");
        var finishedAt = match.FinishedAt ?? throw new InvalidOperationException("Partida em andamento.");
        if (await seasons.At(finishedAt, ct) is not int season) return;
        var category = Rhythm.Find(match.Rhythm).Category;
        var ratings = await Load(category, season, [match.WhiteId, match.BlackId], ct);

        Participant Seat(string id, Outcome outcome)
        {
            var history = ratings[id];
            var lost = outcome == Outcome.Loss;
            return new(id, history.State, history.Games, lost ? 2 : 1, outcome, abandonment && lost);
        }

        var (white, black) = match.Result switch
        {
            "white" => (Outcome.Win, Outcome.Loss),
            "black" => (Outcome.Loss, Outcome.Win),
            "draw" when !abandonment => (Outcome.Draw, Outcome.Draw),
            _ => throw new InvalidDataException("Resultado de partida inválido.")
        };
        var a = Seat(match.WhiteId, white);
        var b = Seat(match.BlackId, black);
        var changes = RatingEngine.Calculate([a, b]);

        RatingResultResponse Store(Participant player)
        {
            var change = changes[player.Id];
            var row = ratings[player.Id].Current;
            if (row is null)
            {
                row = new PlayerRating { UserId = player.Id, Game = Rhythm.Game, Category = category, SeasonId = season };
                db.Ratings.Add(row);
            }
            row.Apply(change.State, finishedAt);
            return new(season, RankResponse.From(category, change.State), change.PdlChange, player.Abandoned);
        }
        match.RatingJson = JsonSerializer.Serialize(new MatchRatings(Store(a), Store(b)));
    }
}
