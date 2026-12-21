using System.Text.Json;

namespace Monteverso.Games;

public enum GameOutcome { Loss, Draw, Win }

/// <summary>Final standing of one seat. Places use competition ranking: tied seats share a place (1, 1, 3).</summary>
public sealed record SeatResult(int Place, GameOutcome Outcome);

/// <summary>Result of a finished match, one entry per seat in seat order.</summary>
public sealed record GameEnd(IReadOnlyList<SeatResult> Seats, string Reason)
{
    public static GameEnd Winner(int winner, int seats, string reason) => new(Enumerable.Range(0, seats)
        .Select(seat => seat == winner ? new SeatResult(1, GameOutcome.Win) : new SeatResult(2, GameOutcome.Loss)).ToArray(), reason);

    public static GameEnd Draw(int seats, string reason) =>
        new(Enumerable.Range(0, seats).Select(_ => new SeatResult(1, GameOutcome.Draw)).ToArray(), reason);

    /// <summary>Seats ordered by score; equal scores share a place. Every first place wins, unless all seats tie: then it is a draw.</summary>
    public static GameEnd Ranked(IReadOnlyList<double> scores, string reason)
    {
        var places = scores.Select(score => 1 + scores.Count(other => other > score)).ToArray();
        var allTied = places.All(place => place == 1);
        return new(places.Select(place => new SeatResult(place,
            allTied ? GameOutcome.Draw : place == 1 ? GameOutcome.Win : GameOutcome.Loss)).ToArray(), reason);
    }
}

/// <summary>
/// Outcome of a game transition: the new state, the seats the game now waits for (several when actions are
/// simultaneous) and, when the match is over, its result. <see cref="Timers"/> replaces the remaining time of
/// specific seats, for games that time each phase instead of using a chess clock.
/// </summary>
public sealed record GameStep<TState>(TState State, IReadOnlyList<int> Awaiting, GameEnd? End = null)
{
    public IReadOnlyDictionary<int, TimeSpan>? Timers { get; init; }

    /// <summary>Seat removed by a successful vote. The platform records the departure and calls Leave.</summary>
    public int? AbandonSeat { get; init; }

    /// <summary>
    /// Whether the action completed the actor's turn, which earns the mode's clock increment. When null, the turn is
    /// complete once the actor is no longer awaited. Set it to true when the actor is awaited again right away, as the
    /// last action of a simultaneous round; set it to false to withhold the increment. Ignored for timeouts and departures.
    /// </summary>
    public bool? TurnEnded { get; init; }
}

/// <summary>Source of randomness. The platform injects it so tests can make games deterministic.</summary>
public interface IGameRandom
{
    /// <returns>An integer in [0, <paramref name="maxExclusive"/>).</returns>
    int Next(int maxExclusive);
}

public sealed record GameStart(GameMode Mode, int Seats, IGameRandom Random, DateTimeOffset Now = default);

/// <summary>Deadline shared by the table, and overdue seats still allowed to act without another timeout.</summary>
public sealed record GameSchedule(DateTimeOffset? Deadline, IReadOnlyCollection<int> Overdue);

/// <summary>
/// A request to change the match on behalf of <see cref="Seat"/>. <see cref="Active"/> lists the seats still playing,
/// in seat order; seats that left are never active again.
/// </summary>
public sealed record GameContext<TState>(TState State, GameMode Mode, int Seat, int Seats, IReadOnlyList<int> Active, IGameRandom Random,
    DateTimeOffset Now = default, bool Disconnected = false);

/// <summary>What a seat (or a spectator when <see cref="Seat"/> is null) is allowed to see. Hide private information here.</summary>
public sealed record GameSight<TState>(TState State, GameMode Mode, int? Seat, int Seats, IReadOnlyList<int> Awaiting, bool Finished);

/// <summary>Rejected action. Conflicts (wrong turn, stale view) map to HTTP 409; invalid actions to 422.</summary>
public sealed class GameRuleException(string message, bool conflict = false) : Exception(message)
{
    public bool Conflict { get; } = conflict;
}

/// <summary>
/// A game hosted by the platform. Implementations are stateless singletons: every call receives the serialized state
/// and returns a new one. The platform owns seats, clocks, presence, draws by agreement, resignation, rematches,
/// matchmaking and ratings; a game only owns its rules. Prefer deriving from <see cref="Game{TState,TAction}"/>.
/// </summary>
public interface IGame
{
    GameInfo Info { get; }

    /// <summary>Initial state for a new match. Must not end the match.</summary>
    GameStep<string> Start(GameStart start);

    /// <summary>An action sent by a seat, active or not; reject with <see cref="GameRuleException"/>.</summary>
    GameStep<string> Act(GameContext<string> context, JsonElement action);

    /// <summary>
    /// The awaited seat ran out of time, or Seat is -1 for a table deadline. Games with departure votes may
    /// keep an overdue player awaited without a running timer.
    /// With a chess clock (<see cref="GameMode.Clock"/>) the seat has no time left for the rest of the match: end the
    /// match or never await it again.
    /// </summary>
    GameStep<string> Timeout(GameContext<string> context);

    GameSchedule? Schedule(string state) => null;

    /// <summary>
    /// <see cref="GameContext{TState}.Seat"/> resigned or abandoned and at least two seats remain active. The game decides
    /// whether play continues. When fewer than two seats remain, the platform ends the match without calling the game.
    /// </summary>
    GameStep<string> Leave(GameContext<string> context);

    /// <summary>Client-facing projection of the state for one seat or spectator.</summary>
    object View(GameSight<string> sight);
}
