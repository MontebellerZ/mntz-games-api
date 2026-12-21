namespace Monteverso.Games.Dixit;

using Context = GameContext<DixitState>;
using Step = GameStep<DixitState>;

public sealed partial class DixitGame
{
    public override GameSchedule Schedule(string state)
    {
        var s = Read(state);
        return new(s.Ballot?.EndsAt ?? s.ColorEndsAt ?? s.Deal?.EndsAt ?? s.Reveal?.EndsAt, s.Late.Keys);
    }

    protected override Step Timeout(Context c)
    {
        var s = c.State;
        if (c.Seat == -1)
        {
            if (s.Ballot is not null) return Resolve(c, expired: true);
            if (s.ColorEndsAt is not null) return FinishColors(c);
            if (s.Reveal is not null)
            {
                NextRound(c);
                return Deal(c, collectMs: 900);
            }
            s.Deal = null;
            return Begin(s, c.Mode, c.Active);
        }
        s.Late.TryAdd(c.Seat, new Delay());
        return Pending(c);
    }

    static Step Discuss(Context c, DixitAction action)
    {
        var s = c.State;
        if (action.Kind == "ballot")
        {
            if (s.Ballot is not { } poll || poll.Target != action.Target || c.Seat == poll.Target ||
                action.Yes is not bool yes || !poll.Votes.TryAdd(c.Seat, yes))
                throw new GameRuleException("Voto indisponível ou já registrado.", true);
            return Resolve(c);
        }

        if (s.Ballot is not null || action.Target is not int target || c.Seat == target ||
            !s.Late.TryGetValue(target, out var delay) || delay.RetryAt > c.Now)
            throw new GameRuleException("Não é possível propor esta eliminação agora.", true);
        if (action.Kind == "warn")
        {
            delay.ConfirmAt[c.Seat] = c.Now.AddSeconds(15);
            return Pending(c);
        }
        if (!delay.ConfirmAt.TryGetValue(c.Seat, out var confirm) || c.Now < confirm)
            throw new GameRuleException("Aguarde os 15 segundos do aviso antes de confirmar.");
        var required = Math.Max(1, (c.Active.Count - 1) / 2 + 1 - delay.Failures);
        s.Ballot = new(target, required, c.Now.AddSeconds(15));
        s.Ballot.Votes.Add(c.Seat, true);
        return Resolve(c);
    }

    static Step Resolve(Context c, bool expired = false)
    {
        var s = c.State;
        var poll = s.Ballot!;
        var passed = poll.Votes.Values.Count(yes => yes) >= poll.Required;
        var eligible = c.Active.Count - (poll.Target.HasValue ? 1 : 0);
        if (!passed && !expired && poll.Votes.Count < eligible) return Pending(c);
        s.Ballot = null;
        if (poll.Target is int target)
        {
            if (passed) return Pending(c) with { AbandonSeat = target };
            var delay = s.Late[target];
            delay.ConfirmAt.Clear();
            delay.RetryAt = c.Now.AddMinutes(1);
            delay.Failures++;
            return Pending(c);
        }
        if (!passed) return SharedVictory(c);
        if (s.ColorEndsAt is { } until) return until > c.Now ? Pending(c) : FinishColors(c);
        return Deal(c);
    }

    static Step SharedVictory(Context c) => new(c.State, [],
        GameEnd.Ranked(Enumerable.Range(0, c.Seats).Select(i => c.Active.Contains(i) ? 1d : 0d).ToArray(),
            "Vitória compartilhada por abandono"));

    protected override Step Leave(Context c)
    {
        var s = c.State;
        if (s.Reveal is not null) NextRound(c);
        else ClearRound(s);
        if (s.ColorEndsAt is not null) s.Colors[c.Seat] = null;
        s.Discard.AddRange(s.Hands[c.Seat]);
        s.Hands[c.Seat].Clear();
        if (c.Mode.RatingCategory is not null || c.Active.Count < 3) return SharedVictory(c);
        if (s.Narrator == c.Seat) s.Narrator = Next(c.Active, c.Seat);
        s.Ballot = new(null, c.Active.Count / 2 + 1, c.Now.AddSeconds(30));
        return Pending(c) with { Timers = new Dictionary<int, TimeSpan>() };
    }
}
