namespace Mistruna.Core.Abstractions.Auditing;

/// <summary>Longest values of an entry. The audit service has columns of the same length.</summary>
public static class AuditLimits
{
    /// <summary>Name of the service, name of the action and code of the failure.</summary>
    public const int Name = 100;

    /// <summary>Kind and id of the subject; longer values are cut.</summary>
    public const int Subject = 100;

    /// <summary>One value of the details; longer values are cut.</summary>
    public const int Detail = 500;
}
