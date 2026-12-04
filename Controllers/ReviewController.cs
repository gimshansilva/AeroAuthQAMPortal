using System.Data;
using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using AeroAuth.Api.Services;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/review"), Authorize]
public class ReviewController(IDbConnectionFactory db, ICurrentUser me, INotifier notifier, PdfDocumentService pdf) : ControllerBase
{
    private class ScopeReviewTarget
    {
        public int OrganizationId { get; set; }
        public int StaffId { get; set; }
    }

    private class TrainingReviewTarget
    {
        public int OrganizationId { get; set; }
        public int TrainerStaffId { get; set; }
    }

    [HttpGet("queue"), Authorize(Policy = "Internal")]
    public async Task<IEnumerable<ReviewQueueItem>> Queue()
    {
        using var c = db.Create();
        return await c.QueryAsync<ReviewQueueItem>(
             @"SELECT ItemType, ItemId, OrganizationId, Description, SubmittedAt FROM dbo.vw_ReviewQueue
            UNION ALL
            SELECT CAST('TrainerNomination' AS NVARCHAR(20)), n.TrainerNominationId, n.OrganizationId,
                CONCAT(s.FullName, N' nominated as trainer'), n.SubmittedAt
            FROM dbo.TrainerNominations n JOIN dbo.Staff s ON s.StaffId = n.StaffId
            WHERE n.Status = 'Pending'
            ORDER BY SubmittedAt");
    }

    /// <summary>
    /// Approve or reject a pending item (type = staff or training-session). The update only matches rows that are still
    /// Pending, so two QA users acting on the same item cannot both succeed: the second gets 409.
    /// </summary>
    [HttpPut("{type}/{id:int}"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Decide(string type, int id, DecisionRequest r)
    {
        if (r.Decision is not ("Approved" or "Rejected")) return BadRequest(new { error = "Decision must be Approved or Rejected." });
        if (r.Decision == "Rejected" && string.IsNullOrWhiteSpace(r.Comment)) return BadRequest(new { error = "A comment is required when rejecting." });

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var p = new { id, r.Decision, r.Comment, UserId = me.UserId };

        if (type.Equals("staff", StringComparison.OrdinalIgnoreCase))
        {
            var n = await c.ExecuteAsync(@"UPDATE dbo.Staff SET ReviewStatus = @Decision, ReviewedByUserId = @UserId,
                      ReviewedAt = SYSUTCDATETIME(), ReviewComment = @Comment, UpdatedAt = SYSUTCDATETIME()
                      WHERE StaffId = @id AND ReviewStatus = 'Pending'", p, tx);
            if (n == 0) return Conflict(new { error = "This item was already reviewed or does not exist." });

            var organizationId = await c.QuerySingleAsync<int>(
                "SELECT OrganizationId FROM dbo.Staff WHERE StaffId = @id", new { id }, tx);
            await c.ExecuteAsync(@"
                INSERT dbo.ReviewHistory (OrganizationId, ItemType, ItemId, StaffId, Action, FromStatus, ToStatus,
                                          Comment, PerformedByUserId)
                VALUES (@OrganizationId, 'Staff', @id, @id, @Decision, 'Pending', @Decision, @Comment, @UserId)",
                new { OrganizationId = organizationId, id, Decision = r.Decision, r.Comment, UserId = me.UserId }, tx);
            await c.ExecuteAsync(@"
                INSERT dbo.AuditLog (UserId, OrganizationId, ActionType, EntityType, EntityId, Description)
                VALUES (@UserId, @OrganizationId, @ActionType, 'Staff', @id, @Description)",
                new
                {
                    UserId = me.UserId,
                    OrganizationId = organizationId,
                    ActionType = $"StaffReview{r.Decision}",
                    id,
                    Description = $"Staff review for record {id} was {r.Decision.ToLowerInvariant()}."
                }, tx);

            tx.Commit();
            return Ok(new { id, decision = r.Decision });
        }

        if (type.Equals("training-session", StringComparison.OrdinalIgnoreCase)
            || type.Equals("TrainingSession", StringComparison.OrdinalIgnoreCase))
        {
            var n = await c.ExecuteAsync(@"UPDATE dbo.TrainingSessions SET Status = @Decision, ReviewedByUserId = @UserId,
                      ReviewedAt = SYSUTCDATETIME(), ReviewComment = @Comment
                      WHERE SessionId = @id AND Status = 'Pending'", p, tx);
            if (n == 0) return Conflict(new { error = "This item was already reviewed or does not exist." });

            var target = await c.QuerySingleAsync<TrainingReviewTarget>(@"
                SELECT OrganizationId, TrainerStaffId
                FROM dbo.TrainingSessions
                WHERE SessionId = @id", new { id }, tx);
            await c.ExecuteAsync(@"
                INSERT dbo.ReviewHistory (OrganizationId, ItemType, ItemId, StaffId, Action, FromStatus, ToStatus,
                                          Comment, PerformedByUserId)
                VALUES (@OrganizationId, 'TrainingSession', @id, @TrainerStaffId, @Decision, 'Pending', @Decision,
                        @Comment, @UserId)",
                new { target.OrganizationId, id, target.TrainerStaffId, Decision = r.Decision, r.Comment, UserId = me.UserId }, tx);
            await c.ExecuteAsync(@"
                INSERT dbo.AuditLog (UserId, OrganizationId, ActionType, EntityType, EntityId, Description)
                VALUES (@UserId, @OrganizationId, @ActionType, 'TrainingSession', @id, @Description)",
                new
                {
                    UserId = me.UserId,
                    target.OrganizationId,
                    ActionType = $"TrainingSessionReview{r.Decision}",
                    id,
                    Description = $"Training session {id} was {r.Decision.ToLowerInvariant()}."
                }, tx);

            if (r.Decision == "Rejected") { tx.Commit(); return Ok(new { id, decision = r.Decision }); }

            // Approval releases the dependent output: one numbered certificate per attendee and acknowledged module.
            var info = await c.QuerySingleAsync<SessionInfo>(@"
                SELECT o.Abbreviation, t.OrganizationId, YEAR(t.SessionDate) AS [Year],
                       CONVERT(NVARCHAR(10), t.SessionDate, 23) AS SessionDateText, t.Venue
                FROM dbo.TrainingSessions t JOIN dbo.Organizations o ON o.OrganizationId = t.OrganizationId
                WHERE t.SessionId = @id", new { id }, tx);
            var acknowledgments = (await c.QueryAsync(@"
                SELECT a.AttendeeId, s.StaffId, s.FullName, s.StaffNumber, s.Email, s.OrganizationId,
                       m.SessionModuleId, m.ModuleType, tm.Title, tm.Edition,
                       sm.SupplementaryTitle
                FROM dbo.AttendeeModuleAcknowledgments a
                JOIN dbo.SessionAttendees sa ON sa.AttendeeId=a.AttendeeId
                JOIN dbo.Staff s ON s.StaffId=sa.StaffId
                JOIN dbo.SessionModules m ON m.SessionModuleId=a.SessionModuleId
                JOIN dbo.TrainingMaterials tm ON tm.MaterialId=m.MaterialId
                OUTER APPLY (
                    SELECT STRING_AGG(supp.Title, ', ') WITHIN GROUP (ORDER BY supp.Title) AS SupplementaryTitle
                    FROM dbo.SessionModules suppM
                    JOIN dbo.TrainingMaterials supp ON supp.MaterialId=suppM.MaterialId
                    WHERE suppM.SessionId=@id AND supp.IsSupplementary=1
                      AND supp.SupplementsModuleType=m.ModuleType
                ) sm
                WHERE a.SessionId=@id
                ORDER BY s.FullName, m.ModuleType",
                new { id }, tx)).ToList();

            foreach (var ack in acknowledgments)
            {
                var global = new DynamicParameters();
                global.Add("@OrganizationId", null, DbType.Int32);
                global.Add("@CounterKey", "ULPROC_GLOBAL");
                global.Add("@CounterYear", 0);
                global.Add("@NextValue", dbType: DbType.Int32, direction: ParameterDirection.Output);
                await c.ExecuteAsync("dbo.usp_GetNextCounter", global, tx, commandType: CommandType.StoredProcedure);

                var orgLifetime = new DynamicParameters();
                orgLifetime.Add("@OrganizationId", info.OrganizationId);
                orgLifetime.Add("@CounterKey", "ULPROC_ORG");
                orgLifetime.Add("@CounterYear", 0);
                orgLifetime.Add("@NextValue", dbType: DbType.Int32, direction: ParameterDirection.Output);
                await c.ExecuteAsync("dbo.usp_GetNextCounter", orgLifetime, tx, commandType: CommandType.StoredProcedure);

                var orgYear = new DynamicParameters();
                orgYear.Add("@OrganizationId", info.OrganizationId);
                orgYear.Add("@CounterKey", "ULPROC_ORGYEAR");
                orgYear.Add("@CounterYear", info.Year);
                orgYear.Add("@NextValue", dbType: DbType.Int32, direction: ParameterDirection.Output);
                await c.ExecuteAsync("dbo.usp_GetNextCounter", orgYear, tx, commandType: CommandType.StoredProcedure);

                var number = $"CAMO/ULPROC/{global.Get<int>("@NextValue"):D4}/{info.Abbreviation}/{orgLifetime.Get<int>("@NextValue"):D4}/{info.Year}-{orgYear.Get<int>("@NextValue"):D4}";
                var moduleTitle = ack.ModuleType switch
                {
                    "Procedures" => "Procedures Training",
                    "Refresher" => "Procedures Refresher Training",
                    _ => "Adhoc Training"
                };
                var materials = string.IsNullOrWhiteSpace((string?)ack.SupplementaryTitle)
                    ? $"{ack.Title} (Edition {ack.Edition})"
                    : $"{ack.Title} (Edition {ack.Edition}); Supplementary: {ack.SupplementaryTitle}";
                var filePath = pdf.CreatePdf("Procedures training certificate", number, new[]
                {
                    moduleTitle,
                    $"Attendee: {ack.FullName}",
                    $"Staff ID: {ack.StaffNumber}",
                    $"Organization: {info.Abbreviation}",
                    $"Venue: {info.Venue}",
                    $"Date: {info.SessionDateText}",
                    $"Materials delivered: {materials}",
                    "The attendee has successfully completed the listed training."
                });
                await c.ExecuteScalarAsync<long>(@"
                    INSERT dbo.DocumentArchive
                      (DocumentType, ReferenceNumber, OrganizationId, StaffId, FilePath, Status, IssuedByUserId)
                    OUTPUT INSERTED.DocumentArchiveId
                    VALUES ('Certificate', @number, @OrganizationId, @StaffId, @FilePath, 'Issued', @UserId)",
                    new { number, OrganizationId = info.OrganizationId, StaffId = (int)ack.StaffId, FilePath = filePath, UserId = me.UserId }, tx);
                await c.ExecuteAsync("UPDATE dbo.SessionAttendees SET CertificateNumber=@number WHERE AttendeeId=@AttendeeId",
                    new { number, AttendeeId = (int)ack.AttendeeId }, tx);
                if (ack.ModuleType == "Procedures")
                {
                    await c.ExecuteAsync(@"
                        UPDATE dbo.Staff SET ProceduresTrainingComplete=1, UpdatedAt=SYSUTCDATETIME()
                        WHERE StaffId=@StaffId",
                        new { StaffId = (int)ack.StaffId }, tx);
                }
            }
            tx.Commit();

            var certs = (await c.QueryAsync<CertificateRow>(@"
                SELECT a.AttendeeId, a.CertificateNumber, s.FullName, s.Email
                FROM dbo.SessionAttendees a JOIN dbo.Staff s ON s.StaffId = a.StaffId
                WHERE a.SessionId = @id AND a.CertificateNumber IS NOT NULL", new { id })).ToList();
            foreach (var cert in certs.Where(x => !string.IsNullOrWhiteSpace(x.Email)))
                await notifier.SendAsync(cert.Email!, "Procedures training certificate " + cert.CertificateNumber,
                    $"Dear {cert.FullName}, your training session has been approved. Certificate number: {cert.CertificateNumber}.");
            return Ok(new { id, decision = r.Decision, certificates = certs.Select(x => new { x.FullName, x.CertificateNumber }) });
        }

        if (type.Equals("TrainerNomination", StringComparison.OrdinalIgnoreCase)
            || type.Equals("trainer-nomination", StringComparison.OrdinalIgnoreCase))
        {
            var target = await c.QuerySingleOrDefaultAsync<TrainerNominationReviewTarget>(@"
                SELECT n.OrganizationId, n.StaffId, o.Abbreviation AS OrganizationAbbreviation,
                       s.FullName, s.Email, s.StaffNumber,
                       YEAR(SYSUTCDATETIME()) AS [Year],
                       (SELECT MAX(t.SessionDate) FROM dbo.TrainingSessions t
                        WHERE t.OrganizationId=n.OrganizationId AND t.TrainerStaffId=n.StaffId AND t.Status='Approved') AS PriorTrainingDate,
                       (SELECT TOP 1 tr.FullName FROM dbo.TrainingSessions ts
                        JOIN dbo.Staff tr ON tr.StaffId=ts.TrainerStaffId
                        WHERE ts.OrganizationId=n.OrganizationId AND ts.Status='Approved'
                        ORDER BY ts.SessionDate DESC) AS PriorInstructor
                FROM dbo.TrainerNominations n
                JOIN dbo.Organizations o ON o.OrganizationId = n.OrganizationId
                JOIN dbo.Staff s ON s.StaffId = n.StaffId
                WHERE n.TrainerNominationId = @id AND n.Status = 'Pending'", new { id }, tx);
            if (target is null) return Conflict(new { error = "This item was already reviewed or does not exist." });

            string? letterNumber = null;
            if (r.Decision == "Approved")
            {
                var eligible = await c.ExecuteAsync(@"
                    UPDATE dbo.Staff SET IsTrainer = 1, UpdatedAt = SYSUTCDATETIME()
                    WHERE StaffId = @StaffId AND OrganizationId = @OrganizationId
                      AND IsActive = 1 AND IsFrozen = 0 AND ReviewStatus = 'Approved' AND IsTrainer = 0",
                    new { target.StaffId, target.OrganizationId }, tx);
                if (eligible == 0) return Conflict(new { error = "The nominated staff member is no longer eligible to be a trainer." });

                var globalCounter = new DynamicParameters();
                globalCounter.Add("@OrganizationId", null, DbType.Int32);
                globalCounter.Add("@CounterKey", "ULTRN_GLOBAL");
                globalCounter.Add("@CounterYear", 0);
                globalCounter.Add("@NextValue", dbType: DbType.Int32, direction: ParameterDirection.Output);
                await c.ExecuteAsync("dbo.usp_GetNextCounter", globalCounter, tx, commandType: CommandType.StoredProcedure);

                var orgCounter = new DynamicParameters();
                orgCounter.Add("@OrganizationId", target.OrganizationId);
                orgCounter.Add("@CounterKey", "ULTRN_ORG");
                orgCounter.Add("@CounterYear", 0);
                orgCounter.Add("@NextValue", dbType: DbType.Int32, direction: ParameterDirection.Output);
                await c.ExecuteAsync("dbo.usp_GetNextCounter", orgCounter, tx, commandType: CommandType.StoredProcedure);
                letterNumber = $"QA/GN/TR/{globalCounter.Get<int>("@NextValue"):D4}/{target.OrganizationAbbreviation}/{orgCounter.Get<int>("@NextValue"):D4}";

                var organizationAddress = await c.QuerySingleOrDefaultAsync<string>(
                    "SELECT CONCAT(ISNULL(Address, Name), ' ', ISNULL(Abbreviation,'')) FROM dbo.Organizations WHERE OrganizationId=@OrganizationId",
                    new { target.OrganizationId }, tx);
                if (organizationAddress is null) organizationAddress = target.OrganizationAbbreviation;
                var letterPath = pdf.CreatePdf("Trainer authorization letter", letterNumber, new[]
                {
                    "Trainer Authorization",
                    $"Organization address: {organizationAddress}",
                    $"Nominee: {target.FullName}",
                    $"Organization: {target.OrganizationAbbreviation}",
                    $"Prior training date: {(target.PriorTrainingDate.HasValue ? target.PriorTrainingDate.Value.ToString("yyyy-MM-dd") : "Not recorded")}",
                    $"Instructor: {target.PriorInstructor ?? "Not recorded"}",
                    "The nominee is authorized to deliver SriLankan Airlines procedures training.",
                    $"Controlled form: QA-GN-TR-a, Revision System-issued"
                });
                await c.ExecuteAsync(@"
                    INSERT dbo.DocumentArchive
                      (DocumentType, ReferenceNumber, OrganizationId, StaffId, FilePath, Status, IssuedByUserId)
                    VALUES ('TrainerLetter', @LetterNumber, @OrganizationId, @StaffId, @FilePath, 'Issued', @UserId)",
                    new { LetterNumber = letterNumber, target.OrganizationId, target.StaffId,
                          FilePath = letterPath, UserId = me.UserId }, tx);
                if (!string.IsNullOrWhiteSpace(target.Email))
                    await notifier.SendAsync(target.Email, "Trainer authorization letter " + letterNumber,
                        $"Dear {target.FullName}, your trainer authorization letter has been issued: {letterNumber}.",
                        HttpContext.RequestAborted);
            }

            var updated = await c.ExecuteAsync(@"
                UPDATE dbo.TrainerNominations
                SET Status = @Decision, ReviewedByUserId = @UserId, ReviewedAt = SYSUTCDATETIME(),
                    ReviewComment = @Comment, AuthorizationLetterNumber = @LetterNumber
                WHERE TrainerNominationId = @id AND Status = 'Pending'",
                new { r.Decision, r.Comment, LetterNumber = letterNumber, UserId = me.UserId, id }, tx);
            if (updated == 0) return Conflict(new { error = "This item was already reviewed or does not exist." });

            await c.ExecuteAsync(@"
                INSERT dbo.ReviewHistory (OrganizationId, ItemType, ItemId, StaffId, Action, FromStatus, ToStatus,
                                          Comment, PerformedByUserId)
                VALUES (@OrganizationId, 'TrainerNomination', @id, @StaffId, @Decision, 'Pending', @Decision,
                        @Comment, @UserId)",
                new { target.OrganizationId, id, target.StaffId, Decision = r.Decision, r.Comment, UserId = me.UserId }, tx);

            await c.ExecuteAsync(@"
                INSERT dbo.AuditLog (UserId, OrganizationId, ActionType, EntityType, EntityId, Description)
                VALUES (@UserId, @OrganizationId, @ActionType, 'TrainerNomination', @id, @Description)",
                new
                {
                    UserId = me.UserId,
                    target.OrganizationId,
                    ActionType = r.Decision == "Approved" ? "TrainerNominationApproved" : "TrainerNominationRejected",
                    id,
                    Description = $"Trainer nomination for {target.FullName} was {r.Decision.ToLowerInvariant()}."
                }, tx);

            tx.Commit();
            return Ok(new { id, decision = r.Decision, authorizationLetterNumber = letterNumber });
        }

        if (type.Equals("StaffScope", StringComparison.OrdinalIgnoreCase)
            || type.Equals("staff-scope", StringComparison.OrdinalIgnoreCase))
        {
            var target = await c.QuerySingleOrDefaultAsync<ScopeReviewTarget>(@"
                SELECT s.OrganizationId, sc.StaffId
                FROM dbo.StaffScope sc
                JOIN dbo.Staff s ON s.StaffId = sc.StaffId
                WHERE sc.ScopeId = @id AND sc.ReviewStatus = 'Pending'
                  AND s.ReviewStatus = 'Approved'", new { id }, tx);
            if (target is null) return Conflict(new { error = "This item was already reviewed or does not exist." });

            var updated = await c.ExecuteAsync(@"
                UPDATE dbo.StaffScope
                SET ReviewStatus = @Decision, ReviewedByUserId = @UserId,
                    ReviewedAt = SYSUTCDATETIME(), ReviewComment = @Comment, UpdatedAt = SYSUTCDATETIME()
                WHERE ScopeId = @id AND ReviewStatus = 'Pending'",
                p, tx);
            if (updated == 0) return Conflict(new { error = "This item was already reviewed or does not exist." });

            await c.ExecuteAsync(@"
                INSERT dbo.ReviewHistory (OrganizationId, ItemType, ItemId, StaffId, Action, FromStatus, ToStatus,
                                          Comment, PerformedByUserId)
                VALUES (@OrganizationId, 'StaffScope', @id, @StaffId, @Decision, 'Pending', @Decision,
                        @Comment, @UserId)",
                new { target.OrganizationId, id, target.StaffId, Decision = r.Decision, r.Comment, UserId = me.UserId }, tx);

            await c.ExecuteAsync(@"
                INSERT dbo.AuditLog (UserId, OrganizationId, ActionType, EntityType, EntityId, Description)
                VALUES (@UserId, @OrganizationId, @ActionType, 'StaffScope', @id, @Description)",
                new
                {
                    UserId = me.UserId,
                    target.OrganizationId,
                    ActionType = r.Decision == "Approved" ? "StaffScopeApproved" : "StaffScopeRejected",
                    id,
                    Description = $"Staff scope {id} was {r.Decision.ToLowerInvariant()}."
                }, tx);

            tx.Commit();
            return Ok(new { id, decision = r.Decision });
        }

        return NotFound(new { error = "type must be staff, staff-scope, training-session or trainer-nomination." });
    }
}
