using System.ComponentModel.DataAnnotations;

namespace Monteverso.Platform.Accounts;

/// <summary>Sets the visibility of the current profile background image as a percentage.</summary>
public sealed record UpdateProfileBackgroundOpacityRequest
{
    /// <summary>Image visibility from 0 to 100 percent.</summary>
    [Required, Range(0, 100)]
    public required int? Opacity { get; init; }
}
