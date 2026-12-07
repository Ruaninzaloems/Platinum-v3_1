using Dapper;
using AssetManagement.Data;

namespace AssetManagement.Services;

/// <summary>
/// Resolves document storage on the API host. The configured Base Path is never
/// created automatically; only the configured relative Custom Folder may be.
/// </summary>
public sealed class DocumentStorageService
{
    private readonly DbConnectionFactory _db;
    private readonly IWebHostEnvironment _env;

    public DocumentStorageService(DbConnectionFactory db, IWebHostEnvironment env)
    {
        _db = db;
        _env = env;
    }

    public string LegacyRoot(string category) =>
        Path.Combine(_env.ContentRootPath, "uploads", category);

    public async Task<bool> IsConfiguredStorageEnabledAsync()
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        return await conn.ExecuteScalarAsync<bool>(@"
            SELECT COALESCE(""documents_folder_enabled"", FALSE)
            FROM ""Asset_OrganisationSettings"" LIMIT 1");
    }

    public async Task<string> GetRootAsync(string category, bool createLegacy = true)
    {
        await using var conn = _db.CreateConnection();
        await conn.OpenAsync();
        var setting = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
            SELECT COALESCE(""documents_folder_enabled"", FALSE) AS enabled,
                   ""documents_base_path"" AS base_path,
                   ""documents_custom_folder"" AS custom_folder
            FROM ""Asset_OrganisationSettings"" LIMIT 1");

        var enabled = setting?.enabled is bool b && b;
        if (enabled)
        {
            var basePath = (string?)setting?.base_path;
            var customFolder = (string?)setting?.custom_folder;
            if (!TryBuildConfiguredRoot(basePath, customFolder, out var configured))
                throw new IOException("The configured Documents Folder is unavailable or invalid. Check Administration > Data Sources.");
            try
            {
                Directory.CreateDirectory(configured);
                return configured;
            }
            catch (Exception ex)
            {
                throw new IOException("The configured Documents Folder is unavailable. Check Administration > Data Sources.", ex);
            }
        }

        var legacy = LegacyRoot(category);
        if (createLegacy) Directory.CreateDirectory(legacy);
        return legacy;
    }

    public static bool TryPrepareConfiguredRoot(string? basePath, string? customFolder, out string root, out string error)
    {
        root = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(basePath))
        {
            error = "Base Path is required when Documents Folder is enabled.";
            return false;
        }
        if (!Directory.Exists(basePath))
        {
            error = "Base Path must already exist and be accessible to the API server.";
            return false;
        }
        if (!TryBuildConfiguredRoot(basePath, customFolder, out root))
        {
            error = "Custom Folder must be a safe relative folder path beneath Base Path.";
            return false;
        }
        try
        {
            Directory.CreateDirectory(root);
            var probe = Path.Combine(root, $".document-storage-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            error = $"The configured document folder is not writable: {ex.Message}";
            return false;
        }
    }

    public async Task<string?> FindExistingAsync(string category, string? storedName)
    {
        if (string.IsNullOrWhiteSpace(storedName)) return null;
        var safeName = Path.GetFileName(storedName);
        if (string.IsNullOrWhiteSpace(safeName) || safeName != storedName && storedName.Contains(Path.DirectorySeparatorChar))
            safeName = Path.GetFileName(storedName);

        var root = await GetRootAsync(category);
        var candidate = SafeCombine(root, safeName);
        if (candidate != null && File.Exists(candidate)) return candidate;

        var legacy = SafeCombine(LegacyRoot(category), safeName);
        return legacy != null && File.Exists(legacy) ? legacy : null;
    }

    public static string SafeFileName(string? fileName)
    {
        var safe = Path.GetFileName(fileName ?? string.Empty);
        return string.IsNullOrWhiteSpace(safe) ? "document" : safe;
    }

    public static bool TryBuildConfiguredRoot(string? basePath, string? customFolder, out string root)
    {
        root = string.Empty;
        if (string.IsNullOrWhiteSpace(basePath) || !Directory.Exists(basePath))
            return false;
        if (!TryValidateCustomFolder(customFolder, out var relative))
            return false;

        root = Path.GetFullPath(Path.Combine(basePath.Trim(), relative));
        var fullBase = Path.GetFullPath(basePath.Trim())
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!root.Equals(fullBase, StringComparison.OrdinalIgnoreCase)
            && !root.StartsWith(fullBase + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    public static bool TryValidateCustomFolder(string? customFolder, out string relative)
    {
        relative = (customFolder ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            return false;
        var parts = relative.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        const string windowsInvalid = "<>:\"|?*";
        if (parts.Length == 0 || parts.Any(p => p is "." or ".."
            || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || p.IndexOfAny(windowsInvalid.ToCharArray()) >= 0))
            return false;
        relative = Path.Combine(parts);
        return true;
    }

    public static string? SafeCombine(string root, string? fileName)
    {
        var safe = SafeFileName(fileName);
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var path = Path.GetFullPath(Path.Combine(fullRoot, safe));
        return path.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? path
            : null;
    }
}