using System.ComponentModel.DataAnnotations;

namespace Platinum.Leave.Api.Auth;

/// <summary>Login session settings (configuration section "Authentication").</summary>
public sealed class SessionOptions
{
    public const string SectionName = "Authentication";

    /// <summary>Signed-in session ends after this long without a request.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Signed-in session ends this long after login, however active the user is.</summary>
    public TimeSpan AbsoluteLifetime { get; set; } = TimeSpan.FromHours(8);

    /// <summary>Login attempts allowed per client IP address per minute.</summary>
    [Range(1, 1000)]
    public int LoginAttemptsPerMinute { get; set; } = 10;
}
