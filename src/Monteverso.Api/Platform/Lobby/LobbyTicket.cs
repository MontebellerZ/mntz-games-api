namespace Monteverso.Platform.Lobby;

public sealed class LobbyTicket
{
    public required string UserId { get; set; }
    public required string Rhythm { get; set; }
    public string? InviteCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed record Rhythm(string Id, int Minutes, int Increment)
{
    public const string Game = "Damas";
    public static readonly string[] Categories = ["Bullet", "Blitz", "Rápidas", "Clássicas"];
    public bool HasClock => Minutes > 0;
    public string Category => !HasClock ? "Clássicas" : (Minutes * 60 + Increment * 40) switch
    {
        < 180 => "Bullet",
        < 600 => "Blitz",
        _ => "Rápidas"
    };

    public static readonly Rhythm[] All = [
        new("3+0", 3, 0), new("3+2", 3, 2), new("5+0", 5, 0), new("5+3", 5, 3),
        new("10+0", 10, 0), new("10+5", 10, 5), new("sem-limite", 0, 0)
    ];

    public static Rhythm Find(string id) => All.FirstOrDefault(x => x.Id == id)
        ?? throw new PlayException(400, "Ritmo desconhecido.");
}
