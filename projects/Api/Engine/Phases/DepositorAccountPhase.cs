using Api.Data.Entities;
using Api.Utilities;

namespace Api.Engine.Phases;

/// <summary>
/// Opens the ordinary accounts a tick needs before anything is paid or charged. A company with a building other than a bank
/// gets one in the city's currency, so rent and building costs are not taken one to one from another currency or paid
/// nowhere. A company that keeps all its money of a currency in deposits gets one when something could be paid into it
/// (income never goes into a deposit): a building there, or no ordinary account at all. A bank's own building is otherwise
/// left to its capital. An account the player closed stays closed until something is paid in that currency, deposit
/// interest included.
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
        var banking = ordinary.Select(key => key.Item1).ToHashSet();
        var operating = context.StandingBuildings
            .Where(building => context.CitiesById.ContainsKey(building.CityId))
            .Select(building => (building.CompanyId, context.CitiesById[building.CityId].CurrencyCode))
            .ToHashSet();
        var trading = context.StandingBuildings
            .Where(building => building.Type != BuildingType.Bank && context.CitiesById.ContainsKey(building.CityId))
            .Select(building => (building.CompanyId, context.CitiesById[building.CityId].CurrencyCode));
        var missing = open
            .Where(account => account.IsCustomerDeposit && account.CompanyId.HasValue)
            .Select(account => (CompanyId: account.CompanyId!.Value, account.CurrencyCode))
            .Where(key => operating.Contains(key) || !banking.Contains(key.CompanyId))
            .Concat(trading)
            .Where(key => !ordinary.Contains(key))
            .Distinct()
            .ToList();

        foreach (var (companyId, currencyCode) in missing)
        {
            var account = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(context.Db, companyId, currencyCode);
            context.BankAccountsById.TryAdd(account.Id, account);
        }

        await MoveBuildingsOffUnusableAccountsAsync(context);
    }

    /// <summary>
    /// Buildings assigned a deposit before that was refused, or a closed account, move to an ordinary account. A bank
    /// building keeps a closed assignment: what pays for it then is its company's funding account.
    /// </summary>
    private static async Task MoveBuildingsOffUnusableAccountsAsync(TickContext context)
    {
        foreach (var building in context.BuildingsById.Values)
        {
            if (building.BankAccountId is not { } assigned
                || !context.BankAccountsById.TryGetValue(assigned, out var account)
                || !(account.IsCustomerDeposit
                    || (account.ClosedAtUtc is not null && building.Type != BuildingType.Bank && building.DestroyedAtUtc is null))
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
