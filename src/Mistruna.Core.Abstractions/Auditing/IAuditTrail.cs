namespace Mistruna.Core.Abstractions.Auditing;

/// <summary>Writes down who did what.</summary>
public interface IAuditTrail
{
    /// <summary>
    /// Adds the entry to the changes of the current context. The next <c>SaveChanges</c> saves both or neither.
    /// </summary>
    void Record(AuditEntry entry);

    /// <summary>
    /// Saves the entry at once and apart from the changes of the current context. For refused actions and for reading
    /// of personal data, where there is nothing else to save.
    /// </summary>
    Task RecordNowAsync(AuditEntry entry, CancellationToken cancellationToken = default);
}
