using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Serialization;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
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
        EnqueueJobResult result = await engine
            .EnqueueAsync(CreateRequest(payload, options), cancellationToken)
            .ConfigureAwait(false);
        return result.JobId;
    }

    /// <inheritdoc />
    public Job CreateJob<TPayload>(TPayload payload, EnqueueOptions? options = null)
        where TPayload : notnull
    {
        return JobFactory.Create(CreateRequest(payload, options), clock.UtcNow);
    }

    private EnqueueJobRequest CreateRequest<TPayload>(TPayload payload, EnqueueOptions? options)
        where TPayload : notnull
    {
        options ??= new EnqueueOptions();
        if (options is { Delay: not null, RunAtUtc: not null })
        {
            throw new ArgumentException("Set either Delay or RunAtUtc, not both.", nameof(options));
        }

        return new EnqueueJobRequest(TypedPayload.Create(payload, serializer))
        {
            RunAtUtc = options.Delay is { } delay ? clock.UtcNow.Add(delay) : options.RunAtUtc,
            Priority = options.Priority,
            RetryPolicy = options.RetryPolicy,
            AttemptTimeout = options.AttemptTimeout,
            CorrelationId = options.CorrelationId,
            DisplayName = options.DisplayName,
            Tags = options.Tags,
        };
    }
}