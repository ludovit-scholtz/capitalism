using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>
/// What a company owns, valued in one currency. Figures of different currencies are never added up as they stand:
/// an account is in its own currency, a land parcel in its city's, and building and item values come from the catalogue,
/// which is in EUR.
/// </summary>
public sealed class CompanyValuation(
    IReadOnlyDictionary<string, decimal> eurRates,
    IReadOnlyDictionary<Guid, string> cityCurrencies)
{
    public const string CatalogueCurrency = "EUR";

    public static async Task<CompanyValuation> LoadAsync(AppDbContext db)
        => new(
            await CompanyMoney.LoadRatesAsync(db),
            await db.Cities.AsNoTracking().ToDictionaryAsync(city => city.Id, city => city.CurrencyCode));

    public decimal Convert(decimal amount, string from, string to) => CompanyMoney.Convert(amount, from, to, eurRates);

    /// <summary>The currency of a company as a whole: that of its buildings' city, EUR when they differ or it has none.</summary>
    public string CurrencyOf(IEnumerable<Building> buildings)
        => CompanyMoney.CompanyCurrency(buildings.Select(building => CityCurrency(building.CityId)));

    public decimal Cash(IEnumerable<BankAccount> accounts, string currency)
        => accounts.Where(account => account.ClosedAtUtc is null)
            .Sum(account => Convert(account.Balance, account.CurrencyCode, currency));

    public decimal Buildings(IEnumerable<Building> buildings, string currency)
        => Convert(buildings.Sum(WealthCalculator.GetBuildingValue), CatalogueCurrency, currency);

    public decimal Land(IEnumerable<BuildingLot> lots, string currency)
        => lots.Sum(lot => Convert(WealthCalculator.GetLandValue(lot), CityCurrency(lot.CityId), currency));

    /// <summary>Stock at catalogue prices. Each item's resource or product type must be loaded.</summary>
    public decimal Inventory(IEnumerable<Inventory> inventories, string currency)
        => Convert(
            inventories.Sum(item => item.Quantity * WealthCalculator.GetItemBasePrice(item)), CatalogueCurrency, currency);

    private string CityCurrency(Guid cityId) => cityCurrencies.GetValueOrDefault(cityId, CatalogueCurrency);
}
