using Mistruna.Core.Abstractions.Events;

namespace Mistruna.Core.Abstractions.Auditing;

/// <summary>An entry of the audit trail on its way from a service to the audit service.</summary>
[EventName("audit.recorded.v1")]
public sealed record AuditRecorded
{
    /// <summary>Id of the entry.</summary>
    public required Guid Id { get; init; }

    /// <summary>Service where it happened.</summary>
    public required string Service { get; init; }

    /// <summary>Stable name of the action.</summary>
    public required string Action { get; init; }

    /// <summary>When it happened.</summary>
    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>Who did it; absent for a guest and for background work.</summary>
    public Guid? ActorUserId { get; init; }

    /// <summary>Address of the client.</summary>
    public string? IpAddress { get; init; }

    /// <summary>Kind of the thing the action was about.</summary>
    public string? SubjectType { get; init; }

    /// <summary>Id of the thing the action was about.</summary>
    public string? SubjectId { get; init; }

    /// <summary>Why the action was refused or failed; absent when it succeeded.</summary>
    public string? FailureCode { get; init; }

    /// <summary>Id of the trace, which connects the entry with the logs.</summary>
    public string? TraceId { get; init; }

    /// <summary>Chosen values that explain the action.</summary>
    public IReadOnlyDictionary<string, string>? Details { get; init; }
}
