namespace JobManagement.Abstractions.Execution;

/// <summary>
///     Engine runtime options.
/// </summary>
public sealed record JobEngineOptions
{
    /// <summary>
    ///     Gets or sets the worker id used for leasing and tracing.
    /// </summary>
    public string WorkerId { get; set; } = Environment.MachineName;

    /// <summary>
    ///     Gets or sets the default lease duration for dequeued jobs.
    /// </summary>
    public TimeSpan DefaultLeaseDuration { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    ///     Gets or sets how often the engine renews the lease of a running job. Must be shorter than
    ///     <see cref="DefaultLeaseDuration" />; zero or less disables renewal.
    /// </summary>
    public TimeSpan LeaseRenewInterval { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    ///     Gets or sets the idle delay. Not used by the engine; see <see cref="Hosting.JobWorkerOptions.IdleDelay" />.
    /// </summary>
    [Obsolete("The engine never polls. Use JobWorkerOptions.IdleDelay instead.")]
    public TimeSpan IdleDelay { get; set; } = TimeSpan.FromSeconds(1);
}