using System.Globalization;
using System.Text.RegularExpressions;

namespace Monteverso.Platform.Accounts;

/// <summary>Display-name rules shared by registration and rename.</summary>
public static partial class PlayerName
{
    public const int MaxLength = 80;

    /// <summary>Trims and collapses whitespace runs; null when the result is empty, too long or has invisible/control characters.</summary>
    public static string? Normalize(string? name)
    {
        if (name is null) return null;
        var clean = Whitespace().Replace(name.Trim(), " ");
        if (clean.Length is 0 or > MaxLength) return null;
        // Control and format characters (zero-width, bidi overrides) would let two names look identical.
        return clean.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format) ? null : clean;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
