Durable job store for [JobManagement](https://www.nuget.org/packages/JobManagement) on Entity Framework Core. Keeps
background jobs in your PostgreSQL or SQL Server database, next to your own tables.

[Database guide](https://github.com/erfan-alk82/JobManagement/blob/main/docs/entity-framework-core.md) ·
[JobManagement documentation](https://github.com/erfan-alk82/JobManagement#readme) ·
[Changelog](https://github.com/erfan-alk82/JobManagement/blob/main/CHANGELOG.md)

## Features

- **Survives restarts**: jobs, their attempts and their results are rows in your database.
- **Several workers**: any number of processes share the jobs, and no two of them get the same one.
- **Crash recovery**: the jobs of a worker that died are picked up by the others.
- **Your context**: uses the `DbContext`, connection and migrations your application already has.
- **Fast with a long history**: finished jobs are left out of the index that workers read.

## Quick start

```bash
dotnet new worker -n MyWorker
cd MyWorker
dotnet add package JobManagement.EntityFrameworkCore
dotnet add package Npgsql.EntityFrameworkCore.PostgreSQL --version "10.*"   # the number of your .NET version
docker run --name jobs-db -e POSTGRES_PASSWORD=dev -p 5432:5432 -d postgres:17-alpine   # or use your own server
```

For SQL Server, add `Microsoft.EntityFrameworkCore.SqlServer` instead. Replace `Program.cs` with this, then `dotnet run`:

```csharp
using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Serialization;
using JobManagement.DependencyInjection;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.ValueObjects;
using JobManagement.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseNpgsql("Host=localhost;Database=jobs;Username=postgres;Password=dev"));   // or UseSqlServer(...)

builder.Services
    .AddJobManagement()
    .AddJobManagementLogging()          // log every engine event
    .AddEntityFrameworkCoreJobStore<AppDbContext>()
    .AddJobHandler<SendEmailHandler>()
    .AddJobWorker(o => o.MaxConcurrency = 4);

var host = builder.Build();

using (var scope = host.Services.CreateScope())
{
    // Enough to try it. In an application, use a migration instead.
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
}

var engine = host.Services.GetRequiredService<IJobEngine>();
var serializer = host.Services.GetRequiredService<IJobPayloadSerializer>();

var body = serializer.Serialize(new SendEmail("ada@example.com", "Hello"));
await engine.EnqueueAsync(new EnqueueJobRequest(new JobPayload("SendEmail", body)));

host.Run();

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddJobManagement();
}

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

## Before you go to production

- **Create the table with a migration**: `dotnet ef migrations add AddBackgroundJobs`.
- **Delete old jobs yourself.** Finished jobs stay in the table until you do; the
  [guide](https://github.com/erfan-alk82/JobManagement/blob/main/docs/entity-framework-core.md#deleting-old-jobs) has the code.
- **Keep the clocks of your servers in sync.** Leases are compared with the time of the worker.

Works on .NET 8, 9, 10 and 11 with the Entity Framework Core version of the same number, and on .NET 8 also with version 9.
Questions, bugs and ideas are welcome in the [issue tracker](https://github.com/erfan-alk82/JobManagement/issues). Licensed under Apache-2.0.
