using JobManagement.Abstractions.Handlers;
using JobManagement.Domain.Models;

namespace Playground;

/// <summary>
///     Handlers that act out the typical fates of a job.
/// </summary>
internal static class DemoHandlers
{
    public const string Succeeds = "SendEmail";
    public const string Recovers = "CallFlakyApi";
    public const string Fails = "ImportBrokenFile";
    public const string TakesLong = "RebuildIndex";

    private const int FailuresBeforeRecovery = 2;

    public static IReadOnlyList<IJobHandler> All { get; } =
    [
        new DemoHandler(Succeeds, TimeSpan.FromSeconds(1), _ => JobExecutionResult.Success()),
        new DemoHandler(
            Recovers,
            TimeSpan.FromSeconds(1),
            job => job.State.AttemptCount > FailuresBeforeRecovery
                ? JobExecutionResult.Success()
                : JobExecutionResult.Fail("503 Service Unavailable")),
        new DemoHandler(
            Fails,
            TimeSpan.FromSeconds(1),
            _ => throw new FormatException("Unexpected end of file.")),
        new DemoHandler(TakesLong, TimeSpan.FromSeconds(12), _ => JobExecutionResult.Success()),
    ];

    private sealed class DemoHandler(
        string type,
        TimeSpan duration,
        Func<Job, JobExecutionResult> finish) : IJobHandler
    {
        public string Type => type;

        public async Task<JobExecutionResult> HandleAsync(Job job, CancellationToken cancellationToken = default)
        {
            await Task.Delay(duration, cancellationToken);
            return finish(job);
        }
    }
}