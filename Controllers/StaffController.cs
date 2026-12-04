using System.Text.Json;
using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/staff"), Authorize]
public class StaffController(IDbConnectionFactory db, ICurrentUser me) : ControllerBase
{
    private sealed class StaffScopeTarget
    {
        public string ReviewStatus { get; set; } = "";
        public bool IsActive { get; set; }
        public bool IsFrozen { get; set; }
    }

    private sealed class ScopeDateRange
    {
        public DateTime EffectiveFrom { get; set; }
        public DateTime? EffectiveTo { get; set; }
    }

    [HttpGet]
    public async Task<IEnumerable<StaffListItem>> List([FromQuery] int? organizationId, [FromQuery] string? status, [FromQuery] string? search)
    {
        using var c = db.Create();
        return await c.QueryAsync<StaffListItem>(Sql.StaffSelect + @"
            WHERE (@OrgId IS NULL OR s.OrganizationId = @OrgId)
              AND (@Status IS NULL OR s.ReviewStatus = @Status)
              AND (@Search IS NULL OR s.FullName LIKE '%' + @Search + '%' OR s.StaffNumber LIKE '%' + @Search + '%')
            ORDER BY s.FullName",
            new { OrgId = me.ScopeOrganization(organizationId), Status = status, Search = search });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var staff = await c.QuerySingleOrDefaultAsync<StaffListItem>(
            Sql.StaffSelect + " WHERE s.StaffId = @id AND (@org IS NULL OR s.OrganizationId = @org)", new { id, org });
        if (staff is null) return NotFound();   // 404, not 403, so other tenants' records are not revealed

        var aml = await c.QueryAsync(@"
            SELECT a.StaffAmlId, n.Code AS NaaCode, a.AmlNumber, a.IssueDate, a.ExpiryDate
            FROM dbo.StaffAml a JOIN dbo.IssuingNaas n ON n.NaaId = a.NaaId WHERE a.StaffId = @id", new { id });
        var scope = await c.QueryAsync(@"
            SELECT sc.ScopeId, t.Name AS AircraftType, sc.ScopeBasis, sc.StaffAmlId, nn.Code AS BackingNaa,
                   sc.Category, sc.Level, sc.Location, sc.EffectiveFrom, sc.EffectiveTo, sc.ReviewStatus
            FROM dbo.StaffScope sc
            JOIN dbo.AircraftTypes t ON t.AircraftTypeId = sc.AircraftTypeId
            LEFT JOIN dbo.IssuingNaas nn ON nn.NaaId = sc.BackingNaaId
            WHERE sc.StaffId = @id ORDER BY t.Name, sc.Category", new { id });
        return Ok(new { staff, aml, scope });
    }

    /// <summary>Adds a staff member with licenses and scope. Always saved as Pending until Admin QA approves.</summary>
    [HttpPost, Authorize(Roles = "AdminQA,ExternalAMO")]
    public async Task<IActionResult> Create(CreateStaffRequest r)
    {
        var org = me.IsAmo ? me.OrganizationId : r.OrganizationId;   // an AMO user can never choose another organization
        if (org is null) return BadRequest(new { error = "OrganizationId is required." });

        foreach (var s in r.Scope)
        {
            if (s.ScopeBasis is not ("AMLEndorsed" or "MOETaskBased"))
                return BadRequest(new { error = "ScopeBasis must be AMLEndorsed or MOETaskBased." });
            if (s.ScopeBasis == "AMLEndorsed" && (s.AmlIndex is null || s.AmlIndex < 0 || s.AmlIndex >= r.Aml.Count))
                return BadRequest(new { error = "An AMLEndorsed scope needs a valid AmlIndex pointing to an entry in Aml." });
            if (s.ScopeBasis == "MOETaskBased" && s.AmlIndex is not null)
                return BadRequest(new { error = "A MOETaskBased scope must not have an AmlIndex." });
            if (s.EffectiveTo is not null && s.EffectiveTo < s.EffectiveFrom)
                return BadRequest(new { error = "EffectiveTo cannot be before EffectiveFrom." });
        }

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();

        // The database also rejects a station that belongs to a different organization (composite foreign key).
        var staffId = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.Staff (OrganizationId, StationId, StaffNumber, FullName, Email, CreatedByUserId)
            OUTPUT INSERTED.StaffId
            VALUES (@org, @StationId, @StaffNumber, @FullName, @Email, @UserId)",
            new { org, r.StationId, r.StaffNumber, r.FullName, r.Email, UserId = me.UserId }, tx);

        var amls = new List<(int Id, int NaaId)>();
        foreach (var a in r.Aml)
        {
            var id = await c.ExecuteScalarAsync<int>(@"
                INSERT dbo.StaffAml (StaffId, NaaId, AmlNumber, IssueDate, ExpiryDate)
                OUTPUT INSERTED.StaffAmlId VALUES (@staffId, @NaaId, @AmlNumber, @IssueDate, @ExpiryDate)",
                new { staffId, a.NaaId, a.AmlNumber, a.IssueDate, a.ExpiryDate }, tx);
            amls.Add((id, a.NaaId));
        }

        foreach (var s in r.Scope)
        {
            int? amlId = null, naaId = null;
            if (s.ScopeBasis == "AMLEndorsed") { amlId = amls[s.AmlIndex!.Value].Id; naaId = amls[s.AmlIndex!.Value].NaaId; }
            await c.ExecuteAsync(@"
                INSERT dbo.StaffScope (StaffId, AircraftTypeId, ScopeBasis, StaffAmlId, BackingNaaId, Category, Level, Location, EffectiveFrom, EffectiveTo)
                VALUES (@staffId, @AircraftTypeId, @ScopeBasis, @amlId, @naaId, @Category, @Level, @Location, @EffectiveFrom, @EffectiveTo)",
                new { staffId, s.AircraftTypeId, s.ScopeBasis, amlId, naaId, s.Category, s.Level, s.Location, s.EffectiveFrom, s.EffectiveTo }, tx);
        }

        tx.Commit();
        return CreatedAtAction(nameof(Get), new { id = staffId }, new { staffId, reviewStatus = "Pending" });
    }

    /// <summary>Admin QA direct edit. Writes the old and new values to the Admin Actions Log in the same transaction.</summary>
    [HttpPatch("{id:int}"), Authorize(Roles = "AdminQA,ExternalAMO")]
    public async Task<IActionResult> Edit(int id, EditStaffRequest r)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();

        var before = await c.QuerySingleOrDefaultAsync<StaffListItem>(Sql.StaffSelect + " WHERE s.StaffId = @id", new { id }, tx);
        if (before is null) return NotFound();
        if (me.IsAmo && before.OrganizationId != me.OrganizationId) return NotFound();
        if (r.IsTrainer.HasValue && r.IsTrainer.Value != before.IsTrainer)
            return BadRequest(new { error = "Trainer designation changes require an approved trainer nomination." });

        var after = new { FullName = r.FullName ?? before.FullName, Email = r.Email ?? before.Email,
                          IsActive = r.IsActive ?? before.IsActive, IsTrainer = before.IsTrainer };
        await c.ExecuteAsync(@"UPDATE dbo.Staff SET FullName = @FullName, Email = @Email, IsActive = @IsActive,
                               IsTrainer = @IsTrainer, UpdatedAt = SYSUTCDATETIME() WHERE StaffId = @id",
                             new { after.FullName, after.Email, after.IsActive, after.IsTrainer, id }, tx);
        await c.ExecuteAsync(@"INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, OldValue, NewValue, Notes)
                               VALUES (@UserId, 'DirectEdit', @id, @Old, @New, @Notes)",
            new { UserId = me.UserId, id, Notes = r.Notes,
                  Old = JsonSerializer.Serialize(new { before.FullName, before.Email, before.IsActive, before.IsTrainer }),
                  New = JsonSerializer.Serialize(after) }, tx);
        tx.Commit();
        return NoContent();
    }

    /// <summary>Adds an approved scope record to an approved, active staff member and records the change.</summary>
    [HttpPost("{id:int}/scope"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> AddScope(int id, ManageScopeRequest r)
    {
        if (r.ScopeBasis is not ("AMLEndorsed" or "MOETaskBased"))
            return BadRequest(new { error = "ScopeBasis must be AMLEndorsed or MOETaskBased." });
        if (r.ScopeBasis == "AMLEndorsed" && r.StaffAmlId is null)
            return BadRequest(new { error = "An AMLEndorsed scope requires a staff AML." });
        if (r.ScopeBasis == "MOETaskBased" && r.StaffAmlId is not null)
            return BadRequest(new { error = "A MOETaskBased scope must not reference a staff AML." });
        if (r.EffectiveTo is not null && r.EffectiveTo < r.EffectiveFrom)
            return BadRequest(new { error = "EffectiveTo cannot be before EffectiveFrom." });
        if (string.IsNullOrWhiteSpace(r.Notes))
            return BadRequest(new { error = "An audit note is required." });

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();

        var staff = await c.QuerySingleOrDefaultAsync<StaffScopeTarget>(
            "SELECT ReviewStatus, IsActive, IsFrozen FROM dbo.Staff WHERE StaffId = @id",
            new { id }, tx);
        if (staff is null) return NotFound();
        if (staff.ReviewStatus != "Approved" || !staff.IsActive || staff.IsFrozen)
            return Conflict(new { error = "Scope can only be added to approved, active, unfrozen staff." });

        var aircraftTypeExists = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.AircraftTypes WHERE AircraftTypeId = @AircraftTypeId AND IsActive = 1",
            new { r.AircraftTypeId }, tx);
        if (aircraftTypeExists == 0) return BadRequest(new { error = "Unknown or inactive aircraft type." });

        if (r.StaffAmlId is not null)
        {
            var amlExists = await c.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.StaffAml WHERE StaffAmlId = @StaffAmlId AND StaffId = @id",
                new { r.StaffAmlId, id }, tx);
            if (amlExists == 0) return BadRequest(new { error = "The selected AML does not belong to this staff member." });
        }

        var scopeId = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.StaffScope
                (StaffId, AircraftTypeId, ScopeBasis, StaffAmlId, BackingNaaId, Category, Level, Location,
                 EffectiveFrom, EffectiveTo, ReviewStatus, ReviewedByUserId, ReviewedAt, CreatedByUserId)
            OUTPUT INSERTED.ScopeId
            SELECT @id, @AircraftTypeId, @ScopeBasis, a.StaffAmlId, a.NaaId, @Category, @Level, @Location,
                   @EffectiveFrom, @EffectiveTo, 'Approved', @UserId, SYSUTCDATETIME(), @UserId
            FROM dbo.Staff s
            LEFT JOIN dbo.StaffAml a ON a.StaffAmlId = @StaffAmlId AND a.StaffId = @id
            WHERE s.StaffId = @id",
            new
            {
                id, r.AircraftTypeId, r.ScopeBasis, r.StaffAmlId, r.Category, r.Level, r.Location,
                r.EffectiveFrom, r.EffectiveTo, UserId = me.UserId
            }, tx);

        await c.ExecuteAsync(@"
            INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, TargetTable, TargetKey, NewValue, Notes)
            VALUES (@UserId, 'Override', @id, 'StaffScope', @ScopeId, @NewValue, @Notes)",
            new
            {
                UserId = me.UserId, id, ScopeId = scopeId, r.Notes,
                NewValue = JsonSerializer.Serialize(new
                {
                    r.AircraftTypeId, r.ScopeBasis, r.StaffAmlId, r.Category, r.Level,
                    r.Location, r.EffectiveFrom, r.EffectiveTo
                })
            }, tx);

        tx.Commit();
        return Ok(new { scopeId, reviewStatus = "Approved" });
    }

    /// <summary>Ends an active scope without deleting its authorization history.</summary>
    [HttpPatch("{id:int}/scope/{scopeId:int}/end"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> EndScope(int id, int scopeId, EndScopeRequest r)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();

        var old = await c.QuerySingleOrDefaultAsync<ScopeDateRange>(@"
            SELECT EffectiveFrom, EffectiveTo
            FROM dbo.StaffScope WHERE ScopeId = @scopeId AND StaffId = @id",
            new { id, scopeId }, tx);
        if (old is null) return NotFound();
        if (old.EffectiveTo is not null) return Conflict(new { error = "This scope already has an end date." });
        if (r.EffectiveTo < old.EffectiveFrom)
            return BadRequest(new { error = "EffectiveTo cannot be before EffectiveFrom." });
        if (string.IsNullOrWhiteSpace(r.Notes))
            return BadRequest(new { error = "An audit note is required." });

        await c.ExecuteAsync(@"
            UPDATE dbo.StaffScope SET EffectiveTo = @EffectiveTo, UpdatedAt = SYSUTCDATETIME()
            WHERE ScopeId = @scopeId AND StaffId = @id AND EffectiveTo IS NULL",
            new { r.EffectiveTo, id, scopeId }, tx);
        await c.ExecuteAsync(@"
            INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, TargetTable, TargetKey, OldValue, NewValue, Notes)
            VALUES (@UserId, 'Override', @id, 'StaffScope', @scopeId, @OldValue, @NewValue, @Notes)",
            new
            {
                UserId = me.UserId, id, scopeId, r.Notes,
                OldValue = JsonSerializer.Serialize(new { effectiveTo = old.EffectiveTo }),
                NewValue = JsonSerializer.Serialize(new { effectiveTo = r.EffectiveTo })
            }, tx);

        tx.Commit();
        return NoContent();
    }

    [HttpPost("{id:int}/freeze"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Freeze(int id, FreezeRequest r)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();

        var reasonOk = await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.FreezeReasons WHERE FreezeReasonId = @FreezeReasonId AND IsActive = 1", new { r.FreezeReasonId }, tx);
        if (reasonOk == 0) return BadRequest(new { error = "Unknown or inactive freeze reason." });

        var n = await c.ExecuteAsync(
            "UPDATE dbo.Staff SET IsFrozen = 1, UpdatedAt = SYSUTCDATETIME() WHERE StaffId = @id AND IsFrozen = 0 AND ReviewStatus = 'Approved'", new { id }, tx);
        if (n == 0) return Conflict(new { error = "Only an approved, not yet frozen staff member can be frozen." });

        await c.ExecuteAsync(@"INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, FreezeReasonId, Notes)
                               VALUES (@UserId, 'Freeze', @id, @FreezeReasonId, @Notes)",
            new { UserId = me.UserId, id, r.FreezeReasonId, r.Notes }, tx);
        tx.Commit();
        return NoContent();
    }

    [HttpPost("{id:int}/unfreeze"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Unfreeze(int id, NotesRequest r)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();

        var n = await c.ExecuteAsync("UPDATE dbo.Staff SET IsFrozen = 0, UpdatedAt = SYSUTCDATETIME() WHERE StaffId = @id AND IsFrozen = 1", new { id }, tx);
        if (n == 0) return Conflict(new { error = "This staff member is not frozen." });

        await c.ExecuteAsync("INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, Notes) VALUES (@UserId, 'Unfreeze', @id, @Notes)",
            new { UserId = me.UserId, id, r.Notes }, tx);
        tx.Commit();
        return NoContent();
    }

    [HttpPost("{id:int}/verify"), Authorize(Roles = "ExternalAMO,AdminQA")]
    public async Task<IActionResult> Verify(int id)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();

        var staff = await c.QuerySingleOrDefaultAsync<StaffListItem>(
            Sql.StaffSelect + " WHERE s.StaffId = @id", new { id }, tx);
        if (staff is null) return NotFound();
        if (me.IsAmo && staff.OrganizationId != me.OrganizationId) return NotFound();

        await c.ExecuteAsync(@"
            UPDATE dbo.Staff SET LastVerifiedDate = CAST(SYSUTCDATETIME() AS date),
                   UpdatedAt = SYSUTCDATETIME() WHERE StaffId = @id",
            new { id }, tx);
        await c.ExecuteAsync(@"
            INSERT dbo.VerificationLog (StaffId, OrganizationId, VerifiedByUserId)
            VALUES (@id, @OrganizationId, @UserId)",
            new { id, staff.OrganizationId, UserId = me.UserId }, tx);
        tx.Commit();
        return Ok(new { staffId = id, lastVerifiedDate = DateTime.UtcNow.Date, verificationStatus = "Verified" });
    }

    [HttpPost("verify-all"), Authorize(Roles = "ExternalAMO,AdminQA")]
    public async Task<IActionResult> VerifyAll([FromQuery] int? organizationId)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var orgId = me.ScopeOrganization(organizationId);
        var ids = (await c.QueryAsync<int>(@"
            SELECT StaffId FROM dbo.Staff
            WHERE (@OrgId IS NULL OR OrganizationId = @OrgId)
              AND ReviewStatus = 'Approved' AND IsActive = 1",
            new { OrgId = orgId }, tx)).ToList();

        foreach (var id in ids)
        {
            await c.ExecuteAsync(@"
                UPDATE dbo.Staff SET LastVerifiedDate = CAST(SYSUTCDATETIME() AS date),
                       UpdatedAt = SYSUTCDATETIME() WHERE StaffId = @id",
                new { id }, tx);
            await c.ExecuteAsync(@"
                INSERT dbo.VerificationLog (StaffId, OrganizationId, VerifiedByUserId)
                SELECT StaffId, OrganizationId, @UserId FROM dbo.Staff WHERE StaffId = @id",
                new { id, UserId = me.UserId }, tx);
        }
        tx.Commit();
        return Ok(new { verifiedCount = ids.Count });
    }
}
