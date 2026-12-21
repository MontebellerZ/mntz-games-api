using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Monteverso.Games;

namespace Monteverso.Platform.Games;

public sealed record ClockResponse(long InitialMs, long IncrementMs);

public sealed record ModeResponse(string Id, string Name, string? Category, ClockResponse? Clock,
    int MinSeats, int MaxSeats, int QueueSeats, int? TargetScore, string? BaseModeId, string? PhaseClock)
{
    public static ModeResponse From(GameMode mode) => new(mode.Id, mode.Name, mode.RatingCategory,
        mode.Clock is { } clock ? new((long)clock.Initial.TotalMilliseconds, (long)clock.Increment.TotalMilliseconds) : null,
        mode.MinSeats, mode.MaxSeats, mode.QueueSeats, mode.TargetScore, mode.BaseModeId, mode.PhaseClock);
}

/// <summary>Catalog entry with the current player's favorite flag.</summary>
public sealed record GameResponse(string Id, string Name, string ModeLabel, IReadOnlyList<ModeResponse> Modes,
    IReadOnlyList<string> Categories, bool AgreedDraws, bool Favorite)
{
    public static GameResponse From(GameInfo info, bool favorite) => new(info.Id, info.Name, info.ModeLabel,
        info.Modes.Select(ModeResponse.From).ToArray(), info.RatingCategories, info.AgreedDraws, favorite);
}

[ApiController, Authorize, Route("api/games")]
public sealed class GamesController(GameCatalog catalog, IFavoriteGames favorites) : ControllerBase
{
    string? Player => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [HttpGet, AllowAnonymous]
    [EndpointSummary("Registered games with their modes, rating categories and personal favorites.")]
    public async Task<IEnumerable<GameResponse>> List(CancellationToken ct)
    {
        HashSet<string> saved = Player is { } player ? await favorites.List(player, ct) : [];
        return catalog.All.Select(game => GameResponse.From(game.Info, saved.Contains(game.Info.Id)));
    }

    [HttpPut("{game}/favorite")]
    [EndpointSummary("Add a game to the signed-in player's favorites.")]
    public async Task<NoContentResult> Favorite(string game, CancellationToken ct)
    {
        await favorites.Set(Player!, game, true, ct);
        return NoContent();
    }

    [HttpDelete("{game}/favorite")]
    [EndpointSummary("Remove a game from the signed-in player's favorites.")]
    public async Task<NoContentResult> Unfavorite(string game, CancellationToken ct)
    {
        await favorites.Set(Player!, game, false, ct);
        return NoContent();
    }
}
