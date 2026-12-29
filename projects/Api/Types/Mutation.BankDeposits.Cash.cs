using Api.Data;
using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

/// <summary>
/// A customer deposit is what the bank owes the depositor, not cash of its own. Whenever money goes into or out of one,
/// the bank's cash and deposit total have to move with it.
/// </summary>
public sealed partial class Mutation
{
    private static bool IsCustomerDeposit(BankAccount account) => account.IsCustomerDeposit;

    private static Task<Building> LoadDepositBankAsync(AppDbContext db, BankAccount deposit, CancellationToken cancellationToken)
        => db.Buildings
            .Include(building => building.Company)
            .SingleAsync(building => building.Id == deposit.BankBuildingId, cancellationToken);

    /// <summary>
    /// Base capital a seller takes out of a sold bank stops counting in that bank's deposit total. Only the capital
    /// itself was ever counted, not what the account holds above it.
    /// </summary>
    private static async Task ReleaseSoldBankCapitalAsync(
        AppDbContext db,
        BankAccount baseCapital,
        decimal amount,
        CancellationToken cancellationToken)
    {
        var bank = await LoadDepositBankAsync(db, baseCapital, cancellationToken);
        if (bank.CompanyId == baseCapital.CompanyId)
        {
            return;
        }

        var required = GetBaseCapitalRequirement(baseCapital.CurrencyCode);
        var released = Math.Min(baseCapital.Balance, required) - Math.Min(baseCapital.Balance - amount, required);
        bank.TotalDeposits = Math.Max(0m, bank.TotalDeposits - released);
    }

    /// <summary>The rate of a deposit after money is added to it, weighted by amount.</summary>
    internal static decimal? BlendedRate(decimal held, decimal? heldRate, decimal added, decimal? bankRate)
    {
        if (bankRate is not decimal current || added <= 0m)
        {
            return heldRate;
        }

        var kept = Math.Max(0m, held);
        return decimal.Round((kept * (heldRate ?? current) + added * current) / (kept + added), 4, MidpointRounding.AwayFromZero);
    }

    /// <summary>The bank takes the cash for money added to a deposit. The caller moves the two account balances.</summary>
    private static async Task ReceiveCustomerCashAsync(
        AppDbContext db,
        BankAccount deposit,
        decimal amount,
        long tick,
        string customerName,
        CancellationToken cancellationToken)
    {
        var bank = await LoadDepositBankAsync(db, deposit, cancellationToken);
        var cashAccount = await ResolveCompanyTransferAccountAsync(
            db, bank.CompanyId, deposit.CurrencyCode, deposit.Id, cancellationToken);

        cashAccount.Balance += amount;
        bank.TotalDeposits += amount;
        // Money added to an old deposit earns what the bank pays now; what was there keeps its rate until the bank's
        // scheduled change reaches it. The balance already holds the new money.
        deposit.DepositInterestRatePercent = BlendedRate(
            deposit.Balance - amount, deposit.DepositInterestRatePercent, amount, bank.DepositInterestRatePercent);
        db.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            CompanyId = bank.CompanyId,
            BuildingId = bank.Id,
            BankAccountId = cashAccount.Id,
            Category = LedgerCategory.BankAccountTransferIn,
            Description = $"Customer deposit received from {customerName}",
            Amount = amount,
            RecordedAtTick = tick,
            RecordedAtUtc = DateTime.UtcNow,
        });
    }
}
