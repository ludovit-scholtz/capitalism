using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Engine.Phases;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Api.Tests;

/// <summary>The statement, its history, the cash flow and the tax count the same things the same way.</summary>
public sealed class ProfitFiguresTests
{
    private const long TicksPerYear = GameConstants.TicksPerYear;

    private const string LedgerQuery = """
        query Ledger($companyId: UUID!, $gameYear: Int) {
          companyLedger(companyId: $companyId, gameYear: $gameYear) {
            netIncome taxableIncome totalLoanPenalties totalDepositInterestReceived
            cashFromOperations cashFromInvestments cashFromBanking
            history { gameYear netIncome taxableIncome }
          }
        }
        """;

    private static LedgerEntry Entry(Guid companyId, string category, decimal amount, long tick = 10, Guid? accountId = null) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        BankAccountId = accountId,
        Category = category,
        Amount = amount,
        RecordedAtTick = tick,
        Description = "profit figures test",
        RecordedAtUtc = DateTime.UtcNow,
    };

    private static BankAccount Account(Guid companyId, decimal balance, Guid? bankBuildingId = null, long? depositedAtTick = null) => new()
    {
        Id = Guid.NewGuid(),
        AccountNumber = $"{Random.Shared.NextInt64(1_000_000_000_000_000L, 9_999_999_999_999_999L)}",
        CurrencyCode = "EUR",
        Balance = balance,
        CompanyId = companyId,
        BankBuildingId = bankBuildingId,
        DepositedAtTick = depositedAtTick,
    };

    [Fact]
    public async Task StatementAndHistory_AgreeOnAPastYear_AndCashFlowCountsEachMovementOnce()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        var register = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation Register($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = $"profit-{Guid.NewGuid():N}@test.com", displayName = "Profit", password = "Password1!" } });
        var payload = register.GetProperty("data").GetProperty("register");
        var token = payload.GetProperty("token").GetString()!;
        var playerId = Guid.Parse(payload.GetProperty("player").GetProperty("id").GetString()!);

        var companyId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Companies.Add(new Company { Id = companyId, PlayerId = playerId, Name = "Profit Co", FoundedAtUtc = DateTime.UtcNow });
            var deposit = Account(companyId, 1_040m, Guid.NewGuid(), depositedAtTick: 1);
            var ordinary = Account(companyId, 0m);
            db.BankAccounts.AddRange(deposit, ordinary);
            db.LedgerEntries.AddRange(
                Entry(companyId, LedgerCategory.Revenue, 1_000m),
                Entry(companyId, LedgerCategory.MediaHouseExpense, -10m),
                Entry(companyId, LedgerCategory.LoanInterestIncome, 50m),
                Entry(companyId, LedgerCategory.LoanInterestExpense, -20m),
                Entry(companyId, LedgerCategory.LoanPenalty, -30m),
                Entry(companyId, LedgerCategory.DepositInterestPaid, -5m),
                // Added to the deposit before #754: income, but the cash arrives with the withdrawal.
                Entry(companyId, LedgerCategory.DepositInterestReceived, 40m, accountId: deposit.Id),
                Entry(companyId, LedgerCategory.DepositInterestReceived, 7m, accountId: ordinary.Id),
                // Lends 500 and gets 100 back; borrows 300 and repays 80.
                Entry(companyId, LedgerCategory.LoanOrigination, -500m),
                Entry(companyId, LedgerCategory.LoanRepaymentPrincipal, 100m),
                Entry(companyId, LedgerCategory.LoanOrigination, 300m),
                Entry(companyId, LedgerCategory.LoanRepaymentPrincipal, -80m),
                Entry(companyId, LedgerCategory.BuildingSale, 900m),
                Entry(companyId, LedgerCategory.BuildingAcquisition, -400m));
            var gameState = await db.GameStates.SingleAsync();
            gameState.CurrentTick = TicksPerYear + 5;
            await db.SaveChangesAsync();
        }

        var result = await TestHelpers.ExecuteGraphQlAsync(client, LedgerQuery, new { companyId, gameYear = 2000 }, token);
        var ledger = result.GetProperty("data").GetProperty("companyLedger");
        decimal Figure(string name) => ledger.GetProperty(name).GetDecimal();

        const decimal netIncome = 1_000m - 10m + 50m - 20m - 30m - 5m + 47m;
        Assert.Equal(30m, Figure("totalLoanPenalties"));
        Assert.Equal(47m, Figure("totalDepositInterestReceived"));
        Assert.Equal(netIncome, Figure("netIncome"));
        Assert.Equal(netIncome, Figure("taxableIncome")); // every cost above is deductible, the penalty included
        Assert.Equal(netIncome - 40m, Figure("cashFromOperations"));
        Assert.Equal(500m, Figure("cashFromInvestments"));
        Assert.Equal(-500m + 100m + 300m - 80m, Figure("cashFromBanking"));

        var year = ledger.GetProperty("history").EnumerateArray().Single(row => row.GetProperty("gameYear").GetInt32() == 2000);
        Assert.Equal(netIncome, year.GetProperty("netIncome").GetDecimal());
        Assert.Equal(Figure("taxableIncome"), year.GetProperty("taxableIncome").GetDecimal());
    }

    [Fact]
    public void DividendsAreNotOperatingProfit_AndPenaltiesAreDeductible()
    {
        Assert.Contains(LedgerCategory.Dividend, LedgerCalculator.NotOperatingProfit);
        Assert.Equal(70m, LedgerCalculator.ComputeTaxableIncome(
        [
            Entry(Guid.NewGuid(), LedgerCategory.Revenue, 100m),
            Entry(Guid.NewGuid(), LedgerCategory.LoanPenalty, -30m),
            Entry(Guid.NewGuid(), LedgerCategory.LoanPenalty, 0m),
        ]));
    }

    [Fact]
    public void GoodsBoughtByAnotherCompany_AreTheSellersRevenueAndProfit()
    {
        var sale = Entry(Guid.NewGuid(), LedgerCategory.GoodsSale, 80m);

        Assert.DoesNotContain(LedgerCategory.GoodsSale, LedgerCalculator.NotOperatingProfit);
        Assert.Equal(80m, LedgerCalculator.GetTotalRevenue([sale]));
        Assert.Equal(80m, LedgerCalculator.ComputeTaxableIncome([sale]));
    }

    [Theory]
    [InlineData(1_200_000, 100_000, 100_000, 0)] // the sale covers the whole debt
    [InlineData(250_000, 300_000, 200_000, 100_000)] // recovers 200,000, all of it penalty
    public async Task Foreclosure_BooksTheRecoveredPenaltyAsExpenseAndIncome(
        int appraised, int accumulatedPenalty, int recoveredPenalty, int penaltyLeft)
    {
        await using var factory = new ApiWebApplicationFactory();
        factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var city = await db.Cities.FirstAsync(c => c.Name == "Bratislava");

        var borrower = await AddCompanyAsync(db, "Borrower");
        var lender = await AddCompanyAsync(db, "Lender");
        var building = new Building
        {
            Id = Guid.NewGuid(), CompanyId = borrower.Id, CityId = city.Id, Type = BuildingType.Factory,
            Name = "Collateral", Latitude = 48.15, Longitude = 17.1, Level = 1, IsForSale = true, AskingPrice = 1m,
        };
        var offer = new LoanOffer
        {
            Id = Guid.NewGuid(), BankBuildingId = building.Id, LenderCompanyId = lender.Id, AnnualInterestRatePercent = 10m,
            MaxPrincipalPerLoan = 600_000m, TotalCapacity = 1_000_000m, DurationTicks = 1440L, IsActive = true,
        };
        var loan = new Loan
        {
            Id = Guid.NewGuid(), LoanOfferId = offer.Id, BorrowerCompanyId = borrower.Id, LenderCompanyId = lender.Id,
            BankBuildingId = building.Id, OriginalPrincipal = 500_000m, RemainingPrincipal = 500_000m,
            AccumulatedPenalty = accumulatedPenalty, Status = LoanStatus.Defaulted, DefaultedAtTick = 200L,
            NextPaymentTick = 100_000L, DueTick = 100_000L, TotalPayments = 10, CollateralBuildingId = building.Id,
            CollateralAppraisedValue = appraised,
        };
        db.AddRange(building, offer, loan);
        var gameState = await db.GameStates.SingleAsync();
        gameState.CurrentTick = 200L + BuildingDestructionPhase.ForeclosureWindowTicks;
        await db.SaveChangesAsync();

        await new TickProcessor(db, scope.ServiceProvider.GetServices<ITickPhase>(), new NullLogger<TickProcessor>()).ProcessTickAsync();

        var rows = await db.LedgerEntries.Where(e => e.BuildingId == building.Id || e.CompanyId == lender.Id).ToListAsync();
        Assert.Equal(-recoveredPenalty, rows.Where(e => e.CompanyId == borrower.Id && e.Category == LedgerCategory.LoanPenalty).Sum(e => e.Amount));
        Assert.Equal(recoveredPenalty, rows.Where(e => e.CompanyId == lender.Id && e.Category == LedgerCategory.LoanInterestIncome).Sum(e => e.Amount));
        Assert.Equal(penaltyLeft, loan.AccumulatedPenalty);

        // Principal set off by the foreclosure is no payment the borrower made; the rows add up to the surplus it received.
        Assert.DoesNotContain(rows, e => e.CompanyId == borrower.Id && e.Category == LedgerCategory.LoanRepaymentPrincipal);
        var account = await db.BankAccounts.SingleAsync(a => a.CompanyId == borrower.Id);
        Assert.Equal(account.Balance, rows.Where(e => e.CompanyId == borrower.Id && e.BankAccountId == account.Id).Sum(e => e.Amount));
    }

    [Fact]
    public async Task PenaltyAccrualRowsFromBefore627_AreZeroedOnStart()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var old = Entry(Guid.NewGuid(), LedgerCategory.LoanPenalty, -1_000m);
        old.Description = "Missed loan payment penalty (missed payment #1)";
        var paid = Entry(old.CompanyId, LedgerCategory.LoanPenalty, -200m);
        paid.Description = "Missed-payment penalty paid with payment 2/10";
        db.LedgerEntries.AddRange(old, paid);
        await db.SaveChangesAsync();

        await AppDbInitializer.ZeroAccruedPenaltyRowsAsync(db);

        Assert.Equal(0m, old.Amount);
        Assert.Equal(-200m, paid.Amount);
    }

    private static async Task<Company> AddCompanyAsync(AppDbContext db, string name)
    {
        var player = new Player
        {
            Id = Guid.NewGuid(), Email = $"{name}-{Guid.NewGuid():N}@test.com", DisplayName = name, PasswordHash = "h", Role = PlayerRole.Player,
        };
        var company = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = name };
        db.Players.Add(player);
        db.Companies.Add(company);
        await db.SaveChangesAsync();
        return company;
    }
}
