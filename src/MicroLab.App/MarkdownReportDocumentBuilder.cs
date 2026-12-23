using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MicroLab.App;

internal static class MarkdownReportDocumentBuilder
{
    private static readonly Brush BorderBrush = new SolidColorBrush(Color.FromRgb(205, 215, 225));
    private static readonly Brush HeaderBrush = new SolidColorBrush(Color.FromRgb(232, 240, 250));

    public static FlowDocument Build(string markdown, string reportPath)
    {
        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 14,
            Foreground = new SolidColorBrush(Color.FromRgb(35, 45, 55)),
            PagePadding = new Thickness(28),
        };
        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (int i = 0; i < lines.Length;)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) { i++; continue; }

            if (line.StartsWith("### ", StringComparison.Ordinal) || line.StartsWith("## ", StringComparison.Ordinal) ||
                line.StartsWith("# ", StringComparison.Ordinal))
            {
                int level = line.StartsWith("### ", StringComparison.Ordinal) ? 3 :
                    line.StartsWith("## ", StringComparison.Ordinal) ? 2 : 1;
                int prefixLength = level + 1;
                var heading = new Paragraph
                {
                    FontSize = level switch { 1 => 23, 2 => 18, _ => 15 },
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, 0, 0, level == 1 ? 16 : 10),
                };
                AddInline(heading.Inlines, line[prefixLength..], reportPath);
                document.Blocks.Add(heading);
                i++;
                continue;
            }

            Match imageMatch = Regex.Match(line, @"^!\[([^\]]*)\]\(([^)]+)\)$");
            if (imageMatch.Success && ResolveLink(imageMatch.Groups[2].Value, reportPath) is { IsFile: true } imageUri && File.Exists(imageUri.LocalPath))
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = imageUri;
                bitmap.EndInit();
                bitmap.Freeze();
                var image = new Image
                {
                    Source = bitmap,
                    Stretch = Stretch.Uniform,
                    MaxWidth = 800,
                    MaxHeight = 600,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                document.Blocks.Add(new BlockUIContainer(image) { Margin = new Thickness(0, 4, 0, 16) });
                i++;
                continue;
            }

            if (line.StartsWith("|", StringComparison.Ordinal))
            {
                var rows = new List<string[]>();
                while (i < lines.Length && lines[i].StartsWith("|", StringComparison.Ordinal))
                {
                    string[] cells = SplitTableRow(lines[i]);
                    if (!cells.All(cell => cell.Trim().All(ch => ch is '-' or ':' or ' '))) rows.Add(cells);
                    i++;
                }
                if (rows.Count > 0) document.Blocks.Add(BuildTable(rows, reportPath));
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                var item = new Paragraph { Margin = new Thickness(22, 0, 0, 6), TextIndent = -16 };
                item.Inlines.Add(new Run("• ") { FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(38, 105, 150)) });
                AddInline(item.Inlines, line[2..], reportPath);
                document.Blocks.Add(item);
                i++;
                continue;
            }

            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
            AddInline(paragraph.Inlines, line, reportPath);
            document.Blocks.Add(paragraph);
            i++;
        }
        return document;
    }

    private static Table BuildTable(IReadOnlyList<string[]> rows, string reportPath)
    {
        int columns = rows.Max(row => row.Length);
        var table = new Table
        {
            CellSpacing = 0,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 8, 0, 0),
        };
        for (int column = 0; column < columns; column++)
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });

        var group = new TableRowGroup();
        table.RowGroups.Add(group);
        for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = new TableRow();
            group.Rows.Add(row);
            for (int column = 0; column < columns; column++)
            {
                string text = column < rows[rowIndex].Length ? rows[rowIndex][column].Trim() : string.Empty;
                var paragraph = new Paragraph { Margin = new Thickness(1, 2, 1, 2) };
                AddInline(paragraph.Inlines, text, reportPath);
                var cell = new TableCell(paragraph)
                {
                    Padding = new Thickness(8, 5, 8, 5),
                    BorderBrush = BorderBrush,
                    BorderThickness = new Thickness(0, 0, 1, 1),
                };
                if (rowIndex == 0)
                {
                    cell.Background = HeaderBrush;
                    paragraph.FontWeight = FontWeights.SemiBold;
                    paragraph.Foreground = new SolidColorBrush(Color.FromRgb(35, 70, 107));
                }
                row.Cells.Add(cell);
            }
        }
        return table;
    }

    private static string[] SplitTableRow(string line) =>
        line.Trim().Trim('|').Split('|').Select(cell => cell.Replace("\\|", "|", StringComparison.Ordinal)).ToArray();

    private static void AddInline(InlineCollection inlines, string source, string reportPath)
    {
        string[] lineParts = source.Split("<br>", StringSplitOptions.None);
        for (int lineIndex = 0; lineIndex < lineParts.Length; lineIndex++)
        {
            if (lineIndex > 0) inlines.Add(new LineBreak());
            string text = lineParts[lineIndex];
            int position = 0;
            foreach (Match match in Regex.Matches(text, @"\*\*(.+?)\*\*|\[([^\]]+)\]\(([^)]+)\)"))
            {
                if (match.Index > position) inlines.Add(new Run(text[position..match.Index]));
                if (match.Groups[1].Success)
                {
                    inlines.Add(new Run(match.Groups[1].Value) { FontWeight = FontWeights.Bold });
                }
                else
                {
                    string target = match.Groups[3].Value;
                    Uri? uri = ResolveLink(target, reportPath);
                    var link = new Hyperlink(new Run(match.Groups[2].Value));
                    if (uri is not null) link.NavigateUri = uri;
                    inlines.Add(link);
                }
                position = match.Index + match.Length;
            }
            if (position < text.Length) inlines.Add(new Run(text[position..]));
        }
    }

    private static Uri? ResolveLink(string target, string reportPath)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out Uri? absolute)) return absolute;
        try
        {
            string decoded = Uri.UnescapeDataString(target);
            string fullPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(reportPath)!, decoded));
            return new Uri(fullPath);
        }
        catch { return null; }
    }
}
