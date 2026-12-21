using AeroAuth.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AeroAuth.Api.Controllers;

/// <summary>
/// GA-024: File and folder upload endpoint backing standard file/folder pickers in the portal.
/// </summary>
[ApiController, Route("api/files"), Authorize]
public class FilesController(IWebHostEnvironment env, ICurrentUser me) : ControllerBase
{
    private static readonly HashSet<string> AllowedCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "materials", "evidence", "contracts", "attendance", "signatures", "stamps", "general"
    };

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".png", ".jpg", ".jpeg", ".webp", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".csv", ".zip"
    };

    [HttpPost("upload")]
    [RequestSizeLimit(52_428_800)] // 50 MB total
    public async Task<IActionResult> Upload([FromForm] string? category, [FromForm] string? folderName, [FromForm] List<IFormFile> files)
    {
        if (files is null || files.Count == 0)
            return BadRequest(new { error = "Select at least one file or folder." });

        var cat = string.IsNullOrWhiteSpace(category) ? "general" : category.Trim().ToLowerInvariant();
        if (!AllowedCategories.Contains(cat))
            return BadRequest(new { error = "Unsupported upload category." });

        // Training materials & contracts can only be uploaded by Admin QA.
        if (cat is "materials" or "contracts" && !me.IsAdmin)
            return Forbid();

        var uploadBase = Path.Combine(env.ContentRootPath, "wwwroot", "uploads", cat);
        var batchFolder = string.IsNullOrWhiteSpace(folderName)
            ? DateTime.UtcNow.ToString("yyyyMMdd_HHmmssfff")
            : $"{DateTime.UtcNow:yyyyMMdd_HHmmssfff}_{SanitizeSegment(folderName)}";
        var targetDir = Path.Combine(uploadBase, batchFolder);
        Directory.CreateDirectory(targetDir);

        var uploaded = new List<object>();
        foreach (var file in files)
        {
            if (file.Length == 0) continue;
            var rawName = Path.GetFileName(file.FileName);
            var ext = Path.GetExtension(rawName);
            if (!AllowedExtensions.Contains(ext))
                return BadRequest(new { error = $"File type '{ext}' is not permitted." });

            var safeFileName = $"{SanitizeSegment(Path.GetFileNameWithoutExtension(rawName))}{ext}";
            var fullPath = Path.Combine(targetDir, safeFileName);
            // Avoid overwriting duplicates within same folder upload
            var counter = 1;
            while (System.IO.File.Exists(fullPath))
            {
                safeFileName = $"{SanitizeSegment(Path.GetFileNameWithoutExtension(rawName))}_{counter++}{ext}";
                fullPath = Path.Combine(targetDir, safeFileName);
            }

            await using (var stream = System.IO.File.Create(fullPath))
                await file.CopyToAsync(stream);

            var relPath = $"/uploads/{cat}/{batchFolder}/{safeFileName}";
            uploaded.Add(new
            {
                fileName = safeFileName,
                path = relPath,
                sizeBytes = file.Length,
                contentType = file.ContentType
            });
        }

        if (uploaded.Count == 0)
            return BadRequest(new { error = "No non-empty files were uploaded." });

        var primaryPath = uploaded.Count == 1
            ? ((dynamic)uploaded[0]).path
            : $"/uploads/{cat}/{batchFolder}";

        return Ok(new
        {
            path = primaryPath,
            folderPath = $"/uploads/{cat}/{batchFolder}",
            fileCount = uploaded.Count,
            files = uploaded
        });
    }

    private static string SanitizeSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var cleaned = new string(value.Select(ch => invalid.Contains(ch) || ch is '/' or '\\' or ' ' or '.' ? '_' : ch).ToArray()).Trim('_');
        return string.IsNullOrWhiteSpace(cleaned) ? "file" : (cleaned.Length > 80 ? cleaned[..80] : cleaned);
    }
}
