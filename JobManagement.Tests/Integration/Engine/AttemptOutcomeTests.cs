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

public sealed class AttemptOutcomeTests
{
    [Fact]
    public async Task AttemptExceedingItsTimeoutShouldFailWithTimeout()
    {
        var harness = new EngineHarness(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return JobExecutionResult.Success();
        });
        JobId id = await harness.EnqueueAsync(RetryPolicy.NoRetry, TimeSpan.FromMilliseconds(50));

        await harness.Engine.TryProcessOneAsync();

        Job job = await harness.Store.GetAsync(id);
        job.ShouldBeStatus(JobStatus.DeadLettered);
        job.State.LastAttempt.Error.Should().Be("Timeout");
    }

    [Fact]
    public async Task HandlerExceptionShouldBeRecordedOnTheAttempt()
    {
        var harness = new EngineHarness((_, _) => throw new InvalidOperationException("boom"));
        JobId id = await harness.EnqueueAsync(RetryPolicy.NoRetry);

        await harness.Engine.TryProcessOneAsync();

        Job job = await harness.Store.GetAsync(id);
        job.ShouldBeStatus(JobStatus.DeadLettered);
        job.State.LastAttempt.Error.Should().Be("UnhandledException");
        job.State.LastAttempt.ErrorDetails.Should().Contain("boom");
    }

    [Fact]
    public async Task HandlerReturningNullShouldFailTheAttempt()
    {
        var harness = new EngineHarness((_, _) => Task.FromResult<JobExecutionResult>(null));
        JobId id = await harness.EnqueueAsync(RetryPolicy.NoRetry);

        await harness.Engine.TryProcessOneAsync();

        (await harness.Store.GetAsync(id)).ShouldBeStatus(JobStatus.DeadLettered);
    }

    [Fact]
    public async Task RetryWithUnboundedHugeDelayShouldBeScheduledInsteadOfOverflowing()
    {
        var harness = new EngineHarness((_, _) => Task.FromResult(JobExecutionResult.Fail("no")));
        JobId id = await harness.EnqueueAsync(new RetryPolicy(3, TimeSpan.MaxValue, TimeSpan.Zero));

        await harness.Engine.TryProcessOneAsync();

        Job job = await harness.Store.GetAsync(id);
        job.ShouldBeStatus(JobStatus.Scheduled);
        job.State.RunAtUtc.Should().Be(DateTimeOffset.MaxValue);
    }

    [Fact]
    public async Task IncompleteDequeueResultFromACustomStoreShouldCountAsNoJob()
    {
        var harness = new EngineHarness((_, _) => Task.FromResult(JobExecutionResult.Success()));
        harness.Store.DequeueOverride = new DequeueJobResult { Found = true };

        (await harness.Engine.TryProcessOneAsync()).Should().BeFalse();
    }
}