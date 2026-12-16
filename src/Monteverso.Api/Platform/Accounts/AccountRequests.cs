using System.ComponentModel.DataAnnotations;
using System.Net.Mail;

namespace Monteverso.Platform.Accounts;

public class EmailRequest : IValidatableObject
{
    [Required, EmailAddress, StringLength(254)]
    public string Email { get; init; } = "";

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!IsValidAddress(Email))
            yield return new ValidationResult("Informe um endereço de email válido.", [nameof(Email)]);
    }

    internal static bool IsValidAddress(string? email) => email is not null && !email.Any(char.IsControl)
        && MailAddress.TryCreate(email, out var address) && address.Address == email;
}

public class PasswordRequest : EmailRequest
{
    [Required, StringLength(256)]
    public string Password { get; init; } = "";
}

public sealed class RegisterRequest : PasswordRequest
{
    [Required, StringLength(PlayerName.MaxLength)]
    public string Name { get; init; } = "";
}

public sealed class NameRequest
{
    [Required, StringLength(PlayerName.MaxLength)]
    public string Name { get; init; } = "";
}

/// <summary>New address (<see cref="EmailRequest.Email"/>) plus the current password of the signed-in account.</summary>
public sealed class EmailChangeRequest : PasswordRequest { }

/// <summary>Current and replacement passwords for the signed-in account.</summary>
public sealed record PasswordChangeRequest
{
    [Required, StringLength(256)]
    public string CurrentPassword { get; init; } = "";

    [Required, StringLength(256)]
    public string NewPassword { get; init; } = "";
}

/// <summary>Answer to an email challenge: the typed code (with the email) or the token of the email button.</summary>
public abstract class ChallengeRequest : IValidatableObject
{
    /// <summary>Required with <see cref="Code"/>; ignored with <see cref="Token"/>, which already identifies the account.</summary>
    [StringLength(254)]
    public string? Email { get; init; }

    /// <summary>False when the signed-in session already identifies the account.</summary>
    protected virtual bool RequiresEmail => true;
    /// <summary>6-digit code typed by the player.</summary>
    [StringLength(6)]
    public string? Code { get; init; }
    /// <summary>Token carried by the email button.</summary>
    [StringLength(128)]
    public string? Token { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if ((Code is null) == (Token is null))
            yield return new ValidationResult("Informe o código recebido por email.", [nameof(Code)]);
        else if (Code is { } code)
        {
            if (code.Length != 6 || !code.All(char.IsAsciiDigit))
                yield return new ValidationResult("O código deve ter 6 dígitos.", [nameof(Code)]);
            if (RequiresEmail && !EmailRequest.IsValidAddress(Email))
                yield return new ValidationResult("Informe um endereço de email válido.", [nameof(Email)]);
        }
    }
}

public sealed class ConfirmRequest : ChallengeRequest { }

public sealed class EmailChangeConfirmRequest : ChallengeRequest
{
    protected override bool RequiresEmail => false;
}

public sealed class ResetRequest : ChallengeRequest
{
    [Required, StringLength(256)]
    public string Password { get; init; } = "";
}
