using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Monteverso.Platform.Lobby.Application;

namespace Monteverso.Platform.Lobby.Controllers;

[ApiController, Authorize, Route("api/lobby")]
public sealed class LobbyController(LobbyService lobby) : ControllerBase
{
    public sealed record QueueRequest(string Game, string Mode);

    /// <param name="Seats">Capacity; defaults to the mode's maximum.</param>
    public sealed record RoomRequest(string Game, string Mode, int? Seats, bool Public);

    string Player => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet]
    public Task<LobbyView> Get(CancellationToken ct) => lobby.Read(Player, ct);

    [HttpPost("queue")]
    public Task<LobbyView> Queue(QueueRequest input, CancellationToken ct) => lobby.Queue(Player, input.Game, input.Mode, ct);

    [HttpDelete("queue")]
    public Task<LobbyView> LeaveQueue(CancellationToken ct) => lobby.LeaveQueue(Player, ct);

    [HttpPost("rooms")]
    public Task<LobbyView> CreateRoom(RoomRequest input, CancellationToken ct) =>
        lobby.CreateRoom(Player, input.Game, input.Mode, input.Seats, input.Public, ct);

    [HttpGet("rooms")]
    [EndpointSummary("Public rooms still gathering players, oldest first.")]
    public Task<IReadOnlyList<PublicRoomView>> PublicRooms(string? game, CancellationToken ct) => lobby.PublicRooms(game, ct);

    [HttpGet("rooms/counts"), AllowAnonymous]
    [EndpointSummary("Number of joinable public rooms per game, without the room list limit.")]
    public Task<Dictionary<string, int>> OpenRoomCounts(CancellationToken ct) => lobby.OpenRoomCounts(ct);

    [HttpGet("rooms/{code}")]
    public Task<RoomDetails> Details(string code, CancellationToken ct) => lobby.Details(Player, code, ct);

    [HttpPost("rooms/{code:length(48)}/join")]
    public Task<LobbyView> Join(string code, CancellationToken ct) => lobby.Join(Player, code, ct);

    [HttpDelete("room")]
    public Task<LobbyView> LeaveRoom(CancellationToken ct) => lobby.LeaveRoom(Player, ct);

    [HttpPost("room/start")]
    public Task<LobbyView> Start(CancellationToken ct) => lobby.Start(Player, ct);

    [HttpPost("ready")]
    public Task<LobbyView> Ready(CancellationToken ct) => lobby.Ready(Player, ct);

    [HttpPost("decline")]
    public Task<LobbyView> Decline(CancellationToken ct) => lobby.Decline(Player, ct);

    [HttpPost("presence")]
    public async Task<IActionResult> Presence(CancellationToken ct)
    {
        await lobby.Presence(Player, ct);
        return NoContent();
    }
}
