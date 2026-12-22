namespace Monteverso.Platform.Accounts;

public sealed record StoredAvatar(Guid Id, string ContentType);

public interface IAvatarStorage
{
    Task<StoredAvatar> SaveAsync(ReadOnlyMemory<byte> content, string contentType, CancellationToken ct);
    string PathFor(StoredAvatar avatar);
    void Delete(StoredAvatar avatar);
}

public sealed class AvatarStorage(string directory, ILogger<AvatarStorage> logger) : IAvatarStorage
{
    private readonly string root = Path.GetFullPath(directory);

    public async Task<StoredAvatar> SaveAsync(ReadOnlyMemory<byte> content, string contentType, CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        var avatar = new StoredAvatar(Guid.NewGuid(), contentType);
        var path = PathFor(avatar);
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 81920, FileOptions.Asynchronous);
        try
        {
            await using (file) await file.WriteAsync(content, ct);
        }
        catch
        {
            Delete(avatar);
            throw;
        }
        return avatar;
    }

    public string PathFor(StoredAvatar avatar) => Path.Combine(root, $"{avatar.Id:N}{Extension(avatar.ContentType)}");

    public void Delete(StoredAvatar avatar)
    {
        try
        {
            File.Delete(PathFor(avatar));
        }
        catch (IOException exception)
        {
            logger.LogWarning(exception, "Não foi possível remover o arquivo de avatar {AvatarId}.", avatar.Id);
        }
        catch (UnauthorizedAccessException exception)
        {
            logger.LogWarning(exception, "Sem permissão para remover o arquivo de avatar {AvatarId}.", avatar.Id);
        }
    }

    private static string Extension(string contentType) => contentType switch
    {
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        ProfileImage.ContentType => ".webp",
        _ => throw new ArgumentOutOfRangeException(nameof(contentType), "Formato de avatar não suportado.")
    };
}

public static class AvatarUrls
{
    public static string? For(string userId, Guid? avatarId) =>
        avatarId is { } id ? $"/api/avatars/{Uri.EscapeDataString(userId)}/{id:D}" : null;

    public static string? BannerFor(string userId, Guid? bannerId) =>
        bannerId is { } id ? $"/api/banners/{Uri.EscapeDataString(userId)}/{id:D}" : null;

    public static string? BackgroundFor(string userId, Guid? backgroundId) =>
        backgroundId is { } id ? $"/api/backgrounds/{Uri.EscapeDataString(userId)}/{id:D}" : null;

}

/// <summary>Account profile and current URLs for its optional images.</summary>
public sealed record AccountProfileResponse(string Id, string? Email, string Name, string? AvatarUrl, string? BannerUrl,
    string? ProfileBackgroundColor, string? ProfileBackgroundUrl, int? ProfileBackgroundOpacity, bool IsAdmin);

public static class AccountProfile
{
    public static AccountProfileResponse From(AppUser user, bool isAdmin) => new(user.Id, user.Email, user.DisplayName,
        AvatarUrls.For(user.Id, user.AvatarId), AvatarUrls.BannerFor(user.Id, user.BannerId),
        user.ProfileBackgroundColor, AvatarUrls.BackgroundFor(user.Id, user.ProfileBackgroundId), user.ProfileBackgroundOpacity, isAdmin);
}
