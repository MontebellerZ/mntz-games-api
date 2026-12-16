using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Matches.Application;

namespace Monteverso.Platform.Matches.Controllers;

[ApiController, Authorize, Route("api/matches")]
public sealed class MatchesController(MatchService matches, AppDbContext db) : ControllerBase
{
    string Player => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet("{id:guid}")]
    public Task<MatchView> Get(Guid id, CancellationToken ct) => matches.Read(id, Player, ct);

    [HttpPost("{id:guid}/moves")]
    public Task<MatchView> Move(Guid id, MoveCommand command, CancellationToken ct) => matches.Move(id, Player, command, ct);

    [HttpPost("{id:guid}/resign")]
    public Task<MatchView> Resign(Guid id, CancellationToken ct) => matches.Resign(id, Player, ct);

    [HttpPost("{id:guid}/draw")]
    public Task<MatchView> Draw(Guid id, CancellationToken ct) => matches.Draw(id, Player, ct);

    [HttpPost("{id:guid}/draw/decline")]
    public Task<MatchView> DeclineDraw(Guid id, CancellationToken ct) => matches.DeclineDraw(id, Player, ct);

    [HttpPost("{id:guid}/rematch")]
    public Task<MatchView> Rematch(Guid id, CancellationToken ct) => matches.Rematch(id, Player, ct);

    [HttpPost("{id:guid}/rematch/decline")]
    public Task<MatchView> DeclineRematch(Guid id, CancellationToken ct) => matches.DeclineRematch(id, Player, ct);

    [HttpGet("history")]
    public Task<IReadOnlyList<HistoryEntry>> History(CancellationToken ct) => MatchHistory.For(db, Player, ct);
}
