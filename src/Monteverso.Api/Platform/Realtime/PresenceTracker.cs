namespace Monteverso.Platform.Realtime;

/// <summary>
/// Presença dos jogadores, em memória (vale para uma única instância da API). Está online quem tem conexão
/// aberta no hub ou consultou uma partida há pouco; isso cobre o cliente que caiu para o modo de consulta
/// periódica. Depois de reiniciar a API, quem ainda não voltou conta como offline desde a subida.
/// </summary>
public sealed class PresenceTracker(TimeProvider clock)
{
    /// <summary>O cliente consulta a partida a cada 3,5 s; sem consulta nesse intervalo, deixa de contar.</summary>
    public static readonly TimeSpan ReadWindow = TimeSpan.FromSeconds(10);

    sealed class Entry
    {
        public int Connections;
        public DateTimeOffset Read = DateTimeOffset.MinValue;
        public DateTimeOffset Left = DateTimeOffset.MinValue;
        public DateTimeOffset Last => Read > Left ? Read : Left;
    }

    readonly DateTimeOffset started = clock.GetUtcNow();
    readonly Dictionary<string, Entry> users = [];
    readonly Lock gate = new();

    Entry Get(string user) => users.TryGetValue(user, out var entry) ? entry : users[user] = new();

    /// <returns>Verdadeiro quando é a primeira conexão aberta do usuário.</returns>
    public bool Connected(string user)
    {
        lock (gate) return ++Get(user).Connections == 1;
    }

    /// <returns>Verdadeiro quando a última conexão do usuário caiu.</returns>
    public bool Disconnected(string user)
    {
        lock (gate)
        {
            if (!users.TryGetValue(user, out var entry) || entry.Connections == 0) return false;
            if (--entry.Connections > 0) return false;
            // Closing the realtime link is an explicit exit: earlier reads no longer keep the player online.
            (entry.Read, entry.Left) = (DateTimeOffset.MinValue, clock.GetUtcNow());
            if (users.Count > 4096)
                foreach (var stale in users.Where(u => u.Value.Connections == 0 && entry.Left - u.Value.Last > TimeSpan.FromHours(6)).ToList())
                    users.Remove(stale.Key);
            return true;
        }
    }

    public void Seen(string user)
    {
        lock (gate) Get(user).Read = clock.GetUtcNow();
    }

    /// <param name="schedule">Sem hub, agende a verificação desde a última leitura, mesmo que ainda recente.</param>
    public DateTimeOffset? OfflineSince(string user, bool schedule = false)
    {
        lock (gate)
        {
            if (!users.TryGetValue(user, out var entry)) return started;
            if (entry.Connections > 0 || (!schedule && clock.GetUtcNow() - entry.Read <= ReadWindow)) return null;
            return entry.Last > started ? entry.Last : started;
        }
    }
}
