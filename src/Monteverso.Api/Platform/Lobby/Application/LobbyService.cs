using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Monteverso.Games.Checkers;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Matches.Application;
using Monteverso.Platform.Ratings;
using Monteverso.Platform.Realtime;

namespace Monteverso.Platform.Lobby.Application;

public sealed record InviteView(string Code, string Rhythm, DateTimeOffset ExpiresAt);
public sealed record LobbyView(Rhythm[] Rhythms, string? Queue, InviteView? Invite, Guid? MatchId, string? LastRhythm);
public sealed record InviteDetails(string Host, string? HostAvatarUrl, Rhythm Rhythm, DateTimeOffset ExpiresAt, bool Own);

public sealed class LobbyService(AppDbContext db, TimeProvider clock, MatchNotifier notifier, ISeasons seasons,
    MatchService matches, CheckersRatings ratings)
{
    static readonly TimeSpan QueueLease = TimeSpan.FromSeconds(90);

    Task<Guid?> ActiveMatch(string user, CancellationToken ct) => db.Matches
        .Where(m => m.FinishedAt == null && (m.WhiteId == user || m.BlackId == user))
        .Select(m => (Guid?)m.Id).SingleOrDefaultAsync(ct);

    public async Task<LobbyView> Read(string user, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var ticket = await db.Tickets.AsNoTracking().SingleOrDefaultAsync(t => t.UserId == user && t.ExpiresAt > now, ct);
        var matchId = await ActiveMatch(user, ct);
        var lastRhythm = await db.Matches
            .Where(m => m.WhiteId == user || m.BlackId == user)
            .OrderByDescending(m => m.FinishedAt == null).ThenByDescending(m => m.FinishedAt)
            .ThenByDescending(m => m.TurnStartedAt)
            .Select(m => m.Rhythm).FirstOrDefaultAsync(ct);
        return new(Rhythm.All, ticket?.InviteCode is null ? ticket?.Rhythm : null,
            ticket?.InviteCode is { } code ? new(code, ticket.Rhythm, ticket.ExpiresAt) : null, matchId, lastRhythm);
    }

    public async Task<LobbyView> Enter(string user, string rhythmId, bool invite, CancellationToken ct)
    {
        var rhythm = Rhythm.Find(rhythmId);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DbLock.Acquire(db, "lobby", ct);
        var now = clock.GetUtcNow();
        await db.Tickets.Where(t => t.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        if (await ActiveMatch(user, ct) is not null) throw new PlayException(409, "Você já está em uma partida.");
        var ticket = await db.Tickets.FindAsync([user], ct);
        if (ticket is null)
            db.Tickets.Add(ticket = new LobbyTicket { UserId = user, CreatedAt = now, Rhythm = rhythm.Id,
                ExpiresAt = invite ? now.AddDays(1) : now + QueueLease,
                InviteCode = invite ? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)) : null });
        else if (ticket.Rhythm != rhythm.Id || (ticket.InviteCode is not null) != invite)
            throw new PlayException(409, "Cancele sua fila ou convite antes de escolher outro.");
        var other = invite ? null : await Pair(ticket, now, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (other is not null) await notifier.Changed(user, other);
        return await Read(user, ct);
    }

    async Task<string?> Pair(LobbyTicket player, DateTimeOffset now, CancellationToken ct)
    {
        player.ExpiresAt = now + QueueLease;
        var opponent = await Opponent(player, now, ct);
        if (opponent is null) return null;
        db.Tickets.Remove(player);
        db.Tickets.Remove(opponent);
        db.Matches.Add(matches.New(player.UserId, opponent.UserId, Rhythm.Find(player.Rhythm), now));
        return opponent.UserId;
    }

    async Task<LobbyTicket?> Opponent(LobbyTicket player, DateTimeOffset now, CancellationToken ct)
    {
        var candidates = await db.Tickets.Where(t => t.InviteCode == null && t.Rhythm == player.Rhythm
            && t.UserId != player.UserId && t.ExpiresAt > now).OrderBy(t => t.CreatedAt).ThenBy(t => t.UserId).ToListAsync(ct);
        if (candidates.Count == 0 || await seasons.At(now, ct) is not int season) return candidates.FirstOrDefault();
        var category = Rhythm.Find(player.Rhythm).Category;
        var ids = candidates.Select(t => t.UserId).Append(player.UserId).ToArray();
        var skills = await ratings.Load(category, season, ids, ct);
        var mmr = skills[player.UserId].State.Mmr;
        double Gap(LobbyTicket t) => Math.Abs(mmr - skills[t.UserId].State.Mmr);
        bool Eligible(LobbyTicket t)
        {
            var waited = now - (t.CreatedAt < player.CreatedAt ? t.CreatedAt : player.CreatedAt);
            return waited.TotalSeconds >= 90 || Gap(t) <= 100 + 5 * waited.TotalSeconds;
        }
        return candidates.Where(Eligible).MinBy(Gap);
    }

    public async Task<InviteDetails> Details(string user, string code, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var invite = code.Length != 48 ? null : await (
            from t in db.Tickets.AsNoTracking()
            where t.InviteCode == code && t.ExpiresAt > now
            join host in db.Users on t.UserId equals host.Id
            select new { host.DisplayName, host.AvatarId, t.UserId, t.Rhythm, t.ExpiresAt }).SingleOrDefaultAsync(ct);
        return invite is null ? throw new PlayException(410, "Convite inválido, expirado ou já utilizado.")
            : new(invite.DisplayName, AvatarUrls.For(invite.UserId, invite.AvatarId),
                Rhythm.Find(invite.Rhythm), invite.ExpiresAt, invite.UserId == user);
    }

    public async Task<LobbyView> Accept(string user, string code, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DbLock.Acquire(db, "lobby", ct);
        var now = clock.GetUtcNow();
        var invite = await db.Tickets.SingleOrDefaultAsync(t => t.InviteCode == code && t.ExpiresAt > now, ct)
            ?? throw new PlayException(410, "Convite inválido, expirado ou já utilizado.");
        if (invite.UserId == user) throw new PlayException(409, "Envie o link para outra pessoa.");
        if (await ActiveMatch(user, ct) is not null) throw new PlayException(409, "Você já está em uma partida.");
        await db.Tickets.Where(t => t.UserId == user).ExecuteDeleteAsync(ct);
        db.Tickets.Remove(invite);
        db.Matches.Add(matches.New(invite.UserId, user, Rhythm.Find(invite.Rhythm), now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await notifier.Changed(user, invite.UserId);
        return await Read(user, ct);
    }

    public async Task<LobbyView> Cancel(string user, bool invite, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DbLock.Acquire(db, "lobby", ct);
        await db.Tickets.Where(t => t.UserId == user && (t.InviteCode != null) == invite).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return await Read(user, ct);
    }

    public async Task Presence(string user, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DbLock.Acquire(db, "lobby", ct);
        var now = clock.GetUtcNow();
        var ticket = await db.Tickets.SingleOrDefaultAsync(t => t.UserId == user && t.InviteCode == null && t.ExpiresAt > now, ct);
        if (ticket is null) return;
        var other = await Pair(ticket, now, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (other is not null) await notifier.Changed(user, other);
    }
}
