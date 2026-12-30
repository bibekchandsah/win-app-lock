using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;

namespace AppLock.WindowIsland.Modules;

/// <summary>
/// Exports Window Island notes to .txt, .md, .docx, and .pdf with zero external packages.
/// </summary>
public static class NoteExportService
{
    /// <summary>Converts raw or RTF note content to plain text with '\n' line endings.</summary>
    public static string ExtractPlainText(string? content)
    {
        if (string.IsNullOrEmpty(content)) return string.Empty;
        string trimmed = content.TrimEnd('\0');
        if (trimmed.TrimStart().StartsWith("{\\rtf", StringComparison.OrdinalIgnoreCase))
        {
            // Minimal, reliable RTF -> plain text extraction without touching the UI thread.
            string s = trimmed;
            s = Regex.Replace(s, @"\{\\\*?[^{}]*\}", string.Empty);
            s = s.Replace("\\par", "\n").Replace("\\line", "\n").Replace("\\tab", "\t");
            s = Regex.Replace(s, @"\\u(-?\d+)\??", m =>
            {
                if (int.TryParse(m.Groups[1].Value, out int cp))
                {
                    if (cp < 0) cp += 65536;
                    return ((char)cp).ToString();
                }
                return string.Empty;
            });
            s = Regex.Replace(s, @"\\'([0-9a-fA-F]{2})", m =>
            {
                byte b = Convert.ToByte(m.Groups[1].Value, 16);
                return Encoding.Latin1.GetString(new[] { b });
            });
            s = Regex.Replace(s, @"\\[a-zA-Z]+-?\d*\s?", string.Empty);
            s = s.Replace("{", string.Empty).Replace("}", string.Empty);
            return NormalizeNewlines(s).TrimEnd('\n');
        }
        return NormalizeNewlines(trimmed).TrimEnd('\n');
    }

    public static void Export(string filePath, string format, string title, string plainText)
    {
        string fmt = format.TrimStart('.').ToLowerInvariant();
        string safeTitle = string.IsNullOrWhiteSpace(title) ? "Note" : title.Trim();
        string body = NormalizeNewlines(plainText);

        switch (fmt)
        {
            case "md":
                ExportMarkdown(filePath, safeTitle, body);
                break;
            case "docx":
                ExportDocx(filePath, safeTitle, body);
                break;
            case "pdf":
                ExportPdf(filePath, safeTitle, body);
                break;
            default:
                ExportTxt(filePath, safeTitle, body);
                break;
        }
    }

    public static string SanitizeFileName(string name)
    {
        string s = string.IsNullOrWhiteSpace(name) ? "Note" : name.Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
            s = s.Replace(c, '_');
        return string.IsNullOrWhiteSpace(s) ? "Note" : s;
    }

    private static string NormalizeNewlines(string text) =>
        (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');

    private static void ExportTxt(string path, string title, string body)
    {
        var sb = new StringBuilder();
        sb.AppendLine(title);
        sb.AppendLine(new string('=', Math.Min(title.Length, 60)));
        sb.AppendLine();
        sb.Append(body);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static void ExportMarkdown(string path, string title, string body)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {title}");
        sb.AppendLine();
        foreach (var rawLine in body.Split('\n'))
        {
            string trimmed = rawLine.TrimStart();
            string indent = rawLine[..(rawLine.Length - trimmed.Length)];
            if (trimmed.StartsWith("○ ") || trimmed.StartsWith("☐ "))
                sb.AppendLine($"{indent}- [ ] {trimmed[2..]}");
            else if (trimmed.StartsWith("✔ ") || trimmed.StartsWith("● ") || trimmed.StartsWith("☑ "))
                sb.AppendLine($"{indent}- [x] {trimmed[2..]}");
            else
                sb.AppendLine(rawLine);
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static void ExportDocx(string path, string title, string body)
    {
        if (File.Exists(path)) File.Delete(path);

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        WriteZipEntry(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
            "</Types>");

        WriteZipEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
            "</Relationships>");

        var docXml = new StringBuilder();
        docXml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        docXml.Append("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>");

        // Heading paragraph
        docXml.Append("<w:p><w:r><w:rPr><w:b/><w:sz w:val=\"32\"/><w:szCs w:val=\"32\"/></w:rPr>");
        docXml.Append($"<w:t xml:space=\"preserve\">{EscapeXml(title)}</w:t></w:r></w:p>");

        // Body paragraphs
        foreach (var line in body.Split('\n'))
        {
            if (line.Length == 0)
            {
                docXml.Append("<w:p/>");
            }
            else
            {
                docXml.Append("<w:p><w:r><w:rPr><w:sz w:val=\"22\"/><w:szCs w:val=\"22\"/></w:rPr>");
                docXml.Append($"<w:t xml:space=\"preserve\">{EscapeXml(line)}</w:t></w:r></w:p>");
            }
        }

        docXml.Append("<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/>");
        docXml.Append("<w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\"/></w:sectPr>");
        docXml.Append("</w:body></w:document>");

        WriteZipEntry(zip, "word/document.xml", docXml.ToString());
    }

    private static void ExportPdf(string path, string title, string body)
    {
        const double pageW = 612.0; // US Letter
        const double pageH = 792.0;
        const double margin = 54.0;
        const double bodyFontSize = 11.0;
        const double titleFontSize = 18.0;
        const double lineHeight = 15.0;
        const int maxCharsPerLine = 82;

        var wrappedLines = new List<string>();
        foreach (var raw in body.Split('\n'))
        {
            string line = ToPdfSafeAscii(raw.Replace("\t", "    "));
            if (line.Length == 0)
            {
                wrappedLines.Add(string.Empty);
                continue;
            }
            while (line.Length > maxCharsPerLine)
            {
                int breakAt = line.LastIndexOf(' ', maxCharsPerLine);
                if (breakAt <= 0) breakAt = maxCharsPerLine;
                wrappedLines.Add(line[..breakAt]);
                line = line[breakAt..].TrimStart();
            }
            wrappedLines.Add(line);
        }

        // Paginate lines
        var pages = new List<List<(bool IsTitle, string Text)>>();
        double y = pageH - margin - titleFontSize;
        var currentPage = new List<(bool, string)> { (true, ToPdfSafeAscii(title)) };
        y -= 28.0;

        foreach (var l in wrappedLines)
        {
            if (y < margin)
            {
                pages.Add(currentPage);
                currentPage = new List<(bool, string)>();
                y = pageH - margin - bodyFontSize;
            }
            currentPage.Add((false, l));
            y -= lineHeight;
        }
        pages.Add(currentPage);

        // Object layout:
        // 1: Catalog
        // 2: Pages
        // 3: Font Helvetica
        // 4: Font Helvetica-Bold
        // 5+: alternating Page + Content stream per page
        var offsets = new List<long> { 0 };
        using var ms = new MemoryStream();
        void WriteAscii(string s)
        {
            var bytes = Encoding.ASCII.GetBytes(s);
            ms.Write(bytes, 0, bytes.Length);
        }
        int StartObj()
        {
            offsets.Add(ms.Position);
            int id = offsets.Count - 1;
            WriteAscii($"{id} 0 obj\n");
            return id;
        }
        void EndObj() => WriteAscii("endobj\n");

        WriteAscii("%PDF-1.4\n");

        int pageObjStart = 5;
        var pageKids = new StringBuilder();
        for (int i = 0; i < pages.Count; i++)
            pageKids.Append($"{pageObjStart + i * 2} 0 R ");

        // 1: Catalog
        StartObj();
        WriteAscii("<< /Type /Catalog /Pages 2 0 R >>\n");
        EndObj();

        // 2: Pages
        StartObj();
        WriteAscii($"<< /Type /Pages /Kids [ {pageKids}] /Count {pages.Count} >>\n");
        EndObj();

        // 3: Helvetica
        StartObj();
        WriteAscii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\n");
        EndObj();

        // 4: Helvetica-Bold
        StartObj();
        WriteAscii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>\n");
        EndObj();

        for (int i = 0; i < pages.Count; i++)
        {
            var streamSb = new StringBuilder();
            streamSb.Append("BT\n");
            double cy = pageH - margin;
            foreach (var (isTitle, txt) in pages[i])
            {
                if (isTitle)
                {
                    cy -= titleFontSize;
                    streamSb.Append($"/F2 {titleFontSize:0.##} Tf 1 0 0 1 {margin:0.##} {cy:0.##} Tm ({EscapePdf(txt)}) Tj\n");
                    cy -= 10.0;
                }
                else
                {
                    cy -= lineHeight;
                    if (!string.IsNullOrEmpty(txt))
                        streamSb.Append($"/F1 {bodyFontSize:0.##} Tf 1 0 0 1 {margin:0.##} {cy:0.##} Tm ({EscapePdf(txt)}) Tj\n");
                }
            }
            streamSb.Append("ET\n");
            var streamBytes = Encoding.ASCII.GetBytes(streamSb.ToString());

            int contentObjId = pageObjStart + i * 2 + 1;

            StartObj();
            WriteAscii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pageW:0.##} {pageH:0.##}] ");
            WriteAscii($"/Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentObjId} 0 R >>\n");
            EndObj();

            StartObj();
            WriteAscii($"<< /Length {streamBytes.Length} >>\nstream\n");
            ms.Write(streamBytes, 0, streamBytes.Length);
            WriteAscii("\nendstream\n");
            EndObj();
        }

        long xrefPos = ms.Position;
        WriteAscii($"xref\n0 {offsets.Count}\n");
        WriteAscii("0000000000 65535 f \n");
        for (int i = 1; i < offsets.Count; i++)
            WriteAscii($"{offsets[i]:0000000000} 00000 n \n");

        WriteAscii($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\n");
        WriteAscii($"startxref\n{xrefPos}\n%%EOF\n");

        File.WriteAllBytes(path, ms.ToArray());
    }

    private static void WriteZipEntry(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string EscapeXml(string s) => SecurityElement.Escape(s) ?? string.Empty;

    private static string EscapePdf(string s) =>
        s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

    private static string ToPdfSafeAscii(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c == '○' || c == '☐') sb.Append("[ ]");
            else if (c == '✔' || c == '●' || c == '☑') sb.Append("[x]");
            else if (c >= 32 && c <= 126) sb.Append(c);
            else if (c == '\u2013' || c == '\u2014') sb.Append('-');
            else if (c == '\u2018' || c == '\u2019') sb.Append('\'');
            else if (c == '\u201C' || c == '\u201D') sb.Append('"');
            else sb.Append('?');
        }
        return sb.ToString();
    }
}
