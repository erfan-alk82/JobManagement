using AwesomeAssertions;
using JobManagement.Abstractions.Handlers;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.ValueObjects;
using JobManagement.Tests.Infrastructure;
using Xunit;

namespace JobManagement.Tests.Integration.Engine;

public sealed class PauseAndResumeTests
{
    private readonly EngineHarness _harness = new((_, _) => Task.FromResult(JobExecutionResult.Success()));

    [Fact]
    public async Task PausedJobShouldOnlyRunAfterItIsResumed()
    {
        JobId id = await _harness.EnqueueAsync();

        (await _harness.Engine.PauseAsync(id)).Should().BeTrue();
        (await _harness.Engine.TryProcessOneAsync()).Should().BeFalse();

        (await _harness.Engine.ResumeAsync(id)).Should().BeTrue();
        (await _harness.Engine.TryProcessOneAsync()).Should().BeTrue();

        (await _harness.Store.GetAsync(id)).ShouldBeStatus(JobStatus.Succeeded);
        _harness.Events.Names.Should().Contain(["job.paused", "job.resumed"]);
    }

    [Fact]
    public async Task ResumedScheduledJobShouldKeepItsFutureRunTime()
    {
        DateTimeOffset runAt = _harness.Clock.UtcNow.AddHours(1);
        JobId id = (await _harness.Engine.EnqueueAsync(
            new EnqueueJobRequest(new JobPayload(EngineHarness.JobType, "{}"))
            {
                RunAtUtc = runAt,
            })).JobId;

        await _harness.Engine.PauseAsync(id);
        await _harness.Engine.ResumeAsync(id);

        Job job = await _harness.Store.GetAsync(id);
        job.ShouldBeStatus(JobStatus.Scheduled);
        job.State.RunAtUtc.Should().Be(runAt);
    }

    [Fact]
    public async Task PauseAndResumeShouldRejectJobsInOtherStates()
    {
        JobId id = await _harness.EnqueueAsync();
        (await _harness.Engine.ResumeAsync(id)).Should().BeFalse("it is not paused");

        await _harness.Engine.TryProcessOneAsync();
        (await _harness.Engine.PauseAsync(id)).Should().BeFalse("it already finished");
        (await _harness.Engine.ResumeAsync(id)).Should().BeFalse("it already finished");
    }
}