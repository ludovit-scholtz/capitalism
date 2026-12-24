namespace Api.Types;

/// <summary>What happened to the caller's companies between a remembered tick and now (#602). Money is in USD.</summary>
public sealed class AwaySummaryResult
{
    /// <summary>The start of the window actually used (the requested tick, clamped to the retained history).</summary>
    public long SinceTick { get; set; }

    public long CurrentTick { get; set; }
    public long TicksAway { get; set; }
    public decimal RevenueUsd { get; set; }

    /// <summary>Running costs as a negative number (labor, energy, purchasing, tax, interest).</summary>
    public decimal CostsUsd { get; set; }

    public decimal NetUsd { get; set; }
    public int LoanPaymentsCount { get; set; }

    /// <summary>The caller's shops that sold something in the window and now have a sales unit with no stock.</summary>
    public List<AwayEmptyShop> EmptyShops { get; set; } = [];
}

/// <summary>A shop that ran out of stock while the player was away.</summary>
public sealed class AwayEmptyShop
{
    public Guid BuildingId { get; set; }
    public string BuildingName { get; set; } = string.Empty;
}
