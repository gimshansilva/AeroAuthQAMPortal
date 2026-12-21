using AeroAuth.Api.Data;
using Dapper;

namespace AeroAuth.Api.Services;

/// <summary>
/// Scheduled CAASL expiry & staff verification overdue processing.
/// - CAASL Stop-Work Notice fires 7 days (Expiry.StopWorkGraceDays) after ValidTo if no renewal exists,
///   sent to QM Contact + Internal QA Users as an INFORMATIONAL pending action (never auto-freezes/blocks records).
/// - Staff verification overdue check marks/notifies relevant AMOs when LastVerifiedDate exceeds the configured threshold (30 days).
/// </summary>
public class CaaslExpiryWorker(
    IDbConnectionFactory db,
    INotifier notifier,
    NotificationHelper notifications,
    IConfiguration cfg,
    ILogger<CaaslExpiryWorker> log)
    : BackgroundService
{
    private class Due
    {
        public int ApprovalId { get; set; }
        public int OrganizationId { get; set; }
        public string ReferenceNumber { get; set; } = "";
        public DateTime ValidTo { get; set; }
        public int DaysRemaining { get; set; }
        public string Organization { get; set; } = "";
        public string? ContactEmail { get; set; }
    }

    private class OverdueStaffRow
    {
        public int StaffId { get; set; }
        public int OrganizationId { get; set; }
        public string OrganizationAbbreviation { get; set; } = "";
        public string FullName { get; set; } = "";
        public string StaffNumber { get; set; } = "";
        public DateTime? LastVerifiedDate { get; set; }
        public int ThresholdDays { get; set; }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Catch up shortly after startup
        try { await Task.Delay(TimeSpan.FromSeconds(10), ct); await RunAllChecksAsync(ct); }
        catch (TaskCanceledException) { return; }
        catch (Exception ex) { log.LogWarning(ex, "Initial expiry/overdue check skipped or failed."); }

        var hour = cfg.GetValue("ExpiryWorker:UtcHour", 2);
        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;
            var next = now.Date.AddHours(hour);
            if (next <= now) next = next.AddDays(1);
            try { await Task.Delay(next - now, ct); } catch (TaskCanceledException) { break; }

            try { await RunAllChecksAsync(ct); }
            catch (Exception ex) { log.LogError(ex, "Scheduled expiry/overdue run failed. Will retry at next run."); }
        }
    }

    public async Task<(int Reminders, int StopWorkNotices, int OverdueStaffNotifications)> RunAllChecksAsync(CancellationToken ct = default)
    {
        var (reminders, stopWork) = await RunOnceAsync(ct);
        var overdue = await RunVerificationOverdueCheckAsync(ct);
        return (reminders, stopWork, overdue);
    }

    public async Task<(int Reminders, int StopWorkNotices)> RunOnceAsync(CancellationToken ct = default)
    {
        using var c = db.Create();
        var window = await GetSettingIntAsync(c, "Expiry.CaaslReminderWindowDays", cfg.GetValue("ExpiryWorker:ReminderWindowDays", 90));
        var repeat = await GetSettingIntAsync(c, "Expiry.ReminderRepeatDays", cfg.GetValue("ExpiryWorker:ReminderRepeatDays", 7));
        var graceDays = await GetSettingIntAsync(c, "Expiry.StopWorkGraceDays", cfg.GetValue("ExpiryWorker:StopWorkGraceDays", 7));

        const string baseSql = @"
            SELECT a.ApprovalId, a.OrganizationId, a.ReferenceNumber, a.ValidTo,
                   o.Name AS Organization, o.QualityContactEmail AS ContactEmail,
                   DATEDIFF(day, CAST(SYSUTCDATETIME() AS date), a.ValidTo) AS DaysRemaining
            FROM dbo.CaaslApprovals a
            JOIN dbo.Organizations o ON o.OrganizationId = a.OrganizationId
            WHERE a.Status = 'Active' AND ";

        var reminders = (await c.QueryAsync<Due>(baseSql + @"
            a.ValidTo >= CAST(SYSUTCDATETIME() AS date)
            AND DATEDIFF(day, CAST(SYSUTCDATETIME() AS date), a.ValidTo) <= @window
            AND (a.LastReminderSentAt IS NULL OR a.LastReminderSentAt < DATEADD(day, -@repeat, SYSUTCDATETIME()))",
            new { window, repeat })).ToList();

        foreach (var d in reminders)
        {
            var title = $"CAASL approval {d.ReferenceNumber} expires in {d.DaysRemaining} days";
            var msg = $"CAASL approval {d.ReferenceNumber} for {d.Organization} is valid until {d.ValidTo:yyyy-MM-dd}. Please arrange renewal.";
            if (!string.IsNullOrWhiteSpace(d.ContactEmail))
                await notifier.SendAsync(d.ContactEmail, title, msg, ct);
            await notifications.NotifyOrganizationAmosAsync(
                d.OrganizationId, "CaaslExpiring", title, msg, "CaaslApproval", d.ApprovalId.ToString(),
                $"caasl-rem:{d.ApprovalId}:{DateTime.UtcNow:yyyy-MM-dd}", sendEmail: false, ct: ct);
            await c.ExecuteAsync(
                "UPDATE dbo.CaaslApprovals SET LastReminderSentAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME() WHERE ApprovalId = @ApprovalId", d);
        }

        // GA-014: 1 week (graceDays = 7) after ValidTo, if no renewal approval with a later ValidTo exists,
        // send Stop-Work Notice to QM Contact + Internal QA Users as an informational pending action.
        // Do NOT automatically freeze or block any staff or organization records!
        var expired = (await c.QueryAsync<Due>(baseSql + @"
            DATEADD(day, @graceDays, a.ValidTo) <= CAST(SYSUTCDATETIME() AS date)
            AND a.StopWorkNotifiedAt IS NULL
            AND NOT EXISTS (
                SELECT 1 FROM dbo.CaaslApprovals newer
                WHERE newer.OrganizationId = a.OrganizationId
                  AND newer.Status = 'Active'
                  AND newer.ValidTo > a.ValidTo
            )", new { graceDays })).ToList();

        foreach (var d in expired)
        {
            var title = $"STOP-WORK NOTICE (Pending Action): {d.ReferenceNumber} ({d.Organization})";
            var msg = $"CAASL approval {d.ReferenceNumber} for {d.Organization} expired on {d.ValidTo:yyyy-MM-dd} (more than {graceDays} days ago with no renewal recorded). " +
                      $"This is an informational pending action for QM Contact and Internal QA. Records are NOT automatically frozen or blocked.";

            if (!string.IsNullOrWhiteSpace(d.ContactEmail))
                await notifier.SendAsync(d.ContactEmail, title, msg, ct);

            await notifications.NotifyOrganizationAmosAsync(
                d.OrganizationId, "StopWorkNotice", title, msg, "CaaslApproval", d.ApprovalId.ToString(),
                $"stopwork:{d.ApprovalId}", sendEmail: true, ct: ct);

            await notifications.NotifyInternalQaAsync(
                "StopWorkNotice", title, msg, "CaaslApproval", d.ApprovalId.ToString(),
                $"stopwork:{d.ApprovalId}", sendEmail: true, ct: ct);

            await c.ExecuteAsync(
                "UPDATE dbo.CaaslApprovals SET StopWorkNotifiedAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME() WHERE ApprovalId = @ApprovalId", d);
        }

        log.LogInformation("CAASL expiry run done: {R} reminders, {S} stop-work notices.", reminders.Count, expired.Count);
        return (reminders.Count, expired.Count);
    }

    public async Task<int> RunVerificationOverdueCheckAsync(CancellationToken ct = default)
    {
        using var c = db.Create();
        var threshold = await GetSettingIntAsync(c, "Verification.OverdueThresholdDays", 30);

        var overdueRows = (await c.QueryAsync<OverdueStaffRow>(@"
            SELECT s.StaffId, s.OrganizationId, o.Abbreviation AS OrganizationAbbreviation,
                   s.FullName, s.StaffNumber, s.LastVerifiedDate,
                   @threshold AS ThresholdDays
            FROM dbo.Staff s
            JOIN dbo.Organizations o ON o.OrganizationId = s.OrganizationId
            WHERE s.ReviewStatus = 'Approved' AND s.IsActive = 1 AND s.IsFrozen = 0
              AND (s.LastVerifiedDate IS NULL
                   OR DATEDIFF(day, s.LastVerifiedDate, CAST(SYSUTCDATETIME() AS date)) > @threshold)",
            new { threshold })).ToList();

        var monthKey = DateTime.UtcNow.ToString("yyyy-MM");
        var notifiedOrgs = new Dictionary<int, List<OverdueStaffRow>>();
        foreach (var row in overdueRows)
        {
            if (!notifiedOrgs.TryGetValue(row.OrganizationId, out var list))
                notifiedOrgs[row.OrganizationId] = list = new();
            list.Add(row);
        }

        var count = 0;
        foreach (var (orgId, rows) in notifiedOrgs)
        {
            var abbr = rows[0].OrganizationAbbreviation;
            var names = string.Join(", ", rows.Take(5).Select(r => r.FullName));
            var more = rows.Count > 5 ? $" and {rows.Count - 5} more" : "";
            var title = $"Staff verification overdue ({rows.Count} staff) — {abbr}";
            var msg = $"{rows.Count} certifying staff member(s) in {abbr} have exceeded the {threshold}-day verification threshold: {names}{more}. Please verify them in Certifying Staff.";
            await notifications.NotifyOrganizationAmosAsync(
                orgId, "StaffVerificationOverdue", title, msg, "Organization", orgId.ToString(),
                $"overdue-org:{orgId}:{monthKey}", sendEmail: true, ct: ct);
            count += rows.Count;
        }

        log.LogInformation("Staff verification overdue check done: {Count} overdue staff across {Orgs} organization(s).", count, notifiedOrgs.Count);
        return count;
    }

    private static async Task<int> GetSettingIntAsync(System.Data.IDbConnection c, string key, int fallback)
    {
        var raw = await c.QuerySingleOrDefaultAsync<string?>(
            "SELECT SettingValue FROM dbo.AppSettings WHERE SettingKey = @key", new { key });
        return int.TryParse(raw, out var val) && val >= 0 ? val : fallback;
    }
}
