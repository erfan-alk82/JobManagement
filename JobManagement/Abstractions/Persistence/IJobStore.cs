using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.Results;

namespace JobManagement.Abstractions.Persistence;

/// <summary>
///     Persistence contract for JobManagement.
///     The package <c>JobManagement.EntityFrameworkCore</c> implements it for PostgreSQL and SQL Server.
///     Implement it in your application to use anything else, such as MongoDB or Redis.
/// </summary>
public interface IJobStore
{
    /// <summary>
    ///     Inserts a new job.
    /// </summary>
    /// <returns>
    ///     A <see cref="Task" /> representing the asynchronous operation.
    /// </returns>
    Task CreateAsync(Job job, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Inserts a new job unless one with the same id exists, atomically. Recurring jobs depend on it: every
    ///     process tries to create the same job, and only one may succeed. The default implementation is correct
    ///     for stores whose <see cref="CreateAsync" /> throws when the id exists; other stores must implement it.
    /// </summary>
    /// <param name="job">Job to insert.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the job was inserted; false if a job with this id exists, which stays unchanged.</returns>
    async Task<bool> TryCreateAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (await GetAsync(job.Id, cancellationToken).ConfigureAwait(false) is not null)
        {
            return false;
        }

        try
        {
            await CreateAsync(job, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Either another process was faster, or the store has a real problem.
            if (await GetAsync(job.Id, cancellationToken).ConfigureAwait(false) is null)
            {
                throw;
            }

            return false;
        }
    }

    /// <summary>
    ///     Gets a job by id.
    /// </summary>
    /// <returns>A <see cref="Task" /> representing the asynchronous operation.</returns>
    Task<Job?> GetAsync(JobId jobId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Updates an existing job (full replace or upsert is store-defined, but must be consistent).
    /// </summary>
    /// <returns>A <see cref="Task" /> representing the asynchronous operation.</returns>
    Task UpdateAsync(Job job, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Searches jobs using a storage-agnostic query model.
    /// </summary>
    /// <returns>A <see cref="Task" /> representing the asynchronous operation.</returns>
    Task<PagedResult<Job>> QueryAsync(JobQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Attempts to dequeue the next available job and returns a lease if successful.
    ///     The store must ensure only one worker can receive the same job at a time.
    ///     Ready to run are queued jobs, scheduled jobs whose time has come, and running jobs whose lease
    ///     expired. The last group was abandoned by a crashed worker and must be returned as it is
    ///     (status Running), so the engine can record the lost attempt.
    /// </summary>
    /// <returns>A <see cref="Task" /> representing the asynchronous operation.</returns>
    Task<DequeueJobResult> DequeueAsync(DequeueJobRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Renews an existing lease to prevent it from expiring during long processing.
    /// </summary>
    /// <param name="jobId">Job id.</param>
    /// <param name="leaseToken">Opaque lease token.</param>
    /// <param name="additionalTime">New lease duration, counted from now.</param>
    /// <returns>True if renewed; false if lease is invalid/expired.</returns>
    Task<bool> RenewLeaseAsync(
        JobId jobId,
        string leaseToken,
        TimeSpan additionalTime,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Saves the started attempt of a leased job. Should validate the lease token, so that a job cancelled
    ///     right after it was dequeued does not start. The default implementation calls
    ///     <see cref="UpdateAsync" /> without validating the lease.
    /// </summary>
    /// <param name="jobId">Job id.</param>
    /// <param name="leaseToken">Opaque lease token.</param>
    /// <param name="jobSnapshot">Job in status Running.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if saved; false if the lease is invalid/expired.</returns>
    async Task<bool> MarkRunningAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default)
    {
        await UpdateAsync(jobSnapshot, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    ///     Completes a job after successful execution. Must validate the lease token.
    /// </summary>
    /// <returns>A <see cref="Task" /> representing the asynchronous operation.</returns>
    Task<bool> CompleteAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Saves the outcome of a failed attempt. The snapshot already holds the next status (queued, scheduled
    ///     for a retry, or dead-lettered). Must validate the lease token.
    /// </summary>
    /// <returns>A <see cref="Task" /> representing the asynchronous operation.</returns>
    Task<bool> FailAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Cancels a job and revokes its lease. Jobs that already finished must stay unchanged.
    /// </summary>
    /// <param name="jobId">Job id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the job was cancelled; false if it does not exist or already finished.</returns>
    Task<bool> CancelAsync(JobId jobId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Pauses a queued or scheduled job. Optional: the default implementation is not supported.
    /// </summary>
    /// <param name="jobId">Job id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the job was paused.</returns>
    /// <exception cref="NotSupportedException">If the store does not support pausing.</exception>
    Task<bool> PauseAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException($"{GetType().Name} does not support pausing jobs.");
    }

    /// <summary>
    ///     Resumes a paused job: back to scheduled if its run time is still ahead, otherwise to queued.
    ///     Optional: the default implementation is not supported.
    /// </summary>
    /// <param name="jobId">Job id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the job was resumed.</returns>
    /// <exception cref="NotSupportedException">If the store does not support pausing.</exception>
    Task<bool> ResumeAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException($"{GetType().Name} does not support resuming jobs.");
    }
}