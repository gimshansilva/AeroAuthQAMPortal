using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/notifications"), Authorize]
public class NotificationsController(IDbConnectionFactory db, ICurrentUser me) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool unreadOnly = false, [FromQuery] string? type = null, [FromQuery] int take = 50)
    {
        using var c = db.Create();
        var rows = await c.QueryAsync(@"
            SELECT TOP (@take) NotificationId, NotificationType, Title, Message,
                   EntityType, EntityId, IsRead, ReadAt, CreatedAt
            FROM dbo.Notifications
            WHERE RecipientUserId = @UserId
              AND (@UnreadOnly = 0 OR IsRead = 0)
              AND (@Type IS NULL OR NotificationType = @Type)
            ORDER BY IsRead ASC, CreatedAt DESC, NotificationId DESC",
            new { me.UserId, UnreadOnly = unreadOnly ? 1 : 0, Type = type, take = Math.Clamp(take, 1, 200) });
        return Ok(rows);
    }

    [HttpGet("unread-count")]
    public async Task<IActionResult> UnreadCount()
    {
        using var c = db.Create();
        var count = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.Notifications WHERE RecipientUserId = @UserId AND IsRead = 0",
            new { me.UserId });
        return Ok(new { unreadCount = count });
    }

    [HttpPost("{id:long}/read")]
    public async Task<IActionResult> MarkRead(long id)
    {
        using var c = db.Create();
        var n = await c.ExecuteAsync(@"
            UPDATE dbo.Notifications
            SET IsRead = 1, ReadAt = SYSUTCDATETIME()
            WHERE NotificationId = @id AND RecipientUserId = @UserId AND IsRead = 0",
            new { id, me.UserId });
        return Ok(new { marked = n > 0 });
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead()
    {
        using var c = db.Create();
        var n = await c.ExecuteAsync(@"
            UPDATE dbo.Notifications
            SET IsRead = 1, ReadAt = SYSUTCDATETIME()
            WHERE RecipientUserId = @UserId AND IsRead = 0",
            new { me.UserId });
        return Ok(new { markedCount = n });
    }
}
