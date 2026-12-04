using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Authorize]
public class OrganizationsController(IDbConnectionFactory db, ICurrentUser me) : ControllerBase
{
    [HttpGet("api/organizations")]
    public async Task<IActionResult> List()
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(@"
            SELECT OrganizationId, Name, Abbreviation, QualityContactName, QualityContactEmail, QualityContactPhone,
                   ContractStart, ContractEnd, IsActive
            FROM dbo.Organizations WHERE (@OrgId IS NULL OR OrganizationId = @OrgId) ORDER BY Name",
            new { OrgId = me.ScopeOrganization(null) }));
    }

    [HttpPost("api/organizations"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Create(CreateOrganizationRequest r)
    {
        using var c = db.Create();
        var id = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.Organizations
              (Name, Abbreviation, QualityContactName, QualityContactEmail, QualityContactPhone, ContractStart, ContractEnd,
               Address, ContractDocumentPath, PrimaryQMAdLogin)
            OUTPUT INSERTED.OrganizationId
            VALUES (@Name, @Abbreviation, @QualityContactName, @QualityContactEmail, @QualityContactPhone, @ContractStart, @ContractEnd,
                    @Address, @ContractDocumentPath, @PrimaryQMAdLogin)", r);
        return Created($"api/organizations/{id}", new { organizationId = id });
    }

    [HttpGet("api/organizations/{id:int}")]
    public async Task<IActionResult> GetOrganization(int id)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var row = await c.QuerySingleOrDefaultAsync(@"
            SELECT OrganizationId, Name, Abbreviation, Address, QualityContactName, QualityContactEmail, QualityContactPhone,
                   PrimaryQMAdLogin, ContractStart, ContractEnd, ContractDocumentPath, IsActive
            FROM dbo.Organizations
            WHERE OrganizationId=@id AND (@OrgId IS NULL OR OrganizationId=@OrgId)",
            new { id, OrgId = org });
        if (row is null) return NotFound();
        return Ok(row);
    }

    [HttpPatch("api/organizations/{id:int}"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> UpdateOrganization(int id, UpdateOrganizationRequest r)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var before = await c.QuerySingleOrDefaultAsync<dynamic>(
            "SELECT * FROM dbo.Organizations WHERE OrganizationId=@id", new { id }, tx);
        if (before is null) return NotFound();

        await c.ExecuteAsync(@"
            UPDATE dbo.Organizations SET
              Name=ISNULL(@Name,Name), Abbreviation=ISNULL(@Abbreviation,Abbreviation),
              Address=@Address, QualityContactName=@QualityContactName, QualityContactEmail=@QualityContactEmail,
              QualityContactPhone=@QualityContactPhone, PrimaryQMAdLogin=@PrimaryQMAdLogin,
              ContractStart=@ContractStart, ContractEnd=@ContractEnd, ContractDocumentPath=@ContractDocumentPath,
              IsActive=ISNULL(@IsActive,IsActive), UpdatedAt=SYSUTCDATETIME()
            WHERE OrganizationId=@id",
            new { id, r.Name, r.Abbreviation, r.Address, r.QualityContactName, r.QualityContactEmail,
                  r.QualityContactPhone, r.PrimaryQMAdLogin, r.ContractStart, r.ContractEnd,
                  r.ContractDocumentPath, r.IsActive }, tx);

        if (r.IsActive == false)
            await c.ExecuteAsync("UPDATE dbo.Staff SET IsActive=0, UpdatedAt=SYSUTCDATETIME() WHERE OrganizationId=@id",
                new { id }, tx);
        tx.Commit();
        return NoContent();
    }

    [HttpGet("api/stations")]
    public async Task<IActionResult> Stations([FromQuery] int? organizationId)
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(@"
            SELECT StationId, OrganizationId, StationCode, City, IsActive FROM dbo.Stations
            WHERE (@OrgId IS NULL OR OrganizationId = @OrgId) ORDER BY StationCode",
            new { OrgId = me.ScopeOrganization(organizationId) }));
    }

    [HttpPost("api/stations"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> CreateStation(CreateStationRequest r)
    {
        using var c = db.Create();
        var id = await c.ExecuteScalarAsync<int>(
            "INSERT dbo.Stations (OrganizationId, StationCode, City) OUTPUT INSERTED.StationId VALUES (@OrganizationId, @StationCode, @City)", r);
        return Created($"api/stations/{id}", new { stationId = id });
    }

    [HttpPatch("api/stations/{id:int}"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> UpdateStation(int id, UpdateStationRequest r)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var station = await c.QuerySingleOrDefaultAsync(
            "SELECT StationId, OrganizationId, StationCode, City, IsActive FROM dbo.Stations WHERE StationId=@id",
            new { id }, tx);
        if (station is null) return NotFound();
        if (r.IsActive.HasValue)
        {
            await c.ExecuteAsync(@"INSERT dbo.StationStatusLog
              (StationId, IsActive, Reason, PerformedByUserId)
              VALUES (@id, @IsActive, @Reason, @UserId)",
                new { id, r.IsActive, Reason = r.Reason ?? "Status updated by QA Admin", UserId = me.UserId }, tx);
        }
        await c.ExecuteAsync(@"
            UPDATE dbo.Stations SET
              StationCode=ISNULL(@StationCode,StationCode),
              City=ISNULL(@City,City),
              IsActive=ISNULL(@IsActive,IsActive)
            WHERE StationId=@id",
            new { id, r.StationCode, r.City, r.IsActive }, tx);
        tx.Commit();
        return NoContent();
    }
}
