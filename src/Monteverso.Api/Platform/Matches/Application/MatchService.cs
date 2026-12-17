using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Monteverso.Games.Checkers;
using Monteverso.Games.Checkers.Domain;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Ratings;
using Monteverso.Platform.Realtime;

namespace Monteverso.Platform.Matches.Application;

public sealed record MoveCommand(int[] Path, int Version);
public sealed record MoveRecord(int[] Path, bool Capture);
public sealed record MatchScore(double White, double Black);
public sealed record MatchView(Guid Id, string Rhythm, string WhiteId, string WhiteName, string? WhiteAvatarUrl,
    string BlackId, string BlackName, string? BlackAvatarUrl, string? Side, bool WhiteToMove,
    string Board, IReadOnlyList<int[]> LegalMoves, long WhiteMs, long BlackMs, DateTimeOffset ServerNow, int Version,
    string? Result, string? Reason, string? DrawOfferedBy, IReadOnlyList<MoveRecord> Moves, MatchScore? Score,
    long GraceMs, bool WhiteOnline, bool BlackOnline, long? AbandonMs, string? DrawDeclinedBy,
    string? RematchBy, Guid? RematchId, bool RematchDeclined, bool CanRematch, RatingResultResponse? Rating);

public sealed class MatchService(AppDbContext db, TimeProvider clock, MatchNotifier notifier, PresenceTracker presence, CheckersRatings ratings)
{
    delegate Task Command(Match m, string side, CheckersState state, DateTimeOffset now);

    static Command Sync(Action<Match, string, CheckersState, DateTimeOffset> command) =>
        (m, side, state, now) => { command(m, side, state, now); return Task.CompletedTask; };

    internal Match New(string player, string opponent, Rhythm rhythm, DateTimeOffset now)
    {
        var playerIsWhite = RandomNumberGenerator.GetInt32(2) == 0;
        return Create(playerIsWhite ? player : opponent, playerIsWhite ? opponent : player, rhythm, now);
    }

    // The first clock starts after a short grace, so a slow connection does not lose time loading the table.
    Match Create(string white, string black, Rhythm rhythm, DateTimeOffset now)
    {
        var state = CheckersEngine.Initial();
        var ms = rhythm.Minutes * 60_000L;
        var start = rhythm.HasClock ? now + MatchRules.FirstMoveGrace : now;
        var match = new Match
        {
            Rhythm = rhythm.Id, WhiteId = white, BlackId = black, StateJson = JsonSerializer.Serialize(state),
            WhiteToMove = state.WhiteToMove, WhiteMs = ms, BlackMs = ms, TurnStartedAt = start
        };
        match.Deadline = Limit(match, schedule: true).At;
        return match;
    }

    static (long White, long Black) Balances(Match m, DateTimeOffset now)
    {
        if (!Rhythm.Find(m.Rhythm).HasClock) return (m.WhiteMs, m.BlackMs);
        var elapsed = m.Result is null ? Math.Max(0, (long)(now - m.TurnStartedAt).TotalMilliseconds) : 0;
        return (Math.Max(0, m.WhiteMs - (m.WhiteToMove ? elapsed : 0)), Math.Max(0, m.BlackMs - (m.WhiteToMove ? 0 : elapsed)));
    }

    static long Milliseconds(TimeSpan span) => Math.Max(0, (long)span.TotalMilliseconds);

    static void Finish(Match m, string result, string reason, DateTimeOffset now)
    {
        (m.WhiteMs, m.BlackMs) = Balances(m, now);
        m.Result = result;
        m.Reason = reason;
        m.Deadline = null;
        m.FinishedAt = now;
        m.DrawOfferedBy = null;
        m.DrawDeclinedBy = null;
    }

    // The mover loses at the earlier of the clock running out or a disconnection lasting longer than the abandonment wait.
    (DateTimeOffset? At, bool Abandon) Limit(Match m, bool schedule = false)
    {
        var clockAt = Rhythm.Find(m.Rhythm).HasClock
            ? m.TurnStartedAt.AddMilliseconds(m.WhiteToMove ? m.WhiteMs : m.BlackMs)
            : (DateTimeOffset?)null;
        if (presence.OfflineSince(m.WhiteToMove ? m.WhiteId : m.BlackId, schedule) is not { } since) return (clockAt, false);
        var abandonAt = (since > m.TurnStartedAt ? since : m.TurnStartedAt) + MatchRules.AbandonAfter;
        return clockAt is null || abandonAt < clockAt ? (abandonAt, true) : (clockAt, false);
    }

    /// <returns>Verdadeiro quando a partida terminou agora por tempo ou abandono.</returns>
    async Task<bool> Settle(Match m, DateTimeOffset now, CancellationToken ct)
    {
        if (m.Result is not null) return false;
        var (at, abandon) = Limit(m, schedule: true);
        // A late reconnect must not cancel a persisted abandonment before the deadline worker runs.
        if (m.Deadline is { } pending && pending <= now && (at is null || pending < at))
            (at, abandon) = (pending, true);
        m.Deadline = at;
        if (at is null || at > now) return false;
        Finish(m, m.WhiteToMove ? "black" : "white", abandon ? "Abandono por desconexão" : "Tempo esgotado", at.Value);
        await ratings.Record(m, abandon, ct);
        return true;
    }

    // A deadline that only moved (presence changed) is saved without a new version, so pending moves stay valid.
    async Task<(bool Ended, string White, string Black)> Reconcile(Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DbLock.Acquire(db, $"match:{id}", ct);
        var m = await db.Matches.SingleAsync(match => match.Id == id, ct);
        var deadline = m.Deadline;
        var ended = await Settle(m, clock.GetUtcNow(), ct);
        if (ended) m.Version++;
        if (ended || m.Deadline != deadline)
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        return (ended, m.WhiteId, m.BlackId);
    }

    public async Task SettleDeadline(Guid id, CancellationToken ct)
    {
        var (ended, white, black) = await Reconcile(id, ct);
        if (ended) await notifier.Changed(white, black);
    }

    // The hub link of a player opened or closed: the active clock may switch between time and abandonment, and
    // recent tables must refresh the seat indicator (a rematch depends on the opponent still being there).
    public async Task PresenceChanged(string user, CancellationToken ct)
    {
        var recent = clock.GetUtcNow() - MatchRules.RematchWindow;
        var matches = await db.Matches.AsNoTracking()
            .Where(m => (m.WhiteId == user || m.BlackId == user) && (m.FinishedAt == null || m.FinishedAt > recent))
            .OrderByDescending(m => m.TurnStartedAt).Take(5)
            .Select(m => new { m.Id, m.WhiteId, m.BlackId, Active = m.FinishedAt == null }).ToListAsync(ct);
        foreach (var m in matches)
        {
            if (m.Active) await Reconcile(m.Id, ct);
            await notifier.Changed(m.WhiteId, m.BlackId);
        }
    }

    async Task<MatchView> Process(Guid id, string user, Command? command, CancellationToken ct, bool afterEnd = false)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DbLock.Acquire(db, $"match:{id}", ct);
        var readOnly = command is null;
        var m = await db.Matches.SingleOrDefaultAsync(match => match.Id == id
            && (match.WhiteId == user || match.BlackId == user || (readOnly && match.FinishedAt != null && match.Result != null)), ct)
            ?? throw new PlayException(404, "Partida não encontrada.");
        var side = m.WhiteId == user ? "white" : m.BlackId == user ? "black" : null;
        var now = clock.GetUtcNow();
        var state = JsonSerializer.Deserialize<CheckersState>(m.StateJson) ?? throw new InvalidDataException("Partida sem estado de damas.");
        if (side is null)
            return await View(m, null, now, state, ct);

        var deadline = m.Deadline;
        var changed = await Settle(m, now, ct);
        presence.Seen(user);
        if (!changed && command is not null)
        {
            if (afterEnd && m.Result is null) throw new PlayException(409, "A partida ainda não terminou.");
            if (!afterEnd && m.Result is not null) throw new PlayException(409, "A partida já terminou.");
            await command(m, side, state, now);
            if (!afterEnd && m.Result is not null) await ratings.Record(m, false, ct);
            changed = true;
        }
        if (m.Result is null) m.Deadline = Limit(m, schedule: true).At;
        if (changed) m.Version++;
        if (changed || m.Deadline != deadline)
        {
            await db.SaveChangesAsync(ct);
            state = JsonSerializer.Deserialize<CheckersState>(m.StateJson)!;
        }
        var view = await View(m, side, now, state, ct);
        await tx.CommitAsync(ct);
        if (changed) await notifier.Changed(m.WhiteId, m.BlackId);
        return view;
    }

    async Task<MatchView> View(Match m, string? side, DateTimeOffset now, CheckersState state, CancellationToken ct)
    {
        var participant = side is not null;
        var players = await db.Users.AsNoTracking().Where(u => u.Id == m.WhiteId || u.Id == m.BlackId)
            .ToDictionaryAsync(u => u.Id, u => new { u.DisplayName, u.AvatarId }, ct);
        var (whiteMs, blackMs) = Balances(m, now);
        var limit = m.Result is null ? Limit(m) : default;
        return new MatchView(m.Id, m.Rhythm,
            m.WhiteId, players[m.WhiteId].DisplayName, AvatarUrls.For(m.WhiteId, players[m.WhiteId].AvatarId),
            m.BlackId, players[m.BlackId].DisplayName, AvatarUrls.For(m.BlackId, players[m.BlackId].AvatarId), side, m.WhiteToMove, state.Board,
            m.Result is not null || (side == "white") != m.WhiteToMove ? [] : CheckersEngine.LegalMoves(state),
            whiteMs, blackMs, now, m.Version, m.Result, m.Reason, participant ? m.DrawOfferedBy : null,
            JsonSerializer.Deserialize<List<MoveRecord>>(m.MovesJson) ?? [],
            m.Result is not null ? await Score(m, ct) : null,
            m.Result is null ? Milliseconds(m.TurnStartedAt - now) : 0,
            participant && presence.OfflineSince(m.WhiteId) is null, participant && presence.OfflineSince(m.BlackId) is null,
            limit.Abandon ? Milliseconds(limit.At!.Value - now) : null,
            participant ? m.DrawDeclinedBy : null, participant ? m.RematchBy : null, participant ? m.RematchId : null,
            participant && m.RematchDeclined,
            participant && m.Result is not null && m.RematchId is null && !m.RematchDeclined && now - m.FinishedAt <= MatchRules.RematchWindow,
            CheckersRatings.For(m, side));
    }

    async Task<MatchScore> Score(Match m, CancellationToken ct)
    {
        var games = await db.Matches
            .Where(x => x.Result != null && ((x.WhiteId == m.WhiteId && x.BlackId == m.BlackId) || (x.WhiteId == m.BlackId && x.BlackId == m.WhiteId)))
            .Select(x => new { x.Result, SameColors = x.WhiteId == m.WhiteId }).ToListAsync(ct);
        double white = 0, black = 0;
        foreach (var game in games)
        {
            if (game.Result == "draw") { white += 0.5; black += 0.5; }
            else if ((game.Result == "white") == game.SameColors) white++;
            else black++;
        }
        return new MatchScore(white, black);
    }

    static int Pieces(string board, bool white) => board.Count(c => white ? c is 'w' or 'W' : c is 'b' or 'B');

    static string Opponent(Match m, string side) => side == "white" ? m.BlackId : m.WhiteId;

    public Task<MatchView> Read(Guid id, string user, CancellationToken ct) => Process(id, user, null, ct);

    public Task<MatchView> Move(Guid id, string user, MoveCommand cmd, CancellationToken ct) => Process(id, user, Sync((m, side, state, now) =>
    {
        if (cmd.Version != m.Version) throw new PlayException(409, "A posição mudou. Atualize o tabuleiro.");
        if ((side == "white") != m.WhiteToMove) throw new PlayException(409, "Aguarde a sua vez.");
        if (cmd.Path is not { Length: >= 2 and <= 13 } || !CheckersEngine.LegalMoves(state).Any(p => p.SequenceEqual(cmd.Path)))
            throw new PlayException(422, "Trajetória inválida ou captura incompleta.");
        var next = CheckersEngine.Apply(state, cmd.Path);
        var increment = Rhythm.Find(m.Rhythm).Increment * 1000L;
        (m.WhiteMs, m.BlackMs) = Balances(m, now);
        if (m.WhiteToMove) m.WhiteMs += increment; else m.BlackMs += increment;
        m.StateJson = JsonSerializer.Serialize(next);
        var moves = JsonSerializer.Deserialize<List<MoveRecord>>(m.MovesJson) ?? [];
        moves.Add(new MoveRecord(cmd.Path, Pieces(next.Board, !state.WhiteToMove) < Pieces(state.Board, !state.WhiteToMove)));
        m.MovesJson = JsonSerializer.Serialize(moves);
        m.WhiteToMove = next.WhiteToMove;
        m.TurnStartedAt = now;
        if (m.DrawOfferedBy != side) m.DrawOfferedBy = null;
        m.DrawDeclinedBy = null;
        if (CheckersEngine.Result(next) is { } result)
            Finish(m, result, result == "draw" ? "Empate pelo regulamento" : "Adversário sem lance legal", now);
    }), ct);

    public Task<MatchView> Resign(Guid id, string user, CancellationToken ct) => Process(id, user, Sync((m, side, _, now) =>
        Finish(m, side == "white" ? "black" : "white", "Desistência", now)), ct);

    public Task<MatchView> Draw(Guid id, string user, CancellationToken ct) => Process(id, user, Sync((m, side, _, now) =>
    {
        if (m.DrawOfferedBy == side) throw new PlayException(409, "Você já ofereceu empate.");
        if (m.DrawOfferedBy is not null) { Finish(m, "draw", "Empate por acordo", now); return; }
        if (m.DrawDeclinedBy is not null && m.DrawDeclinedBy != side)
            throw new PlayException(409, "Seu adversário recusou o empate. Proponha de novo depois do próximo lance.");
        m.DrawOfferedBy = side;
        m.DrawDeclinedBy = null;
    }), ct);

    public Task<MatchView> DeclineDraw(Guid id, string user, CancellationToken ct) => Process(id, user, Sync((m, side, _, _) =>
    {
        if (m.DrawOfferedBy is null || m.DrawOfferedBy == side) throw new PlayException(409, "Não há proposta de empate para recusar.");
        m.DrawOfferedBy = null;
        m.DrawDeclinedBy = side;
    }), ct);

    // Asking twice is an offer and then its acceptance; the accepted rematch starts with swapped colors.
    public Task<MatchView> Rematch(Guid id, string user, CancellationToken ct) => Process(id, user, async (m, side, _, now) =>
    {
        if (m.RematchId is not null) throw new PlayException(409, "A revanche já começou.");
        if (m.RematchDeclined) throw new PlayException(409, "A revanche foi recusada.");
        if (now - m.FinishedAt!.Value > MatchRules.RematchWindow) throw new PlayException(409, "O prazo para pedir revanche terminou.");
        if (m.RematchBy == side) throw new PlayException(409, "Você já pediu revanche.");
        if (m.RematchBy is null) { m.RematchBy = side; return; }
        if (presence.OfflineSince(Opponent(m, side)) is not null)
            throw new PlayException(409, "Seu adversário saiu da mesa. A revanche não pode começar agora.");
        await DbLock.Acquire(db, "lobby", ct);
        if (await db.Matches.AnyAsync(x => x.FinishedAt == null
                && (x.WhiteId == m.WhiteId || x.BlackId == m.WhiteId || x.WhiteId == m.BlackId || x.BlackId == m.BlackId), ct))
            throw new PlayException(409, "Um dos jogadores já está em outra partida.");
        await db.Tickets.Where(t => t.UserId == m.WhiteId || t.UserId == m.BlackId).ExecuteDeleteAsync(ct);
        var rematch = Create(m.BlackId, m.WhiteId, Rhythm.Find(m.Rhythm), now);
        db.Matches.Add(rematch);
        m.RematchId = rematch.Id;
        m.RematchBy = null;
    }, ct, afterEnd: true);

    public Task<MatchView> DeclineRematch(Guid id, string user, CancellationToken ct) => Process(id, user, Sync((m, side, _, _) =>
    {
        if (m.RematchId is not null) throw new PlayException(409, "A revanche já começou.");
        if (m.RematchBy is null || m.RematchBy == side) throw new PlayException(409, "Não há pedido de revanche para recusar.");
        m.RematchBy = null;
        m.RematchDeclined = true;
    }), ct, afterEnd: true);
}
