using AwesomeAssertions;
using JobManagement.Abstractions.Handlers;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.ValueObjects;
using JobManagement.Tests.Infrastructure;
using Xunit;

namespace JobManagement.Tests.Integration.Engine;

public sealed class CancellationTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task CancelledQueuedJobShouldNeverRun()
    {
        var harness = new EngineHarness((_, _) => Task.FromResult(JobExecutionResult.Success()));
        JobId id = await harness.EnqueueAsync();

        (await harness.Engine.CancelAsync(id)).Should().BeTrue();

        (await harness.Engine.TryProcessOneAsync()).Should().BeFalse();
        (await harness.Store.GetAsync(id)).ShouldBeStatus(JobStatus.Cancelled);
        harness.Events.Names.Should().Contain("job.cancelled");
    }

    [Fact]
    public async Task CancellingFinishedJobShouldBeRejected()
    {
        var harness = new EngineHarness((_, _) => Task.FromResult(JobExecutionResult.Success()));
        JobId id = await harness.EnqueueAsync();
        await harness.Engine.TryProcessOneAsync();

        (await harness.Engine.CancelAsync(id)).Should().BeFalse();

        (await harness.Store.GetAsync(id)).ShouldBeStatus(JobStatus.Succeeded);
    }

    [Fact]
    public async Task CancellingUnknownJobShouldReturnFalse()
    {
        var harness = new EngineHarness((_, _) => Task.FromResult(JobExecutionResult.Success()));

        (await harness.Engine.CancelAsync(JobId.New())).Should().BeFalse();
    }

    [Fact]
    public async Task CancellingRunningJobShouldStopItsHandler()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new EngineHarness(BlockUntilCancelled(started));
        JobId id = await harness.EnqueueAsync();
        Task<bool> processing = harness.Engine.TryProcessOneAsync();
        await started.Task.WaitAsync(TestTimeout);

        (await harness.Engine.CancelAsync(id)).Should().BeTrue();

        (await processing.WaitAsync(TestTimeout)).Should().BeTrue();
        (await harness.Store.GetAsync(id)).ShouldBeStatus(JobStatus.Cancelled);
    }

    [Fact]
    public async Task JobCancelledWhileItsAttemptStartsShouldNotRunTheHandler()
    {
        int calls = 0;
        var harness = new EngineHarness((_, _) =>
        {
            calls++;
            return Task.FromResult(JobExecutionResult.Success());
        });
        JobId id = await harness.EnqueueAsync();
        Task<bool> cancelling = null;
        harness.Events.OnEmit = (jobId, name) =>
        {
            if (name == "job.running")
            {
                cancelling = harness.Engine.CancelAsync(jobId);
            }
        };

        await harness.Engine.TryProcessOneAsync();

        (await cancelling).Should().BeTrue();
        calls.Should().Be(0);
        (await harness.Store.GetAsync(id)).ShouldBeStatus(JobStatus.Cancelled);
    }

    [Fact]
    public async Task JobCancelledByAnotherNodeShouldStopAtNextLeaseRenewal()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new EngineHarness(
            BlockUntilCancelled(started),
            renewInterval: TimeSpan.FromMilliseconds(50));
        JobId id = await harness.EnqueueAsync();
        Task<bool> processing = harness.Engine.TryProcessOneAsync();
        await started.Task.WaitAsync(TestTimeout);

        // Bypass the running engine, as a different process sharing the store would.
        await harness.Store.CancelAsync(id);

        await processing.WaitAsync(TestTimeout);
        (await harness.Store.GetAsync(id)).ShouldBeStatus(JobStatus.Cancelled);
    }

    [Fact]
    public async Task ShutdownDuringAttemptShouldRequeueTheJob()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new EngineHarness(BlockUntilCancelled(started));
        JobId id = await harness.EnqueueAsync(new RetryPolicy(3, TimeSpan.Zero, TimeSpan.Zero, false));
        using var shutdown = new CancellationTokenSource();
        Task<bool> processing = harness.Engine.TryProcessOneAsync(shutdown.Token);
        await started.Task.WaitAsync(TestTimeout);

        await shutdown.CancelAsync();
        await processing.WaitAsync(TestTimeout);

        Job job = await harness.Store.GetAsync(id);
        job.ShouldBeStatus(JobStatus.Queued);
        job.State.LastAttempt.Error.Should().Be("Cancelled");
    }

    private static Func<Job, CancellationToken, Task<JobExecutionResult>> BlockUntilCancelled(
        TaskCompletionSource started)
    {
        return async (_, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return JobExecutionResult.Success();
        };
    }
}