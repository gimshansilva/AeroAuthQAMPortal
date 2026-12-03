using AeroAuth.Api.Data;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/audit"), Authorize(Policy = "Internal")]
public class AuditController(IDbConnectionFactory db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? staffId, [FromQuery] int take = 100)
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(@"
            SELECT TOP (@take) l.ActionId, l.ActionAt, u.DisplayName AS PerformedBy, l.ActionType,
                   s.FullName AS StaffName, fr.Reason AS FreezeReason, l.OldValue, l.NewValue, l.Notes
            FROM dbo.AdminActionsLog l
            JOIN dbo.Users u ON u.UserId = l.UserId
            LEFT JOIN dbo.Staff s ON s.StaffId = l.StaffId
            LEFT JOIN dbo.FreezeReasons fr ON fr.FreezeReasonId = l.FreezeReasonId
            WHERE (@staffId IS NULL OR l.StaffId = @staffId)
            ORDER BY l.ActionAt DESC, l.ActionId DESC",
            new { take = Math.Clamp(take, 1, 500), staffId }));
    }
}
