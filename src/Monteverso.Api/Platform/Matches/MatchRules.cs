namespace Monteverso.Platform.Matches;

public static class MatchRules
{
    /// <summary>Folga antes de o relógio do primeiro lance começar, para quem demora a carregar a mesa.</summary>
    public static readonly TimeSpan FirstMoveGrace = TimeSpan.FromSeconds(5);

    /// <summary>Espera máxima, na vez de um jogador desconectado, antes da vitória por abandono do adversário.</summary>
    public static readonly TimeSpan AbandonAfter = TimeSpan.FromSeconds(60);

    /// <summary>Tempo, após o fim da partida, em que os jogadores podem pedir e aceitar revanche.</summary>
    public static readonly TimeSpan RematchWindow = TimeSpan.FromMinutes(10);
}
