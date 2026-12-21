using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using AeroAuth.Api.Services;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/trainer-nominations"), Authorize]
public class TrainerNominationsController(IDbConnectionFactory db, ICurrentUser me, NotificationHelper notifications) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status)
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(@"
            SELECT n.TrainerNominationId, n.OrganizationId, o.Abbreviation AS OrganizationAbbreviation,
                   n.StaffId, s.FullName AS StaffName, s.StaffNumber, st.StationCode, n.Status, n.SubmittedAt,
                   n.ReviewedAt, n.ReviewComment, n.AuthorizationLetterNumber,
                   doc.DocumentArchiveId
            FROM dbo.TrainerNominations n
            JOIN dbo.Organizations o ON o.OrganizationId = n.OrganizationId
            JOIN dbo.Staff s ON s.StaffId = n.StaffId
            JOIN dbo.Stations st ON st.StationId = s.StationId
            OUTER APPLY (
                SELECT TOP 1 d.DocumentArchiveId
                FROM dbo.DocumentArchive d
                WHERE d.DocumentType = 'TrainerLetter'
                  AND d.ReferenceNumber = n.AuthorizationLetterNumber
                  AND d.Status = 'Issued'
                ORDER BY d.IssuedAt DESC, d.DocumentArchiveId DESC
            ) doc
            WHERE (@OrganizationId IS NULL OR n.OrganizationId = @OrganizationId)
              AND (@Status IS NULL OR n.Status = @Status)
            ORDER BY n.SubmittedAt DESC, n.TrainerNominationId DESC",
            new { OrganizationId = me.ScopeOrganization(null), Status = status }));
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        using var c = db.Create();
        var nomination = await c.QuerySingleOrDefaultAsync(@"
            SELECT n.TrainerNominationId, n.OrganizationId, o.Name AS OrganizationName,
                   o.Abbreviation AS OrganizationAbbreviation, n.StaffId, s.FullName AS StaffName,
                   s.StaffNumber, s.Email, st.StationCode, n.Status, n.SubmittedAt, n.ReviewedAt,
                   n.ReviewComment, n.AuthorizationLetterNumber,
                   sub.DisplayName AS SubmittedByName,
                   rev.DisplayName AS ReviewedByName,
                   doc.DocumentArchiveId, doc.FilePath AS LetterFilePath
            FROM dbo.TrainerNominations n
            JOIN dbo.Organizations o ON o.OrganizationId = n.OrganizationId
            JOIN dbo.Staff s ON s.StaffId = n.StaffId
            JOIN dbo.Stations st ON st.StationId = s.StationId
            LEFT JOIN dbo.Users sub ON sub.UserId = n.SubmittedByUserId
            LEFT JOIN dbo.Users rev ON rev.UserId = n.ReviewedByUserId
            OUTER APPLY (
                SELECT TOP 1 d.DocumentArchiveId, d.FilePath
                FROM dbo.DocumentArchive d
                WHERE d.DocumentType = 'TrainerLetter'
                  AND d.ReferenceNumber = n.AuthorizationLetterNumber
                  AND d.Status = 'Issued'
                ORDER BY d.IssuedAt DESC, d.DocumentArchiveId DESC
            ) doc
            WHERE n.TrainerNominationId = @id AND (@OrganizationId IS NULL OR n.OrganizationId = @OrganizationId)",
            new { id, OrganizationId = me.ScopeOrganization(null) });
        if (nomination is null) return NotFound();
        var evidence = await c.QueryAsync(@"
            SELECT EvidenceId, Basis, DocumentPath, DocumentName, SubmittedAt
            FROM dbo.TrainerNominationEvidence
            WHERE TrainerNominationId = @id
            ORDER BY SubmittedAt, EvidenceId",
            new { id });
        return Ok(new { nomination, evidence });
    }

    [HttpGet("{id:int}/letter")]
    public async Task<IActionResult> Letter(int id)
    {
        using var c = db.Create();
        var letter = await c.QuerySingleOrDefaultAsync(@"
            SELECT n.AuthorizationLetterNumber, n.ReviewedAt AS IssuedAt,
                   s.FullName AS StaffName, s.StaffNumber, o.Name AS OrganizationName,
                   o.Abbreviation AS OrganizationAbbreviation, st.StationCode,
                   reviewer.DisplayName AS ApprovedBy,
                   doc.DocumentArchiveId, doc.FilePath
            FROM dbo.TrainerNominations n
            JOIN dbo.Organizations o ON o.OrganizationId = n.OrganizationId
            JOIN dbo.Staff s ON s.StaffId = n.StaffId
            JOIN dbo.Stations st ON st.StationId = s.StationId
            LEFT JOIN dbo.Users reviewer ON reviewer.UserId = n.ReviewedByUserId
            OUTER APPLY (
                SELECT TOP 1 d.DocumentArchiveId, d.FilePath
                FROM dbo.DocumentArchive d
                WHERE d.DocumentType = 'TrainerLetter'
                  AND d.ReferenceNumber = n.AuthorizationLetterNumber
                  AND d.Status = 'Issued'
                ORDER BY d.IssuedAt DESC, d.DocumentArchiveId DESC
            ) doc
            WHERE n.TrainerNominationId = @id AND n.Status = 'Approved'
              AND (@OrganizationId IS NULL OR n.OrganizationId = @OrganizationId)",
            new { id, OrganizationId = me.ScopeOrganization(null) });
        if (letter is null) return NotFound();
        if (string.IsNullOrWhiteSpace((string?)letter.AuthorizationLetterNumber))
            return Conflict(new { error = "The authorization letter has not been issued." });
        return Ok(letter);
    }

    [HttpPost, Authorize(Roles = "AdminQA,ExternalAMO")]
    public async Task<IActionResult> Create(CreateTrainerNominationRequest request)
    {
        var organizationId = me.ScopeOrganization(request.OrganizationId);
        if (organizationId is null) return BadRequest(new { error = "OrganizationId is required." });

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();

        var staffInfo = await c.QuerySingleOrDefaultAsync<dynamic>(@"
            SELECT StaffId, FullName FROM dbo.Staff
            WHERE StaffId = @StaffId AND OrganizationId = @OrganizationId
              AND ReviewStatus = 'Approved' AND IsActive = 1 AND IsFrozen = 0 AND IsTrainer = 0",
            new { request.StaffId, OrganizationId = organizationId }, tx);
        if (staffInfo is null)
            return BadRequest(new { error = "Choose an approved, active, unfrozen staff member who is not already a trainer." });

        var pending = await c.ExecuteScalarAsync<int>(@"
            SELECT COUNT(*) FROM dbo.TrainerNominations
            WHERE StaffId = @StaffId AND Status = 'Pending'", new { request.StaffId }, tx);
        if (pending > 0) return Conflict(new { error = "This staff member already has a pending trainer nomination." });

        var validBases = new HashSet<string>(new[]
        {
            "Train-the-trainer qualification",
            "Equivalent letter from another operator",
            "CAMO QM letter of acceptance",
            "Other"
        }, StringComparer.Ordinal);
        if (request.Evidence.Any(e => !validBases.Contains(e.Basis) || string.IsNullOrWhiteSpace(e.DocumentPath)))
            return BadRequest(new { error = "Each prerequisite evidence record needs a valid basis and supporting document." });

        var id = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.TrainerNominations (OrganizationId, StaffId, SubmittedByUserId)
            OUTPUT INSERTED.TrainerNominationId
            VALUES (@OrganizationId, @StaffId, @UserId)",
            new { OrganizationId = organizationId, request.StaffId, UserId = me.UserId }, tx);

        foreach (var evidence in request.Evidence)
        {
            await c.ExecuteAsync(@"
                INSERT dbo.TrainerNominationEvidence
                    (TrainerNominationId, Basis, DocumentPath, DocumentName)
                VALUES (@TrainerNominationId, @Basis, @DocumentPath, @DocumentName)",
                new
                {
                    TrainerNominationId = id,
                    evidence.Basis,
                    evidence.DocumentPath,
                    evidence.DocumentName
                }, tx);
        }

        await c.ExecuteAsync(@"
            INSERT dbo.ReviewHistory (OrganizationId, ItemType, ItemId, StaffId, Action, ToStatus, PerformedByUserId)
            VALUES (@OrganizationId, 'TrainerNomination', @id, @StaffId, 'Submitted', 'Pending', @UserId)",
            new { OrganizationId = organizationId, id, request.StaffId, UserId = me.UserId }, tx);

        await c.ExecuteAsync(@"
            INSERT dbo.AuditLog (UserId, OrganizationId, ActionType, EntityType, EntityId, Description)
            VALUES (@UserId, @OrganizationId, 'TrainerNominationSubmitted', 'TrainerNomination', @id,
                    N'Trainer nomination submitted for review.')",
            new { UserId = me.UserId, OrganizationId = organizationId, id }, tx);

        tx.Commit();

        await notifications.NotifyInternalQaAsync(
            "ReviewSubmitted",
            $"Pending trainer nomination: {staffInfo.FullName}",
            $"{staffInfo.FullName} has been nominated as a trainer and is awaiting Admin QA review.",
            "TrainerNomination", id.ToString());

        return CreatedAtAction(nameof(Get), new { id }, new { trainerNominationId = id, status = "Pending" });
    }
}
