using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Serialization;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Requests;
using JobManagement.Domain.Results;

namespace JobManagement.Execution;

/// <summary>
///     Default <see cref="IJobClient" />, a typed front of <see cref="IJobEngine" />.
/// </summary>
internal sealed class JobClient(IJobEngine engine, IJobPayloadSerializer serializer, IClock clock) : IJobClient
{
    /// <inheritdoc />
    public async Task<JobId> EnqueueAsync<TPayload>(
        TPayload payload,
        EnqueueOptions? options = null,
        CancellationToken cancellationToken = default)
        where TPayload : notnull
    {
        options ??= new EnqueueOptions();
        if (options is { Delay: not null, RunAtUtc: not null })
        {
            throw new ArgumentException("Set either Delay or RunAtUtc, not both.", nameof(options));
        }

        var request = new EnqueueJobRequest(TypedPayload.Create(payload, serializer))
        {
            RunAtUtc = options.Delay is { } delay ? clock.UtcNow.Add(delay) : options.RunAtUtc,
            Priority = options.Priority,
            RetryPolicy = options.RetryPolicy,
            AttemptTimeout = options.AttemptTimeout,
            CorrelationId = options.CorrelationId,
            DisplayName = options.DisplayName,
            Tags = options.Tags,
        };

        EnqueueJobResult result = await engine.EnqueueAsync(request, cancellationToken).ConfigureAwait(false);
        return result.JobId;
    }
}