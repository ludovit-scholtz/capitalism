namespace Api.Utilities;

/// <summary>
/// Bounds the actions queued behind a tick: each holds an execution slot, and they are all released together. Every caller has
/// a small share, so no single player, script or anonymous flood can take the places of the others.
/// </summary>
public static class WaitingActions
{
    public const int Total = 128;
    public const int PerPlayer = 8;
    public const int Anonymous = 32;

    /// <summary>Server-to-server calls have places of their own, as the master server does not resend them.</summary>
    public const int FromMaster = 32;

    private const string MasterKey = "master";
    private const string AnonymousKey = "anonymous";
    private static readonly Dictionary<string, int> Waiting = [];
    private static int _players;

    /// <summary>Takes a place in the queue, or returns null when the caller's share or the queue is full.</summary>
    public static IDisposable? TryJoin(string? playerId, bool fromMaster)
    {
        var key = fromMaster ? MasterKey : playerId ?? AnonymousKey;
        var share = fromMaster ? FromMaster : playerId is null ? Anonymous : PerPlayer;
        lock (Waiting)
        {
            var mine = Waiting.GetValueOrDefault(key);
            if (mine >= share || (!fromMaster && _players >= Total))
            {
                return null;
            }

            Waiting[key] = mine + 1;
            _players += fromMaster ? 0 : 1;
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

            _players -= fromMaster ? 0 : 1;
        }
    }
}
