using Api.Data.Entities;

namespace Api.Utilities;

/// <summary>
/// What a change of a personal balance was. Every change is recorded when it is saved, whether or not it was described:
/// describing it (<c>AppDbContext.NoteWalletMovement</c>) only names the row.
/// </summary>
public sealed record WalletMovement(string Category, string Description)
{
    public static WalletMovement StarterFunding { get; } = new(LedgerCategory.BankAccountTransferIn, "Government starter funding deposit");

    public static WalletMovement StarterTopUp { get; } = new(LedgerCategory.BankAccountTransferIn, "Government starter funding top-up");

    public static WalletMovement FounderContribution { get; } = new(LedgerCategory.FounderContribution, "Founder contribution to your company");

    public static WalletMovement Tax { get; } = new(LedgerCategory.Tax, "Tax on share sales");

    public static WalletMovement RetiredDeposit { get; } = new(LedgerCategory.DepositWithdrawn, "Personal deposit paid back into your account");

    public static WalletMovement PoolDeposit { get; } = new(LedgerCategory.Other, "Added to the gold liquidity pool");

    public static WalletMovement PoolWithdrawal { get; } = new(LedgerCategory.Other, "Returned from the gold liquidity pool");

    public static WalletMovement ClosedBankDeposit(string bankName) => new(LedgerCategory.DepositWithdrawn, $"Deposit returned: {bankName} was closed");

    public static WalletMovement TransferOut(string? note, string to) => new(
        LedgerCategory.BankAccountTransferOut, string.IsNullOrWhiteSpace(note) ? $"Transfer to {to}" : $"{Shorten(note.Trim(), 150)} → {to}");

    public static WalletMovement TransferIn(string? note, string from) => new(
        LedgerCategory.BankAccountTransferIn, string.IsNullOrWhiteSpace(note) ? $"Transfer from {from}" : $"{Shorten(note.Trim(), 150)} ← {from}");

    /// <summary>Cuts a text to what a row holds, never through the two halves of one character.</summary>
    public static string Shorten(string text, int length = 300) =>
        text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];

    public static WalletMovement Other { get; } = new(LedgerCategory.Other, "Account movement");

    public static WalletMovement Dividend(string companyName) => new(LedgerCategory.Dividend, $"Dividend from {companyName}");

    public static WalletMovement SharePurchase(string shares) => new(LedgerCategory.StockPurchase, $"Bought {shares} shares");

    public static WalletMovement ShareSale(string shares) => new(LedgerCategory.StockSale, $"Sold {shares} shares");

    public static WalletMovement OrderReserve(string symbol, decimal amount) => new(
        LedgerCategory.StockOrderReserve,
        amount < 0m ? $"Cash set aside for a {symbol} buy order" : $"Cash released from a {symbol} buy order");

    public static WalletMovement SwapOut(string from, string to) => new(LedgerCategory.ForexSwapOut, $"Exchanged {from} into {to}");

    public static WalletMovement SwapIn(string from, string to) => new(LedgerCategory.ForexSwapIn, $"Received {to} for {from}");
}
