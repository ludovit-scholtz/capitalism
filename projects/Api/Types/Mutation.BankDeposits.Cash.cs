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
    private static bool IsCustomerDeposit(BankAccount account) => account.IsBankDeposit && !account.IsBaseCapitalDeposit;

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

    /// <summary>
    /// The bank pays out money leaving a deposit, borrowing from the central bank what its cash does not cover.
    /// Call it before the receiving account is credited, so the bank cannot pay with the money being received.
    /// </summary>
    private static async Task PayCustomerFromBankAsync(
        AppDbContext db,
        Building bank,
        BankAccount deposit,
        decimal amount,
        long tick,
        string customerName,
        CancellationToken cancellationToken)
    {
        if (amount <= 0m)
        {
            return;
        }

        // Money the bank company has deposited elsewhere is not cash: that bank would not learn it was spent.
        // Capital locked in another bank of the company is not this bank's to pay with either, and an owner taking out
        // their own deposit must not get this bank's capital back through it.
        var ownDeposit = deposit.CompanyId == bank.CompanyId;
        var bankAccounts = (await LoadActiveCompanyBankAccountsAsync(db, bank.CompanyId, cancellationToken))
            .Where(account => !IsCustomerDeposit(account) && (!account.IsBaseCapitalDeposit || (account.BankBuildingId == bank.Id && !ownDeposit)))
            .ToList();
        // Only cash in the deposit's currency can be paid out; the central bank covers the rest.
        var actualBankPay = Math.Min(amount, Math.Max(0m, CompanyBankingService.GetAvailableBalance(bankAccounts, deposit.CurrencyCode, deposit.Id)));
        var centralBankCoverage = amount - actualBankPay;

        // A deposit at the company's own bank is not cash the bank can pay itself from.
        var paidFrom = CompanyBankingService.DebitByAccount(
            bankAccounts, actualBankPay, amount, deposit.CurrencyCode,
            (CompanyBankingService.FindPreferredAccount(bankAccounts, deposit.CurrencyCode, deposit.Id)
                ?? CompanyBankingService.FindAnyPreferredAccount(bankAccounts, deposit.Id))?.Id, deposit.Id);
        // Some older balances were never counted in the total, which must not go negative for them.
        bank.TotalDeposits = Math.Max(0m, bank.TotalDeposits - amount);

        if (centralBankCoverage > 0m)
        {
            // Central bank injects the shortfall directly — bank owes it back
            bank.CentralBankDebt += centralBankCoverage;
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = bank.CompanyId,
                BuildingId = bank.Id,
                BankAccountId = paidFrom[0].AccountId,
                Category = LedgerCategory.CentralBankBorrow,
                Description = $"Central bank emergency funding covering withdrawal shortfall of {centralBankCoverage:C0}",
                Amount = centralBankCoverage,
                RecordedAtTick = tick,
                RecordedAtUtc = DateTime.UtcNow,
            });
        }

        // The whole payout, also the part the central bank funds: that part is booked as money coming in above.
        foreach (var share in paidFrom)
        {
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = bank.CompanyId,
                BuildingId = bank.Id,
                BankAccountId = share.AccountId,
                Category = LedgerCategory.BankAccountTransferOut,
                Description = $"Customer withdrawal paid to {customerName}",
                Amount = -share.Amount,
                RecordedAtTick = tick,
                RecordedAtUtc = DateTime.UtcNow,
            });
        }
    }
}
