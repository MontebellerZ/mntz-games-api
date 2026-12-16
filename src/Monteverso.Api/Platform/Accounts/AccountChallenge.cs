using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Monteverso.Infrastructure.Persistence;

namespace Monteverso.Platform.Accounts;

/// <summary>Active email challenge (6-digit code + link token) for one user and purpose.</summary>
public sealed class AccountChallenge
{
    public required string UserId { get; set; }
    public AccountEmailKind Purpose { get; set; }
    public Guid Stamp { get; set; }
    /// <summary>Protected 6-digit code; null once the challenge is used.</summary>
    public string? Secret { get; set; }
    /// <summary>SHA-256 of the link token, so the email button finds the account without carrying the address.</summary>
    public byte[]? LinkHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset SentAt { get; set; }
    public DateTimeOffset WindowStartedAt { get; set; }
    public int SentInWindow { get; set; }
    /// <summary>New address awaiting confirmation; only set for <see cref="AccountEmailKind.EmailChange"/>.</summary>
    public string? Target { get; set; }
}

public sealed record IssuedChallenge(string Code, string LinkToken);

/// <summary>Account that owns a challenge and the new address it was issued for, if any.</summary>
public sealed record ChallengeOwner(string UserId, string? Target);

public sealed class AccountChallengeService(AppDbContext db, TimeProvider clock, IDataProtectionProvider protection)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    public const int MaxAttempts = 5;
    public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);
    public const int MaxSendsPerHour = 5;

    private readonly IDataProtector protector = protection.CreateProtector("Monteverso.Accounts.Challenge.v2");

    /// <summary>Replaces any previous challenge. Returns null while the resend limits are active.</summary>
    public async Task<IssuedChallenge?> IssueAsync(string userId, AccountEmailKind purpose, CancellationToken ct, string? target = null)
    {
        var now = clock.GetUtcNow();
        var challenge = await db.AccountChallenges.FindAsync([userId, purpose], ct);
        if (challenge is null)
        {
            challenge = new AccountChallenge { UserId = userId, Purpose = purpose, WindowStartedAt = now };
            db.AccountChallenges.Add(challenge);
        }
        else
        {
            if (now - challenge.SentAt < ResendCooldown) return null;
            if (now - challenge.WindowStartedAt >= TimeSpan.FromHours(1))
            {
                challenge.WindowStartedAt = now;
                challenge.SentInWindow = 0;
            }
            if (challenge.SentInWindow >= MaxSendsPerHour) return null;
        }

        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        challenge.Stamp = Guid.NewGuid();
        challenge.Secret = protector.Protect(code);
        challenge.LinkHash = HashLink(token);
        challenge.ExpiresAt = now + Lifetime;
        challenge.Attempts = 0;
        challenge.SentAt = now;
        challenge.SentInWindow++;
        challenge.Target = target;
        await db.SaveChangesAsync(ct);
        return new IssuedChallenge(code, token);
    }

    /// <summary>Owner of the challenge whose link carries <paramref name="token"/>, even if it was already used or expired.</summary>
    public Task<ChallengeOwner?> FindLinkOwnerAsync(AccountEmailKind purpose, string token, CancellationToken ct)
    {
        var hash = HashLink(token);
        return db.AccountChallenges.AsNoTracking().Where(c => c.Purpose == purpose && c.LinkHash == hash)
            .Select(c => new ChallengeOwner(c.UserId, c.Target)).FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Consumes the challenge through its email button, unless it expired, was used or burned by wrong codes.
    /// Returns the consumed challenge (with the target it was issued for), or null when it is no longer valid.
    /// </summary>
    public async Task<ChallengeOwner?> ConsumeLinkAsync(string userId, AccountEmailKind purpose, string token, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var hash = HashLink(token);
        var consumed = await db.AccountChallenges.Where(c => c.UserId == userId && c.Purpose == purpose && c.LinkHash == hash
                && c.Secret != null && c.Attempts < MaxAttempts && c.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Secret, (string?)null), ct) == 1;
        // The link hash is unique to one issue, so a replaced challenge can never leak another target here.
        return consumed ? await FindLinkOwnerAsync(purpose, token, ct) : null;
    }

    /// <summary>
    /// Counts one attempt atomically, then consumes the challenge if the code matches.
    /// At most <see cref="MaxAttempts"/> comparisons happen per challenge, even with concurrent requests.
    /// </summary>
    public async Task<ChallengeOwner?> ConsumeCodeAsync(string userId, AccountEmailKind purpose, string code, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var challenge = await db.AccountChallenges.AsNoTracking()
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Purpose == purpose, ct);
        if (challenge?.Secret is not { } secret || challenge.ExpiresAt <= now || challenge.Attempts >= MaxAttempts)
            return null;

        var stamp = challenge.Stamp;
        var current = db.AccountChallenges.Where(c => c.UserId == userId && c.Purpose == purpose
            && c.Stamp == stamp && c.Secret != null);
        var reserved = await current.Where(c => c.Attempts < MaxAttempts && c.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Attempts, c => c.Attempts + 1), ct);
        if (reserved == 0 || !Matches(secret, code)) return null;

        return await current.ExecuteUpdateAsync(s => s.SetProperty(c => c.Secret, (string?)null), ct) == 1
            ? new ChallengeOwner(userId, challenge.Target)
            : null;
    }

    /// <summary>Invalidates the pending codes and buttons of every other purpose, e.g. after the address changed.</summary>
    public Task RevokeOthersAsync(string userId, AccountEmailKind keep, CancellationToken ct) =>
        db.AccountChallenges.Where(c => c.UserId == userId && c.Purpose != keep && c.Secret != null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Secret, (string?)null), ct);

    public Task RevokeAllAsync(string userId, CancellationToken ct) =>
        db.AccountChallenges.Where(c => c.UserId == userId && c.Secret != null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Secret, (string?)null), ct);

    private bool Matches(string secret, string code)
    {
        string expected;
        try { expected = protector.Unprotect(secret); }
        catch (CryptographicException) { return false; }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(code));
    }

    private static byte[] HashLink(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
