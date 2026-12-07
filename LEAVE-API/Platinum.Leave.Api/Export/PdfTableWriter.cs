using System.Globalization;
using System.Text;

namespace Platinum.Leave.Api.Export;

/// <summary>
/// Writes a <see cref="TableExport"/> as a landscape A4 PDF using the standard Helvetica fonts (no embedding): wrapped
/// cells, the header row repeated on every page and "Page n of m" footers.
/// </summary>
internal static class PdfTableWriter
{
    public const string ContentType = "application/pdf";

    private const double PageWidth = 842;   // A4 landscape, points
    private const double PageHeight = 595;
    private const double Margin = 28;
    private const double FontSize = 7;
    private const double HeaderFontSize = 7;
    private const double TitleFontSize = 13;
    private const double SubtitleFontSize = 8;
    private const double LineHeight = 8.6;
    private const double CellPadding = 3;
    private const double FooterHeight = 16;

    // Helvetica advance widths (1/1000 em) for characters 32-126, from the standard AFM metrics.
    private static readonly int[] HelveticaWidths =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
        556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];

    public static byte[] Write(TableExport table)
    {
        ArgumentNullException.ThrowIfNull(table);

        var usableWidth = PageWidth - (2 * Margin);
        var totalWeight = table.ColumnWeights.Sum();
        var widths = table.ColumnWeights.Select(weight => usableWidth * weight / totalWeight).ToArray();

        var header = Layout(table.Headers, widths, bold: true);
        var rows = table.Rows.Select(row => Layout(row, widths, bold: false)).ToList();
        var pages = Paginate(table, header, rows);

        var contents = pages.Select((page, index) => PageContent(table, widths, header, page, index + 1, pages.Count)).ToList();
        return Assemble(contents);
    }

    /// <summary>Each cell's wrapped lines plus the row height.</summary>
    private sealed record RowLayout(IReadOnlyList<IReadOnlyList<string>> Cells, double Height);

    private static RowLayout Layout(IReadOnlyList<string> cells, double[] widths, bool bold)
    {
        var size = bold ? HeaderFontSize : FontSize;
        var wrapped = cells.Select((text, column) => Wrap(TableExport.Clean(text), widths[column] - (2 * CellPadding), size, bold)).ToList();
        var lines = Math.Max(1, wrapped.Max(cell => cell.Count));
        return new RowLayout(wrapped, (lines * LineHeight) + (2 * CellPadding));
    }

    private static List<List<RowLayout>> Paginate(TableExport table, RowLayout header, List<RowLayout> rows)
    {
        var pages = new List<List<RowLayout>> { new() };
        var firstPageTop = PageHeight - Margin - TitleFontSize - 6 - (table.Subtitles.Count * (SubtitleFontSize + 3)) - 8;
        var available = firstPageTop - Margin - FooterHeight - header.Height;
        foreach (var row in rows)
        {
            if (row.Height > available && pages[^1].Count > 0)
            {
                pages.Add([]);
                available = PageHeight - (2 * Margin) - FooterHeight - header.Height;
            }

            pages[^1].Add(row);
            available -= row.Height;
        }

        return pages;
    }

    private static string PageContent(
        TableExport table,
        double[] widths,
        RowLayout header,
        List<RowLayout> rows,
        int pageNumber,
        int pageCount)
    {
        var content = new StringBuilder();
        var y = PageHeight - Margin;

        if (pageNumber == 1)
        {
            y -= TitleFontSize;
            Text(content, table.Title, Margin, y, TitleFontSize, bold: true);
            y -= 6;
            foreach (var subtitle in table.Subtitles)
            {
                y -= SubtitleFontSize + 3;
                Text(content, subtitle, Margin, y, SubtitleFontSize, bold: false);
            }

            y -= 8;
        }

        y = DrawRow(content, header, widths, y, shaded: true, bold: true);
        foreach (var row in rows)
        {
            y = DrawRow(content, row, widths, y, shaded: false, bold: false);
        }

        var footer = $"Page {pageNumber.ToString(CultureInfo.InvariantCulture)} of {pageCount.ToString(CultureInfo.InvariantCulture)}";
        Text(content, footer, PageWidth - Margin - TextWidth(footer, FontSize, bold: false), Margin, FontSize, bold: false);
        return content.ToString();
    }

    private static double DrawRow(StringBuilder content, RowLayout row, double[] widths, double top, bool shaded, bool bold)
    {
        var x = Margin;
        var bottom = top - row.Height;
        for (var column = 0; column < widths.Length; column++)
        {
            if (shaded)
            {
                content.Append(CultureInfo.InvariantCulture, $"0.945 0.961 0.976 rg {Num(x)} {Num(bottom)} {Num(widths[column])} {Num(row.Height)} re f 0 g\n");
            }

            content.Append(CultureInfo.InvariantCulture, $"0.5 w 0.82 0.85 0.9 RG {Num(x)} {Num(bottom)} {Num(widths[column])} {Num(row.Height)} re S\n");

            var lineY = top - CellPadding - FontSize;
            foreach (var line in row.Cells[column])
            {
                Text(content, line, x + CellPadding, lineY, bold ? HeaderFontSize : FontSize, bold);
                lineY -= LineHeight;
            }

            x += widths[column];
        }

        return bottom;
    }

    private static void Text(StringBuilder content, string text, double x, double y, double size, bool bold)
    {
        content.Append(CultureInfo.InvariantCulture, $"BT /{(bold ? "F2" : "F1")} {Num(size)} Tf {Num(x)} {Num(y)} Td ({Escape(text)}) Tj ET\n");
    }

    /// <summary>Greedy word wrap; words wider than the cell are broken across lines.</summary>
    internal static List<string> Wrap(string text, double width, double size, bool bold)
    {
        var lines = new List<string>();
        var current = new StringBuilder();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = current.Length == 0 ? word : $"{current} {word}";
            if (TextWidth(candidate, size, bold) <= width)
            {
                current.Clear().Append(candidate);
                continue;
            }

            if (current.Length > 0)
            {
                lines.Add(current.ToString());
                current.Clear();
            }

            var remaining = word;
            while (TextWidth(remaining, size, bold) > width && remaining.Length > 1)
            {
                var fit = 1;
                while (fit < remaining.Length && TextWidth(remaining[..(fit + 1)], size, bold) <= width)
                {
                    fit++;
                }

                lines.Add(remaining[..fit]);
                remaining = remaining[fit..];
            }

            current.Append(remaining);
        }

        if (current.Length > 0)
        {
            lines.Add(current.ToString());
        }

        return lines;
    }

    internal static double TextWidth(string text, double size, bool bold)
    {
        var units = 0;
        foreach (var c in text)
        {
            units += c is >= ' ' and <= '~' ? HelveticaWidths[c - ' '] : 556;
        }

        // Helvetica-Bold is roughly 5% wider than the regular metrics.
        return units * size / 1000 * (bold ? 1.05 : 1);
    }

    /// <summary>PDF literal-string escaping; characters outside Latin-1 become '?'.</summary>
    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var mapped = c switch
            {
                '–' or '—' => '-',
                '‘' or '’' => '\'',
                '“' or '”' => '"',
                '…' => '.',
                _ => c <= 'ÿ' ? c : '?',
            };

            if (mapped is '(' or ')' or '\\')
            {
                escaped.Append('\\');
            }

            if (mapped >= '\u0080')
            {
                escaped.Append('\\').Append(Convert.ToString(mapped, 8).PadLeft(3, '0'));
            }
            else
            {
                escaped.Append(mapped);
            }
        }

        return escaped.ToString();
    }

    private static string Num(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Builds the object graph and cross-reference table around the page content streams.</summary>
    private static byte[] Assemble(List<string> pageContents)
    {
        // Objects: 1 catalog, 2 pages, 3 Helvetica, 4 Helvetica-Bold, then (page, content) pairs.
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            string.Empty, // pages, filled in below
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
        };

        var pageRefs = new List<string>();
        foreach (var content in pageContents)
        {
            var pageNumber = objects.Count + 1;
            var contentNumber = pageNumber + 1;
            pageRefs.Add($"{pageNumber} 0 R");
            objects.Add(string.Create(CultureInfo.InvariantCulture,
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Num(PageWidth)} {Num(PageHeight)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentNumber} 0 R >>"));
            var length = Encoding.Latin1.GetByteCount(content);
            objects.Add(string.Create(CultureInfo.InvariantCulture, $"<< /Length {length} >>\nstream\n{content}endstream"));
        }

        objects[1] = string.Create(CultureInfo.InvariantCulture, $"<< /Type /Pages /Kids [{string.Join(' ', pageRefs)}] /Count {pageRefs.Count} >>");

        using var output = new MemoryStream();
        var offsets = new List<long>();
        Write(output, "%PDF-1.4\n%âãÏÓ\n");
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            Write(output, string.Create(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n"));
        }

        var xref = output.Position;
        var trailer = new StringBuilder();
        trailer.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            trailer.Append(CultureInfo.InvariantCulture, $"{offset:0000000000} 00000 n \n");
        }

        trailer.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        Write(output, trailer.ToString());
        return output.ToArray();
    }

    private static void Write(Stream output, string text) => output.Write(Encoding.Latin1.GetBytes(text));
}
