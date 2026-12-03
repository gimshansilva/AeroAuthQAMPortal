using System.Data;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/reports"), Authorize(Policy = "AdminQA")]
public class ReportsController(IDbConnectionFactory db) : ControllerBase
{
    /// <summary>
    /// Generates the certifying staff register with a unique QA/RPT number and the filter that was applied.
    /// It is a POST because every call consumes a number.
    /// </summary>
    [HttpPost("certifying-staff-register")]
    public async Task<IActionResult> Register([FromQuery] int? organizationId)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var year = DateTime.UtcNow.Year;

        var cp = new DynamicParameters();
        cp.Add("@OrganizationId", null, DbType.Int32);          // global counter
        cp.Add("@CounterKey", "QARPT");
        cp.Add("@CounterYear", year);
        cp.Add("@NextValue", dbType: DbType.Int32, direction: ParameterDirection.Output);
        await c.ExecuteAsync("dbo.usp_GetNextCounter", cp, tx, commandType: CommandType.StoredProcedure);

        var staff = (await c.QueryAsync<StaffListItem>(Sql.StaffSelect + @"
            WHERE s.ReviewStatus = 'Approved' AND s.IsActive = 1 AND s.IsFrozen = 0
              AND (@organizationId IS NULL OR s.OrganizationId = @organizationId)
            ORDER BY o.Name, s.FullName", new { organizationId }, tx)).ToList();

        var scope = staff.Count == 0 ? new List<ScopeRow>() : (await c.QueryAsync<ScopeRow>(@"
            SELECT sc.StaffId, t.Name AS AircraftType, sc.ScopeBasis, sc.Category, sc.Level, sc.Location, sc.EffectiveFrom, sc.EffectiveTo
            FROM dbo.StaffScope sc JOIN dbo.AircraftTypes t ON t.AircraftTypeId = sc.AircraftTypeId
            WHERE sc.StaffId IN @ids AND sc.EffectiveFrom <= CAST(SYSUTCDATETIME() AS date)
              AND (sc.EffectiveTo IS NULL OR sc.EffectiveTo >= CAST(SYSUTCDATETIME() AS date))
            ORDER BY t.Name, sc.Category", new { ids = staff.Select(s => s.StaffId).ToArray() }, tx)).ToList();

        tx.Commit();
        var byStaff = scope.ToLookup(s => s.StaffId);
        return Ok(new
        {
            reference = $"QA/RPT/{year}/{cp.Get<int>("@NextValue"):D4}",
            generatedAtUtc = DateTime.UtcNow,
            filter = new { organizationId, basis = "Approved, active and not frozen; scope in effect today" },
            staff = staff.Select(s => new { s, scope = byStaff[s.StaffId] })
        });
    }
}
