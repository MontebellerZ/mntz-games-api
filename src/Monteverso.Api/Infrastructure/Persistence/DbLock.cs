using Microsoft.EntityFrameworkCore;

namespace Monteverso.Infrastructure.Persistence;

internal static class DbLock
{
    // Called inside a transaction. Empty queues have no row to lock; two simultaneous
    // first entrants must still serialize the find-or-create operation.
    public static Task Acquire(AppDbContext db, string resource, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive',
                @LockOwner='Transaction', @LockTimeout=5000;
            IF @result < 0 THROW 51001, 'Matchmaking lock unavailable', 1;
            """, ct);
}
