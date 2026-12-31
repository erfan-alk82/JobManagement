Background jobs for .NET that run on the storage you already have. JobManagement handles priorities, scheduling,
retries, timeouts and crash recovery; you decide where jobs are kept: in PostgreSQL or SQL Server through Entity
Framework Core, or anywhere else by implementing one interface.

[Documentation](https://github.com/erfan-alk82/JobManagement#readme) ·
[Try it in your browser](https://erfan-alk82.github.io/JobManagement/) ·
[Changelog](https://github.com/erfan-alk82/JobManagement/blob/main/CHANGELOG.md)

## Features

- **Crash recovery**: jobs are leased to a worker, and picked up again if that worker dies.
- **Retries**: exponential or constant backoff, then dead-lettering with the full attempt history.
- **Scheduling and priorities**: run a job later, or before others.
- **Recurring jobs**: cron expressions with time zones; each run is enqueued once, however many workers you have.
- **Scoped handlers**: every attempt has its own dependency injection scope, so you can inject a `DbContext`.
- **Control**: cancel, pause and resume jobs, and limit how long an attempt may take.
- **Parallel workers**: several jobs at once per process, and several processes on a shared store.
- **Any storage**: [JobManagement.EntityFrameworkCore](https://www.nuget.org/packages/JobManagement.EntityFrameworkCore)
  for PostgreSQL and SQL Server, `IJobStore` for anything else, and an in-memory store to start with.
- **Small**: the core depends only on the `Microsoft.Extensions` hosting and logging abstractions, and on
  [Cronos](https://github.com/HangfireIO/Cronos) for cron expressions.
- **Modern**: nullable annotations, and ready for trimming and native AOT.

## Quick start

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
    .AddInMemoryJobStore()              // for production, see below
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

## Supported frameworks

| Package version | .NET 8 | .NET 9 | .NET 10 | .NET 11 |
|---|---|---|---|---|
| 1.1 and later | yes | yes | yes | yes |
| 1.0 | no | no | yes | yes |

.NET Framework and .NET Standard 2.0 are not supported.

## Before you go to production

- **Use a durable store.** The in-memory store loses its jobs on restart and works in one process only. For PostgreSQL and
  SQL Server, add
  [JobManagement.EntityFrameworkCore](https://www.nuget.org/packages/JobManagement.EntityFrameworkCore). For other
  databases, follow the [store guide](https://github.com/erfan-alk82/JobManagement/blob/main/docs/custom-job-store.md).
- **Make handlers idempotent.** Execution is at-least-once: a job can run again if its worker crashes after doing the
  work but before reporting it.

## Feedback

Questions, bugs and ideas are welcome in the
[issue tracker](https://github.com/erfan-alk82/JobManagement/issues). Licensed under Apache-2.0.
