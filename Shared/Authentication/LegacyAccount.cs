namespace Assets.Security;

// A class (not a record) deliberately avoids a generated ToString containing the hash.
public sealed class LegacyAccount
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool Enabled { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public int? DepartmentId { get; set; }
    public bool SuperUser { get; set; }
    public string DisplayName =>
        string.Join(" ", new[] { FirstName, LastName }.Where(s => !string.IsNullOrWhiteSpace(s))).Trim()
        is var name && name.Length > 0 ? name : Username;
}

public interface ILegacyAccountStore
{
    Task<IReadOnlyList<LegacyAccount>> FindByUsernameAsync(string username);
    Task<LegacyAccount?> FindByIdentityAsync(int id, string username);
    // Must update one enabled, unchanged account atomically; false means credentials became stale.
    Task<bool> CompleteLoginAsync(LegacyAccount account);
}

public sealed class LegacyCredentialAuthenticator(ILegacyAccountStore store)
{
    public async Task<LegacyAccount?> AuthenticateAsync(string? username, string? password)
    {
        if (string.IsNullOrWhiteSpace(username) || username.Trim().Length > 100 ||
            string.IsNullOrEmpty(password))
            return null;
        var matches = await store.FindByUsernameAsync(username.Trim());
        if (matches.Count != 1) return null;
        var account = matches[0];
        if (account.Id <= 0 || !account.Enabled ||
            !LegacyPasswordVerifier.Verify(password, account.PasswordHash))
            return null;
        return await store.CompleteLoginAsync(account) ? account : null;
    }
}