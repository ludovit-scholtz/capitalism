using System.Collections.Concurrent;
using Api.Data.Entities;

namespace Api.Utilities;

/// <summary>
/// Holds the forex quotes that have been handed out and not yet used, so asking for a quote writes nothing.
/// The swap that takes one records it as consumed in the database. A restart forgets open quotes, which
/// live only seconds anyway. The game server runs as a single instance.
/// </summary>
public sealed class FxQuoteStore
{
    private const int MaxOpenQuotesPerPlayer = 50;
    private static readonly TimeSpan KeptFor = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, FxQuoteNonce> _quotes = new();
    private readonly ConcurrentDictionary<Guid, Guid> _taken = new();
    // Taking and evicting must not interleave, or two swaps could receive one quote.
    private readonly Lock _gate = new();

    public void Add(FxQuoteNonce quote)
    {
        lock (_gate)
        {
            // Older entries are kept a while past their validity so a late swap is told "expired", not "unknown".
            var forgetBefore = quote.IssuedAtUtc - KeptFor;
            // Enumerating the dictionary itself takes no lock and copies nothing.
            var stale = _quotes.Select(entry => entry.Value)
                .Where(open => open.IssuedAtUtc < forgetBefore)
                .Concat(_quotes.Select(entry => entry.Value)
                    .Where(open => open.PlayerId == quote.PlayerId)
                    .OrderByDescending(open => open.IssuedAtUtc)
                    .Skip(MaxOpenQuotesPerPlayer - 1))
                .ToList();
            foreach (var open in stale)
            {
                _quotes.TryRemove(open.Nonce, out _);
                _taken.TryRemove(open.Nonce, out _);
            }

            _quotes[quote.Nonce] = quote;
        }
    }

    /// <summary>Hands the player's quote over once; of two simultaneous swaps only one receives it.</summary>
    public FxQuoteNonce? Take(Guid nonce, Guid playerId)
    {
        lock (_gate)
        {
            return _quotes.TryGetValue(nonce, out var quote) && quote.PlayerId == playerId && _taken.TryAdd(nonce, playerId)
                ? quote
                : null;
        }
    }

    /// <summary>True when a swap of this player already took the quote and may not have recorded it yet.</summary>
    public bool IsTaken(Guid nonce, Guid playerId) => _taken.TryGetValue(nonce, out var taker) && taker == playerId;
}
