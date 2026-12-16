namespace Monteverso.Platform.Matches;

public sealed class Match
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Rhythm { get; set; }
    public required string WhiteId { get; set; }
    public required string BlackId { get; set; }
    public required string StateJson { get; set; }
    public string MovesJson { get; set; } = "[]";
    public bool WhiteToMove { get; set; }
    public long WhiteMs { get; set; }
    public long BlackMs { get; set; }
    public DateTimeOffset TurnStartedAt { get; set; }
    public DateTimeOffset? Deadline { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string? Result { get; set; }
    public string? Reason { get; set; }
    public string? RatingJson { get; set; }
    public string? DrawOfferedBy { get; set; }
    /// <summary>Lado que recusou o último empate; quem propôs só pode insistir depois do próximo lance.</summary>
    public string? DrawDeclinedBy { get; set; }
    public string? RematchBy { get; set; }
    public bool RematchDeclined { get; set; }
    public Guid? RematchId { get; set; }
    public int Version { get; set; }
}
