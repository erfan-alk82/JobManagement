using JobManagement.Domain.Enums;
using JobManagement.Domain.ValueObjects;

namespace JobManagement.Domain.Models;

/// <summary>
///     Immutable job definition: what to do and how to schedule/retry it.
/// </summary>
public sealed record JobDefinition
{
    /// <summary>
    ///     Initializes a new instance of the <see cref="JobDefinition" /> class.
    /// </summary>
    /// <param name="payload">Job payload.</param>
    /// <exception cref="ArgumentNullException">If <paramref name="payload" /> is null.</exception>
    public JobDefinition(JobPayload payload)
    {
        Payload = payload ?? throw new ArgumentNullException(nameof(payload));
    }

    /// <summary>
    ///     Gets the payload describing the job work.
    /// </summary>
    public JobPayload Payload { get; init; }

    /// <summary>
    ///     Gets or sets the priority used for job ordering.
    /// </summary>
    public JobPriority Priority { get; set; } = JobPriority.Normal;

    /// <summary>
    ///     Gets or sets the retry policy used when a job fails.
    /// </summary>
    public RetryPolicy RetryPolicy { get; set; } = RetryPolicy.Default;

    /// <summary>
    ///     Gets the optional timeout for a single attempt.
    /// </summary>
    public TimeSpan? AttemptTimeout { get; init; }

    /// <summary>
    ///     Gets the optional name (human-friendly).
    /// </summary>
    public string? DisplayName { get; init; }
}