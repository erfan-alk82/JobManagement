using JobManagement.Abstractions.Serialization;
using JobManagement.Domain.Models;

namespace JobManagement.Abstractions.Handlers;

/// <summary>
///     Base class for handlers that receive their payload body already deserialized.
/// </summary>
/// <typeparam name="TPayload">Type the payload body is deserialized to.</typeparam>
/// <param name="serializer">Serializer used to read the payload body.</param>
public abstract class JobHandler<TPayload>(IJobPayloadSerializer serializer) : IJobHandler
{
    private readonly IJobPayloadSerializer _serializer =
        serializer ?? throw new ArgumentNullException(nameof(serializer));

    /// <inheritdoc />
    public abstract string Type { get; }

    /// <inheritdoc />
    public Task<JobExecutionResult> HandleAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        TPayload? payload = _serializer.Deserialize<TPayload>(job.Definition.Payload.Body);
        return HandleAsync(payload!, job, cancellationToken);
    }

    /// <summary>
    ///     Executes the job.
    /// </summary>
    /// <param name="payload">Deserialized payload body; null if the serializer returns null, for example for a <c>null</c> body.</param>
    /// <param name="job">Job snapshot to execute.</param>
    /// <param name="cancellationToken">
    ///     Signalled when the attempt times out, the job is cancelled, or the host shuts down.
    /// </param>
    /// <returns>The outcome of the attempt.</returns>
    protected abstract Task<JobExecutionResult> HandleAsync(
        TPayload payload,
        Job job,
        CancellationToken cancellationToken);
}