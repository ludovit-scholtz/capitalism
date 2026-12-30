using Api.Data.Entities;

namespace Api.Utilities;

/// <summary>
/// Computes company equity and quoted share prices for the stock exchange and player portfolios.
/// Profit expectation is intentionally modeled as zero for now; new-company pricing therefore tracks current equity only.
/// </summary>
public static class SharePriceCalculator
{
    public const decimal BidDiscount = 0.01m;
    public const decimal AskPremium = 0.01m;

    public static Dictionary<Guid, decimal> ComputeBaseEquityByCompany(
        IReadOnlyCollection<Company> companies,
        IReadOnlyCollection<Building> buildings,
        IReadOnlyCollection<BuildingLot> ownedLots,
        IReadOnlyCollection<Inventory> inventories,
        CompanyValuation valuation)
    {
        var companyIds = companies.Select(company => company.Id).ToHashSet();
        var buildingsByCompany = buildings
            .Where(building => companyIds.Contains(building.CompanyId))
            .ToLookup(building => building.CompanyId);
        var landByCompany = ownedLots
            .Where(lot => lot.OwnerCompanyId.HasValue)
            .ToLookup(lot => lot.OwnerCompanyId!.Value);

        // Stock left in a ruin cannot be used or sold.
        var buildingCompanyById = buildings
            .Where(building => companyIds.Contains(building.CompanyId) && building.DestroyedAtUtc is null)
            .ToDictionary(building => building.Id, building => building.CompanyId);
        var inventoriesByCompany = inventories
            .Where(inventory => buildingCompanyById.ContainsKey(inventory.BuildingId))
            .ToLookup(inventory => buildingCompanyById[inventory.BuildingId]);

        return companies.ToDictionary(
            company => company.Id,
            company => valuation.Cash(company.BankAccounts, CompanyMoney.Usd)
                + valuation.Buildings(buildingsByCompany[company.Id], CompanyMoney.Usd)
                + valuation.Land(landByCompany[company.Id], CompanyMoney.Usd)
                + valuation.Inventory(inventoriesByCompany[company.Id], CompanyMoney.Usd));
    }

    public static Dictionary<Guid, decimal> ComputeQuotedSharePriceByCompany(
        IReadOnlyCollection<Company> companies,
        IReadOnlyDictionary<Guid, decimal> baseEquityByCompany,
        IReadOnlyCollection<Shareholding> shareholdings)
    {
        var baseSharePriceByCompany = companies.ToDictionary(
            company => company.Id,
            company => company.TotalSharesIssued > 0m
                ? decimal.Round(baseEquityByCompany.GetValueOrDefault(company.Id) / company.TotalSharesIssued, 4, MidpointRounding.AwayFromZero)
                : 0m);

        var externalPortfolioValueByCompany = shareholdings
            .Where(holding => holding.OwnerCompanyId.HasValue && holding.CompanyId != holding.OwnerCompanyId.Value)
            .GroupBy(holding => holding.OwnerCompanyId!.Value)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(holding => holding.ShareCount * baseSharePriceByCompany.GetValueOrDefault(holding.CompanyId)));

        return companies.ToDictionary(
            company => company.Id,
            company =>
            {
                if (company.TotalSharesIssued <= 0m)
                {
                    return 0m;
                }

                var equity = baseEquityByCompany.GetValueOrDefault(company.Id) + externalPortfolioValueByCompany.GetValueOrDefault(company.Id);
                return decimal.Round(equity / company.TotalSharesIssued, 4, MidpointRounding.AwayFromZero);
            });
    }

    public static decimal ComputePublicFloat(Company company, IEnumerable<Shareholding> shareholdings)
    {
        var allocatedShares = shareholdings
            .Where(holding => holding.CompanyId == company.Id)
            .Sum(holding => holding.ShareCount);

        return Math.Max(0m, decimal.Round(company.TotalSharesIssued - allocatedShares, 4, MidpointRounding.AwayFromZero));
    }

    public static decimal ComputeBidPrice(decimal sharePrice)
        => decimal.Round(sharePrice * (1m - BidDiscount), 4, MidpointRounding.AwayFromZero);

    public static decimal ComputeAskPrice(decimal sharePrice)
        => decimal.Round(sharePrice * (1m + AskPremium), 4, MidpointRounding.AwayFromZero);
}