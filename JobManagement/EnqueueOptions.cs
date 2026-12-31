using JobManagement.Domain.Enums;
using JobManagement.Domain.ValueObjects;

namespace JobManagement;

/// <summary>
///     Optional settings for <see cref="IJobClient.EnqueueAsync{TPayload}" />.
/// </summary>
public sealed record EnqueueOptions
{
    /// <summary>
    ///     Gets how long to wait before the job may run. Cannot be combined with <see cref="RunAtUtc" />.
    /// </summary>
    public TimeSpan? Delay { get; init; }

    /// <summary>
    ///     Gets the time from which the job may run. Null means as soon as possible.
    /// </summary>
    public DateTimeOffset? RunAtUtc { get; init; }

    /// <summary>
    ///     Gets the priority.
    /// </summary>
    public JobPriority Priority { get; init; } = JobPriority.Normal;

    /// <summary>
    ///     Gets the retry policy.
    /// </summary>
    public RetryPolicy RetryPolicy { get; init; } = RetryPolicy.Default;

    /// <summary>
    ///     Gets how long one attempt may take. Null means no limit.
    /// </summary>
    public TimeSpan? AttemptTimeout { get; init; }

    /// <summary>
    ///     Gets the correlation id, for example of the request that caused the job.
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    ///     Gets the name shown to people.
    /// </summary>
    public string? DisplayName { get; init; }

    /// <summary>
    ///     Gets the tags to search jobs by.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Tags { get; init; }
}