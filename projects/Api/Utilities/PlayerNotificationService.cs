using System.Text.Json;
using Api.Data;
using Api.Data.Entities;

namespace Api.Utilities;

public static class PlayerNotificationService
{
    public static void Add(
        AppDbContext db,
        Guid playerId,
        string type,
        NotificationText text,
        long currentTick,
        Guid? companyId = null,
        Guid? buildingId = null,
        Guid? buildingUnitId = null,
        Guid? bankAccountId = null,
        Guid? loanId = null,
        string severity = PlayerNotificationSeverity.Info,
        string? relatedEntityType = null,
        Guid? relatedEntityId = null,
        DateTime? expiresAtUtc = null)
    {
        db.PlayerNotifications.Add(new PlayerNotification
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            Type = type,
            Title = text.Title,
            Message = text.Message,
            Severity = severity,
            TitleKey = $"serverNotifications.{text.Key}.title",
            BodyKey = $"serverNotifications.{text.Key}.body",
            BodyParamsJson = JsonSerializer.Serialize(text.Args ?? new { }),
            IsRead = false,
            CreatedAtTick = currentTick,
            CreatedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = expiresAtUtc,
            CompanyId = companyId,
            BuildingId = buildingId,
            BuildingUnitId = buildingUnitId,
            BankAccountId = bankAccountId,
            LoanId = loanId,
            RelatedEntityType = relatedEntityType,
            RelatedEntityId = relatedEntityId,
        });
    }

    public static bool HasUnreadDuplicate(
        AppDbContext db,
        Guid playerId,
        string type,
        Guid? relatedEntityId = null,
        Guid? companyId = null,
        Guid? buildingId = null,
        Guid? loanId = null)
    {
        return db.PlayerNotifications.Any(notification =>
            notification.PlayerId == playerId
            && notification.Type == type
            && !notification.IsRead
            && notification.RelatedEntityId == relatedEntityId
            && notification.CompanyId == companyId
            && notification.BuildingId == buildingId
            && notification.LoanId == loanId
            && (!notification.ExpiresAtUtc.HasValue || notification.ExpiresAtUtc > DateTime.UtcNow));
    }
}
