using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Assets.Authorization;

public sealed record PermissionSessionSnapshot(
    string SessionToken,
    string CookieFingerprint,
    string TabId,
    int UserId,
    string Provider,
    string DatabaseScope,
    IReadOnlySet<string> Permissions,
    bool SuperUser,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastUsedAt,
    bool IsRevoked = false);

public enum PermissionSnapshotLookupStatus
{
    Found,
    Required,
    Lost
}

/// <summary>
/// Holds immutable, backend-local permission snapshots. State loss deliberately
/// requires a new tab authorization session; this store never reloads grants.
/// </summary>
public sealed class PermissionSessionSnapshotStore
{
    public const string TabHeader = "X-Assets-Permission-Tab";
    public const string SessionHeader = "X-Assets-Permission-Session";
    public const string SnapshotItemKey = "Assets.PermissionSessionSnapshot";
    public const int MaximumEntries = 4096;
    private static readonly TimeSpan InactiveLifetime = TimeSpan.FromHours(8);
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly Dictionary<string, PermissionSessionSnapshot> _byToken = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Lazy<Task<PermissionSessionSnapshot>>> _loads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _invalidations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _invalidatedBindings = new(StringComparer.Ordinal);

    public PermissionSessionSnapshotStore(TimeProvider? timeProvider = null) =>
        _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<PermissionSessionSnapshot> CreateOrGetAsync(
        string cookie, string tabId, int userId, string provider, string databaseScope,
        bool superUser, Func<Task<IReadOnlySet<string>>> loadPermissions)
    {
        var cookieFingerprint = Fingerprint(cookie);
        var key = BindingKey(cookieFingerprint, tabId, userId, provider, databaseScope);
        Lazy<Task<PermissionSessionSnapshot>> lazy;
        long epoch;
        lock (_gate)
        {
            CleanupExpired(_timeProvider.GetUtcNow());
            if (_byToken.Values.FirstOrDefault(x => BindingKey(x.CookieFingerprint, x.TabId,
                    x.UserId, x.Provider, x.DatabaseScope) == key) is { } existing)
            {
                if (existing.IsRevoked)
                    throw new PermissionSnapshotInvalidatedException();
                Touch(existing);
                return existing;
            }
            if (_invalidatedBindings.ContainsKey(key))
                throw new PermissionSnapshotInvalidatedException();
            if (_invalidations.TryGetValue(key, out epoch) == false) epoch = 0;
            if (!_loads.TryGetValue(key, out lazy!))
            {
                if (_byToken.Count + _loads.Count + _invalidatedBindings.Count >= MaximumEntries)
                    throw new PermissionSnapshotCapacityException();
                var capturedEpoch = epoch;
                lazy = new Lazy<Task<PermissionSessionSnapshot>>(
                    () => LoadSnapshotAsync(key, cookieFingerprint, tabId, userId, provider,
                        databaseScope, superUser, capturedEpoch, loadPermissions),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                _loads.Add(key, lazy);
            }
        }
        return await lazy.Value.ConfigureAwait(false);
    }

    private async Task<PermissionSessionSnapshot> LoadSnapshotAsync(
        string key, string fingerprint, string tabId, int userId, string provider,
        string databaseScope, bool superUser, long epoch,
        Func<Task<IReadOnlySet<string>>> loadPermissions)
    {
        try
        {
            var permissions = await loadPermissions().ConfigureAwait(false);
            var now = _timeProvider.GetUtcNow();
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var snapshot = new PermissionSessionSnapshot(token, fingerprint, tabId, userId,
                provider, databaseScope,
                permissions.ToFrozenSet(StringComparer.Ordinal), superUser, now, now);
            lock (_gate)
            {
                if (_invalidations.TryGetValue(key, out var currentEpoch) == false) currentEpoch = 0;
                if (currentEpoch != epoch)
                    throw new PermissionSnapshotInvalidatedException();
                CleanupExpired(now);
                _loads.Remove(key);
                _byToken.Add(token, snapshot);
                _invalidations.Remove(key);
            }
            return snapshot;
        }
        catch
        {
            lock (_gate)
            {
                _loads.Remove(key);
                if (_invalidations.TryGetValue(key, out var currentEpoch) && currentEpoch != epoch)
                    _invalidatedBindings[key] = _timeProvider.GetUtcNow() + InactiveLifetime;
                _invalidations.Remove(key);
            }
            throw;
        }
    }

    public PermissionSnapshotLookupStatus GetForRequest(
        HttpContext context, string cookie, int userId, string provider,
        string databaseScope, out PermissionSessionSnapshot? snapshot)
    {
        snapshot = null;
        var tab = context.Request.Headers[TabHeader].FirstOrDefault();
        var token = context.Request.Headers[SessionHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(tab) || !Guid.TryParseExact(tab, "D", out _) ||
            string.IsNullOrWhiteSpace(token))
            return PermissionSnapshotLookupStatus.Required;
        var fingerprint = Fingerprint(cookie);
        lock (_gate)
        {
            CleanupExpired(_timeProvider.GetUtcNow());
            if (!_byToken.TryGetValue(token, out var found) || found.IsRevoked ||
                !string.Equals(found.CookieFingerprint, fingerprint, StringComparison.Ordinal) ||
                !string.Equals(found.TabId, tab, StringComparison.OrdinalIgnoreCase) ||
                found.UserId != userId ||
                !string.Equals(found.Provider, provider, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(found.DatabaseScope, databaseScope, StringComparison.Ordinal))
                return PermissionSnapshotLookupStatus.Lost;
            snapshot = Touch(found);
            context.Items[SnapshotItemKey] = snapshot;
            return PermissionSnapshotLookupStatus.Found;
        }
    }

    public bool TryGetSnapshotFromContext(HttpContext context, out PermissionSessionSnapshot? snapshot)
    {
        snapshot = context.Items.TryGetValue(SnapshotItemKey, out var value)
            ? value as PermissionSessionSnapshot
            : null;
        return snapshot is not null;
    }

    public bool Invalidate(string? cookie, string? tabId, string provider, string databaseScope)
    {
        if (string.IsNullOrWhiteSpace(cookie) || string.IsNullOrWhiteSpace(tabId) ||
            !Guid.TryParseExact(tabId, "D", out _))
            return false;
        var fingerprint = Fingerprint(cookie);
        lock (_gate)
        {
            CleanupExpired(_timeProvider.GetUtcNow());
            var matchingEntries = _byToken.Values.Where(x =>
                         x.CookieFingerprint == fingerprint &&
                         string.Equals(x.TabId, tabId, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(x.Provider, provider, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(x.DatabaseScope, databaseScope, StringComparison.Ordinal))
                     .ToArray();
            var prefix = $"{fingerprint}|{tabId.ToLowerInvariant()}|";
            var suffix = $"|{provider.ToLowerInvariant()}|{databaseScope}";
            var matchingLoads = _loads.Keys.Where(key =>
                    key.StartsWith(prefix, StringComparison.Ordinal) &&
                    key.EndsWith(suffix, StringComparison.Ordinal))
                .ToArray();
            var matchingInvalidated = _invalidatedBindings.Keys.Any(key =>
                    key.StartsWith(prefix, StringComparison.Ordinal) &&
                    key.EndsWith(suffix, StringComparison.Ordinal));
            var known = matchingEntries.Length > 0 || matchingLoads.Length > 0 ||
                        matchingInvalidated;
            if (!known)
                return false;

            var now = _timeProvider.GetUtcNow();
            foreach (var entry in matchingEntries)
            {
                _byToken[entry.SessionToken] = entry with { IsRevoked = true, LastUsedAt = now };
            }
            foreach (var key in matchingLoads)
            {
                _invalidations[key] = _invalidations.GetValueOrDefault(key) + 1;
            }
            return true;
        }
    }

    private PermissionSessionSnapshot Touch(PermissionSessionSnapshot snapshot)
    {
        var touched = snapshot with { LastUsedAt = _timeProvider.GetUtcNow() };
        _byToken[snapshot.SessionToken] = touched;
        return touched;
    }

    private void CleanupExpired(DateTimeOffset now)
    {
        foreach (var expired in _invalidatedBindings.Where(x => now >= x.Value)
                     .Select(x => x.Key).ToArray())
            _invalidatedBindings.Remove(expired);
        foreach (var pair in _byToken.Where(x => now - x.Value.LastUsedAt >= InactiveLifetime)
                     .ToArray())
        {
            _byToken.Remove(pair.Key);
        }
    }

    private static string BindingKey(string fingerprint, string tab, int userId,
        string provider, string databaseScope) =>
        $"{fingerprint}|{tab.ToLowerInvariant()}|{userId}|{provider.ToLowerInvariant()}|{databaseScope}";

    private static string Fingerprint(string cookie) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cookie)));
}

public sealed class PermissionSnapshotInvalidatedException()
    : Exception("Permission snapshot creation was invalidated by logout.");

public sealed class PermissionSnapshotCapacityException()
    : Exception("The permission snapshot store is temporarily at capacity.");