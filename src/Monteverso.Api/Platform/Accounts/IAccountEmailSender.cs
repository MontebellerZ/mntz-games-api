namespace Monteverso.Platform.Accounts;

public enum AccountEmailKind { Confirmation, PasswordReset, EmailChange }

public interface IAccountEmailSender
{
    Task SendAsync(string recipient, AccountEmailKind kind, string code, Uri link, CancellationToken cancellationToken);
}
