# Mistruna.Core

[![CI](https://github.com/mistruna/Mistruna.Core/workflows/CI/badge.svg)](https://github.com/mistruna/Mistruna.Core/actions?query=workflow%3ACI)
[![NuGet](https://img.shields.io/nuget/v/Mistruna.Core.svg)](https://www.nuget.org/packages/Mistruna.Core)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

Production-oriented .NET building blocks for ASP.NET Core microservices: CQRS, validation, ProblemDetails, persistence, Redis, RabbitMQ, observability, resilience, and optional monetization primitives.

## Packages

| Package | TFM | Responsibility |
|---------|-----|----------------|
| `Mistruna.Core.Abstractions` | `net8.0;net10.0` | Results, CQRS markers, entity/value-object bases, persistence contracts, domain events, and pagination DTOs |
| `Mistruna.Core` | `net10.0` | MediatR registration, validation and logging behaviors, exceptions, and core DI |
| `Mistruna.Core.AspNetCore` | `net10.0` | ProblemDetails, health, versioning, CORS, JWT, and one limit of requests per user |
| `Mistruna.Core.EfCore` | `net10.0` | EF repositories, unit of work, and conventions |
| `Mistruna.Core.Auditing` | `net10.0` | Audit trail: who did what, saved with the change and sent to the audit service |
| `Mistruna.Core.Caching.Redis` | `net10.0` | Redis caching and health check |
| `Mistruna.Core.Logging` | `net10.0` | One set-up of logs for every service: Serilog, request lines, correlation ids, masking |
| `Mistruna.Core.Messaging.RabbitMq` | `net10.0` | RabbitMQ.Client 7 asynchronous bus |
| `Mistruna.Core.Messaging.Outbox` | `net10.0` | Reliable integration events: outbox and inbox on EF Core and PostgreSQL |
| `Mistruna.Core.Monetization` | `net10.0` | API keys, plan authorization, tiered rate limits, idempotency, and metering |
| `Mistruna.Core.Observability` | `net10.0` | OpenTelemetry registration and MediatR activity enrichment |
| `Mistruna.Core.Resilience` | `net10.0` | HttpClient resilience presets and marked-command retry behavior |
| `Mistruna.Core.Testing` | `net10.0` | EF async providers and consumer test helpers |

There is no umbrella meta-package. Add only the packages your service uses:

```bash
dotnet add package Mistruna.Core
dotnet add package Mistruna.Core.AspNetCore
dotnet add package Mistruna.Core.EfCore
```

## Quick start

```csharp
using Mistruna.Core.DependencyInjection;
using Mistruna.Core.AspNetCore.DependencyInjection;
using Mistruna.Core.EfCore;

builder.Services.AddMistrunaCore(options =>
{
    options.RegisterAssemblies(typeof(Program).Assembly);
    options.AddValidation();
    options.AddLoggingBehavior();
});
builder.Services.AddMistrunaAspNetCore();
builder.Services.AddMistrunaEfCore<AppDbContext>();

var app = builder.Build();
app.UseMistrunaExceptionHandler();
```

Optional integrations compose independently:

```csharp
builder.Services.AddMistrunaRedis(builder.Configuration);
builder.Services.AddMistrunaRabbitMq(builder.Configuration);
builder.Services.AddMistrunaObservability(builder.Configuration);
builder.Services.AddMistrunaResilience();
builder.Services.AddMistrunaMonetization();

app.UseMistrunaTieredRateLimiting();
app.UseMistrunaIdempotency();
app.UseMistrunaUsageMetering();
```

Define requests with the markers from `Mistruna.Core.Abstractions`:

```csharp
public sealed record GetUserQuery(Guid Id) : IQuery<UserDto>;
public sealed record CreateUserCommand(string Email) : ICommand<Guid>;
```

## Integration events

`IMistrunaRabbitBus` sends a message at once and does not wait for the broker. When losing a message is not acceptable,
use `Mistruna.Core.Messaging.Outbox`: the event is saved in the transaction of the data it is about, sent after the
commit and handled once by each queue. Both services need PostgreSQL.

```csharp
[EventName("shop.order-placed.v1")]
public sealed record OrderPlaced(Guid OrderId);

// In OnModelCreating of the DbContext, then add a migration:
modelBuilder.AddMistrunaMessaging();

// The service that produces events:
builder.Services.AddMistrunaRabbitMq(builder.Configuration);
builder.Services.AddMistrunaOutbox<ShopDbContext>();

outbox.Add(new OrderPlaced(order.Id)); // IEventOutbox
await db.SaveChangesAsync();

// The service that handles them (IEventHandler<OrderPlaced>):
builder.Services.AddMistrunaEventConsumer<MailDbContext>(
    "mail", events => events.On<OrderPlaced, OrderPlacedHandler>());
```

- Services start and work without the broker; saved events are sent when it is back.
- A failed handler is repeated after 1, 5 and 30 seconds (`RetryDelays`), then the event is moved to `<queue>.dead`.
  Following events of the queue wait during the repeats.
- Events keep the order of saving, also with several instances of a service. An event moved to `<queue>.dead` is skipped.
- Only changes made through the registered `DbContext` are applied once. An e-mail or an HTTP call inside a handler can
  be repeated.
- The broker drops an event that no queue is subscribed to, so start a new consumer once before its events are produced.

## Audit trail

`Mistruna.Core.Auditing` writes down who did what. An entry goes through the outbox, so it is saved with the change it is
about and reaches the audit service (event `audit.recorded.v1`) even if that service or the broker is down for a while.

```csharp
builder.Services.AddScoped<IAuditActor, HttpAuditActor>(); // the current user and address, written by the service
builder.Services.AddMistrunaOutbox<ShopDbContext>();
builder.Services.AddMistrunaAuditing<ShopDbContext>("shop-service");

audit.Record(new AuditEntry("shop.price-changed") // IAuditTrail
{
    SubjectType = "product", SubjectId = product.Id.ToString(),
    Details = new Dictionary<string, string> { ["from"] = "10", ["to"] = "12" }
});
await db.SaveChangesAsync();
```

- `RecordNowAsync` saves an entry apart from other changes: for refused actions and for reading of personal data.
- Do not put passwords, tokens, names of people or their texts into an entry.

## Logs

`Mistruna.Core.Logging` makes the logs of all services look the same.

```csharp
Log.Logger = MistrunaLogging.CreateStartupLogger("shop-service"); // before the host is built

builder.AddMistrunaLogging("shop-service"); // first, then OpenTelemetry and other providers

app.UseMistrunaRequestLogging(); // before UseMistrunaExceptionHandler
```

- Development has readable lines, other environments one JSON object per line. Every line has `Service`.
- A request is one line with its status and duration, without the query string. A status of 500 and above is an error, successful
  probes (`/health`) are left out.
- `X-Correlation-ID` of the caller is kept if it has up to 64 plain characters, otherwise the id of the trace is used. It is in the
  answer and in every line of the request as `CorrelationId`.
- Values named `Email`, `Phone`, `Username`, `Password`, `Token` and the like are written as `***`. It is only a guard: log ids.
- Levels are built in. `Serilog:MinimumLevel` in the configuration changes them.

## Tokens signed with a public key

`AddMistrunaJwtAuthorization` checks tokens with the shared `Jwt:Key` or, when `Jwt:MetadataAddress` points to the OpenID
configuration of the issuer, with the public keys (ES256) published there. With both settings both signatures are valid,
which allows replacing the shared key without signing users out.

## Foundation features

- System.Text.Json-only serialization and RFC 7807 ProblemDetails
- MediatR command/query markers with opt-in validation and logging behaviors
- EF Core repository, specification, and unit-of-work implementations
- Redis caching and health checks
- RabbitMQ.Client 7 async publishing via `IMistrunaRabbitBus.PublishAsync`
- OpenTelemetry tracing, metrics, and MediatR activity enrichment
- HttpClient resilience presets and optional marked-command retries
- API key authentication, plan authorization, rate limits, idempotency, and metering
- EF async query providers and result assertions for consumer tests

## Samples

```powershell
dotnet run --project samples/Mistruna.Core.Samples.BasicApi
dotnet run --project samples/Mistruna.Core.Samples.WorkerRabbit
dotnet run --project samples/Mistruna.Core.Samples.ApiWithOtel
```

The RabbitMQ sample requires a broker. See [samples/README.md](samples/README.md) for configuration.

## Build

Prerequisite: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
dotnet format --verify-no-changes
dotnet test
dotnet pack --configuration Release --output ./artifacts
```

`./Build.ps1` runs restore, build, test, and pack. Packages are written to `artifacts/`.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Pull requests are welcome.

## License

MIT — see [LICENSE](LICENSE).
