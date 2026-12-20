namespace Monteverso.Platform.Lobby.Application;

/// <param name="Mmr">Hidden skill in the mode's rating; null for casual modes or when no season is running.</param>
public sealed record QueueEntry(string UserId, DateTimeOffset QueuedAt, double? Mmr);

/// <summary>
/// Forms tables from one queue (a game mode). The oldest ticket is the anchor: it joins the eligible group of
/// <c>size</c> players with the smallest MMR spread, preferring the longest-waiting players among equal spreads.
/// A group is eligible while its spread fits a window that widens with the anchor's wait, or after
/// <see cref="Patience"/>. An anchor without an eligible group waits for the next sweep and the following ticket
/// becomes the anchor. Afterwards no eligible group is left in the queue.
/// </summary>
public static class Matchmaker
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(90);
    public const double BaseSpread = 100, SpreadPerSecond = 5;

    sealed record Ticket(QueueEntry Entry, int Rank)
    {
        public double Mmr => Entry.Mmr ?? 0;
    }

    /// <param name="queue">Tickets ordered by entry time, then user id.</param>
    public static IReadOnlyList<IReadOnlyList<string>> Groups(IReadOnlyList<QueueEntry> queue, int size, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 2);
        var pool = queue.Select((entry, rank) => new Ticket(entry, rank)).ToList();
        var groups = new List<IReadOnlyList<string>>();
        while (pool.Count >= size)
        {
            var anchor = pool[0];
            if (Best(pool, anchor, size, now) is { } group)
            {
                groups.Add(group.Select(t => t.Entry.UserId).ToArray());
                pool.RemoveAll(group.Contains);
            }
            else pool.Remove(anchor);
        }
        return groups;
    }

    static Ticket[]? Best(List<Ticket> pool, Ticket anchor, int size, DateTimeOffset now)
    {
        // The tightest group containing the anchor always spans consecutive players in MMR order.
        var sorted = pool.OrderBy(t => t.Mmr).ThenBy(t => t.Rank).ToList();
        var at = sorted.IndexOf(anchor);
        var windows = Enumerable.Range(Math.Max(0, at - size + 1), Math.Min(at, sorted.Count - size) - Math.Max(0, at - size + 1) + 1)
            .Select(start => (Low: sorted[start].Mmr, High: sorted[start + size - 1].Mmr)).ToList();
        var spread = windows.Min(w => w.High - w.Low);
        var waited = now - anchor.Entry.QueuedAt;
        if (waited < Patience && spread > BaseSpread + SpreadPerSecond * waited.TotalSeconds) return null;

        // Among groups with that spread, any players within the same MMR range qualify: take those waiting longest.
        Ticket[]? best = null;
        foreach (var (low, high) in windows.Where(w => w.High - w.Low == spread))
        {
            Ticket[] group = [anchor, .. pool.Where(t => t != anchor && t.Mmr >= low && t.Mmr <= high).OrderBy(t => t.Rank).Take(size - 1)];
            if (best is null || Earlier(group, best)) best = group;
        }
        return best;
    }

    static bool Earlier(Ticket[] a, Ticket[] b)
    {
        for (var i = 0; i < a.Length; i++)
            if (a[i].Rank != b[i].Rank) return a[i].Rank < b[i].Rank;
        return false;
    }
}
