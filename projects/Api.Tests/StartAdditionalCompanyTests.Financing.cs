using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class StartAdditionalCompanyTests
{
    /// <summary>Money a company borrowed, raised or was given is not profit, however much of it arrived.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(LedgerCategory.LoanOrigination)]
    [InlineData(LedgerCategory.FounderContribution)]
    [InlineData(LedgerCategory.IpoRaise)]
    [InlineData(LedgerCategory.MergerBalance)]
    public async Task StartAdditionalCompany_WithUnprofitableFirstCompany_ReturnsNotProfitableError(string? financing)
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        var token = await RegisterAsync(client, "unprofitable@test.com");
        var playerId = await GetPlayerIdAsync(client, token);
        var cityId = await GetBratislavaCityIdAsync(factory);

        // Company is old enough but has NOT generated profit in last 365 ticks.
        var companyId = await SeedCompanyAsync(factory, playerId, ageTicks: 10_000);
        // Do NOT seed profitable ledger entries.
        if (financing is not null)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(), CompanyId = companyId, Category = financing, Description = "Financing",
                Amount = 500_000m, RecordedAtTick = await db.GameStates.Select(g => g.CurrentTick).FirstAsync(),
                RecordedAtUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var result = await ExecuteAsync(client,
            StartAdditionalCompanyMutation,
            new { input = new { companyName = "Second Corp", cityId, ipoRaiseTarget = 200_000m } },
            token);

        var errors = result.GetProperty("errors");
        Assert.True(errors.GetArrayLength() > 0);
        var code = errors[0].GetProperty("extensions").GetProperty("code").GetString();
        Assert.Equal("COMPANY_NOT_PROFITABLE", code);
    }
}
