using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests;

/// <summary>The startup repair that frees the bank lots NPCs never opened.</summary>
public sealed class NpcBankRepairTests
{
    private static AppDbContext CreateDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase($"npc-bank-{Guid.NewGuid():N}").Options);

    private static (Company Company, Building Bank, BuildingLot Lot) AddBank(AppDbContext db, City city, bool npc, bool opened = false)
    {
        var company = new Company { Id = Guid.NewGuid(), PlayerId = Guid.NewGuid(), Name = "Bank Co" };
        var bank = new Building
        {
            Id = Guid.NewGuid(), CompanyId = company.Id, CityId = city.Id, Type = BuildingType.Bank, Name = "Bank",
            BaseCapitalDeposited = opened,
        };
        var lot = new BuildingLot
        {
            Id = Guid.NewGuid(), CityId = city.Id, Name = "Lot", Description = "Lot", District = "Centre",
            SuitableTypes = BuildingType.Bank, Price = 90_000m, OwnerCompanyId = company.Id, BuildingId = bank.Id,
        };
        db.AddRange(company, bank, lot, new LedgerEntry
        {
            Id = Guid.NewGuid(), CompanyId = company.Id, BuildingId = bank.Id, Category = LedgerCategory.PropertyPurchase,
            Description = "NPC lot purchase", Amount = -80_000m,
        });
        if (npc)
        {
            db.Add(new NpcCompany { Id = Guid.NewGuid(), CompanyId = company.Id, HomeCityId = city.Id, Name = "NPC" });
        }

        return (company, bank, lot);
    }

    [Fact]
    public async Task UnopenedNpcBank_FreesItsLotAndRefundsThePrice_Once()
    {
        await using var db = CreateDb();
        var city = new City { Id = Guid.NewGuid(), Name = "Repair City", CountryCode = "TS", CurrencyCode = "EUR" };
        db.Add(city);
        var unopened = AddBank(db, city, npc: true);
        var opened = AddBank(db, city, npc: true, opened: true);
        var players = AddBank(db, city, npc: false);
        await db.SaveChangesAsync();

        await AppDbInitializer.ReleaseUnopenedNpcBanksAsync(db);
        await AppDbInitializer.ReleaseUnopenedNpcBanksAsync(db);

        var lot = await db.BuildingLots.SingleAsync(l => l.Id == unopened.Lot.Id);
        Assert.Null(lot.OwnerCompanyId);
        Assert.Null(lot.BuildingId);
        Assert.NotNull((await db.Buildings.SingleAsync(b => b.Id == unopened.Bank.Id)).DestroyedAtUtc);
        Assert.Equal(80_000m, (await db.BankAccounts.SingleAsync(a => a.CompanyId == unopened.Company.Id)).Balance);
        Assert.NotNull((await db.BuildingLots.SingleAsync(l => l.Id == opened.Lot.Id)).OwnerCompanyId);
        Assert.NotNull((await db.BuildingLots.SingleAsync(l => l.Id == players.Lot.Id)).OwnerCompanyId);
    }
}
