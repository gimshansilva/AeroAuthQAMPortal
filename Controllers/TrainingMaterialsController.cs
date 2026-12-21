using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using AeroAuth.Api.Services;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/training-materials"), Authorize]
public class TrainingMaterialsController(
    IDbConnectionFactory db,
    ICurrentUser me,
    IWebHostEnvironment env,
    NotificationHelper notifications) : ControllerBase
{
    private const string ScopePredicate = @"
        (
            @IsInternal = 1
            OR tm.ModuleType IN ('Procedures', 'Refresher')
            OR (@OrgId IS NOT NULL AND tm.ModuleType = 'Adhoc'
                AND (
                    tm.OrganizationId = @OrgId
                    OR (tm.OrganizationId IS NULL AND tm.StationId IS NOT NULL AND EXISTS (
                        SELECT 1 FROM dbo.Staff s
                        WHERE s.OrganizationId = @OrgId AND s.StationId = tm.StationId
                    ))
                )
            )
        )";

    /// <summary>
    /// GA-017 & GA-019: Global Procedures & Refresher materials are visible to relevant AMOs.
    /// Adhoc materials are strictly scoped to matching OrganizationId or StationId (fixing the s.StationId = StationId bug).
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool includeInactive = false, [FromQuery] int? stationId = null)
    {
        using var c = db.Create();
        var isInternal = User.IsInRole("AdminQA") || User.IsInRole("InternalQA");
        var rows = await c.QueryAsync($@"
            SELECT tm.MaterialId, tm.Title, tm.ModuleType, tm.Edition, tm.FilePath, tm.IsCurrent,
                   tm.EffectiveDate, tm.IsSupplementary, tm.SupplementsModuleType,
                   tm.OrganizationId, o.Abbreviation AS OrganizationAbbreviation,
                   tm.StationId, st.StationCode,
                   tm.IsActive, tm.CreatedAt
            FROM dbo.TrainingMaterials tm
            LEFT JOIN dbo.Organizations o ON o.OrganizationId = tm.OrganizationId
            LEFT JOIN dbo.Stations st ON st.StationId = tm.StationId
            WHERE (@IncludeAll = 1 OR (tm.IsCurrent = 1 AND tm.IsActive = 1))
              AND (@FilterStationId IS NULL OR tm.StationId IS NULL OR tm.StationId = @FilterStationId)
              AND {ScopePredicate}
            ORDER BY tm.ModuleType, tm.IsSupplementary, tm.Title, tm.CreatedAt DESC, tm.MaterialId DESC",
            new
            {
                IncludeAll = includeInactive && User.IsInRole("AdminQA") ? 1 : 0,
                IsInternal = isInternal ? 1 : 0,
                OrgId = me.ScopeOrganization(null),
                FilterStationId = stationId
            });
        return Ok(rows);
    }

    /// <summary>GA-017 & GA-019: Authorized read-only preview/open/download endpoint obeying the same scope rules.</summary>
    [HttpGet("{id:int}/file")]
    public async Task<IActionResult> GetFile(int id, [FromQuery] bool download = false)
    {
        using var c = db.Create();
        var isInternal = User.IsInRole("AdminQA") || User.IsInRole("InternalQA");
        var material = await c.QuerySingleOrDefaultAsync<dynamic>($@"
            SELECT tm.MaterialId, tm.Title, tm.Edition, tm.ModuleType, tm.FilePath
            FROM dbo.TrainingMaterials tm
            WHERE tm.MaterialId = @id
              AND (@IsInternal = 1 OR tm.IsActive = 1)
              AND {ScopePredicate}",
            new { id, IsInternal = isInternal ? 1 : 0, OrgId = me.ScopeOrganization(null) });
        if (material is null) return NotFound();

        var filePath = (string)material.FilePath;
        var wwwroot = Path.GetFullPath(Path.Combine(env.ContentRootPath, "wwwroot"));
        var resolved = Path.GetFullPath(Path.Combine(wwwroot, filePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));

        if (resolved.StartsWith(wwwroot, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(resolved))
        {
            var ext = Path.GetExtension(resolved).ToLowerInvariant();
            var contentType = ext switch
            {
                ".pdf" => "application/pdf",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                ".txt" => "text/plain",
                ".csv" => "text/csv",
                ".doc" => "application/msword",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".xls" => "application/vnd.ms-excel",
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".ppt" => "application/vnd.ms-powerpoint",
                ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                ".zip" => "application/zip",
                _ => "application/octet-stream"
            };
            var fileName = Path.GetFileName(resolved);
            var bytes = await System.IO.File.ReadAllBytesAsync(resolved);
            Response.Headers.ContentDisposition = download
                ? $"attachment; filename=\"{fileName}\""
                : $"inline; filename=\"{fileName}\"";
            return File(bytes, contentType);
        }

        // Fallback: generate a clean controlled info PDF so preview/download works cleanly even for seeded stub paths
        var fallbackPdf = PdfDocumentService.BuildFormattedPdf(
            (string)material.Title,
            "SriLankan Airlines — Training Material Library",
            $"MAT-{material.MaterialId}",
            new[]
            {
                $"Title: {material.Title}",
                $"Module Type: {material.ModuleType}",
                $"Edition: {material.Edition}",
                $"Reference Path: {filePath}",
                "---",
                "NOTE: This material record points to a reference path with no uploaded binary attached yet.",
                "Upload the document file via Training Materials (Admin QA) to preview its original file contents."
            });
        var safeTitle = $"{material.Title}_{material.Edition}".Replace(" ", "_").Replace("/", "_");
        Response.Headers.ContentDisposition = download
            ? $"attachment; filename=\"{safeTitle}.pdf\""
            : $"inline; filename=\"{safeTitle}.pdf\"";
        return File(fallbackPdf, "application/pdf");
    }

    [HttpPost, Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Create(TrainingMaterialCreateRequest request)
    {
        if (request.ModuleType is not ("Procedures" or "Refresher" or "Adhoc"))
            return BadRequest(new { error = "ModuleType must be Procedures, Refresher or Adhoc." });
        if (request.ModuleType == "Adhoc" && request.OrganizationId is null && request.StationId is null)
            return BadRequest(new { error = "Adhoc materials require an Organization or Station scope." });
        if (request.IsSupplementary && string.IsNullOrWhiteSpace(request.SupplementsModuleType))
            request.SupplementsModuleType = request.ModuleType;

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        await c.ExecuteAsync("UPDATE dbo.TrainingMaterials SET IsCurrent = 0 WHERE Title = @Title AND IsCurrent = 1", request, tx);
        var id = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.TrainingMaterials
                (Title, ModuleType, Edition, FilePath, EffectiveDate, IsSupplementary,
                 SupplementsModuleType, OrganizationId, StationId, IsActive, UploadedByUserId)
            OUTPUT INSERTED.MaterialId
            VALUES (@Title, @ModuleType, @Edition, @FilePath, @EffectiveDate, @IsSupplementary,
                    @SupplementsModuleType, @OrganizationId, @StationId, 1, @UserId)",
            new
            {
                request.Title,
                request.ModuleType,
                request.Edition,
                request.FilePath,
                request.EffectiveDate,
                request.IsSupplementary,
                request.SupplementsModuleType,
                request.OrganizationId,
                request.StationId,
                UserId = me.UserId
            }, tx);

        await c.ExecuteAsync(@"
            INSERT dbo.AuditLog (UserId, OrganizationId, ActionType, EntityType, EntityId, Description)
            VALUES (@UserId, @OrganizationId, 'TrainingMaterialUploaded', 'TrainingMaterial', @IdText, @Desc)",
            new
            {
                me.UserId, request.OrganizationId,
                IdText = id.ToString(),
                Desc = $"Uploaded {request.ModuleType} material '{request.Title}' (Edition {request.Edition})."
            }, tx);

        tx.Commit();

        // GA-003 & GA-018: Notify relevant AMO users of newly uploaded applicable training material
        await notifications.NotifyMaterialUploadedAsync(
            id, request.Title, request.ModuleType, request.Edition, request.OrganizationId, request.StationId);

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
        await c.ExecuteAsync("UPDATE dbo.TrainingMaterials SET IsCurrent = 1, IsActive = 1 WHERE MaterialId = @id", new { id }, tx);
        tx.Commit();
        return NoContent();
    }

    [HttpPatch("{id:int}/active"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> SetActive(int id, ActiveRequest r)
    {
        using var c = db.Create();
        var n = await c.ExecuteAsync("UPDATE dbo.TrainingMaterials SET IsActive = @IsActive WHERE MaterialId = @id",
            new { id, r.IsActive });
        return n == 0 ? NotFound() : NoContent();
    }
}
