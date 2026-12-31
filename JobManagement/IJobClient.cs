using JobManagement.Domain.Identifiers;

namespace JobManagement;

/// <summary>
///     Enqueues jobs by passing the payload object itself. Use
///     <see cref="Abstractions.Execution.IJobEngine" /> to cancel, pause or resume them.
/// </summary>
public interface IJobClient
{
    /// <summary>
    ///     Enqueues a job for the handler of <typeparamref name="TPayload" />. The handler may run in another process.
    /// </summary>
    /// <typeparam name="TPayload">
    ///     Payload type. Its class name is the job type, unless it has a <see cref="JobTypeAttribute" />.
    /// </typeparam>
    /// <param name="payload">Payload passed to the handler.</param>
    /// <param name="options">Optional delay, priority, retry policy and more.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Id of the new job.</returns>
    /// <exception cref="ArgumentException">
    ///     If the payload is an instance of a derived type, or <paramref name="options" /> are inconsistent.
    /// </exception>
    Task<JobId> EnqueueAsync<TPayload>(
        TPayload payload,
        EnqueueOptions? options = null,
        CancellationToken cancellationToken = default)
        where TPayload : notnull;
}