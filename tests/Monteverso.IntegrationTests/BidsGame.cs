using Monteverso.Games;

namespace Monteverso.Integration;

/// <summary>
/// Test game that exercises what Damas never does: more than two seats, simultaneous actions, a secret per seat,
/// randomness, phase timers, play that continues after someone leaves and ranked results with ties. Each round,
/// every active seat bids 1 to 3 points in secret; once all have bid, the bids are added to the scores. After
/// <see cref="Rounds"/> rounds the seats are ranked by score. A seat that runs out of time bids 0.
/// </summary>
sealed class BidsGame : Game<BidsGame.Table, BidsGame.Bid>
{
    public const string GameId = "lances", Timed = "rapido", Clocked = "relogio", Casual = "livre", Category = "Geral";
    public const int Rounds = 2;
    /// <summary>A bid the game answers with a malformed step, to check that the platform refuses it.</summary>
    public const int Broken = 7;
    public static readonly TimeSpan Phase = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan Reconnect = TimeSpan.FromSeconds(45);

    /// <param name="Secrets">Dealt from the platform's random source; only the owner sees theirs before the end.</param>
    /// <param name="Bids">Bids of the current round (of the last one once finished); null while not placed.</param>
    public sealed record Table(int Round, int[] Secrets, int?[] Bids, int[] Scores);

    public sealed record Bid(int Points);

    public override GameInfo Info { get; } = new(GameId, "Lances", "Variante",
    [
        new(Timed, "Rápido", Category, null, 3, 5, 3),
        new(Clocked, "Relógio", Category, new TimeControl(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(5)), 2, 4, 2),
        new(Casual, "Livre", null, null, 2, 4, 2)
    ], [Category]) { ReconnectWindow = Reconnect };

    static GameStep<Table> Round(Table table, GameMode mode, IReadOnlyList<int> active) => new(table, active)
    {
        Timers = mode.Id == Timed ? active.ToDictionary(seat => seat, _ => Phase) : null
    };

    protected override GameStep<Table> Start(GameStart start) => Round(new Table(0,
        [.. Enumerable.Range(0, start.Seats).Select(seat => seat * 1000 + start.Random.Next(1000))],
        new int?[start.Seats], new int[start.Seats]), start.Mode, [.. Enumerable.Range(0, start.Seats)]);

    protected override GameStep<Table> Act(GameContext<Table> context, Bid action)
    {
        if (context.State.Bids[context.Seat] is not null) throw new GameRuleException("Você já deu seu lance.", conflict: true);
        if (action.Points == Broken) return new(context.State, [context.Seats]);
        if (action.Points is < 1 or > 3) throw new GameRuleException("O lance deve ser de 1 a 3 pontos.");
        return Resolve(context, action.Points);
    }

    /// <summary>
    /// Phase timers bid 0 for the seat. A chess clock has no time left for the rest of the match, so the seat ends it in
    /// last place and the others keep their score order.
    /// </summary>
    protected override GameStep<Table> Timeout(GameContext<Table> context)
    {
        if (context.Mode.Clock is null) return Resolve(context, 0);
        double[] order = [.. context.State.Scores.Select((score, seat) => seat == context.Seat ? -1d : score)];
        return new(context.State, [], GameEnd.Ranked(order, "Tempo esgotado"));
    }

    protected override GameStep<Table> Leave(GameContext<Table> context) => Resolve(context, null);

    /// <summary>Records the seat's bid and, once every active seat has bid, scores the round.</summary>
    static GameStep<Table> Resolve(GameContext<Table> context, int? bid)
    {
        var table = context.State;
        int?[] bids = [.. table.Bids];
        if (bid is not null) bids[context.Seat] = bid;
        var pending = context.Active.Where(seat => bids[seat] is null).ToArray();
        if (pending.Length > 0) return new(table with { Bids = bids }, pending);

        int[] scores = [.. table.Scores.Select((score, seat) => score + (bids[seat] ?? 0))];
        var round = table.Round + 1;
        if (round == Rounds)
            return new(table with { Round = round, Bids = bids, Scores = scores }, [],
                GameEnd.Ranked([.. scores.Select(score => (double)score)], "Fim das rodadas"));
        // The last bid completes its seat's turn even though the next round awaits that seat again.
        return Round(new Table(round, table.Secrets, new int?[bids.Length], scores), context.Mode, context.Active) with { TurnEnded = true };
    }

    protected override object View(GameSight<Table> sight)
    {
        var table = sight.State;
        bool Open(int seat) => sight.Finished || seat == sight.Seat;
        return new
        {
            table.Round,
            Secrets = table.Secrets.Select((secret, seat) => Open(seat) ? secret : (int?)null),
            Bids = table.Bids.Select((bid, seat) => Open(seat) ? bid : null),
            Placed = table.Bids.Select(bid => bid is not null),
            table.Scores
        };
    }
}

/// <summary>Always draws the highest value: seats keep their lobby order and every deal is predictable.</summary>
sealed class HighestRandom : IGameRandom
{
    public int Next(int maxExclusive) => maxExclusive - 1;
}
