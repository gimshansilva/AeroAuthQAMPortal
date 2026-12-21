using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using AeroAuth.Api.Services;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/documents"), Authorize]
public class DocumentsController(
    IDbConnectionFactory db,
    ICurrentUser me,
    IWebHostEnvironment env,
    PdfDocumentService pdf,
    INotifier notifier) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int? staffId,
        [FromQuery] int? sessionId,
        [FromQuery] string? documentType,
        [FromQuery] string? status,
        [FromQuery] string? search)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var rows = await c.QueryAsync(@"
            SELECT d.DocumentArchiveId, d.DocumentType, d.ReferenceNumber, d.ModuleType,
                   d.OrganizationId, o.Abbreviation AS OrganizationAbbreviation,
                   d.StaffId, s.FullName AS StaffName, s.StaffNumber,
                   d.SessionId, d.AttendeeId, d.SessionModuleId,
                   d.FilePath, d.Status, d.IssuedAt, d.ReplacedByReference, d.Reason,
                   u.DisplayName AS IssuedByName
            FROM dbo.DocumentArchive d
            LEFT JOIN dbo.Organizations o ON o.OrganizationId = d.OrganizationId
            LEFT JOIN dbo.Staff s ON s.StaffId = d.StaffId
            LEFT JOIN dbo.Users u ON u.UserId = d.IssuedByUserId
            WHERE (@OrgId IS NULL OR d.OrganizationId = @OrgId)
              AND (@StaffId IS NULL OR d.StaffId = @StaffId)
              AND (@SessionId IS NULL OR d.SessionId = @SessionId)
              AND (@DocumentType IS NULL OR d.DocumentType = @DocumentType)
              AND (@Status IS NULL OR d.Status = @Status)
              AND (@Search IS NULL OR d.ReferenceNumber LIKE '%' + @Search + '%' OR s.FullName LIKE '%' + @Search + '%' OR s.StaffNumber LIKE '%' + @Search + '%')
            ORDER BY d.IssuedAt DESC, d.DocumentArchiveId DESC",
            new
            {
                OrgId = org,
                StaffId = staffId,
                SessionId = sessionId,
                DocumentType = string.IsNullOrWhiteSpace(documentType) ? null : documentType,
                Status = string.IsNullOrWhiteSpace(status) ? null : status,
                Search = string.IsNullOrWhiteSpace(search) ? null : search
            });
        return Ok(rows);
    }

    /// <summary>
    /// GA-007 & GA-023: Exact issued PDF accessible from both AMO and QA views with identical reference number & content.
    /// </summary>
    [HttpGet("{id:long}/open")]
    public async Task<IActionResult> Open(long id, [FromQuery] bool download = false)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var doc = await c.QuerySingleOrDefaultAsync<dynamic>(@"
            SELECT d.DocumentArchiveId, d.DocumentType, d.ReferenceNumber, d.FilePath, d.Status
            FROM dbo.DocumentArchive d
            WHERE d.DocumentArchiveId = @id AND (@OrgId IS NULL OR d.OrganizationId = @OrgId)",
            new { id, OrgId = org });
        if (doc is null) return NotFound();

        var file = (string?)doc.FilePath;
        if (string.IsNullOrWhiteSpace(file)) return NotFound();

        var docsRoot = Path.GetFullPath(Path.Combine(env.ContentRootPath, "wwwroot", "documents"));
        var fullPath = Path.GetFullPath(Path.Combine(env.ContentRootPath, "wwwroot", file.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(docsRoot, StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(fullPath))
            return NotFound();

        var bytes = await System.IO.File.ReadAllBytesAsync(fullPath);
        var downloadName = Path.GetFileName(fullPath);
        Response.Headers.ContentDisposition = download
            ? $"attachment; filename=\"{downloadName}\""
            : $"inline; filename=\"{downloadName}\"";
        return File(bytes, "application/pdf");
    }

    [HttpGet("{id:long}/actions"), Authorize(Policy = "Internal")]
    public async Task<IActionResult> Actions(long id)
    {
        using var c = db.Create();
        return Ok(await c.QueryAsync(@"
            SELECT a.DocumentActionId, a.ActionType, a.Reason, a.PerformedAt, u.DisplayName AS PerformedBy
            FROM dbo.DocumentActions a
            JOIN dbo.Users u ON u.UserId = a.PerformedByUserId
            WHERE a.DocumentArchiveId = @id
            ORDER BY a.PerformedAt DESC", new { id }));
    }

    /// <summary>GA-023: Admin QA only — Resend document preserving original PDF content & reference number.</summary>
    [HttpPost("{id:long}/resend"), Authorize(Policy = "AdminQA")]
    public Task<IActionResult> Resend(long id, DocumentActionRequest r) =>
        ReissueOrResend(id, r.Reason, "Resend");

    /// <summary>GA-023: Admin QA only — Reissue document preserving metadata & reference number.</summary>
    [HttpPost("{id:long}/reissue"), Authorize(Policy = "AdminQA")]
    public Task<IActionResult> Reissue(long id, DocumentActionRequest r) =>
        ReissueOrResend(id, r.Reason, "Reissue");

    /// <summary>GA-023: Admin QA only — Void document with mandatory reason.</summary>
    [HttpPost("{id:long}/void"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Void(long id, DocumentActionRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Reason))
            return BadRequest(new { error = "A reason is required to void a document." });

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var document = await c.QuerySingleOrDefaultAsync<dynamic>(@"
            SELECT DocumentArchiveId, ReferenceNumber, Status, OrganizationId, StaffId, FilePath, AttendeeId
            FROM dbo.DocumentArchive WHERE DocumentArchiveId = @id",
            new { id }, tx);
        if (document is null) return NotFound();
        if ((string)document.Status == "VOID")
            return Conflict(new { error = "This document is already VOID." });

        await c.ExecuteAsync("UPDATE dbo.DocumentArchive SET Status='VOID', Reason=@Reason WHERE DocumentArchiveId=@id",
            new { id, r.Reason }, tx);
        await c.ExecuteAsync("UPDATE dbo.SessionModuleCertificates SET Status='VOID' WHERE DocumentArchiveId=@id",
            new { id }, tx);
        await c.ExecuteAsync(@"INSERT dbo.DocumentActions (DocumentArchiveId, ActionType, Reason, PerformedByUserId)
                               VALUES (@id, 'Void', @Reason, @UserId)",
            new { id, r.Reason, UserId = me.UserId }, tx);
        await c.ExecuteAsync(@"INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, TargetTable, TargetKey, Notes)
                               VALUES (@UserId, 'VoidDocument', @StaffId, 'DocumentArchive', @DocIdText, @Notes)",
            new
            {
                UserId = me.UserId,
                StaffId = (int?)document.StaffId,
                DocIdText = id.ToString(),
                Notes = $"Document {document.ReferenceNumber} voided: {r.Reason}"
            }, tx);

        if (document.AttendeeId is int attendeeId)
        {
            await c.ExecuteAsync(@"
                INSERT dbo.CertificateHistory (AttendeeId, OrganizationId, CertificateNumber, EventType, Reason, PerformedByUserId)
                VALUES (@attendeeId, @OrgId, @Ref, 'Voided', @Reason, @UserId)",
                new { attendeeId, OrgId = (int)document.OrganizationId, Ref = (string)document.ReferenceNumber, r.Reason, UserId = me.UserId }, tx);
        }

        tx.Commit();
        return Ok(new { documentArchiveId = id, status = "VOID", referenceNumber = (string)document.ReferenceNumber });
    }

    private async Task<IActionResult> ReissueOrResend(long id, string reason, string action)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return BadRequest(new { error = $"A reason is required to {action.ToLowerInvariant()} a document." });

        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var document = await c.QuerySingleOrDefaultAsync<dynamic>(@"
            SELECT DocumentArchiveId, DocumentType, ReferenceNumber, OrganizationId, StaffId,
                   SessionId, AttendeeId, SessionModuleId, ModuleType, FilePath, Status, ContentSummary
            FROM dbo.DocumentArchive WHERE DocumentArchiveId = @id",
            new { id }, tx);
        if (document is null) return NotFound();
        if ((string)document.Status == "VOID")
            return Conflict(new { error = $"Cannot {action.ToLowerInvariant()} a voided document." });

        await c.ExecuteAsync(@"
            UPDATE dbo.DocumentArchive
            SET Status='Superseded', ReplacedByReference=@ReferenceNumber, Reason=@Reason
            WHERE DocumentArchiveId=@id",
            new { id, ReferenceNumber = (string)document.ReferenceNumber, Reason = reason }, tx);

        string replacementPath;
        if (action == "Resend")
        {
            // Preserve the EXACT original PDF bytes & content on Resend!
            replacementPath = pdf.CopyExistingPdf((string)document.FilePath, (string)document.ReferenceNumber, "Resent")
                ?? BuildReplacementPdf(document, action, reason);
        }
        else
        {
            replacementPath = BuildReplacementPdf(document, action, reason);
        }

        var newId = await c.ExecuteScalarAsync<long>(@"
            INSERT dbo.DocumentArchive
              (DocumentType, ReferenceNumber, OrganizationId, StaffId, SessionId, AttendeeId, SessionModuleId,
               ModuleType, FilePath, Status, IssuedByUserId, ReplacedByReference, Reason, ContentSummary)
            OUTPUT INSERTED.DocumentArchiveId
            VALUES (@DocumentType, @ReferenceNumber, @OrganizationId, @StaffId, @SessionId, @AttendeeId, @SessionModuleId,
                    @ModuleType, @ReplacementPath, 'Issued', @UserId, NULL, @Reason, @ContentSummary)",
            new
            {
                DocumentType = (string)document.DocumentType,
                ReferenceNumber = (string)document.ReferenceNumber,
                OrganizationId = (int)document.OrganizationId,
                StaffId = (int?)document.StaffId,
                SessionId = (int?)document.SessionId,
                AttendeeId = (int?)document.AttendeeId,
                SessionModuleId = (int?)document.SessionModuleId,
                ModuleType = (string?)document.ModuleType,
                ReplacementPath = replacementPath,
                UserId = me.UserId,
                Reason = reason,
                ContentSummary = (string?)document.ContentSummary
            }, tx);

        await c.ExecuteAsync(@"
            UPDATE dbo.SessionModuleCertificates
            SET DocumentArchiveId = @newId, Status = 'Issued'
            WHERE DocumentArchiveId = @id",
            new { newId, id }, tx);

        await c.ExecuteAsync(@"INSERT dbo.DocumentActions (DocumentArchiveId, ActionType, Reason, PerformedByUserId)
                               VALUES (@OldId, @Action, @Reason, @UserId)",
            new { OldId = id, Action = action, Reason = reason, UserId = me.UserId }, tx);
        await c.ExecuteAsync(@"INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, TargetTable, TargetKey, Notes)
                               VALUES (@UserId, @ActionType, @StaffId, 'DocumentArchive', @DocIdText, @Notes)",
            new
            {
                UserId = me.UserId,
                ActionType = action == "Reissue" ? "ReissueDocument" : "ResendDocument",
                StaffId = (int?)document.StaffId,
                DocIdText = newId.ToString(),
                Notes = $"Document {document.ReferenceNumber} ({action}): {reason}"
            }, tx);

        if (action == "Reissue" && document.AttendeeId is int attendeeId)
        {
            await c.ExecuteAsync(@"
                INSERT dbo.CertificateHistory (AttendeeId, OrganizationId, CertificateNumber, EventType, ReplacesNumber, Reason, PerformedByUserId)
                VALUES (@attendeeId, @OrgId, @Ref, 'Reissued', @Ref, @Reason, @UserId)",
                new { attendeeId, OrgId = (int)document.OrganizationId, Ref = (string)document.ReferenceNumber, Reason = reason, UserId = me.UserId }, tx);
        }

        tx.Commit();

        if (document.StaffId is int staffId)
        {
            var email = await c.QuerySingleOrDefaultAsync<string>("SELECT Email FROM dbo.Staff WHERE StaffId=@StaffId", new { StaffId = staffId });
            if (!string.IsNullOrWhiteSpace(email))
                await notifier.SendAsync(email, $"{action}: {document.ReferenceNumber}",
                    $"Your {document.DocumentType} document has been {action.ToLowerInvariant()} with reference {document.ReferenceNumber}. Reason: {reason}");
        }

        return Ok(new { documentArchiveId = newId, status = "Issued", referenceNumber = (string)document.ReferenceNumber, filePath = replacementPath });
    }

    private string BuildReplacementPdf(dynamic document, string action, string reason)
    {
        var lines = new List<string>();
        var summary = (string?)document.ContentSummary;
        if (!string.IsNullOrWhiteSpace(summary))
        {
            lines.AddRange(summary.Split('\n', StringSplitOptions.RemoveEmptyEntries));
            lines.Add("---");
        }
        else
        {
            lines.Add($"Document type: {document.DocumentType}");
            lines.Add($"Reference: {document.ReferenceNumber}");
        }
        lines.Add($"##Controlled {action} Record");
        lines.Add($"Action: {action}");
        lines.Add($"Action Date (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm}");
        lines.Add($"Reason: {reason}");
        return pdf.CreatePdf($"{document.DocumentType} ({action})", (string)document.ReferenceNumber, lines);
    }
}
