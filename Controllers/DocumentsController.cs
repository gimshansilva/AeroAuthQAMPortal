using AeroAuth.Api.Auth;
using AeroAuth.Api.Data;
using AeroAuth.Api.Models;
using AeroAuth.Api.Services;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

[ApiController, Route("api/documents"), Authorize]
public class DocumentsController(IDbConnectionFactory db, ICurrentUser me, PdfDocumentService pdf, INotifier notifier) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? staffId)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var rows = await c.QueryAsync(@"
            SELECT d.DocumentArchiveId, d.DocumentType, d.ReferenceNumber, d.OrganizationId, d.StaffId,
                   d.FilePath, d.Status, d.IssuedAt, d.ReplacedByReference, d.Reason
            FROM dbo.DocumentArchive d
            WHERE (@OrgId IS NULL OR d.OrganizationId = @OrgId)
              AND (@StaffId IS NULL OR d.StaffId = @StaffId)
            ORDER BY d.IssuedAt DESC, d.DocumentArchiveId DESC",
            new { OrgId = org, StaffId = staffId });
        return Ok(rows);
    }

    [HttpGet("{id:int}/open")]
    public async Task<IActionResult> Open(int id)
    {
        using var c = db.Create();
        var org = me.ScopeOrganization(null);
        var file = await c.QuerySingleOrDefaultAsync<string>(@"
            SELECT d.FilePath FROM dbo.DocumentArchive d
            WHERE d.DocumentArchiveId = @id AND (@OrgId IS NULL OR d.OrganizationId = @OrgId)",
            new { id, OrgId = org });
        if (string.IsNullOrWhiteSpace(file)) return NotFound();
        if (!System.IO.File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", file.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))))
            return NotFound();
        var bytes = await System.IO.File.ReadAllBytesAsync(Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", file.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
        return File(bytes, "application/pdf", file.Split('/').Last());
    }

    [HttpPost("{id:int}/resend"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Resend(int id, DocumentActionRequest r)
    {
        return await ReissueOrResend(id, r.Reason, "Resend");
    }

    [HttpPost("{id:int}/reissue"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Reissue(int id, DocumentActionRequest r)
    {
        return await ReissueOrResend(id, r.Reason, "Reissue");
    }

    [HttpPost("{id:int}/void"), Authorize(Policy = "AdminQA")]
    public async Task<IActionResult> Void(int id, DocumentActionRequest r)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var document = await c.QuerySingleOrDefaultAsync(@"
            SELECT DocumentArchiveId, ReferenceNumber, Status, OrganizationId, StaffId, FilePath
            FROM dbo.DocumentArchive WHERE DocumentArchiveId = @id",
            new { id }, tx);
        if (document is null) return NotFound();

        await c.ExecuteAsync("UPDATE dbo.DocumentArchive SET Status='VOID', Reason=@Reason, ReplacedByReference=ReferenceNumber WHERE DocumentArchiveId=@id",
            new { id, r.Reason }, tx);
        await c.ExecuteAsync(@"INSERT dbo.DocumentActions (DocumentArchiveId, ActionType, Reason, PerformedByUserId)
                               VALUES (@id, 'Void', @Reason, @UserId)",
            new { id, r.Reason, UserId = me.UserId }, tx);
        await c.ExecuteAsync(@"INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, Notes)
                               VALUES (@UserId, 'VoidDocument', @StaffId, @Notes)",
            new { UserId = me.UserId, StaffId = (int?)document.StaffId, Notes = $"Document {document.ReferenceNumber}: {r.Reason}" }, tx);
        tx.Commit();
        return Ok(new { documentArchiveId = id, status = "VOID", referenceNumber = document.ReferenceNumber });
    }

    private async Task<IActionResult> ReissueOrResend(int id, string reason, string action)
    {
        using var c = db.Create();
        await c.OpenAsync();
        using var tx = c.BeginTransaction();
        var document = await c.QuerySingleOrDefaultAsync(@"
            SELECT DocumentArchiveId, DocumentType, ReferenceNumber, OrganizationId, StaffId, FilePath
            FROM dbo.DocumentArchive WHERE DocumentArchiveId = @id",
            new { id }, tx);
        if (document is null) return NotFound();

        await c.ExecuteAsync("UPDATE dbo.DocumentArchive SET Status='Superseded', ReplacedByReference=@ReferenceNumber, Reason=@Reason WHERE DocumentArchiveId=@id",
            new { id, document.ReferenceNumber, Reason = reason }, tx);

        var replacementPath = pdf.CreatePdf(action == "Resend" ? "Resent document" : "Reissued document",
            document.ReferenceNumber,
            new[] { $"Document type: {document.DocumentType}", $"Controlled action: {action}", $"Reason: {reason}" });
        var newId = await c.ExecuteScalarAsync<long>(@"
            INSERT dbo.DocumentArchive
              (DocumentType, ReferenceNumber, OrganizationId, StaffId, FilePath, Status, IssuedByUserId, ReplacedByReference, Reason)
            OUTPUT INSERTED.DocumentArchiveId
            VALUES (@DocumentType, @ReferenceNumber, @OrganizationId, @StaffId, @ReplacementPath, 'Issued', @UserId, NULL, @Reason)",
            new
            {
                document.DocumentType,
                document.ReferenceNumber,
                document.OrganizationId,
                document.StaffId,
                ReplacementPath = replacementPath,
                UserId = me.UserId,
                Reason = reason
            }, tx);

        await c.ExecuteAsync(@"INSERT dbo.DocumentActions (DocumentArchiveId, ActionType, Reason, PerformedByUserId)
                               VALUES (@OldId, @Action, @Reason, @UserId)",
            new { OldId = id, Action = action == "Reissue" ? "Reissue" : "Resend", Reason = reason, UserId = me.UserId }, tx);
        await c.ExecuteAsync(@"INSERT dbo.AdminActionsLog (UserId, ActionType, StaffId, Notes)
                               VALUES (@UserId, @ActionType, @StaffId, @Notes)",
            new { UserId = me.UserId, ActionType = action == "Reissue" ? "ReissueDocument" : "ResendDocument",
                  StaffId = (int?)document.StaffId, Notes = $"Document {document.ReferenceNumber}: {reason}" }, tx);
        tx.Commit();

        if (document.StaffId is int staffId)
        {
            var email = await c.QuerySingleOrDefaultAsync<string>("SELECT Email FROM dbo.Staff WHERE StaffId=@StaffId", new { StaffId = staffId });
            if (!string.IsNullOrWhiteSpace(email))
                await notifier.SendAsync(email, $"{action}: {document.ReferenceNumber}",
                    $"Your {document.DocumentType} document has been {action.ToLowerInvariant()} with reference {document.ReferenceNumber}. Reason: {reason}");
        }

        return Ok(new { documentArchiveId = newId, status = "Issued", referenceNumber = document.ReferenceNumber, filePath = replacementPath });
    }
}
