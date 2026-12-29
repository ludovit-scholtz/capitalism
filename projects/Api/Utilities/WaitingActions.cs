namespace Api.Utilities;

/// <summary>
/// Bounds the actions queued behind a tick: each holds an execution slot, and they are all released together. Every caller has
/// a small share, so no single player, script or anonymous flood can take the places of the others.
/// </summary>
public static class WaitingActions
{
    public const int Total = 128;
    public const int PerPlayer = 8;

    /// <summary>Calls without a session are counted by client address, login and registration among them.</summary>
    public const int PerAddress = 16;

    /// <summary>
    /// Server-to-server calls, which the master does not resend. Counted by address too, so that somebody else calling them with
    /// a wrong key cannot use up the master's places.
    /// </summary>
    public const int FromMaster = 32;

    private static readonly Dictionary<string, int> Waiting = [];
    private static int _queued;

    /// <summary>Takes a place in the queue, or returns null when the caller's share or the queue is full.</summary>
    public static IDisposable? TryJoin(string? playerId, string address, bool fromMaster)
    {
        var key = fromMaster ? $"master:{address}" : playerId ?? $"address:{address}";
        var share = fromMaster ? FromMaster : playerId is null ? PerAddress : PerPlayer;
        lock (Waiting)
        {
            var mine = Waiting.GetValueOrDefault(key);
            if (mine >= share || (!fromMaster && _queued >= Total))
            {
                return null;
            }

            Waiting[key] = mine + 1;
            _queued += fromMaster ? 0 : 1;
        }

        return new TickGate.Lease(() => Leave(key, fromMaster));
    }

    private static void Leave(string key, bool fromMaster)
    {
        lock (Waiting)
        {
            if (--Waiting[key] == 0)
            {
                Waiting.Remove(key);
            }

            _queued -= fromMaster ? 0 : 1;
        }
    }
}
