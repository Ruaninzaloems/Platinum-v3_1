using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Platinum.Leave.Api.Import;

/// <summary>The uploaded file is not a readable .xlsx workbook (or exceeds the import limits).</summary>
internal sealed class XlsxFormatException(string message) : Exception(message);

/// <summary>
/// Reads the first worksheet of an Office Open XML workbook (.xlsx) into rows of cell text, using only the framework's
/// zip and XML support (the counterpart of <c>XlsxWriter</c>). Shared strings, inline strings, numbers and booleans are
/// returned as text; numbers use the invariant culture (dates typed in Excel arrive as serial numbers). Defensive
/// limits: no DTDs, a cap on the uncompressed size of each part and on rows and columns.
/// </summary>
internal static class XlsxReader
{
    public const int MaxRows = 20_000;
    public const int MaxColumns = 50;
    private const long MaxPartBytes = 50L * 1024 * 1024;

    private const string SpreadsheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelationshipNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationshipNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Rows of the first sheet; index 0 is spreadsheet row 1. Missing cells are null.</summary>
    public static IReadOnlyList<string?[]> ReadFirstSheet(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
            var sheetPath = FirstSheetPath(zip);
            var shared = SharedStrings(zip);
            return ReadSheet(Part(zip, sheetPath) ?? throw new XlsxFormatException("The workbook has no worksheet."), shared);
        }
        catch (InvalidDataException)
        {
            throw new XlsxFormatException("The file is not a valid .xlsx workbook. Save it from Excel as an .xlsx file.");
        }
        catch (XmlException)
        {
            throw new XlsxFormatException("The workbook could not be read. Save it from Excel as an .xlsx file.");
        }
    }

    private static string FirstSheetPath(ZipArchive zip)
    {
        using var workbook = Open(zip, "xl/workbook.xml") ?? throw new XlsxFormatException("The file is not a valid .xlsx workbook.");
        string? relationshipId = null;
        using (var xml = XmlReader.Create(workbook, Settings()))
        {
            while (xml.Read())
            {
                if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "sheet" && xml.NamespaceURI == SpreadsheetNs)
                {
                    relationshipId = xml.GetAttribute("id", RelationshipNs);
                    break;
                }
            }
        }

        using var relationships = Open(zip, "xl/_rels/workbook.xml.rels");
        if (relationshipId is null || relationships is null)
        {
            return "xl/worksheets/sheet1.xml";
        }

        using var rels = XmlReader.Create(relationships, Settings());
        while (rels.Read())
        {
            if (rels.NodeType == XmlNodeType.Element && rels.LocalName == "Relationship" && rels.NamespaceURI == PackageRelationshipNs
                && rels.GetAttribute("Id") == relationshipId && rels.GetAttribute("Target") is { } target)
            {
                return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
            }
        }

        return "xl/worksheets/sheet1.xml";
    }

    private static List<string> SharedStrings(ZipArchive zip)
    {
        var strings = new List<string>();
        using var part = Open(zip, "xl/sharedStrings.xml");
        if (part is null)
        {
            return strings;
        }

        using var xml = XmlReader.Create(part, Settings());
        while (xml.Read())
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "si" && xml.NamespaceURI == SpreadsheetNs)
            {
                strings.Add(Text(xml));
            }
        }

        return strings;
    }

    private static List<string?[]> ReadSheet(Stream sheet, List<string> shared)
    {
        var rows = new List<string?[]>();
        using (sheet)
        using (var xml = XmlReader.Create(sheet, Settings()))
        {
            while (xml.Read())
            {
                if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "c" || xml.NamespaceURI != SpreadsheetNs)
                {
                    continue;
                }

                var reference = xml.GetAttribute("r") ?? throw new XlsxFormatException("A cell without a reference was found.");
                var (row, column) = Parse(reference);
                if (row >= MaxRows || column >= MaxColumns)
                {
                    if (row >= MaxRows)
                    {
                        throw new XlsxFormatException($"The sheet has more than {MaxRows.ToString(CultureInfo.InvariantCulture)} rows.");
                    }

                    continue; // columns beyond the template's are ignored
                }

                var value = CellValue(xml, xml.GetAttribute("t"), shared);
                while (rows.Count <= row)
                {
                    rows.Add(new string?[MaxColumns]);
                }

                rows[row][column] = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
        }

        return rows;
    }

    private static string? CellValue(XmlReader cell, string? type, List<string> shared)
    {
        if (cell.IsEmptyElement)
        {
            return null;
        }

        string? value = null;
        var depth = cell.Depth;
        while (cell.Read() && cell.Depth > depth)
        {
            if (cell.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (cell.LocalName == "is")
            {
                value = Text(cell);
            }
            else if (cell.LocalName == "v")
            {
                value = cell.ReadElementContentAsString();
                if (type == "s")
                {
                    value = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < shared.Count
                        ? shared[index]
                        : throw new XlsxFormatException("The workbook refers to a missing shared string.");
                }

                // ReadElementContentAsString moved past </v>; the enclosing </c> may be the current node now.
                if (cell.NodeType == XmlNodeType.EndElement && cell.Depth == depth)
                {
                    break;
                }
            }
        }

        return value;
    }

    /// <summary>Concatenates the &lt;t&gt; runs inside the current element (rich text included, phonetic runs excluded).</summary>
    private static string Text(XmlReader xml)
    {
        if (xml.IsEmptyElement)
        {
            return string.Empty;
        }

        var text = new StringBuilder();
        var depth = xml.Depth;
        while (xml.Read() && xml.Depth > depth)
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "rPh")
            {
                xml.Skip();
            }

            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "t")
            {
                text.Append(xml.ReadElementContentAsString());
                if (xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth)
                {
                    break;
                }
            }
        }

        return text.ToString();
    }

    /// <summary>"C12" → (11, 2).</summary>
    internal static (int Row, int Column) Parse(string reference)
    {
        var column = 0;
        var i = 0;
        for (; i < reference.Length && char.IsAsciiLetter(reference[i]); i++)
        {
            column = (column * 26) + (char.ToUpperInvariant(reference[i]) - 'A' + 1);
            if (column > 16_384)
            {
                throw new XlsxFormatException($"Invalid cell reference '{reference}'.");
            }
        }

        if (column == 0 || !int.TryParse(reference.AsSpan(i), NumberStyles.None, CultureInfo.InvariantCulture, out var row) || row < 1)
        {
            throw new XlsxFormatException($"Invalid cell reference '{reference}'.");
        }

        return (row - 1, column - 1);
    }

    private static Stream? Open(ZipArchive zip, string path) => Part(zip, path);

    private static Stream? Part(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path);
        if (entry is null)
        {
            return null;
        }

        if (entry.Length > MaxPartBytes)
        {
            throw new XlsxFormatException("The workbook is too large to import.");
        }

        return entry.Open();
    }

    private static XmlReaderSettings Settings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreWhitespace = false,
        MaxCharactersInDocument = MaxPartBytes,
    };
}
