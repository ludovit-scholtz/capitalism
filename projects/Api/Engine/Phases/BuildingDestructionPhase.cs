using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Engine.Phases;

/// <summary>
/// Handles the building destruction lifecycle for overdue/defaulted collateral buildings.
///
/// When a loan defaults and its collateral building is auto-listed for sale, the building
/// has <see cref="GameConstants.ForeclosureWindowTicks"/> ticks (3 game days = 72 ticks) to be sold.
/// If it remains unsold after this window:
///   - The building is marked as destroyed (<see cref="Building.DestroyedAtUtc"/> is set).
///   - The collateral appraised value is treated as liquidation proceeds.
///   - Outstanding debt is paid to the lender from proceeds; any surplus is returned to the borrower.
///   - The building lot is freed (made available for purchase again).
///   - A player notification is emitted.
/// </summary>
public sealed class BuildingDestructionPhase : ITickPhase
{
    public string Name => "BuildingDestruction";

    /// <summary>Runs just before player alerts so the destruction notification is included in the same tick.</summary>
    public int Order => 955;

    /// <inheritdoc cref="GameConstants.ForeclosureWindowTicks"/>
    public static long ForeclosureWindowTicks => GameConstants.ForeclosureWindowTicks;

    public async Task ProcessAsync(TickContext context)
    {
        // Find overdue/defaulted loans with collateral buildings that have passed the foreclosure window.
        var foreclosureDeadline = context.CurrentTick - GameConstants.ForeclosureWindowTicks;
        // DefaultedAtTick is recorded on the first missed payment (OVERDUE) and
        // remains set through DEFAULTED, so both statuses are valid here.
        var overdueDefaultedLoans = await context.Db.Loans
            .Where(l => (l.Status == LoanStatus.Overdue || l.Status == LoanStatus.Defaulted)
                && l.CollateralBuildingId != null
                && l.DefaultedAtTick != null
                && l.DefaultedAtTick <= foreclosureDeadline)
            .ToListAsync();

        var foreclosedBanks = new List<Building>();
        foreach (var loan in overdueDefaultedLoans)
        {
            var building = await context.Db.Buildings
                .FirstOrDefaultAsync(b => b.Id == loan.CollateralBuildingId!.Value && b.DestroyedAtUtc == null);

            if (building is null)
            {
                // Already destroyed or manually sold — clear the reference so we don't recheck.
                loan.CollateralBuildingId = null;
                loan.ConcurrencyToken = Guid.NewGuid();
                continue;
            }

            if (building.CompanyId != loan.BorrowerCompanyId)
            {
                LoanCollateralSecurityAuditLogger.Add(
                    context.Db,
                    Guid.Empty,
                    action: "FORECLOSURE",
                    reason: "COLLATERAL_OWNERSHIP_CONFLICT",
                    loanId: loan.Id,
                    buildingId: building.Id,
                    detail: $"Borrower company {loan.BorrowerCompanyId} does not own collateral building (owner {building.CompanyId}).",
                    isDeadLetter: true);
                continue;
            }

            var latestLoanToken = await context.Db.Loans
                .AsNoTracking()
                .Where(candidate => candidate.Id == loan.Id)
                .Select(candidate => candidate.ConcurrencyToken)
                .FirstOrDefaultAsync();
            var latestBuildingToken = await context.Db.Buildings
                .AsNoTracking()
                .Where(candidate => candidate.Id == building.Id)
                .Select(candidate => candidate.ConcurrencyToken)
                .FirstOrDefaultAsync();
            if (latestLoanToken != loan.ConcurrencyToken
                || latestBuildingToken != building.ConcurrencyToken)
            {
                LoanCollateralSecurityAuditLogger.Add(
                    context.Db,
                    Guid.Empty,
                    action: "FORECLOSURE",
                    reason: "FORECLOSURE_CONCURRENT_MODIFICATION",
                    loanId: loan.Id,
                    buildingId: building.Id,
                    detail: "Loan/building token mismatch before foreclosure commit.",
                    isDeadLetter: true);
                continue;
            }

            // Only destroy if the building is still for sale (it could have been sold via the market).
            if (!building.IsForSale)
            {
                // Sold — clear so we don't keep re-checking.
                loan.CollateralBuildingId = null;
                loan.ConcurrencyToken = Guid.NewGuid();
                continue;
            }

            var buildingCurrencyCode = context.CitiesById.TryGetValue(building.CityId, out var buildingCity)
                ? buildingCity.CurrencyCode
                : "EUR";
            var loanCurrencyCode = context.BuildingsById.TryGetValue(loan.BankBuildingId, out var bankBuilding)
                && context.CitiesById.TryGetValue(bankBuilding.CityId, out var bankCity)
                ? bankCity.CurrencyCode
                : buildingCurrencyCode;

            var collateralAppraisedInBuildingCurrency = decimal.Round(
                FxRateHelper.ConvertAmount(
                    Math.Max(0m, loan.CollateralAppraisedValue ?? 0m),
                    loanCurrencyCode,
                    buildingCurrencyCode,
                    context.EurFxRates),
                2,
                MidpointRounding.AwayFromZero);

            var liquidationProceeds = decimal.Round(
                collateralAppraisedInBuildingCurrency * GameConstants.ForeclosureRefundFraction,
                2,
                MidpointRounding.AwayFromZero);
            var debtOutstandingLoanCurrency = decimal.Round(Math.Max(0m, loan.RemainingPrincipal), 2, MidpointRounding.AwayFromZero);
            var debtOutstandingInBuildingCurrency = decimal.Round(
                FxRateHelper.ConvertAmount(debtOutstandingLoanCurrency, loanCurrencyCode, buildingCurrencyCode, context.EurFxRates),
                2,
                MidpointRounding.AwayFromZero);

            var debtPayoutInBuildingCurrency = Math.Min(liquidationProceeds, debtOutstandingInBuildingCurrency);
            var debtPayoutInLoanCurrency = debtPayoutInBuildingCurrency >= debtOutstandingInBuildingCurrency
                ? debtOutstandingLoanCurrency
                : decimal.Round(
                    FxRateHelper.ConvertAmount(
                        debtPayoutInBuildingCurrency,
                        buildingCurrencyCode,
                        loanCurrencyCode,
                        context.EurFxRates),
                    2,
                    MidpointRounding.AwayFromZero);
            debtPayoutInLoanCurrency = Math.Min(debtOutstandingLoanCurrency, debtPayoutInLoanCurrency);

            var borrowerSurplus = Math.Max(0m, liquidationProceeds - debtPayoutInBuildingCurrency);

            // Find the borrower company to issue the surplus.
            context.CompaniesById.TryGetValue(loan.BorrowerCompanyId, out var borrowerCompany);
            context.CompaniesById.TryGetValue(loan.LenderCompanyId, out var lenderCompany);

            // Late-payment penalties sit inside the remaining principal and are recovered first.
            var recoveredPenalty = Math.Clamp(loan.AccumulatedPenalty, 0m, debtPayoutInLoanCurrency);

            if (debtPayoutInLoanCurrency > 0m && lenderCompany is not null)
            {
                var lenderAccount = await CompanyBankingService.EnsurePreferredAccountAsync(
                    context.Db,
                    lenderCompany.Id,
                    loanCurrencyCode);
                lenderAccount.Balance += debtPayoutInLoanCurrency;
                lenderAccount.ConcurrencyToken = Guid.NewGuid();

                LoanSettlementLedger.Add(context.Db.LedgerEntries, new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = lenderCompany.Id,
                    BankAccountId = lenderAccount.Id,
                    BuildingId = building.Id,
                    Category = LedgerCategory.LoanRepaymentPrincipal,
                    Description = $"Foreclosure liquidation payout for '{building.Name}' (loan #{loan.Id})",
                    Amount = debtPayoutInLoanCurrency,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow,
                }, recoveredPenalty, debtPayoutInLoanCurrency);
            }

            // The borrower's account receives the surplus. A recovered penalty is its expense all the same, so it shows as
            // sold for that much more and paid. The principal recovered is set off against the debt and is in neither row.
            var penaltyInBuildingCurrency = recoveredPenalty <= 0m
                ? 0m
                : decimal.Round(
                    debtPayoutInBuildingCurrency * recoveredPenalty / debtPayoutInLoanCurrency,
                    2,
                    MidpointRounding.AwayFromZero);
            var soldFor = borrowerSurplus + penaltyInBuildingCurrency;
            if (soldFor > 0m && borrowerCompany is not null)
            {
                var borrowerAccount = await CompanyBankingService.EnsurePreferredAccountAsync(
                    context.Db,
                    borrowerCompany.Id,
                    buildingCurrencyCode);
                borrowerAccount.Balance += borrowerSurplus;
                borrowerAccount.ConcurrencyToken = Guid.NewGuid();

                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = borrowerCompany.Id,
                    BankAccountId = borrowerAccount.Id,
                    BuildingId = building.Id,
                    Category = LedgerCategory.BuildingSale,
                    Description = $"Foreclosure liquidation of '{building.Name}' – loan #{loan.Id}",
                    Amount = soldFor,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow,
                });

                if (penaltyInBuildingCurrency > 0m)
                {
                    context.Db.LedgerEntries.Add(new LedgerEntry
                    {
                        Id = Guid.NewGuid(),
                        CompanyId = borrowerCompany.Id,
                        BankAccountId = borrowerAccount.Id,
                        BuildingId = building.Id,
                        Category = LedgerCategory.LoanPenalty,
                        Description = $"Missed-payment penalty recovered from the liquidation of '{building.Name}' – loan #{loan.Id}",
                        Amount = -penaltyInBuildingCurrency,
                        RecordedAtTick = context.CurrentTick,
                        RecordedAtUtc = DateTime.UtcNow,
                    });
                }
            }

            // Free the building lot.
            var lot = await context.Db.BuildingLots
                .FirstOrDefaultAsync(l => l.BuildingId == building.Id);
            if (lot is not null)
            {
                lot.OwnerCompanyId = null;
                lot.BuildingId = null;
                lot.ConcurrencyToken = Guid.NewGuid();
            }

            // Mark the building as destroyed.
            building.IsForSale = false;
            building.AskingPrice = null;
            building.ListedAtUtc = null;
            building.DestroyedAtUtc = DateTime.UtcNow;
            building.DestroyedReason = BuildingDestructionReason.GracePeriodExpired;
            // A foreclosed bank takes no new business.
            building.BaseCapitalDeposited = false;
            (building.IsUnderConstruction, building.ConstructionCompletesAtTick) = (false, null);
            // Only what is safe mid-tick: the energy offer and the contracts shipping from the building.
            foreach (var listing in await context.Db.EnergyListings
                .Where(l => l.BuildingId == building.Id && l.IsActive).ToListAsync())
            {
                listing.IsActive = false;
                listing.CancelledAtUtc = DateTime.UtcNow;
            }

            var unitIds = await context.Db.BuildingUnits
                .Where(unit => unit.BuildingId == building.Id).Select(unit => unit.Id).ToListAsync();
            await SupplyContractRetirement.CancelOpenAsync(context.Db, unitIds, context.CurrentTick);
            await MediaHouseRetirement.NotifyAdvertisersAsync(context.Db, building, context.CurrentTick);
            await BuildingOfferRetirement.RetireAsync(context.Db, building, context.CurrentTick);
            building.IsAdvertisingActive = false;

            foreach (var order in await context.Db.ExchangeOrders
                .Where(o => o.ExchangeBuildingId == building.Id && o.IsActive).ToListAsync())
            {
                order.IsActive = false;
            }
            building.ConcurrencyToken = Guid.NewGuid();

            // Clear the collateral reference on the loan so we don't reprocess.
            loan.RemainingPrincipal = Math.Max(0m, debtOutstandingLoanCurrency - debtPayoutInLoanCurrency);
            loan.AccumulatedPenalty -= recoveredPenalty;
            loan.CollateralBuildingId = null;
            loan.ConcurrencyToken = Guid.NewGuid();
            if (loan.RemainingPrincipal <= 0m)
            {
                loan.RemainingPrincipal = 0m;
                loan.Status = LoanStatus.Repaid;
                loan.ClosedAtUtc = DateTime.UtcNow;
            }

            // Persist an audit record.
            context.Db.BuildingDestructionRecords.Add(new BuildingDestructionRecord
            {
                Id = Guid.NewGuid(),
                BuildingId = building.Id,
                BuildingName = building.Name,
                LoanId = loan.Id,
                CityId = building.CityId,
                OwnerCompanyId = building.CompanyId,
                OriginalPropertyValue = collateralAppraisedInBuildingCurrency,
                CompensationPaid = borrowerSurplus,
                DestructionTickCount = context.CurrentTick,
                DestructionReason = BuildingDestructionReason.GracePeriodExpired,
                CreatedAtUtc = DateTime.UtcNow,
            });

            // Emit player notification.
            if (borrowerCompany is not null)
            {
                PlayerNotificationService.Add(
                    context.Db,
                    borrowerCompany.PlayerId,
                    PlayerNotificationType.BuildingDestroyedByDefault,
                    new NotificationText(
                        "buildingForeclosed",
                        "Building foreclosed and destroyed",
                        $"'{building.Name}' was unsold for 3 game days after loan default. The property has been destroyed. Debt payout: {debtPayoutInLoanCurrency:0.##} {loanCurrencyCode}. Surplus returned: {borrowerSurplus:0.##} {buildingCurrencyCode}.",
                        new { building = building.Name, debtPaid = NotificationArgs.Money(debtPayoutInLoanCurrency), debtCurrency = loanCurrencyCode, surplus = NotificationArgs.Money(borrowerSurplus), currency = buildingCurrencyCode }),
                    context.CurrentTick,
                    borrowerCompany.Id,
                    building.Id,
                    loanId: loan.Id);
            }

            if (building.Type == BuildingType.Bank)
            {
                foreclosedBanks.Add(building);
            }
        }

        // After every foreclosure, so that a failed payout cannot leave one half written. A bank that still holds an open
        // deposit, because an earlier payout failed, is picked up again on the next tick.
        foreclosedBanks.AddRange(await context.Db.Buildings
            .Where(b => b.Type == BuildingType.Bank && b.DestroyedAtUtc != null
                && context.Db.BankAccounts.Any(a => a.BankBuildingId == b.Id && a.ClosedAtUtc == null
                    && a.DepositedAtTick != null && !a.IsBaseCapitalDeposit && a.CompanyId != b.CompanyId))
            .ToListAsync());
        foreach (var bank in foreclosedBanks.Distinct())
        {
            foreach (var account in await CustomerDeposits.ReturnAllAsync(context.Db, bank, context.CurrentTick))
            {
                context.BankAccountsById.TryAdd(account.Id, account);
            }
        }
    }
}
