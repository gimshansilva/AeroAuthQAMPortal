using System.Text.Json;
using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using AeroAuth.Api.Services;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/staff"), Authorize]
public class StaffController(
    IDbConnectionFactory db,
    ICurrentUser me,
    IWebHostEnvironment env,
    NotificationHelper notifications,
    CaaslExpiryWorker expiryWorker) : ControllerBase
{
    private static readonly HashSet<string> AllowedImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp"
    };

    private sealed class StaffScopeTarget
    {
        public int OrganizationId { get; set; }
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
    public async Task<IEnumerable<StaffListItem>> List(
        [FromQuery] int? organizationId,
        [FromQuery] int? stationId,
        [FromQuery] string? stationIds,
        [FromQuery] string? status,
        [FromQuery] string? verificationStatus,
        [FromQuery] int? aircraftTypeId,
        [FromQuery] string? scopeBasis,
        [FromQuery] string? search)
    {
        var parsedStations = string.IsNullOrWhiteSpace(stationIds)
            ? null
            : stationIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => int.TryParse(x, out var id) ? (int?)id : null)
                .Where(x => x.HasValue)
                .Select(x => x!.Value)
                .ToArray();

        using var c = db.Create();
        var rows = await c.QueryAsync<StaffListItem>(Sql.StaffSelect + @"
            WHERE (@OrgId IS NULL OR s.OrganizationId = @OrgId)
              AND (@StationId IS NULL OR s.StationId = @StationId)
              AND (@HasStations = 0 OR s.StationId IN @StationIds)
              AND (@Status IS NULL OR s.ReviewStatus = @Status OR auth.AuthorizationStatus = @Status)
              AND (@Search IS NULL OR s.FullName LIKE '%' + @Search + '%' OR s.StaffNumber LIKE '%' + @Search + '%' OR s.Email LIKE '%' + @Search + '%')
              AND (@AircraftTypeId IS NULL OR EXISTS (
                    SELECT 1 FROM dbo.StaffScope sc
                    WHERE sc.StaffId = s.StaffId AND sc.AircraftTypeId = @AircraftTypeId))
              AND (@ScopeBasis IS NULL OR EXISTS (
                    SELECT 1 FROM dbo.StaffScope sc
                    WHERE sc.StaffId = s.StaffId AND sc.ScopeBasis = @ScopeBasis))
            ORDER BY s.FullName",
            new
            {
                OrgId = me.ScopeOrganization(organizationId),
                StationId = stationId,
                HasStations = parsedStations is { Length: > 0 } ? 1 : 0,
                StationIds = parsedStations ?? Array.Empty<int>(),
                Status = string.IsNullOrWhiteSpace(status) ? null : status,
                Search = string.IsNullOrWhiteSpace(search) ? null : search,
                AircraftTypeId = aircraftTypeId,
                ScopeBasis = string.IsNullOrWhiteSpace(scopeBasis) ? null : scopeBasis
            });

        if (!string.IsNullOrWhiteSpace(verificationStatus))
            rows = rows.Where(r => string.Equals(r.VerificationStatus, verificationStatus, StringComparison.OrdinalIgnoreCase));

        return rows;
    }

    /// <summary>
    /// GA-012: Built-in verification dashboard data showing each organization and its overdue-month count out of 6,
    /// with color-coded delay levels (OnTime / Warning / Elevated / Critical) — no Power BI required.
    /// </summary>
    [HttpGet("verification-dashboard")]
    public async Task<IActionResult> VerificationDashboard([FromQuery] int? organizationId)
    {
        var orgFilter = me.ScopeOrganization(organizationId);
        using var c = db.Create();

        var thresholdRaw = await c.QuerySingleOrDefaultAsync<string?>(
            "SELECT SettingValue FROM dbo.AppSettings WHERE SettingKey = N'Verification.OverdueThresholdDays'");
        var thresholdDays = int.TryParse(thresholdRaw, out var t) && t > 0 ? t : 30;

        var orgs = (await c.QueryAsync<dynamic>(@"
            SELECT o.OrganizationId, o.Name, o.Abbreviation, o.IsActive
            FROM dbo.Organizations o
            WHERE (@OrgId IS NULL OR o.OrganizationId = @OrgId)
            ORDER BY o.Name", new { OrgId = orgFilter })).ToList();

        var now = DateTime.UtcNow;
        var months = Enumerable.Range(0, 6)
            .Select(offset => new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-(5 - offset)))
            .ToList();

        var earliestMonth = months[0];
        var staffRows = (await c.QueryAsync<dynamic>(@"
            SELECT s.StaffId, s.OrganizationId, s.CreatedAt, s.LastVerifiedDate,
                   s.ReviewStatus, s.IsActive, s.IsFrozen
            FROM dbo.Staff s
            WHERE (@OrgId IS NULL OR s.OrganizationId = @OrgId)
              AND s.ReviewStatus = 'Approved' AND s.IsActive = 1 AND s.IsFrozen = 0",
            new { OrgId = orgFilter })).ToList();

        var logRows = (await c.QueryAsync<dynamic>(@"
            SELECT OrganizationId, StaffId, YEAR(VerifiedAt) AS Y, MONTH(VerifiedAt) AS M
            FROM dbo.VerificationLog
            WHERE (@OrgId IS NULL OR OrganizationId = @OrgId)
              AND VerifiedAt >= @Earliest",
            new { OrgId = orgFilter, Earliest = earliestMonth })).ToList();

        var verifiedLookup = logRows
            .GroupBy(r => ((int)r.OrganizationId, (int)r.Y, (int)r.M))
            .ToDictionary(g => g.Key, g => g.Select(x => (int)x.StaffId).Distinct().ToHashSet());

        var result = new List<object>();
        foreach (var org in orgs)
        {
            int orgId = (int)org.OrganizationId;
            var orgStaff = staffRows.Where(s => (int)s.OrganizationId == orgId).ToList();
            var totalStaff = orgStaff.Count;
            var currentVerified = orgStaff.Count(s =>
                s.LastVerifiedDate != null &&
                (DateTime.UtcNow.Date - ((DateTime)s.LastVerifiedDate).Date).TotalDays <= thresholdDays);
            var currentOverdue = totalStaff - currentVerified;

            var breakdown = new List<object>();
            var overdueMonths = 0;
            foreach (var monthStart in months)
            {
                var monthEnd = monthStart.AddMonths(1).AddDays(-1);
                var eligibleStaff = orgStaff.Where(s => ((DateTime)s.CreatedAt).Date <= monthEnd).ToList();
                var expectedCount = eligibleStaff.Count;
                verifiedLookup.TryGetValue((orgId, monthStart.Year, monthStart.Month), out var verifiedSet);
                var verifiedCount = expectedCount == 0
                    ? 0
                    : eligibleStaff.Count(s =>
                        (verifiedSet != null && verifiedSet.Contains((int)s.StaffId))
                        || (s.LastVerifiedDate != null && ((DateTime)s.LastVerifiedDate).Year == monthStart.Year && ((DateTime)s.LastVerifiedDate).Month == monthStart.Month));

                // A month is overdue if there were eligible staff and not all were verified during that month.
                var isOverdue = expectedCount > 0 && verifiedCount < expectedCount;
                if (isOverdue) overdueMonths++;

                breakdown.Add(new
                {
                    month = monthStart.ToString("yyyy-MM"),
                    label = monthStart.ToString("MMM yy"),
                    expectedCount,
                    verifiedCount,
                    isOverdue
                });
            }

            var delayLevel = overdueMonths switch
            {
                0 => "OnTime",
                <= 2 => "Warning",
                <= 4 => "Elevated",
                _ => "Critical"
            };

            result.Add(new
            {
                organizationId = orgId,
                organizationName = (string)org.Name,
                abbreviation = (string)org.Abbreviation,
                totalStaff,
                verifiedStaff = currentVerified,
                overdueStaff = currentOverdue,
                overdueMonths,
                maxMonths = 6,
                delayLevel,
                monthlyBreakdown = breakdown
            });
        }

        return Ok(new
        {
            thresholdDays,
            generatedAtUtc = DateTime.UtcNow,
            organizations = result.OrderByDescending(x => ((dynamic)x).overdueMonths).ThenBy(x => ((dynamic)x).organizationName)
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var staff = await c.QuerySingleOrDefaultAsync<StaffListItem>(
            Sql.StaffSelect + " WHERE s.StaffId = @id AND (@org IS NULL OR s.OrganizationId = @org)", new { id, org });
        if (staff is null) return NotFound();

        var aml = await c.QueryAsync(@"
            SELECT a.StaffAmlId, a.NaaId, n.Code AS NaaCode, a.AmlNumber, a.IssueDate, a.ExpiryDate
            FROM dbo.StaffAml a JOIN dbo.IssuingNaas n ON n.NaaId = a.NaaId WHERE a.StaffId = @id
            ORDER BY a.StaffAmlId", new { id });
        var scope = await c.QueryAsync(@"
            SELECT sc.ScopeId, sc.AircraftTypeId, t.Name AS AircraftType, sc.ScopeBasis, sc.StaffAmlId, nn.Code AS BackingNaa,
                   sc.Category, sc.Level, sc.Location, sc.EffectiveFrom, sc.EffectiveTo, sc.ReviewStatus
            FROM dbo.StaffScope sc
            JOIN dbo.AircraftTypes t ON t.AircraftTypeId = sc.AircraftTypeId
            LEFT JOIN dbo.IssuingNaas nn ON nn.NaaId = sc.BackingNaaId
            WHERE sc.StaffId = @id ORDER BY t.Name, sc.Category", new { id });
        var documents = await c.QueryAsync(@"
            SELECT d.DocumentArchiveId, d.DocumentType, d.ReferenceNumber, d.ModuleType,
                   d.FilePath, d.Status, d.IssuedAt, d.ReplacedByReference, d.Reason
            FROM dbo.DocumentArchive d
            WHERE d.StaffId = @id AND (@org IS NULL OR d.OrganizationId = @org)
            ORDER BY d.IssuedAt DESC, d.DocumentArchiveId DESC", new { id, org });

        return Ok(new { staff, aml, scope, documents });
    }

    /// <summary>Adds a staff member with licenses, scope, signature and stamp. Saved as Pending until Admin QA approves.</summary>
    [HttpPost, Authorize(Roles = "AdminQA,ExternalAMO")]
    public async Task<IActionResult> Create(CreateStaffRequest r)
    {
        var org = me.IsAmo ? me.OrganizationId : r.OrganizationId;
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

        var staffId = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.Staff (OrganizationId, StationId, StaffNumber, FullName, Email, Phone, JobTitle,
                              StampNumber, SignaturePath, StampPath, CreatedByUserId)
            OUTPUT INSERTED.StaffId
            VALUES (@org, @StationId, @StaffNumber, @FullName, @Email, @Phone, @JobTitle,
                    @StampNumber, @SignaturePath, @StampPath, @UserId)",
            new
            {
                org, r.StationId, r.StaffNumber, r.FullName, r.Email, r.Phone, r.JobTitle,
                r.StampNumber, r.SignaturePath, r.StampPath, UserId = me.UserId
            }, tx);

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

        await c.ExecuteAsync(@"
            INSERT dbo.AuditLog (UserId, OrganizationId, ActionType, EntityType, EntityId, Description)
            VALUES (@UserId, @org, 'StaffCreated', 'Staff', @StaffIdText, @Desc)",
            new { UserId = me.UserId, org, StaffIdText = staffId.ToString(), Desc = $"Staff {r.FullName} ({r.StaffNumber}) submitted for QA review." }, tx);

        tx.Commit();

        await notifications.NotifyInternalQaAsync(
            "ReviewSubmitted",
            $"Pending staff submission: {r.FullName}",
            $"Staff record {r.FullName} ({r.StaffNumber}) is awaiting Admin QA review.",
            "Staff", staffId.ToString());

        return CreatedAtAction(nameof(Get), new { id = staffId }, new { staffId, reviewStatus = "Pending" });
    }

    /// <summary>
    /// GA-010 & GA-026: Edit staff record accessible to Admin QA and authorized External AMOs (own organization only).
    /// </summary>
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
        if (me.IsAmo && r.IsActive.HasValue && r.IsActive.Value != before.IsActive)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "Only Admin QA can activate or deactivate a staff record." });

        var targetStationId = r.StationId ?? before.StationId;
        if (targetStationId != before.StationId)
        {
            var stationOk = await c.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.Stations WHERE StationId = @targetStationId AND OrganizationId = @OrgId",
                new { targetStationId, OrgId = before.OrganizationId }, tx);
            if (stationOk == 0)
                return BadRequest(new { error = "The selected station does not belong to this staff member's organization." });
        }

        var after = new
        {
            FullName = string.IsNullOrWhiteSpace(r.FullName) ? before.FullName : r.FullName.Trim(),
            Email = r.Email ?? before.Email,
            Phone = r.Phone ?? before.Phone,
            JobTitle = r.JobTitle ?? before.JobTitle,
            StationId = targetStationId,
            StampNumber = r.StampNumber ?? before.StampNumber,
            SignaturePath = r.SignaturePath ?? before.SignaturePath,
            StampPath = r.StampPath ?? before.StampPath,
            IsActive = me.IsAdmin ? (r.IsActive ?? before.IsActive) : before.IsActive,
            IsTrainer = before.IsTrainer
        };

        await c.ExecuteAsync(@"
            UPDATE dbo.Staff
            SET FullName = @FullName, Email = @Email, Phone = @Phone, JobTitle = @JobTitle,
                StationId = @StationId, StampNumber = @StampNumber,
                SignaturePath = @SignaturePath, StampPath = @StampPath,
                IsActive = @IsActive, IsTrainer = @IsTrainer, UpdatedAt = SYSUTCDATETIME()
            WHERE StaffId = @id",
            new
            {
                after.FullName, after.Email, after.Phone, after.JobTitle, after.StationId,
                after.StampNumber, after.SignaturePath, after.StampPath,
                after.IsActive, after.IsTrainer, id
            }, tx);

        await c.ExecuteAsync(@"
            INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, TargetTable, TargetKey, OldValue, NewValue, Notes)
            VALUES (@UserId, 'DirectEdit', @id, 'Staff', @IdText, @Old, @New, @Notes)",
            new
            {
                UserId = me.UserId,
                id,
                IdText = id.ToString(),
                Notes = r.Notes ?? (me.IsAmo ? "Edited by authorized AMO user" : "Edited by Admin QA"),
                Old = JsonSerializer.Serialize(new { before.FullName, before.Email, before.Phone, before.JobTitle, before.StationId, before.StampNumber, before.SignaturePath, before.StampPath, before.IsActive }),
                New = JsonSerializer.Serialize(after)
            }, tx);

        tx.Commit();
        return NoContent();
    }

    /// <summary>GA-008: Upload or replace staff signature image separately.</summary>
    [HttpPost("{id:int}/signature"), Authorize(Roles = "AdminQA,ExternalAMO")]
    [RequestSizeLimit(5_242_880)]
    public async Task<IActionResult> UploadSignature(int id, IFormFile file) =>
        await UploadStaffImageAsync(id, file, isSignature: true);

    /// <summary>GA-008: Upload or replace staff stamp specimen image separately.</summary>
    [HttpPost("{id:int}/stamp"), Authorize(Roles = "AdminQA,ExternalAMO")]
    [RequestSizeLimit(5_242_880)]
    public async Task<IActionResult> UploadStamp(int id, IFormFile file) =>
        await UploadStaffImageAsync(id, file, isSignature: false);

    [HttpGet("{id:int}/signature")]
    public async Task<IActionResult> GetSignature(int id) => await ServeStaffImageAsync(id, isSignature: true);

    [HttpGet("{id:int}/stamp")]
    public async Task<IActionResult> GetStamp(int id) => await ServeStaffImageAsync(id, isSignature: false);

    private async Task<IActionResult> UploadStaffImageAsync(int id, IFormFile file, bool isSignature)
    {
        if (file is null || file.Length == 0) return BadRequest(new { error = "Select an image file." });
        var ext = Path.GetExtension(file.FileName);
        if (!AllowedImageExts.Contains(ext)) return BadRequest(new { error = "Only PNG, JPG, JPEG or WEBP images are allowed." });

        using var c = db.Create();
        var staff = await c.QuerySingleOrDefaultAsync<dynamic>(
            "SELECT StaffId, OrganizationId FROM dbo.Staff WHERE StaffId = @id", new { id });
        if (staff is null) return NotFound();
        if (me.IsAmo && (int)staff.OrganizationId != me.OrganizationId) return NotFound();

        var folder = isSignature ? "signatures" : "stamps";
        var dir = Path.Combine(env.ContentRootPath, "wwwroot", "uploads", folder, id.ToString());
        Directory.CreateDirectory(dir);
        var fileName = $"{(isSignature ? "signature" : "stamp")}_{DateTime.UtcNow:yyyyMMddHHmmssfff}{ext}";
        var fullPath = Path.Combine(dir, fileName);
        await using (var stream = System.IO.File.Create(fullPath))
            await file.CopyToAsync(stream);

        var relPath = $"/uploads/{folder}/{id}/{fileName}";
        var col = isSignature ? "SignaturePath" : "StampPath";
        await c.ExecuteAsync($"UPDATE dbo.Staff SET {col} = @relPath, UpdatedAt = SYSUTCDATETIME() WHERE StaffId = @id",
            new { relPath, id });
        await c.ExecuteAsync(@"
            INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, TargetTable, TargetKey, NewValue, Notes)
            VALUES (@UserId, 'DirectEdit', @id, 'Staff', @IdText, @NewValue, @Notes)",
            new
            {
                me.UserId, id, IdText = id.ToString(),
                NewValue = JsonSerializer.Serialize(new { field = col, path = relPath }),
                Notes = isSignature ? "Staff signature image uploaded" : "Staff stamp specimen image uploaded"
            });

        return Ok(new { staffId = id, path = relPath });
    }

    private async Task<IActionResult> ServeStaffImageAsync(int id, bool isSignature)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var col = isSignature ? "SignaturePath" : "StampPath";
        var relPath = await c.QuerySingleOrDefaultAsync<string?>(
            $"SELECT {col} FROM dbo.Staff WHERE StaffId = @id AND (@org IS NULL OR OrganizationId = @org)",
            new { id, org });
        if (string.IsNullOrWhiteSpace(relPath)) return NotFound();

        var wwwroot = Path.GetFullPath(Path.Combine(env.ContentRootPath, "wwwroot"));
        var full = Path.GetFullPath(Path.Combine(wwwroot, relPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(wwwroot, StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(full))
            return NotFound();

        var contentType = Path.GetExtension(full).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            _ => "image/png"
        };
        return PhysicalFile(full, contentType);
    }

    /// <summary>GA-009: Add an additional AML licence record to an existing staff member.</summary>
    [HttpPost("{id:int}/aml"), Authorize(Roles = "AdminQA,ExternalAMO")]
    public async Task<IActionResult> AddAml(int id, AmlInput r)
    {
        using var c = db.Create();
        var staff = await c.QuerySingleOrDefaultAsync<StaffScopeTarget>(
            "SELECT OrganizationId, ReviewStatus, IsActive, IsFrozen FROM dbo.Staff WHERE StaffId = @id", new { id });
        if (staff is null) return NotFound();
        if (me.IsAmo && staff.OrganizationId != me.OrganizationId) return NotFound();

        var naaOk = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.IssuingNaas WHERE NaaId = @NaaId AND IsActive = 1", new { r.NaaId });
        if (naaOk == 0) return BadRequest(new { error = "Unknown or inactive issuing authority." });

        var amlId = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.StaffAml (StaffId, NaaId, AmlNumber, IssueDate, ExpiryDate)
            OUTPUT INSERTED.StaffAmlId
            VALUES (@id, @NaaId, @AmlNumber, @IssueDate, @ExpiryDate)",
            new { id, r.NaaId, r.AmlNumber, r.IssueDate, r.ExpiryDate });

        await c.ExecuteAsync(@"
            INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, TargetTable, TargetKey, NewValue, Notes)
            VALUES (@UserId, 'DirectEdit', @id, 'StaffAml', @AmlIdText, @NewValue, 'AML licence added')",
            new { me.UserId, id, AmlIdText = amlId.ToString(), NewValue = JsonSerializer.Serialize(r) });

        return Ok(new { staffAmlId = amlId });
    }

    /// <summary>
    /// Adds a scope record (Approved immediately for Admin QA, or Pending QA review for External AMO own org).
    /// </summary>
    [HttpPost("{id:int}/scope"), Authorize(Roles = "AdminQA,ExternalAMO")]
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
        if (me.IsAdmin && string.IsNullOrWhiteSpace(r.Notes))
            return BadRequest(new { error = "An audit note is required." });

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();

        var staff = await c.QuerySingleOrDefaultAsync<StaffScopeTarget>(
            "SELECT OrganizationId, ReviewStatus, IsActive, IsFrozen FROM dbo.Staff WHERE StaffId = @id",
            new { id }, tx);
        if (staff is null) return NotFound();
        if (me.IsAmo && staff.OrganizationId != me.OrganizationId) return NotFound();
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

        var initialStatus = me.IsAdmin ? "Approved" : "Pending";
        var scopeId = await c.ExecuteScalarAsync<int>(@"
            INSERT dbo.StaffScope
                (StaffId, AircraftTypeId, ScopeBasis, StaffAmlId, BackingNaaId, Category, Level, Location,
                 EffectiveFrom, EffectiveTo, ReviewStatus, ReviewedByUserId, ReviewedAt, CreatedByUserId)
            OUTPUT INSERTED.ScopeId
            SELECT @id, @AircraftTypeId, @ScopeBasis, a.StaffAmlId, a.NaaId, @Category, @Level, @Location,
                   @EffectiveFrom, @EffectiveTo, @initialStatus,
                   CASE WHEN @initialStatus = 'Approved' THEN @UserId ELSE NULL END,
                   CASE WHEN @initialStatus = 'Approved' THEN SYSUTCDATETIME() ELSE NULL END,
                   @UserId
            FROM dbo.Staff s
            LEFT JOIN dbo.StaffAml a ON a.StaffAmlId = @StaffAmlId AND a.StaffId = @id
            WHERE s.StaffId = @id",
            new
            {
                id, r.AircraftTypeId, r.ScopeBasis, r.StaffAmlId, r.Category, r.Level, r.Location,
                r.EffectiveFrom, r.EffectiveTo, initialStatus, UserId = me.UserId
            }, tx);

        await c.ExecuteAsync(@"
            INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, TargetTable, TargetKey, NewValue, Notes)
            VALUES (@UserId, @ActionType, @id, 'StaffScope', @ScopeId, @NewValue, @Notes)",
            new
            {
                UserId = me.UserId,
                ActionType = me.IsAdmin ? "Override" : "DirectEdit",
                id, ScopeId = scopeId.ToString(),
                Notes = r.Notes ?? "Scope submitted by AMO for QA review",
                NewValue = JsonSerializer.Serialize(new
                {
                    r.AircraftTypeId, r.ScopeBasis, r.StaffAmlId, r.Category, r.Level,
                    r.Location, r.EffectiveFrom, r.EffectiveTo, reviewStatus = initialStatus
                })
            }, tx);

        tx.Commit();

        if (initialStatus == "Pending")
        {
            await notifications.NotifyInternalQaAsync(
                "ReviewSubmitted",
                $"Pending scope addition for staff #{id}",
                $"A new {r.ScopeBasis} scope ({r.Category}/{r.Level}) was submitted and is awaiting QA review.",
                "StaffScope", scopeId.ToString());
        }

        return Ok(new { scopeId, reviewStatus = initialStatus });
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
            VALUES (@UserId, 'Override', @id, 'StaffScope', @ScopeIdText, @OldValue, @NewValue, @Notes)",
            new
            {
                UserId = me.UserId, id, ScopeIdText = scopeId.ToString(), r.Notes,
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
        await c.ExecuteAsync(@"
            INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, TargetTable, TargetKey, Notes)
            VALUES (@UserId, 'StaffVerified', @id, 'Staff', @IdText, 'Individual staff verification recorded.')",
            new { me.UserId, id, IdText = id.ToString() }, tx);
        tx.Commit();
        return Ok(new { staffId = id, lastVerifiedDate = DateTime.UtcNow.Date, verificationStatus = "Verified" });
    }

    /// <summary>
    /// GA-021: Verify All verifies every staff record currently displayed on screen (when staffIds are passed)
    /// or all eligible approved active staff in scope, through one confirmed action.
    /// </summary>
    [HttpPost("verify-all"), Authorize(Roles = "ExternalAMO,AdminQA")]
    public async Task<IActionResult> VerifyAll([FromBody] VerifyAllRequest? request, [FromQuery] int? organizationId)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var orgId = me.ScopeOrganization(request?.OrganizationId ?? organizationId);
        var staffIds = request?.StaffIds?.Distinct().ToArray();

        var ids = (await c.QueryAsync<int>(@"
            SELECT StaffId FROM dbo.Staff
            WHERE (@OrgId IS NULL OR OrganizationId = @OrgId)
              AND (@HasIds = 0 OR StaffId IN @StaffIds)
              AND ReviewStatus = 'Approved' AND IsActive = 1",
            new
            {
                OrgId = orgId,
                HasIds = staffIds is { Length: > 0 } ? 1 : 0,
                StaffIds = staffIds ?? Array.Empty<int>()
            }, tx)).ToList();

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

        if (ids.Count > 0)
        {
            await c.ExecuteAsync(@"
                INSERT dbo.AdminActionsLog (UserId, ActionType, TargetTable, Notes)
                VALUES (@UserId, 'StaffVerified', 'Staff', @Notes)",
                new { me.UserId, Notes = $"Bulk verified {ids.Count} displayed staff record(s)." }, tx);
        }

        tx.Commit();
        return Ok(new { verifiedCount = ids.Count });
    }

    /// <summary>GA-022: Manually trigger the overdue staff verification check and send AMO notifications.</summary>
    [HttpPost("run-overdue-check"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> RunOverdueCheck(CancellationToken ct)
    {
        var count = await expiryWorker.RunVerificationOverdueCheckAsync(ct);
        return Ok(new { overdueStaffCount = count });
    }
}
