using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>An NPC financier buys a bank lot only when it can open the bank with it.</summary>
public sealed class NpcFinancierTests
{
    [Fact]
    public async Task Financier_WithoutBaseCapital_LeavesTheBankLotAndRunsAShop()
    {
        var (bankLot, shopLot) = await ExpandFinancierAsync(balance: 600_000m);

        Assert.Null(bankLot.OwnerCompanyId);
        Assert.NotNull(shopLot.OwnerCompanyId);
        Assert.Equal(BuildingType.SalesShop, shopLot.Building!.Type);
    }

    [Fact]
    public async Task Financier_WithBaseCapital_BuysTheBankAndOpensIt()
    {
        var (bankLot, shopLot) = await ExpandFinancierAsync(balance: 20_000_000m);

        Assert.Null(shopLot.OwnerCompanyId);
        Assert.Equal(BuildingType.Bank, bankLot.Building!.Type);
        Assert.True(bankLot.Building.BaseCapitalDeposited);
    }

    [Fact]
    public async Task Financier_WithoutBaseCapital_NeverTakesAMixedBankLot_AndSavesAfterOneShop()
    {
        var (bankLot, shopLot) = await ExpandFinancierAsync(balance: 600_000m, bankTypes: "BANK,SALES_SHOP", ticks: 3);

        Assert.Null(bankLot.OwnerCompanyId);
        Assert.NotNull(shopLot.OwnerCompanyId);
    }

    private static async Task<(BuildingLot Bank, BuildingLot Shop)> ExpandFinancierAsync(decimal balance, string bankTypes = BuildingType.Bank, int ticks = 1)
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var city = new City
        {
            Id = Guid.NewGuid(), Name = "Financier City", CountryCode = "TS", CurrencyCode = "EUR", Latitude = 48.3, Longitude = 17.3,
            Population = 50_000, AverageRentPerSqm = 20m, BaseSalaryPerManhour = 10m,
        };
        var player = new Player
        {
            Id = Guid.NewGuid(), Email = $"npc-bank-{Guid.NewGuid():N}@test.local", DisplayName = "NPC Bank", PasswordHash = "mock",
            Role = PlayerRole.Player, ActiveAccountType = AccountContextType.Company, CreatedAtUtc = DateTime.UtcNow,
            OnboardingCompletedAtUtc = DateTime.UtcNow,
        };
        var company = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "NPC Financier", FoundedAtUtc = DateTime.UtcNow, FoundedAtTick = 1 };
        player.ActiveCompanyId = company.Id;
        BuildingLot Lot(string name, string type) => new()
        {
            Id = Guid.NewGuid(), CityId = city.Id, Name = name, Description = name, District = "Centre",
            Latitude = city.Latitude, Longitude = city.Longitude, PopulationIndex = 1m, BasePrice = 50_000m, Price = 50_000m, SuitableTypes = type,
        };
        var bankLot = Lot("Bank lot", bankTypes);
        var shopLot = Lot("Shop lot", BuildingType.SalesShop);
        db.AddRange(city, player, company, bankLot, shopLot);
        var account = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(db, company.Id, "EUR");
        account.Balance += balance;
        db.NpcCompanies.Add(new NpcCompany
        {
            Id = Guid.NewGuid(), CompanyId = company.Id, HomeCityId = city.Id, Name = company.Name,
            Archetype = NpcArchetype.Financier, DifficultyLevel = 2, IsActive = true, CreatedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();

        var processor = scope.ServiceProvider.GetRequiredService<TickProcessor>();
        for (var tick = 0; tick < ticks; tick++)
        {
            _ = await processor.ProcessTickAsync();
        }

        var lots = await db.BuildingLots.AsNoTracking().Include(lot => lot.Building).Where(lot => lot.CityId == city.Id).ToListAsync();
        return (lots.Single(lot => lot.Id == bankLot.Id), lots.Single(lot => lot.Id == shopLot.Id));
    }
}
