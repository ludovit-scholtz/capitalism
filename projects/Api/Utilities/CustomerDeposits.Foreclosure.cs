using System.Globalization;
using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

public static partial class CustomerDeposits
{
    /// <summary>
    /// A foreclosed bank hands every customer their money back: it pays each deposit into the depositor's ordinary account
    /// of that currency, borrowing from the central bank what its cash does not cover, and the deposit is closed. The
    /// company's own deposit at its own bank stays, since that money is already its own.
    /// </summary>
    public static async Task ReturnAllAsync(AppDbContext db, Building bank, long tick, CancellationToken cancellationToken = default)
    {
        var deposits = await db.BankAccounts
            .Where(account => account.BankBuildingId == bank.Id && account.ClosedAtUtc == null && account.DepositedAtTick != null
                && !account.IsBaseCapitalDeposit && account.CompanyId != bank.CompanyId && account.Balance > 0m)
            .OrderBy(account => account.Id)
            .ToListAsync(cancellationToken);

        foreach (var deposit in deposits)
        {
            var amount = deposit.Balance;
            var owner = deposit.CompanyId is Guid companyId
                ? await db.Companies.Where(company => company.Id == companyId)
                    .Select(company => new { company.PlayerId, company.Name }).FirstOrDefaultAsync(cancellationToken)
                : null;
            var playerId = owner?.PlayerId ?? deposit.PlayerId;
            if (playerId is null)
            {
                continue;
            }

            var target = deposit.CompanyId is Guid depositor
                ? await OrdinaryAccountAsync(db, depositor, deposit.CurrencyCode, cancellationToken)
                : await PersonalBankAccountService.EnsureTrackedAccountAsync(db, playerId.Value, deposit.CurrencyCode, cancellationToken);

            await PayFromBankAsync(db, bank, deposit, amount, tick, owner?.Name ?? "a depositor", cancellationToken);
            deposit.Balance = 0m;
            deposit.ConcurrencyToken = Guid.NewGuid();
            // An emptied deposit that orders still settle on stays open for what they return.
            if (!await StockLimitOrderMatchingService.HasOpenOrdersAsync(db, deposit.Id))
            {
                deposit.ClosedAtTick = tick;
                deposit.ClosedAtUtc = DateTime.UtcNow;
            }

            target.Balance += amount;
            target.ConcurrencyToken = Guid.NewGuid();
            if (deposit.CompanyId is Guid paid)
            {
                var description = $"Deposit returned: {bank.Name} was closed";
                db.LedgerEntries.Add(Row(paid, bank.Id, deposit.Id, LedgerCategory.BankAccountTransferOut, -amount, description, tick));
                db.LedgerEntries.Add(Row(paid, bank.Id, target.Id, LedgerCategory.DepositWithdrawn, amount, description, tick));
            }

            PlayerNotificationService.Add(
                db,
                playerId.Value,
                PlayerNotificationType.Generic,
                "Deposit returned",
                $"{bank.Name} was closed. Your deposit of {amount.ToString("N2", CultureInfo.InvariantCulture)} {deposit.CurrencyCode} is in account {target.AccountNumber}.",
                tick,
                companyId: deposit.CompanyId,
                bankAccountId: target.Id);
        }
    }

    private static async Task<BankAccount> OrdinaryAccountAsync(
        AppDbContext db, Guid companyId, string currencyCode, CancellationToken cancellationToken)
    {
        var accounts = await db.BankAccounts
            .Where(account => account.CompanyId == companyId && account.ClosedAtUtc == null && !account.IsBaseCapitalDeposit)
            .ToListAsync(cancellationToken);
        return CompanyBankingService.FindPreferredAccount(accounts, currencyCode)
            ?? await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(db, companyId, currencyCode, cancellationToken);
    }
}
