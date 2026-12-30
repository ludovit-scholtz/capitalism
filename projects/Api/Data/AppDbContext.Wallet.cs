using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbContext
{
    // Tied to the tracked instance: after ChangeTracker.Clear() an account is loaded anew and old notes no longer apply,
    // while a save retried on the same instances still finds them.
    private readonly List<(BankAccount Account, WalletMovement Movement, decimal Amount)> _walletNotes = [];

    public DbSet<WalletEntry> WalletEntries => Set<WalletEntry>();

    /// <summary>Names part of an account's next balance change. Ignored for accounts that are not personal.</summary>
    public void NoteWalletMovement(BankAccount account, WalletMovement movement, decimal amount)
    {
        if (amount != 0m)
        {
            _walletNotes.Add((account, movement, amount));
        }
    }

    /// <summary>
    /// Adds a row for every personal balance about to be saved: one per described movement and one for whatever of the
    /// change was not described, so the rows of an account always add up to what happened to its balance.
    /// </summary>
    private async Task<List<WalletEntry>> AddWalletEntriesAsync(CancellationToken cancellationToken)
    {
        var notes = _walletNotes.ToLookup(note => note.Account, note => (note.Movement, note.Amount),
            (IEqualityComparer<BankAccount>)ReferenceEqualityComparer.Instance);
        var changes = ChangeTracker.Entries<BankAccount>()
            .Where(entry => entry.Entity is { PlayerId: not null, CompanyId: null }
                && entry.State is EntityState.Added or EntityState.Modified or EntityState.Unchanged)
            .Select(entry => (
                Account: entry.Entity,
                Opening: entry.State == EntityState.Added,
                // Balances are stored in cents, so that is what changes.
                Delta: entry.State == EntityState.Added
                    ? Cents(entry.Entity.Balance)
                    : Cents(entry.Entity.Balance) - Cents(entry.Property(account => account.Balance).OriginalValue)))
            .Where(change => change.Opening || change.Delta != 0m || notes.Contains(change.Account))
            .ToList();
        var rows = new List<WalletEntry>();
        if (changes.Count == 0)
        {
            return rows;
        }

        var tick = ChangeTracker.Entries<GameState>().FirstOrDefault()?.Entity.CurrentTick
            ?? await GameStates.AsNoTracking().Select(state => state.CurrentTick).FirstOrDefaultDeterministicAsync(cancellationToken);
        var now = DateTime.UtcNow;
        foreach (var (account, opening, delta) in changes)
        {
            var parts = notes[account].Select(part => (part.Movement, Amount: Cents(part.Amount))).ToList();
            var rest = delta - parts.Sum(part => part.Amount);
            // A cent or so left by rounding belongs to what was described, not to a movement of its own.
            if (rest != 0m && parts.Count > 0 && Math.Abs(rest) <= 0.01m * parts.Count)
            {
                parts[^1] = (parts[^1].Movement, parts[^1].Amount + rest);
                rest = 0m;
            }

            if (rest != 0m || (opening && parts.Count == 0))
            {
                var movement = opening ? WalletMovement.StarterFunding : WalletMovement.Other;
                parts.Insert(0, (movement, rest));
            }

            rows.AddRange(parts.Select((part, index) => new WalletEntry
            {
                Id = Guid.NewGuid(),
                BankAccountId = account.Id,
                Category = part.Movement.Category,
                // A player's own transfer text can be longer than the column.
                Description = WalletMovement.Shorten(part.Movement.Description),
                Amount = part.Amount,
                IsOpening = opening && index == 0,
                RecordedAtTick = tick,
                // Keeps the rows of one save in the order they were described.
                RecordedAtUtc = now.AddMicroseconds(rows.Count + index),
            }));
        }

        await NameStocksAsync(rows, cancellationToken);
        WalletEntries.AddRange(rows);
        return rows;
    }

    /// <summary>
    /// Order rows name a stock by its symbol. The company's name is written in its place while the company exists: a
    /// statement is read long after it may have been merged away.
    /// </summary>
    internal async Task NameStocksAsync(IReadOnlyList<WalletEntry> rows, CancellationToken cancellationToken = default)
    {
        var trades = rows.Where(row => row.Category is LedgerCategory.StockOrderReserve or LedgerCategory.StockPurchase
                or LedgerCategory.StockSale)
            .Select(row => (Row: row, Symbols: StockSymbolPattern().Matches(row.Description).Select(match => match.Value).ToList()))
            .Where(trade => trade.Symbols.Count > 0)
            .ToList();
        if (trades.Count == 0)
        {
            return;
        }

        var ids = trades.SelectMany(trade => trade.Symbols)
            .Select(symbol => StockSymbolCodec.TryParseCompanyId(symbol, out var id) ? id : Guid.Empty)
            .Distinct()
            .ToList();
        var names = await Companies.AsNoTracking().Where(company => ids.Contains(company.Id))
            .ToDictionaryAsync(company => StockSymbolCodec.FromCompanyId(company.Id), company => company.Name, cancellationToken);
        foreach (var (row, symbols) in trades)
        {
            foreach (var symbol in symbols.Distinct().Where(names.ContainsKey))
            {
                row.Description = WalletMovement.Shorten(row.Description.Replace(symbol, names[symbol]));
            }
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex("CMP-[0-9A-F]{32}")]
    private static partial System.Text.RegularExpressions.Regex StockSymbolPattern();

    private static decimal Cents(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    /// <summary>A save that failed leaves no rows behind: whoever tries again is recorded then.</summary>
    private void DiscardWalletEntries(List<WalletEntry> rows)
    {
        foreach (var row in rows)
        {
            Entry(row).State = EntityState.Detached;
        }
    }
}
