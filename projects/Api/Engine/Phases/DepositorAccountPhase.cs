using Api.Utilities;

namespace Api.Engine.Phases;

/// <summary>
/// Gives a company that keeps all its money of a currency in deposits an ordinary account in it, before anything is paid or
/// charged: income never goes into a deposit, and would otherwise have nowhere to go.
/// </summary>
public sealed class DepositorAccountPhase : ITickPhase
{
    public string Name => "DepositorAccounts";

    public int Order => 1;

    public async Task ProcessAsync(TickContext context)
    {
        var open = context.BankAccountsById.Values.Where(account => account.ClosedAtUtc is null).ToList();
        var ordinary = open
            .Where(account => !account.IsBankDeposit && account.CompanyId.HasValue)
            .Select(account => (account.CompanyId!.Value, account.CurrencyCode))
            .ToHashSet();
        var missing = open
            .Where(account => account.IsCustomerDeposit && account.CompanyId.HasValue)
            .Select(account => (CompanyId: account.CompanyId!.Value, account.CurrencyCode))
            .Distinct()
            .Where(key => !ordinary.Contains(key))
            .ToList();

        foreach (var (companyId, currencyCode) in missing)
        {
            var account = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(context.Db, companyId, currencyCode);
            context.BankAccountsById.TryAdd(account.Id, account);
        }

        await MoveBuildingsOffDepositsAsync(context);
    }

    /// <summary>Buildings assigned a deposit before that was refused move to an ordinary account.</summary>
    private static async Task MoveBuildingsOffDepositsAsync(TickContext context)
    {
        foreach (var building in context.BuildingsById.Values)
        {
            if (building.BankAccountId is not { } assigned
                || !context.BankAccountsById.TryGetValue(assigned, out var account)
                || !account.IsCustomerDeposit
                || account.CompanyId != building.CompanyId)
            {
                continue;
            }

            var ordinary = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(
                context.Db, building.CompanyId, context.CitiesById.GetValueOrDefault(building.CityId)?.CurrencyCode ?? account.CurrencyCode);
            context.BankAccountsById.TryAdd(ordinary.Id, ordinary);
            building.BankAccountId = ordinary.Id;
        }
    }
}
