using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Platinum.Leave.Api.Export;

/// <summary>
/// Writes <see cref="TableExport"/>s as an Office Open XML workbook (.xlsx) using only the framework's zip support:
/// title rows, a bold header row and inline-string cells, one sheet per table.
/// </summary>
internal static class XlsxWriter
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private const string SpreadsheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelationshipNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static byte[] Write(TableExport table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return Write([("Deduction Priorities", table)]);
    }

    /// <summary>A workbook with one sheet per table, in order (sheet names must be unique, at most 31 characters).</summary>
    public static byte[] Write(IReadOnlyList<(string Name, TableExport Table)> sheets)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        var sheetOverrides = string.Concat(sheets.Select((_, i) =>
            $"""<Override PartName="/xl/worksheets/sheet{i + 1}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>"""));
        var sheetEntries = string.Concat(sheets.Select((sheet, i) =>
            $"""<sheet name="{System.Security.SecurityElement.Escape(sheet.Name)}" sheetId="{i + 1}" r:id="rId{i + 1}"/>"""));
        var sheetRelationships = string.Concat(sheets.Select((_, i) =>
            $"""<Relationship Id="rId{i + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet{i + 1}.xml"/>"""));
        var stylesId = sheets.Count + 1;

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddPart(zip, "[Content_Types].xml", $"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  {sheetOverrides}
                  <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
                </Types>
                """);
            AddPart(zip, "_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            AddPart(zip, "xl/workbook.xml", $"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <workbook xmlns="{SpreadsheetNs}" xmlns:r="{RelationshipNs}">
                  <sheets>{sheetEntries}</sheets>
                </workbook>
                """);
            AddPart(zip, "xl/_rels/workbook.xml.rels", $"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  {sheetRelationships}
                  <Relationship Id="rId{stylesId}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                </Relationships>
                """);
            // Style 0 = default, 1 = bold (headers), 2 = bold larger (title), 3 = wrapped text.
            AddPart(zip, "xl/styles.xml", $"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <styleSheet xmlns="{SpreadsheetNs}">
                  <fonts count="3">
                    <font><sz val="11"/><name val="Calibri"/></font>
                    <font><b/><sz val="11"/><name val="Calibri"/></font>
                    <font><b/><sz val="14"/><name val="Calibri"/></font>
                  </fonts>
                  <fills count="3">
                    <fill><patternFill patternType="none"/></fill>
                    <fill><patternFill patternType="gray125"/></fill>
                    <fill><patternFill patternType="solid"><fgColor rgb="FFF1F5F9"/><bgColor indexed="64"/></patternFill></fill>
                  </fills>
                  <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
                  <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
                  <cellXfs count="5">
                    <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                    <xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment wrapText="1" vertical="top"/></xf>
                    <xf numFmtId="0" fontId="2" fillId="0" borderId="0" xfId="0" applyFont="1"/>
                    <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment wrapText="1" vertical="top"/></xf>
                    <xf numFmtId="2" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyAlignment="1"><alignment vertical="top"/></xf>
                  </cellXfs>
                </styleSheet>
                """);
            for (var i = 0; i < sheets.Count; i++)
            {
                var sheet = zip.CreateEntry($"xl/worksheets/sheet{i + 1}.xml", CompressionLevel.Optimal);
                using var sheetStream = sheet.Open();
                WriteSheet(sheetStream, sheets[i].Table);
            }
        }

        return buffer.ToArray();
    }

    private static void WriteSheet(Stream output, TableExport table)
    {
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false };
        using (var xml = XmlWriter.Create(output, settings))
        {
            xml.WriteStartDocument(standalone: true);
            xml.WriteStartElement("worksheet", SpreadsheetNs);

            // Freeze everything above and including the header row.
            var headerRow = table.Subtitles.Count + 3;
            xml.WriteStartElement("sheetViews");
            xml.WriteStartElement("sheetView");
            xml.WriteAttributeString("workbookViewId", "0");
            xml.WriteStartElement("pane");
            xml.WriteAttributeString("ySplit", headerRow.ToString(CultureInfo.InvariantCulture));
            xml.WriteAttributeString("topLeftCell", $"A{headerRow + 1}");
            xml.WriteAttributeString("activePane", "bottomLeft");
            xml.WriteAttributeString("state", "frozen");
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteEndElement();

            xml.WriteStartElement("cols");
            for (var column = 0; column < table.Headers.Count; column++)
            {
                xml.WriteStartElement("col");
                var index = (column + 1).ToString(CultureInfo.InvariantCulture);
                xml.WriteAttributeString("min", index);
                xml.WriteAttributeString("max", index);
                var width = Math.Clamp(table.ColumnWeights[column] * 7, 10, 60);
                xml.WriteAttributeString("width", width.ToString("0.#", CultureInfo.InvariantCulture));
                xml.WriteAttributeString("customWidth", "1");
                xml.WriteEndElement();
            }

            xml.WriteEndElement();

            xml.WriteStartElement("sheetData");
            var row = 1;
            WriteRow(xml, row++, [table.Title], style: 2);
            foreach (var subtitle in table.Subtitles)
            {
                WriteRow(xml, row++, [subtitle], style: 0);
            }

            row++; // blank line before the table
            WriteRow(xml, row++, table.Headers, style: 1);
            foreach (var cells in table.Rows)
            {
                WriteRow(xml, row++, cells, style: 3, table.NumericColumns);
            }

            xml.WriteEndElement(); // sheetData
            xml.WriteEndElement(); // worksheet
            xml.WriteEndDocument();
        }
    }

    private static void WriteRow(XmlWriter xml, int rowNumber, IReadOnlyList<string> cells, int style, IReadOnlySet<int>? numericColumns = null)
    {
        var row = rowNumber.ToString(CultureInfo.InvariantCulture);
        xml.WriteStartElement("row");
        xml.WriteAttributeString("r", row);
        for (var column = 0; column < cells.Count; column++)
        {
            xml.WriteStartElement("c");
            xml.WriteAttributeString("r", ColumnName(column) + row);
            if (numericColumns is not null && numericColumns.Contains(column)
                && decimal.TryParse(cells[column], NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
            {
                // A real number (0.00 format) so Excel can total and filter it.
                xml.WriteAttributeString("s", "4");
                xml.WriteElementString("v", SpreadsheetNs, number.ToString(CultureInfo.InvariantCulture));
                xml.WriteEndElement();
                continue;
            }

            xml.WriteAttributeString("t", "inlineStr");
            if (style != 0)
            {
                xml.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
            }

            xml.WriteStartElement("is");
            xml.WriteStartElement("t");
            xml.WriteAttributeString("xml", "space", null, "preserve");
            xml.WriteString(TableExport.Clean(cells[column]));
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteEndElement();
        }

        xml.WriteEndElement();
    }

    /// <summary>0 → A, 25 → Z, 26 → AA.</summary>
    internal static string ColumnName(int index)
    {
        var name = string.Empty;
        for (var n = index + 1; n > 0; n = (n - 1) / 26)
        {
            name = (char)('A' + ((n - 1) % 26)) + name;
        }

        return name;
    }

    private static void AddPart(ZipArchive zip, string path, string content)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(content.TrimStart());
        stream.Write(bytes);
    }
}
