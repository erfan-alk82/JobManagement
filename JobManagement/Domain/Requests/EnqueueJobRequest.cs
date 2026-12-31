using JobManagement.Domain.Enums;
using JobManagement.Domain.ValueObjects;

namespace JobManagement.Domain.Requests;

/// <summary>
///     Request model used by the public API to enqueue a job.
/// </summary>
public sealed record EnqueueJobRequest
{
    /// <summary>
    ///     Initializes a new instance of the <see cref="EnqueueJobRequest" /> class.
    /// </summary>
    /// <param name="payload">Job payload.</param>
    /// <exception cref="ArgumentNullException">If <paramref name="payload" /> is null.</exception>
    public EnqueueJobRequest(JobPayload payload)
    {
        Payload = payload ?? throw new ArgumentNullException(nameof(payload));
    }

    /// <summary>
    ///     Gets the job payload.
    /// </summary>
    public JobPayload Payload { get; init; }

    /// <summary>
    ///     Gets the optional priority (default: Normal).
    /// </summary>
    public JobPriority Priority { get; init; } = JobPriority.Normal;

    /// <summary>
    ///     Gets the optional retry policy (default: <see cref="RetryPolicy.Default" />).
    /// </summary>
    public RetryPolicy? RetryPolicy { get; init; } = RetryPolicy.Default;

    /// <summary>
    ///     Gets the optional job run time in UTC (null means now/queued).
    /// </summary>
    public DateTimeOffset? RunAtUtc { get; init; }

    /// <summary>
    ///     Gets the optional attempt timeout.
    /// </summary>
    public TimeSpan? AttemptTimeout { get; init; }

    /// <summary>
    ///     Gets the optional correlation id for tracing.
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    ///     Gets the optional tags for indexing/searching in the host application.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Tags { get; init; }

    /// <summary>
    ///     Gets the optional human-friendly name.
    /// </summary>
    public string? DisplayName { get; init; }
}