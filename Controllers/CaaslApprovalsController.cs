using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/caasl-approvals"), Authorize]
public class CaaslApprovalsController(IDbConnectionFactory db, ICurrentUser me) : ControllerBase
{
    private const string Select = @"
        SELECT a.ApprovalId, a.OrganizationId, o.Abbreviation AS OrganizationAbbreviation, a.ReferenceNumber, a.ValidTo, a.Status,
               DATEDIFF(day, CAST(SYSUTCDATETIME() AS date), a.ValidTo) AS DaysRemaining
        FROM dbo.CaaslApprovals a JOIN dbo.Organizations o ON o.OrganizationId = a.OrganizationId
        WHERE (@OrgId IS NULL OR a.OrganizationId = @OrgId)";

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? organizationId)
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(Select + " ORDER BY a.ValidTo", new { OrgId = me.ScopeOrganization(organizationId) }));
    }

    [HttpGet("expiring")]
    public async Task<IActionResult> Expiring([FromQuery] int days = 90)
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(Select + " AND a.Status = 'Active' AND DATEDIFF(day, CAST(SYSUTCDATETIME() AS date), a.ValidTo) <= @days ORDER BY a.ValidTo",
            new { OrgId = me.ScopeOrganization(null), days }));
    }

    [HttpPost, Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Create(CreateApprovalRequest r)
    {
        using var c = db.Create();
        var id = await c.ExecuteScalarAsync<int>(@"INSERT dbo.CaaslApprovals (OrganizationId, ReferenceNumber, ValidTo)
            OUTPUT INSERTED.ApprovalId VALUES (@OrganizationId, @ReferenceNumber, @ValidTo)", r);
        return Created($"api/caasl-approvals/{id}", new { approvalId = id });
    }

    [HttpPost("{id:int}/discontinue"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Discontinue(int id)
    {
        using var c = db.Create();
        var n = await c.ExecuteAsync("UPDATE dbo.CaaslApprovals SET Status = 'Discontinued', UpdatedAt = SYSUTCDATETIME() WHERE ApprovalId = @id", new { id });
        return n == 0 ? NotFound() : NoContent();
    }

    [HttpGet("{id:int}/remarks")]
    public async Task<IActionResult> Remarks(int id)
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(@"
            SELECT r.RemarkId, r.CreatedAt, u.DisplayName AS [User], r.Remark
            FROM dbo.RemarksLog r JOIN dbo.CaaslApprovals a ON a.ApprovalId = r.ApprovalId
            JOIN dbo.Users u ON u.UserId = r.UserId
            WHERE r.ApprovalId = @id AND (@OrgId IS NULL OR a.OrganizationId = @OrgId) ORDER BY r.CreatedAt",
            new { id, OrgId = me.ScopeOrganization(null) }));
    }

    [HttpPost("{id:int}/remarks"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> AddRemark(int id, RemarkRequest r)
    {
        using var c = db.Create();
        await c.ExecuteAsync("INSERT dbo.RemarksLog (ApprovalId, UserId, Remark) VALUES (@id, @UserId, @Remark)",
            new { id, UserId = me.UserId, r.Remark });
        return NoContent();
    }
}
