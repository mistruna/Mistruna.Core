using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mistruna.Core.Abstractions.Auditing;
using Mistruna.Core.Messaging.Outbox;

namespace Mistruna.Core.Auditing;

/// <summary>Sends the entries through the outbox of the service.</summary>
internal sealed partial class AuditTrail<TContext>(
    AuditSource source,
    IEventOutbox outbox,
    IAuditActor actor,
    IServiceScopeFactory scopes,
    TimeProvider timeProvider) : IAuditTrail
    where TContext : DbContext
{
    public void Record(AuditEntry entry) => outbox.Add(ToEvent(entry));

    public async Task RecordNowAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        var message = ToEvent(entry);
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IEventOutbox>().Add(message);
        await scope.ServiceProvider.GetRequiredService<TContext>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private AuditRecorded ToEvent(AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Action.Length > AuditLimits.Name || !ActionName().IsMatch(entry.Action))
        {
            throw new ArgumentException($"'{entry.Action}' is not a name of an action like 'user.role-granted'.", nameof(entry));
        }

        return new AuditRecorded
        {
            Id = Guid.CreateVersion7(),
            Service = source.Service,
            Action = entry.Action,
            OccurredAt = timeProvider.GetUtcNow(),
            ActorUserId = entry.ActorUserId ?? actor.UserId,
            IpAddress = entry.WithoutIpAddress ? null : actor.IpAddress,
            SubjectType = Cut(entry.SubjectType, AuditLimits.Subject),
            SubjectId = Cut(entry.SubjectId, AuditLimits.Subject),
            FailureCode = Cut(entry.FailureCode, AuditLimits.Name),
            TraceId = Activity.Current?.TraceId.ToString(),
            Details = entry.Details?.ToDictionary(pair => pair.Key, pair => Cut(pair.Value, AuditLimits.Detail)!)
        };
    }

    private static string? Cut(string? value, int length) => value?.Length > length ? value[..length] : value;

    [GeneratedRegex(@"^[a-z0-9-]+(\.[a-z0-9-]+)+\z")]
    private static partial Regex ActionName();
}

/// <summary>The service that writes the entries.</summary>
internal sealed record AuditSource(string Service);
