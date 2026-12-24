using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Windows.Media.Imaging;

namespace MicroLab.App;

internal static class MarkdownDocxExporter
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private static readonly XNamespace WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace PIC = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private static readonly string ImageRelationshipType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image";

    public static void Export(string markdown, string outputPath, string reportPath)
    {
        string fullPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string temporaryPath = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            ExportCore(markdown, temporaryPath, reportPath);
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch { /* preserve the export failure */ }
            throw;
        }
    }

    private static void ExportCore(string markdown, string outputPath, string reportPath)
    {
        using var file = new FileStream(outputPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        AddTextEntry(archive, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<ct:Types xmlns:ct=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<ct:Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<ct:Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<ct:Default Extension=\"png\" ContentType=\"image/png\"/>" +
            "<ct:Default Extension=\"jpg\" ContentType=\"image/jpeg\"/>" +
            "<ct:Default Extension=\"jpeg\" ContentType=\"image/jpeg\"/>" +
            "<ct:Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
            "<ct:Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>" +
            "</ct:Types>");
        AddTextEntry(archive, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<pkg:Relationships xmlns:pkg=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<pkg:Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
            "</pkg:Relationships>");
        var body = new XElement(W + "body");
        var imageRelationships = new List<(string Id, string Target)>();
        int imageCount = 0;
        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length;)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) { i++; continue; }
            if (line.StartsWith("|", StringComparison.Ordinal))
            {
                var rows = new List<string[]>();
                while (i < lines.Length && lines[i].StartsWith("|", StringComparison.Ordinal))
                {
                    string[] cells = SplitRow(lines[i++]);
                    if (!cells.All(cell => cell.Trim().Length == 0 || cell.Trim().All(ch => ch is '-' or ':' or ' '))) rows.Add(cells);
                }
                if (rows.Count > 0) body.Add(BuildTable(rows));
                continue;
            }
            Match image = Regex.Match(line, @"^!\[([^\]]*)\]\(([^)]+)\)$");
            if (image.Success)
            {
                string target = Uri.UnescapeDataString(image.Groups[2].Value);
                string imagePath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(reportPath)!, target));
                XElement? drawing = TryEmbedImage(archive, imagePath, image.Groups[1].Value,
                    ref imageCount, imageRelationships);
                body.Add(drawing ?? Paragraph($"{image.Groups[1].Value} ({target})"));
                i++;
                continue;
            }
            int headingLevel = line.StartsWith("### ", StringComparison.Ordinal) ? 3 :
                line.StartsWith("## ", StringComparison.Ordinal) ? 2 :
                line.StartsWith("# ", StringComparison.Ordinal) ? 1 : 0;
            if (headingLevel > 0)
            {
                body.Add(Paragraph(line[(headingLevel + 1)..], $"Heading{headingLevel}"));
                i++;
                continue;
            }
            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                var paragraph = new XElement(W + "p", new XElement(W + "pPr",
                    new XElement(W + "ind", new XAttribute(W + "left", "360"))), new XElement(W + "r", new XElement(W + "t", "• ")));
                paragraph.Add(CreateRuns(line[2..]));
                body.Add(paragraph);
                i++;
                continue;
            }
            body.Add(Paragraph(line));
            i++;
        }
        body.Add(new XElement(W + "sectPr",
            new XElement(W + "pgSz", new XAttribute(W + "w", "11906"), new XAttribute(W + "h", "16838")),
            new XElement(W + "pgMar", new XAttribute(W + "top", "900"), new XAttribute(W + "right", "900"),
                new XAttribute(W + "bottom", "900"), new XAttribute(W + "left", "900"),
                new XAttribute(W + "header", "450"), new XAttribute(W + "footer", "450"), new XAttribute(W + "gutter", "0"))));
        AddXml(archive, "word/document.xml", new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W),
                new XAttribute(XNamespace.Xmlns + "r", R), new XAttribute(XNamespace.Xmlns + "wp", WP),
                new XAttribute(XNamespace.Xmlns + "a", A), new XAttribute(XNamespace.Xmlns + "pic", PIC), body)));
        AddXml(archive, "word/styles.xml", BuildStyles());
        var relationshipsXml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>")
            .Append("<pkg:Relationships xmlns:pkg=\"http://schemas.openxmlformats.org/package/2006/relationships\">")
            .Append("<pkg:Relationship Id=\"rIdStyles\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
        foreach ((string id, string target) in imageRelationships)
            relationshipsXml.Append("<pkg:Relationship Id=\"").Append(id)
                .Append("\" Type=\"").Append(ImageRelationshipType)
                .Append("\" Target=\"").Append(target).Append("\"/>");
        relationshipsXml.Append("</pkg:Relationships>");
        AddTextEntry(archive, "word/_rels/document.xml.rels", relationshipsXml.ToString());
    }

    private static XElement? TryEmbedImage(ZipArchive archive, string path, string description,
        ref int imageCount, ICollection<(string Id, string Target)> relationships)
    {
        if (!File.Exists(path)) return null;
        string extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (extension is not ("png" or "jpg" or "jpeg")) return null;
        int id = ++imageCount;
        string relationshipId = "rIdImage" + id;
        string mediaPath = $"word/media/image{id}.{extension}";
        relationships.Add((relationshipId, $"media/image{id}.{extension}"));
        ZipArchiveEntry media = archive.CreateEntry(mediaPath, CompressionLevel.Optimal);
        using (Stream target = media.Open())
        using (FileStream source = File.OpenRead(path)) source.CopyTo(target);

        BitmapFrame bitmap = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.DelayCreation,
            BitmapCacheOption.OnLoad).Frames[0];
        const long maxWidth = 5_700_000;
        long cx = maxWidth;
        long cy = (long)Math.Max(1, Math.Round(cx * bitmap.PixelHeight / (double)bitmap.PixelWidth));
        long maxHeight = 8_000_000;
        if (cy > maxHeight) { cx = (long)(cx * maxHeight / (double)cy); cy = maxHeight; }
        var extent = new XElement(WP + "extent", new XAttribute("cx", cx), new XAttribute("cy", cy));
        var picture = new XElement(PIC + "pic",
            new XElement(PIC + "nvPicPr", new XElement(PIC + "cNvPr", new XAttribute("id", id),
                    new XAttribute("name", Path.GetFileName(path)), new XAttribute("descr", description)),
                new XElement(PIC + "cNvPicPr")),
            new XElement(PIC + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", relationshipId)),
                new XElement(A + "stretch", new XElement(A + "fillRect"))),
            new XElement(PIC + "spPr", new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", "0"), new XAttribute("y", "0")),
                    new XElement(A + "ext", new XAttribute("cx", cx), new XAttribute("cy", cy))),
                new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))));
        return new XElement(W + "p", new XElement(W + "r", new XElement(W + "drawing",
            new XElement(WP + "inline", new XAttribute("distT", "0"), new XAttribute("distB", "0"),
                new XAttribute("distL", "0"), new XAttribute("distR", "0"), extent,
                new XElement(WP + "docPr", new XAttribute("id", id), new XAttribute("name", $"Picture {id}"),
                    new XAttribute("descr", description)),
                new XElement(WP + "cNvGraphicFramePr", new XElement(A + "graphicFrameLocks", new XAttribute("noChangeAspect", "1"))),
                new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", PIC.NamespaceName), picture))))));
    }

    private static XDocument BuildStyles()
    {
        XElement ParagraphStyle(string id, string name, int halfPointSize, string? color = null) =>
            new(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "styleId", id),
                new XElement(W + "name", new XAttribute(W + "val", name)),
                new XElement(W + "basedOn", new XAttribute(W + "val", "Normal")),
                new XElement(W + "next", new XAttribute(W + "val", "Normal")),
                new XElement(W + "uiPriority", new XAttribute(W + "val", "9")), 
                new XElement(W + "qFormat"),
                new XElement(W + "pPr", new XElement(W + "keepNext")),
                new XElement(W + "rPr", new XElement(W + "b"),
                    color is null ? null : new XElement(W + "color", new XAttribute(W + "val", color)),
                    new XElement(W + "sz", new XAttribute(W + "val", halfPointSize))));

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(W + "styles", new XAttribute(XNamespace.Xmlns + "w", W),
                new XElement(W + "docDefaults",
                    new XElement(W + "rPrDefault", new XElement(W + "rPr",
                        new XElement(W + "rFonts", new XAttribute(W + "ascii", "Calibri"), new XAttribute(W + "hAnsi", "Calibri")),
                        new XElement(W + "sz", new XAttribute(W + "val", "22")),
                        new XElement(W + "lang", new XAttribute(W + "val", "ru-RU"))))),
                new XElement(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "default", "1"),
                    new XAttribute(W + "styleId", "Normal"), new XElement(W + "name", new XAttribute(W + "val", "Normal"))),
                ParagraphStyle("Heading1", "heading 1", 32, "1F4E79"),
                ParagraphStyle("Heading2", "heading 2", 28, "2F5496"),
                ParagraphStyle("Heading3", "heading 3", 24, "5B9BD5")));
    }

    private static XElement Paragraph(string text, string? style = null)
    {
        var paragraph = new XElement(W + "p");
        if (style is not null) paragraph.Add(new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", style))));
        paragraph.Add(CreateRuns(text));
        return paragraph;
    }

    private static IEnumerable<XElement> CreateRuns(string source)
    {
        string text = source.Replace("<br>", "\n", StringComparison.Ordinal);
        int cursor = 0;
        foreach (Match match in Regex.Matches(text, @"\*\*(.+?)\*\*|\[([^\]]+)\]\(([^)]+)\)"))
        {
            if (match.Index > cursor) yield return Run(text[cursor..match.Index]);
            if (match.Groups[1].Success) yield return Run(match.Groups[1].Value, bold: true);
            else yield return Run(match.Groups[2].Value);
            cursor = match.Index + match.Length;
        }
        if (cursor < text.Length) yield return Run(text[cursor..]);
    }

    private static XElement Run(string text, bool bold = false)
    {
        var run = new XElement(W + "r");
        if (bold) run.Add(new XElement(W + "rPr", new XElement(W + "b")));
        foreach (string part in text.Split('\n'))
        {
            if (run.Elements(W + "t").Any() || run.Elements(W + "br").Any()) run.Add(new XElement(W + "br"));
            run.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), part));
        }
        return run;
    }

    private static XElement BuildTable(IReadOnlyList<string[]> rows)
    {
        int columns = rows.Max(row => row.Length);
        const int tableWidthTwips = 10_440;
        int columnWidthTwips = tableWidthTwips / columns;
        var table = new XElement(W + "tbl",
            new XElement(W + "tblPr",
                new XElement(W + "tblW", new XAttribute(W + "w", tableWidthTwips), new XAttribute(W + "type", "dxa")),
                new XElement(W + "tblLayout", new XAttribute(W + "type", "fixed")),
                new XElement(W + "tblBorders", 
                    new XElement(W + "top", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", "B7C7D8")),
                    new XElement(W + "left", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", "B7C7D8")),
                    new XElement(W + "bottom", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", "B7C7D8")),
                    new XElement(W + "right", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", "B7C7D8")),
                    new XElement(W + "insideH", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", "B7C7D8")),
                    new XElement(W + "insideV", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "color", "B7C7D8")))));
        var grid = new XElement(W + "tblGrid");
        for (int c = 0; c < columns; c++) grid.Add(new XElement(W + "gridCol", new XAttribute(W + "w", columnWidthTwips)));
        table.Add(grid);
        foreach (string[] row in rows)
        {
            var tableRow = new XElement(W + "tr");
            for (int c = 0; c < columns; c++)
            {
                string cellText = c < row.Length ? row[c].Trim() : string.Empty;
                var cell = new XElement(W + "tc");
                var cellProperties = new XElement(W + "tcPr",
                    new XElement(W + "tcW", new XAttribute(W + "w", columnWidthTwips), new XAttribute(W + "type", "dxa")));
                if (ReferenceEquals(row, rows[0]))
                    cellProperties.Add(new XElement(W + "shd", new XAttribute(W + "fill", "E8F0FA")));
                cell.Add(cellProperties);
                var paragraph = new XElement(W + "p", CreateRuns(cellText));
                cell.Add(paragraph);
                tableRow.Add(cell);
            }
            table.Add(tableRow);
        }
        return table;
    }

    private static string[] SplitRow(string line)
    {
        string value = line.Trim();
        if (value.StartsWith('|')) value = value[1..];
        if (value.EndsWith('|')) value = value[..^1];
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length && value[i + 1] == '|')
            {
                cell.Append('|');
                i++;
            }
            else if (value[i] == '|')
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else cell.Append(value[i]);
        }
        cells.Add(cell.ToString());
        return cells.ToArray();
    }

    private static void AddTextEntry(ZipArchive archive, string path, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using StreamWriter writer = new(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    private static void AddXml(ZipArchive archive, string path, XDocument document)
    {
        ZipArchiveEntry entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        document.Save(stream);
    }
}
