using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Games;
using Monteverso.Platform.Matches.Application;

namespace Monteverso.Platform.Players;

/// <summary>Public identity of a player: never includes the email or other account data.</summary>
public sealed record PlayerProfile(string Id, string Name, string? AvatarUrl, string? BannerUrl,
    string? ProfileBackgroundColor, string? ProfileBackgroundUrl, int? ProfileBackgroundOpacity);

[ApiController, Authorize, Route("api/players/{id}")]
public sealed class PlayersController(AppDbContext db, GameCatalog catalog) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Returns the public profile of a player.")]
    public async Task<ActionResult<PlayerProfile>> Get(string id, CancellationToken ct)
    {
        var player = await db.Users.AsNoTracking().Where(user => user.Id == id)
            .Select(user => new { user.Id, user.DisplayName, user.AvatarId, user.BannerId,
                user.ProfileBackgroundColor, user.ProfileBackgroundId, user.ProfileBackgroundOpacity }).SingleOrDefaultAsync(ct);
        if (player is null) return NotFound();
        return new PlayerProfile(player.Id, player.DisplayName,
            AvatarUrls.For(player.Id, player.AvatarId), AvatarUrls.BannerFor(player.Id, player.BannerId),
            player.ProfileBackgroundColor, AvatarUrls.BackgroundFor(player.Id, player.ProfileBackgroundId), player.ProfileBackgroundOpacity);
    }

    [HttpGet("history")]
    [EndpointSummary("Returns a filtered page of a player's finished matches.")]
    public async Task<ActionResult<HistoryPageResponse>> History(string id, [FromQuery] HistoryQuery query, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(user => user.Id == id, ct)) return NotFound();
        return Ok(await MatchHistory.Page(db, catalog, id, User.FindFirstValue(ClaimTypes.NameIdentifier)!, query, ct));
    }
}
