using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;

namespace Monteverso.Platform.Lobby.Application;

/// <summary>Lobby changes shared by the lobby and by rematches. Callers hold the "lobby" lock.</summary>
public static class LobbyMembership
{
    /// <summary>Queue tickets and non-host memberships expire without lobby presence.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(90);

    /// <summary>Removes the users from the queue and from every room. Proposals they belong to dissolve and the other
    /// members go back to the queue; rooms they host close; rooms confirming the start cancel the confirmation.</summary>
    /// <returns>Every user whose lobby changed.</returns>
    public static async Task<IReadOnlySet<string>> Withdraw(AppDbContext db, IReadOnlyCollection<string> users,
        DateTimeOffset now, CancellationToken ct)
    {
        var ids = users.ToArray();
        var notify = new HashSet<string>(ids);
        var rooms = await db.Rooms.Include(r => r.Members).Where(r => r.Members.Any(m => ids.Contains(m.UserId))).ToListAsync(ct);
        foreach (var room in rooms)
        {
            notify.UnionWith(room.Members.Select(m => m.UserId));
            if (room.HostId is null)
            {
                await Requeue(db, room.Members.Select(m => m.UserId).Except(ids), now, ct);
                db.Rooms.Remove(room);
            }
            else if (ids.Contains(room.HostId)) db.Rooms.Remove(room);
            else
            {
                Remove(db, room, room.Members.Where(m => ids.Contains(m.UserId)));
                CancelCheck(room);
            }
        }
        await db.Tickets.Where(t => ids.Contains(t.UserId)).ExecuteDeleteAsync(ct);
        return notify;
    }

    /// <summary>Players returned from a proposal keep their original place and get a fresh lease.</summary>
    public static Task Requeue(AppDbContext db, IEnumerable<string> users, DateTimeOffset now, CancellationToken ct)
    {
        var ids = users.ToArray();
        return ids.Length == 0 ? Task.CompletedTask
            : db.Tickets.Where(t => ids.Contains(t.UserId)).ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, now + Lease), ct);
    }

    public static void Remove(AppDbContext db, LobbyRoom room, IEnumerable<RoomMember> members)
    {
        foreach (var member in members.ToList())
        {
            room.Members.Remove(member);
            db.RoomMembers.Remove(member);
        }
    }

    /// <summary>Back to gathering players: only the host stays ready.</summary>
    public static void CancelCheck(LobbyRoom room)
    {
        room.CheckDeadline = null;
        foreach (var member in room.Members) member.Ready = member.UserId == room.HostId;
    }
}
