using System.Text.Json;

namespace Monteverso.Games;

/// <summary>
/// Typed base for games. The state is persisted as JSON with default (PascalCase) names, so renaming a state member
/// requires a data migration. Actions come from clients in camelCase; a malformed action is rejected with HTTP 422.
/// </summary>
public abstract class Game<TState, TAction> : IGame where TState : class where TAction : class
{
    static readonly JsonSerializerOptions StateJson = new();
    static readonly JsonSerializerOptions ActionJson = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public abstract GameInfo Info { get; }

    protected abstract GameStep<TState> Start(GameStart start);
    protected abstract GameStep<TState> Act(GameContext<TState> context, TAction action);
    protected abstract GameStep<TState> Timeout(GameContext<TState> context);
    protected abstract object View(GameSight<TState> sight);

    /// <summary>Only reached by modes with more than two seats.</summary>
    protected virtual GameStep<TState> Leave(GameContext<TState> context) =>
        throw new NotSupportedException($"{Info.Id} does not continue after a seat leaves.");

    GameStep<string> IGame.Start(GameStart start) => Encode(Start(start));
    GameStep<string> IGame.Act(GameContext<string> context, JsonElement action) => Encode(Act(Decode(context), Parse(action)));
    GameStep<string> IGame.Timeout(GameContext<string> context) => Encode(Timeout(Decode(context)));
    public virtual GameSchedule? Schedule(string state) => null;
    GameStep<string> IGame.Leave(GameContext<string> context) => Encode(Leave(Decode(context)));
    object IGame.View(GameSight<string> sight) =>
        View(new GameSight<TState>(Read(sight.State), sight.Mode, sight.Seat, sight.Seats, sight.Awaiting, sight.Finished));

    protected static TState Read(string state) => JsonSerializer.Deserialize<TState>(state, StateJson)
        ?? throw new InvalidDataException($"Empty {typeof(TState).Name}.");

    static GameContext<TState> Decode(GameContext<string> c) => new(Read(c.State), c.Mode, c.Seat, c.Seats, c.Active, c.Random, c.Now, c.Disconnected);

    static GameStep<string> Encode(GameStep<TState> step) =>
        new(JsonSerializer.Serialize(step.State, StateJson), step.Awaiting, step.End)
        { Timers = step.Timers, TurnEnded = step.TurnEnded, AbandonSeat = step.AbandonSeat };

    static TAction Parse(JsonElement action)
    {
        try
        {
            return action.Deserialize<TAction>(ActionJson) ?? throw new GameRuleException("Jogada inválida.");
        }
        catch (JsonException)
        {
            throw new GameRuleException("Jogada inválida.");
        }
    }
}
