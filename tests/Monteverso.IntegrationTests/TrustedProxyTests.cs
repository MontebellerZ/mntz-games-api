using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Matches.Application;
using Xunit;

namespace Monteverso.Integration;

/// <summary>In production only the configured reverse proxy may set the client address and scheme.</summary>
public sealed class TrustedProxyTests
{
    const string Caddy = "172.18.0.3";

    /// <summary>
    /// Sets the TCP peer from <c>X-Test-Peer</c> before the application pipeline and reports what the
    /// application saw after <c>UseForwardedHeaders</c>.
    /// </summary>
    sealed class PeerFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => {
            app.Use((ctx, inner) => {
                if (ctx.Request.Headers.TryGetValue("X-Test-Peer", out var peer))
                    ctx.Connection.RemoteIpAddress = IPAddress.Parse(peer.ToString());
                ctx.Response.OnStarting(() => {
                    ctx.Response.Headers["X-Test-Client"] = ctx.Connection.RemoteIpAddress?.ToString();
                    ctx.Response.Headers["X-Test-Scheme"] = ctx.Request.Scheme;
                    ctx.Response.Headers["X-Test-Host"] = ctx.Request.Host.ToString();
                    ctx.Response.Headers["X-Test-PathBase"] = ctx.Request.PathBase.ToString();
                    return Task.CompletedTask;
                });
                return inner(ctx);
            });
            next(app);
        };
    }

    /// <summary>A host that never opens the database: the server name is unresolvable and the deadline worker is removed.</summary>
    static WebApplicationFactory<AppDbContext> Host(string environment, string trustedProxy) =>
        new WebApplicationFactory<AppDbContext>().WithWebHostBuilder(b => {
            b.UseEnvironment(environment);
            b.UseSetting("ConnectionStrings:DefaultConnection",
                "Server=sql.monteverso.invalid;Database=Monteverso;User Id=teste;Password=" + Guid.NewGuid().ToString("N"));
            b.UseSetting("Site:PublicUrl", environment == "Production" ? "https://jogos.monteverso.invalid" : "http://localhost:5173");
            b.UseSetting("Email:Host", "smtp.monteverso.invalid");
            b.UseSetting("Email:UserName", "testes@monteverso.invalid");
            b.UseSetting("Email:Password", Guid.NewGuid().ToString("N"));
            b.UseSetting("Email:FromAddress", "testes@monteverso.invalid");
            b.UseSetting("ReverseProxy:TrustedProxyIp", trustedProxy);
            b.ConfigureServices(s => {
                s.AddDataProtection().UseEphemeralDataProtectionProvider();
                foreach (var worker in s.Where(d => d.ImplementationType == typeof(DeadlineWorker)).ToList())
                    s.Remove(worker);
                s.AddSingleton<IStartupFilter, PeerFilter>();
            });
        });

    static async Task<(string Client, string Scheme, string Host, string PathBase)> Resolve(
        WebApplicationFactory<AppDbContext> app, string peer, string forwardedFor)
    {
        using var client = app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("X-Test-Peer", peer);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "atacante.invalid");
        request.Headers.Add("X-Forwarded-Prefix", "/atacante");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string Header(string name) => string.Join(',', response.Headers.GetValues(name));
        return (Header("X-Test-Client"), Header("X-Test-Scheme"), Header("X-Test-Host"), Header("X-Test-PathBase"));
    }

    [Theory]
    [InlineData(Caddy, "203.0.113.9", "203.0.113.9", "https")]
    // Kestrel on a dual-mode socket reports IPv4 peers as IPv4-mapped IPv6 addresses.
    [InlineData("::ffff:" + Caddy, "203.0.113.9", "203.0.113.9", "https")]
    // ForwardLimit = 1: only the entry appended by the trusted proxy counts, not what the client sent before it.
    [InlineData(Caddy, "198.51.100.7, 203.0.113.9", "203.0.113.9", "https")]
    // Neighbors on the Docker network and the framework's loopback defaults are not trusted.
    [InlineData("172.18.0.4", "203.0.113.9", "172.18.0.4", "http")]
    [InlineData("127.0.0.1", "203.0.113.9", "127.0.0.1", "http")]
    [InlineData("::1", "203.0.113.9", "::1", "http")]
    public async Task ProductionTrustsOnlyTheConfiguredProxy(string peer, string forwardedFor, string client, string scheme)
    {
        using var app = Host("Production", Caddy);
        var seen = await Resolve(app, peer, forwardedFor);
        Assert.Equal((client, scheme, "localhost", ""), seen);
    }

    [Fact]
    public async Task DevelopmentKeepsTrustingLoopbackWithoutTheSetting()
    {
        using var app = Host("Development", "");
        Assert.Equal(("203.0.113.9", "https", "localhost", ""), await Resolve(app, "127.0.0.1", "203.0.113.9"));
        Assert.Equal(("172.18.0.4", "http", "localhost", ""), await Resolve(app, "172.18.0.4", "203.0.113.9"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("caddy")]
    [InlineData("172.18.0.0/16")]
    [InlineData("172.18.0.3,172.18.0.4")]
    [InlineData(" 172.18.0.3")]
    [InlineData("172.18.3")]
    [InlineData("0.0.0.0")]
    [InlineData("255.255.255.255")]
    [InlineData("::ffff:172.18.0.3")]
    [InlineData("fd00::3")]
    public void ProductionRefusesToStartWithoutASingleValidProxyAddress(string value)
    {
        using var app = Host("Production", value);
        var error = Assert.ThrowsAny<Exception>(() => app.CreateClient()).ToString();
        Assert.Contains("ReverseProxy__TrustedProxyIp", error);
        if (value.Trim().Length > 0) Assert.DoesNotContain(value.Trim(), error);
    }
}
