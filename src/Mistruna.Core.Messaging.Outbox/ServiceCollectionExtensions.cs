using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Mistruna.Core.Messaging.RabbitMq.DependencyInjection;

namespace Mistruna.Core.Messaging.Outbox;

/// <summary>Registration of reliable integration events.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="IEventOutbox"/> and sends saved events in the background. Needs <c>AddMistrunaRabbitMq</c>,
    /// PostgreSQL and <see cref="ModelBuilderExtensions.AddMistrunaMessaging"/> in the model.
    /// </summary>
    public static IServiceCollection AddMistrunaOutbox<TContext>(
        this IServiceCollection services,
        Action<OutboxOptions>? configure = null)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<OutboxOptions>().Configure(options => configure?.Invoke(options));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IEventOutbox, EventOutbox<TContext>>();
        return services.AddHostedService<OutboxDispatcher<TContext>>();
    }

    /// <summary>
    /// Subscribes a queue to events. Every event changes the database once, even when it is delivered again.
    /// </summary>
    public static IServiceCollection AddMistrunaEventConsumer<TContext>(
        this IServiceCollection services,
        string queue,
        Action<EventSubscriptions> configure)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var subscriptions = new EventSubscriptions();
        configure(subscriptions);
        services.TryAddSingleton(TimeProvider.System);

        foreach (var handlerType in subscriptions.HandlerTypes)
        {
            services.TryAddScoped(handlerType);
        }

        return services.AddMistrunaRabbitEventConsumer(
            queue,
            subscriptions.Handlers.Keys,
            (provider, envelope, cancellationToken) =>
                InboxExecutor<TContext>.HandleAsync(provider, queue, envelope, subscriptions, cancellationToken));
    }
}
