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
            INSERT dbo.Organizations (Name, Abbreviation, QualityContactName, QualityContactEmail, QualityContactPhone, ContractStart, ContractEnd)
            OUTPUT INSERTED.OrganizationId
            VALUES (@Name, @Abbreviation, @QualityContactName, @QualityContactEmail, @QualityContactPhone, @ContractStart, @ContractEnd)", r);
        return Created($"api/organizations/{id}", new { organizationId = id });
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
}
