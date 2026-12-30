using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>
/// Ends the open contracts shipping from sales units that are going away, with the unit or its building. No fee or penalty:
/// a seller may cancel a contract at no charge anyway. The buyer is told.
/// </summary>
public static class SupplyContractRetirement
{
    public static async Task CancelOpenAsync(AppDbContext db, IReadOnlyCollection<Guid> sellerUnitIds, long currentTick)
    {
        var open = await db.SupplyContracts
            .Where(contract => sellerUnitIds.Contains(contract.SellerBuildingUnitId)
                && (contract.Status == SupplyContractStatus.Pending || contract.Status == SupplyContractStatus.Active))
            .ToListAsync();
        // The query reads what is saved; a tick may already have completed or ended one of these.
        open = open.Where(contract => contract.Status is SupplyContractStatus.Pending or SupplyContractStatus.Active).ToList();
        var companyIds = open.SelectMany(contract => new[] { contract.SellerCompanyId, contract.BuyerCompanyId }).Distinct().ToList();
        var companies = await db.Companies.Where(company => companyIds.Contains(company.Id)).ToDictionaryAsync(company => company.Id);
        foreach (var contract in open)
        {
            if (companies.TryGetValue(contract.SellerCompanyId, out var seller)
                && companies.TryGetValue(contract.BuyerCompanyId, out var buyer) && seller.PlayerId != buyer.PlayerId)
            {
                PlayerNotificationService.Add(
                    db,
                    buyer.PlayerId,
                    PlayerNotificationType.SupplyContractEnded,
                    new NotificationText(
                        "supplyUnitGone",
                        "Supply contract ended",
                        $"{seller.Name} no longer has the sales unit behind its supply contract with {buyer.Name}, so the contract was cancelled.",
                        new { seller = seller.Name, buyer = buyer.Name }),
                    currentTick,
                    buyer.Id,
                    severity: PlayerNotificationSeverity.Warning,
                    relatedEntityType: "SUPPLY_CONTRACT",
                    relatedEntityId: contract.Id);
            }

            contract.Status = SupplyContractStatus.Cancelled;
            contract.CancelledAtTick = currentTick;
            contract.CancelledAtUtc = DateTime.UtcNow;
        }
    }
}
