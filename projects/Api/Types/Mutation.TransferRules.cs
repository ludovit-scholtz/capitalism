using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Mutation
{
    /// <summary>
    /// Whether transferFunds takes money into an account: never into capital, and into a deposit only at another company's
    /// open bank. Lets the transfer forms offer what will be accepted.
    /// </summary>
    internal static bool CanReceiveTransfer(BankAccount account, Building? bank)
        => !account.IsBaseCapitalDeposit
            && (!account.IsCustomerDeposit
                || (bank is { BaseCapitalDeposited: true, DestroyedAtUtc: null } && bank.CompanyId != account.CompanyId));

    /// <summary>
    /// Capital of a bank the company still runs is locked up to the requirement. After a foreclosure it keeps backing what
    /// the closed bank still owes, so it stays locked up to that amount until the central bank debt and any deposit not yet paid back are settled.
    /// </summary>
    internal static bool CanSendTransfer(BankAccount account, Building? bank, decimal owedByRuin = 0m)
        => !account.IsBaseCapitalDeposit
            || bank is null || bank.CompanyId != account.CompanyId
            || account.Balance > LockedBaseCapital(bank, account.CurrencyCode, owedByRuin);

    /// <summary>How much of the owner's base capital cannot be moved out.</summary>
    internal static decimal LockedBaseCapital(Building bank, string currencyCode, decimal owedByRuin)
        => bank.DestroyedAtUtc == null
            ? GetBaseCapitalRequirement(currencyCode)
            : Math.Min(GetBaseCapitalRequirement(currencyCode), Math.Max(0m, owedByRuin));

    /// <summary>What a demolished bank still owes: other customers' deposits and its central bank debt.</summary>
    internal static async Task<decimal> OwedByRuinAsync(AppDbContext db, Building bank)
        => bank.DestroyedAtUtc == null
            ? 0m
            : bank.CentralBankDebt + await db.BankAccounts
                .Where(account => account.BankBuildingId == bank.Id && account.ClosedAtUtc == null
                    && account.DepositedAtTick != null && !account.IsBaseCapitalDeposit
                    && account.CompanyId != bank.CompanyId && account.Balance > 0m)
                .SumAsync(account => account.Balance);
}
