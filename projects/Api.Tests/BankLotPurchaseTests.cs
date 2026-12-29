using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>Buying a bank lot opens the bank in the same step, or buys nothing.</summary>
public sealed class BankLotPurchaseTests
{
    [Theory]
    [InlineData(50_000_000, true)]
    [InlineData(10_200_000, false)] // the capital alone, but not after the lot
    [InlineData(1_000_000, false)]
    public async Task BuyingABankLot_PaysLotAndBaseCapitalTogether(int funds, bool accepted)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var registered = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token } }",
            new { input = new { email = $"lot-banker-{Guid.NewGuid():N}@example.com", displayName = "Banker", password = "TestPass123!" } });
        var token = registered.GetProperty("data").GetProperty("register").GetProperty("token").GetString()!;
        var me = await TestHelpers.ExecuteGraphQlAsync(client, "{ me { id } }", token: token);
        var playerId = me.GetProperty("data").GetProperty("me").GetProperty("id").GetGuid();

        Guid companyId, lotId, accountId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var city = await db.Cities.FirstAsync(c => c.Name == "Bratislava");
            var company = new Company { Id = Guid.NewGuid(), PlayerId = playerId, Name = "Bank Co", FoundedAtUtc = DateTime.UtcNow };
            var account = new BankAccount
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, CurrencyCode = "EUR", Balance = funds,
                AccountNumber = "4242424242424243", CreatedAtUtc = DateTime.UtcNow,
            };
            var lot = new BuildingLot
            {
                Id = Guid.NewGuid(), CityId = city.Id, Name = "Bank Plot", Description = "Plot", District = "Financial District",
                Latitude = city.Latitude, Longitude = city.Longitude, Price = 500_000m, SuitableTypes = "BANK",
                ConcurrencyToken = Guid.NewGuid(),
            };
            db.AddRange(company, account, lot);
            await db.SaveChangesAsync();
            (companyId, lotId, accountId) = (company.Id, lot.Id, account.Id);
        }

        // The second mutation saves: a refused purchase must not be saved along with it.
        var result = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: PurchaseLotInput!) { purchaseLot(input: $input) { building { id } } updateCompanySettings(input: { companyId: \"" + companyId + "\", name: \"Later Co\", citySalarySettings: [] }) { id } }",
            new { input = new { companyId, lotId, buildingType = "BANK", buildingName = "Bought Bank" } },
            token);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var left = await after.BankAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.Balance).SingleAsync();
        if (!accepted)
        {
            Assert.Equal("INSUFFICIENT_FUNDS", result.GetProperty("errors")[0].GetProperty("extensions").GetProperty("code").GetString());
            Assert.Equal(funds, left);
            Assert.Null((await after.BuildingLots.AsNoTracking().SingleAsync(l => l.Id == lotId)).OwnerCompanyId);
            Assert.False(await after.Buildings.AnyAsync(b => b.CompanyId == companyId));
            Assert.False(await after.LedgerEntries.AnyAsync(e => e.CompanyId == companyId));
            return;
        }

        Assert.False(result.TryGetProperty("errors", out var errors), errors.ToString());
        var bankId = result.GetProperty("data").GetProperty("purchaseLot").GetProperty("building").GetProperty("id").GetGuid();
        var bank = await after.Buildings.AsNoTracking().SingleAsync(b => b.Id == bankId);
        Assert.True(bank.BaseCapitalDeposited);
        Assert.Equal((10_000_000m, 3m, 8m), (bank.TotalDeposits, bank.DepositInterestRatePercent, bank.LendingInterestRatePercent));
        var capital = await after.BankAccounts.AsNoTracking().SingleAsync(a => a.BankBuildingId == bankId && a.IsBaseCapitalDeposit);
        Assert.Equal(10_000_000m, capital.Balance);
        Assert.InRange(left, 1m, funds - 10_500_000m);
    }
}
