using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.ValueObjects;

namespace JobManagement.Execution;

/// <summary>
///     Creates jobs from enqueue requests.
/// </summary>
internal static class JobFactory
{
    /// <summary>
    ///     Creates a queued job, or a scheduled one if the request has a run time.
    /// </summary>
    /// <returns>The new job, not stored yet.</returns>
    public static Job Create(EnqueueJobRequest request, DateTimeOffset nowUtc)
    {
        var def = new JobDefinition(request.Payload)
        {
            Priority = request.Priority,
            RetryPolicy = request.RetryPolicy ?? RetryPolicy.Default,
            AttemptTimeout = request.AttemptTimeout,
            DisplayName = request.DisplayName,
        };

        Job job = request.RunAtUtc is not null
            ? Job.CreateScheduled(def, request.RunAtUtc.Value, nowUtc)
            : Job.CreateQueued(def, nowUtc);

        Dictionary<string, string> tags = request.Tags is null
            ? []
            : new Dictionary<string, string>(request.Tags);

        return job with
        {
            State = job.State with
            {
                CorrelationId = string.IsNullOrWhiteSpace(request.CorrelationId) ? null : request.CorrelationId,
                Tags = tags,
            },
        };
    }
}