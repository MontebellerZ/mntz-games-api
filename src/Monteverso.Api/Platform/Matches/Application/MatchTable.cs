using System.Text.Json;
using Monteverso.Games;

namespace Monteverso.Platform.Matches.Application;

/// <summary>Limit of the earliest awaited seat: it runs out of time or, when disconnected, is treated as gone.</summary>
public readonly record struct SeatLimit(DateTimeOffset At, int Seat, bool Abandon);

/// <summary>
/// Platform rules of one table, without I/O: clocks of the awaited seats, abandonment, resignation, draws by agreement
/// and the final standing. Every game transition goes through <see cref="Apply"/>, which rejects malformed steps.
/// </summary>
/// <param name="offlineSince">Presence lookup: when the user went offline, or null while connected.</param>
public sealed class MatchTable(Match match, IGame game, GameMode mode, IGameRandom random,
    Func<string, bool, DateTimeOffset?> offlineSince)
{
    readonly MatchSeat[] seats = Ordered(match);
    GameSchedule? scheduleInfo = game.Schedule(match.StateJson);

    public Match Match => match;
    public IGame Game => game;
    public GameMode Mode => mode;
    public IReadOnlyList<MatchSeat> Seats => seats;
    public bool Finished => match.FinishedAt is not null;
    public IReadOnlyList<MatchSeat> Playing => seats.Where(s => s.LeftAt is null).ToArray();
    public IReadOnlyList<int> Awaiting => Finished ? [] : seats.Where(Awaited).Select(s => s.Seat).ToArray();

    static bool Awaited(MatchSeat s) => s.LeftAt is null && s.AwaitedSince is not null;

    static MatchSeat[] Ordered(Match match)
    {
        var ordered = match.Seats.OrderBy(s => s.Seat).ToArray();
        if (ordered.Length < 2 || ordered.Where((s, i) => s.Seat != i).Any())
            throw new InvalidDataException($"Match {match.Id} has inconsistent seats.");
        return ordered;
    }

    static long Ms(TimeSpan span) => (long)span.TotalMilliseconds;

    /// <summary>A new table with the players already in seat order. The deadline is scheduled by the caller.</summary>
    public static Match Create(IGame game, GameMode mode, IReadOnlyList<string> users, IGameRandom random, DateTimeOffset now)
    {
        if (users.Count < mode.MinSeats || users.Count > mode.MaxSeats || users.Distinct().Count() != users.Count)
            throw new InvalidOperationException($"{game.Info.Id}/{mode.Id} cannot seat {users.Count} distinct players.");
        var step = game.Start(new GameStart(mode, users.Count, random, now));
        if (step.End is not null) throw new InvalidOperationException($"{game.Info.Id} ended the match on start.");
        var match = new Match
        {
            Game = game.Info.Id, Mode = mode.Id, Category = mode.RatingCategory, StateJson = step.State,
            CreatedAt = now, TurnStartedAt = now,
            Seats = users.Select((user, seat) => new MatchSeat
            {
                Seat = seat, UserId = user, ClockMs = mode.Clock is { } clock ? Ms(clock.Initial) : null
            }).ToList()
        };
        var table = new MatchTable(match, game, mode, random, (_, _) => null);
        table.Validate(step, table.scheduleInfo, now);
        table.SetTimers(step);
        // The first timed turn starts after a short grace, so a slow connection does not lose time loading the table.
        if (step.Awaiting.Any(seat => table.seats[seat].ClockMs is not null)) match.TurnStartedAt = now + game.Info.FirstTurnGrace;
        foreach (var seat in step.Awaiting) table.seats[seat].AwaitedSince = match.TurnStartedAt;
        return match;
    }

    GameContext<string> Context(int seat, DateTimeOffset now, bool disconnected = false) =>
        new(match.StateJson, mode, seat, seats.Length, Playing.Select(s => s.Seat).ToArray(), random, now, disconnected);

    void Validate(GameStep<string> step, GameSchedule? schedule, DateTimeOffset now)
    {
        string? problem = null;
        var playing = Playing.Select(s => s.Seat).ToHashSet();
        if (step.State is null) problem = "no state";
        else if (step.Awaiting is null || step.Awaiting.Distinct().Count() != step.Awaiting.Count || !step.Awaiting.All(playing.Contains))
            problem = "awaiting must list distinct seats that are still playing";
        else if (step.End is null && step.Awaiting.Count == 0 && !(schedule?.Deadline > now))
            problem = "a running match must await a seat or a future table deadline";
        else if (step.Timers?.Any(t => t.Key < 0 || t.Key >= seats.Length || t.Value <= TimeSpan.Zero) == true)
            problem = "timers must be positive and target existing seats";
        else if (step.End is { } end)
        {
            if (end.Seats is null || end.Seats.Count != seats.Length || end.Seats.Any(r => r is null || r.Place < 1 || r.Place > seats.Length))
                problem = "the result needs one place per seat";
            else if (!end.Seats.Any(r => r.Place == 1) || end.Seats.Any(r => r.Outcome == GameOutcome.Win && r.Place != 1))
                problem = "only the first place can win";
            else if (string.IsNullOrWhiteSpace(end.Reason) || end.Reason.Length > 100) problem = "the reason needs 1 to 100 characters";
        }
        if (problem is not null) throw new InvalidOperationException($"{game.Info.Id} returned an invalid step: {problem}.");
    }

    void SetTimers(GameStep<string> step)
    {
        foreach (var (seat, time) in step.Timers ?? new Dictionary<int, TimeSpan>()) seats[seat].ClockMs = Ms(time);
    }

    /// <summary>Charges every awaited clock up to <paramref name="at"/>.</summary>
    void Debit(DateTimeOffset at)
    {
        if (at <= match.TurnStartedAt) return;
        var elapsed = Ms(at - match.TurnStartedAt);
        foreach (var s in seats.Where(s => Awaited(s) && s.ClockMs is not null)) s.ClockMs = Math.Max(0, s.ClockMs!.Value - elapsed);
        match.TurnStartedAt = at;
    }

    /// <param name="actor">Seat whose action produced the step; null for timeouts and departures.</param>
    void Apply(GameStep<string> step, int? actor, DateTimeOffset now)
    {
        if (step.AbandonSeat is int removed)
        {
            if (!game.Info.VoteOnAbandonment || !Playing.Any(s => s.Seat == removed))
                throw new InvalidOperationException("Invalid departure vote.");
            match.StateJson = step.State;
            Leave(seats[removed], true, now);
            return;
        }
        var nextSchedule = game.Schedule(step.State);
        Validate(step, nextSchedule, now);
        // The turn now starts at now, unless the opening grace is still running: an early action of one seat must not
        // cut it short for the others.
        Debit(now);
        var turnStart = match.TurnStartedAt;
        var awaiting = step.End is null ? step.Awaiting : [];
        // The increment rewards finishing one's own turn, not each partial action within it.
        if (actor is int a && Awaited(seats[a]) && (step.TurnEnded ?? !awaiting.Contains(a)) && mode.Clock is { } clock
            && seats[a].ClockMs is long ms)
            seats[a].ClockMs = ms + Ms(clock.Increment);
        foreach (var s in seats)
        {
            if (game.Info.VoteOnAbandonment && (step.Timers is not null || !awaiting.Contains(s.Seat)))
            {
                s.ClockMs = null;
                s.AwaitedSince = null;
            }
            if (!awaiting.Contains(s.Seat)) s.AwaitedSince = null;
            // A seat that keeps waiting without acting keeps its abandonment count; acting restarts it.
            else if (s.AwaitedSince is null || s.Seat == actor) s.AwaitedSince = turnStart;
        }
        SetTimers(step);
        match.StateJson = step.State;
        scheduleInfo = nextSchedule;
        if (step.End is { } end) Finish(end, now);
    }

    /// <summary>Remaining time shown to clients.</summary>
    public long? Balance(MatchSeat seat, DateTimeOffset now) =>
        Finished || !Awaited(seat) || seat.ClockMs is not long ms ? seat.ClockMs
            : Math.Max(0, ms - Math.Max(0, Ms(now - match.TurnStartedAt)));

    SeatLimit? LimitOf(MatchSeat seat, bool schedule)
    {
        if (!Awaited(seat) || scheduleInfo?.Overdue.Contains(seat.Seat) == true) return null;
        DateTimeOffset? clockAt = seat.ClockMs is long ms ? match.TurnStartedAt.AddMilliseconds(ms) : null;
        if (offlineSince(seat.UserId, schedule) is not { } since)
            return clockAt is { } c ? new(c, seat.Seat, false) : null;
        var abandonAt = (since > seat.AwaitedSince!.Value ? since : seat.AwaitedSince.Value) + game.Info.ReconnectWindow;
        return clockAt is not { } at || abandonAt < at ? new(abandonAt, seat.Seat, true) : new(at, seat.Seat, false);
    }

    /// <summary>The earliest limit among the awaited seats; on a tie, the lowest seat.</summary>
    public SeatLimit? Limit(bool schedule = false)
    {
        if (Finished) return null;
        SeatLimit? earliest = scheduleInfo?.Deadline is { } deadline ? new(deadline, -1, false) : null;
        foreach (var seat in seats)
            if (LimitOf(seat, schedule) is { } limit && (earliest is null || limit.At < earliest.Value.At)) earliest = limit;
        return earliest;
    }

    /// <summary>Milliseconds until a disconnected awaited seat is treated as gone; null when it is connected.</summary>
    public long? AbandonMs(MatchSeat seat, DateTimeOffset now) =>
        !Finished && LimitOf(seat, false) is { Abandon: true } limit ? Math.Max(0, Ms(limit.At - now)) : null;

    public void Schedule()
    {
        var limit = Limit(schedule: true);
        (match.Deadline, match.DeadlineSeat) = (limit?.At, limit?.Seat);
    }

    /// <returns>True when time or abandonment changed the match up to <paramref name="now"/>.</returns>
    public bool Settle(DateTimeOffset now)
    {
        var changed = false;
        for (var round = 0; !Finished; round++)
        {
            if (round > 4 * seats.Length + 8) throw new InvalidOperationException($"{game.Info.Id} keeps timing out without progress.");
            var limit = Limit(schedule: true);
            // A late reconnection must not cancel an abandonment the deadline worker has not processed yet.
            if (round == 0 && match.Deadline is { } pending && pending <= now && (limit is null || limit.Value.At > pending)
                && match.DeadlineSeat is int gone && gone >= 0 && gone < seats.Length && Awaited(seats[gone]))
                limit = new SeatLimit(pending, gone, true);
            if (limit is not { } due || due.At > now) break;
            if (due.Abandon && !game.Info.VoteOnAbandonment) Leave(seats[due.Seat], abandoned: true, due.At);
            else Timeout(due.Seat, due.At, due.Abandon);
            changed = true;
        }
        return changed;
    }

    void Timeout(int seat, DateTimeOffset at, bool disconnected)
    {
        Debit(at);
        if (disconnected) seats[seat].ClockMs = null;
        Apply(game.Timeout(Context(seat, at, disconnected)), null, at);
        if (seat >= 0 && !game.Info.VoteOnAbandonment && !Finished && Awaited(seats[seat]) && seats[seat].ClockMs <= 0)
            throw new InvalidOperationException($"{game.Info.Id} kept awaiting seat {seat} after its time ran out.");
    }

    /// <exception cref="PlayException">The game rejected the action.</exception>
    public void Act(MatchSeat seat, JsonElement action, DateTimeOffset now)
    {
        GameStep<string> step;
        try
        {
            step = game.Act(Context(seat.Seat, now), action);
        }
        catch (GameRuleException ex)
        {
            throw new PlayException(ex.Conflict ? 409 : 422, ex.Message);
        }
        Apply(step, seat.Seat, now);
        foreach (var s in seats)
        {
            if (s != seat && !game.Info.VoteOnAbandonment) s.DrawOffered = false;
            s.DrawDeclined = false;
        }
    }

    /// <summary>Resignation or abandonment. With fewer than two seats left the match ends; otherwise the game decides.</summary>
    public void Leave(MatchSeat seat, bool abandoned, DateTimeOffset at)
    {
        Debit(at);
        seat.LeftAt = at;
        seat.Abandoned = game.Info.VoteOnAbandonment ? !seats.Any(s => s.Abandoned) : abandoned;
        seat.AwaitedSince = null;
        foreach (var s in seats) s.DrawOffered = s.DrawDeclined = false;
        var playing = Playing;
        if (playing.Count == 0) throw new InvalidOperationException($"Match {match.Id} had no one left playing.");
        if (playing.Count == 1)
        {
            var results = seats.Select(s => s.LeftAt is null ? new SeatResult(1, GameOutcome.Win) : new SeatResult(2, GameOutcome.Loss));
            Finish(new GameEnd(results.ToArray(), abandoned ? "Abandono por desconexão" : "Desistência"), at);
            return;
        }
        Apply(game.Leave(Context(seat.Seat, at)), null, at);
    }

    /// <summary>Seats that left share the last place. The others keep the game's order, re-ranked among themselves.</summary>
    public void Finish(GameEnd end, DateTimeOffset at)
    {
        Debit(at);
        var playing = Playing;
        foreach (var s in seats)
        {
            var result = end.Seats[s.Seat];
            (s.Place, s.Outcome) = s.LeftAt is not null ? (playing.Count + 1, GameOutcome.Loss)
                : (1 + playing.Count(o => end.Seats[o.Seat].Place < result.Place), result.Outcome);
            if (game.Info.VoteOnAbandonment && s.LeftAt is not null && !s.Abandoned)
                (s.Place, s.Outcome) = (null, GameOutcome.Draw);
            s.AwaitedSince = null;
            s.DrawOffered = s.DrawDeclined = false;
        }
        if (seats.Length == 2 && (seats[0].Place == seats[1].Place
                ? seats.Any(s => s.Outcome != GameOutcome.Draw)
                : seats.Any(s => s.Outcome != (s.Place == 1 ? GameOutcome.Win : GameOutcome.Loss))))
            throw new InvalidOperationException($"{game.Info.Id} returned a duel result whose outcome disagrees with the places.");
        match.FinishedAt = at;
        match.Reason = end.Reason;
        (match.Deadline, match.DeadlineSeat) = (null, null);
    }

    public void OfferDraw(MatchSeat seat, DateTimeOffset now)
    {
        if (!game.Info.AgreedDraws) throw new PlayException(409, "Este jogo não permite empate por acordo.");
        if (seat.DrawOffered) throw new PlayException(409, "Você já ofereceu empate.");
        var others = Playing.Where(s => s != seat).ToArray();
        if (others.All(o => o.DrawOffered))
        {
            if (game.Info.VoteOnAbandonment) match.Category = null;
            Finish(GameEnd.Draw(seats.Length, game.Info.VoteOnAbandonment ? "Desistência coletiva" : "Empate por acordo"), now);
            return;
        }
        if (others.Any(o => o.DrawDeclined))
            throw new PlayException(409, (others.Length == 1 ? "Seu adversário" : "Um adversário")
                + " recusou o empate. Proponha de novo depois do próximo lance.");
        seat.DrawOffered = true;
        seat.DrawDeclined = false;
    }

    public void DeclineDraw(MatchSeat seat)
    {
        if (!Playing.Any(s => s != seat && s.DrawOffered)) throw new PlayException(409, "Não há proposta de empate para recusar.");
        foreach (var s in seats) s.DrawOffered = false;
        seat.DrawDeclined = true;
    }
}
