using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbInitializer
{
    /// <summary>
    /// NPC financiers bought bank lots without the base capital before #810. Those banks never open, so the lot goes
    /// back on the market and the NPC gets what it paid.
    /// </summary>
    internal static async Task ReleaseUnopenedNpcBanksAsync(AppDbContext db)
    {
        var banks = await db.Buildings
            .Where(building => building.Type == BuildingType.Bank
                && !building.BaseCapitalDeposited
                && !building.IsGovernmentOwned
                && building.DestroyedAtUtc == null
                && db.NpcCompanies.Any(npc => npc.CompanyId == building.CompanyId))
            .ToListAsync();
        if (banks.Count == 0)
        {
            return;
        }

        var currentTick = await db.GameStates.AsNoTracking().OrderBy(state => state.Id).Select(state => state.CurrentTick).FirstOrDefaultAsync();
        foreach (var bank in banks)
        {
            var paid = -await db.LedgerEntries
                .Where(entry => entry.BuildingId == bank.Id && entry.Category == LedgerCategory.PropertyPurchase)
                .SumAsync(entry => entry.Amount);
            var currency = await db.Cities.Where(city => city.Id == bank.CityId).Select(city => city.CurrencyCode).FirstAsync();
            if (paid > 0m)
            {
                var account = await CompanyBankingService.EnsurePreferredAccountAsync(db, bank.CompanyId, currency);
                account.Balance += paid;
                account.ConcurrencyToken = Guid.NewGuid();
                db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(), CompanyId = bank.CompanyId, BuildingId = bank.Id, BankAccountId = account.Id,
                    Category = LedgerCategory.BuildingSale, Description = "Refund for a bank lot that was never opened",
                    Amount = paid, RecordedAtTick = currentTick, RecordedAtUtc = DateTime.UtcNow,
                });
            }

            foreach (var lot in await db.BuildingLots.Where(lot => lot.BuildingId == bank.Id).ToListAsync())
            {
                (lot.OwnerCompanyId, lot.BuildingId) = (null, null);
                lot.ConcurrencyToken = Guid.NewGuid();
            }

            bank.DestroyedAtUtc = DateTime.UtcNow;
            bank.DestroyedReason = BuildingDestructionReason.Other;
            (bank.IsForSale, bank.AskingPrice, bank.ListedAtUtc) = (false, null, null);
            (bank.IsUnderConstruction, bank.ConstructionCompletesAtTick) = (false, null);
            bank.ConcurrencyToken = Guid.NewGuid();
            // Saved one by one, so a second bank of the same company sees the refunded account.
            await db.SaveChangesAsync();
        }
    }
}
