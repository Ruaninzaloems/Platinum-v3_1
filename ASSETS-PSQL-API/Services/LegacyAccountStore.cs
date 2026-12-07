using Assets.Security;
using AssetManagement.Data;
using Dapper;

namespace AssetManagement.Services;

/// <summary>Existing table only; no password migration or permission inference.</summary>
public sealed class LegacyAccountStore(DbConnectionFactory db) : ILegacyAccountStore
{
    private const string ProfileColumns = """
        "User_ID" AS "Id", "UserName" AS "Username", "Enabled",
        "FirstName", "LastName", "DepartmentID" AS "DepartmentId",
        COALESCE("SuperUser", FALSE) AS "SuperUser"
        """;

    public async Task<IReadOnlyList<LegacyAccount>> FindByUsernameAsync(string username)
    {
        await using var conn = db.CreateConnection();
        var rows = await conn.QueryAsync<LegacyAccount>($"""
            SELECT {ProfileColumns}, "Password" AS "PasswordHash"
            FROM public."User_UserDetail"
            WHERE LOWER("UserName") = LOWER(@Username)
            LIMIT 2
            """, new { Username = username });
        return rows.AsList();
    }

    public async Task<LegacyAccount?> FindByIdentityAsync(int id, string username)
    {
        await using var conn = db.CreateConnection();
        return await conn.QuerySingleOrDefaultAsync<LegacyAccount>($"""
            SELECT {ProfileColumns}, "Password" AS "PasswordHash"
            FROM public."User_UserDetail"
            WHERE "User_ID" = @Id AND "UserName" = @Username AND "Enabled" = TRUE
            """, new { Id = id, Username = username });
    }

    public async Task<bool> CompleteLoginAsync(LegacyAccount account)
    {
        await using var conn = db.CreateConnection();
        var changed = await conn.ExecuteAsync("""
            UPDATE public."User_UserDetail"
            SET "TotalLogin" = COALESCE("TotalLogin", 0) + 1,
                "LastLoginDate" = @Now
            WHERE "User_ID" = @Id AND "UserName" = @Username
                AND "Enabled" = TRUE AND "Password" = @PasswordHash
                AND (SELECT COUNT(*) FROM public."User_UserDetail"
                     WHERE LOWER("UserName") = LOWER(@Username)) = 1
            """, new { account.Id, account.Username, account.PasswordHash, Now = DateTime.Now });
        return changed == 1;
    }
}