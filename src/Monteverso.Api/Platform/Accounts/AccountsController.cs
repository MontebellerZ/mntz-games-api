using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Monteverso.Platform.Accounts;

[ApiController]
[AllowAnonymous]
[Route("api/accounts")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class AccountsController(UserManager<AppUser> users, SignInManager<AppUser> signIn,
    AccountMailQueue mail, AccountChallengeService challenges, ILogger<AccountsController> logger) : ControllerBase
{
    [HttpGet("me")]
    public async Task<IActionResult> Me()
    {
        var user = await users.GetUserAsync(User);
        return user is null ? Problem(statusCode: 401, title: "Sessão não encontrada.") : Ok(Profile(user));
    }

    [HttpPost("register"), EnableRateLimiting("accounts")]
    public async Task<IActionResult> Register(RegisterRequest request)
    {
        var name = PlayerName.Normalize(request.Name);
        if (name is null) return InvalidName();
        // The answer depends only on the name, never on whether the email already has an account.
        if (await NameTaken(name, null)) return NameConflict();

        var user = new AppUser { Email = request.Email, UserName = request.Email, DisplayName = name };
        IdentityResult result;
        try
        {
            result = await users.CreateAsync(user, request.Password);
        }
        catch (DbUpdateException)
        {
            // Concurrent registration can hit a unique index after the validation checks pass.
            if (await users.FindByEmailAsync(request.Email) is not null) return Enqueue(request.Email, AccountEmailKind.Confirmation);
            if (await NameTaken(name, null)) return NameConflict();
            throw;
        }

        if (!result.Succeeded && !result.Errors.All(e => e.Code is "DuplicateEmail" or "DuplicateUserName"))
            return PasswordOrInvalid(result, "Não foi possível cadastrar esses dados.");

        return Enqueue(request.Email, AccountEmailKind.Confirmation);
    }

    [HttpPost("name"), EnableRateLimiting("accounts")]
    public async Task<IActionResult> Rename(NameRequest request)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Problem(statusCode: 401, title: "Sessão não encontrada.");
        var name = PlayerName.Normalize(request.Name);
        if (name is null) return InvalidName();
        if (name == user.DisplayName) return Ok(Profile(user));
        if (await NameTaken(name, user.Id)) return NameConflict();

        user.DisplayName = name;
        try
        {
            if (!(await users.UpdateAsync(user)).Succeeded)
                return Problem(statusCode: 409, title: "Não foi possível salvar o nome.", detail: "Tente novamente.");
        }
        catch (DbUpdateException)
        {
            return NameConflict();
        }
        return Ok(Profile(user));
    }

    /// <summary>Asks to move the account to a new address; the code and button go to that address.</summary>
    [HttpPost("email"), EnableRateLimiting("accounts")]
    public async Task<IActionResult> ChangeEmail(EmailChangeRequest request)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Problem(statusCode: 401, title: "Sessão não encontrada.");

        var check = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (check.IsLockedOut)
            return Problem(statusCode: 429, title: "Muitas tentativas.", detail: "Aguarde alguns minutos e tente novamente.");
        if (!check.Succeeded)
            return Problem(statusCode: 400, title: "Senha atual incorreta.", detail: "Confirme a sua senha para trocar o email.");
        if (users.NormalizeEmail(request.Email) == user.NormalizedEmail)
            return Problem(statusCode: 400, title: "Esse já é o seu email atual.");
        // Only revealed after the current password is verified (failures count toward the lockout).
        if (await users.FindByEmailAsync(request.Email) is not null)
            return Problem(statusCode: 409, title: "Esse email já está vinculado a outra conta.");

        return Enqueue(request.Email, AccountEmailKind.EmailChange, user.Id);
    }

    /// <summary>
    /// Applies the pending address change. The typed code needs the session; the email button works anywhere,
    /// because the token itself identifies the account.
    /// </summary>
    [HttpPost("email/confirm"), EnableRateLimiting("accounts")]
    public async Task<IActionResult> ConfirmEmailChange(EmailChangeConfirmRequest request)
    {
        var ct = HttpContext.RequestAborted;
        var session = await users.GetUserAsync(User);
        AppUser? user;
        ChallengeOwner? consumed;
        if (request.Token is { } link)
        {
            var owner = await challenges.FindLinkOwnerAsync(AccountEmailKind.EmailChange, link, ct);
            user = owner is null ? null : await users.FindByIdAsync(owner.UserId);
            if (owner is null || user is null) return InvalidChallenge(request, AccountEmailKind.EmailChange);
            // A repeated click (or a mail scanner that opened the link first) still reports success.
            if (owner.Target is { } done && users.NormalizeEmail(done) == user.NormalizedEmail) return await EmailChanged(user, session);
            consumed = await challenges.ConsumeLinkAsync(user.Id, AccountEmailKind.EmailChange, link, ct);
        }
        else
        {
            if (session is null) return Problem(statusCode: 401, title: "Sessão não encontrada.");
            user = session;
            consumed = await challenges.ConsumeCodeAsync(user.Id, AccountEmailKind.EmailChange, request.Code!, ct);
        }
        if (consumed?.Target is not { } target) return InvalidChallenge(request, AccountEmailKind.EmailChange);

        user.Email = target;
        user.UserName = target;
        user.EmailConfirmed = true;
        user.SecurityStamp = Guid.NewGuid().ToString();
        try
        {
            var result = await users.UpdateAsync(user);
            if (!result.Succeeded)
                return result.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName") ? EmailConflict() :
                    InvalidChallenge(request, AccountEmailKind.EmailChange);
        }
        catch (DbUpdateException)
        {
            return EmailConflict();
        }

        // Pending reset or confirmation emails were addressed to the previous email.
        await challenges.RevokeOthersAsync(user.Id, AccountEmailKind.EmailChange, ct);
        return await EmailChanged(user, session);
    }

    /// <summary>Changes the signed-in player's password after verifying the current password.</summary>
    [HttpPost("password"), EnableRateLimiting("accounts")]
    public async Task<IActionResult> ChangePassword(PasswordChangeRequest request)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Problem(statusCode: 401, title: "Sessão não encontrada.");

        var check = await signIn.CheckPasswordSignInAsync(user, request.CurrentPassword, lockoutOnFailure: true);
        if (check.IsLockedOut)
            return Problem(statusCode: 429, title: "Muitas tentativas.", detail: "Aguarde alguns minutos e tente novamente.");
        if (!check.Succeeded)
            return Problem(statusCode: 400, title: "Senha atual incorreta.", detail: "Confirme a sua senha para alterá-la.");
        if (await users.CheckPasswordAsync(user, request.NewPassword))
            return Problem(statusCode: 400, title: "Escolha uma senha diferente da atual.");

        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded) return PasswordOrInvalid(result, "Não foi possível alterar a senha.");

        await challenges.RevokeAllAsync(user.Id, HttpContext.RequestAborted);
        await signIn.RefreshSignInAsync(user);
        return NoContent();
    }

    [HttpPost("login"), EnableRateLimiting("accounts")]
    public async Task<IActionResult> Login(PasswordRequest request)
    {
        var user = await users.FindByEmailAsync(request.Email);
        var result = user is null ? Microsoft.AspNetCore.Identity.SignInResult.Failed :
            await signIn.PasswordSignInAsync(user, request.Password, isPersistent: false, lockoutOnFailure: true);
        if (result.Succeeded) return Ok(AccountProfile.From(user!, await users.IsInRoleAsync(user!, "Admin")));

        // Unknown, unconfirmed and locked accounts skip Identity's expensive password verification.
        if (user is null || result.IsNotAllowed || result.IsLockedOut)
            users.PasswordHasher.HashPassword(user ?? new AppUser(), request.Password);
        return Problem(statusCode: 401, title: "Não foi possível entrar.",
            detail: "Confira o email, a senha e a confirmação da conta, ou tente novamente mais tarde.");
    }

    [HttpPost("logout"), EnableRateLimiting("accounts")]
    public async Task<IActionResult> Logout()
    {
        await signIn.SignOutAsync();
        return NoContent();
    }

    [HttpPost("confirm"), EnableRateLimiting("accounts")]
    public async Task<IActionResult> Confirm(ConfirmRequest request)
    {
        var user = await FindChallengeUser(request, AccountEmailKind.Confirmation);
        // A repeated click on the email button (or a mail scanner that opened it first) still reports success.
        if (request.Token is not null && user is { EmailConfirmed: true }) return NoContent();
        if (user is null || user.EmailConfirmed || !await ConsumeChallenge(user, request, AccountEmailKind.Confirmation))
            return InvalidChallenge(request, AccountEmailKind.Confirmation);

        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        return (await users.ConfirmEmailAsync(user, token)).Succeeded ? NoContent() : InvalidChallenge(request, AccountEmailKind.Confirmation);
    }

    [HttpPost("resend"), EnableRateLimiting("accounts")]
    public IActionResult Resend(EmailRequest request) => Enqueue(request.Email, AccountEmailKind.Confirmation);

    [HttpPost("forgot"), EnableRateLimiting("accounts")]
    public IActionResult Forgot(EmailRequest request) => Enqueue(request.Email, AccountEmailKind.PasswordReset);

    [HttpPost("reset"), EnableRateLimiting("accounts")]
    public async Task<IActionResult> Reset(ResetRequest request)
    {
        var user = await FindChallengeUser(request, AccountEmailKind.PasswordReset);

        // Weak passwords are rejected before the code is checked, so they never spend an attempt.
        var errors = new List<IdentityError>();
        foreach (var validator in users.PasswordValidators)
        {
            var check = await validator.ValidateAsync(users, user ?? new AppUser { Email = request.Email }, request.Password);
            errors.AddRange(check.Errors);
        }
        if (errors.Count > 0) return PasswordOrInvalid(IdentityResult.Failed([.. errors]), InvalidChallengeTitle);

        if (user is null || !user.EmailConfirmed || !await ConsumeChallenge(user, request, AccountEmailKind.PasswordReset))
            return InvalidChallenge(request, AccountEmailKind.PasswordReset);

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, token, request.Password);
        if (result.Succeeded) return NoContent();
        return PasswordOrInvalid(result, InvalidChallengeTitle);
    }

    private IActionResult Enqueue(string email, AccountEmailKind kind, string? userId = null)
    {
        if (mail.TryEnqueue(email, kind, userId))
            return Accepted(new { message = "Se aplicável, enviaremos um email. Se não chegar, confira o spam ou solicite o reenvio." });
        logger.LogWarning("Fila de email de conta cheia ({Purpose}); solicitação não agendada.", kind);
        return Problem(statusCode: 503, title: "Envio temporariamente indisponível.",
            detail: "Aguarde e solicite o email novamente.");
    }

    private IActionResult PasswordOrInvalid(IdentityResult result, string title)
    {
        var requirements = result.Errors.Select(e => e.Code switch
        {
            "PasswordTooShort" => $"Use pelo menos {users.Options.Password.RequiredLength} caracteres.",
            "PasswordRequiresDigit" => "Inclua um número.",
            "PasswordRequiresLower" => "Inclua uma letra minúscula.",
            "PasswordRequiresUpper" => "Inclua uma letra maiúscula.",
            "PasswordRequiresNonAlphanumeric" => "Inclua um caractere especial.",
            "PasswordRequiresUniqueChars" => $"Inclua pelo menos {users.Options.Password.RequiredUniqueChars} caracteres distintos.",
            _ => null
        }).OfType<string>().ToArray();
        return requirements.Length == 0 ? Problem(statusCode: 400, title: title) :
            Problem(statusCode: 400, title: "A senha não atende aos requisitos.", detail: string.Join(" ", requirements));
    }

    private const string InvalidChallengeTitle = "Código ou link inválido ou expirado.";

    private async Task<AppUser?> FindChallengeUser(ChallengeRequest request, AccountEmailKind purpose) =>
        request.Token is { } link
            ? await challenges.FindLinkOwnerAsync(purpose, link, HttpContext.RequestAborted) is { } owner ? await users.FindByIdAsync(owner.UserId) : null
            : await users.FindByEmailAsync(request.Email!);

    private async Task<bool> ConsumeChallenge(AppUser user, ChallengeRequest request, AccountEmailKind purpose) =>
        (request.Token is { } link
            ? await challenges.ConsumeLinkAsync(user.Id, purpose, link, HttpContext.RequestAborted)
            : await challenges.ConsumeCodeAsync(user.Id, purpose, request.Code!, HttpContext.RequestAborted)) is not null;

    // The name column is case-insensitive, so this comparison is too.
    private Task<bool> NameTaken(string name, string? exceptUserId) =>
        users.Users.AnyAsync(u => u.DisplayName == name && u.Id != exceptUserId, HttpContext.RequestAborted);

    private ObjectResult InvalidName() => Problem(statusCode: 400, title: "Nome de jogador inválido.",
        detail: $"Use de 1 a {PlayerName.MaxLength} caracteres, sem caracteres de controle ou invisíveis.");

    private ObjectResult NameConflict() => Problem(statusCode: 409, title: "Esse nome de jogador já está em uso.",
        detail: "Escolha outro nome.");

    private ObjectResult EmailConflict() => Problem(statusCode: 409, title: "Esse email já está em uso.",
        detail: "Outra conta passou a usar este endereço. Peça a troca novamente com outro email.");

    /// <summary>Signed-in owner gets a refreshed session and the new profile; anyone else (e.g. another device) just gets confirmation.</summary>
    private async Task<IActionResult> EmailChanged(AppUser user, AppUser? session)
    {
        if (session?.Id != user.Id) return NoContent();
        await signIn.RefreshSignInAsync(user);
        return Ok(Profile(user));
    }

    private IActionResult InvalidChallenge(ChallengeRequest request, AccountEmailKind kind) => request.Token is not null
        ? Problem(statusCode: 400, title: "Link inválido ou expirado.",
            detail: "Este link expirou, já foi usado ou foi substituído por um email mais recente. Peça um novo código para continuar.")
        : Problem(statusCode: 400, title: "Código inválido ou expirado.",
            detail: "Código inválido ou expirado. Confira o código do email mais recente ou peça um novo; após 5 tentativas erradas, é preciso pedir outro."
                + (kind == AccountEmailKind.Confirmation ? " Se o email já foi confirmado, é só entrar." : ""));

    private AccountProfileResponse Profile(AppUser user) => AccountProfile.From(user, User.IsInRole("Admin"));
}
