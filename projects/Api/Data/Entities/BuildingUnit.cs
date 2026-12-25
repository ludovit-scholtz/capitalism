using System.ComponentModel.DataAnnotations;

namespace Api.Data.Entities;

/// <summary>
/// Represents a unit placed in a building's 4x4 grid.
/// Units define the operational capabilities of a building.
/// Grid positions range from (0,0) to (3,3).
/// </summary>
public sealed class BuildingUnit
{
    /// <summary>Unique identifier for the unit.</summary>
    public Guid Id { get; set; }

    /// <summary>The building this unit belongs to.</summary>
    public Guid BuildingId { get; set; }

    /// <summary>Navigation property to the parent building.</summary>
    public Building Building { get; set; } = null!;

    /// <summary>
    /// Unit type determining its function. Valid types depend on building type:
    /// Mine: MINING, STORAGE, B2B_SALES
    /// Factory: PURCHASE, MANUFACTURING, BRANDING, STORAGE, B2B_SALES
    /// Sales Shop: PURCHASE, MARKETING, STORAGE, PUBLIC_SALES
    /// R&amp;D: PRODUCT_QUALITY, BRAND_QUALITY
    /// Power Plant: POWER_GENERATION, BATTERY_STORAGE
    /// </summary>
    [Required, MaxLength(30)]
    public string UnitType { get; set; } = string.Empty;

    /// <summary>Grid column position (0-3).</summary>
    public int GridX { get; set; }

    /// <summary>Grid row position (0-3).</summary>
    public int GridY { get; set; }

    /// <summary>Current upgrade level of this unit.</summary>
    public int Level { get; set; } = 1;

    /// <summary>
    /// Game tick at which the unit was built, changed, repriced or emptied by the player, or back from a longer stop of its building; idle time counts from here.
    /// 0 for units older than this field.
    /// </summary>
    public long ConfiguredAtTick { get; set; }

    /// <summary>Whether the link to the unit above is active.</summary>
    public bool LinkUp { get; set; }

    /// <summary>Whether the link to the unit below is active.</summary>
    public bool LinkDown { get; set; }

    /// <summary>Whether the link to the unit on the left is active.</summary>
    public bool LinkLeft { get; set; }

    /// <summary>Whether the link to the unit on the right is active.</summary>
    public bool LinkRight { get; set; }

    /// <summary>Whether the diagonal link to the unit above-left is active.</summary>
    public bool LinkUpLeft { get; set; }

    /// <summary>Whether the diagonal link to the unit above-right is active.</summary>
    public bool LinkUpRight { get; set; }

    /// <summary>Whether the diagonal link to the unit below-left is active.</summary>
    public bool LinkDownLeft { get; set; }

    /// <summary>Whether the diagonal link to the unit below-right is active.</summary>
    public bool LinkDownRight { get; set; }

    // ── Unit-specific configuration ──

    /// <summary>Resource type this unit works with (Mining, Purchase, Storage, B2B Sales).</summary>
    public Guid? ResourceTypeId { get; set; }

    /// <summary>Product type this unit works with (Manufacturing, Purchase, Public Sales, Branding).</summary>
    public Guid? ProductTypeId { get; set; }

    /// <summary>Minimum selling price for B2B Sales or Public Sales units.</summary>
    public decimal? MinPrice { get; set; }

    /// <summary>Maximum purchase price for Purchase units.</summary>
    public decimal? MaxPrice { get; set; }

    /// <summary>
    /// Purchase source for Purchase units: EXCHANGE, LOCAL, OPTIMAL.
    /// </summary>
    [MaxLength(20)]
    public string? PurchaseSource { get; set; }

    /// <summary>
    /// Sale/purchase visibility: PUBLIC, COMPANY, GROUP.
    /// </summary>
    [MaxLength(20)]
    public string? SaleVisibility { get; set; }

    /// <summary>Marketing budget per tick for Marketing units.</summary>
    public decimal? Budget { get; set; }

    /// <summary>Media house building ID that the Marketing unit uses.</summary>
    public Guid? MediaHouseBuildingId { get; set; }

    /// <summary>Minimum product quality for Purchase units (0.0-1.0).</summary>
    public decimal? MinQuality { get; set; }

    /// <summary>
    /// Brand scope for Branding units: PRODUCT, CATEGORY, COMPANY.
    /// </summary>
    [MaxLength(20)]
    public string? BrandScope { get; set; }

    /// <summary>Lock purchases to a specific vendor company ID.</summary>
    public Guid? VendorLockCompanyId { get; set; }

    /// <summary>Lock exchange purchases to a specific source city ID. Applies when PurchaseSource is EXCHANGE.</summary>
    public Guid? LockedCityId { get; set; }

    /// <summary>
    /// Industry category for BRAND_QUALITY units with CATEGORY scope (e.g. "FURNITURE", "FOOD_PROCESSING").
    /// When set, brand research improves the category brand for this industry directly.
    /// If null and scope is CATEGORY, the system falls back to the industry of the selected ProductType.
    /// </summary>
    [MaxLength(50)]
    public string? IndustryCategory { get; set; }

    /// <summary>
    /// Optional minimum inventory threshold used for PUBLIC_SALES low-stock alerts.
    /// When set, the player receives an alert once current inventory drops below this value.
    /// </summary>
    public decimal? LowInventoryAlertThreshold { get; set; }

    /// <summary>
    /// Internal latch to suppress duplicate low-stock alerts while inventory remains below
    /// <see cref="LowInventoryAlertThreshold"/>.
    /// </summary>
    public bool IsLowInventoryAlertActive { get; set; }
}

/// <summary>Defines valid unit types for each building type.</summary>
public static class UnitType
{
    // Mine units
    public const string Mining = "MINING";

    // Shared units
    public const string Storage = "STORAGE";
    public const string B2BSales = "B2B_SALES";
    public const string Purchase = "PURCHASE";

    // Factory units
    public const string Manufacturing = "MANUFACTURING";
    public const string Branding = "BRANDING";

    // Sales shop units
    public const string Marketing = "MARKETING";
    public const string PublicSales = "PUBLIC_SALES";

    // R&D units
    public const string ProductQuality = "PRODUCT_QUALITY";
    public const string BrandQuality = "BRAND_QUALITY";

    // Power plant units
    /// <summary>Boosts the plant's rated output by PowerGenerationUnitBoostMwPerLevel per level.</summary>
    public const string PowerGeneration = "POWER_GENERATION";

    /// <summary>Provides a smoothing buffer that partially offsets grid shortage penalties.</summary>
    public const string BatteryStorage = "BATTERY_STORAGE";

    /// <summary>
    /// Purchases coal or gas fuel for fuel-based plants (COAL/GAS).
    /// Each level adds FuelPurchaseBoostMwPerLevel of additional output capacity.
    /// The Budget field controls maximum fuel spend per tick.
    /// </summary>
    public const string FuelPurchase = "FUEL_PURCHASE";

    /// <summary>
    /// Wind turbine unit — produces wind-force energy scaled by current weather.
    /// Adds WindTurbineBoostMwPerLevel × (windPercent/100) MW per level.
    /// Works in any plant but is most efficient in WIND-type plants.
    /// </summary>
    public const string WindTurbine = "WIND_TURBINE";

    /// <summary>
    /// Water turbine unit — produces steady hydro energy independent of weather.
    /// Adds WaterTurbineBoostMwPerLevel MW per level. Expensive but reliable.
    /// </summary>
    public const string WaterTurbine = "WATER_TURBINE";

    /// <summary>
    /// Energy storage unit — stores mechanical energy (wind/water force) to smooth
    /// variable output. Adds EnergyStorageSmoothingMwPerLevel MW of smoothing per level.
    /// </summary>
    public const string EnergyStorage = "ENERGY_STORAGE";

    /// <summary>
    /// Energy producing unit — the main electricity converter. Consumes fuel or
    /// mechanical force and converts it to grid electricity.
    /// Adds EnergyProducingBoostMwPerLevel MW per level.
    /// </summary>
    public const string EnergyProducing = "ENERGY_PRODUCING";
}
