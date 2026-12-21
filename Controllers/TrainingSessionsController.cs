using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using AeroAuth.Api.Services;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/training-sessions"), Authorize]
public class TrainingSessionsController(IDbConnectionFactory db, ICurrentUser me, NotificationHelper notifications) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? organizationId, [FromQuery] int? stationId, [FromQuery] string? status)
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(@"
            SELECT t.SessionId, t.OrganizationId, o.Abbreviation AS OrganizationAbbreviation,
                   t.StationId, st.StationCode,
                   t.SessionDate, t.Venue, tr.FullName AS TrainerName, t.Status,
                   (SELECT COUNT(*) FROM dbo.SessionAttendees a WHERE a.SessionId = t.SessionId) AS Attendees,
                   (SELECT COUNT(*) FROM dbo.SessionModules m WHERE m.SessionId = t.SessionId) AS ModuleCount
            FROM dbo.TrainingSessions t
            JOIN dbo.Organizations o ON o.OrganizationId = t.OrganizationId
            JOIN dbo.Stations st ON st.StationId = t.StationId
            JOIN dbo.Staff tr ON tr.StaffId = t.TrainerStaffId
            WHERE (@OrgId IS NULL OR t.OrganizationId = @OrgId)
              AND (@StationId IS NULL OR t.StationId = @StationId)
              AND (@Status IS NULL OR t.Status = @Status)
            ORDER BY t.SessionDate DESC, t.SessionId DESC",
            new { OrgId = me.ScopeOrganization(organizationId), StationId = stationId, Status = status }));
    }

    /// <summary>
    /// GA-025 & GA-005: Returns full training session submission details for review and inspection,
    /// including org, station, trainer, modules (primary + supplementary), attendees, acknowledgments, and all issued certificates.
    /// </summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var session = await c.QuerySingleOrDefaultAsync(@"
            SELECT t.SessionId, t.OrganizationId, o.Name AS OrganizationName, o.Abbreviation AS OrganizationAbbreviation,
                   t.StationId, st.StationCode, st.City AS StationCity,
                   t.SessionDate, t.Venue, t.AttendanceSheetPath,
                   t.TrainerStaffId, tr.FullName AS TrainerName, tr.StaffNumber AS TrainerStaffNumber,
                   tr.Email AS TrainerEmail, tr.IsFrozen AS TrainerIsFrozen, tr.IsActive AS TrainerIsActive,
                   t.Status, t.CreatedAt, t.ReviewedAt, t.ReviewComment,
                   sub.DisplayName AS SubmittedByName,
                   rev.DisplayName AS ReviewedByName
            FROM dbo.TrainingSessions t
            JOIN dbo.Organizations o ON o.OrganizationId = t.OrganizationId
            JOIN dbo.Stations st ON st.StationId = t.StationId
            JOIN dbo.Staff tr ON tr.StaffId = t.TrainerStaffId
            LEFT JOIN dbo.Users sub ON sub.UserId = t.CreatedByUserId
            LEFT JOIN dbo.Users rev ON rev.UserId = t.ReviewedByUserId
            WHERE t.SessionId = @id AND (@org IS NULL OR t.OrganizationId = @org)", new { id, org });
        if (session is null) return NotFound();

        var modules = await c.QueryAsync(@"
            SELECT m.SessionModuleId, m.MaterialId, m.ModuleType, tm.Title, tm.Edition,
                   tm.EffectiveDate, tm.FilePath, tm.IsSupplementary, tm.SupplementsModuleType
            FROM dbo.SessionModules m
            JOIN dbo.TrainingMaterials tm ON tm.MaterialId = m.MaterialId
            WHERE m.SessionId = @id
            ORDER BY tm.IsSupplementary, m.ModuleType, tm.Title", new { id });
        var attendees = await c.QueryAsync(@"
            SELECT a.AttendeeId, a.StaffId, s.FullName, s.StaffNumber, s.Email,
                   a.AttendanceStatus, a.MissingEmail, a.RefresherGap, a.CertificateNumber
            FROM dbo.SessionAttendees a
            JOIN dbo.Staff s ON s.StaffId = a.StaffId
            WHERE a.SessionId = @id
            ORDER BY s.FullName", new { id });
        var acknowledgments = await c.QueryAsync(@"
            SELECT AttendeeId, SessionModuleId, AcknowledgedAt
            FROM dbo.AttendeeModuleAcknowledgments
            WHERE SessionId = @id", new { id });
        var certificates = await c.QueryAsync(@"
            SELECT mc.ModuleCertificateId, mc.AttendeeId, mc.SessionModuleId, mc.StaffId,
                   mc.DocumentArchiveId, mc.CertificateNumber, mc.ModuleType,
                   mc.DeliveredMaterials, mc.Status, mc.IssuedAt, d.FilePath
            FROM dbo.SessionModuleCertificates mc
            JOIN dbo.DocumentArchive d ON d.DocumentArchiveId = mc.DocumentArchiveId
            WHERE mc.SessionId = @id
            ORDER BY mc.IssuedAt DESC, mc.ModuleCertificateId DESC", new { id });

        return Ok(new { session, modules, attendees, acknowledgments, certificates });
    }

    /// <summary>
    /// Logs a training session. Saved as Pending.
    /// GA-004: Allows different module types in one session while preventing the same primary module type from being added more than once.
    /// </summary>
    [HttpPost, Authorize(Roles = "AdminQA,ExternalAMO")]
    public async Task<IActionResult> Create(CreateSessionRequest r)
    {
        var org = me.IsAmo ? me.OrganizationId : r.OrganizationId;
        if (org is null) return BadRequest(new { error = "OrganizationId is required." });

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();

        var trainerOk = await c.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*) FROM dbo.Staff WHERE StaffId = @TrainerStaffId AND OrganizationId = @org
              AND IsTrainer = 1 AND IsActive = 1 AND IsFrozen = 0 AND ReviewStatus = 'Approved'",
            new { r.TrainerStaffId, org }, tx);
        if (trainerOk == 0) return BadRequest(new { error = "The trainer must be an approved, active, unfrozen trainer of this organization." });

        // GA-004: Load selected materials and reject duplicate primary ModuleTypes.
        var distinctMaterialIds = r.MaterialIds.Distinct().ToList();
        var selectedMaterials = (await c.QueryAsync<dynamic>(@"
            SELECT MaterialId, Title, ModuleType, IsSupplementary
            FROM dbo.TrainingMaterials
            WHERE MaterialId IN @Ids",
            new { Ids = distinctMaterialIds }, tx)).ToList();

        if (selectedMaterials.Count != distinctMaterialIds.Count)
            return BadRequest(new { error = "One or more selected training materials do not exist." });

        var duplicatePrimaryTypes = selectedMaterials
            .Where(m => !(bool)m.IsSupplementary)
            .GroupBy(m => (string)m.ModuleType, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (duplicatePrimaryTypes.Count > 0)
            return BadRequest(new
            {
                error = $"Duplicate module type(s) are not allowed in the same training session: {string.Join(", ", duplicatePrimaryTypes)}. Choose at most one primary material per module type."
            });

        var sessionId = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.TrainingSessions (OrganizationId, StationId, TrainerStaffId, SessionDate, Venue, AttendanceSheetPath, CreatedByUserId)
            OUTPUT INSERTED.SessionId
            VALUES (@org, @StationId, @TrainerStaffId, @SessionDate, @Venue, @AttendanceSheetPath, @UserId)",
            new { org, r.StationId, r.TrainerStaffId, r.SessionDate, r.Venue, r.AttendanceSheetPath, UserId = me.UserId }, tx);

        foreach (var mat in selectedMaterials)
        {
            await c.ExecuteAsync(@"
                INSERT dbo.SessionModules (SessionId, MaterialId, ModuleType)
                VALUES (@sessionId, @MaterialId, @ModuleType)",
                new { sessionId, MaterialId = (int)mat.MaterialId, ModuleType = (string)mat.ModuleType }, tx);
        }

        foreach (var staffId in r.AttendeeStaffIds.Distinct())
        {
            var n = await c.ExecuteAsync(@"
                INSERT dbo.SessionAttendees (OrganizationId, SessionId, StaffId, MissingEmail)
                SELECT @org, @sessionId, StaffId, CASE WHEN Email IS NULL THEN 1 ELSE 0 END
                FROM dbo.Staff WHERE StaffId = @staffId AND OrganizationId = @org AND ReviewStatus = 'Approved'",
                new { org, sessionId, staffId }, tx);
            if (n == 0) return BadRequest(new { error = $"Staff {staffId} is not an approved staff member of this organization." });
        }

        await c.ExecuteAsync(@"
            INSERT dbo.AuditLog (UserId, OrganizationId, ActionType, EntityType, EntityId, Description)
            VALUES (@UserId, @org, 'TrainingSessionCreated', 'TrainingSession', @SessionIdText, @Desc)",
            new
            {
                me.UserId, org,
                SessionIdText = sessionId.ToString(),
                Desc = $"Training session on {r.SessionDate:yyyy-MM-dd} submitted for QA review with {selectedMaterials.Count} module(s) and {r.AttendeeStaffIds.Distinct().Count()} attendee(s)."
            }, tx);

        tx.Commit();

        await notifications.NotifyInternalQaAsync(
            "ReviewSubmitted",
            $"Pending training session ({r.SessionDate:yyyy-MM-dd})",
            $"Training session #{sessionId} has been submitted with {r.AttendeeStaffIds.Distinct().Count()} attendee(s) and is awaiting QA inspection and approval.",
            "TrainingSession", sessionId.ToString());

        return CreatedAtAction(nameof(Get), new { id = sessionId }, new { sessionId, status = "Pending" });
    }

    [HttpPost("{id:int}/acknowledgments"), Authorize(Roles = "AdminQA,ExternalAMO")]
    public async Task<IActionResult> Acknowledge(int id, AcknowledgmentRequest r)
    {
        using var c = db.Create();
        var inScope = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.TrainingSessions WHERE SessionId = @id AND (@org IS NULL OR OrganizationId = @org)",
            new { id, org = me.ScopeOrganization(null) });
        if (inScope == 0) return NotFound();

        await c.ExecuteAsync(@"
            IF NOT EXISTS (SELECT 1 FROM dbo.AttendeeModuleAcknowledgments WHERE AttendeeId = @AttendeeId AND SessionModuleId = @SessionModuleId)
                INSERT dbo.AttendeeModuleAcknowledgments (SessionId, AttendeeId, SessionModuleId)
                VALUES (@id, @AttendeeId, @SessionModuleId)",
            new { id, r.AttendeeId, r.SessionModuleId });
        return NoContent();
    }
}
