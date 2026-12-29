namespace Api.Utilities;

/// <summary>
/// Bounds the actions queued behind a tick: each holds an execution slot, and they are all released together. Every caller has
/// a small share, so no single player, script or anonymous flood can take the places of the others.
/// </summary>
public static class WaitingActions
{
    public const int Total = 128;
    public const int PerPlayer = 8;

    /// <summary>
    /// Calls without a session are counted by client address, login and registration among them. Behind a proxy that is not
    /// trusted to forward addresses they all share one, so the share is generous.
    /// </summary>
    public const int PerAddress = 64;

    private static readonly Dictionary<string, int> Waiting = [];
    private static int _queued;

    /// <summary>Takes a place in the queue, or returns null when the caller's share or the queue is full.</summary>
    public static IDisposable? TryJoin(string? playerId, string address)
    {
        var key = playerId ?? $"address:{address}";
        var share = playerId is null ? PerAddress : PerPlayer;
        lock (Waiting)
        {
            var mine = Waiting.GetValueOrDefault(key);
            if (mine >= share || _queued >= Total)
            {
                return null;
            }

            Waiting[key] = mine + 1;
            _queued++;
        }

        return new TickGate.Lease(() => Leave(key));
    }

    private static void Leave(string key)
    {
        lock (Waiting)
        {
            if (--Waiting[key] == 0)
            {
                Waiting.Remove(key);
            }

            _queued--;
        }
    }
}
