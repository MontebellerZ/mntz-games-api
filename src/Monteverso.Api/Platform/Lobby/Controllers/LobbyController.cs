using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Monteverso.Platform.Lobby.Application;

namespace Monteverso.Platform.Lobby.Controllers;

[ApiController, Authorize, Route("api/lobby")]
public sealed class LobbyController(LobbyService lobby) : ControllerBase
{
    public sealed record RhythmRequest(string Rhythm);
    string Player => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet]
    public Task<LobbyView> Get(CancellationToken ct) => lobby.Read(Player, ct);
    [HttpPost("queue")]
    public Task<LobbyView> Queue(RhythmRequest input, CancellationToken ct) => lobby.Enter(Player, input.Rhythm, false, ct);
    [HttpDelete("queue")]
    public Task<LobbyView> Leave(CancellationToken ct) => lobby.Cancel(Player, false, ct);
    [HttpPost("invites")]
    public Task<LobbyView> Invite(RhythmRequest input, CancellationToken ct) => lobby.Enter(Player, input.Rhythm, true, ct);
    [HttpDelete("invites")]
    public Task<LobbyView> Revoke(CancellationToken ct) => lobby.Cancel(Player, true, ct);
    [HttpGet("invites/{code}")]
    public Task<InviteDetails> Details(string code, CancellationToken ct) => lobby.Details(Player, code, ct);
    [HttpPost("invites/{code:length(48)}/accept")]
    public Task<LobbyView> Accept(string code, CancellationToken ct) => lobby.Accept(Player, code, ct);
    [HttpPost("presence")]
    public async Task<IActionResult> Presence(CancellationToken ct)
    {
        await lobby.Presence(Player, ct);
        return NoContent();
    }
}
