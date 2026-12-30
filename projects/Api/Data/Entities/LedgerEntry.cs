using System.ComponentModel.DataAnnotations;
namespace Api.Data.Entities;

/// <summary>Records a single financial event for a company.</summary>
public sealed class LedgerEntry
{
    /// <summary>
    /// Starts the description of a sale between two buildings of one company, which is not a sale to the public. Rows
    /// that purchasing wrote earlier carry it, so it must not change.
    /// </summary>
    public const string InternalSalePrefix = "Internal sale: ";

    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Company Company { get; set; } = null!;
    public Guid? BuildingId { get; set; }
    public Building? Building { get; set; }
    public Guid? BankAccountId { get; set; }
    public BankAccount? BankAccount { get; set; }
    public Guid? BuildingUnitId { get; set; }
    public BuildingUnit? BuildingUnit { get; set; }

    /// <summary>Category: REVENUE, PURCHASING_COST, PROPERTY_PURCHASE, UNIT_UPGRADE, MARKETING, TAX, OTHER</summary>
    [Required, MaxLength(40)]
    public string Category { get; set; } = string.Empty;

    [MaxLength(500)]
    public string Description { get; set; } = string.Empty;

    /// <summary>Positive = income, negative = expense.</summary>
    public decimal Amount { get; set; }

    public long RecordedAtTick { get; set; }
    public DateTime RecordedAtUtc { get; set; } = DateTime.UtcNow;

    public Guid? ProductTypeId { get; set; }
    public ProductType? ProductType { get; set; }
    public Guid? ResourceTypeId { get; set; }
    public ResourceType? ResourceType { get; set; }
}

public static class LedgerCategory
{
    public const string Revenue = "REVENUE";
    public const string PurchasingCost = "PURCHASING_COST";
    public const string LaborCost = "LABOR_COST";
    public const string EnergyCost = "ENERGY_COST";
    public const string PropertyPurchase = "PROPERTY_PURCHASE";
    public const string ConstructionCost = "CONSTRUCTION_COST";
    public const string UnitUpgrade = "UNIT_UPGRADE";
    public const string Marketing = "MARKETING";
    public const string ShippingCost = "SHIPPING_COST";
    public const string MediaHouseIncome = "MEDIA_HOUSE_INCOME";
    public const string MediaHouseContent = "MEDIA_HOUSE_CONTENT";
    public const string MediaHouseExpense = "MEDIA_HOUSE_EXPENSE";
    public const string BrandQualityRecord = "BRAND_QUALITY_RECORD";
    public const string Tax = "TAX";
    public const string Dividend = "DIVIDEND";
    public const string RentIncome = "RENT_INCOME";
    public const string PropertyMaintenance = "PROPERTY_MAINTENANCE";
    public const string Other = "OTHER";
    public const string LoanOrigination = "LOAN_ORIGINATION";
    public const string LoanRepaymentPrincipal = "LOAN_REPAYMENT_PRINCIPAL";
    public const string LoanInterestExpense = "LOAN_INTEREST_EXPENSE";
    public const string LoanInterestIncome = "LOAN_INTEREST_INCOME";
    public const string LoanPenalty = "LOAN_PENALTY";
    public const string DiscardedResources = "DISCARDED_RESOURCES";
    /// <summary>Cash a buy limit order sets aside or gets back; the fill itself is a stock purchase.</summary>
    public const string StockOrderReserve = "STOCK_ORDER_RESERVE";
    public const string StockPurchase = "STOCK_PURCHASE";
    public const string StockSale = "STOCK_SALE";
    public const string DepositMade = "DEPOSIT_MADE";
    public const string DepositWithdrawn = "DEPOSIT_WITHDRAWN";
    public const string DepositInterestPaid = "DEPOSIT_INTEREST_PAID";
    public const string DepositInterestReceived = "DEPOSIT_INTEREST_RECEIVED";
    public const string CentralBankBorrow = "CENTRAL_BANK_BORROW";
    public const string CentralBankRepay = "CENTRAL_BANK_REPAY";
    /// <summary>Income earned by a power plant operator when city supply exceeds demand.</summary>
    public const string GridSurplusIncome = "GRID_SURPLUS_INCOME";
    /// <summary>Fine charged to a power plant operator when city supply falls below demand.</summary>
    public const string GridFine = "GRID_FINE";
    public const string ForexSwapOut = "FOREX_SWAP_OUT";
    public const string ForexSwapIn = "FOREX_SWAP_IN";
    /// <summary>Outgoing leg of a player-initiated transfer between two of their own bank accounts.</summary>
    public const string BankAccountTransferOut = "BANK_ACCOUNT_TRANSFER_OUT";
    /// <summary>Incoming leg of a player-initiated transfer between two of their own bank accounts.</summary>
    public const string BankAccountTransferIn = "BANK_ACCOUNT_TRANSFER_IN";
    /// <summary>Initial founder contribution from the player's personal government starter deposit into the company account.</summary>
    public const string FounderContribution = "FOUNDER_CONTRIBUTION";
    /// <summary>IPO public shareholder investment credited to the company account at formation.</summary>
    public const string IpoRaise = "IPO_RAISE";

    /// <summary>Cash taken over from a company that was merged into this one.</summary>
    public const string MergerBalance = "MERGER_BALANCE";
    /// <summary>Tax settled on an absorbed company. Its income leaves with its ledger, so this is not the successor's cost.</summary>
    public const string MergerTax = "MERGER_TAX";
    /// <summary>
    /// Fuel procurement cost for thermal power plants (COAL/GAS).
    /// Charged each tick when FUEL_PURCHASE units procure fuel and store it in the plant's reserve.
    /// Amount is proportional to fuel procured × city fuel price index.
    /// </summary>
    public const string FuelCost = "FUEL_COST";
    /// <summary>
    /// Debit recorded on the buyer's company ledger when they purchase a building from another player.
    /// Amount is negative (expense). A corresponding credit is recorded on the seller's ledger.
    /// </summary>
    public const string BuildingAcquisition = "BUILDING_ACQUISITION";
    /// <summary>
    /// Credit recorded on the seller's company ledger when they sell a building to another player.
    /// Amount is positive (income). A corresponding debit is recorded on the buyer's ledger.
    /// </summary>
    public const string BuildingSale = "BUILDING_SALE";
    /// <summary>
    /// Income earned by a power plant owner when spot-market energy is purchased by deficit buildings.
    /// Amount is positive. Written each tick when auto-matching settles in <c>EnergySpotMarketPhase</c>.
    /// </summary>
    public const string EnergyRevenue = "ENERGY_REVENUE";
    /// <summary>
    /// Expense charged to a building owner each tick when the building purchases energy
    /// from the spot market (i.e., via an <see cref="EnergyListing"/>).
    /// Amount is negative. Written each tick in <c>EnergySpotMarketPhase</c>.
    /// </summary>
    public const string SpotMarketEnergyCost = "SPOT_MARKET_ENERGY_COST";
    /// <summary>Expense recorded when perishable inventory quality reaches zero and the entire stock is written off.</summary>
    public const string SpoilageLoss = "SPOILAGE_LOSS";
    public const string GovernmentContractRevenue = "GOVERNMENT_CONTRACT_REVENUE";
    public const string SupplyContractRevenue = "SUPPLY_CONTRACT_REVENUE";

    /// <summary>
    /// What a seller was paid when another building bought its goods through a purchasing unit. Shown on the statement;
    /// not counted as revenue in profit or tax figures.
    /// </summary>
    public const string GoodsSale = "GOODS_SALE";
    public const string SupplyContractPayment = "SUPPLY_CONTRACT_PAYMENT";
    public const string SupplyContractPenalty = "SUPPLY_CONTRACT_PENALTY";
    public const string CampaignReward = "CAMPAIGN_REWARD";
}
