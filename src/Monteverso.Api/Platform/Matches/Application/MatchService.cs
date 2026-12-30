using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Monteverso.Games;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Games;
using Monteverso.Platform.Lobby.Application;
using Monteverso.Platform.Ratings;
using Monteverso.Platform.Realtime;

namespace Monteverso.Platform.Matches.Application;

/// <summary>An action for the game. <see cref="Version"/>, when sent, rejects actions based on an outdated view.</summary>
public sealed record ActionCommand(JsonElement Action, int? Version = null);

/// <param name="ClockMs">Live balance; null when the seat has no clock.</param>
/// <param name="AbandonMs">Time left before a disconnected awaited seat is treated as gone.</param>
/// <param name="Score">Points of this player across finished matches of this game with exactly the same players.</param>
public sealed record SeatView(int Seat, string Id, string Name, string? AvatarUrl, long? ClockMs, bool Awaited, bool Online,
    long? AbandonMs, bool Left, bool Abandoned, int? Place, string? Outcome, bool DrawOffered, bool DrawDeclined,
    bool Rematch, double? Score);

/// <param name="Seat">The viewer's seat; null for spectators of finished matches.</param>
/// <param name="State">The game's projection for the viewer.</param>
public sealed record MatchView(Guid Id, string Game, string GameName, string Mode, string ModeName, string? Category,
    int? Seat, IReadOnlyList<SeatView> Seats, object State, DateTimeOffset ServerNow, int Version,
    DateTimeOffset? FinishedAt, string? Reason, long GraceMs, bool AgreedDraws, Guid? RematchId, bool RematchDeclined,
    bool CanRematch, RatingResultResponse? Rating, bool VoteOnAbandonment);

public static class MatchQueries
{
    /// <summary>Unfinished matches in which the user still holds a seat. Leaving frees the player immediately.</summary>
    public static IQueryable<Match> PlayedBy(this IQueryable<Match> matches, string user) =>
        matches.Where(m => m.FinishedAt == null && m.Seats.Any(s => s.UserId == user && s.LeftAt == null));
}

public sealed class MatchService(AppDbContext db, TimeProvider clock, MatchNotifier notifier, PresenceTracker presence,
    GameCatalog catalog, IGameRandom random, MatchRatings ratings)
{
    /// <param name="notify">Users outside the table whose lobby changed and must refresh.</param>
    delegate Task Command(MatchTable table, MatchSeat seat, DateTimeOffset now, ISet<string> notify);

    static Command Sync(Action<MatchTable, MatchSeat, DateTimeOffset> command) =>
        (table, seat, now, _) => { command(table, seat, now); return Task.CompletedTask; };

    MatchTable Table(Match m)
    {
        var (game, mode) = catalog.Stored(m.Game, m.Mode);
        return new MatchTable(m, game, mode, random, presence.OfflineSince);
    }

    /// <summary>A new match, scheduled but not saved. Seats are shuffled unless the caller already ordered them.</summary>
    internal Match New(IGame game, GameMode mode, IReadOnlyList<string> players, DateTimeOffset now, bool shuffle = true)
    {
        var seats = players.ToArray();
        if (shuffle)
            for (var i = seats.Length - 1; i > 0; i--)
            {
                var j = random.Next(i + 1);
                (seats[i], seats[j]) = (seats[j], seats[i]);
            }
        var match = MatchTable.Create(game, mode, seats, random, now);
        Table(match).Schedule();
        return match;
    }

    static string[] Users(Match m) => m.Seats.Select(s => s.UserId).ToArray();

    // A deadline that only moved (presence changed) is saved without a new version, so pending actions stay valid.
    Task<(bool Changed, string[] Users)> Reconcile(Guid id, CancellationToken ct) =>
        DbRetry.OnDeadlock(db, () => ReconcileOnce(id, ct), ct);

    async Task<(bool Changed, string[] Users)> ReconcileOnce(Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DbLock.Acquire(db, $"match:{id}", ct);
        var m = await db.Matches.Include(x => x.Seats).SingleAsync(x => x.Id == id, ct);
        var table = Table(m);
        var (deadline, deadlineSeat) = (m.Deadline, m.DeadlineSeat);
        var wasFinished = table.Finished;
        var changed = table.Settle(clock.GetUtcNow());
        table.Schedule();
        if (!wasFinished && table.Finished) await ratings.Record(m, ct);
        if (changed) m.Version++;
        if (changed || m.Deadline != deadline || m.DeadlineSeat != deadlineSeat)
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        return (changed, Users(m));
    }

    public async Task SettleDeadline(Guid id, CancellationToken ct)
    {
        var (changed, users) = await Reconcile(id, ct);
        if (changed) await notifier.Changed(users);
    }

    // The hub link of a player opened or closed: awaited seats may switch between time and abandonment, and recent
    // tables must refresh the seat indicators (a rematch depends on everyone still being there).
    public async Task PresenceChanged(string user, CancellationToken ct)
    {
        var recent = clock.GetUtcNow() - MatchRules.RematchWindow;
        var matches = await db.Matches.AsNoTracking()
            .Where(m => m.Seats.Any(s => s.UserId == user) && (m.FinishedAt == null || m.FinishedAt > recent))
            .OrderByDescending(m => m.CreatedAt).Take(5)
            .Select(m => new { m.Id, Active = m.FinishedAt == null, Users = m.Seats.Select(s => s.UserId).ToArray() })
            .ToListAsync(ct);
        foreach (var m in matches)
        {
            if (m.Active) await Reconcile(m.Id, ct);
            await notifier.Changed(m.Users);
        }
    }

    async Task<MatchView> Process(Guid id, string user, Command? command, CancellationToken ct, bool afterEnd = false)
    {
        var (view, notify) = await DbRetry.OnDeadlock(db, () => ProcessOnce(id, user, command, afterEnd, ct), ct);
        if (notify is not null) await notifier.Changed(notify);
        return view;
    }

    /// <returns>The view and, when the table changed, the users to notify after the commit.</returns>
    async Task<(MatchView View, string[]? Notify)> ProcessOnce(Guid id, string user, Command? command, bool afterEnd,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DbLock.Acquire(db, $"match:{id}", ct);
        var m = await db.Matches.Include(x => x.Seats).SingleOrDefaultAsync(x => x.Id == id, ct);
        var seat = m?.Seats.SingleOrDefault(s => s.UserId == user);
        // Outsiders only see finished matches, and never change them.
        if (m is null || (seat is null && (command is not null || m.FinishedAt is null)))
            throw new PlayException(404, "Partida não encontrada.");
        var table = Table(m);
        var now = clock.GetUtcNow();
        if (seat is null) return (await View(table, null, now, ct), null);

        var (deadline, deadlineSeat) = (m.Deadline, m.DeadlineSeat);
        var wasFinished = table.Finished;
        var changed = table.Settle(now);
        presence.Seen(user);
        var notify = new HashSet<string>(Users(m));
        // When time or abandonment just changed the table, the command was based on a stale view: return the new one.
        if (!changed && command is not null)
        {
            if (afterEnd && !table.Finished) throw new PlayException(409, "A partida ainda não terminou.");
            if (!afterEnd && table.Finished) throw new PlayException(409, "A partida já terminou.");
            if (!afterEnd && seat.LeftAt is not null) throw new PlayException(409, "Você saiu desta partida.");
            await command(table, seat, now, notify);
            changed = true;
        }
        table.Schedule();
        if (!wasFinished && table.Finished) await ratings.Record(m, ct);
        if (changed) m.Version++;
        if (changed || m.Deadline != deadline || m.DeadlineSeat != deadlineSeat) await db.SaveChangesAsync(ct);
        var view = await View(table, seat, now, ct);
        await tx.CommitAsync(ct);
        return (view, changed ? notify.ToArray() : null);
    }

    static long Milliseconds(TimeSpan span) => Math.Max(0, (long)span.TotalMilliseconds);

    async Task<MatchView> View(MatchTable table, MatchSeat? me, DateTimeOffset now, CancellationToken ct)
    {
        var m = table.Match;
        var participant = me is not null;
        var ids = Users(m);
        var players = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new { u.DisplayName, u.AvatarId }, ct);
        var scores = table.Finished ? await Scores(m, ct) : null;
        var awaiting = table.Awaiting;
        var state = table.Game.View(new GameSight<string>(m.StateJson, table.Mode, me?.LeftAt is null ? me?.Seat : null,
            table.Seats.Count, awaiting, table.Finished));
        var seats = table.Seats.Select(s => new SeatView(s.Seat, s.UserId, players[s.UserId].DisplayName,
            AvatarUrls.For(s.UserId, players[s.UserId].AvatarId), table.Balance(s, now), awaiting.Contains(s.Seat),
            participant && presence.OfflineSince(s.UserId) is null, table.AbandonMs(s, now), s.LeftAt is not null, s.Abandoned,
            s.Place, s.Outcome?.ToString().ToLowerInvariant(), participant && s.DrawOffered, participant && s.DrawDeclined,
            participant && s.Rematch, scores?.GetValueOrDefault(s.UserId))).ToArray();
        var info = table.Game.Info;
        return new MatchView(m.Id, m.Game, info.Name, m.Mode, table.Mode.Name, m.Category, me?.Seat, seats, state, now, m.Version,
            m.FinishedAt, m.Reason, table.Finished ? 0 : Milliseconds(m.TurnStartedAt - now), info.AgreedDraws,
            participant ? m.RematchId : null, participant && m.RematchDeclined,
            participant && table.Finished && m.RematchId is null && !m.RematchDeclined && now - m.FinishedAt <= MatchRules.RematchWindow,
            participant ? MatchRatings.For(me) : null, info.VoteOnAbandonment);
    }

    // First places split one point per finished match among the same players.
    async Task<Dictionary<string, double>> Scores(Match m, CancellationToken ct)
    {
        var ids = Users(m);
        var winners = await db.Matches.AsNoTracking()
            .Where(x => x.Game == m.Game && x.FinishedAt != null && x.Seats.Count == ids.Length && x.Seats.All(s => ids.Contains(s.UserId)))
            .Select(x => x.Seats.Where(s => s.Place == 1).Select(s => s.UserId).ToList()).ToListAsync(ct);
        var scores = ids.ToDictionary(id => id, _ => 0d);
        foreach (var first in winners)
            foreach (var id in first) scores[id] += 1d / first.Count;
        return scores;
    }

    public async Task<MatchView> Read(Guid id, string user, CancellationToken ct) =>
        await Peek(id, user, ct) ?? await Process(id, user, null, ct);

    Task<int?> StoredVersion(Guid id, CancellationToken ct) =>
        db.Matches.Where(m => m.Id == id).Select(m => (int?)m.Version).SingleOrDefaultAsync(ct);

    /// <summary>
    /// Read without the match lock or a transaction. Time and presence are applied in memory only; when they would change
    /// the table or its deadline, null hands the read over to <see cref="Process"/>, which saves and notifies under the lock.
    /// </summary>
    /// <remarks>
    /// Every change to the seats also increments <see cref="Match.Version"/>, so the version of the match read first and
    /// read again after its seats proves they come from one committed state. State and version share the row, so the
    /// version returned is still the token that actions check. An action committed in between only means a newer state
    /// exists, so the read is retried a few times before it falls back to the lock.
    /// While READ_COMMITTED_SNAPSHOT is off, each statement reads a single table: a join would hold the shared lock on
    /// the match while waiting for seats that an action, which writes seats before the match, already holds. A deadlock
    /// victim anyway only means another attempt.
    /// </remarks>
    async Task<MatchView?> Peek(Guid id, string user, CancellationToken ct)
    {
        for (var attempt = 0; attempt < PeekAttempts; attempt++)
        {
            try
            {
                var m = await db.Matches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
                if (m is null) return null;
                m.Seats = await db.MatchSeats.AsNoTracking().Where(s => s.MatchId == id).OrderBy(s => s.Seat).ToListAsync(ct);
                if (await StoredVersion(id, ct) == m.Version) return await PeekView(m, user, ct);
            }
            catch (Exception ex) when (SqlErrors.Has(ex, SqlErrors.Deadlock))
            {
                // Real time on purpose: the jitter only moves the read away from the competing write.
                await Task.Delay(TimeSpan.FromMilliseconds(5 + Random.Shared.Next(20)), ct);
            }
        }
        return null;
    }

    const int PeekAttempts = 5;

    async Task<MatchView?> PeekView(Match m, string user, CancellationToken ct)
    {
        var seat = m.Seats.SingleOrDefault(s => s.UserId == user);
        // Outsiders of a running match get the 404 from the locked path.
        if (seat is null && m.FinishedAt is null) return null;
        var table = Table(m);
        var now = clock.GetUtcNow();
        if (seat is not null)
        {
            var (deadline, deadlineSeat) = (m.Deadline, m.DeadlineSeat);
            if (table.Settle(now)) return null;
            presence.Seen(user);
            // Without the hub, each read pushes the reader's abandonment deadline: that move must be saved.
            table.Schedule();
            if (m.Deadline != deadline || m.DeadlineSeat != deadlineSeat) return null;
        }
        return await View(table, seat, now, ct);
    }

    public Task<MatchView> Act(Guid id, string user, ActionCommand command, CancellationToken ct) =>
        Process(id, user, Sync((table, seat, now) =>
        {
            if (command.Version is int version && version != table.Match.Version)
                throw new PlayException(409, "A partida mudou. Atualize a mesa.");
            table.Act(seat, command.Action, now);
        }), ct);

    public Task<MatchView> Resign(Guid id, string user, CancellationToken ct) =>
        Process(id, user, Sync((table, seat, now) => table.Leave(seat, abandoned: false, now)), ct);

    public Task<MatchView> Draw(Guid id, string user, CancellationToken ct) =>
        Process(id, user, Sync((table, seat, now) => table.OfferDraw(seat, now)), ct);

    public Task<MatchView> DeclineDraw(Guid id, string user, CancellationToken ct) =>
        Process(id, user, Sync((table, seat, _) => table.DeclineDraw(seat)), ct);

    // Every seat must ask; the last request starts the rematch with the seats rotated by one.
    public Task<MatchView> Rematch(Guid id, string user, CancellationToken ct) => Process(id, user, async (table, seat, now, notify) =>
    {
        var m = table.Match;
        if (m.RematchId is not null) throw new PlayException(409, "A revanche já começou.");
        if (m.RematchDeclined) throw new PlayException(409, "A revanche foi recusada.");
        if (now - m.FinishedAt!.Value > MatchRules.RematchWindow) throw new PlayException(409, "O prazo para pedir revanche terminou.");
        if (seat.Rematch) throw new PlayException(409, "Você já pediu revanche.");
        var others = table.Seats.Where(s => s != seat).ToArray();
        if (!others.All(o => o.Rematch))
        {
            seat.Rematch = true;
            return;
        }
        if (others.Any(o => presence.OfflineSince(o.UserId) is not null))
            throw new PlayException(409, (others.Length == 1 ? "Seu adversário saiu" : "Um dos jogadores saiu")
                + " da mesa. A revanche não pode começar agora.");
        await DbLock.Acquire(db, "lobby", ct);
        var users = Users(m);
        if (await db.Matches.AnyAsync(x => x.FinishedAt == null && x.Seats.Any(s => users.Contains(s.UserId) && s.LeftAt == null), ct))
            throw new PlayException(409, "Um dos jogadores já está em outra partida.");
        notify.UnionWith(await LobbyMembership.Withdraw(db, users, now, ct));
        var rotated = Enumerable.Range(0, users.Length).Select(k => table.Seats[(k + 1) % users.Length].UserId).ToArray();
        var rematch = New(table.Game, table.Mode, rotated, now, shuffle: false);
        db.Matches.Add(rematch);
        m.RematchId = rematch.Id;
        foreach (var s in table.Seats) s.Rematch = false;
    }, ct, afterEnd: true);

    public Task<MatchView> DeclineRematch(Guid id, string user, CancellationToken ct) => Process(id, user, Sync((table, seat, _) =>
    {
        if (table.Match.RematchId is not null) throw new PlayException(409, "A revanche já começou.");
        if (!table.Seats.Any(s => s != seat && s.Rematch)) throw new PlayException(409, "Não há pedido de revanche para recusar.");
        foreach (var s in table.Seats) s.Rematch = false;
        table.Match.RematchDeclined = true;
    }), ct, afterEnd: true);
}
