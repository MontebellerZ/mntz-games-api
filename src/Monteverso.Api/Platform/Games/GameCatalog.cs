using System.Security.Cryptography;
using Monteverso.Games;

namespace Monteverso.Platform.Games;

/// <summary>The games registered in the composition root. Rejects inconsistent definitions at startup.</summary>
public sealed class GameCatalog
{
    readonly Dictionary<string, IGame> games = new(StringComparer.Ordinal);

    public GameCatalog(IEnumerable<IGame> registered)
    {
        var problems = new List<string>();
        foreach (var game in registered)
        {
            var info = game.Info;
            problems.AddRange(info.Problems().Select(problem => $"{info.Id}: {problem}"));
            if (!games.TryAdd(info.Id, game)) problems.Add($"{info.Id}: registered twice.");
        }
        if (problems.Count > 0)
            throw new InvalidOperationException("Invalid game definitions:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    public IEnumerable<IGame> All => games.Values.OrderBy(g => g.Info.Name, StringComparer.CurrentCulture);

    public IGame? Get(string id) => games.GetValueOrDefault(id);

    /// <summary>For client input: an unknown game is a bad request.</summary>
    public IGame Find(string id) => Get(id) ?? throw new PlayException(400, "Jogo desconhecido.");

    public (IGame Game, GameMode Mode) Find(string id, string mode)
    {
        var game = Find(id);
        return (game, game.Info.Mode(mode) ?? throw new PlayException(400, $"{game.Info.ModeLabel} desconhecido."));
    }

    /// <summary>For persisted rows: a game or mode that disappeared is a deployment error, not a client error.</summary>
    public (IGame Game, GameMode Mode) Stored(string id, string mode) =>
        Registered(id, mode) ?? throw new InvalidOperationException($"Game mode {id}/{mode} is no longer registered.");

    public (IGame Game, GameMode Mode)? Registered(string id, string mode) =>
        games.GetValueOrDefault(id) is { } game && game.Info.Mode(mode) is { } found ? (game, found) : null;
}

public sealed class SystemGameRandom : IGameRandom
{
    public int Next(int maxExclusive) => RandomNumberGenerator.GetInt32(maxExclusive);
}
