using JobManagement.Domain.Enums;
using JobManagement.Domain.ValueObjects;

namespace JobManagement;

/// <summary>
///     Optional settings of a recurring job.
/// </summary>
public sealed record RecurringJobOptions
{
    /// <summary>
    ///     Gets or sets the time zone the cron expression is written in. Daylight saving time is taken into account.
    /// </summary>
    public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Utc;

    /// <summary>
    ///     Gets or sets how late a run may still be enqueued when no process was up at its time. Only the latest
    ///     missed run is made up for. Zero skips missed runs.
    /// </summary>
    public TimeSpan CatchUpWindow { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    ///     Gets or sets the priority.
    /// </summary>
    public JobPriority Priority { get; set; } = JobPriority.Normal;

    /// <summary>
    ///     Gets or sets the retry policy.
    /// </summary>
    public RetryPolicy RetryPolicy { get; set; } = RetryPolicy.Default;

    /// <summary>
    ///     Gets or sets how long one attempt may take. Null means no limit.
    /// </summary>
    public TimeSpan? AttemptTimeout { get; set; }
}