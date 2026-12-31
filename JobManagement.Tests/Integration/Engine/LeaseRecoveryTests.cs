using AwesomeAssertions;
using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Persistence;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.ValueObjects;
using JobManagement.Tests.Infrastructure;
using Xunit;

namespace JobManagement.Tests.Integration.Engine;

public sealed class LeaseRecoveryTests
{
    private static readonly RetryPolicy ImmediateRetry = new(3, TimeSpan.Zero, TimeSpan.Zero, false);

    [Fact]
    public async Task JobAbandonedByCrashedWorkerShouldRunAgainAfterLeaseExpires()
    {
        var harness = new EngineHarness((_, _) => Task.FromResult(JobExecutionResult.Success()));
        JobId id = await harness.EnqueueAsync(ImmediateRetry);
        await SimulateCrashDuringAttemptAsync(harness, id);

        (await harness.Engine.TryProcessOneAsync()).Should().BeFalse("the crashed worker still holds the lease");

        harness.Clock.Advance(TimeSpan.FromMinutes(1));
        (await harness.Engine.TryProcessOneAsync()).Should().BeTrue("the lost attempt is recorded");
        harness.Events.Names.Should().Contain("job.failed_attempt");
        (await harness.Engine.TryProcessOneAsync()).Should().BeTrue("the job is retried");

        Job job = await harness.Store.GetAsync(id);
        job.ShouldBeStatus(JobStatus.Succeeded);
        job.State.Attempts.Should().HaveCount(2);
        job.State.Attempts[0].Error.Should().Be("LeaseExpired");
        job.State.Attempts[0].FinishedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task AbandonedJobShouldWaitForItsRetryDelay()
    {
        var harness = new EngineHarness((_, _) => Task.FromResult(JobExecutionResult.Success()));
        JobId id = await harness.EnqueueAsync(new RetryPolicy(3, TimeSpan.FromHours(1), TimeSpan.FromHours(1)));
        await SimulateCrashDuringAttemptAsync(harness, id);
        harness.Clock.Advance(TimeSpan.FromMinutes(1));

        await harness.Engine.TryProcessOneAsync();

        Job job = await harness.Store.GetAsync(id);
        job.ShouldBeStatus(JobStatus.Scheduled);
        job.State.RunAtUtc.Should().Be(harness.Clock.UtcNow.AddHours(1));
    }

    [Fact]
    public async Task AbandonedJobWithNoAttemptsLeftShouldBeDeadLetteredWithoutRunning()
    {
        int calls = 0;
        var harness = new EngineHarness((_, _) =>
        {
            calls++;
            return Task.FromResult(JobExecutionResult.Success());
        });
        JobId id = await harness.EnqueueAsync(RetryPolicy.NoRetry);
        await SimulateCrashDuringAttemptAsync(harness, id);
        harness.Clock.Advance(TimeSpan.FromMinutes(1));

        await harness.Engine.TryProcessOneAsync();

        Job job = await harness.Store.GetAsync(id);
        job.ShouldBeStatus(JobStatus.DeadLettered);
        job.State.AttemptCount.Should().Be(1);
        calls.Should().Be(0);
    }

    [Fact]
    public async Task LongRunningJobShouldKeepItsLeaseWhileItRuns()
    {
        // Runs until it sees a renewal instead of for a fixed time, which is too short on a busy machine.
        EngineHarness harness = null;
        harness = new EngineHarness(
            async (_, ct) =>
            {
                while (!harness.Events.Names.Contains("job.lease_renewed"))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(10), ct);
                }

                return JobExecutionResult.Success();
            },
            renewInterval: TimeSpan.FromMilliseconds(20));
        JobId id = await harness.EnqueueAsync(attemptTimeout: TimeSpan.FromSeconds(30));

        await harness.Engine.TryProcessOneAsync();

        (await harness.Store.GetAsync(id)).ShouldBeStatus(JobStatus.Succeeded);
        harness.Events.Names.Should().Contain("job.lease_renewed");
    }

    [Fact]
    public async Task ParallelEnginesShouldRunEveryJobExactlyOnce()
    {
        const int jobCount = 2000;
        int calls = 0;
        var harness = new EngineHarness((_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(JobExecutionResult.Success());
        });
        for (int i = 0; i < jobCount; i++)
        {
            await harness.EnqueueAsync();
        }

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            while (await harness.Engine.TryProcessOneAsync())
            {
                // drain the queue
            }
        })));

        calls.Should().Be(jobCount);
        (await harness.Store.CountByStatusAsync(JobStatus.Queued)).Should().Be(0);
    }

    private static async Task SimulateCrashDuringAttemptAsync(EngineHarness harness, JobId id)
    {
        DateTimeOffset now = harness.Clock.UtcNow;
        DequeueJobResult dequeued = await harness.Store.DequeueAsync(
            new DequeueJobRequest
            {
                WorkerId = "crashed-worker",
                LeaseDuration = TimeSpan.FromSeconds(30),
            });
        dequeued.Job.Id.Should().Be(id);

        Job running = dequeued.Job.TransitionTo(JobStatus.Running, now);
        await harness.Store.UpdateAsync(
            running with
            {
                State = running.State with
                {
                    Attempts = [JobAttempt.Start(1, now)],
                },
            });
    }
}