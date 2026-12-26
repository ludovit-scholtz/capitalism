using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>
/// Result of purging a single player's game data from the shard.
/// </summary>
public sealed record PlayerAccountPurgeResult(
    bool PlayerFound,
    int CompaniesRemoved,
    int BuildingsDestroyed,
    int BanksTransferredToGovernment);

/// <summary>
/// Removes all of a player's game data from this game server when their master
/// account is deleted. Banks owned by the player are transferred to the government
/// (with public 0% deposit / 20% lending rates) so depositors keep their accounts;
/// every other building is destroyed and the player record is removed.
/// </summary>
public sealed class PlayerAccountPurgeService(AppDbContext db)
{
    private const decimal GovernmentDepositRatePercent = 0m;
    private const decimal GovernmentLendingRatePercent = 20m;

    public async Task<PlayerAccountPurgeResult> PurgeAsync(string playerEmail, CancellationToken cancellationToken)
    {
        var normalizedEmail = playerEmail.Trim().ToLowerInvariant();

        // The government system actor must never be purged.
        if (string.Equals(normalizedEmail, GovernmentActorConstants.GovernmentEmail, StringComparison.OrdinalIgnoreCase))
        {
            return new PlayerAccountPurgeResult(false, 0, 0, 0);
        }

        // A purge rewrites bank deposit totals, which a running tick also adds interest to.
        using var orderBook = await StockLimitOrderMatchingService.LockOrderBookAsync(cancellationToken);
        var player = await db.Players.FirstOrDefaultAsync(p => p.Email.ToLower() == normalizedEmail, cancellationToken);
        if (player is null)
        {
            return new PlayerAccountPurgeResult(false, 0, 0, 0);
        }

        var governmentCompanyId = await ResolveGovernmentCompanyIdAsync(cancellationToken);

        var companies = await db.Companies
            .Where(company => company.PlayerId == player.Id)
            .ToListAsync(cancellationToken);
        var companyIds = companies.Select(company => company.Id).ToHashSet();

        var buildings = await db.Buildings
            .Where(building => companyIds.Contains(building.CompanyId))
            .ToListAsync(cancellationToken);

        var bankBuildings = buildings.Where(building => building.Type == BuildingType.Bank).ToList();
        var nonBankBuildings = buildings.Where(building => building.Type != BuildingType.Bank).ToList();
        var nonBankBuildingIds = nonBankBuildings.Select(building => building.Id).ToHashSet();

        await RefundOffersOnBuildingsAsync(buildings, companyIds, cancellationToken);
        await ReleaseOwnOffersAsync(companyIds, cancellationToken);
        // Before the banks change hands, while every account still shows who of the player's companies owns it.
        await HandOverDepositCashAsync(player.Id, bankBuildings, companyIds, governmentCompanyId, cancellationToken);
        await TransferBanksToGovernmentAsync(bankBuildings, companyIds, governmentCompanyId, cancellationToken);
        await DestroyNonBankBuildingsAsync(nonBankBuildingIds, cancellationToken);
        // Before any account is removed: EF refuses to delete an account that a tracked order still points at.
        await RemoveLimitOrdersAsync(player.Id, companyIds, cancellationToken);
        await RemoveCompanyScopedDataAsync(companyIds, cancellationToken);
        await ReassignRateHistoryAsync(player.Id, cancellationToken);

        await RemovePersonalAccountsAsync(player.Id, cancellationToken);

        db.Buildings.RemoveRange(nonBankBuildings);
        db.Companies.RemoveRange(companies);
        db.Players.Remove(player);

        await db.SaveChangesAsync(cancellationToken);

        return new PlayerAccountPurgeResult(
            PlayerFound: true,
            CompaniesRemoved: companies.Count,
            BuildingsDestroyed: nonBankBuildings.Count,
            BanksTransferredToGovernment: bankBuildings.Count);
    }

    /// <summary>
    /// Other players' pending offers on the player's buildings are rejected and their money returned: an offer is deleted
    /// with a destroyed building, and nobody would answer one on a bank the government takes over.
    /// </summary>
    private async Task RefundOffersOnBuildingsAsync(
        IReadOnlyCollection<Building> buildings, IReadOnlySet<Guid> companyIds, CancellationToken cancellationToken)
    {
        var names = buildings.ToDictionary(building => building.Id, building => building.Name);
        var buildingIds = names.Keys.ToList();
        var offers = await db.BuildingSaleOffers
            .Where(offer => buildingIds.Contains(offer.BuildingId)
                && offer.Status == BuildingSaleOfferStatus.Pending
                && !companyIds.Contains(offer.BuyerCompanyId))
            .ToListAsync(cancellationToken);
        if (offers.Count == 0)
        {
            return;
        }

        var currentTick = await db.GameStates.AsNoTracking().Select(state => state.CurrentTick)
            .FirstOrDefaultDeterministicAsync(cancellationToken);
        foreach (var offer in offers)
        {
            await Types.Mutation.ReleaseOfferEscrowAsync(db, offer.BuyerCompanyId, offer.EscrowAmount, offer.EscrowCurrencyCode);
            offer.EscrowAmount = 0m;
            offer.Status = BuildingSaleOfferStatus.Rejected;
            offer.ResolvedAtUtc = DateTime.UtcNow;
            offer.OfferVersion = Guid.NewGuid();
            PlayerNotificationService.Add(
                db,
                offer.BuyerPlayerId,
                PlayerNotificationType.BuildingOfferRejected,
                "Offer rejected",
                $"Your offer for {names[offer.BuildingId]} was cancelled because its owner left the game. Your money was returned.",
                currentTick);
        }
    }

    /// <summary>
    /// Money held in the player's own pending offers goes back first, so that it counts as their cash when their bank's
    /// depositors are covered. The offers themselves are deleted with the companies.
    /// </summary>
    private async Task ReleaseOwnOffersAsync(IReadOnlySet<Guid> companyIds, CancellationToken cancellationToken)
    {
        var offers = await db.BuildingSaleOffers
            .Where(offer => companyIds.Contains(offer.BuyerCompanyId) && offer.Status == BuildingSaleOfferStatus.Pending)
            .ToListAsync(cancellationToken);
        foreach (var offer in offers)
        {
            await Types.Mutation.ReleaseOfferEscrowAsync(db, offer.BuyerCompanyId, offer.EscrowAmount, offer.EscrowCurrencyCode);
            offer.EscrowAmount = 0m;
        }
    }

    /// <summary>
    /// Removes the player's wallets and deposits, which would have no owner once the player row is gone. Personal
    /// accounts open empty and nothing that fills them raises a bank's total deposits, so nothing is subtracted.
    /// </summary>
    private async Task RemovePersonalAccountsAsync(Guid playerId, CancellationToken cancellationToken)
    {
        var accounts = await db.BankAccounts
            .Where(account => account.PlayerId == playerId && account.CompanyId == null)
            .ToListAsync(cancellationToken);
        db.BankAccounts.RemoveRange(accounts);
    }

    /// <summary>
    /// Removes every limit order (and its executions) the purge would leave broken: placed by the player or their
    /// companies, for a purged company's shares, or settled on a deleted account. Orders restrict deleting that account.
    /// Cash still reserved returns to the settlement account unless the account is deleted too.
    /// </summary>
    private async Task RemoveLimitOrdersAsync(Guid playerId, IReadOnlySet<Guid> companyIds, CancellationToken cancellationToken)
    {
        // Every account of the player or their companies is deleted, except those just handed to the government
        // (their tracked owner has already changed, so the check happens in memory).
        var ownedAccounts = await db.BankAccounts
            .Where(account => account.PlayerId == playerId
                || (account.CompanyId != null && companyIds.Contains(account.CompanyId.Value)))
            .ToListAsync(cancellationToken);
        var deletedAccountIds = ownedAccounts
            .Where(account => account.CompanyId is { } owner ? companyIds.Contains(owner) : account.PlayerId == playerId)
            .Select(account => account.Id)
            .ToList();
        var orders = await db.LimitOrders
            .Include(order => order.SettlementBankAccount)
            .Where(order => order.OwnerPlayerId == playerId
                || (order.OwnerCompanyId != null && companyIds.Contains(order.OwnerCompanyId.Value))
                || companyIds.Contains(order.CompanyId)
                || deletedAccountIds.Contains(order.SettlementBankAccountId))
            .ToListAsync(cancellationToken);
        if (orders.Count == 0)
        {
            return;
        }

        foreach (var order in orders.Where(o => o.ReservedCashRemaining > 0m && !deletedAccountIds.Contains(o.SettlementBankAccountId)))
        {
            order.SettlementBankAccount.Balance += order.ReservedCashRemaining;
            // So that a tick holding the old balance cannot save over the refund.
            order.SettlementBankAccount.ConcurrencyToken = Guid.NewGuid();
        }

        var orderIds = orders.Select(order => order.Id).ToList();
        var executions = await db.LimitOrderExecutions
            .Where(execution => orderIds.Contains(execution.BuyOrderId) || orderIds.Contains(execution.SellOrderId))
            .ToListAsync(cancellationToken);
        db.LimitOrderExecutions.RemoveRange(executions);
        db.LimitOrders.RemoveRange(orders);
    }

    private static void ReleaseFromBankTotals(IEnumerable<BankAccount> accounts)
    {
        foreach (var account in accounts.Where(a => a.DepositedAtTick != null && a.ClosedAtUtc == null && a.BankBuilding != null))
        {
            account.BankBuilding!.TotalDeposits = Math.Max(0m, account.BankBuilding.TotalDeposits - account.Balance);
        }
    }

    /// <summary>
    /// A transferred bank keeps its applied rate history, which may not point at a removed player. Rate changes the
    /// player had only scheduled are dropped: the tick would otherwise apply them to the government bank.
    /// </summary>
    private async Task ReassignRateHistoryAsync(Guid playerId, CancellationToken cancellationToken)
    {
        var history = await db.BankDepositRateHistories
            .Where(entry => entry.ChangedByPlayerId == playerId)
            .ToListAsync(cancellationToken);
        if (history.Count == 0)
        {
            return;
        }

        var governmentPlayerId = await db.Players
            .Where(p => p.Email == GovernmentActorConstants.GovernmentEmail)
            .Select(p => p.Id)
            .SingleAsync(cancellationToken);
        db.BankDepositRateHistories.RemoveRange(history.Where(entry => !entry.IsApplied));
        foreach (var entry in history.Where(entry => entry.IsApplied))
        {
            entry.ChangedByPlayerId = governmentPlayerId;
        }
    }

    private async Task<Guid?> ResolveGovernmentCompanyIdAsync(CancellationToken cancellationToken)
    {
        return await db.Companies
            .Where(company => company.Player.Email == GovernmentActorConstants.GovernmentEmail)
            .Select(company => (Guid?)company.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task TransferBanksToGovernmentAsync(
        IReadOnlyCollection<Building> bankBuildings,
        IReadOnlySet<Guid> companyIds,
        Guid? governmentCompanyId,
        CancellationToken cancellationToken)
    {
        if (bankBuildings.Count == 0 || governmentCompanyId is null)
        {
            return;
        }

        var bankBuildingIds = bankBuildings.Select(building => building.Id).ToHashSet();

        foreach (var bank in bankBuildings)
        {
            bank.CompanyId = governmentCompanyId.Value;
            bank.IsGovernmentOwned = true;
            // Nobody acts for the government on an offer, so the bank does not stay listed.
            bank.IsForSale = false;
            bank.AskingPrice = null;
            bank.ListedAtUtc = null;
            bank.DepositInterestRatePercent = GovernmentDepositRatePercent;
            bank.LendingInterestRatePercent = GovernmentLendingRatePercent;
            bank.PendingDepositInterestRatePercent = null;
            bank.PendingDepositRateEffectiveTick = null;
        }

        // Reassign the bank's own operating/base-capital accounts to the government so the
        // transferred bank stays solvent. Depositor accounts (owned by other players) keep
        // pointing at the now-government bank building and are untouched.
        var bankOwnedAccounts = await db.BankAccounts
            .Where(account => account.BankBuildingId != null
                && bankBuildingIds.Contains(account.BankBuildingId.Value)
                && account.CompanyId != null
                && companyIds.Contains(account.CompanyId.Value))
            .ToListAsync(cancellationToken);
        foreach (var account in bankOwnedAccounts)
        {
            account.CompanyId = governmentCompanyId.Value;
            account.IsGovernmentAccount = true;
        }

        // Loan offers issued by the transferred bank now belong to the government.
        var loanOffers = await db.LoanOffers
            .Where(offer => bankBuildingIds.Contains(offer.BankBuildingId)
                && companyIds.Contains(offer.LenderCompanyId))
            .ToListAsync(cancellationToken);
        foreach (var offer in loanOffers)
        {
            offer.LenderCompanyId = governmentCompanyId.Value;
        }

        var loans = await db.Loans
            .Where(loan => bankBuildingIds.Contains(loan.BankBuildingId)
                && companyIds.Contains(loan.LenderCompanyId))
            .ToListAsync(cancellationToken);
        foreach (var loan in loans)
        {
            loan.LenderCompanyId = governmentCompanyId.Value;
        }
    }

    /// <summary>
    /// Customers' deposits were paid into the owner's accounts, which the purge deletes. The government now owes those
    /// deposits, so it takes over that much of the owner's cash in the same currency, as far as there is any. Ordinary
    /// accounts at the bank pass to the government with it, so what they hold already counts.
    /// </summary>
    private async Task HandOverDepositCashAsync(
        Guid playerId,
        IReadOnlyCollection<Building> bankBuildings,
        IReadOnlySet<Guid> companyIds,
        Guid? governmentCompanyId,
        CancellationToken cancellationToken)
    {
        if (bankBuildings.Count == 0 || governmentCompanyId is null)
        {
            return;
        }

        var bankIds = bankBuildings.Select(building => building.Id).ToList();
        var accountsAtBanks = await db.BankAccounts
            .Where(account => account.BankBuildingId != null && bankIds.Contains(account.BankBuildingId.Value)
                && account.ClosedAtUtc == null)
            .ToListAsync(cancellationToken);
        bool IsPurged(BankAccount account)
            => account.CompanyId is { } owner ? companyIds.Contains(owner) : account.PlayerId == playerId;
        var owedDeposits = accountsAtBanks
            .GroupBy(account => (BankId: account.BankBuildingId!.Value, account.CurrencyCode))
            .Select(group => (group.Key.BankId, group.Key.CurrencyCode, Amount:
                group.Where(account => account.IsBankDeposit && !account.IsBaseCapitalDeposit && !IsPurged(account))
                    .Sum(account => account.Balance)
                - group.Where(account => !account.IsBankDeposit && IsPurged(account)).Sum(account => account.Balance)))
            .ToList();

        var ownerAccounts = await db.BankAccounts
            .Where(account => account.CompanyId != null && companyIds.Contains(account.CompanyId.Value)
                && account.ClosedAtUtc == null)
            .ToListAsync(cancellationToken);
        // Accounts at these banks pass over anyway, and deposits elsewhere are not spendable cash. Money reserved by
        // open buy orders counts: the purge removes the orders and would drop it with the account.
        var spendable = ownerAccounts
            .Where(account => !account.IsBankDeposit
                && !(account.BankBuildingId is { } bankId && bankIds.Contains(bankId)))
            .ToList();
        var spendableIds = spendable.Select(account => account.Id).ToList();
        var reserved = (await db.LimitOrders.AsNoTracking()
                .Where(order => spendableIds.Contains(order.SettlementBankAccountId) && order.ReservedCashRemaining > 0m)
                .Select(order => new { order.SettlementBankAccountId, order.ReservedCashRemaining })
                .ToListAsync(cancellationToken))
            .ToLookup(order => order.SettlementBankAccountId, order => order.ReservedCashRemaining);
        var cash = spendable
            .GroupBy(account => account.CurrencyCode)
            .ToDictionary(group => group.Key, group => group.Sum(account => account.Balance + reserved[account.Id].Sum()));

        var currentTick = await db.GameStates.AsNoTracking().Select(state => state.CurrentTick)
            .FirstOrDefaultDeterministicAsync(cancellationToken);
        foreach (var (bankId, currencyCode, owed) in owedDeposits)
        {
            var amount = Math.Min(owed, cash.GetValueOrDefault(currencyCode));
            if (amount <= 0m)
            {
                continue;
            }

            // An ordinary account: money paid into one of the government's own deposits would miss that bank's total.
            var destination = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(
                db, governmentCompanyId.Value, currencyCode, cancellationToken);

            cash[currencyCode] -= amount;
            destination.Balance += amount;
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = governmentCompanyId.Value,
                BuildingId = bankId,
                BankAccountId = destination.Id,
                Category = LedgerCategory.BankAccountTransferIn,
                Description = "Customer deposits taken over from a removed bank owner",
                Amount = amount,
                RecordedAtTick = currentTick,
                RecordedAtUtc = DateTime.UtcNow,
            });
        }
    }

    private async Task DestroyNonBankBuildingsAsync(
        IReadOnlySet<Guid> buildingIds,
        CancellationToken cancellationToken)
    {
        if (buildingIds.Count == 0)
        {
            return;
        }

        // Remove dependents that do not cascade or are restricted on Building deletion.
        var salesRecords = await db.PublicSalesRecords
            .Where(record => buildingIds.Contains(record.BuildingId))
            .ToListAsync(cancellationToken);
        db.PublicSalesRecords.RemoveRange(salesRecords);

        var inventories = await db.Inventories
            .Where(inventory => buildingIds.Contains(inventory.BuildingId))
            .ToListAsync(cancellationToken);
        db.Inventories.RemoveRange(inventories);

        var units = await db.BuildingUnits
            .Where(unit => buildingIds.Contains(unit.BuildingId))
            .ToListAsync(cancellationToken);
        db.BuildingUnits.RemoveRange(units);

        var energyListings = await db.EnergyListings
            .Where(listing => buildingIds.Contains(listing.BuildingId))
            .ToListAsync(cancellationToken);
        db.EnergyListings.RemoveRange(energyListings);

        // Detach destroyed buildings from any loan collateral references.
        var collateralLoans = await db.Loans
            .Where(loan => loan.CollateralBuildingId != null && buildingIds.Contains(loan.CollateralBuildingId.Value))
            .ToListAsync(cancellationToken);
        foreach (var loan in collateralLoans)
        {
            loan.CollateralBuildingId = null;
        }
    }

    private async Task RemoveCompanyScopedDataAsync(
        IReadOnlySet<Guid> companyIds,
        CancellationToken cancellationToken)
    {
        if (companyIds.Count == 0)
        {
            return;
        }

        // Loans and loan offers borrowed/issued by the purged companies. Those of a bank just handed to the government
        // (not saved yet) still match the query on the lender, so filter again in memory to keep them.
        var loans = await db.Loans
            .Where(loan => companyIds.Contains(loan.BorrowerCompanyId) || companyIds.Contains(loan.LenderCompanyId))
            .ToListAsync(cancellationToken);
        db.Loans.RemoveRange(loans.Where(loan => companyIds.Contains(loan.BorrowerCompanyId) || companyIds.Contains(loan.LenderCompanyId)));

        var loanOffers = await db.LoanOffers
            .Where(offer => companyIds.Contains(offer.LenderCompanyId))
            .ToListAsync(cancellationToken);
        db.LoanOffers.RemoveRange(loanOffers.Where(offer => companyIds.Contains(offer.LenderCompanyId)));

        // Government / supply contracts referencing the purged companies.
        var supplyContracts = await db.SupplyContracts
            .Where(contract => companyIds.Contains(contract.SellerCompanyId) || companyIds.Contains(contract.BuyerCompanyId))
            .ToListAsync(cancellationToken);
        db.SupplyContracts.RemoveRange(supplyContracts);

        var fulfillments = await db.ContractFulfillments
            .Where(fulfillment => companyIds.Contains(fulfillment.CompanyId))
            .ToListAsync(cancellationToken);
        db.ContractFulfillments.RemoveRange(fulfillments);

        var bids = await db.ContractBids
            .Where(bid => companyIds.Contains(bid.CompanyId))
            .ToListAsync(cancellationToken);
        db.ContractBids.RemoveRange(bids);

        // Public sales records owned by the purged companies (restricted on Company deletion).
        var salesRecords = await db.PublicSalesRecords
            .Where(record => companyIds.Contains(record.CompanyId))
            .ToListAsync(cancellationToken);
        db.PublicSalesRecords.RemoveRange(salesRecords);

        // Media / brand campaigns that target the purged companies (restricted otherwise).
        var mediaUnits = await db.MediaHouseUnits
            .Where(unit => companyIds.Contains(unit.TargetCompanyId))
            .ToListAsync(cancellationToken);
        db.MediaHouseUnits.RemoveRange(mediaUnits);

        var brandQualityRecords = await db.BrandQualityRecords
            .Where(record => companyIds.Contains(record.TargetCompanyId))
            .ToListAsync(cancellationToken);
        db.BrandQualityRecords.RemoveRange(brandQualityRecords);

        // Shareholdings in or owned by the purged companies.
        var shareholdings = await db.Shareholdings
            .Where(holding => companyIds.Contains(holding.CompanyId)
                || (holding.OwnerCompanyId != null && companyIds.Contains(holding.OwnerCompanyId.Value)))
            .ToListAsync(cancellationToken);
        db.Shareholdings.RemoveRange(shareholdings);

        // Operating bank accounts of the purged companies (deposits at others' banks included).
        var loadedAccounts = await db.BankAccounts
            .Include(account => account.BankBuilding)
            .Where(account => account.CompanyId != null && companyIds.Contains(account.CompanyId.Value))
            .ToListAsync(cancellationToken);
        // The query filters on stored values: accounts just handed to the government (not saved yet) still match it,
        // but their tracked owner has changed, so filter again in memory to keep them.
        var companyAccounts = loadedAccounts.Where(account => companyIds.Contains(account.CompanyId!.Value)).ToList();
        ReleaseFromBankTotals(companyAccounts);
        db.BankAccounts.RemoveRange(companyAccounts);
    }
}
