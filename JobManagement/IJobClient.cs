using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;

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

    /// <summary>
    ///     Creates the job that <see cref="EnqueueAsync{TPayload}" /> would enqueue, but does not store it. Job stores
    ///     use this to save a job together with other data.
    /// </summary>
    /// <typeparam name="TPayload">Payload type, as for <see cref="EnqueueAsync{TPayload}" />.</typeparam>
    /// <param name="payload">Payload passed to the handler.</param>
    /// <param name="options">Optional delay, priority, retry policy and more.</param>
    /// <returns>The new job, which is not enqueued.</returns>
    /// <exception cref="ArgumentException">
    ///     If the payload is an instance of a derived type, or <paramref name="options" /> are inconsistent.
    /// </exception>
    /// <exception cref="NotSupportedException">If this client was written for an older version.</exception>
    Job CreateJob<TPayload>(TPayload payload, EnqueueOptions? options = null)
        where TPayload : notnull
    {
        throw new NotSupportedException($"{GetType().Name} does not implement {nameof(CreateJob)}.");
    }
}