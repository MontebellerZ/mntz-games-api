using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Monteverso.Games;
using Monteverso.Games.Checkers;
using Monteverso.Games.Dixit;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Games;
using Monteverso.Platform.Lobby.Application;
using Monteverso.Platform.Matches.Application;
using Monteverso.Platform.Realtime;
using Monteverso.Platform.Ratings;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var unfilledLabels = new[] { "ConnectionStrings", "Email" }
    .SelectMany(section => config.GetSection(section).AsEnumerable())
    .Where(entry => entry.Value is { } value && Regex.IsMatch(value, @"\{\{[A-Z0-9_]+\}\}"))
    .Select(entry => entry.Key).Order().ToArray();
if (unfilledLabels.Length > 0)
    throw new InvalidOperationException("Substitua os labels de exemplo da configuração em: " + string.Join(", ", unfilledLabels)
        + ". Em desenvolvimento use appsettings.Development.json; em produção, variáveis de ambiente.");
var sql = new SqlConnectionStringBuilder(config.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Configure ConnectionStrings:DefaultConnection."));
if (!sql.IntegratedSecurity && string.IsNullOrEmpty(sql.Password))
    throw new InvalidOperationException("ConnectionStrings:DefaultConnection sem senha. Configure a conexão completa em appsettings.Development.json ou em ConnectionStrings__DefaultConnection.");
if (!Uri.TryCreate(config["Site:PublicUrl"], UriKind.Absolute, out var site) ||
    (site.Scheme != "https" && !(builder.Environment.IsDevelopment() && site.Scheme == "http" && site.IsLoopback)))
    throw new InvalidOperationException("Configure Site:PublicUrl com HTTPS (HTTP somente em desenvolvimento local).");
// Rate limits partition by the resolved client address, so only the reverse proxy may set it.
// Outside production the framework defaults apply: only loopback is trusted.
var forwarded = new ForwardedHeadersOptions {
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    ForwardLimit = 1
};
if (builder.Environment.IsProduction())
{
    var proxy = ParseProxyAddress(config["ReverseProxy:TrustedProxyIp"])
        ?? throw new InvalidOperationException("Configure ReverseProxy:TrustedProxyIp (variável ReverseProxy__TrustedProxyIp) com um único endereço IPv4 válido, o do container do proxy reverso. Em produção a API só aceita X-Forwarded-For e X-Forwarded-Proto desse endereço.");
    // Replace the loopback defaults; both lists empty would trust every sender.
    forwarded.KnownProxies.Clear();
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Add(proxy);
}

builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlServer(sql.ConnectionString));
var avatarDirectory = config["Storage:AvatarDirectory"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "avatars");
if (!Path.IsPathRooted(avatarDirectory))
    avatarDirectory = Path.Combine(builder.Environment.ContentRootPath, avatarDirectory);
builder.Services.AddSingleton<IAvatarStorage>(services =>
    new AvatarStorage(avatarDirectory, services.GetRequiredService<ILogger<AvatarStorage>>()));
builder.Services.AddIdentity<AppUser, IdentityRole>(o => {
    o.User.RequireUniqueEmail = true;
    o.SignIn.RequireConfirmedEmail = true;
    o.Password.RequiredLength = 8;
    o.Lockout.MaxFailedAccessAttempts = 6;
}).AddEntityFrameworkStores<AppDbContext>().AddDefaultTokenProviders();
builder.Services.ConfigureApplicationCookie(o => {
    o.Cookie.Name = "monteverso.session";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromDays(7);
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAccountModule();
builder.Services.AddSingleton(TimeProvider.System);
// Games: the only place that knows the concrete implementations. Every other component depends on IGame.
builder.Services.AddSingleton<IGame, CheckersGame>();
builder.Services.AddSingleton<IGame, DixitGame>();
builder.Services.AddSingleton<GameCatalog>();
builder.Services.AddScoped<IFavoriteGames, FavoriteGames>();
builder.Services.AddSingleton<IGameRandom, SystemGameRandom>();
builder.Services.AddScoped<LobbyService>();
builder.Services.AddScoped<MatchService>();
builder.Services.AddScoped<MatchRatings>();
builder.Services.AddScoped<ISeasons, Seasons>();
builder.Services.AddScoped<IRatingService, RatingService>();
builder.Services.AddSingleton<MatchNotifier>();
builder.Services.AddSingleton<PresenceTracker>();
builder.Services.AddHostedService<DeadlineWorker>();
builder.Services.AddControllers();
builder.Services.AddSignalR();
builder.Services.AddAuthorization();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<PlayExceptionHandler>();
builder.Services.AddRateLimiter(o => {
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("accounts", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
});
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 64 * 1024);

var app = builder.Build();
// Fail at startup, not on the first request, when a registered game is inconsistent.
app.Services.GetRequiredService<GameCatalog>();
app.UseForwardedHeaders(forwarded);
app.UseExceptionHandler();
app.Use(async (ctx, next) => {
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        ctx.Response.Headers.CacheControl = "no-store";
        if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
            && ctx.Request.Headers["X-Monteverso"] != "1")
        {
            await Results.Problem(statusCode: 403, detail: "Origem da operação não confirmada.").ExecuteAsync(ctx);
            return;
        }
    }
    if (ctx.Request.Path.StartsWithSegments("/hub") && ctx.Request.Headers.TryGetValue("Origin", out var origin)
        && origin != site.GetLeftPart(UriPartial.Authority))
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    await next(ctx);
});
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }))
    .AllowAnonymous().DisableRateLimiting();
app.MapGet("/api/health/db", async (AppDbContext db, HttpContext ctx, ILogger<AppDbContext> logger) => {
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
    timeout.CancelAfter(TimeSpan.FromSeconds(3));
    try
    {
        await db.Database.ExecuteSqlRawAsync("SELECT 1", timeout.Token);
        return Results.Ok(new { status = "ok" });
    }
    catch (Exception ex)
    {
        logger.LogWarning("Database health check failed ({ExceptionType}).", ex.GetType().Name);
        return Results.Json(new { status = "fail" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).AllowAnonymous().DisableRateLimiting();
app.MapControllers();
app.MapHub<GameHub>("/hub/game");
app.Run();

// Exactly one IPv4 address in dotted-decimal form; networks, lists, IPv6 and wildcard addresses are refused.
static IPAddress? ParseProxyAddress(string? text) =>
    IPAddress.TryParse(text, out var address) && address.AddressFamily == AddressFamily.InterNetwork
    && address.ToString() == text && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.Broadcast)
        ? address : null;
