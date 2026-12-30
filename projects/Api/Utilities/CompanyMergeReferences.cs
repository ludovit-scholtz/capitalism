using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>
/// Hands an absorbed company's history, debts and obligations to the company that takes it over. They point at it by
/// restricting foreign keys, so it cannot be removed before this. Call after its buildings have changed hands.
/// The sales and brand history is too long to load, so a relational database updates it at once: call this in a transaction.
/// </summary>
public static class CompanyMergeReferences
{
    public static async Task MoveAsync(AppDbContext db, Company absorbed, Company destination, long currentTick)
    {
        var (from, to) = (absorbed.Id, destination.Id);

        if (db.Database.IsRelational())
        {
            await db.PublicSalesRecords.Where(r => r.CompanyId == from)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.CompanyId, to));
            await db.BrandQualityRecords.Where(r => r.TargetCompanyId == from)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.TargetCompanyId, to));
        }
        else
        {
            foreach (var record in await db.PublicSalesRecords.Where(r => r.CompanyId == from).ToListAsync())
            {
                record.CompanyId = to;
            }

            foreach (var record in await db.BrandQualityRecords.Where(r => r.TargetCompanyId == from).ToListAsync())
            {
                record.TargetCompanyId = to;
            }
        }

        // Goods on their way are only on the route, which would be deleted with the company.
        foreach (var route in await db.InterCityTradeRoutes.Where(r => r.CompanyId == from).ToListAsync())
        {
            route.CompanyId = to;
        }

        foreach (var fulfillment in await db.ContractFulfillments.Where(f => f.CompanyId == from).ToListAsync())
        {
            fulfillment.CompanyId = to;
        }

        foreach (var contract in await db.GovernmentContracts.Where(c => c.WinnerCompanyId == from).ToListAsync())
        {
            contract.WinnerCompanyId = to;
        }

        foreach (var payment in await db.DividendPayments.Where(p => p.RecipientCompanyId == from).ToListAsync())
        {
            payment.RecipientCompanyId = to;
        }

        foreach (var listing in await db.EnergyListings.Where(l => l.CompanyId == from).ToListAsync())
        {
            listing.CompanyId = to;
        }

        // Pending ones are cancelled before this; the rest is history.
        foreach (var offer in await db.BuildingSaleOffers.Where(o => o.BuyerCompanyId == from).ToListAsync())
        {
            offer.BuyerCompanyId = to;
        }

        await MoveBidsAsync(db, from, to);
        await MoveCityUnlocksAsync(db, from, to);
        await MoveSupplyContractsAsync(db, from, to, currentTick);
        await MoveLoansAsync(db, from, to);
        await MoveCampaignsAsync(db, from, destination);
    }

    /// <summary>
    /// The winning price of an awarded contract is read from the winner's bid, so bids pass on. Where both companies
    /// bid on one contract, the successor keeps its own bid unless the absorbed company's bid won it.
    /// </summary>
    private static async Task MoveBidsAsync(AppDbContext db, Guid from, Guid to)
    {
        var bids = await db.ContractBids.Include(b => b.Contract).Where(b => b.CompanyId == from).ToListAsync();
        var contractIds = bids.Select(b => b.ContractId).ToList();
        var own = await db.ContractBids
            .Where(b => b.CompanyId == to && contractIds.Contains(b.ContractId))
            .ToDictionaryAsync(b => b.ContractId);
        foreach (var bid in bids)
        {
            if (own.TryGetValue(bid.ContractId, out var other))
            {
                // MoveAsync has already put the successor's ID on a contract the absorbed company won, so ask the tracked original.
                if (db.Entry(bid.Contract).OriginalValues.GetValue<Guid?>(nameof(GovernmentContract.WinnerCompanyId)) != from)
                {
                    continue;
                }

                db.ContractBids.Remove(other);
            }

            bid.CompanyId = to;
        }
    }

    /// <summary>The buildings pass to the successor, so it keeps their cities unlocked.</summary>
    private static async Task MoveCityUnlocksAsync(AppDbContext db, Guid from, Guid to)
    {
        var unlockedCityIds = await db.CompanyCityUnlocks.Where(u => u.CompanyId == to).Select(u => u.CityId).ToListAsync();
        foreach (var unlock in await db.CompanyCityUnlocks.Where(u => u.CompanyId == from).ToListAsync())
        {
            if (!unlockedCityIds.Contains(unlock.CityId))
            {
                unlock.CompanyId = to;
            }
        }
    }

    /// <summary>
    /// Running contracts pass on. An offer still open does not: the other side never agreed to deal with the successor.
    /// Nor does a contract the successor would hold with itself.
    /// </summary>
    private static async Task MoveSupplyContractsAsync(AppDbContext db, Guid from, Guid to, long currentTick)
    {
        var contracts = await db.SupplyContracts
            .Where(c => c.SellerCompanyId == from || c.BuyerCompanyId == from)
            .ToListAsync();
        foreach (var contract in contracts)
        {
            if (contract.SellerCompanyId == from)
            {
                contract.SellerCompanyId = to;
            }

            if (contract.BuyerCompanyId == from)
            {
                contract.BuyerCompanyId = to;
            }

            var ends = contract.Status == SupplyContractStatus.Pending
                || (contract.Status == SupplyContractStatus.Active && contract.SellerCompanyId == contract.BuyerCompanyId);
            if (ends)
            {
                contract.Status = SupplyContractStatus.Cancelled;
                contract.CancelledAtTick = currentTick;
                contract.CancelledAtUtc = DateTime.UtcNow;
            }
        }
    }

    /// <summary>Debts pass on with the company. A loan the successor would owe itself is closed.</summary>
    private static async Task MoveLoansAsync(AppDbContext db, Guid from, Guid to)
    {
        foreach (var offer in await db.LoanOffers.Where(o => o.LenderCompanyId == from).ToListAsync())
        {
            offer.LenderCompanyId = to;
        }

        var loans = await db.Loans
            .Include(l => l.LoanOffer)
            .Include(l => l.CollateralBuilding)
            .Where(l => l.BorrowerCompanyId == from || l.LenderCompanyId == from)
            .ToListAsync();
        foreach (var loan in loans)
        {
            if (loan.BorrowerCompanyId == from)
            {
                loan.BorrowerCompanyId = to;
            }

            if (loan.LenderCompanyId == from)
            {
                loan.LenderCompanyId = to;
            }

            if (loan.BorrowerCompanyId == loan.LenderCompanyId && loan.Status != LoanStatus.Repaid)
            {
                // A missed payment may have put the collateral up for sale; with the debt gone, so is the listing.
                if (loan.CollateralBuilding is { DestroyedAtUtc: null } collateral)
                {
                    collateral.IsForSale = false;
                    collateral.AskingPrice = null;
                    collateral.ListedAtUtc = null;
                    collateral.ConcurrencyToken = Guid.NewGuid();
                }

                loan.Status = LoanStatus.Repaid;
                loan.RemainingPrincipal = 0m;
                loan.AccumulatedPenalty = 0m;
                loan.MissedPayments = 0;
                loan.PaymentsMade = loan.TotalPayments;
                loan.DefaultedAtTick = null;
                loan.ClosedAtUtc = DateTime.UtcNow;
                loan.LoanOffer.UsedCapacity = Math.Max(0m, loan.LoanOffer.UsedCapacity - loan.OriginalPrincipal);
            }

            loan.ConcurrencyToken = Guid.NewGuid();
        }
    }

    /// <summary>Other players' locks on the absorbed company now buy nothing, so their owners are told.</summary>
    public static async Task TellOthersAboutLocksAsync(AppDbContext db, Company absorbed, Guid mergingPlayerId, long currentTick)
    {
        // Units of the absorbed company itself follow it to the successor, lock and all.
        var liveIds = await db.BuildingUnits
            .Where(unit => unit.VendorLockCompanyId == absorbed.Id && unit.Building.CompanyId != absorbed.Id
                && unit.Building.Company.PlayerId != mergingPlayerId)
            .Select(unit => unit.Building.Company.PlayerId)
            .ToListAsync();
        var plannedIds = await db.BuildingConfigurationPlanUnits
            .Where(unit => unit.VendorLockCompanyId == absorbed.Id
                && unit.BuildingConfigurationPlan.Building.CompanyId != absorbed.Id
                && unit.BuildingConfigurationPlan.Building.Company.PlayerId != mergingPlayerId)
            .Select(unit => unit.BuildingConfigurationPlan.Building.Company.PlayerId)
            .ToListAsync();
        foreach (var playerId in liveIds.Concat(plannedIds).Distinct())
        {
            PlayerNotificationService.Add(
                db,
                playerId,
                PlayerNotificationType.VendorLockCompanyMerged,
                new NotificationText(
                    "supplierMerged",
                    "Your supplier was merged",
                    $"{absorbed.Name} was merged into another company. Purchasing units locked to it can no longer buy from it "
                + "(those that also use the global exchange still buy there); choose a new supplier.",
                    new { company = absorbed.Name }),
                currentTick,
                severity: PlayerNotificationSeverity.Warning);
        }
    }

    /// <summary>
    /// Campaigns for the absorbed brand now name the successor. One run by another player's media house stops, so that
    /// nobody pays to promote a company they did not choose.
    /// </summary>
    private static async Task MoveCampaignsAsync(AppDbContext db, Guid from, Company destination)
    {
        var campaigns = await db.MediaHouseUnits
            .Include(u => u.Building).ThenInclude(b => b.Company)
            .Where(u => u.TargetCompanyId == from)
            .ToListAsync();
        foreach (var campaign in campaigns)
        {
            campaign.TargetCompanyId = destination.Id;
            // The building may have just changed hands in memory, so its owner is read from the key, not the navigation.
            var owner = await db.Companies.FindAsync(campaign.Building.CompanyId);
            if (owner?.PlayerId != destination.PlayerId)
            {
                campaign.IsActive = false;
            }
        }
    }
}
