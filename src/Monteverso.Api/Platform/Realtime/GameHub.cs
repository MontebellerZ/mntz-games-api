using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Monteverso.Platform.Matches.Application;

namespace Monteverso.Platform.Realtime;

[Authorize]
public sealed class GameHub(PresenceTracker presence, MatchService matches, ILogger<GameHub> log) : Hub
{
    public override async Task OnConnectedAsync()
    {
        if (Context.UserIdentifier is { } user && presence.Connected(user)) await Announce(user);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.UserIdentifier is { } user && presence.Disconnected(user)) await Announce(user);
        await base.OnDisconnectedAsync(exception);
    }

    // A database failure must not refuse the realtime connection; the match is re-evaluated on every read.
    async Task Announce(string user)
    {
        try { await matches.PresenceChanged(user, CancellationToken.None); }
        catch (Exception ex) { log.LogError(ex, "Não foi possível atualizar a presença do jogador na partida."); }
    }
}

// Only an invalidation is pushed; authenticated controllers fetch the canonical snapshot.
public sealed class MatchNotifier(IHubContext<GameHub> hub)
{
    public Task Changed(params string[] players) => hub.Clients.Users(players).SendAsync("Refresh");
}
