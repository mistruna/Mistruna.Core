using System.Net;
using System.Net.Sockets;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Xunit;

namespace Mistruna.Core.IntegrationTests;

/// <summary>PostgreSQL and RabbitMQ shared by the tests; each test uses its own database, exchange and queue.</summary>
public sealed class MessagingFixture : IAsyncLifetime
{
    public PostgreSqlContainer Postgres { get; } = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public RabbitMqContainer Rabbit { get; } = new RabbitMqBuilder("rabbitmq:3-management-alpine")
        .WithUsername("guest").WithPassword("guest").Build();

    public Task InitializeAsync() => Task.WhenAll(Postgres.StartAsync(), Rabbit.StartAsync());

    public async Task DisposeAsync()
    {
        await Postgres.DisposeAsync();
        await Rabbit.DisposeAsync();
    }
}

/// <summary>Stands between a service and the broker, so a test can cut the connection and restore it.</summary>
public sealed class BrokerLink(int brokerPort) : IDisposable
{
    private readonly List<TcpClient> _clients = [];
    private TcpListener? _listener;

    public int Port { get; private set; } = FreePort();

    public void Connect()
    {
        _listener = new TcpListener(IPAddress.Loopback, Port);
        _listener.Start();
        _ = AcceptAsync(_listener);
    }

    public void Cut()
    {
        _listener?.Stop();
        _listener = null;
        lock (_clients)
        {
            _clients.ForEach(client => client.Dispose());
            _clients.Clear();
        }
    }

    public void Dispose() => Cut();

    private async Task AcceptAsync(TcpListener listener)
    {
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync();
                var broker = new TcpClient();
                await broker.ConnectAsync(IPAddress.Loopback, brokerPort);
                lock (_clients)
                {
                    _clients.AddRange([client, broker]);
                }

                _ = PumpAsync(client, broker);
                _ = PumpAsync(broker, client);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // The link was cut.
        }
    }

    private static async Task PumpAsync(TcpClient from, TcpClient to)
    {
        try
        {
            await from.GetStream().CopyToAsync(to.GetStream());
        }
        catch (Exception)
        {
            // The link was cut.
        }
        finally
        {
            from.Dispose();
            to.Dispose();
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
