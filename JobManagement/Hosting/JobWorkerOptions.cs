namespace JobManagement.Hosting;

/// <summary>
///     Options for <see cref="JobWorker" />.
/// </summary>
public sealed record JobWorkerOptions
{
    /// <summary>
    ///     Gets or sets the delay when no job is found.
    /// </summary>
    public TimeSpan IdleDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>
    ///     Gets or sets the number of jobs this worker processes in parallel.
    /// </summary>
    public int MaxConcurrency { get; set; } = 1;

    /// <summary>
    ///     Gets or sets the delay after an unexpected error.
    /// </summary>
    public TimeSpan ErrorDelay { get; set; } = TimeSpan.FromSeconds(2);
}