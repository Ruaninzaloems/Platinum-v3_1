using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using AssetManagement.Data;
using Assets.Security;

namespace AssetManagement.Services;

public sealed record AuthenticationStatus(bool Enabled, string MunicipalityName);
public sealed record AuthenticatedUser(
    int Id, string Username, string? DisplayName = null,
    int? DepartmentId = null, bool IsOpenAccess = false, string? SessionBinding = null,
    bool SuperUser = false);
public sealed record AuthenticationConfiguration(
    bool Enabled, string MunicipalityName);

public sealed class AuthenticationConfigurationException(string message, Exception? inner = null)
    : Exception(message, inner);

public sealed class AuthenticationSessionService
{
    public const string CookieName = "assets_session";
    public const string InternalAuthHeader = "X-Assets-Internal-Auth";
    private const string InternalAuthPrefix = "assets-internal:";
    private const int SessionHours = 8;
    private readonly DbConnectionFactory _db;
    private readonly ILegacyAccountStore _accounts;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AuthenticationSessionService> _logger;
    private static readonly ConcurrentDictionary<string, FailureWindow> Failures = new();

    public AuthenticationSessionService(
        DbConnectionFactory db,
        IConfiguration configuration,
        ILogger<AuthenticationSessionService> logger,
        ILegacyAccountStore? accounts = null)
    {
        _db = db;
        _configuration = configuration;
        _logger = logger;
        _accounts = accounts ?? new LegacyAccountStore(db);
    }

    public async Task<AuthenticationConfiguration> GetConfigurationAsync()
    {
        try
        {
            await using var conn = _db.CreateConnection();
            await conn.OpenAsync();
            var row = await conn.QueryFirstOrDefaultAsync<AuthenticationConfiguration>(@"
                SELECT
                    COALESCE(""authentication_enabled"", FALSE) AS Enabled,
                     COALESCE(
                         (SELECT ""KeyValue"" FROM ""AAAA_ConfigSettings""
                          WHERE ""KeyName"" = 'MuniName' LIMIT 1),
                         ""municipality_name"",
                         'Mnquma Local Municipality'
                     ) AS MunicipalityName
                FROM ""Asset_OrganisationSettings""
                ORDER BY ""id""
                LIMIT 1");
            return row ?? new AuthenticationConfiguration(false, "Mnquma Local Municipality");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to determine optional authentication state");
            throw new AuthenticationConfigurationException(
                "Authentication configuration could not be loaded.", ex);
        }
    }

    public async Task<AuthenticationStatus> GetStatusAsync() =>
        (await GetConfigurationAsync()) is var config
            ? new(config.Enabled, config.MunicipalityName)
            : throw new InvalidOperationException();

    public async Task<AuthenticatedUser?> AuthenticateAsync(string username, string password)
    {
        var config = await GetConfigurationAsync();
        if (!config.Enabled)
            return OpenAccessUser();
        // Ensure session signing is configured before changing login metadata.
        _ = GetSecret();
        try
        {
            var account = await new LegacyCredentialAuthenticator(_accounts)
                .AuthenticateAsync(username, password);
            return account is null ? null : AccountIdentity(account);
        }
        catch (Exception ex)
        {
            _logger.LogError("Legacy credential lookup failed ({ErrorType})", ex.GetType().Name);
            throw new AuthenticationConfigurationException("Authentication service is temporarily unavailable.", ex);
        }
    }

    public static AuthenticatedUser OpenAccessUser(string? username = null) =>
        new(1, string.IsNullOrWhiteSpace(username) ? "admin" : username,
            "System Administrator", 1, IsOpenAccess: true);

    private AuthenticatedUser AccountIdentity(LegacyAccount account) =>
        new(account.Id, account.Username, account.DisplayName, account.DepartmentId,
            SessionBinding: LegacySessionBinding.Create(account, GetSecret()),
            SuperUser: account.SuperUser);

    public async Task<AuthenticatedUser?> ResolveSessionAsync(string? token)
    {
        if (!TryValidateToken(token, out var identity) || identity is null)
            return null;
        try
        {
            var account = await _accounts.FindByIdentityAsync(identity.Id, identity.Username);
            return account is { Enabled: true } &&
                account.Id == identity.Id && account.Username == identity.Username &&
                LegacySessionBinding.Matches(identity.SessionBinding, account, GetSecret())
                ? AccountIdentity(account) : null;
        }
        catch (Exception ex)
        {
            _logger.LogError("Legacy session lookup failed ({ErrorType})", ex.GetType().Name);
            throw new AuthenticationConfigurationException("Authentication service is temporarily unavailable.", ex);
        }
    }

    public bool IsRateLimited(string key) =>
        Failures.TryGetValue(key, out var window) && window.IsLimited();

    public void RecordFailedLogin(string key)
    {
        var window = Failures.GetOrAdd(key, _ => new FailureWindow());
        window.Record();
    }

    public void ClearFailedLogins(string key) => Failures.TryRemove(key, out _);

    public string CreateToken(AuthenticatedUser user)
    {
        if (user.Id <= 0 || user.IsOpenAccess || string.IsNullOrWhiteSpace(user.Username) ||
            string.IsNullOrWhiteSpace(user.SessionBinding))
            throw new ArgumentException("A real account is required to create a session.");
        var secret = GetSecret();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            sub = user.Id,
            username = user.Username,
            v = 2,
            backend = "postgresql",
            binding = user.SessionBinding,
            nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
            exp = DateTimeOffset.UtcNow.AddHours(SessionHours).ToUnixTimeSeconds()
        });
        var payloadPart = Base64Url(payload);
        var signature = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(payloadPart));
        return $"{payloadPart}.{Base64Url(signature)}";
    }

    public string CreateInternalToken()
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        var signature = HMACSHA256.HashData(
            GetSecret(), Encoding.UTF8.GetBytes(InternalAuthPrefix + timestamp));
        return $"{timestamp}.{Base64Url(signature)}";
    }

    public bool TryValidateInternalToken(
        string? token, IPAddress? remoteAddress, out AuthenticatedUser? user)
    {
        user = null;
        try
        {
            if (remoteAddress is null || !IPAddress.IsLoopback(remoteAddress))
                return false;
            var parts = token?.Split('.', 2);
            if (parts is not { Length: 2 } ||
                !long.TryParse(parts[0], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var timestamp))
                return false;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (Math.Abs(now - timestamp) > 60)
                return false;
            var supplied = DecodeBase64Url(parts[1]);
            if (supplied is null)
                return false;
            var expected = HMACSHA256.HashData(
                GetSecret(), Encoding.UTF8.GetBytes(InternalAuthPrefix + parts[0]));
            if (!CryptographicOperations.FixedTimeEquals(expected, supplied))
                return false;
            user = new AuthenticatedUser(1, "internal");
            return true;
        }
        catch (AuthenticationConfigurationException) { throw; }
        catch
        {
            return false;
        }
    }

    public bool TryValidateToken(string? token, out AuthenticatedUser? user)
    {
        user = null;
        try
        {
            var secret = GetSecret();
            var parts = token?.Split('.', 2);
            if (parts is not { Length: 2 }) return false;
            var expected = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(parts[0]));
            var supplied = DecodeBase64Url(parts[1]);
            if (supplied is null || !CryptographicOperations.FixedTimeEquals(expected, supplied))
                return false;
            var payload = JsonSerializer.Deserialize<SessionPayload>(DecodeBase64Url(parts[0])!);
            if (payload is null || payload.Sub <= 0 || payload.V != 2 ||
                payload.Backend is not ("postgresql" or "mssql") ||
                payload.Exp <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                || string.IsNullOrWhiteSpace(payload.Username) ||
                string.IsNullOrWhiteSpace(payload.Binding))
                return false;
            user = new AuthenticatedUser(payload.Sub, payload.Username, SessionBinding: payload.Binding);
            return true;
        }
        catch (AuthenticationConfigurationException) { throw; }
        catch
        {
            return false;
        }
    }

    public void SetSessionCookie(HttpResponse response, string token, bool secure)
    {
        response.Cookies.Append(CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Strict,
            IsEssential = true,
            MaxAge = TimeSpan.FromHours(SessionHours),
            Path = "/"
        });
    }

    public void ClearSessionCookie(HttpResponse response, bool secure) =>
        response.Cookies.Delete(CookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Strict,
            Path = "/"
        });

    private byte[] GetSecret()
    {
        var value = _configuration["SESSION_SECRET"]
            ?? Environment.GetEnvironmentVariable("SESSION_SECRET");
        if (string.IsNullOrWhiteSpace(value) || value.Length < 32)
            throw new AuthenticationConfigurationException(
                "SESSION_SECRET must be configured with at least 32 characters.");
        return Encoding.UTF8.GetBytes(value);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[]? DecodeBase64Url(string value)
    {
        try
        {
            var padded = value.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            return Convert.FromBase64String(padded);
        }
        catch { return null; }
    }

    private sealed record SessionPayload(
        [property: JsonPropertyName("sub")] int Sub,
        [property: JsonPropertyName("username")] string Username,
        [property: JsonPropertyName("exp")] long Exp,
        [property: JsonPropertyName("v")] int V,
        [property: JsonPropertyName("backend")] string Backend,
        [property: JsonPropertyName("binding")] string Binding);
    private sealed class FailureWindow
    {
        private readonly object _lock = new();
        private DateTimeOffset _started = DateTimeOffset.UtcNow;
        private int _count;
        public void Record()
        {
            lock (_lock)
            {
                if (DateTimeOffset.UtcNow - _started > TimeSpan.FromMinutes(5))
                {
                    _started = DateTimeOffset.UtcNow;
                    _count = 0;
                }
                _count++;
            }
        }
        public bool IsLimited()
        {
            lock (_lock)
            {
                if (DateTimeOffset.UtcNow - _started > TimeSpan.FromMinutes(5))
                {
                    _started = DateTimeOffset.UtcNow;
                    _count = 0;
                }
                return _count >= 5;
            }
        }
    }
}