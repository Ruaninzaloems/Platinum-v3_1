using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using Dapper;

namespace Assets.SecurityMaintenance;

/// <summary>
/// Shared maintenance implementation for both database backends. Initial credentials use
/// EMS-compatible PBKDF2-SHA1 with 100,000 iterations, 24-byte salt and 24-byte hash.
/// </summary>
public sealed class SecurityMaintenanceService(Func<DbConnection> createConnection, bool sqlServer)
{
    private readonly string _userTable = sqlServer
        ? "[dbo].[User_UserDetail]" : "public.\"User_UserDetail\"";
    private readonly string _userRolesTable = sqlServer
        ? "[dbo].[User_UserRoles]" : "public.\"User_UserRoles\"";
    private readonly string _roleTable = sqlServer
        ? "[dbo].[Sys_RoleName]" : "public.\"Sys_RoleName\"";
    private readonly string _rolePermissionsTable = sqlServer
        ? "[dbo].[Sys_RolePermission]" : "public.\"Sys_RolePermission\"";
    private readonly string _permissionTable = sqlServer
        ? "[dbo].[Sys_Permission]" : "public.\"Sys_Permission\"";
    private readonly string _departmentTable = sqlServer
        ? "[dbo].[Const_Department]" : "public.\"Const_Department\"";

    public async Task<object> GetUsersAsync(string? search, int page, int pageSize)
    {
        ValidatePage(page, pageSize);
        var pattern = $"%{(search ?? "").Trim()}%";
        using var connection = createConnection();
        var total = await connection.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM {_userTable}
            WHERE LOWER("UserName") LIKE LOWER(@Pattern)
            """, new { Pattern = pattern });
        var pageSql = sqlServer
            ? "OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY"
            : "LIMIT @PageSize OFFSET @Offset";
        var items = (await connection.QueryAsync<UserListItem>($"""
            SELECT u."User_ID" AS "Id", u."UserName" AS "Username",
                   u."FirstName" AS "FirstName", u."LastName" AS "LastName",
                   u."eMail" AS "Email", u."TelNo" AS "Phone", u."Company" AS "Company",
                   u."Enabled" AS "Enabled",
                   (SELECT COUNT(*) FROM {_userRolesTable} ur
                    WHERE ur."UserID" = u."User_ID") AS "RoleCount"
            FROM {_userTable} u
            WHERE LOWER(u."UserName") LIKE LOWER(@Pattern)
            ORDER BY u."User_ID"
            {pageSql}
            """, new { Pattern = pattern, Offset = (page - 1) * pageSize, PageSize = pageSize })).AsList();
        return new { items, total, page, pageSize };
    }

    public async Task<UserDetail> GetUserAsync(int id)
    {
        using var connection = createConnection();
        await connection.OpenAsync();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        var parent = await ReadUserAsync(connection, transaction, id, lockForUpdate: false);
        if (parent is null) throw Missing("User");
        var links = await ReadMembershipsAsync(connection, transaction, id, lockForUpdate: false);
        var linkedRoleIds = await FindRolesAsync(connection, transaction, links.Select(link => link.RoleId).Distinct().ToArray());
        var detail = BuildUserDetail(parent, links, linkedRoleIds);
        transaction.Commit();
        return detail;
    }

    public async Task<UserDetail> SaveUserAsync(int? id, UserSaveRequest request, int actorId)
    {
        ArgumentNullException.ThrowIfNull(request);
        SecurityMaintenanceRules.ValidateUserRequest(request, id.HasValue);
        var roles = request.RoleIds!.Distinct().Order().ToArray();
        var now = DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Unspecified);
        string? passwordHash = id.HasValue ? null : SecurityMaintenancePassword.CreateInitialHash(request.Password!);

        try
        {
            using var connection = createConnection();
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            UserRow? current = null;
            List<MembershipRow> memberships = [];
            if (id.HasValue)
            {
                current = await ReadUserAsync(connection, transaction, id.Value, lockForUpdate: true);
                if (current is null) throw Missing("User");
                memberships = await ReadMembershipsAsync(connection, transaction, id.Value, lockForUpdate: true);
                var linkedRolesForVersion = await FindRolesAsync(connection, transaction,
                    memberships.Select(link => link.RoleId).Distinct().ToArray());
                var currentVersion = BuildUserDetail(current, memberships, linkedRolesForVersion).Version;
                if (!FixedVersionEquals(currentVersion, request.Version))
                    throw Stale();
            }

            var departmentUnchanged = current is not null && current.DepartmentId == request.DepartmentId;
            if (request.DepartmentId.HasValue && !departmentUnchanged &&
                !await IsEnabledDepartmentAsync(connection, transaction, request.DepartmentId.Value))
                throw Invalid("Select an existing enabled department.");

            var existingRoles = await FindRolesAsync(connection, transaction, roles);
            if (existingRoles.Count != roles.Length)
                throw Invalid("One or more selected roles no longer exist.");
            if (memberships.Any(link => roles.Contains(link.RoleId) &&
                                        (link.DelegatedByUserId is not null ||
                                         link.DelegationStart is not null ||
                                         link.DelegationExpiry is not null)))
                throw Invalid("A delegated or retained role cannot also be assigned directly.");

            var username = request.Username!.Trim();
            var existingUserId = await FindUserIdByNameAsync(connection, transaction, username, id);
            if (existingUserId.HasValue && existingUserId.Value != id)
                throw Duplicate("A user with this username already exists.");

            int userId;
            if (id is null)
            {
                userId = await InsertUserAsync(connection, transaction, request, username,
                    passwordHash!, actorId, now);
            }
            else
            {
                userId = id.Value;
                await UpdateUserAsync(connection, transaction, userId, request, username, actorId, now);
            }

            var currentRoleIds = memberships.Count == 0
                ? new HashSet<int>()
                : await FindRolesAsync(connection, transaction, memberships.Select(link => link.RoleId).Distinct().ToArray());
            var directRoleIds = memberships
                .Where(link => IsDirectMembership(link, currentRoleIds))
                .Select(link => link.RoleId)
                .ToHashSet();

            foreach (var removeId in directRoleIds.Except(roles))
                await connection.ExecuteAsync($"""
                    DELETE FROM {_userRolesTable}
                    WHERE "UserID" = @UserId AND "RoleID" = @RoleId
                      AND "DelegatedByUserID" IS NULL
                      AND "DelegationStart" IS NULL AND "DelegationExpiry" IS NULL
                    """, new { UserId = userId, RoleId = removeId }, transaction);

            foreach (var addId in roles.Except(directRoleIds))
            {
                if (memberships.Any(link => link.RoleId == addId))
                    throw Invalid("A delegated or retained role cannot also be assigned directly.");
                await connection.ExecuteAsync($"""
                    INSERT INTO {_userRolesTable}
                        ("UserID", "RoleID", "DelegatedByUserID", "DelegationStart", "DelegationExpiry")
                    VALUES (@UserId, @RoleId, NULL, NULL, NULL)
                    """, new { UserId = userId, RoleId = addId }, transaction);
            }

            var saved = await ReadUserAsync(connection, transaction, userId, lockForUpdate: false);
            var savedLinks = await ReadMembershipsAsync(connection, transaction, userId, lockForUpdate: false);
            var savedRoleIds = await FindRolesAsync(connection, transaction, savedLinks.Select(link => link.RoleId).Distinct().ToArray());
            transaction.Commit();
            return BuildUserDetail(saved!, savedLinks, savedRoleIds);
        }
        catch (Exception ex) when (IsUniqueViolation(ex))
        {
            throw Duplicate("A user with this username already exists.");
        }
        catch (Exception ex) when (IsConcurrencyFailure(ex))
        {
            throw Stale();
        }
    }

    public async Task<object> GetRolesAsync(string? search, int page, int pageSize)
    {
        ValidatePage(page, pageSize);
        var pattern = $"%{(search ?? "").Trim()}%";
        using var connection = createConnection();
        var total = await connection.ExecuteScalarAsync<int>($"""
            SELECT COUNT(*) FROM {_roleTable}
            WHERE LOWER("RoleDesc") LIKE LOWER(@Pattern)
            """, new { Pattern = pattern });
        var pageSql = sqlServer
            ? "OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY"
            : "LIMIT @PageSize OFFSET @Offset";
        var items = (await connection.QueryAsync<RoleListItem>($"""
            SELECT r."Role_ID" AS "Id", r."RoleDesc" AS "Description",
                   r."Enabled" AS "Enabled",
                   (SELECT COUNT(*) FROM {_rolePermissionsTable} rp
                    WHERE rp."RoleID" = r."Role_ID") AS "PermissionCount"
            FROM {_roleTable} r
            WHERE LOWER(r."RoleDesc") LIKE LOWER(@Pattern)
            ORDER BY r."Role_ID"
            {pageSql}
            """, new { Pattern = pattern, Offset = (page - 1) * pageSize, PageSize = pageSize })).AsList();
        return new { items, total, page, pageSize };
    }

    public async Task<IReadOnlyList<RoleChoice>> GetRoleChoicesAsync()
    {
        using var connection = createConnection();
        var rows = await connection.QueryAsync<RoleChoice>($"""
            SELECT "Role_ID" AS "Id", "RoleDesc" AS "Description", "Enabled" AS "Enabled"
            FROM {_roleTable}
            ORDER BY "RoleDesc", "Role_ID"
            """);
        return rows.AsList();
    }

    public async Task<RoleDetail> GetRoleAsync(int id)
    {
        using var connection = createConnection();
        await connection.OpenAsync();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        var parent = await ReadRoleAsync(connection, transaction, id, lockForUpdate: true);
        if (parent is null) throw Missing("Role");
        var links = await ReadRolePermissionIdsAsync(connection, transaction, id, lockForUpdate: true);
        var detail = await BuildRoleDetailAsync(connection, transaction, parent, links);
        transaction.Commit();
        return detail;
    }

    public async Task<RoleDetail> SaveRoleAsync(int? id, RoleSaveRequest request, int actorId)
    {
        ArgumentNullException.ThrowIfNull(request);
        SecurityMaintenanceRules.ValidateRoleRequest(request, id.HasValue);
        var permissionIds = request.PermissionIds!.Distinct().Order().ToArray();
        var now = DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Unspecified);

        try
        {
            using var connection = createConnection();
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            RoleRow? current = null;
            List<int> oldLinks = [];
            List<PermissionMeta> oldMeta = [];
            if (id.HasValue)
            {
                current = await ReadRoleAsync(connection, transaction, id.Value, lockForUpdate: true);
                if (current is null) throw Missing("Role");
                oldLinks = await ReadRolePermissionIdsAsync(connection, transaction, id.Value, lockForUpdate: true);
                oldMeta = await ReadPermissionMetadataAsync(connection, transaction, oldLinks, lockForUpdate: true);
                var currentDetail = BuildRoleDetail(current, oldLinks, oldMeta);
                if (!FixedVersionEquals(currentDetail.Version, request.Version))
                    throw Stale();
            }

            var description = request.Description!.Trim();
            if (current is null || !string.Equals(current.Description, description, StringComparison.OrdinalIgnoreCase))
            {
                var existing = await FindRoleIdByDescriptionAsync(connection, transaction, description, id);
                if (existing.HasValue && existing.Value != id)
                    throw Duplicate("A role with this description already exists.");
            }

            var permitted = await ReadPermissionMetadataAsync(connection, transaction, permissionIds, lockForUpdate: true);
            var oldSecurityLinks = SecurityMaintenanceRules.ClassifyRolePermissionLinks(oldLinks,
                oldMeta.Select(permission => (permission.Id, permission.ModuleId, permission.Enabled)).ToArray());
            var previousAssetLinks = oldSecurityLinks.Where(permission => permission.ModuleId == 8)
                .Select(permission => permission.PermissionId).ToHashSet();
            SecurityMaintenanceRules.ValidatePermissionAssignments(permissionIds,
                permitted.Select(permission => (permission.Id, permission.ModuleId, permission.Enabled)).ToArray(),
                previousAssetLinks);

            int roleId;
            if (id is null)
                roleId = await InsertRoleAsync(connection, transaction, description, request.Enabled, actorId, now);
            else
            {
                roleId = id.Value;
                await UpdateRoleAsync(connection, transaction, roleId, description, request.Enabled, actorId, now);
            }

            var linkChanges = SecurityMaintenanceRules.GetRolePermissionChanges(oldSecurityLinks, permissionIds);
            foreach (var removeId in linkChanges.RemovePermissionIds)
                await connection.ExecuteAsync($"""
                    DELETE FROM {_rolePermissionsTable}
                    WHERE "RoleID" = @RoleId AND "PermissionID" = @PermissionId
                    """, new { RoleId = roleId, PermissionId = removeId }, transaction);

            foreach (var addId in linkChanges.AddPermissionIds)
                await connection.ExecuteAsync($"""
                    INSERT INTO {_rolePermissionsTable} ("RoleID", "PermissionID")
                    VALUES (@RoleId, @PermissionId)
                    """, new { RoleId = roleId, PermissionId = addId }, transaction);

            var saved = await ReadRoleAsync(connection, transaction, roleId, lockForUpdate: false);
            var savedLinks = await ReadRolePermissionIdsAsync(connection, transaction, roleId, lockForUpdate: false);
            var savedMeta = await ReadPermissionMetadataAsync(connection, transaction, savedLinks, lockForUpdate: true);
            transaction.Commit();
            return BuildRoleDetail(saved!, savedLinks, savedMeta);
        }
        catch (Exception ex) when (IsUniqueViolation(ex))
        {
            throw Duplicate("A role with this description already exists.");
        }
        catch (Exception ex) when (IsConcurrencyFailure(ex))
        {
            throw Stale();
        }
    }

    public async Task<IReadOnlyList<PermissionOption>> GetPermissionsAsync()
    {
        using var connection = createConnection();
        var rows = await connection.QueryAsync<PermissionOption>($"""
            SELECT "Permission_ID" AS "Id", "ModuleID" AS "ModuleId",
                   "TypeDesc" AS "Area", "PageName" AS "Page", "LevelDesc" AS "Level",
                   "PermissionName" AS "Name", "PermissionDesc" AS "Description",
                   "DisplayOrder" AS "DisplayOrder", "Enabled" AS "Enabled"
            FROM {_permissionTable}
            WHERE "ModuleID" = 8
            ORDER BY "DisplayOrder", "Permission_ID"
            """);
        return rows.AsList();
    }

    public async Task<IReadOnlyList<DepartmentOption>> GetDepartmentsAsync()
    {
        using var connection = createConnection();
        var enabledExpression = sqlServer
            ? "CAST(CASE WHEN COALESCE(\"Enabled\", 0) <> 0 THEN 1 ELSE 0 END AS bit)"
            : "(COALESCE(\"Enabled\", 0) <> 0)";
        var rows = await connection.QueryAsync<DepartmentOption>($"""
            SELECT "Department_ID" AS "Id", COALESCE("DepartmentDesc", '') AS "Description",
                   {enabledExpression} AS "Enabled"
            FROM {_departmentTable}
            ORDER BY "DepartmentDesc", "Department_ID"
            """);
        return rows.AsList();
    }

    private async Task<UserRow?> ReadUserAsync(DbConnection connection, IDbTransaction? transaction, int id, bool lockForUpdate)
    {
        var lockHint = sqlServer && lockForUpdate ? " WITH (UPDLOCK, HOLDLOCK)" : "";
        var suffix = !sqlServer && lockForUpdate ? " FOR UPDATE" : "";
        return await connection.QuerySingleOrDefaultAsync<UserRow>($"""
            SELECT "User_ID" AS "Id", "UserName" AS "Username",
                   "FirstName" AS "FirstName", "LastName" AS "LastName",
                   "eMail" AS "Email", "TelNo" AS "Phone", "Company" AS "Company",
                   "Enabled" AS "Enabled", "DepartmentID" AS "DepartmentId"
            FROM {_userTable}{lockHint}
            WHERE "User_ID" = @Id{suffix}
            """, new { Id = id }, transaction);
    }

    private async Task<List<MembershipRow>> ReadMembershipsAsync(DbConnection connection, IDbTransaction? transaction, int userId, bool lockForUpdate)
    {
        var lockHint = sqlServer && lockForUpdate ? " WITH (UPDLOCK, HOLDLOCK)" : "";
        var suffix = !sqlServer && lockForUpdate ? " FOR UPDATE" : "";
        var rows = await connection.QueryAsync<MembershipRow>($"""
            SELECT "RoleID" AS "RoleId", "DelegatedByUserID" AS "DelegatedByUserId",
                   "DelegationStart" AS "DelegationStart", "DelegationExpiry" AS "DelegationExpiry"
            FROM {_userRolesTable}{lockHint}
            WHERE "UserID" = @UserId
            ORDER BY "RoleID"{suffix}
            """, new { UserId = userId }, transaction);
        return rows.AsList();
    }

    private async Task<RoleRow?> ReadRoleAsync(DbConnection connection, IDbTransaction? transaction, int id, bool lockForUpdate)
    {
        var lockHint = sqlServer && lockForUpdate ? " WITH (UPDLOCK, HOLDLOCK)" : "";
        var suffix = !sqlServer && lockForUpdate ? " FOR UPDATE" : "";
        return await connection.QuerySingleOrDefaultAsync<RoleRow>($"""
            SELECT "Role_ID" AS "Id", "RoleDesc" AS "Description", "Enabled" AS "Enabled"
            FROM {_roleTable}{lockHint}
            WHERE "Role_ID" = @Id{suffix}
            """, new { Id = id }, transaction);
    }

    private async Task<List<int>> ReadRolePermissionIdsAsync(DbConnection connection, IDbTransaction? transaction, int roleId, bool lockForUpdate)
    {
        var lockHint = sqlServer && lockForUpdate ? " WITH (UPDLOCK, HOLDLOCK)" : "";
        var suffix = !sqlServer && lockForUpdate ? " FOR UPDATE" : "";
        var ids = await connection.QueryAsync<int>($"""
            SELECT "PermissionID"
            FROM {_rolePermissionsTable}{lockHint}
            WHERE "RoleID" = @RoleId
            ORDER BY "PermissionID"{suffix}
            """, new { RoleId = roleId }, transaction);
        return ids.AsList();
    }

    private async Task<List<PermissionMeta>> ReadPermissionMetadataAsync(DbConnection connection, IDbTransaction? transaction,
        IReadOnlyCollection<int> ids, bool lockForUpdate)
    {
        if (ids.Count == 0) return [];
        var lockHint = sqlServer && lockForUpdate ? " WITH (UPDLOCK, HOLDLOCK)" : "";
        var suffix = !sqlServer && lockForUpdate ? " FOR UPDATE" : "";
        var idFilter = sqlServer ? "\"Permission_ID\" IN @Ids" : "\"Permission_ID\" = ANY(@Ids)";
        var rows = await connection.QueryAsync<PermissionMeta>($"""
            SELECT "Permission_ID" AS "Id", "ModuleID" AS "ModuleId", "Enabled" AS "Enabled"
            FROM {_permissionTable}{lockHint}
            WHERE {idFilter}
            {suffix}
            """, new { Ids = ids.Distinct().ToArray() }, transaction);
        return rows.AsList();
    }

    private async Task<RoleDetail> BuildRoleDetailAsync(DbConnection connection, IDbTransaction? transaction, RoleRow role, List<int> links)
    {
        var metadata = await ReadPermissionMetadataAsync(connection, transaction, links, lockForUpdate: true);
        return BuildRoleDetail(role, links, metadata);
    }

    private static UserDetail BuildUserDetail(UserRow user, IReadOnlyCollection<MembershipRow> memberships,
        IReadOnlySet<int> resolvedRoleIds)
    {
        var securityLinks = memberships.Select(x => new SecurityMembershipLink(
            x.RoleId, x.DelegatedByUserId, x.DelegationStart, x.DelegationExpiry,
            resolvedRoleIds.Contains(x.RoleId))).ToArray();
        // Includes every editable profile field and all direct, delegated and unresolved links.
        var version = SecurityMaintenanceRules.CreateUserVersion(user.Id, user.Username,
            user.FirstName, user.LastName, user.Email, user.Phone, user.Company,
            user.Enabled, user.DepartmentId, securityLinks);
        var direct = SecurityMaintenanceRules.EditableDirectRoleIds(securityLinks);
        return new UserDetail
        {
            Id = user.Id, Username = user.Username, FirstName = user.FirstName, LastName = user.LastName,
            Email = user.Email, Phone = user.Phone, Company = user.Company, Enabled = user.Enabled,
            DepartmentId = user.DepartmentId, RoleIds = direct,
            RetainedMembershipCount = SecurityMaintenanceRules.RetainedMembershipCount(securityLinks), Version = version,
            RoleCount = memberships.Count
        };
    }

    private static RoleDetail BuildRoleDetail(RoleRow role, IReadOnlyCollection<int> links, IReadOnlyCollection<PermissionMeta> metadata)
    {
        var classifiedLinks = SecurityMaintenanceRules.ClassifyRolePermissionLinks(links,
            metadata.Select(permission => (permission.Id, permission.ModuleId, permission.Enabled)).ToArray());
        var assetLinks = classifiedLinks.Where(link => link.ModuleId == 8)
            .Select(link => link.PermissionId).ToArray();
        var version = SecurityMaintenanceRules.CreateRoleVersion(
            role.Id, role.Description, role.Enabled, classifiedLinks);
        return new RoleDetail
        {
            Id = role.Id, Description = role.Description, Enabled = role.Enabled,
            PermissionCount = links.Count, PermissionIds = assetLinks,
            RetainedPermissionCount = SecurityMaintenanceRules.RetainedRolePermissionCount(classifiedLinks),
            Version = version
        };
    }

    private static bool IsDirectMembership(MembershipRow row, IReadOnlySet<int>? existingRolesForIds) =>
        row.DelegatedByUserId is null && row.DelegationStart is null && row.DelegationExpiry is null &&
        existingRolesForIds?.Contains(row.RoleId) == true;

    private async Task<HashSet<int>> FindRolesAsync(DbConnection connection, IDbTransaction? transaction, IReadOnlyCollection<int> ids)
    {
        if (ids.Count == 0) return [];
        var idFilter = sqlServer ? "\"Role_ID\" IN @Ids" : "\"Role_ID\" = ANY(@Ids)";
        var rows = await connection.QueryAsync<int>($"""
            SELECT "Role_ID" FROM {_roleTable}
            WHERE {idFilter}
            """, new { Ids = ids.Distinct().ToArray() }, transaction);
        return rows.ToHashSet();
    }

    private async Task<int?> FindUserIdByNameAsync(DbConnection connection, IDbTransaction transaction, string username, int? excludeId)
    {
        var top = sqlServer ? "TOP (1) " : "";
        var limit = sqlServer ? "" : "LIMIT 1";
        return await connection.QueryFirstOrDefaultAsync<int?>($"""
            SELECT {top}"User_ID" FROM {_userTable}
            WHERE LOWER("UserName") = LOWER(@Username)
              AND (@ExcludeId IS NULL OR "User_ID" <> @ExcludeId)
            ORDER BY "User_ID"
            {limit}
            """, new { Username = username, ExcludeId = excludeId }, transaction);
    }

    private async Task<int?> FindRoleIdByDescriptionAsync(DbConnection connection, IDbTransaction transaction, string description, int? excludeId)
    {
        var top = sqlServer ? "TOP (1) " : "";
        var limit = sqlServer ? "" : "LIMIT 1";
        return await connection.QueryFirstOrDefaultAsync<int?>($"""
            SELECT {top}"Role_ID" FROM {_roleTable}
            WHERE LOWER("RoleDesc") = LOWER(@Description)
              AND (@ExcludeId IS NULL OR "Role_ID" <> @ExcludeId)
            ORDER BY "Role_ID"
            {limit}
            """, new { Description = description, ExcludeId = excludeId }, transaction);
    }

    private async Task<bool> IsEnabledDepartmentAsync(DbConnection connection, IDbTransaction transaction, int departmentId)
    {
        var exists = await connection.ExecuteScalarAsync<int?>($"""
            SELECT "Department_ID" FROM {_departmentTable}
            WHERE "Department_ID" = @DepartmentId AND COALESCE("Enabled", 0) <> 0
            """, new { DepartmentId = departmentId }, transaction);
        return exists.HasValue;
    }

    private async Task<int> InsertUserAsync(DbConnection connection, IDbTransaction transaction, UserSaveRequest request,
        string username, string passwordHash, int actorId, DateTime now)
    {
        var sql = sqlServer
            ? $"""
              INSERT INTO {_userTable}
                  ("UserName", "Password", "Company", "TelNo", "eMail", "FirstName", "LastName",
                   "DepartmentID", "Enabled", "SuperUser", "DateCaptured", "CapturerID",
                   "PasswordNeverExpire", "PasswordLastChangedDate", "TemporaryPassword", "CashFloat")
              OUTPUT INSERTED."User_ID"
              VALUES (@Username, @Password, @Company, @Phone, @Email, @FirstName, @LastName,
                      @DepartmentId, @Enabled, 0, @Now, @ActorId, 0, @Now, 0, 0)
              """
            : $"""
              INSERT INTO {_userTable}
                  ("UserName", "Password", "Company", "TelNo", "eMail", "FirstName", "LastName",
                   "DepartmentID", "Enabled", "SuperUser", "DateCaptured", "CapturerID",
                   "PasswordNeverExpire", "PasswordLastChangedDate", "TemporaryPassword", "CashFloat")
              VALUES (@Username, @Password, @Company, @Phone, @Email, @FirstName, @LastName,
                      @DepartmentId, @Enabled, FALSE, @Now, @ActorId, FALSE, @Now, FALSE, 0)
              RETURNING "User_ID"
              """;
        return await connection.ExecuteScalarAsync<int>(sql, new
        {
            Username = username, Password = passwordHash, request.Company, request.Phone,
            request.Email, request.FirstName, request.LastName, request.DepartmentId,
            request.Enabled, ActorId = actorId, Now = now
        }, transaction);
    }

    private async Task UpdateUserAsync(DbConnection connection, IDbTransaction transaction, int userId,
        UserSaveRequest request, string username, int actorId, DateTime now)
    {
        await connection.ExecuteAsync($"""
            UPDATE {_userTable}
            SET "UserName" = @Username, "FirstName" = @FirstName, "LastName" = @LastName,
                "eMail" = @Email, "TelNo" = @Phone, "Company" = @Company,
                "Enabled" = @Enabled, "DepartmentID" = @DepartmentId,
                "ModifierID" = @ActorId, "DateModified" = @Now
            WHERE "User_ID" = @UserId
            """, new
        {
            Username = username, request.FirstName, request.LastName, request.Email, request.Phone,
            request.Company, request.Enabled, request.DepartmentId, ActorId = actorId, Now = now, UserId = userId
        }, transaction);
    }

    private async Task<int> InsertRoleAsync(DbConnection connection, IDbTransaction transaction,
        string description, bool enabled, int actorId, DateTime now)
    {
        var sql = sqlServer
            ? $"""
              INSERT INTO {_roleTable} ("RoleDesc", "Enabled", "DateCaptured", "CapturerID")
              OUTPUT INSERTED."Role_ID"
              VALUES (@Description, @Enabled, @Now, @ActorId)
              """
            : $"""
              INSERT INTO {_roleTable} ("RoleDesc", "Enabled", "DateCaptured", "CapturerID")
              VALUES (@Description, @Enabled, @Now, @ActorId)
              RETURNING "Role_ID"
              """;
        return await connection.ExecuteScalarAsync<int>(sql, new { Description = description, Enabled = enabled, Now = now, ActorId = actorId }, transaction);
    }

    private async Task UpdateRoleAsync(DbConnection connection, IDbTransaction transaction,
        int roleId, string description, bool enabled, int actorId, DateTime now)
    {
        await connection.ExecuteAsync($"""
            UPDATE {_roleTable}
            SET "RoleDesc" = @Description, "Enabled" = @Enabled,
                "ModifierID" = @ActorId, "DateModified" = @Now
            WHERE "Role_ID" = @RoleId
            """, new { Description = description, Enabled = enabled, ActorId = actorId, Now = now, RoleId = roleId }, transaction);
    }

    private static void ValidatePage(int page, int pageSize)
    {
        if (page < 1 || pageSize is < 1 or > 100)
            throw Invalid("Page must be at least 1 and pageSize must be between 1 and 100.");
    }

    private static bool FixedVersionEquals(string expected, string? supplied)
    {
        if (supplied is null || supplied.Length != expected.Length) return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(expected), Convert.FromHexString(supplied));
        }
        catch (FormatException) { return false; }
    }

    private static bool IsUniqueViolation(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException!)
        {
            if (current is not DbException) continue;
            var sqlState = current.GetType().GetProperty("SqlState")?.GetValue(current)?.ToString();
            if (sqlState == "23505") return true;
            var number = current.GetType().GetProperty("Number")?.GetValue(current);
            if (number is int sqlNumber && sqlNumber is 2601 or 2627) return true;
        }
        return false;
    }

    private static bool IsConcurrencyFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException!)
        {
            if (current is not DbException) continue;
            var sqlState = current.GetType().GetProperty("SqlState")?.GetValue(current)?.ToString();
            if (sqlState == "40001") return true;
            var number = current.GetType().GetProperty("Number")?.GetValue(current);
            if (number is int sqlNumber && sqlNumber == 1205) return true;
        }
        return false;
    }

    private static SecurityMaintenanceException Invalid(string message) => new(400, message);
    private static SecurityMaintenanceException Missing(string entity) => new(404, $"{entity} was not found.");
    private static SecurityMaintenanceException Duplicate(string message) => new(409, message);
    private static SecurityMaintenanceException Stale() => new(409, "This record changed after it was loaded. Reload it and try again.");

    private sealed class UserRow
    {
        public int Id { get; set; }
        public string Username { get; set; } = "";
        public string FirstName { get; set; } = "";
        public string LastName { get; set; } = "";
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? Company { get; set; }
        public bool Enabled { get; set; }
        public int? DepartmentId { get; set; }
    }

    private sealed class MembershipRow
    {
        public int RoleId { get; set; }
        public int? DelegatedByUserId { get; set; }
        public DateTime? DelegationStart { get; set; }
        public DateTime? DelegationExpiry { get; set; }
    }

    private sealed class RoleRow
    {
        public int Id { get; set; }
        public string Description { get; set; } = "";
        public bool Enabled { get; set; }
    }

    private sealed class PermissionMeta
    {
        public int Id { get; set; }
        public int ModuleId { get; set; }
        public bool Enabled { get; set; }
    }
}