using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/training-sessions"), Authorize]
public class TrainingSessionsController(IDbConnectionFactory db, ICurrentUser me) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? organizationId, [FromQuery] string? status)
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(@"
            SELECT t.SessionId, t.OrganizationId, o.Abbreviation AS OrganizationAbbreviation, st.StationCode,
                   t.SessionDate, tr.FullName AS TrainerName, t.Status,
                   (SELECT COUNT(*) FROM dbo.SessionAttendees a WHERE a.SessionId = t.SessionId) AS Attendees
            FROM dbo.TrainingSessions t
            JOIN dbo.Organizations o ON o.OrganizationId = t.OrganizationId
            JOIN dbo.Stations st ON st.StationId = t.StationId
            JOIN dbo.Staff tr ON tr.StaffId = t.TrainerStaffId
            WHERE (@OrgId IS NULL OR t.OrganizationId = @OrgId) AND (@Status IS NULL OR t.Status = @Status)
            ORDER BY t.SessionDate DESC, t.SessionId DESC",
            new { OrgId = me.ScopeOrganization(organizationId), Status = status }));
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var session = await c.QuerySingleOrDefaultAsync(@"
            SELECT t.SessionId, t.OrganizationId, st.StationCode, t.SessionDate, t.Venue, t.AttendanceSheetPath,
                   tr.FullName AS TrainerName, t.Status, t.ReviewedAt, t.ReviewComment
            FROM dbo.TrainingSessions t JOIN dbo.Stations st ON st.StationId = t.StationId
            JOIN dbo.Staff tr ON tr.StaffId = t.TrainerStaffId
            WHERE t.SessionId = @id AND (@org IS NULL OR t.OrganizationId = @org)", new { id, org });
        if (session is null) return NotFound();

        var modules = await c.QueryAsync(@"
            SELECT m.SessionModuleId, m.ModuleType, tm.Title, tm.Edition
            FROM dbo.SessionModules m JOIN dbo.TrainingMaterials tm ON tm.MaterialId = m.MaterialId WHERE m.SessionId = @id", new { id });
        var attendees = await c.QueryAsync(@"
            SELECT a.AttendeeId, s.FullName, s.StaffNumber, a.MissingEmail, a.RefresherGap, a.CertificateNumber
            FROM dbo.SessionAttendees a JOIN dbo.Staff s ON s.StaffId = a.StaffId WHERE a.SessionId = @id ORDER BY s.FullName", new { id });
        var acknowledgments = await c.QueryAsync(@"
            SELECT AttendeeId, SessionModuleId, AcknowledgedAt
            FROM dbo.AttendeeModuleAcknowledgments WHERE SessionId = @id", new { id });
        return Ok(new { session, modules, attendees, acknowledgments });
    }

    /// <summary>Logs a training session. Saved as Pending. Certificates are issued only when Admin QA approves it.</summary>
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

        var sessionId = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.TrainingSessions (OrganizationId, StationId, TrainerStaffId, SessionDate, Venue, AttendanceSheetPath, CreatedByUserId)
            OUTPUT INSERTED.SessionId
            VALUES (@org, @StationId, @TrainerStaffId, @SessionDate, @Venue, @AttendanceSheetPath, @UserId)",
            new { org, r.StationId, r.TrainerStaffId, r.SessionDate, r.Venue, r.AttendanceSheetPath, UserId = me.UserId }, tx);

        foreach (var materialId in r.MaterialIds.Distinct())
        {
            var n = await c.ExecuteAsync(@"
                INSERT dbo.SessionModules (SessionId, MaterialId, ModuleType)
                SELECT @sessionId, MaterialId, ModuleType FROM dbo.TrainingMaterials WHERE MaterialId = @materialId",
                new { sessionId, materialId }, tx);
            if (n == 0) return BadRequest(new { error = $"Training material {materialId} does not exist." });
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

        tx.Commit();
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

        // Composite foreign keys make sure the attendee and the module both belong to this session.
        await c.ExecuteAsync("INSERT dbo.AttendeeModuleAcknowledgments (SessionId, AttendeeId, SessionModuleId) VALUES (@id, @AttendeeId, @SessionModuleId)",
            new { id, r.AttendeeId, r.SessionModuleId });
        return NoContent();
    }
}
