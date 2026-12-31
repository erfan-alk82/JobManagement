using JobManagement.Domain.Models;

namespace JobManagement;

/// <summary>
///     Handles jobs with a payload of type <typeparamref name="TPayload" />. Every attempt gets a new instance from
///     its own dependency injection scope, so scoped services such as a <c>DbContext</c> can be injected.
/// </summary>
/// <typeparam name="TPayload">Payload type.</typeparam>
public interface IJobHandler<in TPayload>
    where TPayload : notnull
{
    /// <summary>
    ///     Executes the job. Returning means success; an exception fails the attempt and follows the retry policy.
    /// </summary>
    /// <param name="payload">Payload the job was enqueued with.</param>
    /// <param name="job">
    ///     The job being executed. A job can run more than once; its id lets the handler detect that.
    /// </param>
    /// <param name="cancellationToken">
    ///     Signalled when the attempt times out, the job is cancelled, or the host shuts down.
    /// </param>
    /// <returns>A <see cref="Task" /> representing the asynchronous operation.</returns>
    Task HandleAsync(TPayload payload, Job job, CancellationToken cancellationToken);
}