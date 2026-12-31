using JobManagement.Domain.Enums;

namespace JobManagement.Abstractions.Persistence;

/// <summary>
///     Represents a request to dequeue the next available job.
/// </summary>
public sealed record DequeueJobRequest
{
    /// <summary>
    ///     Gets the worker id used for leasing (required).
    /// </summary>
    public string WorkerId { get; init; } = string.Empty;

    /// <summary>
    ///     Gets the duration of the initial lease.
    /// </summary>
    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    ///     Gets the optional filter by statuses. If null, every job that is ready to run
    ///     qualifies; see <see cref="IJobStore.DequeueAsync" />.
    /// </summary>
    public IReadOnlyCollection<JobStatus>? Statuses { get; init; }

    /// <summary>
    ///     Gets the maximum number of jobs to scan internally (store-specific optimization hint).
    /// </summary>
    public int ScanLimit { get; init; } = 100;
}