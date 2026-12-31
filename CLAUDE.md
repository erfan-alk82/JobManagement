# JobManagement

Storage-agnostic background job library for .NET 8 to 11, published on NuGet as `JobManagement`. See README.md for what it
does and CONTRIBUTING.md for the workflow.

## Commands

```bash
dotnet build                                            # Debug is strict: analyzers + warnings as errors
dotnet test
dotnet test --filter "FullyQualifiedName~CancellationTests"
dotnet run --project SampleWorker                       # runs until Ctrl+C
dotnet run --project Playground                         # http://localhost:5080
```

## Layout

- `JobManagement/`: the package. Files directly in it are the everyday API (`IJobClient`, `IJobHandler<TPayload>`...)
  - `Domain/`: immutable records. `Job` owns the state machine (`CanTransitionTo`, `TransitionTo`)
  - `Abstractions/`: interfaces users implement (`IJobStore`, `IJobHandler`, `IJobEventSink`...) and small defaults
  - `Execution/JobEngine.cs`: enqueue, dequeue, run, retry, lease renewal
  - `Scheduling/`: recurring jobs
  - `Stores/InMemory/`: reference store. `Hosting/`: background worker. `DependencyInjection/`: registration
- `JobManagement.Tests/`: `Infrastructure/EngineHarness.cs` gives engine tests a controllable clock
- `SampleWorker/`: console sample. `Playground/`: Blazor WebAssembly demo for GitHub Pages

## Rules that are easy to break

- Only the lease holder may save a job's outcome. Go through `MarkRunningAsync`, `CompleteAsync` or `FailAsync`, never
  `UpdateAsync`, once a job is dequeued.
- Outcomes are saved with `CancellationToken.None` on purpose: a shutdown must not lose a finished attempt.
- `DequeueAsync` must also return running jobs with an expired lease. That is the crash recovery.
- The ids of recurring runs (`RecurringJob.GetJobId`) must never change, or an update enqueues runs twice.
- New `IJobStore` members need a default implementation. Keep docs/custom-job-store.md in step with the contract.
- Public API changes need `Compatibility/PublicApi.approved.txt` and CHANGELOG.md updated.
- C# files have no newline at the end (StyleCop SA1518). Nullable reference types are on in `JobManagement/` and off in
  the tests and the playground.
- The library must build for net8.0: guard newer APIs with `#if`. net11.0 is only built when the SDK is 11 or later.
- The library is AOT-compatible. Do not add reflection, and do not suppress trim warnings without a reason.
- `JobManagement/PACKAGE.md` is the nuget.org page (no Mermaid there); `README.md` is the GitHub page. Keep both quick
  starts identical.

## Publishing

A push to `main` that touches the package publishes to nuget.org and cannot be undone. The version comes from
`version.json` plus the commit count; never set it by hand. Do not rename `.github/workflows/publish.yml`, because
nuget.org trusts it by name. Details: docs/publishing.md.
