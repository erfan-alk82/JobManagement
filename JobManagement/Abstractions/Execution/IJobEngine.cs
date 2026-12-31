using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Requests;
using JobManagement.Domain.Results;

namespace JobManagement.Abstractions.Execution;

/// <summary>
///     High-level API for job operations (enqueue and execution orchestration).
///     Concrete implementation will use <see cref="Persistence.IJobStore" /> and handler registry.
/// </summary>
public interface IJobEngine
{
    /// <summary>
    ///     Enqueues a job (immediate or scheduled).
    /// </summary>
    /// <returns>A <see cref="Task" /> representing the asynchronous operation.</returns>
    Task<EnqueueJobResult> EnqueueAsync(EnqueueJobRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Attempts to process a single job if available.
    ///     Returns true if a job was found (and processed), otherwise false.
    /// </summary>
    /// <returns>A <see cref="Task" /> representing the asynchronous operation.</returns>
    Task<bool> TryProcessOneAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Cancels a job that has not finished yet. If it is running in this process, its handler's
    ///     cancellation token is signalled immediately; elsewhere, at that worker's next lease renewal.
    /// </summary>
    /// <param name="jobId">Job id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the job was cancelled; false if it does not exist or already finished.</returns>
    Task<bool> CancelAsync(JobId jobId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Pauses a queued or scheduled job so that no worker picks it up until it is resumed.
    /// </summary>
    /// <param name="jobId">Job id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the job was paused; false if it does not exist, is running, or already finished.</returns>
    /// <exception cref="NotSupportedException">If the store does not support pausing.</exception>
    Task<bool> PauseAsync(JobId jobId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Resumes a paused job. A job whose scheduled time is still ahead goes back to waiting for it.
    /// </summary>
    /// <param name="jobId">Job id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the job was resumed; false if it does not exist or is not paused.</returns>
    /// <exception cref="NotSupportedException">If the store does not support pausing.</exception>
    Task<bool> ResumeAsync(JobId jobId, CancellationToken cancellationToken = default);
}