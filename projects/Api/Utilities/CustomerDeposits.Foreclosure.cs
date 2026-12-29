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
    public static async Task<IReadOnlyList<BankAccount>> ReturnAllAsync(AppDbContext db, Building bank, long tick, CancellationToken cancellationToken = default)
    {
        var deposits = await db.BankAccounts
            .Where(account => account.BankBuildingId == bank.Id && account.ClosedAtUtc == null && account.DepositedAtTick != null
                && !account.IsBaseCapitalDeposit && account.CompanyId != bank.CompanyId)
            .OrderBy(account => account.Id)
            .ToListAsync(cancellationToken);

        var paidInto = new List<BankAccount>();
        // Mid-tick the database still holds what the tick has already changed, so the loaded values decide.
        foreach (var deposit in deposits.Where(deposit => deposit.ClosedAtUtc == null))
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

            // An older order settling on the deposit moves to the same account, so that nothing it returns is left behind.
            var orders = await db.LimitOrders
                .Where(order => order.SettlementBankAccountId == deposit.Id
                    && (order.Status == LimitOrderStatus.Open || order.Status == LimitOrderStatus.PartiallyFilled))
                .ToListAsync(cancellationToken);
            if (amount <= 0m && orders.Count == 0)
            {
                Close(deposit, tick);
                continue;
            }

            var target = deposit.CompanyId is Guid depositor
                ? await OrdinaryAccountAsync(db, depositor, deposit.CurrencyCode, cancellationToken)
                : await PersonalBankAccountService.EnsureTrackedAccountAsync(db, playerId.Value, deposit.CurrencyCode, cancellationToken);
            if (amount > 0m)
            {
                await PayFromBankAsync(db, bank, deposit, amount, tick, owner?.Name ?? "a depositor", cancellationToken);
            }

            // Closed only once the money is on its way: a failed payout leaves it open for the startup repair.
            orders.ForEach(order => order.SettlementBankAccountId = target.Id);
            deposit.Balance = 0m;
            Close(deposit, tick);
            if (amount <= 0m)
            {
                continue;
            }

            paidInto.Add(target);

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

        return paidInto;
    }

    private static void Close(BankAccount deposit, long tick)
    {
        deposit.AlertMinBalanceThreshold = null;
        deposit.ClosedAtTick = tick;
        deposit.ClosedAtUtc = DateTime.UtcNow;
        deposit.ConcurrencyToken = Guid.NewGuid();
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
