namespace Monteverso.Platform.Matches;

public static class MatchRules
{
    /// <summary>Tempo, após o fim da partida, em que os jogadores podem pedir e aceitar revanche.</summary>
    public static readonly TimeSpan RematchWindow = TimeSpan.FromMinutes(10);
}
