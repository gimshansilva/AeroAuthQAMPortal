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
            SELECT o.OrganizationId, o.Name, o.Abbreviation, o.Address,
                   o.QualityContactName, o.QualityContactEmail, o.QualityContactPhone,
                   o.PrimaryQMAdLogin, o.ContractStart, o.ContractEnd, o.ContractDocumentPath, o.IsActive,
                   (SELECT COUNT(*) FROM dbo.Stations st WHERE st.OrganizationId = o.OrganizationId) AS StationCount,
                   (SELECT COUNT(*) FROM dbo.Staff sf WHERE sf.OrganizationId = o.OrganizationId) AS StaffCount
            FROM dbo.Organizations o
            WHERE (@OrgId IS NULL OR o.OrganizationId = @OrgId)
            ORDER BY o.Name",
            new { OrgId = me.ScopeOrganization(null) }));
    }

    /// <summary>
    /// GA-027: Supports adding multiple stations during organization creation in a single transaction.
    /// </summary>
    [HttpPost("api/organizations"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Create(CreateOrganizationRequest r)
    {
        var stations = (r.Stations ?? new())
            .Where(s => !string.IsNullOrWhiteSpace(s.StationCode) && !string.IsNullOrWhiteSpace(s.City))
            .ToList();
        var duplicateCodes = stations
            .GroupBy(s => s.StationCode.Trim().ToUpperInvariant())
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (duplicateCodes.Count > 0)
            return BadRequest(new { error = $"Duplicate station code(s): {string.Join(", ", duplicateCodes)}." });

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();

        var id = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.Organizations
              (Name, Abbreviation, QualityContactName, QualityContactEmail, QualityContactPhone,
               ContractStart, ContractEnd, Address, ContractDocumentPath, PrimaryQMAdLogin)
            OUTPUT INSERTED.OrganizationId
            VALUES (@Name, @Abbreviation, @QualityContactName, @QualityContactEmail, @QualityContactPhone,
                    @ContractStart, @ContractEnd, @Address, @ContractDocumentPath, @PrimaryQMAdLogin)",
            new
            {
                r.Name, r.Abbreviation, r.QualityContactName, r.QualityContactEmail, r.QualityContactPhone,
                r.ContractStart, r.ContractEnd, r.Address, r.ContractDocumentPath, r.PrimaryQMAdLogin
            }, tx);

        var createdStationIds = new List<int>();
        foreach (var s in stations)
        {
            var stationId = await c.ExecuteScalarAsync<int>(@"
                INSERT dbo.Stations (OrganizationId, StationCode, City, StationName)
                OUTPUT INSERTED.StationId
                VALUES (@OrgId, @Code, @City, @StationName)",
                new
                {
                    OrgId = id,
                    Code = s.StationCode.Trim().ToUpperInvariant(),
                    City = s.City.Trim(),
                    StationName = string.IsNullOrWhiteSpace(s.StationName) ? null : s.StationName.Trim()
                }, tx);
            createdStationIds.Add(stationId);
        }

        await c.ExecuteAsync(@"
            INSERT dbo.AuditLog (UserId, OrganizationId, ActionType, EntityType, EntityId, Description)
            VALUES (@UserId, @OrgId, 'OrganizationCreated', 'Organization', @IdText, @Desc)",
            new
            {
                me.UserId, OrgId = id, IdText = id.ToString(),
                Desc = $"Organization {r.Name} ({r.Abbreviation}) created with {createdStationIds.Count} station(s)."
            }, tx);

        tx.Commit();
        return Created($"api/organizations/{id}", new { organizationId = id, stationIds = createdStationIds });
    }

    [HttpGet("api/organizations/{id:int}")]
    public async Task<IActionResult> GetOrganization(int id)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var row = await c.QuerySingleOrDefaultAsync(@"
            SELECT OrganizationId, Name, Abbreviation, Address, QualityContactName, QualityContactEmail, QualityContactPhone,
                   PrimaryQMAdLogin, ContractStart, ContractEnd, ContractDocumentPath, IsActive
            FROM dbo.Organizations
            WHERE OrganizationId=@id AND (@OrgId IS NULL OR OrganizationId=@OrgId)",
            new { id, OrgId = org });
        if (row is null) return NotFound();
        return Ok(row);
    }

    [HttpPatch("api/organizations/{id:int}"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> UpdateOrganization(int id, UpdateOrganizationRequest r)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var before = await c.QuerySingleOrDefaultAsync<dynamic>(
            "SELECT * FROM dbo.Organizations WHERE OrganizationId=@id", new { id }, tx);
        if (before is null) return NotFound();

        await c.ExecuteAsync(@"
            UPDATE dbo.Organizations SET
              Name=ISNULL(@Name,Name), Abbreviation=ISNULL(@Abbreviation,Abbreviation),
              Address=@Address, QualityContactName=@QualityContactName, QualityContactEmail=@QualityContactEmail,
              QualityContactPhone=@QualityContactPhone, PrimaryQMAdLogin=@PrimaryQMAdLogin,
              ContractStart=@ContractStart, ContractEnd=@ContractEnd, ContractDocumentPath=@ContractDocumentPath,
              IsActive=ISNULL(@IsActive,IsActive), UpdatedAt=SYSUTCDATETIME()
            WHERE OrganizationId=@id",
            new
            {
                id, r.Name, r.Abbreviation, r.Address, r.QualityContactName, r.QualityContactEmail,
                r.QualityContactPhone, r.PrimaryQMAdLogin, r.ContractStart, r.ContractEnd,
                r.ContractDocumentPath, r.IsActive
            }, tx);

        if (r.IsActive == false)
            await c.ExecuteAsync("UPDATE dbo.Staff SET IsActive=0, UpdatedAt=SYSUTCDATETIME() WHERE OrganizationId=@id",
                new { id }, tx);
        tx.Commit();
        return NoContent();
    }

    [HttpGet("api/stations")]
    public async Task<IActionResult> Stations([FromQuery] int? organizationId)
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(@"
            SELECT s.StationId, s.OrganizationId, o.Abbreviation AS OrganizationAbbreviation, o.Name AS OrganizationName,
                   s.StationCode, s.City, s.StationName, s.IsActive, s.CreatedAt, s.UpdatedAt,
                   (SELECT COUNT(*) FROM dbo.Staff st WHERE st.StationId = s.StationId) AS StaffCount,
                   (SELECT COUNT(*) FROM dbo.TrainingSessions ts WHERE ts.StationId = s.StationId) AS SessionCount
            FROM dbo.Stations s
            JOIN dbo.Organizations o ON o.OrganizationId = s.OrganizationId
            WHERE (@OrgId IS NULL OR s.OrganizationId = @OrgId)
            ORDER BY o.Abbreviation, s.StationCode",
            new { OrgId = me.ScopeOrganization(organizationId) }));
    }

    /// <summary>
    /// GA-013 & GA-016: Full dedicated station detail with independent status history audit log.
    /// </summary>
    [HttpGet("api/stations/{id:int}")]
    public async Task<IActionResult> GetStation(int id)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var station = await c.QuerySingleOrDefaultAsync(@"
            SELECT s.StationId, s.OrganizationId, o.Name AS OrganizationName, o.Abbreviation AS OrganizationAbbreviation,
                   o.QualityContactName, o.QualityContactEmail,
                   s.StationCode, s.City, s.StationName, s.IsActive, s.CreatedAt, s.UpdatedAt,
                   (SELECT COUNT(*) FROM dbo.Staff st WHERE st.StationId = s.StationId) AS StaffCount,
                   (SELECT COUNT(*) FROM dbo.Staff st WHERE st.StationId = s.StationId AND st.IsTrainer = 1) AS TrainerCount,
                   (SELECT COUNT(*) FROM dbo.Staff st WHERE st.StationId = s.StationId AND st.IsFrozen = 1) AS FrozenCount,
                   (SELECT COUNT(*) FROM dbo.TrainingSessions ts WHERE ts.StationId = s.StationId) AS SessionCount,
                   (SELECT COUNT(*) FROM dbo.CaaslApprovals ca WHERE ca.OrganizationId = s.OrganizationId AND ca.Status = 'Active') AS ActiveApprovalsCount
            FROM dbo.Stations s
            JOIN dbo.Organizations o ON o.OrganizationId = s.OrganizationId
            WHERE s.StationId = @id AND (@OrgId IS NULL OR s.OrganizationId = @OrgId)",
            new { id, OrgId = org });
        if (station is null) return NotFound();

        var statusHistory = await c.QueryAsync(@"
            SELECT l.StationStatusLogId, l.PreviousIsActive, l.IsActive, l.Reason,
                   l.PerformedAt, u.DisplayName AS PerformedBy, u.IdentityName AS PerformedByIdentity
            FROM dbo.StationStatusLog l
            JOIN dbo.Users u ON u.UserId = l.PerformedByUserId
            WHERE l.StationId = @id
            ORDER BY l.PerformedAt DESC, l.StationStatusLogId DESC", new { id });

        var staff = await c.QueryAsync(Sql.StaffSelect + @"
            WHERE s.StationId = @id AND (@OrgId IS NULL OR s.OrganizationId = @OrgId)
            ORDER BY s.FullName", new { id, OrgId = org });

        var sessions = await c.QueryAsync(@"
            SELECT t.SessionId, t.SessionDate, t.Venue, tr.FullName AS TrainerName, t.Status,
                   (SELECT COUNT(*) FROM dbo.SessionAttendees a WHERE a.SessionId = t.SessionId) AS Attendees
            FROM dbo.TrainingSessions t
            JOIN dbo.Staff tr ON tr.StaffId = t.TrainerStaffId
            WHERE t.StationId = @id AND (@OrgId IS NULL OR t.OrganizationId = @OrgId)
            ORDER BY t.SessionDate DESC, t.SessionId DESC", new { id, OrgId = org });

        var approvals = await c.QueryAsync(@"
            SELECT a.ApprovalId, a.ReferenceNumber, a.ValidTo, a.Status, a.StopWorkNotifiedAt,
                   DATEDIFF(day, CAST(SYSUTCDATETIME() AS date), a.ValidTo) AS DaysRemaining
            FROM dbo.CaaslApprovals a
            WHERE a.OrganizationId = @OrgId
            ORDER BY a.ValidTo DESC", new { OrgId = (int)station.OrganizationId });

        return Ok(new { station, statusHistory, staff, sessions, approvals });
    }

    /// <summary>
    /// GA-015 & GA-016: Expanded lifetime station activity feed uniting training, approval, staff,
    /// freeze/unfreeze, trainer nomination, station status changes, and Admin Action Log activities.
    /// </summary>
    [HttpGet("api/stations/{id:int}/activity")]
    public async Task<IActionResult> StationActivity(int id, [FromQuery] string? category = null, [FromQuery] int take = 150)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var station = await c.QuerySingleOrDefaultAsync<dynamic>(
            "SELECT StationId, OrganizationId, StationCode FROM dbo.Stations WHERE StationId = @id AND (@OrgId IS NULL OR OrganizationId = @OrgId)",
            new { id, OrgId = org });
        if (station is null) return NotFound();

        int stationOrgId = (int)station.OrganizationId;
        var activities = await c.QueryAsync(@"
            SELECT TOP (@take) Category, EventType, Title, Details, Actor, OccurredAt, ReferenceId
            FROM (
                -- Station status changes (GA-013)
                SELECT 'StationStatus' AS Category,
                       CASE WHEN l.IsActive = 1 THEN 'Activated' ELSE 'Deactivated' END AS EventType,
                       CONCAT('Station marked ', CASE WHEN l.IsActive = 1 THEN 'Active' ELSE 'Inactive' END) AS Title,
                       l.Reason AS Details,
                       u.DisplayName AS Actor,
                       l.PerformedAt AS OccurredAt,
                       CAST(l.StationStatusLogId AS NVARCHAR(40)) AS ReferenceId
                FROM dbo.StationStatusLog l
                JOIN dbo.Users u ON u.UserId = l.PerformedByUserId
                WHERE l.StationId = @id

                UNION ALL

                -- Training sessions at this station
                SELECT 'Training' AS Category,
                       t.Status AS EventType,
                       CONCAT('Training session (', CONVERT(NVARCHAR(10), t.SessionDate, 23), ') — ', tr.FullName) AS Title,
                       CONCAT('Venue: ', ISNULL(t.Venue, '—'), ' · Status: ', t.Status, ISNULL(' · ' + t.ReviewComment, '')) AS Details,
                       COALESCE(rev.DisplayName, sub.DisplayName, 'System') AS Actor,
                       COALESCE(t.ReviewedAt, t.CreatedAt) AS OccurredAt,
                       CAST(t.SessionId AS NVARCHAR(40)) AS ReferenceId
                FROM dbo.TrainingSessions t
                JOIN dbo.Staff tr ON tr.StaffId = t.TrainerStaffId
                LEFT JOIN dbo.Users sub ON sub.UserId = t.CreatedByUserId
                LEFT JOIN dbo.Users rev ON rev.UserId = t.ReviewedByUserId
                WHERE t.StationId = @id

                UNION ALL

                -- Staff created/reviewed at this station
                SELECT 'Staff' AS Category,
                       s.ReviewStatus AS EventType,
                       CONCAT('Staff record: ', s.FullName, ' (', s.StaffNumber, ')') AS Title,
                       CONCAT('Review status: ', s.ReviewStatus, ISNULL(' · ' + s.ReviewComment, '')) AS Details,
                       COALESCE(rev.DisplayName, sub.DisplayName, 'System') AS Actor,
                       COALESCE(s.ReviewedAt, s.CreatedAt) AS OccurredAt,
                       CAST(s.StaffId AS NVARCHAR(40)) AS ReferenceId
                FROM dbo.Staff s
                LEFT JOIN dbo.Users sub ON sub.UserId = s.CreatedByUserId
                LEFT JOIN dbo.Users rev ON rev.UserId = s.ReviewedByUserId
                WHERE s.StationId = @id

                UNION ALL

                -- Trainer nominations for staff at this station
                SELECT 'TrainerNomination' AS Category,
                       n.Status AS EventType,
                       CONCAT('Trainer nomination: ', s.FullName, ISNULL(' — ' + n.AuthorizationLetterNumber, '')) AS Title,
                       CONCAT('Status: ', n.Status, ISNULL(' · ' + n.ReviewComment, '')) AS Details,
                       COALESCE(rev.DisplayName, sub.DisplayName, 'System') AS Actor,
                       COALESCE(n.ReviewedAt, n.SubmittedAt) AS OccurredAt,
                       CAST(n.TrainerNominationId AS NVARCHAR(40)) AS ReferenceId
                FROM dbo.TrainerNominations n
                JOIN dbo.Staff s ON s.StaffId = n.StaffId
                LEFT JOIN dbo.Users sub ON sub.UserId = n.SubmittedByUserId
                LEFT JOIN dbo.Users rev ON rev.UserId = n.ReviewedByUserId
                WHERE s.StationId = @id

                UNION ALL

                -- Freeze / Unfreeze & Admin Actions Log for staff at this station
                SELECT CASE WHEN a.ActionType IN ('Freeze', 'Unfreeze') THEN 'FreezeUnfreeze' ELSE 'AdminAction' END AS Category,
                       a.ActionType AS EventType,
                       CONCAT(a.ActionType, ISNULL(' — ' + s.FullName, '')) AS Title,
                       COALESCE(NULLIF(CONCAT(ISNULL(fr.Reason, ''), CASE WHEN fr.Reason IS NOT NULL AND a.Notes IS NOT NULL THEN ': ' ELSE '' END, ISNULL(a.Notes, '')), ''), 'Administrative action recorded.') AS Details,
                       u.DisplayName AS Actor,
                       a.ActionAt AS OccurredAt,
                       CAST(a.ActionId AS NVARCHAR(40)) AS ReferenceId
                FROM dbo.AdminActionsLog a
                JOIN dbo.Users u ON u.UserId = a.UserId
                LEFT JOIN dbo.Staff s ON s.StaffId = a.StaffId
                LEFT JOIN dbo.FreezeReasons fr ON fr.FreezeReasonId = a.FreezeReasonId
                WHERE s.StationId = @id
                   OR (a.TargetTable = 'Stations' AND a.TargetKey = CAST(@id AS NVARCHAR(50)))

                UNION ALL

                -- CAASL approvals for this station's organization
                SELECT 'Approval' AS Category,
                       a.Status AS EventType,
                       CONCAT('CAASL Approval: ', a.ReferenceNumber) AS Title,
                       CONCAT('Valid to ', CONVERT(NVARCHAR(10), a.ValidTo, 23), ' · Status: ', a.Status,
                              CASE WHEN a.StopWorkNotifiedAt IS NOT NULL THEN ' · Stop-Work Notice sent' ELSE '' END) AS Details,
                       'QA / System' AS Actor,
                       COALESCE(a.UpdatedAt, a.CreatedAt) AS OccurredAt,
                       CAST(a.ApprovalId AS NVARCHAR(40)) AS ReferenceId
                FROM dbo.CaaslApprovals a
                WHERE a.OrganizationId = @stationOrgId

                UNION ALL

                -- CAASL approval remarks for this station's organization
                SELECT 'Approval' AS Category,
                       'Remark' AS EventType,
                       CONCAT('Approval remark: ', a.ReferenceNumber) AS Title,
                       r.Remark AS Details,
                       u.DisplayName AS Actor,
                       r.CreatedAt AS OccurredAt,
                       CAST(r.RemarkId AS NVARCHAR(40)) AS ReferenceId
                FROM dbo.RemarksLog r
                JOIN dbo.CaaslApprovals a ON a.ApprovalId = r.ApprovalId
                JOIN dbo.Users u ON u.UserId = r.UserId
                WHERE a.OrganizationId = @stationOrgId
            ) feed
            WHERE (@Category IS NULL OR Category = @Category)
            ORDER BY OccurredAt DESC",
            new
            {
                id,
                stationOrgId,
                Category = string.IsNullOrWhiteSpace(category) || category.Equals("All", StringComparison.OrdinalIgnoreCase) ? null : category,
                take = Math.Clamp(take, 1, 500)
            });

        return Ok(activities);
    }

    [HttpPost("api/stations"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> CreateStation(CreateStationRequest r)
    {
        using var c = db.Create();
        var id = await c.ExecuteScalarAsync<int>(
            "INSERT dbo.Stations (OrganizationId, StationCode, City, StationName) OUTPUT INSERTED.StationId VALUES (@OrganizationId, @StationCode, @City, @StationName)",
            new { r.OrganizationId, StationCode = r.StationCode.Trim().ToUpperInvariant(), City = r.City.Trim(), r.StationName });
        return Created($"api/stations/{id}", new { stationId = id });
    }

    /// <summary>
    /// GA-013: Station details and Active/Inactive status saved independently of CAASL Approval History.
    /// Every status change requires a reason and records date, QA user, and reason.
    /// </summary>
    [HttpPatch("api/stations/{id:int}"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> UpdateStation(int id, UpdateStationRequest r)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var station = await c.QuerySingleOrDefaultAsync<dynamic>(
            "SELECT StationId, OrganizationId, StationCode, City, StationName, IsActive FROM dbo.Stations WHERE StationId=@id",
            new { id }, tx);
        if (station is null) return NotFound();

        bool prevActive = (bool)station.IsActive;
        bool statusChanged = r.IsActive.HasValue && r.IsActive.Value != prevActive;
        if (statusChanged && string.IsNullOrWhiteSpace(r.Reason))
            return BadRequest(new { error = "A reason is required when changing a station's Active/Inactive status." });

        await c.ExecuteAsync(@"
            UPDATE dbo.Stations SET
              StationCode = COALESCE(NULLIF(@StationCode, ''), StationCode),
              City = COALESCE(NULLIF(@City, ''), City),
              StationName = COALESCE(@StationName, StationName),
              IsActive = COALESCE(@IsActive, IsActive),
              UpdatedAt = SYSUTCDATETIME()
            WHERE StationId = @id",
            new { id, StationCode = r.StationCode?.Trim().ToUpperInvariant(), City = r.City?.Trim(), r.StationName, r.IsActive }, tx);

        if (statusChanged)
        {
            await c.ExecuteAsync(@"
                INSERT dbo.StationStatusLog
                  (StationId, PreviousIsActive, IsActive, Reason, PerformedByUserId)
                VALUES (@id, @Prev, @IsActive, @Reason, @UserId)",
                new { id, Prev = prevActive, IsActive = r.IsActive!.Value, Reason = r.Reason!.Trim(), UserId = me.UserId }, tx);

            await c.ExecuteAsync(@"
                INSERT dbo.AdminActionsLog (UserId, ActionType, TargetTable, TargetKey, Notes)
                VALUES (@UserId, 'StationStatus', 'Stations', @IdText, @Notes)",
                new
                {
                    me.UserId,
                    IdText = id.ToString(),
                    Notes = $"Station {station.StationCode} changed to {(r.IsActive.Value ? "Active" : "Inactive")}: {r.Reason.Trim()}"
                }, tx);
        }

        await c.ExecuteAsync(@"
            INSERT dbo.AuditLog (UserId, OrganizationId, ActionType, EntityType, EntityId, Description)
            VALUES (@UserId, @OrgId, 'StationUpdated', 'Station', @IdText, @Desc)",
            new
            {
                me.UserId,
                OrgId = (int)station.OrganizationId,
                IdText = id.ToString(),
                Desc = statusChanged
                    ? $"Station {station.StationCode} status changed to {(r.IsActive!.Value ? "Active" : "Inactive")}. Reason: {r.Reason!.Trim()}"
                    : $"Station {station.StationCode} details updated."
            }, tx);

        tx.Commit();
        return NoContent();
    }
}
