namespace Monteverso.Platform.Lobby;

/// <summary>A player waiting in the automatic queue of one game mode. The lease is renewed by lobby presence.</summary>
public sealed class LobbyTicket
{
    public required string UserId { get; set; }
    public required string Game { get; set; }
    public required string Mode { get; set; }
    /// <summary>Original entry time. Players returned from a failed ready check keep it.</summary>
    public DateTimeOffset QueuedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>
/// A table being gathered. With a host it is a room (public or reachable by link). Without a host it is a proposal
/// formed by the queue, whose members keep their tickets until everyone confirms.
/// </summary>
public sealed class LobbyRoom
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Code { get; set; }
    public required string Game { get; set; }
    public required string Mode { get; set; }
    public int Capacity { get; set; }
    public bool Public { get; set; }
    public string? HostId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>End of the ready check; null while the room is not starting.</summary>
    public DateTimeOffset? CheckDeadline { get; set; }
    public List<RoomMember> Members { get; set; } = [];
}

/// <summary>A user belongs to at most one room. The host is also a member.</summary>
public sealed class RoomMember
{
    public required string UserId { get; set; }
    public Guid RoomId { get; set; }
    public DateTimeOffset JoinedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public bool Ready { get; set; }
}
