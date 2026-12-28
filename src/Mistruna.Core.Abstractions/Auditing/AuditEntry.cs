namespace Mistruna.Core.Abstractions.Auditing;

/// <summary>What happened. Never put passwords, tokens, names of people or their texts here.</summary>
/// <param name="Action">Stable name of the action, for example <c>user.role-granted</c>.</param>
public sealed record AuditEntry(string Action)
{
    /// <summary>Kind of the thing the action was about, for example <c>user</c>.</summary>
    public string? SubjectType { get; init; }

    /// <summary>Id of the thing the action was about.</summary>
    public string? SubjectId { get; init; }

    /// <summary>Who did it, when it is not the user of the current request: a sign-in has no user yet.</summary>
    public Guid? ActorUserId { get; init; }

    /// <summary>Why the action was refused or failed: a code, not a text. Absent when it succeeded.</summary>
    public string? FailureCode { get; init; }

    /// <summary>The address of the client is not kept, for example when the account is deleted.</summary>
    public bool WithoutIpAddress { get; init; }

    /// <summary>Chosen values that explain the action, for example the old and the new role.</summary>
    public IReadOnlyDictionary<string, string>? Details { get; init; }
}
