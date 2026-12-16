using System.Threading.Channels;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace Monteverso.Platform.Accounts;

internal sealed record AccountMailRequest(string Email, AccountEmailKind Kind, string? UserId = null);

public sealed class AccountMailQueue
{
    private readonly Channel<AccountMailRequest> channel = Channel.CreateBounded<AccountMailRequest>(
        new BoundedChannelOptions(128) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    /// <summary>For <see cref="AccountEmailKind.EmailChange"/>, <paramref name="email"/> is the new address and <paramref name="userId"/> the requester.</summary>
    internal bool TryEnqueue(string email, AccountEmailKind kind, string? userId = null) =>
        channel.Writer.TryWrite(new AccountMailRequest(email, kind, userId));

    internal IAsyncEnumerable<AccountMailRequest> ReadAllAsync(CancellationToken stoppingToken) =>
        channel.Reader.ReadAllAsync(stoppingToken);
}

internal sealed class AccountMailWorker(
    AccountMailQueue queue,
    IServiceScopeFactory scopes,
    IOptions<AccountSiteOptions> site,
    ILogger<AccountMailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
                var change = request.Kind == AccountEmailKind.EmailChange;
                AppUser? user;
                if (change)
                {
                    // The code and the button go to the NEW address; one taken after the request was accepted gets nothing.
                    user = request.UserId is null ? null : await users.FindByIdAsync(request.UserId);
                    if (user is null || await users.FindByEmailAsync(request.Email) is not null) continue;
                }
                else
                {
                    user = await users.FindByEmailAsync(request.Email);
                    var confirmation = request.Kind == AccountEmailKind.Confirmation;
                    if (user?.Email is null || user.EmailConfirmed == confirmation) continue;
                }

                var address = change ? request.Email : user.Email!;
                var challenge = await scope.ServiceProvider.GetRequiredService<AccountChallengeService>()
                    .IssueAsync(user.Id, request.Kind, stoppingToken, change ? address : null);
                if (challenge is null)
                {
                    logger.LogInformation("Email de conta ({Purpose}) não reenviado: limite de reenvio ativo.", request.Kind);
                    continue;
                }

                var page = request.Kind switch
                {
                    AccountEmailKind.Confirmation => "confirm",
                    AccountEmailKind.EmailChange => "email-change",
                    _ => "reset"
                };
                var url = QueryHelpers.AddQueryString($"{site.Value.PublicUrl.TrimEnd('/')}/{page}", "token", challenge.LinkToken);
                var sender = scope.ServiceProvider.GetRequiredService<IAccountEmailSender>();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                await sender.SendAsync(address, request.Kind, challenge.Code, new Uri(url), deadline.Token);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException
                or MailKit.CommandException or MailKit.ProtocolException or MailKit.Security.AuthenticationException
                or System.Security.Authentication.AuthenticationException or OptionsValidationException
                or Microsoft.Data.SqlClient.SqlException or Microsoft.EntityFrameworkCore.DbUpdateException
                or System.Security.Cryptography.CryptographicException
                or OperationCanceledException or MimeKit.ParseException)
            {
                // SMTP exceptions can contain addresses or server output; never include a raw exception or link.
                logger.LogError("Email de conta ({Purpose}) não enviado ({ErrorType}); um novo pedido pode ser feito.",
                    request.Kind, ex.GetType().Name);
            }
        }
    }
}
