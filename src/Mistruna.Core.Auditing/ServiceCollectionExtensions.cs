using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Mistruna.Core.Abstractions.Auditing;
using Mistruna.Core.Messaging.Outbox;

namespace Mistruna.Core.Auditing;

/// <summary>Registration of the audit trail.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="IAuditTrail"/>. Needs <c>AddMistrunaOutbox</c> for the same context and an <see cref="IAuditActor"/>.
    /// </summary>
    /// <param name="services">Services of the application.</param>
    /// <param name="service">Name of this service in the entries, for example <c>user-service</c>.</param>
    public static IServiceCollection AddMistrunaAuditing<TContext>(this IServiceCollection services, string service)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(service.Length, AuditLimits.Name, nameof(service));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new AuditSource(service));
        services.TryAddScoped<IAuditTrail, AuditTrail<TContext>>();
        return services;
    }
}
