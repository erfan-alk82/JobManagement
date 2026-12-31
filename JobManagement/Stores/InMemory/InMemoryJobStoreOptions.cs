namespace JobManagement.Stores.InMemory;

/// <summary>
///     Options for <see cref="InMemoryJobStore" />.
/// </summary>
public sealed record InMemoryJobStoreOptions
{
    /// <summary>
    ///     Gets or sets how often expired leases are removed from memory.
    /// </summary>
    public TimeSpan LeaseCleanupInterval { get; set; } = TimeSpan.FromSeconds(30);
}