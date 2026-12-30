using Api.Data.Entities;

namespace Api.Utilities;

/// <summary>
/// Centralizes yearly ledger and income-tax calculations.
/// </summary>
public static class LedgerCalculator
{
    private static readonly HashSet<string> DeductibleCategories =
    [
        LedgerCategory.PurchasingCost,
        LedgerCategory.LaborCost,
        LedgerCategory.EnergyCost,
        LedgerCategory.Marketing,
        LedgerCategory.MediaHouseExpense,
        LedgerCategory.ShippingCost,
        LedgerCategory.Other,
        LedgerCategory.UnitUpgrade,
        // Banking operating costs are deductible (interest paid to depositors, loan interest expense)
        LedgerCategory.DepositInterestPaid,
        LedgerCategory.LoanInterestExpense,
        // Property maintenance on Apartment/Commercial buildings is a deductible operating cost
        LedgerCategory.PropertyMaintenance,
        // Late-payment penalties on loans, deductible when they are paid
        LedgerCategory.LoanPenalty,
    ];

    /// <summary>
    /// Loans and their repayment, money raised or contributed, merged cash, deposits and transfers move money but are
    /// neither profit nor loss, so sums of income and costs leave them out.
    /// </summary>
    public static readonly string[] MoneyMovements =
    [
        LedgerCategory.CentralBankBorrow, LedgerCategory.CentralBankRepay,
        LedgerCategory.DepositMade, LedgerCategory.DepositWithdrawn,
        LedgerCategory.BankAccountTransferIn, LedgerCategory.BankAccountTransferOut,
        LedgerCategory.LoanOrigination, LedgerCategory.LoanRepaymentPrincipal,
        LedgerCategory.FounderContribution, LedgerCategory.IpoRaise, LedgerCategory.MergerBalance,
        LedgerCategory.ForexSwapIn, LedgerCategory.ForexSwapOut, LedgerCategory.CampaignReward,
        LedgerCategory.StockOrderReserve,
    ];

    /// <summary>
    /// Everything left out when judging whether a company earns money: besides <see cref="MoneyMovements"/>, buying
    /// and selling buildings, upgrades and shares, which turn cash into an asset or back. Dividends are left out whole:
    /// a payout is not a cost of running the company, a released vote reserve is not income, and passing money between
    /// companies earns nothing.
    /// </summary>
    public static readonly string[] NotOperatingProfit =
    [
        .. MoneyMovements,
        LedgerCategory.PropertyPurchase, LedgerCategory.ConstructionCost, LedgerCategory.UnitUpgrade,
        LedgerCategory.BuildingAcquisition, LedgerCategory.BuildingSale,
        LedgerCategory.StockPurchase, LedgerCategory.StockSale,
        LedgerCategory.Dividend,
        // Paid on income of a company that was merged away, which the successor's sums never include.
        LedgerCategory.MergerTax,
    ];

    // The categories behind the lines of the statements. The totals and the drill-down read the same lists.
    public static readonly string[] RevenueCategories =
        [LedgerCategory.Revenue, LedgerCategory.GovernmentContractRevenue, LedgerCategory.GoodsSale];

    public static readonly string[] PurchasingCategories =
        [LedgerCategory.PurchasingCost, LedgerCategory.SupplyContractPayment];

    public static readonly string[] EnergyCategories =
        [LedgerCategory.EnergyCost, LedgerCategory.SpotMarketEnergyCost, LedgerCategory.FuelCost];

    public static readonly string[] MarketingCategories =
        [LedgerCategory.Marketing, LedgerCategory.MediaHouseExpense, LedgerCategory.MediaHouseContent];

    /// <summary>Contract penalties and cancellation fees are on both "other" lines: the sign says who got the money.</summary>
    public static readonly string[] OtherIncomeCategories =
    [
        LedgerCategory.SupplyContractRevenue, LedgerCategory.EnergyRevenue, LedgerCategory.GridSurplusIncome,
        LedgerCategory.SupplyContractPenalty,
    ];

    public static readonly string[] OtherCostCategories =
        [LedgerCategory.Other, LedgerCategory.GridFine, LedgerCategory.SupplyContractPenalty];

    /// <summary>
    /// Buying, building, upgrading and selling a building. They turn money into an asset or back, so the figures of what a
    /// building or city earns and spends leave out both sides.
    /// </summary>
    public static readonly string[] BuildingInvestmentCategories =
    [
        LedgerCategory.PropertyPurchase, LedgerCategory.ConstructionCost, LedgerCategory.UnitUpgrade,
        LedgerCategory.BuildingAcquisition, LedgerCategory.BuildingSale,
    ];

    private static decimal CostOf(IEnumerable<LedgerEntry> entries, string[] categories)
        => Math.Abs(entries.Where(entry => categories.Contains(entry.Category)).Sum(entry => entry.Amount));

    public static decimal GetTotalRevenue(IEnumerable<LedgerEntry> entries)
        => entries.Where(entry => RevenueCategories.Contains(entry.Category)).Sum(entry => entry.Amount);

    /// <summary>Income outside sales, rent, media and banking: supply contracts, energy and the power grid.</summary>
    public static decimal GetTotalOtherIncome(IEnumerable<LedgerEntry> entries)
        => entries
            .Where(entry => entry.Amount > 0m && OtherIncomeCategories.Contains(entry.Category))
            .Sum(entry => entry.Amount);

    public static decimal GetTotalPurchasingCosts(IEnumerable<LedgerEntry> entries)
        => CostOf(entries, PurchasingCategories);

    public static decimal GetTotalMarketingCosts(IEnumerable<LedgerEntry> entries)
        => CostOf(entries, MarketingCategories);

    public static decimal GetTotalLaborCosts(IEnumerable<LedgerEntry> entries)
    {
        return Math.Abs(entries
            .Where(entry => entry.Category == LedgerCategory.LaborCost)
            .Sum(entry => entry.Amount));
    }

    public static decimal GetTotalEnergyCosts(IEnumerable<LedgerEntry> entries)
        => CostOf(entries, EnergyCategories);

    public static decimal GetTotalShippingCosts(IEnumerable<LedgerEntry> entries)
    {
        return Math.Abs(entries
            .Where(entry => entry.Category == LedgerCategory.ShippingCost)
            .Sum(entry => entry.Amount));
    }

    public static decimal GetTotalTaxPaid(IEnumerable<LedgerEntry> entries)
    {
        return Math.Abs(entries
            .Where(entry => entry.Category == LedgerCategory.Tax)
            .Sum(entry => entry.Amount));
    }

    public static decimal GetTotalOtherCosts(IEnumerable<LedgerEntry> entries)
    {
        return Math.Abs(entries
            .Where(entry => OtherCostCategories.Contains(entry.Category) && entry.Amount < 0m)
            .Sum(entry => entry.Amount));
    }

    public static decimal GetTotalPropertyPurchases(IEnumerable<LedgerEntry> entries)
    {
        return Math.Abs(entries
            .Where(entry => entry.Category == LedgerCategory.PropertyPurchase)
            .Sum(entry => entry.Amount));
    }

    public static decimal GetTotalStockPurchaseCashOut(IEnumerable<LedgerEntry> entries)
    {
        return Math.Abs(entries
            .Where(entry => entry.Category == LedgerCategory.StockPurchase && entry.Amount < 0m)
            .Sum(entry => entry.Amount));
    }

    public static decimal GetTotalStockSaleCashIn(IEnumerable<LedgerEntry> entries)
    {
        return entries
            .Where(entry => entry.Category == LedgerCategory.StockSale && entry.Amount > 0m)
            .Sum(entry => entry.Amount);
    }

    /// <summary>Advertising income earned by this company's media house buildings.</summary>
    public static decimal GetTotalMediaHouseIncome(IEnumerable<LedgerEntry> entries)
    {
        return entries
            .Where(entry => entry.Category == LedgerCategory.MediaHouseIncome && entry.Amount > 0m)
            .Sum(entry => entry.Amount);
    }

    /// <summary>Rental income earned from Apartment and Commercial buildings each tick.</summary>
    public static decimal GetTotalRentIncome(IEnumerable<LedgerEntry> entries)
    {
        return entries
            .Where(entry => entry.Category == LedgerCategory.RentIncome && entry.Amount > 0m)
            .Sum(entry => entry.Amount);
    }

    /// <summary>Property maintenance costs associated with Apartment and Commercial buildings.</summary>
    public static decimal GetTotalPropertyMaintenance(IEnumerable<LedgerEntry> entries)
    {
        return Math.Abs(entries
            .Where(entry => entry.Category == LedgerCategory.PropertyMaintenance && entry.Amount < 0m)
            .Sum(entry => entry.Amount));
    }

    // ── Banking income/expense helpers ────────────────────────────────────────

    /// <summary>Deposit interest earned by this company as a depositor (income).</summary>
    public static decimal GetTotalDepositInterestReceived(IEnumerable<LedgerEntry> entries)
    {
        return entries
            .Where(entry => entry.Category == LedgerCategory.DepositInterestReceived)
            .Sum(entry => entry.Amount);
    }

    /// <summary>Deposit interest paid out by this company's bank to depositors (expense).</summary>
    /// <summary>
    /// Total deposit interest paid by this bank to its depositors, as an absolute (positive) expense amount.
    /// DepositInterestPaid ledger entries are stored as negative amounts (cash outflow for the bank);
    /// <see cref="Math.Abs"/> converts them to a positive expense figure for reporting.
    /// </summary>
    public static decimal GetTotalDepositInterestPaid(IEnumerable<LedgerEntry> entries)
    {
        return Math.Abs(entries
            .Where(entry => entry.Category == LedgerCategory.DepositInterestPaid)
            .Sum(entry => entry.Amount));
    }

    /// <summary>Loan interest income earned by this company as a bank/lender.</summary>
    public static decimal GetTotalLoanInterestIncome(IEnumerable<LedgerEntry> entries)
    {
        return entries
            .Where(entry => entry.Category == LedgerCategory.LoanInterestIncome)
            .Sum(entry => entry.Amount);
    }

    /// <summary>Late-payment penalties this company paid as a borrower.</summary>
    public static decimal GetTotalLoanPenalties(IEnumerable<LedgerEntry> entries)
        => -entries
            .Where(entry => entry.Category == LedgerCategory.LoanPenalty && entry.Amount < 0m)
            .Sum(entry => entry.Amount);

    /// <summary>
    /// The cash a bank gets and gives back: borrowing from the central bank and repaying it, and customers' deposits
    /// and payouts. Those are the transfer rows filed under a bank building, still owned or not. The only other
    /// transfer rows with a building are the two sides of funding a building account, which cancel out.
    /// </summary>
    public static decimal GetBankFundingCashFlow(IReadOnlyCollection<LedgerEntry> entries)
        => entries.Where(entry => entry.Category == LedgerCategory.CentralBankBorrow).Sum(entry => Math.Abs(entry.Amount))
            - entries.Where(entry => entry.Category == LedgerCategory.CentralBankRepay).Sum(entry => Math.Abs(entry.Amount))
            + entries.Where(entry => entry.Category is LedgerCategory.BankAccountTransferIn or LedgerCategory.BankAccountTransferOut
                    && entry.BuildingId != null)
                .Sum(entry => entry.Amount);

    /// <summary>Loan interest expense paid by this company as a borrower.</summary>
    public static decimal GetTotalLoanInterestExpense(IEnumerable<LedgerEntry> entries)
    {
        return Math.Abs(entries
            .Where(entry => entry.Category == LedgerCategory.LoanInterestExpense)
            .Sum(entry => entry.Amount));
    }

    /// <summary>
    /// Base capital a company puts into its own bank, and excess of it returned, move money between its own accounts:
    /// the deposit and withdrawal figures count them, the cash flow must not.
    /// </summary>
    public static decimal GetOwnBaseCapitalMoves(IEnumerable<LedgerEntry> entries)
        => entries
            .Where(entry => (entry.Category == LedgerCategory.DepositMade && entry.Description.StartsWith("Base capital deposit to activate "))
                || (entry.Category == LedgerCategory.DepositWithdrawn && entry.Description.StartsWith("Excess base capital of ")))
            .Sum(entry => entry.Amount);

    /// <summary>Net cash out for deposits made (positive = cash left company).</summary>
    public static decimal GetTotalDepositsMade(IEnumerable<LedgerEntry> entries)
    {
        return Math.Abs(entries
            .Where(entry => entry.Category == LedgerCategory.DepositMade)
            .Sum(entry => entry.Amount));
    }

    /// <summary>Net cash in from deposit withdrawals (positive = cash returned).</summary>
    public static decimal GetTotalDepositsWithdrawn(IEnumerable<LedgerEntry> entries)
    {
        return entries
            .Where(entry => entry.Category == LedgerCategory.DepositWithdrawn && entry.Amount > 0m)
            .Sum(entry => entry.Amount);
    }

    /// <summary>What the statement and each year of its history show as earned after every cost it lists.</summary>
    public static decimal ComputeNetIncome(IReadOnlyCollection<LedgerEntry> entries)
        => GetTotalRevenue(entries) + GetTotalMediaHouseIncome(entries) + GetTotalRentIncome(entries)
            + GetTotalOtherIncome(entries)
            + GetTotalDepositInterestReceived(entries) + GetTotalLoanInterestIncome(entries)
            - GetTotalPurchasingCosts(entries) - GetTotalShippingCosts(entries) - GetTotalLaborCosts(entries)
            - GetTotalEnergyCosts(entries) - GetTotalMarketingCosts(entries) - GetTotalTaxPaid(entries)
            - GetTotalOtherCosts(entries) - GetTotalPropertyMaintenance(entries)
            - GetTotalDepositInterestPaid(entries) - GetTotalLoanInterestExpense(entries) - GetTotalLoanPenalties(entries);

    /// <summary>
    /// The statement's earnings as cash: less the tax of a merged company, which is not the successor's cost but left its
    /// accounts, and less interest that stayed in a deposit.
    /// </summary>
    public static decimal ComputeCashFromOperations(IReadOnlyCollection<LedgerEntry> entries, decimal interestKeptInDeposits)
        => ComputeNetIncome(entries)
            + entries.Where(entry => entry.Category == LedgerCategory.MergerTax).Sum(entry => entry.Amount)
            - interestKeptInDeposits;

    /// <summary>Money put into building and upgrading, negative when it was spent.</summary>
    public static decimal GetConstructionCashFlow(IEnumerable<LedgerEntry> entries)
        => entries
            .Where(entry => entry.Category is LedgerCategory.ConstructionCost or LedgerCategory.UnitUpgrade)
            .Sum(entry => entry.Amount);

    /// <summary>
    /// Loans taken minus lent and repayments received minus made: positive rows are money the company got, negative rows
    /// money it gave, on both sides of a loan.
    /// </summary>
    public static decimal GetLoanPrincipalCashFlow(IEnumerable<LedgerEntry> entries)
        => entries
            .Where(entry => entry.Category is LedgerCategory.LoanOrigination or LedgerCategory.LoanRepaymentPrincipal)
            .Sum(entry => entry.Amount);

    /// <summary>Buildings sold minus buildings bought from other players.</summary>
    public static decimal GetBuildingTradeCashFlow(IEnumerable<LedgerEntry> entries)
        => entries
            .Where(entry => entry.Category is LedgerCategory.BuildingSale or LedgerCategory.BuildingAcquisition)
            .Sum(entry => entry.Amount);

    public static decimal ComputeTaxableIncome(IEnumerable<LedgerEntry> entries)
    {
        var ledgerEntries = entries.ToList();
        var revenue = GetTotalRevenue(ledgerEntries);
        // Banking interest income and media house advertising income are also taxable
        var bankingIncome = GetTotalDepositInterestReceived(ledgerEntries) + GetTotalLoanInterestIncome(ledgerEntries);
        var mediaHouseIncome = GetTotalMediaHouseIncome(ledgerEntries);
        var rentIncome = GetTotalRentIncome(ledgerEntries);
        var deductibleCosts = Math.Abs(ledgerEntries
            .Where(entry => DeductibleCategories.Contains(entry.Category) && entry.Amount < 0m)
            .Sum(entry => entry.Amount));

        return Math.Max(revenue + bankingIncome + mediaHouseIncome + rentIncome - deductibleCosts, 0m);
    }
}
