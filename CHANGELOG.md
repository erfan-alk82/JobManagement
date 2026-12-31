# Changelog

Notable changes for users of the package. Every published version also has a
[GitHub release](https://github.com/erfan-alk82/JobManagement/releases) with its commits.

## 1.3.0

### Added

- `jobs.EnqueueOnSave(db, payload)` in `JobManagement.EntityFrameworkCore`: enqueues a job in the same transaction as your
  own changes, so either both are stored or neither is. See
  [Jobs in your transaction](docs/entity-framework-core.md#jobs-in-your-transaction).
- `IJobClient.CreateJob` creates a job without storing it, so that other stores can offer the same. It has a default
  implementation that throws a `NotSupportedException`.

## 1.2.0

### Added

- New package `JobManagement.EntityFrameworkCore`: a durable job store for PostgreSQL and SQL Server on Entity Framework
  Core. See [Jobs in your database](docs/entity-framework-core.md).
- `IJobClient.EnqueueAsync(payload)` enqueues an object directly, with an optional delay, priority, retry policy and
  more. The job type is the class name, or the one given by `[JobType]`.
- `AddJobHandler<TPayload, THandler>` and `IJobHandler<TPayload>`: handlers that get a dependency injection scope for
  every attempt, so they can use scoped services such as a `DbContext`.
- `AddRecurringJob` enqueues jobs by cron expression, with time zones. Each run is enqueued once, also with several
  processes.
- `IJobStore.TryCreateAsync`, with a default implementation. **Custom stores must implement it before using recurring
  jobs if their `CreateAsync` does not throw for an id that exists.**

### Changed

- The package depends on [Cronos](https://github.com/HangfireIO/Cronos), which has no dependencies of its own.

## 1.1.0

### Added

- Support for .NET 8, .NET 9 and .NET 11, next to .NET 10. Each one depends on the matching `Microsoft.Extensions`
  packages, starting at the first version.
- Nullable annotations on the whole public API. Projects with nullable enabled may see new compiler warnings where a
  value can be null, for example the result of `IJobStore.GetAsync`.
- Trimming and native AOT support. `JsonJobPayloadSerializer` accepts options with a source-generated context.
- A README made for nuget.org.

## 1.0.0

### Added

- Pause and resume jobs: `IJobEngine.PauseAsync` and `ResumeAsync`.
- `JobWorkerOptions.MaxConcurrency` runs several jobs in parallel.
- `JobHandler<TPayload>` base class and `JsonJobPayloadSerializer`, registered by `AddJobManagement`.
- `IJobStore.MarkRunningAsync`, `PauseAsync` and `ResumeAsync`, with default implementations for existing stores.
- `Job.CanTransitionTo` and `Job.ScheduleAt`.
- Events `job.cancelled`, `job.paused`, `job.resumed`, `job.lease_lost` and `job.lease_renew_failed`.
- `InMemoryJobStore` supports tag filters, status filters on dequeue, and paging with continuation tokens.
- Jobs can be serialized with System.Text.Json and read back, which makes custom stores simpler.

### Fixed

- Jobs stayed `Running` forever when their worker crashed or was shut down. They are now recovered.
- Parallel workers could run the same job twice with the in-memory store.
- Cancelling a finished job overwrote its result. It now returns `false`.
- Cancelling a running job did not stop its handler, and made the worker log an error.
- Each lease renewal added to the remaining time, so long jobs blocked recovery for far too long.
- A handler returning `null` left the job stuck. It is now a failed attempt.
- An attempt that exceeds its timeout is recorded as `Timeout` instead of `UnhandledException`.
- Very long retry delays could overflow.
- `AddJobManagement` replaced a clock registered by the application.

### Changed

- **Breaking:** `IJobEngine` has two new members. This only affects you if you implement it yourself.
- **Breaking:** the package depends on the hosting and logging *abstractions* only. If your project got
  `Microsoft.Extensions.Hosting` through this package, reference it directly.
- **Breaking:** the engine no longer sends a status filter when dequeuing. Custom stores must return queued jobs,
  scheduled jobs that are due, and running jobs whose lease expired; see
  [Writing a job store](docs/custom-job-store.md).
- Invalid engine options, such as a renew interval longer than the lease, are rejected at startup.
- `JobEngineOptions.IdleDelay` never had an effect and is obsolete. Use `JobWorkerOptions.IdleDelay`.

## 0.0.8 and earlier

Preview versions.
