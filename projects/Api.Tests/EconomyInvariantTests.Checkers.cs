using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    [Fact]
    public async Task Checker_DetectsNegativeBalance()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.BankAccounts.Add(NewAccount(null, "EUR", -5m));
        await db.SaveChangesAsync();

        var violations = await EconomyInvariantChecker.CheckNoNegativeBalancesAsync(db);

        Assert.Contains(violations, v => v.StartsWith("NEGATIVE_BALANCE"));
    }

    [Fact]
    public async Task Checker_DetectsOrphanBuilding()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var city = await db.Cities.OrderBy(c => c.Name).FirstAsync();
        db.Buildings.Add(new Building
        {
            Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), CityId = city.Id, Type = BuildingType.Factory,
            Name = "Orphan", Latitude = city.Latitude, Longitude = city.Longitude, BuiltAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var violations = await EconomyInvariantChecker.CheckBuildingOwnershipAsync(db);

        Assert.Contains(violations, v => v.StartsWith("ORPHAN_BUILDING"));
    }

    [Fact]
    public async Task Checker_DetectsBuildingDoubleOwnedViaLots()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var city = await db.Cities.OrderBy(c => c.Name).FirstAsync();
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        db.Companies.AddRange(
            new Company { Id = owner, PlayerId = Guid.NewGuid(), Name = "A", FoundedAtUtc = DateTime.UtcNow },
            new Company { Id = other, PlayerId = Guid.NewGuid(), Name = "B", FoundedAtUtc = DateTime.UtcNow });
        var building = new Building
        {
            Id = Guid.NewGuid(), CompanyId = owner, CityId = city.Id, Type = BuildingType.Factory,
            Name = "Shared", Latitude = city.Latitude, Longitude = city.Longitude, BuiltAtUtc = DateTime.UtcNow
        };
        db.Buildings.Add(building);
        // A lot claims the same building but names a different owner company.
        var lot = await db.BuildingLots.FirstAsync(l => l.CityId == city.Id);
        lot.BuildingId = building.Id;
        lot.OwnerCompanyId = other;
        await db.SaveChangesAsync();

        var violations = await EconomyInvariantChecker.CheckBuildingOwnershipAsync(db);

        Assert.Contains(violations, v => v.StartsWith("MULTI_OWNER_BUILDING"));
    }

    [Fact]
    public async Task Checker_DetectsUnmatchedLedgerEntry()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), BankAccountId = Guid.NewGuid(),
            Category = LedgerCategory.Other, Description = "dangling", Amount = 1m
        });
        await db.SaveChangesAsync();

        var violations = await EconomyInvariantChecker.CheckLedgerMatchedAsync(db);

        Assert.Contains(violations, v => v.StartsWith("UNMATCHED_LEDGER"));
    }

    [Fact]
    public async Task Checker_DetectsMoneyCreatedWithoutLedger()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var account = NewAccount(Guid.NewGuid(), "EUR", 100m);
        db.BankAccounts.Add(account);
        await db.SaveChangesAsync();
        var baseline = await EconomyInvariantChecker.TakeSnapshotAsync(db);

        account.Balance += 50m; // minted out of thin air: no ledger row
        await db.SaveChangesAsync();

        var violations = await EconomyInvariantChecker.CheckMoneyConservationAsync(db, baseline);

        Assert.Contains(violations, v => v.StartsWith("MONEY_NOT_CONSERVED"));

        // A stated change explains exactly that amount, and one for a company that never got it is still reported.
        var company = account.CompanyId!.Value;
        Assert.Empty(await EconomyInvariantChecker.CheckMoneyConservationAsync(
            db, baseline, new Dictionary<Guid, decimal> { [company] = 50m }));
        Assert.Single(await EconomyInvariantChecker.CheckMoneyConservationAsync(
            db, baseline, new Dictionary<Guid, decimal> { [company] = 40m }));
        Assert.Equal(2, (await EconomyInvariantChecker.CheckMoneyConservationAsync(
            db, baseline, new Dictionary<Guid, decimal> { [Guid.NewGuid()] = 1m })).Count);
    }
}
