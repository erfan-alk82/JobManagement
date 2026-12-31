using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Serialization;
using JobManagement.Domain.Models;
using Microsoft.Extensions.DependencyInjection;

namespace JobManagement.Execution;

/// <summary>
///     Marks handlers that were registered for a payload type.
/// </summary>
internal interface ITypedJobHandler : IJobHandler;

/// <summary>
///     Runs an <see cref="IJobHandler{TPayload}" /> in a new dependency injection scope for every attempt.
/// </summary>
internal sealed class ScopedJobHandler<TPayload, THandler>(
    IServiceScopeFactory scopes,
    IJobPayloadSerializer serializer) : ITypedJobHandler
    where TPayload : notnull
    where THandler : class, IJobHandler<TPayload>
{
    /// <inheritdoc />
    public string Type { get; } = TypedPayload.GetJobType<TPayload>();

    /// <inheritdoc />
    public async Task<JobExecutionResult> HandleAsync(Job job, CancellationToken cancellationToken = default)
    {
        TPayload? payload = serializer.Deserialize<TPayload>(job.Definition.Payload.Body);
        if (payload is null)
        {
            return JobExecutionResult.Fail("EmptyPayload", $"The payload of type '{Type}' was read as null.");
        }

        AsyncServiceScope scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            THandler handler = scope.ServiceProvider.GetRequiredService<THandler>();
            await handler.HandleAsync(payload, job, cancellationToken).ConfigureAwait(false);
        }

        return JobExecutionResult.Success();
    }
}