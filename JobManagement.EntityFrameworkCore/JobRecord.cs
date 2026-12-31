using JobManagement.Domain.Enums;
using JobManagement.Domain.Models;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace JobManagement.EntityFrameworkCore;

/// <summary>
///     Database row of a job. <see cref="Document" /> holds the complete job; the other columns are copies of the
///     values the store searches by. Query it for reports or to delete old jobs, but change jobs only through
///     <see cref="Abstractions.Execution.IJobEngine" />.
/// </summary>
[SuppressMessage("Major Code Smell", "S1144", Justification = "Entity Framework Core uses the setters.")]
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
    ///     Gets the number of times the job was changed.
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
        JobState state = job.State;

        // PostgreSQL only accepts UTC, but callers may use any offset.
        return new JobRecord
        {
            Id = job.Id.Value,
            Type = job.Definition.Payload.Type,
            Status = state.Status,
            Priority = job.Definition.Priority,
            CorrelationId = state.CorrelationId,
            Tags = JobTags.Encode(state.Tags),
            CreatedAtUtc = state.CreatedAtUtc.ToUniversalTime(),
            UpdatedAtUtc = state.UpdatedAtUtc.ToUniversalTime(),
            ReadyAtUtc = GetReadyAt(state)?.ToUniversalTime(),
            Document = JsonSerializer.Serialize(job),
        };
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