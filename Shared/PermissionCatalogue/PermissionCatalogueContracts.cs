using System.Text.Json.Serialization;

namespace Assets.PermissionCatalogue;

public sealed record PermissionCatalogueItem(
    int Id,
    int ModuleId,
    string ModuleDescription,
    bool ModuleHeader,
    string Level,
    string Page,
    string Name,
    string Description,
    int DisplayOrder,
    bool Enabled,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    string? TypeDescription,
    DateTime DateCaptured,
    string DeveloperWhoCaptured,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    DateTime? DateModified,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    string? DeveloperWhoModified);

public sealed record PermissionCataloguePage(
    IReadOnlyList<PermissionCatalogueItem> Items,
    int Total,
    int Page,
    int PageSize);

public sealed record PermissionCatalogueChoice(int Id, string Description, bool Enabled);

public sealed record PermissionImportRow(
    int Row,
    PermissionCatalogueItem Definition,
    IReadOnlySet<string>? ProvidedFields = null);

public sealed record PermissionImportDuplicate(int Row, int Id, string Message);

public sealed record PermissionImportResult(
    int Imported,
    int Skipped,
    IReadOnlyList<PermissionImportDuplicate> Duplicates);

public sealed class PermissionCatalogueException(
    int statusCode,
    string message,
    IReadOnlyList<string>? errors = null) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public IReadOnlyList<string> Errors { get; } = errors ?? [message];

    public static PermissionCatalogueException Invalid(params string[] errors) =>
        new(400, errors.FirstOrDefault() ?? "The permission catalogue request is invalid.", errors);

    public static PermissionCatalogueException Setup(string details) =>
        new(503, "Permission catalogue setup is incomplete.", [details]);

    public static PermissionCatalogueException Conflict(params string[] errors) =>
        new(409, errors.FirstOrDefault() ?? "The permission catalogue changed concurrently.", errors);
}

/// <summary>
/// Legacy export headers, in exact order: Permission_ID, ModuleID, ModuleDesc, ModuleHeader,
/// LevelDesc, PageName, PermissionName, PermissionDesc, DisplayOrder, Enabled,
/// TypeDesc, DateCaptured, DeveloperWhoCaptured, DateModified, DeveloperWhoModified.
/// Import templates contain the eleven required database fields; ModuleDesc and nullable
/// legacy metadata columns may be omitted. ModuleDesc is canonicalized from ModuleID.
/// Boolean cells are native Excel booleans; date/time values are ISO 8601 text in the
/// exact form yyyy-MM-dd'T'HH:mm:ss.fffffff to preserve database precision through Excel.
/// Nullable text uses [[NULL]] and [[EMPTY]] (literal values beginning with [[ are escaped
/// using [[TEXT]]). Exports and imports contain permission definitions only.
/// </summary>
public static class PermissionCatalogueWorkbookFormat
{
    public static readonly string[] TemplateHeaders =
    [
        "Permission_ID", "ModuleID", "ModuleHeader", "LevelDesc", "PageName",
        "PermissionName", "PermissionDesc", "DisplayOrder", "Enabled", "DateCaptured",
        "DeveloperWhoCaptured"
    ];

    public static readonly string[] Headers =
    [
        "Permission_ID", "ModuleID", "ModuleDesc", "ModuleHeader", "LevelDesc",
        "PageName", "PermissionName", "PermissionDesc", "DisplayOrder", "Enabled",
        "TypeDesc", "DateCaptured", "DeveloperWhoCaptured", "DateModified",
        "DeveloperWhoModified"
    ];

    public static readonly string[] HeaderComments =
    [
        "Sys_Permission primary key. Required positive signed 32-bit integer, NOT NULL and NOT IDENTITY/generated. An occupied ID with different values is rejected.",
        "Required positive signed 32-bit integer (ModuleID int NOT NULL). It must exist locally; imports never remap module IDs.",
        "Optional Unicode text up to 50 characters. When present, it must match the local module description for ModuleID (case-insensitive only when that name is unique). When omitted, the local description is used.",
        "Required native Excel boolean (TRUE/FALSE), mapped to ModuleHeader bit/boolean NOT NULL.",
        "Required Unicode text, maximum 50 characters (LevelDesc NOT NULL).",
        "Required Unicode text, maximum 200 characters (PageName NOT NULL).",
        "Required Unicode text, maximum 100 characters (PermissionName NOT NULL). Together with module, level and page forms the semantic business identity.",
        "Required Unicode text, maximum 200 characters (PermissionDesc NOT NULL).",
        "Required signed 32-bit whole number (DisplayOrder int NOT NULL).",
        "Required native Excel boolean (TRUE/FALSE), mapped to Enabled bit/boolean NOT NULL.",
        "Nullable text, maximum 50 characters. [[NULL]] means database NULL; [[EMPTY]] means an empty string. Literal values beginning with [[ are escaped with the [[TEXT]] prefix.",
        "Required DateCaptured timestamp. Workbook representation is ISO 8601 text: yyyy-MM-dd'T'HH:mm:ss.fffffff. Import rejects values the selected SQL datetime/datetime2 or PostgreSQL timestamp column cannot represent exactly; no date precision is truncated.",
        "Required Unicode text, maximum 50 characters (DeveloperWhoCaptured NOT NULL).",
        "Nullable DateModified timestamp. Workbook representation is ISO 8601 text using yyyy-MM-dd'T'HH:mm:ss.fffffff; blank means database NULL. Values must be exactly representable by the selected provider column.",
        "Nullable Unicode text, maximum 50 characters. [[NULL]] means database NULL; [[EMPTY]] means an empty string. Literal values beginning with [[ are escaped with the [[TEXT]] prefix."
    ];

    public const string WorksheetName = "Permission Catalogue";
    public const string NullText = "[[NULL]]";
    public const string EmptyText = "[[EMPTY]]";
    public const string EscapedText = "[[TEXT]]";
    public const int MaximumFileBytes = 10 * 1024 * 1024;
    public const int MaximumExpandedBytes = 32 * 1024 * 1024;
    public const int MaximumRows = 5000;
}