using System.Data.Common;
using System.Net;
using System.Reflection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monteverso.Infrastructure.Persistence;
using Xunit;

namespace Monteverso.Integration;

/// <summary>Deadlocks and lock timeouts under load: retried, answered with 503 and never fatal to the host.</summary>
public sealed class DeadlockRetryTests
{
    /// <summary>SqlException has no public constructor; this builds one exactly as the driver does.</summary>
    internal static SqlException Sql(int number)
    {
        const BindingFlags Internal = BindingFlags.NonPublic | BindingFlags.Instance;
        var ctor = typeof(SqlError).GetConstructors(Internal).OrderByDescending(c => c.GetParameters().Length).First();
        var error = (SqlError)ctor.Invoke(ctor.GetParameters().Select(p => p.Name == "infoNumber" ? number
            : p.ParameterType == typeof(string) ? "teste"
            : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray());
        var errors = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true)!;
        typeof(SqlErrorCollection).GetMethod("Add", Internal)!.Invoke(errors, [error]);
        var create = typeof(SqlException).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Single(m => m.Name == "CreateException" && m.GetParameters().Select(p => p.ParameterType)
                .SequenceEqual([typeof(SqlErrorCollection), typeof(string)]));
        var sql = (SqlException)create.Invoke(null, [errors, "16.0"])!;
        Assert.Equal(number, sql.Number);
        return sql;
    }

    /// <summary>The shape EF Core produced in production: InvalidOperationException → DbUpdateException → SqlException.</summary>
    internal static Exception Wrapped(int number) =>
        new InvalidOperationException("An exception has been raised that is likely due to a transient failure.",
            new DbUpdateException("An error occurred while saving the entity changes.", Sql(number)));

    static AppDbContext Context() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlServer("Server=127.0.0.1,1;Database=Unused;User Id=teste;Password=teste").Options);

    [Fact]
    public async Task DeadlockVictimIsRetriedUntilItSucceeds()
    {
        await using var db = Context();
        var calls = 0;
        var result = await DbRetry.OnDeadlock(db, () => ++calls < 3 ? throw Wrapped(SqlErrors.Deadlock) : Task.FromResult("ok"),
            CancellationToken.None);
        Assert.Equal(("ok", 3), (result, calls));
    }

    [Fact]
    public async Task DeadlockRetryStopsAtTheLimit()
    {
        await using var db = Context();
        var calls = 0;
        var error = Wrapped(SqlErrors.Deadlock);
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DbRetry.OnDeadlock<int>(db, () => { calls++; throw error; }, CancellationToken.None));
        Assert.Same(error, thrown);
        Assert.Equal(DbRetry.Attempts, calls);
    }

    [Fact]
    public async Task LockTimeoutIsNotRetried()
    {
        await using var db = Context();
        var calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DbRetry.OnDeadlock<int>(db, () => { calls++; throw Wrapped(SqlErrors.LockUnavailable); }, CancellationToken.None));
        Assert.Equal(1, calls);
    }
}

public sealed partial class OnlineGameTests
{
    /// <summary>Fails the application lock of one match, as a deadlock or lock timeout would under load.</summary>
    sealed class MatchLockFailure : DbCommandInterceptor
    {
        volatile string? resource;
        int number;
        int failures;
        public int Failures => Volatile.Read(ref failures);

        public void Arm(string path, int sqlNumber)
        {
            number = sqlNumber;
            Interlocked.Exchange(ref failures, 0);
            resource = $"match:{MatchId(path)}";
        }

        public void Disarm() => resource = null;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (resource is { } target && command.CommandText.Contains("sp_getapplock")
                && command.Parameters.Cast<DbParameter>().Any(p => Equals(p.Value, target)))
            {
                Interlocked.Increment(ref failures);
                throw DeadlockRetryTests.Wrapped(number);
            }
            return ValueTask.FromResult(result);
        }
    }

    [Theory]
    [InlineData(1205, 3)]
    [InlineData(51001, 1)]
    public async Task WrappedDeadlockOrLockTimeoutAnswersTableBusy(int number, int attempts)
    {
        var failure = new MatchLockFailure();
        await using var host = await TestHost.StartAsync(s => s.AddDbContext<AppDbContext>(o => o.AddInterceptors(failure)));
        using var a = host.Client();
        using var b = host.Client();
        await TwoPlayers(host, a, b);
        var path = await Pair(a, b);
        failure.Arm(path, number);
        // Reads no longer take the match lock; actions still do.
        var problem = await Send(a, HttpMethod.Post, path + "/resign", status: (int)HttpStatusCode.ServiceUnavailable);
        Assert.Equal("Mesa ocupada. Atualize e tente novamente.", problem["detail"]!.GetValue<string>());
        Assert.Equal(attempts, failure.Failures);
        failure.Disarm();
        await Send(a, HttpMethod.Post, path + "/resign");
    }

    [Fact]
    public async Task WorkerSurvivesAFailingMatchAndStillSettlesTheRestOfTheBatch()
    {
        var failure = new MatchLockFailure();
        await using var host = await TestHost.StartAsync(s => s.AddDbContext<AppDbContext>(o => o.AddInterceptors(failure)));
        using var a = host.Client();
        using var b = host.Client();
        using var c = host.Client();
        using var d = host.Client();
        await TwoPlayers(host, a, b);
        await SignUp(host, c, "Carla");
        await SignUp(host, d, "Davi");
        // The failing match is created first, so its deadline comes first in the worker's batch.
        var failing = await Pair(a, b);
        var healthy = await Pair(c, d);
        failure.Arm(failing, SqlErrors.Deadlock);
        var db = host.Schema;
        Task<bool> Finished(string path)
        {
            var id = MatchId(path);
            return db.Matches.AsNoTracking().AnyAsync(m => m.Id == id && m.FinishedAt != null);
        }

        host.Clock.Advance(TimeSpan.FromSeconds(70));
        using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            while (!await Finished(healthy) || failure.Failures < 2 * DbRetry.Attempts)
                await Task.Delay(100, wait.Token);
        Assert.False(await Finished(failing));
        var lifetime = host.Factory!.Services.GetRequiredService<IHostApplicationLifetime>();
        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);

        failure.Disarm();
        using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            while (!await Finished(failing))
                await Task.Delay(100, wait.Token);
        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
    }
}
