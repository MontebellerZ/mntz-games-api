using System.ComponentModel.DataAnnotations;

namespace Monteverso.Platform.Accounts;

/// <summary>Sets the signed-in player's profile background to an RGB hexadecimal color.</summary>
public sealed record UpdateProfileBackgroundColorRequest
{
    /// <summary>Six-digit RGB color in #RRGGBB format.</summary>
    [Required, RegularExpression("^#[0-9a-fA-F]{6}$")]
    public required string Color { get; init; }
}
