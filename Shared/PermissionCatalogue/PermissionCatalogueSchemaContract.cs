using System.Globalization;
using System.Data.SqlTypes;

namespace Assets.PermissionCatalogue;

public sealed class PermissionCatalogueSchemaColumn
{
    public string TableName { get; set; } = "";
    public string ColumnName { get; set; } = "";
    public string DataType { get; set; } = "";
    public bool IsNullable { get; set; }
    public int? CharacterLength { get; set; }
    public int? Scale { get; set; }
    public bool IsIdentity { get; set; }
    public bool HasDefault { get; set; }
    public bool IsComputed { get; set; }
}

public sealed class PermissionCataloguePrimaryKeyColumn
{
    public string TableName { get; set; } = "";
    public string ColumnName { get; set; } = "";
}

public sealed class PermissionCatalogueDatabaseSchema
{
    private readonly IReadOnlyDictionary<string, PermissionCatalogueSchemaColumn> columns;

    public PermissionCatalogueDatabaseSchema(IReadOnlyDictionary<string, PermissionCatalogueSchemaColumn> columns)
    {
        this.columns = columns;
        Columns = columns;
    }

    public PermissionCatalogueSchemaColumn? FindColumn(string table, string column) =>
        columns.TryGetValue(Key(table, column), out var found) ? found : null;

    public IReadOnlyDictionary<string, PermissionCatalogueSchemaColumn> Columns { get; }

    public static string Key(string table, string column) => $"{table}.{column}";
}

public sealed record PermissionCatalogueSchemaValidation(
    PermissionCatalogueDatabaseSchema Schema,
    IReadOnlyList<string> Errors);

/// <summary>Read-only provider schema checks; this contract never creates or alters tables.</summary>
public static class PermissionCatalogueSchemaContract
{
    private static readonly ColumnSpec[] RequiredColumns =
    [
        new("Sys_Permission", "Permission_ID", "integer", false, null, IdentityMustBe: false),
        new("Sys_Permission", "ModuleID", "integer", false),
        new("Sys_Permission", "ModuleHeader", "boolean", false),
        new("Sys_Permission", "LevelDesc", "text", false, 50, UnicodeRequired: true),
        new("Sys_Permission", "PageName", "text", false, 200, UnicodeRequired: true),
        new("Sys_Permission", "PermissionName", "text", false, 100, UnicodeRequired: true),
        new("Sys_Permission", "PermissionDesc", "text", false, 200, UnicodeRequired: true),
        new("Sys_Permission", "DisplayOrder", "integer", false),
        new("Sys_Permission", "Enabled", "boolean", false),
        new("Sys_Permission", "DateCaptured", "timestamp", false),
        new("Sys_Permission", "DeveloperWhoCaptured", "text", false, 50, UnicodeRequired: true),
        new("Sys_Permission", "DateModified", "timestamp", true),
        new("Sys_Permission", "DeveloperWhoModified", "text", true, 50, UnicodeRequired: true),
        new("Sys_Permission", "TypeDesc", "text", true, 50, UnicodeRequired: true),

        new("User_Module", "Module_ID", "integer", false),
        new("User_Module", "ModuleDesc", "text", false, 50, UnicodeRequired: true),

        new("Sys_RoleName", "Role_ID", "integer", false),
        new("Sys_RoleName", "RoleDesc", "text", false, 50),
        new("Sys_RoleName", "Enabled", "boolean", false),

        new("Sys_RolePermission", "PermissionID", "integer", false),
        new("Sys_RolePermission", "RoleID", "integer", false)
    ];

    private static readonly IReadOnlyDictionary<string, string[]> PrimaryKeys =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Sys_Permission"] = ["Permission_ID"],
            ["User_Module"] = ["Module_ID"],
            ["Sys_RoleName"] = ["Role_ID"],
            ["Sys_RolePermission"] = ["PermissionID", "RoleID"]
        };

    public static string BuildColumnMetadataQuery(bool sqlServer) => sqlServer
        ? """
          SELECT t.name AS [TableName], c.name AS [ColumnName], ty.name AS [DataType],
                 CAST(c.is_nullable AS bit) AS [IsNullable],
                 CASE WHEN c.max_length = -1 THEN -1
                      WHEN ty.name IN ('nvarchar', 'nchar') THEN c.max_length / 2
                      ELSE c.max_length END AS [CharacterLength],
                 CAST(c.scale AS int) AS [Scale],
                 CAST(c.is_identity AS bit) AS [IsIdentity],
                 CAST(CASE WHEN c.default_object_id <> 0 THEN 1 ELSE 0 END AS bit) AS [HasDefault],
                 CAST(CASE WHEN c.is_computed = 1 OR ty.name = 'timestamp' THEN 1 ELSE 0 END AS bit) AS [IsComputed]
          FROM sys.columns c
          JOIN sys.tables t ON t.object_id = c.object_id
          JOIN sys.schemas s ON s.schema_id = t.schema_id
          JOIN sys.types ty ON ty.user_type_id = c.user_type_id
          WHERE s.name = 'dbo'
            AND t.name IN ('Sys_Permission', 'User_Module', 'Sys_RoleName', 'Sys_RolePermission')
          """
        : """
          SELECT table_name AS "TableName", column_name AS "ColumnName", data_type AS "DataType",
                 (is_nullable = 'YES') AS "IsNullable",
                 CASE WHEN data_type = 'text' THEN -1 ELSE character_maximum_length END AS "CharacterLength",
                 datetime_precision AS "Scale",
                 (is_identity = 'YES') AS "IsIdentity",
                 (column_default IS NOT NULL) AS "HasDefault",
                 (is_generated <> 'NEVER') AS "IsComputed"
          FROM information_schema.columns
          WHERE table_schema = 'public'
            AND table_name IN ('Sys_Permission', 'User_Module', 'Sys_RoleName', 'Sys_RolePermission')
          """;

    public static string BuildPrimaryKeyMetadataQuery(bool sqlServer) => sqlServer
        ? """
          SELECT t.name AS [TableName], c.name AS [ColumnName]
          FROM sys.key_constraints k
          JOIN sys.tables t ON t.object_id = k.parent_object_id
          JOIN sys.schemas s ON s.schema_id = t.schema_id
          JOIN sys.index_columns ic ON ic.object_id = t.object_id AND ic.index_id = k.unique_index_id
          JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
          WHERE k.type = 'PK' AND s.name = 'dbo'
            AND t.name IN ('Sys_Permission', 'User_Module', 'Sys_RoleName', 'Sys_RolePermission')
          """
        : """
          SELECT tc.table_name AS "TableName", kcu.column_name AS "ColumnName"
          FROM information_schema.table_constraints tc
          JOIN information_schema.key_column_usage kcu
            ON kcu.constraint_catalog = tc.constraint_catalog
           AND kcu.constraint_schema = tc.constraint_schema
           AND kcu.constraint_name = tc.constraint_name
           AND kcu.table_name = tc.table_name
          WHERE tc.constraint_type = 'PRIMARY KEY'
            AND tc.table_schema = 'public'
            AND tc.table_name IN ('Sys_Permission', 'User_Module', 'Sys_RoleName', 'Sys_RolePermission')
          """;

    public static PermissionCatalogueSchemaValidation Validate(
        IReadOnlyList<PermissionCatalogueSchemaColumn> columns,
        IReadOnlyList<PermissionCataloguePrimaryKeyColumn> keyColumns,
        bool sqlServer)
    {
        var errors = new List<string>();
        var dictionary = new Dictionary<string, PermissionCatalogueSchemaColumn>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in columns)
            dictionary.TryAdd(PermissionCatalogueDatabaseSchema.Key(column.TableName, column.ColumnName), column);

        var schema = new PermissionCatalogueDatabaseSchema(dictionary);
        foreach (var spec in RequiredColumns)
        {
            var column = schema.FindColumn(spec.Table, spec.Name);
            if (column is null)
            {
                errors.Add($"Required column {spec.Table}.{spec.Name} is missing.");
                continue;
            }

            if (!IsCompatibleType(column, spec, sqlServer))
                errors.Add($"{spec.Table}.{spec.Name} has unsupported database type '{column.DataType}'.");
            if (column.IsNullable != spec.Nullable)
                errors.Add($"{spec.Table}.{spec.Name} must be {(spec.Nullable ? "nullable" : "NOT NULL")}.");
            if (spec.MaximumLength is not null &&
                (column.CharacterLength is null ||
                 (column.CharacterLength.Value != -1 && column.CharacterLength.Value < spec.MaximumLength.Value)))
                errors.Add($"{spec.Table}.{spec.Name} must support at least {spec.MaximumLength.Value} characters.");

            if (spec.IdentityMustBe is not null && column.IsIdentity != spec.IdentityMustBe.Value)
                errors.Add($"{spec.Table}.{spec.Name} must not be an identity/generated column.");
            if (spec.Table == "Sys_Permission" &&
                column.DataType.Equals("datetime2", StringComparison.OrdinalIgnoreCase) &&
                column.Scale is < 0 or > 7)
                errors.Add($"Sys_Permission.{spec.Name} has an unsupported datetime2 scale.");
            if (spec.Table == "Sys_Permission" &&
                column.DataType.Equals("timestamp without time zone", StringComparison.OrdinalIgnoreCase) &&
                column.Scale is < 0 or > 6)
                errors.Add($"Sys_Permission.{spec.Name} has an unsupported PostgreSQL timestamp precision.");
        }

        var permissionColumns = columns.Where(column =>
            column.TableName.Equals("Sys_Permission", StringComparison.OrdinalIgnoreCase)).ToArray();
        var requiredNames = RequiredColumns
            .Where(spec => spec.Table.Equals("Sys_Permission", StringComparison.OrdinalIgnoreCase))
            .Select(spec => spec.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var extra in permissionColumns.Where(column => !requiredNames.Contains(column.ColumnName)))
        {
            if (!extra.IsNullable && !extra.HasDefault && !extra.IsIdentity && !extra.IsComputed)
                errors.Add($"Sys_Permission.{extra.ColumnName} is an unsupported required column without a default.");
        }

        foreach (var expected in PrimaryKeys)
        {
            var actual = keyColumns
                .Where(column => column.TableName.Equals(expected.Key, StringComparison.OrdinalIgnoreCase))
                .Select(column => column.ColumnName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!actual.SetEquals(expected.Value))
                errors.Add($"{expected.Key} must have primary key columns: {string.Join(", ", expected.Value)}.");
        }

        return new PermissionCatalogueSchemaValidation(schema, errors);
    }

    private static bool IsCompatibleType(PermissionCatalogueSchemaColumn actual, ColumnSpec expected, bool sqlServer)
    {
        var type = actual.DataType.Trim().ToLowerInvariant();
        return expected.Kind switch
        {
            "integer" => sqlServer ? type == "int" : type == "integer",
            "boolean" => sqlServer ? type == "bit" : type == "boolean",
            "text" => sqlServer
                ? expected.UnicodeRequired
                    ? type is "nvarchar" or "nchar"
                    : type is "nvarchar" or "nchar" or "varchar" or "char"
                : type is "character varying" or "character" or "text",
            "timestamp" => sqlServer
                ? type is "datetime" or "datetime2"
                : type == "timestamp without time zone",
            _ => false
        };
    }

    private sealed record ColumnSpec(
        string Table,
        string Name,
        string Kind,
        bool Nullable,
        int? MaximumLength = null,
        bool UnicodeRequired = false,
        bool? IdentityMustBe = null);
}

public static class PermissionCatalogueDatePrecision
{
    public static string? Validate(DateTime value, bool sqlServer, string targetType, int? targetScale, string field)
    {
        if (sqlServer && targetType.Equals("datetime", StringComparison.OrdinalIgnoreCase))
        {
            if (value < SqlDateTime.MinValue.Value || value > SqlDateTime.MaxValue.Value)
                return $"{field} is outside the SQL Server datetime range (1753-01-01 through 9999-12-31 23:59:59.997).";

            // SQL datetime uses 1/300-second storage, but ADO.NET decodes it to
            // millisecond-rounded DateTime values (.003/.007, not .0033333).
            // Compare the actual codec round trip, not the ideal storage fraction.
            if (new SqlDateTime(value).Value.Ticks != value.Ticks)
                return $"{field} cannot round-trip through SQL Server datetime 1/300-second storage without changing its decoded value.";
            return null;
        }

        var scale = targetScale ?? (sqlServer ? 7 : 6);
        var maximumScale = sqlServer ? 7 : 6;
        if (scale < 0 || scale > maximumScale)
            return $"{field} targets an unsupported database timestamp precision.";

        long quantumTicks = 1;
        for (var digit = scale; digit < 7; digit++) quantumTicks *= 10;
        if (value.Ticks % quantumTicks != 0)
            return $"{field} has fractional precision that the target {targetType}({scale.ToString(CultureInfo.InvariantCulture)}) column cannot preserve.";
        return null;
    }
}