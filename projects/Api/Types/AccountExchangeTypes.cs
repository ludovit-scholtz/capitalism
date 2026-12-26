namespace Api.Types;

public sealed class AccountContextResult
{
    public string ActiveAccountType { get; set; } = string.Empty;
    public Guid? ActiveCompanyId { get; set; }
    public string ActiveAccountName { get; set; } = string.Empty;
}

public sealed class PersonAccountResult
{
    public Guid PlayerId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>Gross personal cash (includes tax reserve that is blocked).</summary>
    public decimal PersonalCash { get; set; }
    /// <summary>Amount of PersonalCash blocked for future tax payment (15% of stock-sale proceeds).</summary>
    public decimal TaxReserve { get; set; }
    /// <summary>Spendable cash = PersonalCash - TaxReserve.</summary>
    public decimal AvailableCash { get; set; }
    /// <summary>Total net wealth = AvailableCash + portfolio market value.</summary>
    public decimal TotalNetWealth { get; set; }
    public string ActiveAccountType { get; set; } = string.Empty;
    public Guid? ActiveCompanyId { get; set; }
    public List<PortfolioHoldingResult> Shareholdings { get; set; } = [];
    public List<PersonalInterestPaymentResult> InterestPayments { get; set; } = [];
    public List<DividendPaymentResult> DividendPayments { get; set; } = [];
    public List<PersonTradeRecordResult> StockTrades { get; set; } = [];
}

public sealed class PersonalInterestPaymentResult
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public Guid? BankBuildingId { get; set; }
    public string? BankBuildingName { get; set; }
    public decimal Amount { get; set; }
    public long RecordedAtTick { get; set; }
    public DateTime RecordedAtUtc { get; set; }
    public string CurrencyCode { get; set; } = "EUR";
    public string Description { get; set; } = string.Empty;
}

public sealed class PortfolioHoldingResult
{
    public Guid CompanyId { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public decimal ShareCount { get; set; }
    public decimal OwnershipRatio { get; set; }
    public decimal SharePrice { get; set; }
    public decimal MarketValue { get; set; }
}

public sealed class DividendPaymentResult
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public decimal ShareCount { get; set; }
    public decimal AmountPerShare { get; set; }
    public decimal TotalAmount { get; set; }
    public int GameYear { get; set; }
    public long RecordedAtTick { get; set; }
    public DateTime RecordedAtUtc { get; set; }
    public string Description { get; set; } = string.Empty;
}

public sealed class StockExchangeListingResult
{
    public Guid CompanyId { get; set; }
    public string StockSymbol { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string PrimaryCityName { get; set; } = "UNKNOWN";
    public string PrimaryIndustry { get; set; } = "DIVERSIFIED";
    public decimal TotalSharesIssued { get; set; }
    public decimal PublicFloatShares { get; set; }
    public decimal SharePrice { get; set; }
    public decimal DailyChangePercent { get; set; }
    public decimal MarketValue { get; set; }
    public decimal BidPrice { get; set; }
    public decimal AskPrice { get; set; }
    public decimal DividendPayoutRatio { get; set; }
    public decimal PlayerOwnedShares { get; set; }
    public decimal ControlledCompanyOwnedShares { get; set; }
    public decimal CombinedControlledOwnershipRatio { get; set; }
    public bool CanProposeDividend { get; set; }
    public bool CanClaimControl { get; set; }
    public bool CanMerge { get; set; }
}

public sealed class LimitOrderResult
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string StockSymbol { get; set; } = string.Empty;
    public string Side { get; set; } = string.Empty;
    public decimal LimitPrice { get; set; }
    public int Quantity { get; set; }
    public int FilledQuantity { get; set; }
    public int RemainingQuantity { get; set; }
    public string Status { get; set; } = string.Empty;
    public long CreatedAtTick { get; set; }
    public long UpdatedAtTick { get; set; }
}

public sealed class OrderBookLevelResult
{
    public decimal Price { get; set; }
    public int TotalQuantity { get; set; }
}

public sealed class OrderBookResult
{
    public string StockSymbol { get; set; } = string.Empty;
    public List<OrderBookLevelResult> Bids { get; set; } = [];
    public List<OrderBookLevelResult> Asks { get; set; } = [];
}

public sealed class StockTradeExecutionResult
{
    public Guid Id { get; set; }
    public string StockSymbol { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public int Quantity { get; set; }
    public long ExecutedAtTick { get; set; }
    public DateTime ExecutedAtUtc { get; set; }
}

public sealed class StockExchangePriceHistoryPointResult
{
    public Guid CompanyId { get; set; }
    public long Tick { get; set; }
    public decimal Price { get; set; }
    public DateTime RecordedAtUtc { get; set; }
}

public sealed class ShareTradeResult
{
    public Guid CompanyId { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public Guid? AccountCompanyId { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public decimal ShareCount { get; set; }
    public decimal PricePerShare { get; set; }
    public decimal TotalValue { get; set; }
    /// <summary>Amount reserved for tax (only set when AccountType is PERSON and trade direction is SELL).</summary>
    public decimal TaxReserved { get; set; }
    public decimal OwnedShareCount { get; set; }
    public decimal PublicFloatShares { get; set; }
    public decimal PersonalCash { get; set; }
    /// <summary>Tax reserve on the personal account after this trade.</summary>
    public decimal PersonalTaxReserve { get; set; }
    public decimal? CompanyCash { get; set; }
}

public sealed class PersonTradeRecordResult
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string Direction { get; set; } = string.Empty;
    public decimal ShareCount { get; set; }
    public decimal PricePerShare { get; set; }
    public decimal TotalValue { get; set; }
    public long RecordedAtTick { get; set; }
    public DateTime RecordedAtUtc { get; set; }
}

public sealed class MergeCompanyResult
{
    /// <summary>The destination company that received all transferred assets.</summary>
    public Guid DestinationCompanyId { get; set; }
    public string DestinationCompanyName { get; set; } = string.Empty;
    /// <summary>The name of the absorbed company (now closed).</summary>
    public string AbsorbedCompanyName { get; set; } = string.Empty;
    /// <summary>Cash transferred from the absorbed company to the destination company, converted to USD.</summary>
    public decimal CashTransferred { get; set; }
    /// <summary>Number of buildings transferred.</summary>
    public int BuildingsTransferred { get; set; }
}

public sealed class ReplaceCeoResult
{
    public Guid CompanyId { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public Guid NewCeoPlayerId { get; set; }
    public string NewCeoDisplayName { get; set; } = string.Empty;
}

/// <summary>A single shareholder row for a company's ownership breakdown.</summary>
public sealed class CompanyShareholderResult
{
    /// <summary>Display name of the shareholder (player display name or company name).</summary>
    public string HolderName { get; set; } = string.Empty;

    /// <summary>"PERSON" for a player's personal account, "COMPANY" for a company account.</summary>
    public string HolderType { get; set; } = string.Empty;

    /// <summary>Player ID if this is a personal holding.</summary>
    public Guid? HolderPlayerId { get; set; }

    /// <summary>Company ID if this is a company holding.</summary>
    public Guid? HolderCompanyId { get; set; }

    /// <summary>Number of shares owned by this holder.</summary>
    public decimal ShareCount { get; set; }

    /// <summary>Ownership percentage as a decimal fraction (e.g. 0.25 = 25%).</summary>
    public decimal OwnershipRatio { get; set; }
}

/// <summary>Full ownership breakdown for a listed company.</summary>
public sealed class CompanyOwnershipResult
{
    public Guid CompanyId { get; set; }
    public string CompanyName { get; set; } = string.Empty;

    /// <summary>Total shares issued by the company.</summary>
    public decimal TotalSharesIssued { get; set; }

    /// <summary>Shares not held by any named account (available public float).</summary>
    public decimal PublicFloatShares { get; set; }

    /// <summary>Number of distinct named shareholders.</summary>
    public int ShareholderCount { get; set; }

    /// <summary>Named shareholders ordered by ownership descending.</summary>
    public List<CompanyShareholderResult> Shareholders { get; set; } = [];
}

/// <summary>Eligibility snapshot for the "Launch Additional Company" flow.</summary>
public sealed class AdditionalCompanyPrerequisites
{
    /// <summary>Number of companies the player currently controls.</summary>
    public int CompanyCount { get; set; }

    /// <summary>True if the player controls fewer than the maximum allowed companies.</summary>
    public bool UnderMaxCap { get; set; }

    /// <summary>True if the player has at least one existing company.</summary>
    public bool HasExistingCompany { get; set; }

    /// <summary>Age of the player's oldest company in ticks.</summary>
    public long CompanyAgeTicks { get; set; }

    /// <summary>True if the oldest company is at least 8 760 ticks (1 game year) old.</summary>
    public bool CompanyAgeRequirementMet { get; set; }

    /// <summary>Ticks remaining until the age requirement is met (0 when already met).</summary>
    public long TicksUntilAgeRequirementMet { get; set; }

    /// <summary>Net income of the oldest company in the last 365 ticks.</summary>
    public decimal NetIncomeInWindow { get; set; }

    /// <summary>True if the oldest company had positive net income in the last 365 ticks.</summary>
    public bool ProfitabilityRequirementMet { get; set; }

    /// <summary>Player's current personal USD settlement balance.</summary>
    public decimal PersonalBalanceUsd { get; set; }

    /// <summary>True if the player's personal balance ≥ $200 000 USD.</summary>
    public bool BalanceRequirementMet { get; set; }

    /// <summary>True when all prerequisites are met and the player may call startAdditionalCompany.</summary>
    public bool AllRequirementsMet { get; set; }
}
