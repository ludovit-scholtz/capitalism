using Api.Data.Entities;
using Api.Types;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbInitializer
{
    /// <summary>What a placed bank was charged in every city before #728, whatever the currency.</summary>
    private const decimal FlatBaseCapital = 10_000_000m;

    /// <summary>
    /// Repairs player banks opened with the wrong base capital. Runs on every start and finds nothing the second time.
    /// Banks that paid more than their city requires (the flat amount) get the difference back. Banks that paid less keep
    /// what they have: their owner paid the price the game asked. A bank that a customer's deposit opened (before #727)
    /// has no capital at all, so it takes no new business until its owner pays it; its customers keep their money.
    /// </summary>
    internal static async Task RepairBankBaseCapitalAsync(AppDbContext db)
    {
        var tick = await db.GameStates.AsNoTracking().Select(state => state.CurrentTick).FirstOrDefaultDeterministicAsync();
        await RefundExcessBaseCapitalAsync(db, tick);
        await CloseBanksWithoutBaseCapitalAsync(db, tick);
    }

    private static async Task RefundExcessBaseCapitalAsync(AppDbContext db, long tick)
    {
        // Only an untouched flat payment is certainly a mistake: capital also falls in normal play.
        var accounts = await db.BankAccounts
            .Include(account => account.BankBuilding)
            .Where(account => account.IsBaseCapitalDeposit && account.ClosedAtUtc == null && account.CompanyId != null
                && account.Balance == FlatBaseCapital && !account.BankBuilding!.IsGovernmentOwned)
            .ToListAsync();
        foreach (var account in accounts)
        {
            var excess = FlatBaseCapital - Mutation.GetBaseCapitalRequirement(account.CurrencyCode);
            if (excess <= 0m)
            {
                continue;
            }

            var ordinary = await CompanyBankingService.EnsurePreferredAccountAsync(db, account.CompanyId!.Value, account.CurrencyCode);
            var bank = account.BankBuilding!;
            account.Balance -= excess;
            ordinary.Balance += excess;
            ordinary.ConcurrencyToken = Guid.NewGuid();
            bank.TotalDeposits = Math.Max(0m, bank.TotalDeposits - excess);

            var description = $"Excess base capital of {bank.Name} returned";
            db.LedgerEntries.AddRange(
                BaseCapitalRow(account.CompanyId.Value, ordinary.Id, LedgerCategory.DepositWithdrawn, excess, description, tick, bank.Id),
                BaseCapitalRow(account.CompanyId.Value, account.Id, LedgerCategory.BankAccountTransferOut, -excess, description, tick));
            await db.SaveChangesAsync();
        }
    }

    private static async Task CloseBanksWithoutBaseCapitalAsync(AppDbContext db, long tick)
    {
        var banks = await db.Buildings
            .Include(bank => bank.Company)
            .Where(bank => bank.Type == BuildingType.Bank && bank.BaseCapitalDeposited && !bank.IsGovernmentOwned
                && bank.DestroyedAtUtc == null
                && !db.BankAccounts.Any(account => account.BankBuildingId == bank.Id && account.IsBaseCapitalDeposit)
                // A bought bank keeps running: its buyer paid for one, and the seller's capital row may be purged since.
                && !db.BuildingSaleOffers.Any(offer => offer.BuildingId == bank.Id && offer.Status == BuildingSaleOfferStatus.Accepted))
            .ToListAsync();
        if (banks.Count == 0)
        {
            return;
        }

        foreach (var bank in banks)
        {
            bank.BaseCapitalDeposited = false;
            PlayerNotificationService.Add(
                db,
                bank.Company.PlayerId,
                PlayerNotificationType.Generic,
                new NotificationText(
                    "bankNeedsCapital",
                    "Bank needs its base capital",
                    $"{bank.Name} was opened without its base capital, so it takes no new deposits or loans until you pay it. Existing customers keep their money.",
                    new { bank = bank.Name }),
                tick,
                companyId: bank.CompanyId,
                buildingId: bank.Id);
        }

        await db.SaveChangesAsync();
    }

    private static LedgerEntry BaseCapitalRow(
        Guid companyId, Guid bankAccountId, string category, decimal amount, string description, long tick, Guid? buildingId = null) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        BuildingId = buildingId,
        BankAccountId = bankAccountId,
        Category = category,
        Description = description,
        Amount = amount,
        RecordedAtTick = tick,
        RecordedAtUtc = DateTime.UtcNow,
    };
}
