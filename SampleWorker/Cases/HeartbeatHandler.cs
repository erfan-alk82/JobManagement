using JobManagement;
using JobManagement.Domain.Models;
using Microsoft.Extensions.Logging;

namespace SampleWorker.Cases;

public sealed record Heartbeat(string Source);

public sealed class HeartbeatHandler(ILogger<HeartbeatHandler> logger) : IJobHandler<Heartbeat>
{
    public Task HandleAsync(Heartbeat payload, Job job, CancellationToken cancellationToken)
    {
        logger.LogInformation("Heartbeat from {Source}. job={JobId}", payload.Source, job.Id);
        return Task.CompletedTask;
    }
}