using Api.Data;
using Api.Data.Entities;
using Api.Utilities;

namespace Api.Types;

public sealed partial class Mutation
{
    /// <summary>
    /// Opens a newly acquired bank with its base capital, taken from one company account in the city's currency.
    /// Throws before anything is saved when that account cannot pay, so the caller charges nothing either.
    /// </summary>
    internal static async Task OpenBankWithBaseCapitalAsync(
        AppDbContext db,
        Building bank,
        string currencyCode,
        long tick,
        CancellationToken cancellationToken,
        bool discardOnFailure = true)
    {
        var funding = await CompanyBankingService.EnsurePreferredAccountAsync(db, bank.CompanyId, currencyCode, cancellationToken);
        var baseCapital = GetBaseCapitalRequirement(currencyCode);
        if (funding.Balance < baseCapital)
        {
            // The lot is already charged in memory: a later mutation of the same request must not save it.
            // The tick shares its context between phases, so it asks to keep it.
            if (discardOnFailure)
            {
                db.ChangeTracker.Clear();
            }
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage($"Opening a bank requires a base capital deposit of {baseCapital:N0} {currencyCode} from one account, on top of the price of the lot and building. After those, the largest account would hold {funding.Balance:N0} {currencyCode}.")
                    .SetCode("INSUFFICIENT_FUNDS")
                    .Build());
        }

        bank.DepositInterestRatePercent = 3m;
        bank.LendingInterestRatePercent = 8m;

        var deposit = new BankAccount
        {
            Id = Guid.NewGuid(),
            AccountNumber = GenerateRandomAccountNumber(),
            CurrencyCode = currencyCode,
            CompanyId = bank.CompanyId,
            BankBuildingId = bank.Id,
            Balance = baseCapital,
            DepositInterestRatePercent = 0m, // No interest on own base capital
            IsBaseCapitalDeposit = true,
            DepositedAtTick = tick,
            CreatedAtUtc = DateTime.UtcNow,
            TotalInterestPaid = 0m,
            IsGovernmentAccount = false,
        };

        db.BankAccounts.Add(deposit);
        funding.Balance -= baseCapital;
        AddBaseCapitalRows(db, funding.Id, deposit, bank.Name, tick);
        bank.TotalDeposits = baseCapital;
        bank.BaseCapitalDeposited = true;
    }
}
