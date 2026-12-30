namespace Api.Data.Entities;

/// <summary>One change of a personal account's balance. Company money is recorded in <see cref="LedgerEntry"/>.</summary>
public sealed class WalletEntry
{
    public Guid Id { get; set; }

    public Guid BankAccountId { get; set; }

    public BankAccount BankAccount { get; set; } = null!;

    /// <summary>A <see cref="LedgerCategory"/> value.</summary>
    public string Category { get; set; } = LedgerCategory.Other;

    public string Description { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    /// <summary>The account was opened with this row, so it has no history from before rows were recorded.</summary>
    public bool IsOpening { get; set; }

    public long RecordedAtTick { get; set; }

    public DateTime RecordedAtUtc { get; set; }
}
