using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using AeroAuth.Api.Auth;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/training-materials"), Authorize]
public class TrainingMaterialsController(IDbConnectionFactory db, ICurrentUser me) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool includeInactive = false)
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(@"
            SELECT MaterialId, Title, ModuleType, Edition, FilePath, IsCurrent,
                   EffectiveDate, IsSupplementary, SupplementsModuleType, OrganizationId, StationId, IsActive
            FROM dbo.TrainingMaterials
            WHERE (@IncludeAll = 1 OR (IsCurrent = 1 AND IsActive = 1))
              AND (
                @IsAdmin = 1
                OR ModuleType IN ('Procedures','Refresher')
                OR (@OrgId IS NOT NULL AND ModuleType='Adhoc'
                    AND (OrganizationId IS NULL OR OrganizationId=@OrgId)
                    AND (StationId IS NULL OR EXISTS (
                        SELECT 1 FROM dbo.Staff s
                        WHERE s.OrganizationId=@OrgId AND s.StationId=StationId)))
              )
            ORDER BY Title, CreatedAt DESC, MaterialId DESC",
            new {
                IncludeAll = includeInactive && User.IsInRole("AdminQA") ? 1 : 0,
                IsAdmin = User.IsInRole("AdminQA") ? 1 : 0,
                OrgId = me.ScopeOrganization(null)
            }));
    }

    [HttpPost, Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Create(TrainingMaterialCreateRequest request)
    {
        if (request.ModuleType is not ("Procedures" or "Refresher" or "Adhoc"))
            return BadRequest(new { error = "ModuleType must be Procedures, Refresher or Adhoc." });

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        await c.ExecuteAsync("UPDATE dbo.TrainingMaterials SET IsCurrent = 0 WHERE Title = @Title AND IsCurrent = 1", request, tx);
        var id = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.TrainingMaterials (Title, ModuleType, Edition, FilePath)
            OUTPUT INSERTED.MaterialId
            VALUES (@Title, @ModuleType, @Edition, @FilePath)", request, tx);
        tx.Commit();
        return Created($"api/training-materials/{id}", new { materialId = id });
    }

    [HttpPatch("{id:int}/current"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> SetCurrent(int id)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var title = await c.QuerySingleOrDefaultAsync<string>(
            "SELECT Title FROM dbo.TrainingMaterials WHERE MaterialId = @id", new { id }, tx);
        if (title is null) return NotFound();

        await c.ExecuteAsync("UPDATE dbo.TrainingMaterials SET IsCurrent = 0 WHERE Title = @title AND IsCurrent = 1", new { title }, tx);
        await c.ExecuteAsync("UPDATE dbo.TrainingMaterials SET IsCurrent = 1 WHERE MaterialId = @id", new { id }, tx);
        tx.Commit();
        return NoContent();
    }
}