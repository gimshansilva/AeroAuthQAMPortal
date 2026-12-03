using AeroAuth.Api.Data;
using Dapper;

namespace AeroAuth.Api.Services;

/// <summary>
/// Scheduled CAASL expiry processing. Runs once a day at ExpiryWorker:UtcHour. If the app was down at that
/// time, the next run catches up because it works from dates and the LastReminderSentAt / StopWorkNotifiedAt
/// columns, not from "today only".
/// </summary>
public class CaaslExpiryWorker(IDbConnectionFactory db, INotifier notifier, IConfiguration cfg, ILogger<CaaslExpiryWorker> log)
    : BackgroundService
{
    private class Due
    {
        public int ApprovalId { get; set; }
        public string ReferenceNumber { get; set; } = "";
        public DateTime ValidTo { get; set; }
        public int DaysRemaining { get; set; }
        public string Organization { get; set; } = "";
        public string? ContactEmail { get; set; }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var hour = cfg.GetValue("ExpiryWorker:UtcHour", 2);
        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;
            var next = now.Date.AddHours(hour);
            if (next <= now) next = next.AddDays(1);
            try { await Task.Delay(next - now, ct); } catch (TaskCanceledException) { break; }

            try { await RunOnceAsync(ct); }
            catch (Exception ex) { log.LogError(ex, "CAASL expiry run failed. It will be retried at the next scheduled run."); }
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        var window = cfg.GetValue("ExpiryWorker:ReminderWindowDays", 90);
        var repeat = cfg.GetValue("ExpiryWorker:ReminderRepeatDays", 7);
        using var c = db.Create();

        const string baseSql = @"
            SELECT a.ApprovalId, a.ReferenceNumber, a.ValidTo, o.Name AS Organization, o.QualityContactEmail AS ContactEmail,
                   DATEDIFF(day, CAST(SYSUTCDATETIME() AS date), a.ValidTo) AS DaysRemaining
            FROM dbo.CaaslApprovals a JOIN dbo.Organizations o ON o.OrganizationId = a.OrganizationId
            WHERE a.Status = 'Active' AND ";

        var reminders = await c.QueryAsync<Due>(baseSql + @"
            a.ValidTo >= CAST(SYSUTCDATETIME() AS date)
            AND DATEDIFF(day, CAST(SYSUTCDATETIME() AS date), a.ValidTo) <= @window
            AND (a.LastReminderSentAt IS NULL OR a.LastReminderSentAt < DATEADD(day, -@repeat, SYSUTCDATETIME()))",
            new { window, repeat });

        foreach (var d in reminders)
        {
            if (!string.IsNullOrWhiteSpace(d.ContactEmail))
                await notifier.SendAsync(d.ContactEmail, $"CAASL approval {d.ReferenceNumber} expires in {d.DaysRemaining} days",
                    $"The CAASL approval {d.ReferenceNumber} for {d.Organization} is valid to {d.ValidTo:yyyy-MM-dd}.", ct);
            await c.ExecuteAsync("UPDATE dbo.CaaslApprovals SET LastReminderSentAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME() WHERE ApprovalId = @ApprovalId", d);
        }

        var expired = await c.QueryAsync<Due>(baseSql + @"
            a.ValidTo < CAST(SYSUTCDATETIME() AS date) AND a.StopWorkNotifiedAt IS NULL");

        foreach (var d in expired)
        {
            if (!string.IsNullOrWhiteSpace(d.ContactEmail))
                await notifier.SendAsync(d.ContactEmail, $"STOP WORK: CAASL approval {d.ReferenceNumber} has expired",
                    $"The CAASL approval {d.ReferenceNumber} for {d.Organization} expired on {d.ValidTo:yyyy-MM-dd}. Certification activity must stop until it is renewed.", ct);
            await c.ExecuteAsync("UPDATE dbo.CaaslApprovals SET StopWorkNotifiedAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME() WHERE ApprovalId = @ApprovalId", d);
        }

        log.LogInformation("CAASL expiry run done: {R} reminders, {S} stop-work notices.", reminders.Count(), expired.Count());
    }
}
