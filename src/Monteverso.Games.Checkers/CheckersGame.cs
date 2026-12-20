using Monteverso.Games.Checkers.Domain;

namespace Monteverso.Games.Checkers;

/// <summary>Persisted match state. Seat 0 plays white and moves first; seat 1 plays black.</summary>
public sealed record CheckersMatch(CheckersState Position, IReadOnlyList<CheckersMove> Moves);

public sealed record CheckersMove(int[] Path, bool Capture);

/// <summary>A move: the origin followed by every landing square.</summary>
public sealed record CheckersAction(int[] Path);

/// <summary>Public position; legal moves are listed only for the seat to move.</summary>
public sealed record CheckersView(string Board, bool WhiteToMove, IReadOnlyList<int[]> LegalMoves, IReadOnlyList<CheckersMove> Moves);

public sealed class CheckersGame : Game<CheckersMatch, CheckersAction>
{
    public const string Id = "damas";
    public const int White = 0, Black = 1;

    static readonly GameInfo Definition = new(Id, "Damas", "Ritmo",
        [Rhythm(3, 0), Rhythm(3, 2), Rhythm(5, 0), Rhythm(5, 3), Rhythm(10, 0), Rhythm(10, 5), Rhythm(0, 0)],
        ["Bullet", "Blitz", "Rápidas", "Clássicas"])
    {
        AgreedDraws = true
    };

    public override GameInfo Info => Definition;

    /// <summary>Rating category by the estimated duration per player with 40 increments; untimed games are Clássicas.</summary>
    public static string Category(TimeControl? clock) => clock is null ? "Clássicas"
        : (clock.Initial + 40 * clock.Increment).TotalSeconds switch
        {
            < 180 => "Bullet",
            < 600 => "Blitz",
            _ => "Rápidas"
        };

    static GameMode Rhythm(int minutes, int increment)
    {
        var clock = minutes == 0 ? null : new TimeControl(TimeSpan.FromMinutes(minutes), TimeSpan.FromSeconds(increment));
        return clock is null
            ? new("sem-limite", "Sem limite", Category(null), null, 2, 2, 2)
            : new($"{minutes}+{increment}", $"{minutes} + {increment}", Category(clock), clock, 2, 2, 2);
    }

    static int Mover(CheckersState position) => position.WhiteToMove ? White : Black;

    static int Pieces(string board, bool white) => board.Count(c => white ? c is 'w' or 'W' : c is 'b' or 'B');

    static GameStep<CheckersMatch> Next(CheckersMatch state) => CheckersEngine.Result(state.Position) switch
    {
        null => new(state, [Mover(state.Position)]),
        "draw" => new(state, [], GameEnd.Draw(2, "Empate pelo regulamento")),
        var winner => new(state, [], GameEnd.Winner(winner == "white" ? White : Black, 2, "Adversário sem lance legal"))
    };

    protected override GameStep<CheckersMatch> Start(GameStart start) => Next(new(CheckersEngine.Initial(), []));

    protected override GameStep<CheckersMatch> Act(GameContext<CheckersMatch> context, CheckersAction action)
    {
        var position = context.State.Position;
        if (context.Seat != Mover(position)) throw new GameRuleException("Aguarde a sua vez.", conflict: true);
        if (action.Path is not { Length: >= 2 and <= 13 } || !CheckersEngine.LegalMoves(position).Any(p => p.SequenceEqual(action.Path)))
            throw new GameRuleException("Trajetória inválida ou captura incompleta.");
        var next = CheckersEngine.Apply(position, action.Path);
        var opponentIsWhite = !position.WhiteToMove;
        var capture = Pieces(next.Board, opponentIsWhite) < Pieces(position.Board, opponentIsWhite);
        return Next(new(next, [.. context.State.Moves, new CheckersMove(action.Path, capture)]));
    }

    protected override GameStep<CheckersMatch> Timeout(GameContext<CheckersMatch> context) =>
        new(context.State, [], GameEnd.Winner(1 - context.Seat, 2, "Tempo esgotado"));

    protected override object View(GameSight<CheckersMatch> sight)
    {
        var position = sight.State.Position;
        var moving = !sight.Finished && sight.Seat is int seat && sight.Awaiting.Contains(seat);
        return new CheckersView(position.Board, position.WhiteToMove,
            moving ? CheckersEngine.LegalMoves(position) : [], sight.State.Moves);
    }
}
