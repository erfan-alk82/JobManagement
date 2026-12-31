# JobManagement

[![NuGet](https://img.shields.io/nuget/v/JobManagement)](https://www.nuget.org/packages/JobManagement)
[![Downloads](https://img.shields.io/nuget/dt/JobManagement)](https://www.nuget.org/packages/JobManagement)
[![CI](https://github.com/erfan-alk82/JobManagement/actions/workflows/ci.yml/badge.svg)](https://github.com/erfan-alk82/JobManagement/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/erfan-alk82/JobManagement)](https://github.com/erfan-alk82/JobManagement/blob/main/LICENSE)

Background jobs for .NET that run on the storage you already have. JobManagement handles priorities, scheduling,
retries, timeouts and crash recovery; you decide where jobs are kept by implementing one interface.

- **Reliable**: jobs are leased to a worker, and picked up again if that worker dies.
- **Retries**: exponential or constant backoff, then dead-lettering with the full attempt history.
- **Recurring jobs**: cron expressions with time zones; each run is enqueued once, however many workers you have.
- **Control**: schedule, prioritize, cancel, pause and resume jobs, including running ones for cancel.
- **Storage-agnostic**: an in-memory store is included; [write your own](https://github.com/erfan-alk82/JobManagement/blob/main/docs/custom-job-store.md) for production.
- **Small**: depends only on the `Microsoft.Extensions` hosting and logging abstractions, and on
  [Cronos](https://github.com/HangfireIO/Cronos) for cron expressions.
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
using JobManagement;
using JobManagement.DependencyInjection;
using JobManagement.Domain.Models;

var builder = Host.CreateApplicationBuilder(args);

builder.Services
    .AddJobManagement()
    .AddInMemoryJobStore()              // replace with your own IJobStore in production
    .AddJobHandler<SendEmail, SendEmailHandler>()
    .AddJobWorker(o => o.MaxConcurrency = 4);

var host = builder.Build();

var jobs = host.Services.GetRequiredService<IJobClient>();
await jobs.EnqueueAsync(new SendEmail("ada@example.com", "Hello"));

host.Run();

public record SendEmail(string To, string Subject);

public class SendEmailHandler(ILogger<SendEmailHandler> logger) : IJobHandler<SendEmail>
{
    public Task HandleAsync(SendEmail email, Job job, CancellationToken ct)
    {
        logger.LogInformation("Sending '{Subject}' to {To}", email.Subject, email.To);
        return Task.CompletedTask;
    }
}
```

## Enqueueing

Inject `IJobClient` and pass the payload. All options are optional (`JobPriority` is in `JobManagement.Domain.Enums`,
`RetryPolicy` in `JobManagement.Domain.ValueObjects`):

```csharp
JobId id = await jobs.EnqueueAsync(new SendEmail("ada@example.com", "Hello"), new EnqueueOptions
{
    Delay = TimeSpan.FromMinutes(10),                  // or RunAtUtc; default: as soon as possible
    Priority = JobPriority.High,                       // default: Normal
    RetryPolicy = new RetryPolicy(                     // default: 3 attempts, 5 s doubling up to 2 min
        MaxAttempts: 5,
        BaseDelay: TimeSpan.FromSeconds(10),
        MaxDelay: TimeSpan.FromMinutes(5)),
    AttemptTimeout = TimeSpan.FromSeconds(30),         // default: none
    CorrelationId = "order-42",
    Tags = new Dictionary<string, string> { ["tenant"] = "acme" },
});
```

Jobs are stored under the class name of the payload, here `SendEmail`. Put `[JobType("send-email")]` on the payload to
choose the name yourself; then you can rename the class without losing stored jobs.

`IJobEngine` controls jobs, and also enqueues without a payload class (`EnqueueJobRequest`):

```csharp
await engine.PauseAsync(id);
await engine.ResumeAsync(id);
await engine.CancelAsync(id);
```

Use `IJobStore.GetAsync` and `IJobStore.QueryAsync` to look at jobs, for example by status, type or tag.

## Recurring jobs

```csharp
builder.Services.AddRecurringJob("nightly-report", "0 2 * * *", new BuildReport(Full: true), o =>
{
    o.TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");   // default: UTC
    o.CatchUpWindow = TimeSpan.FromHours(1);                             // default: 5 minutes
});
```

The cron expression has five fields, or six with seconds in front. The payload needs a handler like any other job.

- **Several processes:** register the job in each of them. Every run is enqueued only once if they share a store.
- **Downtime:** if no process was up at the time of a run, or the store was down for more than a minute, only the latest
  run missed within `CatchUpWindow` is enqueued afterwards. Keep finished jobs in your store for longer than that,
  otherwise a run can be repeated. The in-memory store forgets them on restart.
- **Overlap:** a run starts even if the previous one is still going.
- **Finding runs:** they have the tag `recurring-job` with the name of the recurring job.

## Writing handlers

- **Make them idempotent.** Execution is at-least-once: a job can run again if its worker crashes after doing the work
  but before reporting it. `job.Id` stays the same.
- **Honour the cancellation token.** It is signalled when the attempt times out, the job is cancelled or the host
  shuts down. .NET cannot stop a handler that ignores it.
- **Failing** means throwing an exception. The retry policy decides what happens next.
- **Scoped services just work.** Every attempt gets its own dependency injection scope, so you can inject a `DbContext`.

Handlers registered with `AddJobHandler<THandler>()` (classes based on `IJobHandler` or `JobHandler<TPayload>`) are
singletons instead. They choose their job type at runtime and can return `JobExecutionResult.Fail(...)`. A job type
cannot have both kinds of handler.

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
- No database provider is included. The in-memory store loses its jobs on restart and works in one process only.

## Contributing

Issues and pull requests are welcome, see
[CONTRIBUTING.md](https://github.com/erfan-alk82/JobManagement/blob/main/CONTRIBUTING.md). Report vulnerabilities as
described in [SECURITY.md](https://github.com/erfan-alk82/JobManagement/blob/main/SECURITY.md). Changes are listed in
the [changelog](https://github.com/erfan-alk82/JobManagement/blob/main/CHANGELOG.md).

Licensed under [Apache-2.0](https://github.com/erfan-alk82/JobManagement/blob/main/LICENSE).
