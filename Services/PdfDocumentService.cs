using System.Text;

namespace AeroAuth.Api.Services;

public sealed class PdfDocumentService(IWebHostEnvironment environment)
{
    private readonly string archiveRoot = Path.Combine(environment.ContentRootPath, "wwwroot", "documents");

    public string CreatePdf(string documentName, string referenceNumber, IEnumerable<string> lines, string? subtitle = null)
    {
        Directory.CreateDirectory(archiveRoot);
        var safeName = string.Join("_", documentName.Split(Path.GetInvalidFileNameChars())).Replace(" ", "_");
        var fileName = $"{referenceNumber.Replace("/", "_").Replace(" ", "")}_{DateTime.UtcNow:yyyyMMddHHmmssfff}_{safeName}.pdf";
        var path = Path.Combine(archiveRoot, fileName);
        var bodyLines = lines
            .Where(l => l is not null)
            .ToList();
        File.WriteAllBytes(path, BuildFormattedPdf(
            title: documentName,
            subtitle: subtitle ?? "SriLankan Airlines — Engineering Quality Assurance",
            referenceNumber: referenceNumber,
            bodyLines: bodyLines));
        return $"/documents/{fileName}";
    }

    /// <summary>Creates a byte-identical copy of an existing PDF file when available, preserving exact reference and content.</summary>
    public string? CopyExistingPdf(string existingRelativePath, string referenceNumber, string label)
    {
        if (string.IsNullOrWhiteSpace(existingRelativePath)) return null;
        var root = Path.GetFullPath(archiveRoot);
        var source = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "wwwroot",
            existingRelativePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
        if (!source.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
            return null;

        Directory.CreateDirectory(archiveRoot);
        var safeLabel = string.Join("_", label.Split(Path.GetInvalidFileNameChars())).Replace(" ", "_");
        var fileName = $"{referenceNumber.Replace("/", "_").Replace(" ", "")}_{DateTime.UtcNow:yyyyMMddHHmmssfff}_{safeLabel}.pdf";
        var dest = Path.Combine(archiveRoot, fileName);
        File.Copy(source, dest, overwrite: false);
        return $"/documents/{fileName}";
    }

    public static byte[] BuildFormattedPdf(string title, string subtitle, string referenceNumber, IReadOnlyList<string> bodyLines)
    {
        // Wrap long lines to ~86 characters for Helvetica 10pt inside 612pt US Letter width with 50pt margins.
        var wrapped = new List<(string Text, bool Bold, int Size, int Gap)>();
        foreach (var raw in bodyLines)
        {
            if (raw == "---")
            {
                wrapped.Add(("---", false, 10, 10));
                continue;
            }
            if (raw.StartsWith("##"))
            {
                wrapped.Add((raw[2..].Trim(), true, 11, 18));
                continue;
            }
            foreach (var chunk in WrapLine(raw, 88))
                wrapped.Add((chunk, false, 10, 15));
        }

        // Paginate into pages (~40 lines per page)
        const double topY = 665;
        const double bottomY = 82;
        var pages = new List<List<(string Text, bool Bold, int Size, double Y)>>();
        var currentPage = new List<(string Text, bool Bold, int Size, double Y)>();
        var y = topY;
        foreach (var item in wrapped)
        {
            if (y - item.Gap < bottomY)
            {
                pages.Add(currentPage);
                currentPage = new();
                y = topY;
            }
            currentPage.Add((item.Text, item.Bold, item.Size, y));
            y -= item.Gap;
        }
        if (currentPage.Count > 0 || pages.Count == 0) pages.Add(currentPage);

        // Object numbering:
        // 1: Catalog, 2: Pages, 3: Helvetica, 4: Helvetica-Bold
        // For each page i: (5 + i*2) = Page, (6 + i*2) = Content stream
        var objects = new List<byte[]>
        {
            Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>")
        };
        var pageRefs = Enumerable.Range(0, pages.Count).Select(i => $"{5 + i * 2} 0 R");
        objects.Add(Encoding.ASCII.GetBytes($"<< /Type /Pages /Kids [{string.Join(" ", pageRefs)}] /Count {pages.Count} >>"));
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>"));

        var generatedText = $"Generated (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm}";

        for (var p = 0; p < pages.Count; p++)
        {
            var pageObjNum = 5 + p * 2;
            var contentObjNum = pageObjNum + 1;

            var stream = new StringBuilder();
            // Outer border
            stream.Append("0.82 0.87 0.90 RG 0.8 w 36 36 540 720 re S\n");
            // Top SriLankan teal header bar
            stream.Append("0.004 0.365 0.490 rg 36 706 540 50 re f\n");
            // Header text
            stream.Append("1 1 1 rg BT /F2 13 Tf 52 734 Td (").Append(EscapePdf(subtitle)).Append(") Tj ET\n");
            stream.Append("0.82 0.94 0.97 rg BT /F1 9 Tf 52 718 Td (").Append(EscapePdf($"REF: {referenceNumber}   |   {generatedText}")).Append(") Tj ET\n");

            // Document Title
            stream.Append("0.004 0.365 0.490 rg BT /F2 15 Tf 52 686 Td (").Append(EscapePdf(title)).Append(") Tj ET\n");
            // Divider below title
            stream.Append("0.004 0.365 0.490 RG 1 w 52 678 m 560 678 l S\n");

            // Body lines
            stream.Append("0.12 0.16 0.22 rg\n");
            foreach (var line in pages[p])
            {
                if (line.Text == "---")
                {
                    stream.Append($"0.84 0.88 0.91 RG 0.6 w 52 {line.Y:0.#} m 560 {line.Y:0.#} l S\n");
                }
                else
                {
                    var font = line.Bold ? "/F2" : "/F1";
                    var color = line.Bold ? "0.004 0.365 0.490 rg" : "0.14 0.18 0.24 rg";
                    stream.Append($"{color} BT {font} {line.Size} Tf 52 {line.Y:0.#} Td (").Append(EscapePdf(line.Text)).Append(") Tj ET\n");
                }
            }

            // Footer line & metadata
            stream.Append("0.82 0.87 0.90 RG 0.6 w 52 62 m 560 62 l S\n");
            stream.Append("0.39 0.45 0.55 rg BT /F1 8 Tf 52 48 Td (This is an electronically generated controlled QA document and does not require a manual signature.) Tj ET\n");
            stream.Append($"0.39 0.45 0.55 rg BT /F2 8 Tf 508 48 Td (Page {p + 1} of {pages.Count}) Tj ET\n");

            var contentBytes = Encoding.ASCII.GetBytes(stream.ToString());
            objects.Add(Encoding.ASCII.GetBytes(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentObjNum} 0 R >>"));
            var header = Encoding.ASCII.GetBytes($"<< /Length {contentBytes.Length} >>\nstream\n");
            var footer = Encoding.ASCII.GetBytes("\nendstream");
            var fullStream = new byte[header.Length + contentBytes.Length + footer.Length];
            Buffer.BlockCopy(header, 0, fullStream, 0, header.Length);
            Buffer.BlockCopy(contentBytes, 0, fullStream, header.Length, contentBytes.Length);
            Buffer.BlockCopy(footer, 0, fullStream, header.Length + contentBytes.Length, footer.Length);
            objects.Add(fullStream);
        }

        using var ms = new MemoryStream();
        var pdfHeader = Encoding.ASCII.GetBytes("%PDF-1.4\n");
        ms.Write(pdfHeader);

        var offsets = new long[objects.Count + 1];
        for (var i = 0; i < objects.Count; i++)
        {
            offsets[i + 1] = ms.Position;
            var prefix = Encoding.ASCII.GetBytes($"{i + 1} 0 obj\n");
            var suffix = Encoding.ASCII.GetBytes("\nendobj\n");
            ms.Write(prefix);
            ms.Write(objects[i]);
            ms.Write(suffix);
        }

        var xrefOffset = ms.Position;
        var xref = new StringBuilder();
        xref.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= objects.Count; i++)
            xref.Append($"{offsets[i]:D10} 00000 n \n");
        xref.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF");
        ms.Write(Encoding.ASCII.GetBytes(xref.ToString()));
        return ms.ToArray();
    }

    public static byte[] BuildPdf(IEnumerable<string> lines) =>
        BuildFormattedPdf("AeroAuth Document", "SriLankan Airlines — Engineering Quality Assurance", "SYSTEM", lines.ToList());

    private static IEnumerable<string> WrapLine(string input, int maxChars)
    {
        if (string.IsNullOrEmpty(input)) { yield return ""; yield break; }
        var normalized = new string(input.Select(ch => ch >= 32 && ch <= 126 ? ch : ' ').ToArray());
        while (normalized.Length > maxChars)
        {
            var splitAt = normalized.LastIndexOf(' ', maxChars);
            if (splitAt <= 0) splitAt = maxChars;
            yield return normalized[..splitAt].TrimEnd();
            normalized = normalized[splitAt..].TrimStart();
        }
        yield return normalized;
    }

    private static string EscapePdf(string value) =>
        value.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
}
