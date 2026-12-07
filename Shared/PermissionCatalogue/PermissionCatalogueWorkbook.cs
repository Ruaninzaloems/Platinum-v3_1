using System.IO.Compression;
using System.Globalization;
using System.Xml;
using ClosedXML.Excel;

namespace Assets.PermissionCatalogue;

public static class PermissionCatalogueWorkbook
{
    public static byte[] CreateTemplate() => CreateWorkbook([], PermissionCatalogueWorkbookFormat.TemplateHeaders);

    public static byte[] CreateExport(IReadOnlyList<PermissionCatalogueItem> items) =>
        CreateWorkbook(items, PermissionCatalogueWorkbookFormat.Headers);

    public static IReadOnlyList<PermissionImportRow> Parse(byte[] content)
    {
        if (content is null || content.Length == 0 || content.Length > PermissionCatalogueWorkbookFormat.MaximumFileBytes)
            throw PermissionCatalogueException.Invalid(
                $"The workbook must be non-empty and no larger than {PermissionCatalogueWorkbookFormat.MaximumFileBytes / (1024 * 1024)} MB.");

        try
        {
            using var package = new MemoryStream(content, writable: false);
            using (var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true))
            {
                if (archive.Entries.Count > 1000 ||
                    archive.Entries.Sum(entry => entry.Length) > PermissionCatalogueWorkbookFormat.MaximumExpandedBytes)
                    throw PermissionCatalogueException.Invalid("The workbook expands beyond the permitted file size.");
                var sheets = archive.Entries.Where(entry =>
                    entry.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) &&
                    entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (sheets.Length != 1)
                    throw PermissionCatalogueException.Invalid("The workbook must contain exactly one worksheet.");
                ValidateWorksheetXml(sheets[0]);
            }

            package.Position = 0;
            using var workbook = new XLWorkbook(package);
            if (workbook.Worksheets.Count != 1)
                throw PermissionCatalogueException.Invalid("The workbook must contain exactly one worksheet.");

            var worksheet = workbook.Worksheet(1);
            if (!string.Equals(worksheet.Name, PermissionCatalogueWorkbookFormat.WorksheetName, StringComparison.Ordinal))
                throw PermissionCatalogueException.Invalid(
                    $"The worksheet must be named '{PermissionCatalogueWorkbookFormat.WorksheetName}'.");

            if (worksheet.CellsUsed(XLCellsUsedOptions.All).Any(cell => cell.HasFormula))
                throw PermissionCatalogueException.Invalid("Formula cells are not allowed in a permission catalogue workbook.");

            var lastColumn = worksheet.LastColumnUsed()?.ColumnNumber() ?? 0;
            var headerColumns = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var column = 1; column <= lastColumn; column++)
            {
                var header = worksheet.Cell(1, column);
                if (header.DataType != XLDataType.Text)
                    throw PermissionCatalogueException.Invalid($"Column {column} must have an exact known permission header.");
                var name = header.GetString();
                if (!PermissionCatalogueWorkbookFormat.Headers.Contains(name, StringComparer.Ordinal))
                    throw PermissionCatalogueException.Invalid($"Column {column} has unknown header '{name}'.");
                if (!headerColumns.TryAdd(name, column))
                    throw PermissionCatalogueException.Invalid($"Header '{name}' appears more than once.");
            }

            var missingHeaders = PermissionCatalogueWorkbookFormat.TemplateHeaders
                .Where(header => !headerColumns.ContainsKey(header)).ToArray();
            if (missingHeaders.Length > 0)
                throw PermissionCatalogueException.Invalid(
                    $"The workbook is missing required headers: {string.Join(", ", missingHeaders)}.");

            var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
            if (lastRow - 1 > PermissionCatalogueWorkbookFormat.MaximumRows)
                throw PermissionCatalogueException.Invalid(
                    $"The workbook cannot contain more than {PermissionCatalogueWorkbookFormat.MaximumRows} data rows.");

            var rows = new List<PermissionImportRow>();
            var errors = new List<string>();
            for (var number = 2; number <= lastRow; number++)
            {
                var cells = Enumerable.Range(1, lastColumn)
                    .Select(column => worksheet.Cell(number, column)).ToArray();
                if (cells.All(cell => cell.IsEmpty())) continue;

                try
                {
                    IXLCell Cell(string field) => worksheet.Cell(number, headerColumns[field]);
                    var id = ReadInteger(Cell("Permission_ID"), "Permission_ID", number, positive: true);
                    var moduleId = ReadInteger(Cell("ModuleID"), "ModuleID", number, positive: true);
                    var moduleDescription = headerColumns.ContainsKey("ModuleDesc")
                        ? ReadText(Cell("ModuleDesc"), "ModuleDesc", number, 50) : "";
                    var moduleHeader = ReadBoolean(Cell("ModuleHeader"), "ModuleHeader", number);
                    var level = ReadText(Cell("LevelDesc"), "LevelDesc", number, 50);
                    var page = ReadText(Cell("PageName"), "PageName", number, 200);
                    var name = ReadText(Cell("PermissionName"), "PermissionName", number, 100);
                    var description = ReadText(Cell("PermissionDesc"), "PermissionDesc", number, 200);
                    var displayOrder = ReadInteger(Cell("DisplayOrder"), "DisplayOrder", number, positive: false);
                    var enabled = ReadBoolean(Cell("Enabled"), "Enabled", number);
                    var typeDescription = headerColumns.ContainsKey("TypeDesc")
                        ? ReadNullableText(Cell("TypeDesc"), "TypeDesc", number, 50) : null;
                    var dateCaptured = ReadDate(Cell("DateCaptured"), "DateCaptured", number, required: true)!.Value;
                    var developerWhoCaptured = ReadText(Cell("DeveloperWhoCaptured"), "DeveloperWhoCaptured", number, 50);
                    var dateModified = headerColumns.ContainsKey("DateModified")
                        ? ReadDate(Cell("DateModified"), "DateModified", number, required: false) : null;
                    var developerWhoModified = headerColumns.ContainsKey("DeveloperWhoModified")
                        ? ReadNullableText(Cell("DeveloperWhoModified"), "DeveloperWhoModified", number, 50) : null;

                    var providedFields = new HashSet<string>(
                        new[] { "ModuleDesc", "TypeDesc", "DateModified", "DeveloperWhoModified" }
                            .Where(headerColumns.ContainsKey), StringComparer.Ordinal);
                    rows.Add(new(number, new PermissionCatalogueItem(
                        id, moduleId, moduleDescription, moduleHeader, level, page, name, description,
                        displayOrder, enabled, typeDescription, dateCaptured, developerWhoCaptured,
                        dateModified, developerWhoModified), providedFields));
                }
                catch (WorkbookCellException ex)
                {
                    errors.Add(ex.Message);
                }
            }

            if (errors.Count > 0) throw PermissionCatalogueException.Invalid(errors.ToArray());
            return rows;
        }
        catch (PermissionCatalogueException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw PermissionCatalogueException.Invalid("The uploaded file is not a valid permission catalogue .xlsx workbook.");
        }
    }

    private static void ValidateWorksheetXml(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        });

        var lastRow = 0;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (reader.LocalName == "f")
                throw PermissionCatalogueException.Invalid("Formula cells are not allowed in a permission catalogue workbook.");
            if (reader.LocalName == "row")
            {
                var rowText = reader.GetAttribute("r");
                if (int.TryParse(rowText, NumberStyles.None, CultureInfo.InvariantCulture, out var rowNumber))
                    lastRow = Math.Max(lastRow, rowNumber);
                else
                    lastRow++;
                if (lastRow - 1 > PermissionCatalogueWorkbookFormat.MaximumRows)
                    throw PermissionCatalogueException.Invalid(
                        $"The workbook cannot contain more than {PermissionCatalogueWorkbookFormat.MaximumRows} data rows.");
            }
            if (reader.LocalName == "c")
            {
                var reference = reader.GetAttribute("r");
                if (reference is not null && GetColumnNumber(reference) > PermissionCatalogueWorkbookFormat.Headers.Length)
                    throw PermissionCatalogueException.Invalid(
                        "The workbook columns do not match the required permission definition schema.");
            }
        }
    }

    private static int GetColumnNumber(string cellReference)
    {
        var column = 0;
        foreach (var character in cellReference)
        {
            if ((character is < 'A' or > 'Z') && (character is < 'a' or > 'z')) break;
            var upper = char.ToUpperInvariant(character);
            column = checked(column * 26 + upper - 'A' + 1);
        }
        return column;
    }

    private static byte[] CreateWorkbook(IReadOnlyList<PermissionCatalogueItem> items, IReadOnlyList<string> headers)
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add(PermissionCatalogueWorkbookFormat.WorksheetName);
        for (var column = 0; column < headers.Count; column++)
        {
            var headerCell = worksheet.Cell(1, column + 1);
            headerCell.Value = headers[column];
            var commentIndex = Array.IndexOf(PermissionCatalogueWorkbookFormat.Headers, headers[column]);
            headerCell.CreateComment().AddText(PermissionCatalogueWorkbookFormat.HeaderComments[commentIndex]);
        }
        worksheet.Row(1).Style.Font.Bold = true;

        var row = 2;
        foreach (var item in items)
        {
            var values = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Permission_ID"] = item.Id,
                ["ModuleID"] = item.ModuleId,
                ["ModuleDesc"] = item.ModuleDescription,
                ["ModuleHeader"] = item.ModuleHeader,
                ["LevelDesc"] = item.Level,
                ["PageName"] = item.Page,
                ["PermissionName"] = item.Name,
                ["PermissionDesc"] = item.Description,
                ["DisplayOrder"] = item.DisplayOrder,
                ["Enabled"] = item.Enabled,
                ["TypeDesc"] = EncodeNullableText(item.TypeDescription),
                ["DateCaptured"] = FormatDate(item.DateCaptured),
                ["DeveloperWhoCaptured"] = item.DeveloperWhoCaptured,
                ["DateModified"] = item.DateModified.HasValue ? FormatDate(item.DateModified.Value) : null,
                ["DeveloperWhoModified"] = EncodeNullableText(item.DeveloperWhoModified)
            };
            for (var column = 0; column < headers.Count; column++)
                if (values[headers[column]] is { } value)
                    worksheet.Cell(row, column + 1).Value = XLCellValue.FromObject(value);
            row++;
        }

        worksheet.Columns(1, headers.Count).AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static string EncodeNullableText(string? value)
    {
        if (value is null) return PermissionCatalogueWorkbookFormat.NullText;
        if (value.Length == 0) return PermissionCatalogueWorkbookFormat.EmptyText;
        return value.StartsWith("[[", StringComparison.Ordinal)
            ? PermissionCatalogueWorkbookFormat.EscapedText + value
            : value;
    }

    private static string? DecodeNullableText(string value)
    {
        if (string.Equals(value, PermissionCatalogueWorkbookFormat.NullText, StringComparison.Ordinal)) return null;
        if (string.Equals(value, PermissionCatalogueWorkbookFormat.EmptyText, StringComparison.Ordinal)) return "";
        if (value.StartsWith(PermissionCatalogueWorkbookFormat.EscapedText, StringComparison.Ordinal))
            return value[PermissionCatalogueWorkbookFormat.EscapedText.Length..];
        return value;
    }

    private static string FormatDate(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Unspecified)
            .ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture);

    private static int ReadInteger(IXLCell cell, string field, int row, bool positive)
    {
        if (cell.DataType != XLDataType.Number)
            throw InvalidCell(row, field, "must be an Excel whole-number cell");
        var number = cell.GetDouble();
        if (number < int.MinValue || number > int.MaxValue || Math.Truncate(number) != number ||
            (positive && number < 1))
            throw InvalidCell(row, field, positive ? "must be a positive 32-bit integer" : "must be a 32-bit integer");
        return (int)number;
    }

    private static bool ReadBoolean(IXLCell cell, string field, int row)
    {
        if (cell.DataType != XLDataType.Boolean)
            throw InvalidCell(row, field, "must be an Excel boolean cell");
        return cell.GetBoolean();
    }

    private static DateTime? ReadDate(IXLCell cell, string field, int row, bool required)
    {
        if (cell.IsEmpty())
        {
            if (required) throw InvalidCell(row, field, "is required");
            return null;
        }
        if (cell.DataType != XLDataType.Text ||
            !DateTime.TryParseExact(cell.GetString(), "yyyy-MM-dd'T'HH:mm:ss.fffffff",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            throw InvalidCell(row, field, "must use ISO 8601 text format yyyy-MM-dd'T'HH:mm:ss.fffffff");
        return DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
    }

    private static string ReadText(IXLCell cell, string field, int row, int maximumLength)
    {
        if (cell.DataType != XLDataType.Text)
            throw InvalidCell(row, field, "must be a text cell");
        var value = cell.GetString();
        if (string.IsNullOrWhiteSpace(value)) throw InvalidCell(row, field, "is required");
        if (value.Length > maximumLength) throw InvalidCell(row, field, $"cannot exceed {maximumLength} characters");
        return value;
    }

    private static string? ReadNullableText(IXLCell cell, string field, int row, int maximumLength)
    {
        if (cell.IsEmpty()) return null;
        if (cell.DataType != XLDataType.Text)
            throw InvalidCell(row, field, "must be a text cell or blank");
        var value = DecodeNullableText(cell.GetString());
        if (value?.Length > maximumLength)
            throw InvalidCell(row, field, $"cannot exceed {maximumLength} characters");
        return value;
    }

    private static WorkbookCellException InvalidCell(int row, string field, string message) =>
        new($"Row {row}, {field}: {message}.");

    private sealed class WorkbookCellException(string message) : Exception(message);
}