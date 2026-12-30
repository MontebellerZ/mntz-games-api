namespace Monteverso.Infrastructure.Persistence;

public static class DbRetry
{
    public const int Attempts = 3;

    /// <summary>
    /// Runs a whole transactional unit of work (BeginTransaction, <see cref="DbLock"/>, reads, SaveChanges, Commit) again
    /// when SQL Server chose it as a deadlock victim. The victim's transaction is always rolled back, so repeating it is safe.
    /// Side effects outside the database (notifications) must happen after this call. Inside an outer transaction
    /// nothing is retried here: the owner of that transaction must repeat the whole unit.
    /// </summary>
    public static async Task<T> OnDeadlock<T>(AppDbContext db, Func<Task<T>> work, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await work();
            }
            catch (Exception ex) when (attempt < Attempts && db.Database.CurrentTransaction is null
                && SqlErrors.Has(ex, SqlErrors.Deadlock))
            {
                // Entities changed by the failed attempt were never saved; reload everything from the database.
                db.ChangeTracker.Clear();
                // Real time on purpose: the jitter only spreads the competing transactions apart.
                await Task.Delay(TimeSpan.FromMilliseconds(attempt * 50 + Random.Shared.Next(50)), ct);
            }
        }
    }
}
