using AeroAuth.Api.Data;
using Dapper;

namespace AeroAuth.Api.Services;

public sealed class NotificationHelper(IDbConnectionFactory db, INotifier notifier, ILogger<NotificationHelper> log)
{
    public async Task NotifyUsersAsync(
        IEnumerable<int> userIds,
        string notificationType,
        string title,
        string message,
        string? entityType = null,
        string? entityId = null,
        string? dedupeKeyPrefix = null,
        bool sendEmail = false,
        CancellationToken ct = default)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0) return;

        using var c = db.Create();
        foreach (var userId in ids)
        {
            var dedupeKey = dedupeKeyPrefix is null ? null : $"{dedupeKeyPrefix}:{userId}";
            if (dedupeKey is not null)
            {
                var exists = await c.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM dbo.Notifications WHERE RecipientUserId = @userId AND DedupeKey = @dedupeKey",
                    new { userId, dedupeKey });
                if (exists > 0) continue;
            }

            try
            {
                await c.ExecuteAsync(@"
                    INSERT dbo.Notifications
                        (RecipientUserId, NotificationType, Title, Message, EntityType, EntityId, DedupeKey)
                    VALUES (@userId, @notificationType, @title, @message, @entityType, @entityId, @dedupeKey)",
                    new
                    {
                        userId,
                        notificationType = Truncate(notificationType, 40),
                        title = Truncate(title, 200),
                        message = Truncate(message, 1000),
                        entityType = entityType is null ? null : Truncate(entityType, 60),
                        entityId = entityId is null ? null : Truncate(entityId, 50),
                        dedupeKey = dedupeKey is null ? null : Truncate(dedupeKey, 100)
                    });

                if (sendEmail)
                {
                    var email = await c.QuerySingleOrDefaultAsync<string>(
                        "SELECT IdentityName FROM dbo.Users WHERE UserId = @userId AND IsActive = 1", new { userId });
                    if (!string.IsNullOrWhiteSpace(email))
                        await notifier.SendAsync(email, title, message, ct);
                }
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Could not insert notification {Type} for user {UserId}", notificationType, userId);
            }
        }
    }

    public async Task NotifyOrganizationAmosAsync(
        int organizationId,
        string notificationType,
        string title,
        string message,
        string? entityType = null,
        string? entityId = null,
        string? dedupeKeyPrefix = null,
        bool sendEmail = true,
        CancellationToken ct = default)
    {
        using var c = db.Create();
        var userIds = await c.QueryAsync<int>(@"
            SELECT UserId FROM dbo.Users
            WHERE Role = 'ExternalAMO' AND OrganizationId = @organizationId AND IsActive = 1",
            new { organizationId });
        await NotifyUsersAsync(userIds, notificationType, title, message, entityType, entityId, dedupeKeyPrefix, sendEmail, ct);
    }

    public async Task NotifyInternalQaAsync(
        string notificationType,
        string title,
        string message,
        string? entityType = null,
        string? entityId = null,
        string? dedupeKeyPrefix = null,
        bool sendEmail = false,
        CancellationToken ct = default)
    {
        using var c = db.Create();
        var userIds = await c.QueryAsync<int>(@"
            SELECT UserId FROM dbo.Users
            WHERE Role IN ('AdminQA', 'InternalQA') AND IsActive = 1");
        await NotifyUsersAsync(userIds, notificationType, title, message, entityType, entityId, dedupeKeyPrefix, sendEmail, ct);
    }

    public async Task NotifyMaterialUploadedAsync(
        int materialId,
        string title,
        string moduleType,
        string edition,
        int? organizationId,
        int? stationId,
        CancellationToken ct = default)
    {
        using var c = db.Create();
        IEnumerable<int> recipientUserIds;
        if (moduleType is "Procedures" or "Refresher")
        {
            recipientUserIds = await c.QueryAsync<int>(
                "SELECT UserId FROM dbo.Users WHERE Role = 'ExternalAMO' AND IsActive = 1");
        }
        else
        {
            recipientUserIds = await c.QueryAsync<int>(@"
                SELECT DISTINCT u.UserId
                FROM dbo.Users u
                WHERE u.Role = 'ExternalAMO' AND u.IsActive = 1
                  AND (
                    (@OrgId IS NOT NULL AND u.OrganizationId = @OrgId)
                    OR (@OrgId IS NULL AND @StationId IS NOT NULL AND EXISTS (
                        SELECT 1 FROM dbo.Staff s
                        WHERE s.OrganizationId = u.OrganizationId AND s.StationId = @StationId))
                  )",
                new { OrgId = organizationId, StationId = stationId });
        }

        await NotifyUsersAsync(
            recipientUserIds,
            "TrainingMaterialUploaded",
            $"New {moduleType} material: {title}",
            $"A new {moduleType} training material \"{title}\" (Edition {edition}) has been uploaded and is available in your Training Materials library.",
            "TrainingMaterial",
            materialId.ToString(),
            $"material:{materialId}",
            sendEmail: true,
            ct: ct);
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
