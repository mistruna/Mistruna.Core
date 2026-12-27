namespace Mistruna.Core.Messaging.RabbitMq;

/// <summary>
/// Configures the RabbitMQ broker connection.
/// </summary>
public sealed class RabbitMqOptions
{
    /// <summary>Gets or sets the broker host name.</summary>
    public string HostName { get; set; } = "localhost";

    /// <summary>Gets or sets the broker port.</summary>
    public int Port { get; set; } = 5672;

    /// <summary>Gets or sets the broker user name.</summary>
    public string UserName { get; set; } = "guest";

    /// <summary>Gets or sets the broker password.</summary>
    public string Password { get; set; } = "guest";

    /// <summary>Gets or sets the virtual host.</summary>
    public string VirtualHost { get; set; } = "/";

    /// <summary>Gets or sets the client-provided connection name.</summary>
    public string ClientProvidedName { get; set; } = "Mistruna";

    /// <summary>Topic exchange of integration events.</summary>
    public string EventsExchange { get; set; } = "mistruna.events";

    /// <summary>Pauses before a failed event is handled again; 1, 5 and 30 seconds by default.</summary>
    public TimeSpan[]? RetryDelays { get; set; }

    /// <summary>Pause before an event consumer connects to an unavailable broker again.</summary>
    public TimeSpan ReconnectDelay { get; set; } = TimeSpan.FromSeconds(5);
}
