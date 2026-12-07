using System.Security.Cryptography;
using System.Text;

namespace Assets.Authorization;

/// <summary>
/// Remembers a secondary API's session ticket for the lifetime of its parent
/// tab snapshot. If the secondary process loses state, its old ticket is reused
/// and the API fails closed instead of bootstrapping newly-edited grants.
/// </summary>
public sealed class PermissionBackendSessionRelayStore
{
    public const int MaximumEntries = 4096;
    private static readonly TimeSpan InactiveLifetime = TimeSpan.FromHours(8);
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly Dictionary<string, RelayEntry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Lazy<Task<string>>> _loads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _epochs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _invalidatedMappings = new(StringComparer.Ordinal);

    public PermissionBackendSessionRelayStore(TimeProvider? timeProvider = null) =>
        _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<string> GetOrCreateAsync(
        string cookie, string tabId, string parentSessionToken, string targetScope,
        Func<Task<string?>> bootstrap)
    {
        var fingerprint = Fingerprint(cookie);
        var key = Key(fingerprint, tabId, parentSessionToken, targetScope);
        Lazy<Task<string>> pending;
        long epoch;
        lock (_gate)
        {
            Cleanup(_timeProvider.GetUtcNow());
            if (_entries.TryGetValue(key, out var existing))
            {
                if (existing.IsRevoked)
                    throw new PermissionSnapshotInvalidatedException();
                existing.LastUsedAt = _timeProvider.GetUtcNow();
                return existing.Token;
            }
            if (_invalidatedMappings.ContainsKey(key))
                throw new PermissionSnapshotInvalidatedException();
            epoch = _epochs.GetValueOrDefault(key);
            if (!_loads.TryGetValue(key, out pending!))
            {
                if (_entries.Count + _loads.Count + _invalidatedMappings.Count >= MaximumEntries)
                    throw new PermissionSnapshotCapacityException();
                var capturedEpoch = epoch;
                pending = new Lazy<Task<string>>(
                    () => LoadAsync(key, fingerprint, tabId, targetScope, capturedEpoch, bootstrap),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                _loads.Add(key, pending);
            }
        }
        return await pending.Value.ConfigureAwait(false);
    }

    public bool Invalidate(string? cookie, string? tabId)
    {
        if (string.IsNullOrWhiteSpace(cookie) || string.IsNullOrWhiteSpace(tabId) ||
            !Guid.TryParseExact(tabId, "D", out _))
            return false;
        var fingerprint = Fingerprint(cookie);
        var prefix = $"{fingerprint}|{tabId.ToLowerInvariant()}|";
        lock (_gate)
        {
            Cleanup(_timeProvider.GetUtcNow());
            var matchingEntries = _entries.Keys
                .Where(x => x.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            var matchingLoads = _loads.Keys
                .Where(x => x.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            var matchingInvalidated = _invalidatedMappings.Keys
                .Where(x => x.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            var known = matchingEntries.Length > 0 || matchingLoads.Length > 0 ||
                        matchingInvalidated.Length > 0;
            if (!known)
                return false;
            foreach (var key in matchingEntries)
            {
                var entry = _entries[key];
                entry.IsRevoked = true;
                entry.LastUsedAt = _timeProvider.GetUtcNow();
            }
            foreach (var key in matchingLoads)
            {
                _epochs[key] = _epochs.GetValueOrDefault(key) + 1;
            }
            return true;
        }
    }

    private async Task<string> LoadAsync(
        string key, string fingerprint, string tabId, string targetScope, long epoch,
        Func<Task<string?>> bootstrap)
    {
        try
        {
            var token = await bootstrap().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(token))
                throw new InvalidOperationException("The secondary API did not establish a permission session.");
            lock (_gate)
            {
                if (_epochs.GetValueOrDefault(key) != epoch)
                    throw new PermissionSnapshotInvalidatedException();
                Cleanup(_timeProvider.GetUtcNow());
                _loads.Remove(key);
                _entries[key] = new RelayEntry(token, _timeProvider.GetUtcNow());
                _epochs.Remove(key);
                return token;
            }
        }
        catch
        {
            lock (_gate)
            {
                _loads.Remove(key);
                if (_epochs.TryGetValue(key, out var currentEpoch) && currentEpoch != epoch)
                    _invalidatedMappings[key] = _timeProvider.GetUtcNow() + InactiveLifetime;
                _epochs.Remove(key);
            }
            throw;
        }
    }

    private void Cleanup(DateTimeOffset now)
    {
        foreach (var key in _entries.Where(x => now - x.Value.LastUsedAt >= InactiveLifetime)
                     .Select(x => x.Key).ToArray())
        {
            _entries.Remove(key);
            _epochs[key] = _epochs.GetValueOrDefault(key) + 1;
        }
        foreach (var key in _invalidatedMappings.Where(x => now >= x.Value)
                     .Select(x => x.Key).ToArray())
            _invalidatedMappings.Remove(key);
        if (_epochs.Count > MaximumEntries * 2)
            foreach (var key in _epochs.Keys.Where(x => !_loads.ContainsKey(x) && !_entries.ContainsKey(x))
                         .Take(_epochs.Count - MaximumEntries).ToArray())
                _epochs.Remove(key);
        if (_loads.Count > MaximumEntries || _entries.Count > MaximumEntries ||
            _invalidatedMappings.Count > MaximumEntries || _epochs.Count > MaximumEntries * 2)
            throw new PermissionSnapshotCapacityException();
    }

    private static string Key(string fingerprint, string tab, string parentToken, string targetScope) =>
        $"{fingerprint}|{tab.ToLowerInvariant()}|{Fingerprint(parentToken)}|{targetScope}";

    private static string Fingerprint(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed class RelayEntry(string token, DateTimeOffset lastUsedAt)
    {
        public string Token { get; } = token;
        public DateTimeOffset LastUsedAt { get; set; } = lastUsedAt;
        public bool IsRevoked { get; set; }
    }
}