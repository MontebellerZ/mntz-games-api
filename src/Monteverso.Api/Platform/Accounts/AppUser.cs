using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;

namespace Monteverso.Platform.Accounts;

public sealed class AppUser : IdentityUser
{
    [MaxLength(80)]
    public string DisplayName { get; set; } = "";

    public Guid? AvatarId { get; set; }

    [MaxLength(32)]
    public string? AvatarContentType { get; set; }

    public Guid? BannerId { get; set; }
}
