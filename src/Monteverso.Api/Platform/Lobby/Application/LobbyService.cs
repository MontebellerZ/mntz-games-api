using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Games;
using Monteverso.Platform.Matches;
using Monteverso.Platform.Matches.Application;
using Monteverso.Platform.Ratings;
using Monteverso.Platform.Realtime;

namespace Monteverso.Platform.Lobby.Application;

public sealed record QueueView(string Game, string Mode, DateTimeOffset QueuedAt);
public sealed record RoomMemberView(string Id, string Name, string? AvatarUrl, bool Host, bool Ready);

/// <param name="Code">Link code; null for proposals formed by the queue.</param>
/// <param name="Members">Empty for proposals, which only reveal the players once the match starts.</param>
/// <param name="CheckDeadline">End of the ready check; null while the room is gathering players.</param>
public sealed record RoomView(string? Code, string Game, string Mode, int Capacity, bool Public, bool Host, bool Proposal,
    IReadOnlyList<RoomMemberView> Members, int Count, int MinSeats, DateTimeOffset? CheckDeadline, bool Ready, int ReadyCount);

public sealed record LastMode(string Game, string Mode);
public sealed record LobbyView(QueueView? Queue, RoomView? Room, Guid? MatchId, LastMode? Last);

public sealed record PublicRoomView(string Code, string Game, string Mode, int Capacity, int Count, string Host,
    string? HostAvatarUrl, DateTimeOffset CreatedAt);

/// <param name="Own">The viewer hosts the room.</param>
/// <param name="Joined">The viewer is already a member.</param>
public sealed record RoomDetails(string Code, string Game, string Mode, int Capacity, bool Public, string Host,
    string? HostAvatarUrl, IReadOnlyList<RoomMemberView> Members, DateTimeOffset ExpiresAt, bool Own, bool Joined, bool Checking);

/// <summary>
/// Automatic queue, rooms and ready checks. Every change runs under the global "lobby" lock and ends with a sweep:
/// expired checks, tickets and memberships are resolved first and the matchmaker runs last. Reads and presence never
/// take that lock: the <see cref="DeadlineWorker"/> sweeps every second while anything is waiting, and reads hide what
/// already expired but was not swept yet.
/// </summary>
public sealed class LobbyService(AppDbContext db, TimeProvider clock, MatchNotifier notifier, ISeasons seasons,
    GameCatalog catalog, MatchService matches, MatchRatings ratings, ILogger<LobbyService> log)
{
    public static readonly TimeSpan ReadyWindow = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan PrivateRoomLease = TimeSpan.FromDays(1);
    const string Busy = "Cancele sua fila ou convite antes de escolher outro.";
    const string InvalidRoom = "Convite inválido, expirado ou já utilizado.";

    delegate Task Change(DateTimeOffset now, ISet<string> notify);

    async Task<LobbyView?> Run(string? user, Change? change, CancellationToken ct)
    {
        var (view, notify) = await DbRetry.OnDeadlock(db, () => RunOnce(user, change, ct), ct);
        if (notify.Count > 0) await notifier.Changed([.. notify]);
        return view;
    }

    async Task<(LobbyView? View, ISet<string> Notify)> RunOnce(string? user, Change? change, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DbLock.Acquire(db, "lobby", ct);
        var now = clock.GetUtcNow();
        var notify = new HashSet<string>();
        await Expire(now, notify, ct);
        if (change is not null) await change(now, notify);
        await db.SaveChangesAsync(ct);
        await Matchmake(now, notify, ct);
        await db.SaveChangesAsync(ct);
        var view = user is null ? null : await View(user, now, ct);
        await tx.CommitAsync(ct);
        return (view, notify);
    }

    async Task<LobbyView> RunFor(string user, Change? change, CancellationToken ct) => (await Run(user, change, ct))!;

    /// <summary>Resolves ready checks that ran out, then drops expired tickets and memberships.</summary>
    async Task Expire(DateTimeOffset now, ISet<string> notify, CancellationToken ct)
    {
        var due = await db.Rooms.Include(r => r.Members).Where(r => r.CheckDeadline <= now).ToListAsync(ct);
        foreach (var room in due)
        {
            notify.UnionWith(room.Members.Select(m => m.UserId));
            var missing = room.Members.Where(m => !m.Ready).ToList();
            if (room.HostId is null)
            {
                // Whoever did not confirm leaves the queue; the others keep their original place.
                var gone = missing.Select(m => m.UserId).ToArray();
                await db.Tickets.Where(t => gone.Contains(t.UserId)).ExecuteDeleteAsync(ct);
                await LobbyMembership.Requeue(db, room.Members.Where(m => m.Ready).Select(m => m.UserId), now, ct);
                db.Rooms.Remove(room);
            }
            else
            {
                LobbyMembership.Remove(db, room, missing);
                LobbyMembership.CancelCheck(room);
            }
        }
        await db.SaveChangesAsync(ct);

        // Tickets of proposal members wait for the ready check instead.
        await db.Tickets.Where(t => t.ExpiresAt <= now && !db.RoomMembers.Any(m => m.UserId == t.UserId)).ExecuteDeleteAsync(ct);

        var expired = await db.Rooms.Include(r => r.Members)
            .Where(r => r.HostId != null && r.CheckDeadline == null && r.Members.Any(m => m.ExpiresAt <= now)).ToListAsync(ct);
        foreach (var room in expired)
        {
            notify.UnionWith(room.Members.Select(m => m.UserId));
            if (room.Members.Any(m => m.UserId == room.HostId && m.ExpiresAt <= now)) db.Rooms.Remove(room);
            else LobbyMembership.Remove(db, room, room.Members.Where(m => m.ExpiresAt <= now));
        }
        await db.SaveChangesAsync(ct);
    }

    async Task Matchmake(DateTimeOffset now, ISet<string> notify, CancellationToken ct)
    {
        var waiting = await db.Tickets.AsNoTracking()
            .Where(t => t.ExpiresAt > now && !db.RoomMembers.Any(m => m.UserId == t.UserId))
            .OrderBy(t => t.QueuedAt).ThenBy(t => t.UserId).ToListAsync(ct);
        int? season = null;
        var seasonRead = false;
        foreach (var queue in waiting.GroupBy(t => (t.Game, t.Mode)))
        {
            if (catalog.Registered(queue.Key.Game, queue.Key.Mode) is not { } registered) continue;
            var (game, mode) = registered;
            var tickets = queue.ToList();
            if (tickets.Count < mode.QueueSeats) continue;
            Dictionary<string, RatingHistory>? skills = null;
            if (mode.RatingCategory is { } category)
            {
                if (!seasonRead) (season, seasonRead) = (await seasons.At(now, ct), true);
                if (season is int current)
                    try
                    {
                        skills = await ratings.Load(game.Info.Id, category, current, tickets.Select(t => t.UserId).ToArray(), ct);
                    }
                    catch (PlayException ex) when (ex.Status == 503)
                    {
                        log.LogInformation("Fila {Game}/{Mode} aguarda o fechamento da temporada.", game.Info.Id, mode.Id);
                        continue;
                    }
            }
            var entries = tickets.Select(t => new QueueEntry(t.UserId, t.QueuedAt, skills?[t.UserId].State.Mmr)).ToList();
            foreach (var group in Matchmaker.Groups(entries, mode.QueueSeats, now))
            {
                db.Rooms.Add(new LobbyRoom
                {
                    Code = NewCode(),
                    Game = game.Info.Id,
                    Mode = mode.Id,
                    Capacity = group.Count,
                    CreatedAt = now,
                    CheckDeadline = now + ReadyWindow,
                    Members = group.Select(id => new RoomMember { UserId = id, JoinedAt = now, ExpiresAt = now + ReadyWindow }).ToList()
                });
                notify.UnionWith(group);
            }
        }
    }

    static string NewCode() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    Task<bool> Playing(string user, CancellationToken ct) => db.Matches.PlayedBy(user).AnyAsync(ct);

    Task<LobbyRoom?> RoomOf(string user, CancellationToken ct) =>
        db.Rooms.Include(r => r.Members).SingleOrDefaultAsync(r => r.Members.Any(m => m.UserId == user), ct);

    async Task<IReadOnlyList<RoomMemberView>> Members(LobbyRoom room, IReadOnlyCollection<RoomMember> members, CancellationToken ct)
    {
        var ids = members.Select(m => m.UserId).ToArray();
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new { u.DisplayName, u.AvatarId }, ct);
        return members.OrderBy(m => m.UserId != room.HostId).ThenBy(m => m.JoinedAt).ThenBy(m => m.UserId)
            .Select(m => new RoomMemberView(m.UserId, users[m.UserId].DisplayName, AvatarUrls.For(m.UserId, users[m.UserId].AvatarId),
                m.UserId == room.HostId, m.Ready)).ToArray();
    }

    /// <summary>
    /// Members that <see cref="Expire"/> would keep at <paramref name="now"/>; null when it would close the room. Only rooms
    /// gathering players lose memberships by time; ready checks are resolved by their deadline instead.
    /// </summary>
    static List<RoomMember>? Live(LobbyRoom room, DateTimeOffset now)
    {
        if (room.HostId is null || room.CheckDeadline is not null) return room.Members;
        if (room.Members.Any(m => m.UserId == room.HostId && m.ExpiresAt <= now)) return null;
        return room.Members.Where(m => m.ExpiresAt > now).ToList();
    }

    /// <summary>
    /// The viewer's lobby from plain reads, without writes. Queries follow the lifecycle (queue, room, match): a change
    /// committed between them only moves the player forward, so an unlocked read never misses every stage at once.
    /// </summary>
    async Task<LobbyView> View(string user, DateTimeOffset now, CancellationToken ct)
    {
        // Tickets of proposal members wait for the ready check, as in Expire.
        var queue = await db.Tickets.AsNoTracking()
            .Where(t => t.UserId == user && (t.ExpiresAt > now || db.RoomMembers.Any(m => m.UserId == user)))
            .Select(t => new QueueView(t.Game, t.Mode, t.QueuedAt)).SingleOrDefaultAsync(ct);
        RoomView? roomView = null;
        var room = await db.Rooms.AsNoTracking().Include(r => r.Members)
            .SingleOrDefaultAsync(r => r.Members.Any(m => m.UserId == user), ct);
        if (room is not null && Live(room, now) is { } members && members.SingleOrDefault(m => m.UserId == user) is { } me)
        {
            var proposal = room.HostId is null;
            roomView = new(proposal ? null : room.Code, room.Game, room.Mode, room.Capacity, room.Public, room.HostId == user,
                proposal, proposal ? [] : await Members(room, members, ct), members.Count,
                catalog.Registered(room.Game, room.Mode)?.Mode.MinSeats ?? room.Capacity, room.CheckDeadline,
                me.Ready, members.Count(m => m.Ready));
        }
        var matchId = await db.Matches.PlayedBy(user).OrderByDescending(m => m.CreatedAt).Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct);
        var last = await db.Matches.Where(m => m.Seats.Any(s => s.UserId == user)).OrderByDescending(m => m.CreatedAt)
            .Select(m => new LastMode(m.Game, m.Mode)).FirstOrDefaultAsync(ct);
        return new(queue, roomView, matchId, last);
    }

    /// <summary>Plain reads: polling never waits for the lobby lock nor runs the sweep.</summary>
    // Read-only and outside any transaction: while READ_COMMITTED_SNAPSHOT is off it can still be a deadlock victim.
    public Task<LobbyView> Read(string user, CancellationToken ct) => DbRetry.OnDeadlock(db, () => View(user, clock.GetUtcNow(), ct), ct);

    /// <summary>Background resolution of ready checks and of the widening matchmaking window.</summary>
    public Task Sweep(CancellationToken ct) => Run(null, null, ct);

    public Task<LobbyView> Queue(string user, string gameId, string modeId, CancellationToken ct)
    {
        var (game, mode) = catalog.Find(gameId, modeId);
        if (mode.BaseModeId is not null) throw new PlayException(400, "Esta opção só está disponível em salas.");
        return RunFor(user, async (now, _) =>
        {
            if (await Playing(user, ct)) throw new PlayException(409, "Você já está em uma partida.");
            var ticket = await db.Tickets.FindAsync([user], ct);
            if (ticket is not null)
            {
                if (ticket.Game != game.Info.Id || ticket.Mode != mode.Id) throw new PlayException(409, Busy);
                ticket.ExpiresAt = now + LobbyMembership.Lease;
                return;
            }
            if (await RoomOf(user, ct) is not null) throw new PlayException(409, Busy);
            db.Tickets.Add(new LobbyTicket { UserId = user, Game = game.Info.Id, Mode = mode.Id, QueuedAt = now, ExpiresAt = now + LobbyMembership.Lease });
        }, ct);
    }

    /// <summary>Leaving the queue also refuses a pending proposal.</summary>
    public Task<LobbyView> LeaveQueue(string user, CancellationToken ct) => RunFor(user, async (now, notify) =>
    {
        if (await db.Tickets.AnyAsync(t => t.UserId == user, ct))
            notify.UnionWith(await LobbyMembership.Withdraw(db, [user], now, ct));
    }, ct);

    public Task<LobbyView> CreateRoom(string user, string gameId, string modeId, int? seats, bool isPublic, CancellationToken ct)
    {
        var (game, mode) = catalog.Find(gameId, modeId);
        var capacity = seats ?? mode.MaxSeats;
        if (capacity < mode.MinSeats || capacity > mode.MaxSeats)
            throw new PlayException(400, mode.MinSeats == mode.MaxSeats ? $"A sala deve ter {mode.MinSeats} lugares."
                : $"A sala deve ter entre {mode.MinSeats} e {mode.MaxSeats} lugares.");
        return RunFor(user, async (now, _) =>
        {
            if (await Playing(user, ct)) throw new PlayException(409, "Você já está em uma partida.");
            if (await RoomOf(user, ct) is { } current)
            {
                if (current.HostId == user && current.Game == game.Info.Id && current.Mode == mode.Id
                    && current.Capacity == capacity && current.Public == isPublic) return;
                throw new PlayException(409, Busy);
            }
            if (await db.Tickets.AnyAsync(t => t.UserId == user, ct)) throw new PlayException(409, Busy);
            db.Rooms.Add(new LobbyRoom
            {
                Code = NewCode(),
                Game = game.Info.Id,
                Mode = mode.Id,
                Capacity = capacity,
                Public = isPublic,
                HostId = user,
                CreatedAt = now,
                Members = [new RoomMember { UserId = user, JoinedAt = now, Ready = true,
                    ExpiresAt = now + (isPublic ? LobbyMembership.Lease : PrivateRoomLease) }]
            });
        }, ct);
    }

    /// <summary>Leaves the room or proposal. A host leaving closes the room.</summary>
    public Task<LobbyView> LeaveRoom(string user, CancellationToken ct) => RunFor(user, async (now, notify) =>
    {
        if (await RoomOf(user, ct) is not null) notify.UnionWith(await LobbyMembership.Withdraw(db, [user], now, ct));
    }, ct);

    IQueryable<LobbyRoom> OpenRooms()
    {
        var now = clock.GetUtcNow();
        return db.Rooms.AsNoTracking().Where(r => r.Public && r.HostId != null && r.CheckDeadline == null
            && r.Members.Count < r.Capacity && r.Members.Any(m => m.UserId == r.HostId && m.ExpiresAt > now));
    }

    public Task<Dictionary<string, int>> OpenRoomCounts(CancellationToken ct) =>
        OpenRooms().GroupBy(r => r.Game).Select(group => new { Game = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Game, row => row.Count, ct);

    public async Task<IReadOnlyList<PublicRoomView>> PublicRooms(string? gameId, CancellationToken ct)
    {
        return await (
            from r in OpenRooms()
            where gameId == null || r.Game == gameId
            join host in db.Users on r.HostId equals host.Id
            orderby r.CreatedAt, r.Code
            select new PublicRoomView(r.Code, r.Game, r.Mode, r.Capacity, r.Members.Count, host.DisplayName,
                AvatarUrls.For(host.Id, host.AvatarId), r.CreatedAt)).Take(50).ToListAsync(ct);
    }

    async Task<LobbyRoom?> Find(string code, DateTimeOffset now, CancellationToken ct) => code.Length != 48 ? null
        : await db.Rooms.Include(r => r.Members).SingleOrDefaultAsync(r => r.Code == code && r.HostId != null
            && r.Members.Any(m => m.UserId == r.HostId && m.ExpiresAt > now), ct);

    public async Task<RoomDetails> Details(string user, string code, CancellationToken ct)
    {
        var room = await Find(code, clock.GetUtcNow(), ct) ?? throw new PlayException(410, InvalidRoom);
        var members = await Members(room, room.Members, ct);
        var host = members.Single(m => m.Host);
        return new(room.Code, room.Game, room.Mode, room.Capacity, room.Public, host.Name, host.AvatarUrl, members,
            room.Members.Single(m => m.UserId == room.HostId).ExpiresAt, room.HostId == user,
            room.Members.Any(m => m.UserId == user), room.CheckDeadline is not null);
    }

    /// <summary>Joining a room withdraws the player from the queue and from any other room.</summary>
    public Task<LobbyView> Join(string user, string code, CancellationToken ct) => RunFor(user, async (now, notify) =>
    {
        var room = await Find(code, now, ct) ?? throw new PlayException(410, InvalidRoom);
        if (room.HostId == user) throw new PlayException(409, "Envie o link para outra pessoa.");
        if (room.Members.Any(m => m.UserId == user)) return;
        if (await Playing(user, ct)) throw new PlayException(409, "Você já está em uma partida.");
        if (room.CheckDeadline is not null) throw new PlayException(409, "A sala está confirmando o início da partida.");
        if (room.Members.Count >= room.Capacity) throw new PlayException(409, "A sala está cheia.");
        notify.UnionWith(await LobbyMembership.Withdraw(db, [user], now, ct));
        room.Members.Add(new RoomMember { UserId = user, JoinedAt = now, ExpiresAt = now + LobbyMembership.Lease });
        notify.UnionWith(room.Members.Select(m => m.UserId));
    }, ct);

    /// <summary>The host asks every member to confirm within <see cref="ReadyWindow"/>.</summary>
    public Task<LobbyView> Start(string user, CancellationToken ct) => RunFor(user, async (now, notify) =>
    {
        var room = await RoomOf(user, ct);
        if (room?.HostId != user) throw new PlayException(409, "Só o anfitrião pode iniciar a partida.");
        if (room.CheckDeadline is not null) return;
        var minSeats = catalog.Stored(room.Game, room.Mode).Mode.MinSeats;
        if (room.Members.Count < minSeats) throw new PlayException(409, "Aguarde mais jogadores para iniciar.");
        room.CheckDeadline = now + ReadyWindow;
        foreach (var member in room.Members) member.Ready = member.UserId == user;
        notify.UnionWith(room.Members.Select(m => m.UserId));
    }, ct);

    public Task<LobbyView> Ready(string user, CancellationToken ct) => RunFor(user, async (now, notify) =>
    {
        var room = await RoomOf(user, ct);
        if (room?.CheckDeadline is null) throw new PlayException(409, "Não há início de partida para confirmar.");
        var member = room.Members.Single(m => m.UserId == user);
        member.Ready = true;
        member.ExpiresAt = room.HostId is null ? member.ExpiresAt : Later(member.ExpiresAt, now + LobbyMembership.Lease);
        await LobbyMembership.Requeue(db, room.HostId is null ? [user] : [], now, ct);
        notify.UnionWith(room.Members.Select(m => m.UserId));
        if (room.Members.All(m => m.Ready)) await Begin(room, now, ct);
    }, ct);

    /// <summary>Refusing a proposal leaves the queue; refusing a room leaves it. A host refusing cancels the start.</summary>
    public Task<LobbyView> Decline(string user, CancellationToken ct) => RunFor(user, async (now, notify) =>
    {
        var room = await RoomOf(user, ct);
        if (room?.CheckDeadline is null) throw new PlayException(409, "Não há início de partida para confirmar.");
        notify.UnionWith(room.Members.Select(m => m.UserId));
        if (room.HostId == user) LobbyMembership.CancelCheck(room);
        else notify.UnionWith(await LobbyMembership.Withdraw(db, [user], now, ct));
    }, ct);

    async Task Begin(LobbyRoom room, DateTimeOffset now, CancellationToken ct)
    {
        var (game, mode) = catalog.Stored(room.Game, room.Mode);
        var players = room.Members.OrderBy(m => m.JoinedAt).ThenBy(m => m.UserId).Select(m => m.UserId).ToArray();
        db.Matches.Add(matches.New(game, mode, players, now));
        await db.Tickets.Where(t => players.Contains(t.UserId)).ExecuteDeleteAsync(ct);
        db.Rooms.Remove(room);
    }

    static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// <summary>
    /// Lobby heartbeat: extends the viewer's ticket and room membership, never shortening them. Two single-row updates
    /// without the lobby lock; what already expired stays expired for the sweep, exactly as when the sweep ran first.
    /// </summary>
    public Task Presence(string user, CancellationToken ct) => DbRetry.OnDeadlock(db, async () =>
    {
        var now = clock.GetUtcNow();
        var lease = now + LobbyMembership.Lease;
        // Tickets of proposal members are kept past their lease until the ready check ends (see Expire).
        await db.Tickets.Where(t => t.UserId == user && t.ExpiresAt < lease
                && (t.ExpiresAt > now || db.RoomMembers.Any(m => m.UserId == user)))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, lease), ct);
        // Only rooms gathering players drop memberships by time; ready checks and proposals keep them (see Expire).
        await db.RoomMembers.Where(m => m.UserId == user && m.ExpiresAt < lease
                && (m.ExpiresAt > now || db.Rooms.Any(r => r.Id == m.RoomId && (r.HostId == null || r.CheckDeadline != null))))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ExpiresAt, lease), ct);
        return true;
    }, ct);
}
