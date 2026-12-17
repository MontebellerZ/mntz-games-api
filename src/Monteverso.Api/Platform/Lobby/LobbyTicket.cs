namespace Monteverso.Platform.Lobby;

public sealed class LobbyTicket
{
    public required string UserId { get; set; }
    public required string Rhythm { get; set; }
    public string? InviteCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
