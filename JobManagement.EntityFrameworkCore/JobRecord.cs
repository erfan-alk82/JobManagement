using JobManagement.Domain.Enums;
using JobManagement.Domain.Models;
using System.Text.Json;

namespace JobManagement.EntityFrameworkCore;

/// <summary>
///     Database row of a job. <see cref="Document" /> holds the complete job; the other columns are copies of the
///     values the store searches by. Query it for reports or to delete old jobs, but change jobs only through
///     <see cref="Abstractions.Execution.IJobEngine" />.
/// </summary>
public sealed class JobRecord
{
    // Entity Framework Core creates rows it has read through this constructor.
    private JobRecord()
    {
    }

    /// <summary>
    ///     Gets the job id.
    /// </summary>
    public Guid Id { get; private set; }

    /// <summary>
    ///     Gets the payload type of the job.
    /// </summary>
    public string Type { get; private set; } = string.Empty;

    /// <summary>
    ///     Gets the current status.
    /// </summary>
    public JobStatus Status { get; private set; }

    /// <summary>
    ///     Gets the priority.
    /// </summary>
    public JobPriority Priority { get; private set; }

    /// <summary>
    ///     Gets the correlation id given by the caller.
    /// </summary>
    public string? CorrelationId { get; private set; }

    /// <summary>
    ///     Gets the tags in the form <c>&amp;name=value&amp;name=value&amp;</c>, percent-encoded like a query string.
    /// </summary>
    public string? Tags { get; private set; }

    /// <summary>
    ///     Gets when the job was created.
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; private set; }

    /// <summary>
    ///     Gets when the job last changed.
    /// </summary>
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    /// <summary>
    ///     Gets the time from which a worker may take the job; null if it is finished or paused.
    /// </summary>
    public DateTimeOffset? ReadyAtUtc { get; private set; }

    /// <summary>
    ///     Gets the complete job as JSON.
    /// </summary>
    public string Document { get; private set; } = string.Empty;

    /// <summary>
    ///     Gets the number of times the row was changed. It guards against overwriting the changes of others.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    ///     Gets the token of the current lease.
    /// </summary>
    public Guid? LeaseToken { get; private set; }

    /// <summary>
    ///     Gets the id of the worker that took the lease.
    /// </summary>
    public string? LeaseOwner { get; private set; }

    /// <summary>
    ///     Gets when the lease ends. After that, another worker may take the job.
    /// </summary>
    public DateTimeOffset? LeaseExpiresAtUtc { get; private set; }

    /// <summary>
    ///     Creates the row for a job, without a lease.
    /// </summary>
    /// <returns>The row.</returns>
    internal static JobRecord FromJob(Job job)
    {
        var record = new JobRecord { Id = job.Id.Value };
        record.Apply(job);
        return record;
    }

    /// <summary>
    ///     Replaces the job, but not its lease.
    /// </summary>
    internal void Apply(Job job)
    {
        JobState state = job.State;

        // PostgreSQL only accepts UTC, but callers may use any offset.
        Type = job.Definition.Payload.Type;
        Status = state.Status;
        Priority = job.Definition.Priority;
        CorrelationId = state.CorrelationId;
        Tags = JobTags.Encode(state.Tags);
        CreatedAtUtc = state.CreatedAtUtc.ToUniversalTime();
        UpdatedAtUtc = state.UpdatedAtUtc.ToUniversalTime();
        ReadyAtUtc = GetReadyAt(state)?.ToUniversalTime();
        Document = JsonSerializer.Serialize(job);
    }

    /// <summary>
    ///     Checks whether the token belongs to the current lease and the lease is still active.
    /// </summary>
    /// <returns>True if the holder of the token may change the job.</returns>
    internal bool IsLeasedWith(Guid token, DateTimeOffset nowUtc)
    {
        return LeaseToken == token && LeaseExpiresAtUtc > nowUtc;
    }

    /// <summary>
    ///     Moves the end of the lease.
    /// </summary>
    internal void ExtendLease(DateTimeOffset expiresAtUtc)
    {
        LeaseExpiresAtUtc = expiresAtUtc;
    }

    /// <summary>
    ///     Removes the lease, so that its holder can no longer change the job.
    /// </summary>
    internal void ReleaseLease()
    {
        LeaseToken = null;
        LeaseOwner = null;
        LeaseExpiresAtUtc = null;
    }

    /// <summary>
    ///     Counts a change. Saving fails if someone else counted one in the meantime.
    /// </summary>
    internal void IncrementVersion()
    {
        Version++;
    }

    /// <summary>
    ///     Reads the job back from <see cref="Document" />.
    /// </summary>
    /// <returns>The job.</returns>
    internal Job ToJob()
    {
        return JsonSerializer.Deserialize<Job>(Document)
               ?? throw new InvalidOperationException($"The stored document of job '{Id}' is empty.");
    }

    private static DateTimeOffset? GetReadyAt(JobState state)
    {
        return state.Status switch
        {
            // Running jobs stay in the queue: once their lease expires they were abandoned and must be recovered.
            JobStatus.Queued or JobStatus.Running or JobStatus.Scheduled => state.RunAtUtc ?? state.CreatedAtUtc,
            JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled or JobStatus.Paused or JobStatus.DeadLettered
                => null,
            _ => null,
        };
    }
}