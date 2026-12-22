using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Monteverso.Platform.Accounts;

[ApiController, AllowAnonymous, Route("api")]
public sealed class AvatarsController(UserManager<AppUser> users, IAvatarStorage storage) : ControllerBase
{
    [HttpGet("avatars/{userId}/{avatarId:guid}")]
    public Task<IActionResult> Get(string userId, Guid avatarId, CancellationToken ct) =>
        Read(userId, avatarId, false, ct);

    [HttpGet("banners/{userId}/{bannerId:guid}")]
    [EndpointSummary("Returns the current profile banner.")]
    public Task<IActionResult> GetBanner(string userId, Guid bannerId, CancellationToken ct) =>
        Read(userId, bannerId, true, ct);

    [HttpGet("backgrounds/{userId}/{backgroundId:guid}")]
    [EndpointSummary("Returns the current profile background image.")]
    public async Task<IActionResult> GetBackground(string userId, Guid backgroundId, CancellationToken ct)
    {
        if (!await users.Users.AsNoTracking()
            .AnyAsync(user => user.Id == userId && user.ProfileBackgroundId == backgroundId, ct))
            return NotFound();

        var stored = new StoredAvatar(backgroundId, ProfileImage.ContentType);
        var path = storage.PathFor(stored);
        if (!System.IO.File.Exists(path)) return NotFound();

        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return PhysicalFile(path, ProfileImage.ContentType);
    }

    private async Task<IActionResult> Read(string userId, Guid imageId, bool banner, CancellationToken ct)
    {
        var contentType = await users.Users.AsNoTracking()
            .Where(user => user.Id == userId && (banner ? user.BannerId == imageId : user.AvatarId == imageId))
            .Select(user => banner ? ProfileImage.ContentType : user.AvatarContentType)
            .SingleOrDefaultAsync(ct);
        if (contentType is null) return NotFound();

        var stored = new StoredAvatar(imageId, contentType);
        var path = storage.PathFor(stored);
        if (!System.IO.File.Exists(path)) return NotFound();

        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return PhysicalFile(path, contentType);
    }
}

[ApiController, Authorize, Route("api/accounts"), EnableRateLimiting("accounts")]
public sealed class AccountAvatarsController(UserManager<AppUser> users, IAvatarStorage avatars) : ControllerBase
{
    private static readonly SemaphoreSlim ProcessingSlots = new(2);

    [HttpPost("avatar")]
    [RequestSizeLimit(ProfileImage.AvatarMaxBytes + ProfileImage.MiB)]
    [RequestFormLimits(MultipartBodyLengthLimit = ProfileImage.AvatarMaxBytes + ProfileImage.MiB)]
    public Task<ActionResult<AccountProfileResponse>> Upload([FromForm] IFormFile image, [FromForm] int? cropX,
        [FromForm] int? cropY, [FromForm] int? cropZoom, CancellationToken ct) =>
        Save(image, false, cropX, cropY, cropZoom, ct);

    [HttpPost("banner")]
    [EndpointSummary("Optimizes and replaces the signed-in player's profile banner.")]
    [RequestSizeLimit(ProfileImage.BannerMaxBytes + ProfileImage.MiB)]
    [RequestFormLimits(MultipartBodyLengthLimit = ProfileImage.BannerMaxBytes + ProfileImage.MiB)]
    public Task<ActionResult<AccountProfileResponse>> UploadBanner([FromForm] IFormFile image, [FromForm] int? cropX,
        [FromForm] int? cropY, [FromForm] int? cropZoom, CancellationToken ct) =>
        Save(image, true, cropX, cropY, cropZoom, ct);

    [HttpPost("background")]
    [EndpointSummary("Optimizes and replaces the signed-in player's profile background image.")]
    [RequestSizeLimit(ProfileImage.BackgroundMaxBytes + ProfileImage.MiB)]
    [RequestFormLimits(MultipartBodyLengthLimit = ProfileImage.BackgroundMaxBytes + ProfileImage.MiB)]
    public async Task<ActionResult<AccountProfileResponse>> UploadBackground([FromForm] IFormFile image, [FromForm] int? opacity, CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Problem(statusCode: 401, title: "Sessão não encontrada.");
        if (opacity is < 0 or > 100)
            return Problem(statusCode: 400, title: "A intensidade deve estar entre 0 e 100.");
        if (image.Length <= 0 || image.Length > ProfileImage.BackgroundMaxBytes)
            return Problem(statusCode: 400, title: $"Envie um arquivo de até {ProfileImage.BackgroundMaxBytes / ProfileImage.MiB} MB.");

        if (!await ProcessingSlots.WaitAsync(0, ct))
            return Problem(statusCode: 429, title: "Muitas imagens em processamento. Tente novamente em instantes.");
        byte[]? content;
        try
        {
            await using var stream = image.OpenReadStream();
            content = ProfileImage.Optimize(stream, false, null, ct);
        }
        finally { ProcessingSlots.Release(); }
        if (content is null)
            return Problem(statusCode: 400, title: "Envie uma imagem PNG ou JPEG válida, com dimensões de até 4096 × 4096.");

        var previous = CurrentBackground(user);
        var stored = await avatars.SaveAsync(content, ProfileImage.ContentType, ct);
        user.ProfileBackgroundColor = null;
        user.ProfileBackgroundId = stored.Id;
        user.ProfileBackgroundOpacity = opacity ?? 20;
        IdentityResult result;
        try
        {
            ct.ThrowIfCancellationRequested();
            result = await users.UpdateAsync(user);
        }
        catch
        {
            avatars.Delete(stored);
            throw;
        }
        if (!result.Succeeded)
        {
            avatars.Delete(stored);
            return SaveProblem(result, "salvar");
        }
        if (previous is not null) avatars.Delete(previous);
        return Ok(AccountProfile.From(user, User.IsInRole("Admin")));
    }

    [HttpPut("background/color")]
    [EndpointSummary("Sets the signed-in player's profile background to an RGB color.")]
    public async Task<ActionResult<AccountProfileResponse>> SetBackgroundColor(
        UpdateProfileBackgroundColorRequest request, CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Problem(statusCode: 401, title: "Sessão não encontrada.");

        var previous = CurrentBackground(user);
        user.ProfileBackgroundColor = request.Color.ToUpperInvariant();
        user.ProfileBackgroundId = null;
        user.ProfileBackgroundOpacity = null;
        ct.ThrowIfCancellationRequested();
        var result = await users.UpdateAsync(user);
        if (!result.Succeeded) return SaveProblem(result, "salvar", "o fundo do perfil");
        if (previous is not null) avatars.Delete(previous);
        return Ok(AccountProfile.From(user, User.IsInRole("Admin")));
    }

    [HttpPut("background/opacity")]
    [EndpointSummary("Changes the opacity of the current profile background image.")]
    public async Task<ActionResult<AccountProfileResponse>> SetBackgroundOpacity(
        UpdateProfileBackgroundOpacityRequest request, CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Problem(statusCode: 401, title: "Sessão não encontrada.");
        if (user.ProfileBackgroundId is null)
            return Problem(statusCode: 409, title: "Escolha uma imagem de fundo antes de ajustar a intensidade.");
        user.ProfileBackgroundOpacity = request.Opacity;
        ct.ThrowIfCancellationRequested();
        var result = await users.UpdateAsync(user);
        if (!result.Succeeded) return SaveProblem(result, "salvar", "a intensidade do fundo");
        return Ok(AccountProfile.From(user, User.IsInRole("Admin")));
    }

    [HttpDelete("background")]
    [EndpointSummary("Restores the default profile background.")]
    public async Task<IActionResult> RemoveBackground(CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Problem(statusCode: 401, title: "Sessão não encontrada.");
        var previous = CurrentBackground(user);
        if (user.ProfileBackgroundColor is not null || user.ProfileBackgroundId is not null)
        {
            user.ProfileBackgroundColor = null;
            user.ProfileBackgroundId = null;
            user.ProfileBackgroundOpacity = null;
            ct.ThrowIfCancellationRequested();
            var result = await users.UpdateAsync(user);
            if (!result.Succeeded) return SaveProblem(result, "restaurar", "o fundo padrão");
            if (previous is not null) avatars.Delete(previous);
        }
        return Ok(AccountProfile.From(user, User.IsInRole("Admin")));
    }

    private async Task<ActionResult<AccountProfileResponse>> Save(IFormFile image, bool banner,
        int? cropX, int? cropY, int? cropZoom, CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Problem(statusCode: 401, title: "Sessão não encontrada.");
        var maxBytes = banner ? ProfileImage.BannerMaxBytes : ProfileImage.AvatarMaxBytes;
        if (image.Length <= 0 || image.Length > maxBytes)
            return Problem(statusCode: 400, title: $"Envie um arquivo de até {maxBytes / ProfileImage.MiB} MB.");
        var hasCrop = cropX.HasValue || cropY.HasValue || cropZoom.HasValue;
        if (hasCrop && (cropX is not (>= 0 and <= 1000) || cropY is not (>= 0 and <= 1000)
            || cropZoom is not (>= 1000 and <= 3000)))
            return Problem(statusCode: 400, title: "Recorte de imagem inválido.");
        var crop = hasCrop ? new ImageCrop(cropX!.Value, cropY!.Value, cropZoom!.Value) : null;

        if (!await ProcessingSlots.WaitAsync(0, ct))
            return Problem(statusCode: 429, title: "Muitas imagens em processamento. Tente novamente em instantes.");
        byte[]? content;
        try
        {
            await using var stream = image.OpenReadStream();
            content = ProfileImage.Optimize(stream, banner, crop, ct);
        }
        finally { ProcessingSlots.Release(); }
        if (content is null)
            return Problem(statusCode: 400, title: banner
                ? "Envie uma imagem PNG ou JPEG válida, com até 5120 pixels por lado e 16 megapixels."
                : "Envie uma imagem PNG ou JPEG válida, com dimensões de até 4096 × 4096.");

        var previous = CurrentImage(user, banner);
        var stored = await avatars.SaveAsync(content, ProfileImage.ContentType, ct);
        SetImage(user, stored, banner);
        IdentityResult result;
        try
        {
            result = await users.UpdateAsync(user);
        }
        catch
        {
            avatars.Delete(stored);
            throw;
        }
        if (!result.Succeeded)
        {
            avatars.Delete(stored);
            return SaveProblem(result, "salvar");
        }
        if (previous is not null) avatars.Delete(previous);
        var profile = AccountProfile.From(user, User.IsInRole("Admin"));
        return banner ? Created(profile.BannerUrl!, profile) : Ok(profile);
    }

    [HttpDelete("avatar")]
    public Task<IActionResult> Remove(CancellationToken ct) => RemoveImage(false, ct);

    [HttpDelete("banner")]
    [EndpointSummary("Removes the signed-in player's profile banner.")]
    public Task<IActionResult> RemoveBanner(CancellationToken ct) => RemoveImage(true, ct);

    private async Task<IActionResult> RemoveImage(bool banner, CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Problem(statusCode: 401, title: "Sessão não encontrada.");
        if (CurrentImage(user, banner) is { } previous)
        {
            ct.ThrowIfCancellationRequested();
            SetImage(user, null, banner);
            var result = await users.UpdateAsync(user);
            if (!result.Succeeded) return SaveProblem(result, "remover");
            avatars.Delete(previous);
        }
        return banner ? NoContent() : Ok(AccountProfile.From(user, User.IsInRole("Admin")));
    }

    private ObjectResult SaveProblem(IdentityResult result, string operation, string target = "a imagem do perfil") =>
        result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure))
            ? Problem(statusCode: 409, title: "O perfil foi atualizado durante a operação. Tente novamente.")
            : Problem(statusCode: 500, title: $"Não foi possível {operation} {target}.");

    private static StoredAvatar? CurrentImage(AppUser user, bool banner) =>
        banner
            ? user.BannerId is { } bannerId ? new(bannerId, ProfileImage.ContentType) : null
            : user.AvatarId is { } avatarId && user.AvatarContentType is { } type ? new(avatarId, type) : null;

    private static StoredAvatar? CurrentBackground(AppUser user) =>
        user.ProfileBackgroundId is { } backgroundId ? new(backgroundId, ProfileImage.ContentType) : null;

    private static void SetImage(AppUser user, StoredAvatar? image, bool banner)
    {
        if (banner) user.BannerId = image?.Id;
        else
        {
            user.AvatarId = image?.Id;
            user.AvatarContentType = image?.ContentType;
        }
    }
}
