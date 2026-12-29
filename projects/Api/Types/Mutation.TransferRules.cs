using Api.Data.Entities;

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

    /// <summary>Capital of a bank the company still runs is locked up to the requirement.</summary>
    internal static bool CanSendTransfer(BankAccount account, Building? bank)
        => !account.IsBaseCapitalDeposit
            || bank is null || bank.CompanyId != account.CompanyId || bank.DestroyedAtUtc != null
            || account.Balance > GetBaseCapitalRequirement(account.CurrencyCode);
}
