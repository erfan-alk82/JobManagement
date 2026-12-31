using JobManagement.Domain.Enums;

namespace JobManagement.Domain.Requests;

/// <summary>
///     Represents a storage-agnostic query model for searching jobs.
///     Your persistence implementation can map this to SQL/Mongo/etc.
/// </summary>
public sealed record JobQuery
{
    /// <summary>
    ///     Gets the optional status filter.
    /// </summary>
    public IReadOnlyCollection<JobStatus>? Statuses { get; init; }

    /// <summary>
    ///     Gets the optional payload type filter.
    /// </summary>
    public IReadOnlyCollection<string>? Types { get; init; }

    /// <summary>
    ///     Gets the optional correlation id filter.
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    ///     Gets the optional tag filters (must match all provided key/value pairs).
    /// </summary>
    public IReadOnlyDictionary<string, string>? Tags { get; init; }

    /// <summary>
    ///     Gets the optional created-from filter (UTC).
    /// </summary>
    public DateTimeOffset? CreatedFromUtc { get; init; }

    /// <summary>
    ///     Gets the optional created-to filter (UTC).
    /// </summary>
    public DateTimeOffset? CreatedToUtc { get; init; }

    /// <summary>
    ///     Gets the paging size (default: 50).
    /// </summary>
    public int PageSize { get; init; } = 50;

    /// <summary>
    ///     Gets the paging continuation token (storage-defined).
    /// </summary>
    public string? ContinuationToken { get; init; }
}