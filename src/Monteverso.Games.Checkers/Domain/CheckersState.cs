using System.Collections.Immutable;

namespace Monteverso.Games.Checkers.Domain;

public sealed record CheckersState(string Board, bool WhiteToMove)
{
    public int QuietKingPlies { get; init; }
    public int EndingPlies { get; init; }
    public ImmutableArray<string> PriorPositions { get; init; } = [];
}
