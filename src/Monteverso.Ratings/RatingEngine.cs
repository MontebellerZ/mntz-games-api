namespace Monteverso.Ratings;

public enum Outcome { Loss, Draw, Win }

/// <summary>RatingGames counts prior games in this rating across seasons. Place determines pairwise Elo, Outcome determines PDL.</summary>
public sealed record Participant(string Id, RatingState State, int RatingGames, int Place, Outcome Outcome, bool Abandoned = false);

public sealed record RatingChange(RatingState State, int? PdlChange);

public static class RatingEngine
{
    /// <summary>Evaluate a complete table against one immutable pre-match snapshot. No storage or side effects.</summary>
    public static IReadOnlyDictionary<string, RatingChange> Calculate(IReadOnlyList<Participant> players)
    {
        ArgumentNullException.ThrowIfNull(players);
        if (players.Count < 2) throw new ArgumentException("A table needs at least two players.", nameof(players));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (players.Any(p => p is null || p.State is null) || !players.Any(p => p.Place == 1))
            throw new ArgumentException("Each player needs a rating and the table needs a first place.", nameof(players));
        var last = players.Max(p => p.Place);
        foreach (var p in players)
        {
            if (string.IsNullOrWhiteSpace(p.Id) || !ids.Add(p.Id))
                throw new ArgumentException("Each player needs a distinct id.", nameof(players));
            if (p.Place < 1 || p.Place > players.Count || !Enum.IsDefined(p.Outcome) ||
                p.Abandoned && (p.Outcome != Outcome.Loss || p.Place != last))
                throw new ArgumentException($"Invalid result for {p.Id}.", nameof(players));
            var s = p.State;
            if (p.RatingGames < s.Games || !s.IsValid())
                throw new ArgumentException($"Invalid rating state for {p.Id}.", nameof(players));
        }

        var table = players.OrderBy(p => p.Id, StringComparer.Ordinal).ToArray();
        var changes = new Dictionary<string, RatingChange>(StringComparer.Ordinal);
        foreach (var p in table)
        {
            var opponents = table.Where(other => other.Id != p.Id)
                .Select(other => (other.State.Mmr, Score: p.Place == other.Place ? .5 : p.Place < other.Place ? 1d : 0d))
                .ToArray();
            var score = p.Outcome switch { Outcome.Win => 1d, Outcome.Draw => .5, _ => 0d };
            if (opponents.Length == 1 && opponents[0].Score != score)
                throw new ArgumentException("In a duel the outcome must agree with the places.", nameof(players));

            var before = p.State;
            var accelerated = !before.Placed || p.RatingGames < 20;
            var mmr = RatingRules.MmrAfter(before.Mmr, opponents, accelerated, p.Abandoned);
            var after = before with { Games = checked(before.Games + 1), Mmr = mmr };
            int? displayed = null;
            if (before.Placed)
            {
                var delta = RatingRules.Pdl(before.Mmr, before.Tier * 100d + before.Points,
                    opponents.Average(o => o.Mmr), score, p.Abandoned, accelerated);
                after = after.Progress(delta, p.Outcome);
                if (before.Pdl.HasValue && after.Pdl.HasValue && after.Tier >= before.Tier)
                    displayed = after.Tier == before.Tier ? after.Points - before.Points : delta;
            }
            else if (after.Placed) after = after.Place();
            changes.Add(p.Id, new(after, displayed));
        }
        return changes;
    }
}
