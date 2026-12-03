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
public class ReviewController(IDbConnectionFactory db, ICurrentUser me, INotifier notifier) : ControllerBase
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

            // Approval releases the dependent output: one numbered certificate per attendee.
            // Counter key ULPROC gives numbers like GAT/ULPROC/2026/0001. Adjust the key and format to your numbering rule.
            var info = await c.QuerySingleAsync<SessionInfo>(@"
                SELECT o.Abbreviation, t.OrganizationId, YEAR(t.SessionDate) AS [Year]
                FROM dbo.TrainingSessions t JOIN dbo.Organizations o ON o.OrganizationId = t.OrganizationId
                WHERE t.SessionId = @id", new { id }, tx);
            var attendeeIds = (await c.QueryAsync<int>(
                "SELECT AttendeeId FROM dbo.SessionAttendees WHERE SessionId = @id AND CertificateNumber IS NULL ORDER BY AttendeeId", new { id }, tx)).ToList();

            foreach (var attendeeId in attendeeIds)
            {
                var cp = new DynamicParameters();
                cp.Add("@OrganizationId", info.OrganizationId);
                cp.Add("@CounterKey", "ULPROC");
                cp.Add("@CounterYear", info.Year);
                cp.Add("@NextValue", dbType: DbType.Int32, direction: ParameterDirection.Output);
                await c.ExecuteAsync("dbo.usp_GetNextCounter", cp, tx, commandType: CommandType.StoredProcedure);
                var number = $"{info.Abbreviation}/ULPROC/{info.Year}/{cp.Get<int>("@NextValue"):D4}";
                await c.ExecuteAsync("UPDATE dbo.SessionAttendees SET CertificateNumber = @number WHERE AttendeeId = @attendeeId", new { number, attendeeId }, tx);
            }
            tx.Commit();

            // After the commit: email each attendee their certificate number. Archiving the PDF is the next step
            // (render the certificate and store it, then save its path).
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
                       s.FullName, YEAR(SYSUTCDATETIME()) AS [Year]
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

                var counter = new DynamicParameters();
                counter.Add("@OrganizationId", target.OrganizationId);
                counter.Add("@CounterKey", "ULTRN");
                counter.Add("@CounterYear", target.Year);
                counter.Add("@NextValue", dbType: DbType.Int32, direction: ParameterDirection.Output);
                await c.ExecuteAsync("dbo.usp_GetNextCounter", counter, tx, commandType: CommandType.StoredProcedure);
                letterNumber = $"{target.OrganizationAbbreviation}/TRN/{target.Year}/{counter.Get<int>("@NextValue"):D4}";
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
