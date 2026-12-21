using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Realtime;

namespace Monteverso.Platform.Games;

public sealed record FavoriteGame(string UserId, string Game);

public interface IFavoriteGames
{
    Task<HashSet<string>> List(string player, CancellationToken ct);
    Task Set(string player, string game, bool favorite, CancellationToken ct);
}

public sealed class FavoriteGames(AppDbContext db, GameCatalog catalog, MatchNotifier notifier) : IFavoriteGames
{
    public Task<HashSet<string>> List(string player, CancellationToken ct) =>
        db.FavoriteGames.Where(f => f.UserId == player).Select(f => f.Game).ToHashSetAsync(ct);

    public async Task Set(string player, string game, bool favorite, CancellationToken ct)
    {
        catalog.Find(game);
        var existing = db.FavoriteGames.Where(f => f.UserId == player && f.Game == game);
        if (favorite)
        {
            if (await existing.AnyAsync(ct)) return;
            db.FavoriteGames.Add(new(player, game));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2627 })
            {
                // Another device inserted the same composite primary key first.
                return;
            }
        }
        else if (await existing.ExecuteDeleteAsync(ct) == 0) return;

        await notifier.Changed(player);
    }
}
