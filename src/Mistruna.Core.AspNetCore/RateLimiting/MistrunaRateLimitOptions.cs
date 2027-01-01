namespace Mistruna.Core.AspNetCore.RateLimiting;

/// <summary>The common limit of requests, read from the section <c>RateLimiting</c>.</summary>
public sealed class MistrunaRateLimitOptions
{
    /// <summary>Name of the configuration section.</summary>
    public const string SectionName = "RateLimiting";

    public bool Enabled { get; set; } = true;

    /// <summary>Requests one user (or one address of guests) may send in the window.</summary>
    public int RequestLimit { get; set; } = 600;

    public int TimeWindowSeconds { get; set; } = 60;
}
