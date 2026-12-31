# Jobs in your database

`JobManagement.EntityFrameworkCore` keeps jobs in PostgreSQL or SQL Server through Entity Framework Core. The
[README](../README.md#jobs-in-your-database) shows the quick start; this page has the rest.

## Setup

```bash
dotnet add package JobManagement.EntityFrameworkCore
```

You also need the database provider, `Npgsql.EntityFrameworkCore.PostgreSQL` or `Microsoft.EntityFrameworkCore.SqlServer`.
Its first number has to match your .NET version, for example `--version "10.*"` on .NET 10. On .NET 8, version 9 works too.

Add the job table to the model of your context, and register the store:

```csharp
using JobManagement.DependencyInjection;
using JobManagement.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddJobManagement();   // or AddJobManagement("jobs", schema: "background")
    }
}

builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));   // or UseSqlServer
builder.Services.AddJobManagement().AddEntityFrameworkCoreJobStore<AppDbContext>();
```

`AddDbContextPool` and `AddDbContextFactory` work too, and so does `EnableRetryOnFailure`. Then create the table with a
migration, like any other:

```bash
dotnet ef migrations add AddBackgroundJobs
dotnet ef database update
```

You can rename the table and its columns, except `ReadyAtUtc`: the filter of an index refers to it by that name.

The store opens a context of its own for each operation. Enqueueing a job is therefore not part of a transaction or of
unsaved changes in your context: enqueue it after your own changes are saved.

## Several workers

Start as many processes as you like with the same database. Taking a job is one atomic statement that passes over rows
another worker is just taking (`SKIP LOCKED` on PostgreSQL, `READPAST` on SQL Server), so workers do not wait for each
other.

Give each process its own name to tell them apart in the `LeaseOwner` column and in events:

```csharp
builder.Services.AddJobManagement(o => o.WorkerId = $"{Environment.MachineName}-{Environment.ProcessId}");
```

Whether a job is due or a lease has expired is decided by the clock of the worker. Keep your servers in sync with a time
service. If clocks differ by more than the lease duration minus the renew interval (40 seconds by default), a worker can
take a job that another one is still running.

## Looking at jobs

Use `IJobStore.QueryAsync`, or query the table through your context:

```csharp
var failed = await db.Set<JobRecord>()
    .Where(j => j.Status == JobStatus.DeadLettered && j.UpdatedAtUtc > DateTimeOffset.UtcNow.AddDays(-1))
    .CountAsync();
```

`Document` holds the complete job as JSON; the other columns are copies to search by. Change jobs only through
`IJobEngine`, otherwise the two no longer match.

## Deleting old jobs

Finished jobs stay in the table. They do not slow down the workers, but they take up space. A
[recurring job](../README.md#recurring-jobs) can delete them:

```csharp
using JobManagement;
using JobManagement.DependencyInjection;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Models;
using JobManagement.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

builder.Services
    .AddJobHandler<DeleteOldJobs, DeleteOldJobsHandler>()
    .AddRecurringJob("delete-old-jobs", "0 3 * * *", new DeleteOldJobs(OlderThanDays: 30));

public record DeleteOldJobs(int OlderThanDays);

public class DeleteOldJobsHandler(AppDbContext db) : IJobHandler<DeleteOldJobs>
{
    private static readonly JobStatus[] Finished = [JobStatus.Succeeded, JobStatus.Cancelled, JobStatus.DeadLettered];

    public async Task HandleAsync(DeleteOldJobs options, Job job, CancellationToken ct)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-options.OlderThanDays);
        await db.Set<JobRecord>()
            .Where(j => Finished.Contains(j.Status) && j.UpdatedAtUtc < cutoff)
            .ExecuteDeleteAsync(ct);
    }
}
```

Keep finished jobs for longer than the `CatchUpWindow` of your recurring jobs. Their rows show which runs were already
enqueued, so a run whose row is gone can be enqueued again.

## Limits

- Job types and correlation ids can have up to 450 characters.
- Tag filters scan the jobs that match the other filters. Combine them with a date or a correlation id on large tables.
- Workers poll. An idle worker runs one short query per `JobWorkerOptions.IdleDelay` (300 ms by default).
- With `EnableRetryOnFailure`, a job can be reported as already existing although it was just enqueued: the connection
  broke after the insert, and the retry found the row. Entity Framework Core has this limit for all inserts.
- Other databases, such as SQLite and MySQL, throw a `NotSupportedException` when a worker asks for a job.
