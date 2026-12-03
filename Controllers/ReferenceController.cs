using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

/// <summary>Reference lists managed by Admin QA. Values are deactivated, never deleted, so history stays valid.</summary>
[ApiController, Route("api/reference/{list}"), Authorize]
public class ReferenceController(IDbConnectionFactory db) : ControllerBase
{
    // Table and column names come from this fixed map only, never from the request.
    private static readonly Dictionary<string, (string Table, string Id, string Name)> Lists = new()
    {
        ["aircraft-types"] = ("AircraftTypes", "AircraftTypeId", "Name"),
        ["issuing-naas"] = ("IssuingNaas", "NaaId", "Code"),
        ["freeze-reasons"] = ("FreezeReasons", "FreezeReasonId", "Reason")
    };

    [HttpGet]
    public async Task<IActionResult> Get(string list, [FromQuery] bool includeInactive = false)
    {
        if (!Lists.TryGetValue(list, out var l)) return NotFound();
        using var c = db.Create();
        if (list == "issuing-naas")
            return Ok(await c.QueryAsync(@"SELECT NaaId AS Id, Code AS Name, IssuingNaas.Name AS Description, IsActive
                FROM dbo.IssuingNaas WHERE (@all = 1 OR IsActive = 1) ORDER BY Code",
                new { all = includeInactive && User.IsInRole("AdminQA") ? 1 : 0 }));
        return Ok(await c.QueryAsync($@"SELECT {l.Id} AS Id, {l.Name} AS Name, IsActive FROM dbo.{l.Table}
            WHERE (@all = 1 OR IsActive = 1) ORDER BY {l.Name}", new { all = includeInactive && User.IsInRole("AdminQA") ? 1 : 0 }));
    }

    [HttpPost, Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Create(string list, ReferenceCreateRequest r)
    {
        if (!Lists.TryGetValue(list, out var l)) return NotFound();
        using var c = db.Create();
        int id;
        if (list == "issuing-naas")
        {
            if (string.IsNullOrWhiteSpace(r.Description)) return BadRequest(new { error = "Description (the authority name) is required." });
            id = await c.ExecuteScalarAsync<int>("INSERT dbo.IssuingNaas (Code, Name) OUTPUT INSERTED.NaaId VALUES (@Value, @Description)", r);
        }
        else
        {
            id = await c.ExecuteScalarAsync<int>($"INSERT dbo.{l.Table} ({l.Name}) OUTPUT INSERTED.{l.Id} VALUES (@Value)", r);
        }
        return Created($"api/reference/{list}/{id}", new { id });
    }

    [HttpPatch("{id:int}/active"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> SetActive(string list, int id, ActiveRequest r)
    {
        if (!Lists.TryGetValue(list, out var l)) return NotFound();
        using var c = db.Create();
        var n = await c.ExecuteAsync($"UPDATE dbo.{l.Table} SET IsActive = @IsActive WHERE {l.Id} = @id", new { r.IsActive, id });
        return n == 0 ? NotFound() : NoContent();
    }
}
