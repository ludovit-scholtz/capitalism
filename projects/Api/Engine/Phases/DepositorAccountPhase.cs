using Api.Utilities;

namespace Api.Engine.Phases;

/// <summary>
/// Opens the ordinary accounts a tick needs before anything is paid or charged. A company with a building gets one in the
/// city's currency, so rent and building costs are never booked one to one into another currency or paid nowhere. A company
/// that keeps all its money in deposits gets one too: income never goes into a deposit. Otherwise an account the player
/// closed stays closed until something is paid in that currency, deposit interest included. A bank that keeps its base
/// capital in the currency pays and is paid through it, so it needs no other account.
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
        var standing = context.StandingBuildings.Select(building => (building.Id, building.CompanyId)).ToHashSet();
        // Capital left behind a demolished bank is for its customers, not for the company's other buildings.
        var ownCapital = open
            .Where(account => account.IsBaseCapitalDeposit && account.CompanyId.HasValue
                && account.BankBuildingId is { } bankId && standing.Contains((bankId, account.CompanyId.Value)))
            .Select(account => (account.CompanyId!.Value, account.CurrencyCode))
            .ToHashSet();
        var missing = open
            .Where(account => account.IsCustomerDeposit && account.CompanyId.HasValue)
            .Select(account => (CompanyId: account.CompanyId!.Value, account.CurrencyCode))
            .Where(key => operating.Contains(key) || !banking.Contains(key.CompanyId))
            .Concat(operating.Where(key => !ownCapital.Contains(key)))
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

    /// <summary>Buildings assigned a closed account, or a deposit before that was refused, move to one that can pay.</summary>
    private static async Task MoveBuildingsOffUnusableAccountsAsync(TickContext context)
    {
        foreach (var building in context.StandingBuildings)
        {
            if (building.BankAccountId is not { } assigned
                || !context.BankAccountsById.TryGetValue(assigned, out var account)
                || !(account.IsCustomerDeposit || account.ClosedAtUtc is not null)
                || account.CompanyId != building.CompanyId)
            {
                continue;
            }

            var currency = context.CitiesById.GetValueOrDefault(building.CityId)?.CurrencyCode ?? account.CurrencyCode;
            var usable = context.GetCompanyFundingAccount(building.CompanyId, currency);
            usable = usable?.CurrencyCode == currency ? usable : null;
            // A bank's capital already pays for the building without being assigned to it; an empty account would only
            // get ahead of the capital. So the unusable assignment is just dropped.
            if (usable is { IsBaseCapitalDeposit: true })
            {
                building.BankAccountId = null;
                continue;
            }

            var replacement = usable is { IsBankDeposit: false }
                ? usable
                : await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(context.Db, building.CompanyId, currency);
            context.BankAccountsById.TryAdd(replacement.Id, replacement);
            building.BankAccountId = replacement.Id;
        }
    }
}
