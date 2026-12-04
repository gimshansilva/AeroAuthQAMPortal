using System.Text;

namespace AeroAuth.Api.Services;

public sealed class PdfDocumentService(IWebHostEnvironment environment)
{
    private readonly string archiveRoot = Path.Combine(environment.ContentRootPath, "wwwroot", "documents");

    public string CreatePdf(string documentName, string referenceNumber, IEnumerable<string> lines)
    {
        Directory.CreateDirectory(archiveRoot);
        var safeName = string.Join("_", documentName.Split(Path.GetInvalidFileNameChars()));
        var fileName = $"{referenceNumber.Replace("/", "_").Replace(" ", "")}_{DateTime.UtcNow:yyyyMMddHHmmss}_{safeName}.pdf";
        var path = Path.Combine(archiveRoot, fileName);
        File.WriteAllBytes(path, BuildPdf(lines.Prepend("SriLankan Airlines - Engineering Quality Assurance")
            .Append("This is an electronically generated document and does not require a signature.")
            .Append($"Reference: {referenceNumber}")
            .Append("System-issued")));
        return $"/documents/{fileName}";
    }

    public static byte[] BuildPdf(IEnumerable<string> lines)
    {
        var objects = new List<byte[]>();
        var catalog = Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>");
        var pages = Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");

        var content = new StringBuilder();
        content.Append("BT\n/F1 11 Tf\n72 760 Td\n");
        var y = 0;
        foreach (var line in lines)
        {
            if (y > 0) content.Append("0 -18 Td\n");
            content.Append("(").Append(EscapePdf(line)).Append(") Tj\n");
            y++;
        }
        content.Append("ET");
        var contentBytes = Encoding.ASCII.GetBytes(content.ToString());

        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        objects.Add(catalog);
        objects.Add(pages);
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>"));
        objects.Add(Encoding.ASCII.GetBytes($"<< /Length {contentBytes.Length} >>\nstream\n"));

        var streamBytes = objects[4].Concat(contentBytes).Concat(Encoding.ASCII.GetBytes("\nendstream")).ToArray();
        objects[4] = streamBytes;

        var output = new StringBuilder("%PDF-1.4\n");
        var offsets = new int[6];
        for (var i = 1; i <= 5; i++)
        {
            offsets[i] = Encoding.ASCII.GetByteCount(output.ToString());
            output.Append(i).Append(" 0 obj\n");
            if (i == 1) output.Append(Encoding.ASCII.GetString(objects[0]));
            else if (i == 2) output.Append(Encoding.ASCII.GetString(objects[1]));
            else if (i == 3) output.Append(Encoding.ASCII.GetString(objects[2]));
            else if (i == 4) output.Append(Encoding.ASCII.GetString(objects[3]));
            else output.Append(Encoding.ASCII.GetString(objects[4]));
            output.Append("\nendobj\n");
        }

        var xref = Encoding.ASCII.GetByteCount(output.ToString());
        output.Append("xref\n0 6\n0000000000 65535 f \n");
        for (var i = 1; i <= 5; i++)
            output.Append($"{offsets[i]:D10} 00000 n \n");
        output.Append($"trailer\n<< /Size 6 /Root 2 0 R >>\nstartxref\n{xref}\n%%EOF");
        return Encoding.ASCII.GetBytes(output.ToString());
    }

    private static string EscapePdf(string value) => value.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
}
