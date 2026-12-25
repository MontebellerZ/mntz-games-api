using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Matches.Application;
using Xunit;

namespace Monteverso.Integration;

public sealed partial class OnlineGameTests
{
    sealed class BlockingConnectionInterceptor : DbConnectionInterceptor
    {
        public int Attempts { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Attempts++;
            Started.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            finally
            {
                Cancelled.SetResult();
            }
            return result;
        }
    }

    static WebApplicationFactory<AppDbContext> HealthHost(BlockingConnectionInterceptor? interceptor = null) =>
        new WebApplicationFactory<AppDbContext>().WithWebHostBuilder(b => {
            b.UseEnvironment("Development");
            b.UseSetting("ConnectionStrings:DefaultConnection",
                "Server=127.0.0.1,1;Database=HealthTest;User Id=teste;Password=" + Guid.NewGuid().ToString("N"));
            b.UseSetting("Site:PublicUrl", "http://localhost:5173");
            b.UseSetting("Email:Host", "smtp.monteverso.invalid");
            b.UseSetting("Email:UserName", "testes@monteverso.invalid");
            b.UseSetting("Email:Password", Guid.NewGuid().ToString("N"));
            b.UseSetting("Email:FromAddress", "testes@monteverso.invalid");
            b.ConfigureServices(s => {
                s.AddDataProtection().UseEphemeralDataProtectionProvider();
                s.Configure<RateLimiterOptions>(options =>
                    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
                        RateLimitPartition.GetFixedWindowLimiter("all", _ => new FixedWindowRateLimiterOptions {
                            PermitLimit = 0, Window = TimeSpan.FromMinutes(1)
                        })));
                foreach (var worker in s.Where(d => d.ImplementationType == typeof(DeadlineWorker)).ToList())
                    s.Remove(worker);
                if (interceptor != null)
                    s.AddDbContext<AppDbContext>(options => options.AddInterceptors(interceptor));
            });
        });

    static async Task AssertHealth(HttpClient client, string path, HttpStatusCode expectedStatus, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Origin", "https://unrelated.example");
        using var response = await client.SendAsync(request);
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(body, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task HealthDoesNotAccessDatabase()
    {
        var interceptor = new BlockingConnectionInterceptor();
        using var app = HealthHost(interceptor);
        using var client = app.CreateClient();
        await AssertHealth(client, "/api/health", HttpStatusCode.OK, """{"status":"ok"}""");
        Assert.Equal(0, interceptor.Attempts);
    }

    [Fact]
    public async Task DatabaseHealthSucceedsWithAvailableSqlServer()
    {
        await using var host = await TestHost.StartAsync();
        using var client = host.Factory!.CreateClient();
        await AssertHealth(client, "/api/health/db", HttpStatusCode.OK, """{"status":"ok"}""");
    }

    [Fact]
    public async Task DatabaseHealthHidesConnectionErrors()
    {
        using var app = HealthHost();
        using var client = app.CreateClient();
        await AssertHealth(client, "/api/health/db", HttpStatusCode.ServiceUnavailable, """{"status":"fail"}""");
    }

    [Fact]
    public async Task DatabaseHealthCancelsSlowConnection()
    {
        var interceptor = new BlockingConnectionInterceptor();
        using var app = HealthHost(interceptor);
        using var client = app.CreateClient();
        var elapsed = Stopwatch.StartNew();
        await AssertHealth(client, "/api/health/db", HttpStatusCode.ServiceUnavailable, """{"status":"fail"}""");
        Assert.Equal(1, interceptor.Attempts);
        Assert.InRange(elapsed.Elapsed, TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(8));
    }

    [Fact]
    public async Task DatabaseHealthCancelsWhenClientDisconnects()
    {
        var interceptor = new BlockingConnectionInterceptor();
        using var app = HealthHost(interceptor);
        using var client = app.CreateClient();
        using var cancellation = new CancellationTokenSource();
        var request = client.GetAsync("/api/health/db", cancellation.Token);
        await interceptor.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        await interceptor.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }
}
