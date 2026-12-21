namespace Monteverso.Games.Dixit;

using Context = GameContext<DixitState>;
using Step = GameStep<DixitState>;

public sealed partial class DixitGame : Game<DixitState, DixitAction>
{
    const int ColorCount = 10;

    public override GameInfo Info { get; } = new("dixit", "Dixit", "Modo", Modes().ToArray(), ["Geral"])
    {
        AgreedDraws = true, VoteOnAbandonment = true
    };

    static IEnumerable<GameMode> Modes()
    {
        foreach (var ranked in new[] { false, true })
        foreach (var timed in new[] { false, true })
        foreach (var target in new[] { 30, 20, 45, 60, 100 })
        {
            var id = (ranked ? "ranqueada" : "casual") + (timed ? "-tempo" : "");
            var name = (ranked ? "Ranqueada" : "Casual") + (timed ? " com relógio" : " sem relógio");
            yield return new GameMode(target == 30 ? id : $"{id}-{target}", $"{name} · {target} pts",
                ranked ? "Geral" : null, null, 3, 8, 4)
            {
                BaseModeId = target == 30 ? null : id, TargetScore = target,
                PhaseClock = timed ? "90 s para narrar · 60 s para escolher · 45 s para votar" : null
            };
        }
    }

    static void Shuffle<T>(List<T> cards, IGameRandom random)
    {
        for (var i = cards.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (cards[i], cards[j]) = (cards[j], cards[i]);
        }
    }

    protected override Step Start(GameStart start)
    {
        var seats = Enumerable.Range(0, start.Seats).ToArray();
        var s = new DixitState
        {
            Narrator = start.Random.Next(start.Seats), BoardSeed = start.Random.Next(int.MaxValue),
            Colors = new int?[start.Seats], ColorEndsAt = start.Now.AddSeconds(30),
            Deck = Enumerable.Range(1, 84).ToList(), Hands = seats.Select(_ => new List<int>()).ToArray(),
            Scores = new int[start.Seats], Votes = new int?[start.Seats]
        };
        Shuffle(s.Deck, start.Random);
        return new(s, seats);
    }

    static Step FinishColors(Context c)
    {
        var s = c.State;
        var free = Enumerable.Range(0, ColorCount).Where(i => !s.Colors.Contains(i)).ToList();
        foreach (var seat in c.Active.Where(i => s.Colors[i] is null))
        {
            var index = c.Random.Next(free.Count);
            s.Colors[seat] = free[index];
            free.RemoveAt(index);
        }
        s.ColorEndsAt = null;
        return Deal(c);
    }

    static Step Deal(Context c, int collectMs = 0)
    {
        var s = c.State;
        var size = c.Active.Count == 3 ? 7 : 6;
        var around = c.Active.OrderBy(i => i < s.Narrator).ToArray();
        var order = new List<int>();
        int? shuffleAfter = null;
        var recycled = 0;
        while (around.Any(i => s.Hands[i].Count < size))
        {
            foreach (var seat in around)
            {
                if (s.Hands[seat].Count == size) continue;
                if (s.Deck.Count == 0)
                {
                    shuffleAfter = order.Count;
                    recycled = s.Discard.Count;
                    s.Deck.AddRange(s.Discard);
                    s.Discard.Clear();
                    Shuffle(s.Deck, c.Random);
                }
                order.Add(seat);
                s.Hands[seat].Add(s.Deck[^1]);
                s.Deck.RemoveAt(s.Deck.Count - 1);
            }
        }
        if (order.Count == 0) return Begin(s, c.Mode, c.Active);
        s.Deal = new(c.Now, [.. order], collectMs, shuffleAfter, recycled);
        return new(s, []);
    }

    static int[] Awaiting(DixitState s, IReadOnlyList<int> active)
    {
        if (s.Ballot is { Target: null } poll) return active.Where(i => !poll.Votes.ContainsKey(i)).ToArray();
        if (s.ColorEndsAt is not null) return active.ToArray();
        if (s.Deal is not null || s.Reveal is not null) return [];
        if (s.Clue is null) return [s.Narrator!.Value];
        return active.Where(i => i != s.Narrator && (s.Voting ? s.Votes[i] is null : !s.Cards.Any(c => c.Owner == i))).ToArray();
    }

    static Step Begin(DixitState s, GameMode mode, IReadOnlyList<int> active)
    {
        s.Late.Clear();
        s.Ballot = null;
        var waiting = Awaiting(s, active);
        var seconds = s.Voting ? 45 : s.Clue is null ? 90 : 60;
        return new(s, waiting)
        {
            Timers = mode.PhaseClock is null ? new Dictionary<int, TimeSpan>() :
                waiting.ToDictionary(i => i, _ => TimeSpan.FromSeconds(seconds))
        };
    }

    static Step Pending(Context c) => new(c.State, Awaiting(c.State, c.Active));

    protected override Step Act(Context c, DixitAction action)
    {
        var s = c.State;
        if (!c.Active.Contains(c.Seat)) throw new GameRuleException("Você não participa mais desta partida.", true);
        if (action.Kind is "warn" or "open" or "ballot") return Discuss(c, action);
        if (s.Ballot is { Target: null } || !Awaiting(s, c.Active).Contains(c.Seat))
            throw new GameRuleException("Aguarde a sua vez.", true);
        // The narrator's submission stays fixed across simultaneous plays, but not if a departure restarts the round.
        if (action.ClueAt is { } at && s.Plays.FirstOrDefault()?.At != at)
            throw new GameRuleException("A pista mudou. Atualize a mesa.", true);

        if (s.ColorEndsAt is { } until)
        {
            if (action.Kind != "color" || c.Now >= until) throw new GameRuleException("Fase incorreta.", true);
            if (action.Color is not int color || color < 0 || color >= ColorCount)
                throw new GameRuleException("Escolha uma cor disponível.");
            if (s.Colors[c.Seat] != color && s.Colors.Contains(color))
                throw new GameRuleException("Outra pessoa já escolheu essa cor.", true);
            s.Colors[c.Seat] = color;
            return Pending(c);
        }
        if (s.Voting)
        {
            if (action.Kind != "vote" || action.Card is not int card || !s.Cards.Any(x => x.Card == card && x.Owner != c.Seat))
                throw new GameRuleException("Vote em uma carta da mesa que não seja sua.");
            s.Votes[c.Seat] = card;
        }
        else
        {
            var narrating = s.Clue is null;
            if (action.Kind != (narrating ? "clue" : "play")) throw new GameRuleException("Fase incorreta.", true);
            var count = !narrating && c.Active.Count == 3 ? 2 : 1;
            if (action.Cards is not { } cards || cards.Length != count || cards.Distinct().Count() != count ||
                !cards.All(s.Hands[c.Seat].Contains)) throw new GameRuleException($"Escolha {count} carta(s) diferentes da sua mão.");
            if (narrating)
            {
                if (action.Clue?.Trim() is not { Length: > 0 and <= 200 } clue || clue.Any(char.IsControl))
                    throw new GameRuleException("Escreva uma pista de até 200 caracteres.");
                s.Clue = clue;
            }
            foreach (var card in cards)
            {
                s.Hands[c.Seat].Remove(card);
                s.Cards.Add(new(card, c.Seat));
            }
            s.Plays.Add(new(c.Seat, cards.Length, c.Now));
            if (narrating) return Begin(s, c.Mode, c.Active);
        }
        s.Late.Remove(c.Seat);
        if (s.Ballot?.Target == c.Seat) s.Ballot = null;
        if (Awaiting(s, c.Active).Length > 0) return Pending(c);
        if (s.Voting) return Score(c);
        Shuffle(s.Cards, c.Random);
        s.Voting = true;
        return Begin(s, c.Mode, c.Active);
    }

    static int Next(IReadOnlyList<int> active, int seat) => active.FirstOrDefault(i => i > seat, active[0]);

    static void ClearRound(DixitState s)
    {
        s.Discard.AddRange(s.Cards.Select(x => x.Card));
        s.Cards.Clear();
        s.Plays.Clear();
        s.Deal = null;
        s.Reveal = null;
        Array.Clear(s.Votes);
        s.Clue = null;
        s.Voting = false;
        s.Ballot = null;
        s.Late.Clear();
    }

    static void NextRound(Context c)
    {
        var s = c.State;
        ClearRound(s);
        s.Round++;
        s.Narrator = Next(c.Active, s.Narrator!.Value);
    }

    static Step Score(Context c)
    {
        var s = c.State;
        var narrator = s.Narrator!.Value;
        var answer = s.Cards.Single(x => x.Owner == narrator).Card;
        var hits = s.Votes.Count(card => card == answer);
        var gains = new int[c.Seats];
        var bonuses = new int[c.Seats];
        foreach (var i in c.Active)
        {
            if (hits == 0 || hits == c.Active.Count - 1) gains[i] = i == narrator ? 0 : 2;
            else if (i == narrator || s.Votes[i] == answer) gains[i] = c.Active.Count == 3 ? 4 : 3;
            if (i != narrator)
                bonuses[i] = s.Cards.Where(x => x.Owner == i).Sum(x => s.Votes.Count(v => v == x.Card));
            gains[i] += bonuses[i];
            s.Scores[i] += gains[i];
        }
        s.Previous = new(s.Round, narrator, s.Clue!, [.. s.Cards], [.. s.Votes], gains, bonuses);
        s.History.Add(s.Previous);
        s.Reveal = new(c.Now, c.Active.Where(i => i != narrator).ToArray());
        var target = c.Mode.TargetScore!.Value;
        if (c.Active.All(i => s.Scores[i] < target)) return new(s, []);

        // Keep the real totals in the history, but everyone over the finish line shares first place.
        var ranking = s.Scores.Select((score, i) => c.Active.Contains(i) ? (double)Math.Min(score, target) : -1).ToArray();
        return new(s, [], GameEnd.Ranked(ranking, $"Meta de {target} pontos atingida"));
    }

    protected override object View(GameSight<DixitState> sight)
    {
        var s = sight.State;
        var me = sight.Seat;
        var live = !sight.Finished && me.HasValue;
        var ballot = live ? s.Ballot : null;
        return new
        {
            s.Round, s.Narrator, s.Clue, s.Scores, s.Previous, s.History, sight.Mode.TargetScore,
            s.BoardSeed, s.Colors, s.ColorEndsAt, s.Deal, s.Reveal, s.Plays,
            HandCounts = s.Hands.Select(hand => hand.Count).ToArray(), DeckCount = s.Deck.Count, DiscardCount = s.Discard.Count,
            Phase = sight.Finished ? "end" : ballot is { Target: null } ? "continue" :
                s.ColorEndsAt is not null ? "colors" : s.Deal is not null ? "deal" : s.Reveal is not null ? "reveal" :
                s.Voting ? "vote" : s.Clue is null ? "clue" : "play",
            Hand = live ? s.Hands[me!.Value] : [],
            Own = live ? s.Cards.Where(x => x.Owner == me).Select(x => x.Card).ToArray() : [],
            Table = s.Voting && (live || s.Reveal is not null) ? s.Cards.Select(x => x.Card).ToArray() : [],
            Vote = live ? s.Votes[me!.Value] : null,
            Submitted = s.Cards.Count,
            Late = s.Late.Where(_ => live).Select(pair => new
            {
                Target = pair.Key, pair.Value.RetryAt,
                ConfirmAt = pair.Value.ConfirmAt.TryGetValue(me!.Value, out var at) ? (DateTimeOffset?)at : null
            }).ToArray(),
            Ballot = ballot is null ? null : new
            {
                ballot.Target, ballot.Required, ballot.EndsAt,
                Voted = ballot.Votes.ContainsKey(me!.Value), Count = ballot.Votes.Count
            }
        };
    }
}
