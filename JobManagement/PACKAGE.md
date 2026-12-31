Background jobs for .NET that run on the storage you already have. JobManagement handles priorities, scheduling,
retries, timeouts and crash recovery; you decide where jobs are kept by implementing one interface.

[Documentation](https://github.com/erfan-alk82/JobManagement#readme) ·
[Try it in your browser](https://erfan-alk82.github.io/JobManagement/) ·
[Changelog](https://github.com/erfan-alk82/JobManagement/blob/main/CHANGELOG.md)

## Features

- **Crash recovery**: jobs are leased to a worker, and picked up again if that worker dies.
- **Retries**: exponential or constant backoff, then dead-lettering with the full attempt history.
- **Scheduling and priorities**: run a job later, or before others.
- **Control**: cancel, pause and resume jobs, and limit how long an attempt may take.
- **Parallel workers**: several jobs at once per process, and several processes on a shared store.
- **Any storage**: an in-memory store is included; implement `IJobStore` to use your database.
- **Small**: depends only on the `Microsoft.Extensions` hosting and logging abstractions.
- **Modern**: nullable annotations, and ready for trimming and native AOT.

## Quick start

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
    .AddInMemoryJobStore()              // replace with your own IJobStore in production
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

## Supported frameworks

| Package version | .NET 8 | .NET 9 | .NET 10 | .NET 11 |
|---|---|---|---|---|
| 1.1 and later | yes | yes | yes | yes |
| 1.0 | no | no | yes | yes |

.NET Framework and .NET Standard 2.0 are not supported.

## Before you go to production

- **Bring a store.** The in-memory store loses its jobs on restart and works in one process only. The
  [store guide](https://github.com/erfan-alk82/JobManagement/blob/main/docs/custom-job-store.md) includes the SQL for
  PostgreSQL.
- **Make handlers idempotent.** Execution is at-least-once: a job can run again if its worker crashes after doing the
  work but before reporting it.
- **Recurring (cron) jobs are not included.** Enqueue the next run from the handler, or use a scheduler in front.

## Feedback

Questions, bugs and ideas are welcome in the
[issue tracker](https://github.com/erfan-alk82/JobManagement/issues). Licensed under Apache-2.0.
