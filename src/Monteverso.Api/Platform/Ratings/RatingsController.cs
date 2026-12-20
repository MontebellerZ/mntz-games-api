using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Monteverso.Platform.Games;

namespace Monteverso.Platform.Ratings;

/// <summary>Last calendar day to include in the current season (Brasília).</summary>
public sealed record SeasonEndRequest
{
    public required DateOnly EndsOn { get; init; }
}

[ApiController, Authorize, Route("api")]
public sealed class RatingsController(IRatingService ratings, ISeasons seasons, GameCatalog catalog) : ControllerBase
{
    Monteverso.Games.GameInfo Game(string id) => (catalog.Get(id) ?? throw new PlayException(404, "Jogo não encontrado.")).Info;

    [HttpGet("players/{id}/ratings/{game}")]
    [EndpointSummary("Progress in each rating category of a game for the current season.")]
    public Task<PlayerRanksResponse> Profile(string id, string game, CancellationToken ct)
    {
        var info = Game(game);
        return ratings.Profile(info.Id, [.. info.RatingCategories], id, ct);
    }

    [HttpGet("games/{game}/ranking")]
    [EndpointSummary("Current standings of a rating category, excluding unfinished placements. Defaults to the game's first category.")]
    public Task<StandingsResponse> Ranking(string game, CancellationToken ct, [FromQuery, StringLength(24)] string? category = null,
        [FromQuery, Range(1, int.MaxValue / 20)] int page = 1)
    {
        var info = Game(game);
        if (info.RatingCategories.Count == 0) throw new PlayException(404, "Este jogo não tem ranking.");
        return ratings.Standings(info.Id, [.. info.RatingCategories], category ?? info.RatingCategories[0], page, ct);
    }

    [HttpGet("seasons/current")]
    [EndpointSummary("Active season and the current date in Brasília.")]
    public Task<SeasonStatusResponse> Current(CancellationToken ct) => seasons.Current(ct);

    [HttpPost("seasons"), Authorize(Roles = "Admin")]
    [EndpointSummary("Open the first competitive season immediately.")]
    [ProducesResponseType<SeasonResponse>(201), ProducesResponseType(403), ProducesResponseType(409)]
    public async Task<ActionResult<SeasonResponse>> Start(CancellationToken ct) =>
        CreatedAtAction(nameof(Current), await seasons.Start(ct));

    [HttpPut("seasons/{id:int}/end"), Authorize(Roles = "Admin")]
    [EndpointSummary("Schedule the next season for midnight after the selected date.")]
    [ProducesResponseType<SeasonResponse>(200), ProducesResponseType(400), ProducesResponseType(403), ProducesResponseType(409)]
    public Task<SeasonResponse> Schedule(int id, SeasonEndRequest request, CancellationToken ct) =>
        seasons.Schedule(id, request.EndsOn, ct);
}
