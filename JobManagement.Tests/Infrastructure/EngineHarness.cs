using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Telemetry;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.Results;
using JobManagement.Domain.ValueObjects;
using JobManagement.Execution;
using System.Collections.Concurrent;

namespace JobManagement.Tests.Infrastructure;

/// <summary>
///     Wires an engine to a deterministic clock, an in-memory store and a recording event sink.
/// </summary>
internal sealed class EngineHarness
{
    public const string JobType = "Test";

    public EngineHarness(
        Func<Job, CancellationToken, Task<JobExecutionResult>> handle,
        TimeSpan? leaseDuration = null,
        TimeSpan? renewInterval = null)
    {
        Store = new TestJobStore(Clock);
        Options = new JobEngineOptions
        {
            WorkerId = "test-worker",
            DefaultLeaseDuration = leaseDuration ?? TimeSpan.FromSeconds(30),
            LeaseRenewInterval = renewInterval ?? TimeSpan.Zero,
        };
        Engine = CreateEngine(handle);
    }

    public TestClock Clock { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    public TestJobStore Store { get; }

    public RecordingEventSink Events { get; } = new();

    public JobEngineOptions Options { get; }

    public JobEngine Engine { get; }

    public JobEngine CreateEngine(Func<Job, CancellationToken, Task<JobExecutionResult>> handle)
    {
        var registry = new InMemoryJobHandlerRegistry([new DelegateHandler(JobType, handle)]);
        return new JobEngine(Store, registry, Clock, Events, Options);
    }

    public async Task<JobId> EnqueueAsync(RetryPolicy retryPolicy = null, TimeSpan? attemptTimeout = null)
    {
        EnqueueJobResult result = await Engine.EnqueueAsync(
            new EnqueueJobRequest(new JobPayload(JobType, "{}"))
            {
                RetryPolicy = retryPolicy ?? RetryPolicy.Default,
                AttemptTimeout = attemptTimeout,
            });
        return result.JobId;
    }
}

internal sealed class DelegateHandler(
    string type,
    Func<Job, CancellationToken, Task<JobExecutionResult>> handle) : IJobHandler
{
    public string Type => type;

    public Task<JobExecutionResult> HandleAsync(Job job, CancellationToken cancellationToken = default)
    {
        return handle(job, cancellationToken);
    }
}

internal sealed class RecordingEventSink : IJobEventSink
{
    private readonly ConcurrentQueue<string> _names = new();

    public Action<JobId, string> OnEmit { get; set; }

    public IReadOnlyCollection<string> Names => _names.ToArray();

    public void Emit(JobId jobId, string eventName, DateTimeOffset utcTimestamp, string details = null)
    {
        _names.Enqueue(eventName);
        OnEmit?.Invoke(jobId, eventName);
    }
}