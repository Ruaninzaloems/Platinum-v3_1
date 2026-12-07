using System.Data;
using System.Data.Common;
using System.Reflection;
using Dapper;

namespace Assets.PermissionCatalogue;

public sealed class PermissionCatalogueService(Func<DbConnection> createConnection, bool sqlServer)
{
    private readonly string permissionTable = sqlServer
        ? "[dbo].[Sys_Permission]" : "public.\"Sys_Permission\"";
    private readonly string moduleTable = sqlServer
        ? "[dbo].[User_Module]" : "public.\"User_Module\"";
    private readonly string roleTable = sqlServer
        ? "[dbo].[Sys_RoleName]" : "public.\"Sys_RoleName\"";
    private readonly string rolePermissionTable = sqlServer
        ? "[dbo].[Sys_RolePermission]" : "public.\"Sys_RolePermission\"";

    public Task<PermissionCataloguePage> GetPermissionsAsync(int? moduleId, int? roleId, int page, int pageSize) =>
        RunDatabaseAsync(async () =>
        {
            ValidateFilters(moduleId, roleId);
            ValidatePage(page, pageSize);
            await using var connection = createConnection();
            await connection.OpenAsync();
            var total = await connection.ExecuteScalarAsync<int>(
                BuildPermissionCountQuery(sqlServer, permissionTable, rolePermissionTable),
                new { ModuleId = moduleId, RoleId = roleId });
            var items = (await connection.QueryAsync<PermissionCatalogueItem>(
                BuildPermissionQuery(sqlServer, permissionTable, moduleTable, rolePermissionTable, paged: true),
                new
                {
                    ModuleId = moduleId,
                    RoleId = roleId,
                    Offset = (long)(page - 1) * pageSize,
                    PageSize = pageSize
                })).AsList();
            return new PermissionCataloguePage(items, total, page, pageSize);
        });

    public Task<IReadOnlyList<PermissionCatalogueChoice>> GetModulesAsync() =>
        RunDatabaseAsync<IReadOnlyList<PermissionCatalogueChoice>>(async () =>
        {
            await using var connection = createConnection();
            await connection.OpenAsync();
            var rows = await connection.QueryAsync<PermissionCatalogueChoice>(
                BuildModuleChoicesQuery(sqlServer, permissionTable, moduleTable));
            return rows.AsList();
        });

    public Task<IReadOnlyList<PermissionCatalogueChoice>> GetRolesAsync() =>
        RunDatabaseAsync<IReadOnlyList<PermissionCatalogueChoice>>(async () =>
        {
            await using var connection = createConnection();
            await connection.OpenAsync();
            var rows = await connection.QueryAsync<PermissionCatalogueChoice>(
                $"""
                 SELECT r.{Column("Role_ID")} AS {Alias("Id")},
                        r.{Column("RoleDesc")} AS {Alias("Description")},
                        {BooleanProjection("r." + Column("Enabled"))} AS {Alias("Enabled")}
                 FROM {roleTable} r
                 ORDER BY r.{Column("RoleDesc")}, r.{Column("Role_ID")}
                 """);
            return rows.AsList();
        });

    public Task<byte[]> ExportAsync(int? moduleId, int? roleId) =>
        RunDatabaseAsync(async () =>
        {
            ValidateFilters(moduleId, roleId);
            await using var connection = createConnection();
            await connection.OpenAsync();
            var items = (await connection.QueryAsync<PermissionCatalogueItem>(
                BuildPermissionQuery(sqlServer, permissionTable, moduleTable, rolePermissionTable, paged: false),
                new { ModuleId = moduleId, RoleId = roleId })).AsList();
            return PermissionCatalogueWorkbook.CreateExport(items);
        });

    public Task<byte[]> CreateTemplateAsync() =>
        RunDatabaseAsync(async () =>
        {
            await using var connection = createConnection();
            await connection.OpenAsync();
            await connection.ExecuteAsync($"""
                SELECT {Column("Permission_ID")}, {Column("ModuleID")}, {Column("ModuleHeader")},
                       {Column("LevelDesc")}, {Column("PageName")}, {Column("PermissionName")},
                       {Column("PermissionDesc")}, {Column("DisplayOrder")}, {Column("Enabled")},
                       {Column("DateCaptured")}, {Column("DeveloperWhoCaptured")}
                FROM {permissionTable}
                WHERE 1 = 0
                """);
            return PermissionCatalogueWorkbook.CreateTemplate();
        });

    public Task<PermissionImportResult> ImportAsync(byte[] content) =>
        RunDatabaseAsync(async () =>
        {
            var input = PermissionCatalogueWorkbook.Parse(content);
            await using var connection = createConnection();
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable);
            await LockImportTablesAsync(connection, transaction);

            var columns = (await connection.QueryAsync<PermissionCatalogueSchemaColumn>(
                PermissionCatalogueSchemaContract.BuildColumnMetadataQuery(sqlServer),
                transaction: transaction)).AsList();
            var primaryKeys = (await connection.QueryAsync<PermissionCataloguePrimaryKeyColumn>(
                PermissionCatalogueSchemaContract.BuildPrimaryKeyMetadataQuery(sqlServer),
                transaction: transaction)).AsList();
            var schemaValidation = PermissionCatalogueSchemaContract.Validate(columns, primaryKeys, sqlServer);
            if (schemaValidation.Errors.Count > 0)
                throw new PermissionCatalogueException(
                    503,
                    "Permission catalogue setup is incompatible with the supported legacy security schema.",
                    schemaValidation.Errors);

            var dateErrors = ValidateDatePrecision(input, schemaValidation.Schema);
            if (dateErrors.Count > 0)
                throw PermissionCatalogueException.Invalid(dateErrors.ToArray());

            var modules = (await connection.QueryAsync<PermissionCatalogueChoice>(
                $"""
                 SELECT {Column("Module_ID")} AS {Alias("Id")},
                        {Column("ModuleDesc")} AS {Alias("Description")},
                        {BooleanLiteral()} AS {Alias("Enabled")}
                 FROM {moduleTable}
                 ORDER BY {Column("Module_ID")}
                 """, transaction: transaction)).AsList();

            var existing = (await connection.QueryAsync<PermissionCatalogueItem>(
                BuildPermissionQuery(sqlServer, permissionTable, moduleTable, rolePermissionTable,
                    paged: false, includeFilters: false), transaction: transaction)).AsList();

            var unresolved = new HashSet<int>();
            foreach (var ids in BuildGrantLookupBatches(input.Select(row => row.Definition.Id), sqlServer))
            {
                var query = $"""
                    SELECT DISTINCT {Column("PermissionID")}
                    FROM {rolePermissionTable}
                    WHERE {Column("PermissionID")} {(sqlServer ? "IN @Ids" : "= ANY(@Ids)")}
                    """;
                unresolved.UnionWith(await connection.QueryAsync<int>(
                    query, new { Ids = ids }, transaction));
            }

            var plan = PermissionCatalogueImportPlanner.Plan(input, modules, existing, unresolved);
            if (plan.Errors.Count > 0)
                throw PermissionCatalogueException.Invalid(plan.Errors.ToArray());

            foreach (var item in plan.Inserts)
                await InsertPermissionAsync(connection, transaction, item);

            await transaction.CommitAsync();
            return new PermissionImportResult(plan.Inserts.Count, plan.Skipped, plan.Duplicates);
        });

    public static string BuildPermissionQuery(
        bool sqlServer,
        string? permissionTable = null,
        string? moduleTable = null,
        string? rolePermissionTable = null,
        bool paged = false,
        bool includeFilters = true)
    {
        permissionTable ??= sqlServer ? "[dbo].[Sys_Permission]" : "public.\"Sys_Permission\"";
        moduleTable ??= sqlServer ? "[dbo].[User_Module]" : "public.\"User_Module\"";
        rolePermissionTable ??= sqlServer ? "[dbo].[Sys_RolePermission]" : "public.\"Sys_RolePermission\"";
        var c = (string name) => sqlServer ? $"[{name}]" : $"\"{name}\"";
        var a = (string name) => sqlServer ? $"[{name}]" : $"\"{name}\"";
        var unknownModule = sqlServer
            ? "CONCAT('Unknown module (', CAST(p.[ModuleID] AS varchar(20)), ')')"
            : "('Unknown module (' || p.\"ModuleID\"::text || ')')";
        var filters = includeFilters
            ? $"""
               WHERE (@ModuleId IS NULL OR p.{c("ModuleID")} = @ModuleId)
                 AND (@RoleId IS NULL OR EXISTS (
                     SELECT 1 FROM {rolePermissionTable} rp
                     WHERE rp.{c("PermissionID")} = p.{c("Permission_ID")}
                       AND rp.{c("RoleID")} = @RoleId))
               """
            : "";
        var page = paged
            ? sqlServer ? "OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY" : "LIMIT @PageSize OFFSET @Offset"
            : "";
        var order = $"ORDER BY p.{c("ModuleID")}, p.{c("DisplayOrder")}, p.{c("Permission_ID")}";

        return $"""
            SELECT p.{c("Permission_ID")} AS {a("Id")},
                   p.{c("ModuleID")} AS {a("ModuleId")},
                   COALESCE(m.{c("ModuleDesc")}, {unknownModule}) AS {a("ModuleDescription")},
                   p.{c("ModuleHeader")} AS {a("ModuleHeader")},
                   p.{c("LevelDesc")} AS {a("Level")},
                   p.{c("PageName")} AS {a("Page")},
                   p.{c("PermissionName")} AS {a("Name")},
                   p.{c("PermissionDesc")} AS {a("Description")},
                   p.{c("DisplayOrder")} AS {a("DisplayOrder")},
                   p.{c("Enabled")} AS {a("Enabled")},
                   p.{c("TypeDesc")} AS {a("TypeDescription")},
                   p.{c("DateCaptured")} AS {a("DateCaptured")},
                   p.{c("DeveloperWhoCaptured")} AS {a("DeveloperWhoCaptured")},
                   p.{c("DateModified")} AS {a("DateModified")},
                   p.{c("DeveloperWhoModified")} AS {a("DeveloperWhoModified")}
            FROM {permissionTable} p
            LEFT JOIN {moduleTable} m ON m.{c("Module_ID")} = p.{c("ModuleID")}
            {filters}
            {order}
            {page}
            """;
    }

    public static string BuildPermissionCountQuery(
        bool sqlServer,
        string? permissionTable = null,
        string? rolePermissionTable = null)
    {
        permissionTable ??= sqlServer ? "[dbo].[Sys_Permission]" : "public.\"Sys_Permission\"";
        rolePermissionTable ??= sqlServer ? "[dbo].[Sys_RolePermission]" : "public.\"Sys_RolePermission\"";
        var permissionId = sqlServer ? "p.[Permission_ID]" : "p.\"Permission_ID\"";
        var moduleId = sqlServer ? "p.[ModuleID]" : "p.\"ModuleID\"";
        var linkPermissionId = sqlServer ? "rp.[PermissionID]" : "rp.\"PermissionID\"";
        var roleIdColumn = sqlServer ? "rp.[RoleID]" : "rp.\"RoleID\"";
        return $"""
            SELECT COUNT(*)
            FROM {permissionTable} p
            WHERE (@ModuleId IS NULL OR {moduleId} = @ModuleId)
              AND (@RoleId IS NULL OR EXISTS (
                  SELECT 1 FROM {rolePermissionTable} rp
                  WHERE {linkPermissionId} = {permissionId} AND {roleIdColumn} = @RoleId))
            """;
    }

    public static string BuildModuleChoicesQuery(bool sqlServer, string? permissionTable = null, string? moduleTable = null)
    {
        permissionTable ??= sqlServer ? "[dbo].[Sys_Permission]" : "public.\"Sys_Permission\"";
        moduleTable ??= sqlServer ? "[dbo].[User_Module]" : "public.\"User_Module\"";
        var moduleId = sqlServer ? "[Module_ID]" : "\"Module_ID\"";
        var moduleDesc = sqlServer ? "[ModuleDesc]" : "\"ModuleDesc\"";
        var pModuleId = sqlServer ? "p.[ModuleID]" : "p.\"ModuleID\"";
        var moduleRef = sqlServer ? "m.[Module_ID]" : "m.\"Module_ID\"";
        var enabled = sqlServer ? "CAST(1 AS bit)" : "TRUE";
        var unknownDesc = sqlServer
            ? "CONCAT('Unknown module (', CAST(p.[ModuleID] AS varchar(20)), ')')"
            : "('Unknown module (' || p.\"ModuleID\"::text || ')')";
        var aliasId = sqlServer ? "[Id]" : "\"Id\"";
        var aliasDescription = sqlServer ? "[Description]" : "\"Description\"";
        var aliasEnabled = sqlServer ? "[Enabled]" : "\"Enabled\"";
        return $"""
            SELECT {moduleId} AS {aliasId}, {moduleDesc} AS {aliasDescription}, {enabled} AS {aliasEnabled}
            FROM {moduleTable}
            UNION
            SELECT DISTINCT {pModuleId} AS {aliasId}, {unknownDesc} AS {aliasDescription}, {enabled} AS {aliasEnabled}
            FROM {permissionTable} p
            WHERE NOT EXISTS (SELECT 1 FROM {moduleTable} m WHERE {moduleRef} = {pModuleId})
            ORDER BY {aliasDescription}, {aliasId}
            """;
    }

    private async Task InsertPermissionAsync(
        DbConnection connection,
        DbTransaction transaction,
        PermissionCatalogueItem item)
    {
        await connection.ExecuteAsync($"""
            INSERT INTO {permissionTable}
                ({Column("Permission_ID")}, {Column("ModuleID")}, {Column("ModuleHeader")},
                 {Column("LevelDesc")}, {Column("PageName")}, {Column("PermissionName")},
                 {Column("PermissionDesc")}, {Column("DisplayOrder")}, {Column("Enabled")},
                 {Column("DateCaptured")}, {Column("DeveloperWhoCaptured")}, {Column("DateModified")},
                 {Column("DeveloperWhoModified")}, {Column("TypeDesc")})
            VALUES
                (@Id, @ModuleId, @ModuleHeader, @Level, @Page, @Name, @Description,
                 @DisplayOrder, @Enabled, @DateCaptured, @DeveloperWhoCaptured, @DateModified,
                 @DeveloperWhoModified, @TypeDescription)
            """, BuildInsertParameters(item, sqlServer), transaction);
    }

    // Dapper expands SQL Server IN lists to one parameter per ID. Keep every
    // lookup below its 2,100-parameter ceiling, inside the same locked transaction.
    public static IEnumerable<int[]> BuildGrantLookupBatches(IEnumerable<int> ids, bool sqlServer) =>
        ids.Distinct().Chunk(sqlServer ? 2000 : 5000);

    public static DynamicParameters BuildInsertParameters(PermissionCatalogueItem item, bool sqlServer)
    {
        var parameters = new DynamicParameters(new
        {
            item.Id, item.ModuleId, item.ModuleHeader, item.Level, item.Page, item.Name,
            item.Description, item.DisplayOrder, item.Enabled, item.DateCaptured,
            item.DeveloperWhoCaptured, item.DateModified, item.DeveloperWhoModified,
            item.TypeDescription
        });
        if (sqlServer)
        {
            // SqlClient otherwise infers legacy datetime, which can round values
            // or reject dates valid for datetime2. Legacy datetime table columns
            // still apply their validated conversion on assignment.
            parameters.Add("DateCaptured", item.DateCaptured, DbType.DateTime2, scale: 7);
            parameters.Add("DateModified", item.DateModified, DbType.DateTime2, scale: 7);
        }
        return parameters;
    }

    private async Task LockImportTablesAsync(DbConnection connection, DbTransaction transaction)
    {
        if (sqlServer)
        {
            // Match the established role-assignment write order: links first, definitions second.
            await connection.ExecuteScalarAsync<long>(
                $"SELECT COUNT_BIG(*) FROM {rolePermissionTable} WITH (TABLOCKX, HOLDLOCK)", transaction: transaction);
            await connection.ExecuteScalarAsync<long>(
                $"SELECT COUNT_BIG(*) FROM {permissionTable} WITH (TABLOCKX, HOLDLOCK)", transaction: transaction);
            await connection.ExecuteScalarAsync<long>(
                $"SELECT COUNT_BIG(*) FROM {moduleTable} WITH (TABLOCKX, HOLDLOCK)", transaction: transaction);
            return;
        }

        await connection.ExecuteAsync($"LOCK TABLE {rolePermissionTable} IN ACCESS EXCLUSIVE MODE", transaction: transaction);
        await connection.ExecuteAsync($"LOCK TABLE {permissionTable} IN ACCESS EXCLUSIVE MODE", transaction: transaction);
        await connection.ExecuteAsync($"LOCK TABLE {moduleTable} IN SHARE ROW EXCLUSIVE MODE", transaction: transaction);
    }

    private List<string> ValidateDatePrecision(
        IReadOnlyList<PermissionImportRow> rows,
        PermissionCatalogueDatabaseSchema schema)
    {
        var errors = new List<string>();
        foreach (var row in rows)
        {
            Validate("DateCaptured", row.Definition.DateCaptured);
            if (row.Definition.DateModified is { } modified)
                Validate("DateModified", modified);

            void Validate(string field, DateTime value)
            {
                var column = schema.FindColumn("Sys_Permission", field)!;
                var error = PermissionCatalogueDatePrecision.Validate(
                    value, sqlServer, column.DataType, column.Scale, field);
                if (error is not null) errors.Add($"Row {row.Row}: {error}");
            }
        }
        return errors;
    }

    private string Column(string name) => sqlServer ? $"[{name}]" : $"\"{name}\"";
    private static string Alias(string name) => $"\"{name}\"";
    private string BooleanLiteral() => sqlServer ? "CAST(1 AS bit)" : "TRUE";
    private string BooleanProjection(string expression) => sqlServer ? $"CAST({expression} AS bit)" : expression;

    private static void ValidateFilters(int? moduleId, int? roleId)
    {
        if (moduleId is < 1) throw PermissionCatalogueException.Invalid("moduleId must be a positive integer.");
        if (roleId is < 1) throw PermissionCatalogueException.Invalid("roleId must be a positive integer.");
    }

    private static void ValidatePage(int page, int pageSize)
    {
        if (page < 1 || pageSize is < 1 or > 100)
            throw PermissionCatalogueException.Invalid("page must be at least 1 and pageSize must be between 1 and 100.");
    }

    private static async Task<T> RunDatabaseAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation();
        }
        catch (PermissionCatalogueException)
        {
            throw;
        }
        catch (Exception ex) when (IsMissingSchema(ex))
        {
            throw PermissionCatalogueException.Setup(
                "Required Sys_Permission, Sys_RolePermission, Sys_RoleName, or User_Module tables/columns are missing. Apply the approved legacy security-catalogue schema setup.");
        }
        catch (Exception ex) when (IsConcurrencyFailure(ex))
        {
            throw PermissionCatalogueException.Conflict(
                "A concurrent catalogue or role-link change prevented the import. No permissions were inserted; retry after reviewing the current catalogue.");
        }
    }

    private static bool IsMissingSchema(Exception exception)
    {
        var code = ReadProviderCode(exception);
        return code is "208" or "207" or "42P01" or "42703";
    }

    private static bool IsConcurrencyFailure(Exception exception)
    {
        var code = ReadProviderCode(exception);
        return code is "1205" or "3960" or "40001" or "40P01" or "23505";
    }

    private static string? ReadProviderCode(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            var property = current.GetType().GetProperty("Number", BindingFlags.Public | BindingFlags.Instance)
                ?? current.GetType().GetProperty("SqlState", BindingFlags.Public | BindingFlags.Instance);
            var value = property?.GetValue(current)?.ToString();
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        return null;
    }
}