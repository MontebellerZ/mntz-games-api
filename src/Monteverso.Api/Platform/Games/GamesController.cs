using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Monteverso.Games;

namespace Monteverso.Platform.Games;

public sealed record ClockResponse(long InitialMs, long IncrementMs);

public sealed record ModeResponse(string Id, string Name, string? Category, ClockResponse? Clock,
    int MinSeats, int MaxSeats, int QueueSeats)
{
    public static ModeResponse From(GameMode mode) => new(mode.Id, mode.Name, mode.RatingCategory,
        mode.Clock is { } clock ? new((long)clock.Initial.TotalMilliseconds, (long)clock.Increment.TotalMilliseconds) : null,
        mode.MinSeats, mode.MaxSeats, mode.QueueSeats);
}

public sealed record GameResponse(string Id, string Name, string ModeLabel, IReadOnlyList<ModeResponse> Modes,
    IReadOnlyList<string> Categories, bool AgreedDraws)
{
    public static GameResponse From(GameInfo info) => new(info.Id, info.Name, info.ModeLabel,
        info.Modes.Select(ModeResponse.From).ToArray(), info.RatingCategories, info.AgreedDraws);
}

[ApiController, AllowAnonymous, Route("api/games")]
public sealed class GamesController(GameCatalog catalog) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Registered games with their modes and rating categories.")]
    public IEnumerable<GameResponse> List() => catalog.All.Select(game => GameResponse.From(game.Info));
}
