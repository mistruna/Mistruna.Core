namespace Mistruna.Core.Abstractions.Auditing;

/// <summary>Who makes the current request. A service implements it over its current user.</summary>
public interface IAuditActor
{
    /// <summary>Id of the signed-in user; absent for a guest and for background work.</summary>
    Guid? UserId { get; }

    /// <summary>Address of the client.</summary>
    string? IpAddress { get; }
}
