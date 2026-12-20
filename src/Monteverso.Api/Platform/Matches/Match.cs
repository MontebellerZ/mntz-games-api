using Monteverso.Games;

namespace Monteverso.Platform.Matches;

/// <summary>A table of any registered game. The game owns <see cref="StateJson"/>; the platform owns everything else.</summary>
public sealed class Match
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Game { get; set; }
    public required string Mode { get; set; }
    /// <summary>Rating category of the mode when the match was created; null for casual modes.</summary>
    public string? Category { get; set; }
    public required string StateJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Clocks of the awaited seats are debited up to this instant. Later than now during the first-turn grace.</summary>
    public DateTimeOffset TurnStartedAt { get; set; }
    public DateTimeOffset? Deadline { get; set; }
    /// <summary>Seat that loses time or is treated as gone at <see cref="Deadline"/>.</summary>
    public int? DeadlineSeat { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string? Reason { get; set; }
    public Guid? RematchId { get; set; }
    public bool RematchDeclined { get; set; }
    public int Version { get; set; }
    public List<MatchSeat> Seats { get; set; } = [];
}

public sealed class MatchSeat
{
    public Guid MatchId { get; set; }
    public int Seat { get; set; }
    public required string UserId { get; set; }
    /// <summary>Remaining time, debited while the seat is awaited. Null when the seat has no clock or timer.</summary>
    public long? ClockMs { get; set; }
    /// <summary>Since when the game waits for this seat; null when it is not awaited. Drives the abandonment wait.</summary>
    public DateTimeOffset? AwaitedSince { get; set; }
    public int? Place { get; set; }
    public GameOutcome? Outcome { get; set; }
    /// <summary>When the seat resigned or abandoned. A seat that left never plays again in this match.</summary>
    public DateTimeOffset? LeftAt { get; set; }
    /// <summary>Left by exceeding the reconnection window; resignations are not abandonments.</summary>
    public bool Abandoned { get; set; }
    public bool DrawOffered { get; set; }
    /// <summary>Declined the last draw offer; the others can only insist after the next action.</summary>
    public bool DrawDeclined { get; set; }
    public bool Rematch { get; set; }
    public string? RatingJson { get; set; }
}
