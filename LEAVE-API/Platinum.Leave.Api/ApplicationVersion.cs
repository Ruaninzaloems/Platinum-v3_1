using System.Reflection;

namespace Platinum.Leave.Api;

/// <summary>
/// The API's build, from its informational version. The pipeline sets it to the Azure DevOps build number
/// (e.g. 20261120.2) and the SDK appends "+{commit}", so deployments can be told apart on the login page.
/// </summary>
internal static class ApplicationVersion
{
    /// <summary>The full informational version, e.g. "20261120.2+311481c0e…", or "unknown".</summary>
    public static readonly string Full =
        typeof(ApplicationVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    /// <summary>The build and short commit, e.g. "20261120.2 (311481c)".</summary>
    public static readonly string Display = Format(Full);

    internal static string Format(string informationalVersion)
    {
        var plus = informationalVersion.IndexOf('+', StringComparison.Ordinal);
        if (plus < 0)
        {
            return informationalVersion;
        }

        var version = informationalVersion[..plus];
        var commit = informationalVersion[(plus + 1)..];
        return commit.Length == 0 ? version : $"{version} ({commit[..Math.Min(7, commit.Length)]})";
    }
}
