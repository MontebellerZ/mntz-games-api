using Microsoft.Data.SqlClient;

namespace Monteverso.Infrastructure.Persistence;

public static class SqlErrors
{
    public const int Deadlock = 1205;
    /// <summary>Raised by <see cref="DbLock"/> when the application lock is not granted in time.</summary>
    public const int LockUnavailable = 51001;

    /// <summary>
    /// Whether any <see cref="SqlException"/> in the chain carries one of <paramref name="numbers"/>. EF Core wraps SQL
    /// failures (DbUpdateException, and InvalidOperationException for transient errors), so the direct type is not enough.
    /// </summary>
    public static bool Has(Exception? error, params int[] numbers)
    {
        for (; error is not null; error = error.InnerException)
            if (error is SqlException sql && sql.Errors.Cast<SqlError>().Any(e => numbers.Contains(e.Number)))
                return true;
        return false;
    }
}
