# JobManagement

[![NuGet](https://img.shields.io/nuget/v/JobManagement)](https://www.nuget.org/packages/JobManagement)
[![Downloads](https://img.shields.io/nuget/dt/JobManagement)](https://www.nuget.org/packages/JobManagement)
[![CI](https://github.com/erfan-alk82/JobManagement/actions/workflows/ci.yml/badge.svg)](https://github.com/erfan-alk82/JobManagement/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/erfan-alk82/JobManagement)](https://github.com/erfan-alk82/JobManagement/blob/main/LICENSE)

Background jobs for .NET that run on the storage you already have. JobManagement handles priorities, scheduling,
retries, timeouts and crash recovery; you decide where jobs are kept: in PostgreSQL or SQL Server through Entity
Framework Core, or anywhere else by implementing one interface.

- **Reliable**: jobs are leased to a worker, and picked up again if that worker dies.
- **Retries**: exponential or constant backoff, then dead-lettering with the full attempt history.
- **Control**: schedule, prioritize, cancel, pause and resume jobs, including running ones for cancel.
- **Durable**: keep jobs in [your PostgreSQL or SQL Server database](#jobs-in-your-database), or
  [write a store](https://github.com/erfan-alk82/JobManagement/blob/main/docs/custom-job-store.md) for anything else. An in-memory store is included.
- **Small**: depends only on the `Microsoft.Extensions` hosting and logging abstractions.
- **Modern**: nullable annotations, and ready for trimming and native AOT.

**Try it without installing anything:** [playground in your browser](https://erfan-alk82.github.io/JobManagement/) ·
[open in GitHub Codespaces](https://codespaces.new/erfan-alk82/JobManagement)

## Quick start

Works on .NET 8, 9, 10 and 11.

```bash
dotnet new worker -n MyWorker
cd MyWorker
dotnet add package JobManagement
```

Replace `Program.cs` with this, then `dotnet run`:

```csharp
using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Serialization;
using JobManagement.DependencyInjection;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.ValueObjects;

var builder = Host.CreateApplicationBuilder(args);

builder.Services
    .AddJobManagement()
    .AddJobManagementLogging()          // log every engine event
    .AddInMemoryJobStore()              // for production, see "Jobs in your database"
    .AddJobHandler<SendEmailHandler>()
    .AddJobWorker(o => o.MaxConcurrency = 4);

var host = builder.Build();

var engine = host.Services.GetRequiredService<IJobEngine>();
var serializer = host.Services.GetRequiredService<IJobPayloadSerializer>();

var body = serializer.Serialize(new SendEmail("ada@example.com", "Hello"));
await engine.EnqueueAsync(new EnqueueJobRequest(new JobPayload("SendEmail", body)));

host.Run();

public record SendEmail(string To, string Subject);

public class SendEmailHandler(IJobPayloadSerializer serializer, ILogger<SendEmailHandler> logger)
    : JobHandler<SendEmail>(serializer)
{
    public override string Type => "SendEmail";

    protected override Task<JobExecutionResult> HandleAsync(SendEmail email, Job job, CancellationToken ct)
    {
        logger.LogInformation("Sending '{Subject}' to {To}", email.Subject, email.To);
        return Task.FromResult(JobExecutionResult.Success());
    }
}
```

## Jobs in your database

The in-memory store loses its jobs on restart. `JobManagement.EntityFrameworkCore` keeps them in PostgreSQL or SQL Server,
and lets several worker processes share them. Continue with the project from the quick start:

```bash
docker run --name jobs-db -e POSTGRES_PASSWORD=dev -p 5432:5432 -d postgres:17-alpine   # or use your own server
dotnet add package JobManagement.EntityFrameworkCore
dotnet add package Npgsql.EntityFrameworkCore.PostgreSQL --version "10.*"   # the number of your .NET version
```

For SQL Server, add `Microsoft.EntityFrameworkCore.SqlServer` instead. In `Program.cs`, add the job table to a `DbContext`, which can be the one you already have:

```csharp
// at the top
using JobManagement.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

// at the bottom
public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddJobManagement();
}
```

Register the context, and replace `.AddInMemoryJobStore()` with the new store:

```csharp
builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseNpgsql("Host=localhost;Database=jobs;Username=postgres;Password=dev"));   // or UseSqlServer(...)

    .AddEntityFrameworkCoreJobStore<AppDbContext>()
```

Create the table before the first job is enqueued, right after `builder.Build()`. This is enough to try it; in an
application, use a migration instead:

```csharp
using (var scope = host.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
}
```

Start the program in two terminals to see two workers share the jobs. Migrations, deleting old jobs and everything else is
in the [database guide](https://github.com/erfan-alk82/JobManagement/blob/main/docs/entity-framework-core.md).

## Enqueueing

Everything except the payload is optional (`JobPriority` is in `JobManagement.Domain.Enums`):

```csharp
var result = await engine.EnqueueAsync(new EnqueueJobRequest(new JobPayload("SendEmail", body))
{
    RunAtUtc = DateTimeOffset.UtcNow.AddMinutes(10),   // default: as soon as possible
    Priority = JobPriority.High,                       // default: Normal
    RetryPolicy = new RetryPolicy(                     // default: 3 attempts, 5 s doubling up to 2 min
        MaxAttempts: 5,
        BaseDelay: TimeSpan.FromSeconds(10),
        MaxDelay: TimeSpan.FromMinutes(5)),
    AttemptTimeout = TimeSpan.FromSeconds(30),         // default: none
    CorrelationId = "order-42",
    Tags = new Dictionary<string, string> { ["tenant"] = "acme" },
});

await engine.PauseAsync(result.JobId);
await engine.ResumeAsync(result.JobId);
await engine.CancelAsync(result.JobId);
```

Use `IJobStore.GetAsync` and `IJobStore.QueryAsync` to look at jobs, for example by status, type or tag.

## Writing handlers

- **Make them idempotent.** Execution is at-least-once: a job can run again if its worker crashes after doing the work
  but before reporting it.
- **Honour the cancellation token.** It is signalled when the attempt times out, the job is cancelled or the host
  shuts down. .NET cannot stop a handler that ignores it.
- **Failing** means returning `JobExecutionResult.Fail(...)` or throwing; both follow the retry policy.
- **Handlers are singletons.** For scoped services such as a `DbContext`, inject `IServiceScopeFactory` and create a
  scope in `HandleAsync`.

A host shutdown counts as a failed attempt, so a job with `RetryPolicy.NoRetry` that is interrupted is dead-lettered
instead of silently running twice.

## Job lifecycle

```mermaid
stateDiagram-v2
    [*] --> Queued
    [*] --> Scheduled: RunAtUtc set
    Scheduled --> Queued: time has come
    Queued --> Running
    Running --> Succeeded
    Running --> Scheduled: failed, retry later
    Running --> DeadLettered: no attempts left
    Running --> Cancelled
    Queued --> Paused
    Scheduled --> Paused
    Paused --> Queued: resumed
```

Queued, scheduled and paused jobs can also be cancelled. Each worker holds a lease on the job it runs and renews it
in the background. If the lease expires, another worker records the lost attempt as `LeaseExpired` and continues with
the retry policy.

## Configuration

| Option | Default | Meaning |
|---|---|---|
| `JobEngineOptions.WorkerId` | machine name | Name of this worker in leases and events |
| `JobEngineOptions.DefaultLeaseDuration` | 1 min | How long a crashed worker blocks its job |
| `JobEngineOptions.LeaseRenewInterval` | 20 s | Must be shorter than the lease duration |
| `JobWorkerOptions.MaxConcurrency` | 1 | Jobs this worker runs in parallel |
| `JobWorkerOptions.IdleDelay` | 300 ms | Pause between polls when there is no work |
| `JobWorkerOptions.ErrorDelay` | 2 s | Pause after an unexpected error, such as the store being down |

## Trimming and native AOT

The library is trim- and AOT-safe. Reflection-based JSON is off in such apps, so give the payload serializer a
source-generated context before calling `AddJobManagement()`. Without the web defaults, payloads written by the default
serializer would be read as empty.

```csharp
builder.Services.AddSingleton<IJobPayloadSerializer>(
    new JsonJobPayloadSerializer(PayloadContext.Default.Options));

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]   // same JSON as the default serializer
[JsonSerializable(typeof(SendEmail))]
internal partial class PayloadContext : JsonSerializerContext;
```

## Observability

Implement `IJobEventSink` to forward events to your telemetry, or call `AddJobManagementLogging()` to log them.

| Event | When |
|---|---|
| `job.enqueued`, `job.dequeued`, `job.running`, `job.succeeded` | Normal progress |
| `job.failed_attempt` | An attempt failed; followed by one of the next three |
| `job.retry_scheduled`, `job.retry_queued`, `job.deadlettered` | What happens after the failure |
| `job.cancelled`, `job.paused`, `job.resumed` | Someone asked for it |
| `job.lease_renewed`, `job.lease_renew_failed`, `job.lease_lost` | Lease housekeeping |

## Limitations

- .NET Framework and .NET Standard 2.0 are not supported: `IJobStore` uses default interface methods.
- No recurring (cron) jobs; enqueue the next run from the handler or use a scheduler in front.
- The included in-memory store loses its jobs on restart and works in one process only. Ready-made durable stores exist
  for PostgreSQL and SQL Server.

## Contributing

Issues and pull requests are welcome, see
[CONTRIBUTING.md](https://github.com/erfan-alk82/JobManagement/blob/main/CONTRIBUTING.md). Report vulnerabilities as
described in [SECURITY.md](https://github.com/erfan-alk82/JobManagement/blob/main/SECURITY.md). Changes are listed in
the [changelog](https://github.com/erfan-alk82/JobManagement/blob/main/CHANGELOG.md).

Licensed under [Apache-2.0](https://github.com/erfan-alk82/JobManagement/blob/main/LICENSE).
