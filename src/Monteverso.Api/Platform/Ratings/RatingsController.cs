using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Monteverso.Games.Checkers;

namespace Monteverso.Platform.Ratings;

/// <summary>Last calendar day to include in the current season (Brasília).</summary>
public sealed record SeasonEndRequest
{
    public required DateOnly EndsOn { get; init; }
}

[ApiController, Authorize, Route("api")]
public sealed class RatingsController(IRatingService ratings, ISeasons seasons) : ControllerBase
{
    [HttpGet("players/{id}/ratings")]
    [EndpointSummary("Progress by time category for the current season.")]
    public Task<PlayerRanksResponse> Profile(string id, CancellationToken ct) =>
        ratings.Profile(Rhythm.Game, Rhythm.Categories, id, ct);

    [HttpGet("ranking")]
    [EndpointSummary("Current Damas standings, excluding unfinished placements.")]
    public Task<StandingsResponse> Ranking(CancellationToken ct, [FromQuery] string category = "Blitz",
        [FromQuery, Range(1, int.MaxValue / 20)] int page = 1) =>
        ratings.Standings(Rhythm.Game, Rhythm.Categories, category, page, ct);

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
