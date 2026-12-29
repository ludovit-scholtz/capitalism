using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Mutation
{
    /// <summary>A bank that others still depend on cannot be demolished: their deposits and loans would outlive it.</summary>
    private static async Task EnsureBankHasNoCustomersAsync(AppDbContext db, Building bank)
    {
        var inUse = bank.CentralBankDebt > 0m
            || await db.BankAccounts.AnyAsync(account => account.BankBuildingId == bank.Id && account.ClosedAtUtc == null
                && account.DepositedAtTick != null && !account.IsBaseCapitalDeposit
                && account.CompanyId != bank.CompanyId && account.Balance > 0m)
            // A defaulted loan whose collateral is already gone will never be collected.
            || await db.Loans.AnyAsync(loan => loan.BankBuildingId == bank.Id && loan.RemainingPrincipal > 0m
                && loan.Status != LoanStatus.Repaid
                && (loan.Status != LoanStatus.Defaulted || loan.CollateralBuildingId != null));
        if (inUse)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("This bank still has deposits, loans or central bank debt. Settle them before demolishing it.")
                    .SetCode("BANK_IN_USE")
                    .Build());
        }
    }
}
