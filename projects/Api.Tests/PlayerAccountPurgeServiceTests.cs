using Api.Data;
using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests;

public sealed class PlayerAccountPurgeServiceTests
{
    private static AppDbContext CreateDb(string name)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"player-purge-tests-{name}-{Guid.NewGuid():N}")
            .Options;
        return new AppDbContext(options);
    }

    private static async Task<(Guid GovPlayerId, Guid GovCompanyId)> SeedGovernmentAsync(AppDbContext db)
    {
        var govPlayerId = Guid.NewGuid();
        var govCompanyId = Guid.NewGuid();
        db.Players.Add(new Player
        {
            Id = govPlayerId,
            Email = GovernmentActorConstants.GovernmentEmail,
            DisplayName = "Government",
            PasswordHash = "hash",
        });
        db.Companies.Add(new Company
        {
            Id = govCompanyId,
            PlayerId = govPlayerId,
            Name = "Government",
            FoundedAtTick = 0,
        });
        await db.SaveChangesAsync();
        return (govPlayerId, govCompanyId);
    }

    [Fact]
    public async Task PurgeAsync_DestroysNonBankBuildings_TransfersBanksToGovernment_AndRemovesPlayer()
    {
        await using var db = CreateDb(nameof(PurgeAsync_DestroysNonBankBuildings_TransfersBanksToGovernment_AndRemovesPlayer));
        var (_, govCompanyId) = await SeedGovernmentAsync(db);

        var playerId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        db.Players.Add(new Player { Id = playerId, Email = "victim@test.com", DisplayName = "Victim", PasswordHash = "hash" });
        db.Companies.Add(new Company { Id = companyId, PlayerId = playerId, Name = "Victim Co", FoundedAtTick = 0 });

        var cityId = Guid.NewGuid();
        db.Cities.Add(new City { Id = cityId, Name = "Testville", CurrencyCode = "EUR" });

        var bankId = Guid.NewGuid();
        db.Buildings.Add(new Building
        {
            Id = bankId,
            CompanyId = companyId,
            CityId = cityId,
            Type = BuildingType.Bank,
            Name = "Victim Bank",
            DepositInterestRatePercent = 8m,
            LendingInterestRatePercent = 5m,
            PendingDepositInterestRatePercent = 9m,
            PendingDepositRateEffectiveTick = 100,
            IsGovernmentOwned = false,
        });

        var factoryId = Guid.NewGuid();
        db.Buildings.Add(new Building
        {
            Id = factoryId,
            CompanyId = companyId,
            CityId = cityId,
            Type = BuildingType.Factory,
            Name = "Victim Factory",
        });
        db.BuildingUnits.Add(new BuildingUnit { Id = Guid.NewGuid(), BuildingId = factoryId, GridX = 0, GridY = 0, UnitType = "MANUFACTURING" });
        db.Inventories.Add(new Inventory { Id = Guid.NewGuid(), BuildingId = factoryId, Quantity = 10m });

        // The bank's own operating account.
        db.BankAccounts.Add(new BankAccount
        {
            Id = Guid.NewGuid(),
            AccountNumber = "1111111111111111",
            CurrencyCode = "EUR",
            CompanyId = companyId,
            BankBuildingId = bankId,
            Balance = 1000m,
        });

        // A deposit held at the victim's bank by a different player; must survive.
        var depositorAccountId = Guid.NewGuid();
        db.BankAccounts.Add(new BankAccount
        {
            Id = depositorAccountId,
            AccountNumber = "2222222222222222",
            CurrencyCode = "EUR",
            CompanyId = govCompanyId,
            BankBuildingId = bankId,
            Balance = 500m,
        });
        // Another player's loan from the victim's bank, and a rate change the victim only scheduled.
        var loanId = Guid.NewGuid();
        db.Loans.Add(new Loan
        {
            Id = loanId, BankBuildingId = bankId, LenderCompanyId = companyId, BorrowerCompanyId = govCompanyId,
            LoanOfferId = Guid.NewGuid(), RemainingPrincipal = 100m,
        });
        db.BankDepositRateHistories.Add(new BankDepositRateHistory
        {
            Id = Guid.NewGuid(), BankBuildingId = bankId, ChangedByPlayerId = playerId, NewRatePercent = 10m, EffectiveTick = 100,
        });
        var appliedChangeId = Guid.NewGuid();
        db.BankDepositRateHistories.Add(new BankDepositRateHistory
        {
            Id = appliedChangeId, BankBuildingId = bankId, ChangedByPlayerId = playerId, NewRatePercent = 8m, IsApplied = true,
        });
        await db.SaveChangesAsync();

        var service = new PlayerAccountPurgeService(db);
        var result = await service.PurgeAsync("victim@test.com", CancellationToken.None);

        Assert.Equal(govCompanyId, (await db.Loans.AsNoTracking().SingleAsync(l => l.Id == loanId)).LenderCompanyId);
        var kept = await db.BankDepositRateHistories.AsNoTracking().SingleAsync();
        Assert.Equal(appliedChangeId, kept.Id);
        Assert.NotEqual(playerId, kept.ChangedByPlayerId);
        Assert.True(result.PlayerFound);
        Assert.Equal(1, result.CompaniesRemoved);
        Assert.Equal(1, result.BuildingsDestroyed);
        Assert.Equal(1, result.BanksTransferredToGovernment);

        Assert.False(await db.Players.AnyAsync(p => p.Id == playerId));
        Assert.False(await db.Companies.AnyAsync(c => c.Id == companyId));
        Assert.False(await db.Buildings.AnyAsync(b => b.Id == factoryId));
        Assert.False(await db.BuildingUnits.AnyAsync(u => u.BuildingId == factoryId));
        Assert.False(await db.Inventories.AnyAsync(i => i.BuildingId == factoryId));

        var bank = await db.Buildings.SingleAsync(b => b.Id == bankId);
        Assert.Equal(govCompanyId, bank.CompanyId);
        Assert.True(bank.IsGovernmentOwned);
        Assert.Equal(0m, bank.DepositInterestRatePercent);
        Assert.Equal(20m, bank.LendingInterestRatePercent);
        Assert.Null(bank.PendingDepositInterestRatePercent);
        Assert.Null(bank.PendingDepositRateEffectiveTick);

        // Other player's deposit at the (now government) bank survives.
        Assert.True(await db.BankAccounts.AnyAsync(a => a.Id == depositorAccountId));
    }

    /// <summary>Money the owner has in an offer is theirs, so it covers their bank's depositors like any other cash.</summary>
    [Fact]
    public async Task PurgeAsync_CoversDepositorsFromTheOwnersPendingOffers()
    {
        await using var db = CreateDb(nameof(PurgeAsync_CoversDepositorsFromTheOwnersPendingOffers));
        var (_, govCompanyId) = await SeedGovernmentAsync(db);
        var (playerId, companyId, otherId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        db.Players.Add(new Player { Id = playerId, Email = "victim@test.com", DisplayName = "Victim", PasswordHash = "hash" });
        db.Players.Add(new Player { Id = otherId, Email = "other@test.com", DisplayName = "Other", PasswordHash = "hash" });
        var otherCompany = new Company { Id = Guid.NewGuid(), PlayerId = otherId, Name = "Other Co" };
        db.Companies.AddRange(new Company { Id = companyId, PlayerId = playerId, Name = "Victim Co" }, otherCompany);
        var city = new City { Id = Guid.NewGuid(), Name = "Testville", CurrencyCode = "EUR" };
        db.Cities.Add(city);
        var bank = new Building { Id = Guid.NewGuid(), CompanyId = companyId, CityId = city.Id, Type = BuildingType.Bank, Name = "Bank" };
        var shop = new Building { Id = Guid.NewGuid(), CompanyId = otherCompany.Id, CityId = city.Id, Type = BuildingType.SalesShop, Name = "Shop" };
        db.Buildings.AddRange(bank, shop);
        db.BankAccounts.AddRange(
            new BankAccount { Id = Guid.NewGuid(), AccountNumber = "1111111111111111", CurrencyCode = "EUR", CompanyId = companyId, Balance = 0m },
            new BankAccount
            {
                Id = Guid.NewGuid(), AccountNumber = "2222222222222222", CurrencyCode = "EUR", CompanyId = otherCompany.Id,
                BankBuildingId = bank.Id, Balance = 800m, DepositedAtTick = 1,
            });
        db.BuildingSaleOffers.Add(new BuildingSaleOffer
        {
            Id = Guid.NewGuid(), BuildingId = shop.Id, BuyerPlayerId = playerId, BuyerCompanyId = companyId,
            OfferedPrice = 1_000m, EscrowAmount = 1_000m, EscrowCurrencyCode = "EUR",
        });
        await db.SaveChangesAsync();

        await new PlayerAccountPurgeService(db).PurgeAsync("victim@test.com", CancellationToken.None);

        Assert.Equal(800m, await db.BankAccounts.Where(a => a.CompanyId == govCompanyId && a.BankBuildingId == null).SumAsync(a => a.Balance));
    }

    [Fact]
    public async Task PurgeAsync_UnknownPlayer_ReturnsNotFound()
    {
        await using var db = CreateDb(nameof(PurgeAsync_UnknownPlayer_ReturnsNotFound));
        await SeedGovernmentAsync(db);

        var service = new PlayerAccountPurgeService(db);
        var result = await service.PurgeAsync("nobody@test.com", CancellationToken.None);

        Assert.False(result.PlayerFound);
        Assert.Equal(0, result.CompaniesRemoved);
    }

    [Fact]
    public async Task PurgeAsync_GovernmentActor_IsNeverPurged()
    {
        await using var db = CreateDb(nameof(PurgeAsync_GovernmentActor_IsNeverPurged));
        var (govPlayerId, _) = await SeedGovernmentAsync(db);

        var service = new PlayerAccountPurgeService(db);
        var result = await service.PurgeAsync(GovernmentActorConstants.GovernmentEmail, CancellationToken.None);

        Assert.False(result.PlayerFound);
        Assert.True(await db.Players.AnyAsync(p => p.Id == govPlayerId));
    }
}
