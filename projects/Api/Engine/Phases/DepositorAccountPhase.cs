using Api.Utilities;

namespace Api.Engine.Phases;

/// <summary>
/// Opens the ordinary accounts a tick needs before anything is paid or charged. A company with a building gets one in the
/// city's currency, so rent and building costs are never booked one to one into another currency or paid nowhere. A company
/// that keeps all its money in deposits gets one too: income never goes into a deposit. Otherwise an account the player
/// closed stays closed until something is paid in that currency, deposit interest included.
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
        var missing = open
            .Where(account => account.IsCustomerDeposit && account.CompanyId.HasValue)
            .Select(account => (CompanyId: account.CompanyId!.Value, account.CurrencyCode))
            .Where(key => !banking.Contains(key.CompanyId))
            .Concat(operating)
            .Where(key => !ordinary.Contains(key))
            .Distinct()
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
