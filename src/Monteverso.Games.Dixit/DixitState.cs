using System.Text.Json.Serialization;

namespace Monteverso.Games.Dixit;

public sealed record PlayedCard(int Card, int Owner);
public sealed record RoundResult(int Round, int Narrator, string Clue, PlayedCard[] Cards, int?[] Votes, int[] Gains,
    int[]? Bonuses = null);
public sealed record DixitAction(string Kind, int[]? Cards = null, string? Clue = null, int? Card = null,
    int? Target = null, bool? Yes = null, int? Color = null, DateTimeOffset? ClueAt = null);

// These public animation cues never link a hand to a card in the shuffled spread.
public sealed record Submission(int Seat, int Count, DateTimeOffset At);

public sealed record Distribution(DateTimeOffset StartedAt, int[] Order, int CollectMs, int? ShuffleAfter, int Recycled)
{
    public int IntervalMs => 130;
    public int FlightMs => 370;
    public int ShuffleMs => ShuffleAfter is null ? 0 : 1400;
    public DateTimeOffset EndsAt => StartedAt.AddMilliseconds(CollectMs + ShuffleMs + (Order.Length - 1) * IntervalMs + FlightMs);
}

public sealed record Reveal(DateTimeOffset StartedAt, int[] Order)
{
    public int IntervalMs => 750;
    public DateTimeOffset ResultsAt => StartedAt.AddMilliseconds(Order.Length * IntervalMs);
    public DateTimeOffset EndsAt => ResultsAt.AddSeconds(10);
}

public sealed class Delay
{
    public int Failures { get; set; }
    public DateTimeOffset? RetryAt { get; set; }
    public Dictionary<int, DateTimeOffset> ConfirmAt { get; init; } = [];
}

/// <summary>A null target means the remaining players decide whether to continue.</summary>
public sealed record Ballot(int? Target, int Required, DateTimeOffset EndsAt)
{
    public Dictionary<int, bool> Votes { get; init; } = [];
}

public sealed class DixitState : IJsonOnDeserialized
{
    public int Round { get; set; } = 1;
    public int? Narrator { get; set; }
    public int BoardSeed { get; init; }
    public int?[] Colors { get; set; } = [];
    public DateTimeOffset? ColorEndsAt { get; set; }
    public Distribution? Deal { get; set; }
    public Reveal? Reveal { get; set; }
    public List<Submission> Plays { get; init; } = [];
    public string? Clue { get; set; }
    public required List<int>[] Hands { get; init; }
    public required int[] Scores { get; init; }
    public required int?[] Votes { get; init; }
    public List<int> Deck { get; init; } = [];
    public List<int> Discard { get; init; } = [];
    public List<PlayedCard> Cards { get; init; } = [];
    public bool Voting { get; set; }
    public RoundResult? Previous { get; set; }
    public List<RoundResult> History { get; init; } = [];
    public Dictionary<int, Delay> Late { get; init; } = [];
    public Ballot? Ballot { get; set; }

    void IJsonOnDeserialized.OnDeserialized()
    {
        // Tables saved before color selection already had shuffled seats and full hands.
        if (Colors.Length == 0)
        {
            Colors = Enumerable.Range(0, Hands.Length).Select(i => (int?)i).ToArray();
            Narrator ??= Math.Max(0, Array.FindIndex(Hands, hand => hand.Count > 0));
        }
        if (History.Count == 0 && Previous is not null) History.Add(Previous);
    }
}
