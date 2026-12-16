using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monteverso.Infrastructure.Email;

namespace Monteverso.Platform.Accounts;

public static class AccountModule
{
    public static IServiceCollection AddAccountModule(this IServiceCollection services)
    {
        services.Configure<IdentityOptions>(options =>
        {
            options.SignIn.RequireConfirmedEmail = true;
            options.User.RequireUniqueEmail = true;
            // UserName is the already validated email, including valid characters such as apostrophes.
            options.User.AllowedUserNameCharacters = "";
            options.Lockout.AllowedForNewUsers = true;
        });
        services.AddOptions<AccountSiteOptions>().BindConfiguration("Site")
            .Validate(site => site.HasTrustedPublicUrl(),
                "Site:PublicUrl deve ser uma URL HTTPS absoluta (HTTP só em loopback), sem credenciais, consulta ou fragmento.")
            .ValidateOnStart();
        services.AddOptions<EmailOptions>().BindConfiguration("Email")
            .Validate(o => !string.IsNullOrWhiteSpace(o.Host) && o.Port is > 0 and <= 65535
                && !string.IsNullOrWhiteSpace(o.UserName) && !string.IsNullOrEmpty(o.Password)
                && MimeKit.MailboxAddress.TryParse(o.FromAddress, out _),
                "Configure o servidor, a porta, o usuário, a senha e o remetente SMTP antes de aceitar cadastros.")
            .ValidateOnStart();
        services.AddDataProtection();
        services.AddScoped<AccountChallengeService>();
        services.TryAddScoped<IAccountEmailSender, SmtpAccountEmailSender>();
        services.AddSingleton<AccountMailQueue>();
        services.AddHostedService<AccountMailWorker>();
        return services;
    }
}

internal sealed class AccountSiteOptions
{
    public string PublicUrl { get; set; } = "";

    public bool HasTrustedPublicUrl() =>
        Uri.TryCreate(PublicUrl, UriKind.Absolute, out var url) &&
        (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)) &&
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0;
}
