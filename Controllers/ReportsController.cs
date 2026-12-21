using System.Data;
using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using AeroAuth.Api.Services;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/reports"), Authorize(Policy = "AdminQA")]
public class ReportsController(IDbConnectionFactory db, ICurrentUser me, PdfDocumentService pdf) : ControllerBase
{
    /// <summary>
    /// GA-011 & GA-020: Generates the Certifying Staff Register reflecting active filters applied in Staff & Scope,
    /// AND creates an archived formatted PDF snapshot matching the letter format with QA/RPT reference number & generation date.
    /// </summary>
    [HttpPost("certifying-staff-register")]
    public async Task<IActionResult> Register([FromBody] RegisterFilterRequest? filterReq, [FromQuery] int? organizationId)
    {
        var req = filterReq ?? new RegisterFilterRequest();
        var effectiveOrgId = req.OrganizationId ?? organizationId;
        var stationIds = req.StationIds?.Distinct().ToArray();

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var year = DateTime.UtcNow.Year;
        var generatedAt = DateTime.UtcNow;

        var cp = new DynamicParameters();
        cp.Add("@OrganizationId", null, DbType.Int32);
        cp.Add("@CounterKey", "QARPT");
        cp.Add("@CounterYear", year);
        cp.Add("@NextValue", dbType: DbType.Int32, direction: ParameterDirection.Output);
        await c.ExecuteAsync("dbo.usp_GetNextCounter", cp, tx, commandType: CommandType.StoredProcedure);
        var reference = $"QA/RPT/{year}/{cp.Get<int>("@NextValue"):D4}";

        var staff = (await c.QueryAsync<StaffListItem>(Sql.StaffSelect + @"
            WHERE (@OrgId IS NULL OR s.OrganizationId = @OrgId)
              AND (@HasStations = 0 OR s.StationId IN @StationIds)
              AND (@IncludeInactive = 1 OR s.IsActive = 1)
              AND (@IncludeFrozen = 1 OR s.IsFrozen = 0)
              AND (@Status IS NULL OR s.ReviewStatus = @Status OR auth.AuthorizationStatus = @Status)
              AND (@Search IS NULL OR s.FullName LIKE '%' + @Search + '%' OR s.StaffNumber LIKE '%' + @Search + '%' OR s.Email LIKE '%' + @Search + '%')
              AND (@AircraftTypeId IS NULL OR EXISTS (
                    SELECT 1 FROM dbo.StaffScope sc
                    WHERE sc.StaffId = s.StaffId AND sc.AircraftTypeId = @AircraftTypeId))
              AND (@ScopeBasis IS NULL OR EXISTS (
                    SELECT 1 FROM dbo.StaffScope sc
                    WHERE sc.StaffId = s.StaffId AND sc.ScopeBasis = @ScopeBasis))
              AND (@Category IS NULL OR EXISTS (
                    SELECT 1 FROM dbo.StaffScope sc
                    WHERE sc.StaffId = s.StaffId AND sc.Category LIKE '%' + @Category + '%'))
              AND (@Status IS NOT NULL OR s.ReviewStatus = 'Approved')
            ORDER BY o.Name, s.FullName",
            new
            {
                OrgId = effectiveOrgId,
                HasStations = stationIds is { Length: > 0 } ? 1 : 0,
                StationIds = stationIds ?? Array.Empty<int>(),
                IncludeInactive = req.IncludeInactive ? 1 : 0,
                IncludeFrozen = req.IncludeFrozen ? 1 : 0,
                Status = string.IsNullOrWhiteSpace(req.Status) ? null : req.Status,
                Search = string.IsNullOrWhiteSpace(req.Search) ? null : req.Search,
                req.AircraftTypeId,
                ScopeBasis = string.IsNullOrWhiteSpace(req.ScopeBasis) ? null : req.ScopeBasis,
                Category = string.IsNullOrWhiteSpace(req.Category) ? null : req.Category
            }, tx)).ToList();

        if (!string.IsNullOrWhiteSpace(req.VerificationStatus))
            staff = staff.Where(s => string.Equals(s.VerificationStatus, req.VerificationStatus, StringComparison.OrdinalIgnoreCase)).ToList();

        var scope = staff.Count == 0
            ? new List<ScopeRow>()
            : (await c.QueryAsync<ScopeRow>(@"
                SELECT sc.StaffId, t.Name AS AircraftType, sc.ScopeBasis, sc.Category, sc.Level,
                       sc.Location, sc.EffectiveFrom, sc.EffectiveTo
                FROM dbo.StaffScope sc
                JOIN dbo.AircraftTypes t ON t.AircraftTypeId = sc.AircraftTypeId
                WHERE sc.StaffId IN @ids
                  AND (@AircraftTypeId IS NULL OR sc.AircraftTypeId = @AircraftTypeId)
                  AND (@ScopeBasis IS NULL OR sc.ScopeBasis = @ScopeBasis)
                  AND (@Category IS NULL OR sc.Category LIKE '%' + @Category + '%')
                  AND sc.ReviewStatus = 'Approved'
                ORDER BY t.Name, sc.Category",
                new
                {
                    ids = staff.Select(s => s.StaffId).ToArray(),
                    req.AircraftTypeId,
                    ScopeBasis = string.IsNullOrWhiteSpace(req.ScopeBasis) ? null : req.ScopeBasis,
                    Category = string.IsNullOrWhiteSpace(req.Category) ? null : req.Category
                }, tx)).ToList();

        var byStaff = scope.ToLookup(s => s.StaffId);

        // Build formatted PDF snapshot matching existing SriLankan Airlines letter format (GA-020)
        var filterSummary = new List<string>();
        if (effectiveOrgId.HasValue) filterSummary.Add($"Organization ID: {effectiveOrgId.Value}");
        if (stationIds is { Length: > 0 }) filterSummary.Add($"Stations: {string.Join(", ", stationIds)}");
        if (!string.IsNullOrWhiteSpace(req.Status)) filterSummary.Add($"Status: {req.Status}");
        if (!string.IsNullOrWhiteSpace(req.VerificationStatus)) filterSummary.Add($"Verification: {req.VerificationStatus}");
        if (!string.IsNullOrWhiteSpace(req.ScopeBasis)) filterSummary.Add($"Scope Basis: {req.ScopeBasis}");
        if (req.AircraftTypeId.HasValue) filterSummary.Add($"Aircraft Type ID: {req.AircraftTypeId.Value}");
        if (!string.IsNullOrWhiteSpace(req.Category)) filterSummary.Add($"Category: {req.Category}");
        if (!string.IsNullOrWhiteSpace(req.Search)) filterSummary.Add($"Search: \"{req.Search}\"");
        var filterLine = filterSummary.Count > 0 ? string.Join(" | ", filterSummary) : "All approved, active and unfrozen certifying staff";

        var pdfLines = new List<string>
        {
            $"##Certifying Staff Register Snapshot",
            $"Report Reference: {reference}",
            $"Generation Date (UTC): {generatedAt:yyyy-MM-dd HH:mm:ss}",
            $"Active Filters: {filterLine}",
            $"Total Staff Included: {staff.Count}",
            "---"
        };

        if (staff.Count == 0)
        {
            pdfLines.Add("No certifying staff records matched the selected filter criteria.");
        }
        else
        {
            foreach (var s in staff)
            {
                pdfLines.Add($"##{s.FullName} ({s.StaffNumber})  —  {s.OrganizationAbbreviation} / {s.StationCode}");
                pdfLines.Add($"Email: {s.Email ?? "—"}  |  Status: {(s.IsFrozen ? "Frozen" : s.AuthorizationStatus)}  |  Verification: {s.VerificationStatus}  |  Stamp: {s.StampNumber ?? "—"}");
                var staffScopes = byStaff[s.StaffId].ToList();
                if (staffScopes.Count == 0)
                {
                    pdfLines.Add("   Scope: None matching filter");
                }
                else
                {
                    foreach (var sc in staffScopes)
                    {
                        var effTo = sc.EffectiveTo.HasValue ? sc.EffectiveTo.Value.ToString("yyyy-MM-dd") : "Open";
                        pdfLines.Add($"   - {sc.AircraftType} | {sc.Category}/{sc.Level} | {sc.ScopeBasis} | Loc: {sc.Location ?? "—"} | {sc.EffectiveFrom:yyyy-MM-dd} to {effTo}");
                    }
                }
                pdfLines.Add("---");
            }
        }

        var filePath = pdf.CreatePdf("Certifying Staff Register", reference, pdfLines);
        var archiveOrgId = effectiveOrgId ?? staff.FirstOrDefault()?.OrganizationId;
        long? documentArchiveId = null;
        if (archiveOrgId.HasValue)
        {
            documentArchiveId = await c.ExecuteScalarAsync<long>(@"
                INSERT dbo.DocumentArchive
                    (DocumentType, ReferenceNumber, OrganizationId, FilePath, Status, IssuedByUserId, ContentSummary)
                OUTPUT INSERTED.DocumentArchiveId
                VALUES ('Register', @reference, @OrgId, @filePath, 'Issued', @UserId, @Summary)",
                new
                {
                    reference,
                    OrgId = archiveOrgId.Value,
                    filePath,
                    UserId = me.UserId,
                    Summary = string.Join("\n", pdfLines.Take(100))
                }, tx);
        }

        await c.ExecuteAsync(@"
            INSERT dbo.AuditLog (UserId, OrganizationId, ActionType, EntityType, EntityId, Description)
            VALUES (@UserId, @OrgId, 'RegisterGenerated', 'Report', @reference, @Desc)",
            new
            {
                me.UserId,
                OrgId = effectiveOrgId,
                reference,
                Desc = $"Generated Certifying Staff Register {reference} ({staff.Count} staff). Filters: {filterLine}"
            }, tx);

        tx.Commit();

        return Ok(new
        {
            reference,
            generatedAtUtc = generatedAt,
            documentArchiveId,
            pdfUrl = documentArchiveId.HasValue ? $"/api/documents/{documentArchiveId.Value}/open" : filePath,
            filePath,
            filter = new
            {
                organizationId = effectiveOrgId,
                stationIds,
                search = req.Search,
                status = req.Status,
                verificationStatus = req.VerificationStatus,
                aircraftTypeId = req.AircraftTypeId,
                scopeBasis = req.ScopeBasis,
                category = req.Category,
                summary = filterLine
            },
            staff = staff.Select(s => new { s, scope = byStaff[s.StaffId] })
        });
    }
}
