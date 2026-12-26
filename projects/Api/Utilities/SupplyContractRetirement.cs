using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>
/// Ends the open contracts shipping from sales units that are going away, with the unit or its building. No fee or penalty:
/// a seller may cancel a contract at no charge anyway.
/// </summary>
public static class SupplyContractRetirement
{
    public static async Task CancelOpenAsync(AppDbContext db, IReadOnlyCollection<Guid> sellerUnitIds, long currentTick)
    {
        var open = await db.SupplyContracts
            .Where(contract => sellerUnitIds.Contains(contract.SellerBuildingUnitId)
                && (contract.Status == SupplyContractStatus.Pending || contract.Status == SupplyContractStatus.Active))
            .ToListAsync();
        foreach (var contract in open)
        {
            contract.Status = SupplyContractStatus.Cancelled;
            contract.CancelledAtTick = currentTick;
            contract.CancelledAtUtc = DateTime.UtcNow;
        }
    }
}
