using System.Text.RegularExpressions;

namespace Monteverso.Games;

/// <summary>Clock of a mode: starting balance per seat and bonus added each time the seat completes its turn.</summary>
public sealed record TimeControl(TimeSpan Initial, TimeSpan Increment);

/// <summary>
/// A playable variant of a game. <see cref="RatingCategory"/> null means a casual mode; modes sharing a category share one
/// rating. Seat limits bound private and public rooms; the automatic queue always forms tables of <see cref="QueueSeats"/>.
/// </summary>
public sealed record GameMode(string Id, string Name, string? RatingCategory, TimeControl? Clock,
    int MinSeats, int MaxSeats, int QueueSeats)
{
    public int? TargetScore { get; init; }
    /// <summary>For room-only variations, the corresponding queue mode.</summary>
    public string? BaseModeId { get; init; }
    public string? PhaseClock { get; init; }
}

/// <summary>Static description of a game. <see cref="Id"/> is persisted with matches and ratings, so it must never change.</summary>
public sealed partial record GameInfo(string Id, string Name, string ModeLabel, IReadOnlyList<GameMode> Modes,
    IReadOnlyList<string> RatingCategories)
{
    /// <summary>How long an awaited seat may stay disconnected before it is treated as an abandonment.</summary>
    public TimeSpan ReconnectWindow { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Extra time before the first timed turn, so a slow connection does not lose time loading the table.</summary>
    public TimeSpan FirstTurnGrace { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Whether players may end the match in a draw when every remaining seat agrees.</summary>
    public bool AgreedDraws { get; init; }

    /// <summary>Late seats need a vote to be removed. Leaving alone is abandonment; unanimous cancellation is unrated.</summary>
    public bool VoteOnAbandonment { get; init; }

    public GameMode? Mode(string id) => Modes.FirstOrDefault(m => m.Id == id);

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$")]
    private static partial Regex Slug();

    [GeneratedRegex(@"^[a-z0-9]+(?:[-+][a-z0-9]+)*$")]
    private static partial Regex ModeSlug();

    /// <summary>Every inconsistency of the definition; empty when the platform can host the game.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        void Check(bool ok, string problem) { if (!ok) problems.Add(problem); }

        Check(Id is { Length: <= 32 } && Slug().IsMatch(Id), $"Id '{Id}' must be a lowercase slug of up to 32 characters.");
        Check(!string.IsNullOrWhiteSpace(Name) && Name.Length <= 48, "Name must have 1 to 48 characters.");
        Check(!string.IsNullOrWhiteSpace(ModeLabel), "ModeLabel is required.");
        Check(ReconnectWindow > TimeSpan.Zero, "ReconnectWindow must be positive.");
        Check(FirstTurnGrace >= TimeSpan.Zero, "FirstTurnGrace cannot be negative.");
        Check(RatingCategories.All(c => !string.IsNullOrWhiteSpace(c) && c.Length <= 24), "Rating categories need 1 to 24 characters.");
        Check(RatingCategories.Distinct().Count() == RatingCategories.Count, "Rating categories must be distinct.");
        Check(Modes.Count > 0, "At least one mode is required.");
        Check(Modes.Select(m => m.Id).Distinct().Count() == Modes.Count, "Mode ids must be distinct.");
        foreach (var mode in Modes)
        {
            var at = $"Mode '{mode.Id}'";
            Check(mode.Id is { Length: <= 24 } && ModeSlug().IsMatch(mode.Id), $"{at}: id must be a slug of up to 24 characters.");
            Check(!string.IsNullOrWhiteSpace(mode.Name), $"{at}: name is required.");
            Check(mode.MinSeats >= 2 && mode.MinSeats <= mode.MaxSeats && mode.MaxSeats <= 16,
                $"{at}: seats must satisfy 2 <= MinSeats <= MaxSeats <= 16.");
            Check(mode.QueueSeats >= mode.MinSeats && mode.QueueSeats <= mode.MaxSeats, $"{at}: QueueSeats must be within the seat limits.");
            Check(mode.BaseModeId is null || Mode(mode.BaseModeId) is { BaseModeId: null }, $"{at}: invalid base mode.");
            Check(mode.RatingCategory is null || RatingCategories.Contains(mode.RatingCategory),
                $"{at}: rating category '{mode.RatingCategory}' is not declared by the game.");
            Check(mode.Clock is null || (mode.Clock.Initial > TimeSpan.Zero && mode.Clock.Increment >= TimeSpan.Zero),
                $"{at}: the clock needs a positive initial time and a non-negative increment.");
        }
        return problems;
    }
}
