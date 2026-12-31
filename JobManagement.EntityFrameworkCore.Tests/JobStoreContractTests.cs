using AwesomeAssertions;
using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Persistence;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.Results;
using JobManagement.Domain.ValueObjects;
using JobManagement.Stores.InMemory;
using JobManagement.Tests.Infrastructure;
using Xunit;

namespace JobManagement.EntityFrameworkCore.Tests;

/// <summary>
///     What the engine relies on, see docs/custom-job-store.md. Every store has to pass these tests.
/// </summary>
public abstract class JobStoreContractTests : IAsyncLifetime
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(30);

    private IJobStore _store;

    protected TestClock Clock { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    public virtual Task InitializeAsync()
    {
        _store = CreateStore(Clock);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    [Fact]
    public async Task GetShouldReturnTheWholeJob()
    {
        var headers = new Dictionary<string, string> { ["trace"] = "1" };
        var definition = new JobDefinition(new JobPayload("X", "{\"text\":\"\\u0000 Grüße 🚀\"}", "application/json", headers))
        {
            Priority = JobPriority.Critical,
            RetryPolicy = new RetryPolicy(7, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1)),
            AttemptTimeout = TimeSpan.FromSeconds(9),
            DisplayName = "name",
        };
        var job = Job.CreateScheduled(definition, Clock.UtcNow.AddHours(1).AddTicks(7), Clock.UtcNow);
        job = job with
        {
            State = job.State with
            {
                Attempts = [JobAttempt.Start(1, Clock.UtcNow).Fail(Clock.UtcNow, "error\0", "details")],
                CorrelationId = "corr",
                Tags = new Dictionary<string, string> { ["tenant"] = "a" },
            },
        };

        await _store.CreateAsync(job);

        Job stored = await _store.GetAsync(job.Id);
        stored.Should().BeEquivalentTo(job);
        stored.Id.Should().Be(job.Id);
    }

    [Fact]
    public async Task GetShouldReturnNullForUnknownJobs()
    {
        (await _store.GetAsync(JobId.New())).Should().BeNull();
    }

    [Fact]
    public async Task CreateShouldRejectDuplicateIds()
    {
        Job job = await AddJobAsync();

        await FluentActions.Awaiting(() => _store.CreateAsync(job))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task TryCreateShouldKeepTheJobThatExists()
    {
        Job first = NewJob(JobPriority.High);
        Job second = NewJob(JobPriority.Low) with { Id = first.Id };

        (await _store.TryCreateAsync(first)).Should().BeTrue();
        (await _store.TryCreateAsync(second)).Should().BeFalse();

        (await _store.GetAsync(first.Id)).Definition.Priority.Should().Be(JobPriority.High);
    }

    [Fact]
    public async Task TryCreateShouldHaveOneWinnerAmongProcesses()
    {
        for (int round = 0; round < 10; round++)
        {
            Job job = NewJob();

            bool[] created = await Task.WhenAll(
                Enumerable.Range(0, 8).Select(_ => Task.Run(() => _store.TryCreateAsync(job))));

            created.Count(c => c).Should().Be(1);
        }
    }

    [Fact]
    public async Task UpdateShouldReplaceTheJob()
    {
        Job job = await AddJobAsync();
        Job changed = job.TransitionTo(JobStatus.Cancelled, Clock.UtcNow);

        await _store.UpdateAsync(changed);

        (await _store.GetAsync(job.Id)).State.Status.Should().Be(JobStatus.Cancelled);
        (await DequeueAsync()).Found.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateShouldRejectUnknownJobs()
    {
        await FluentActions.Awaiting(() => _store.UpdateAsync(NewJob()))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task DequeueShouldPreferHigherPriorityThenOlderJobs()
    {
        Job low = await AddJobAsync(priority: JobPriority.Low);
        Clock.Advance(TimeSpan.FromSeconds(1));
        Job older = await AddJobAsync(priority: JobPriority.High);
        Clock.Advance(TimeSpan.FromSeconds(1));
        Job newer = await AddJobAsync(priority: JobPriority.High);

        (await DequeueAsync()).Job.Id.Should().Be(older.Id);
        (await DequeueAsync()).Job.Id.Should().Be(newer.Id);
        (await DequeueAsync()).Job.Id.Should().Be(low.Id);
        (await DequeueAsync()).Found.Should().BeFalse();
    }

    [Fact]
    public async Task DequeueShouldReturnScheduledJobsOnceTheyAreDue()
    {
        DateTimeOffset runAt = Clock.UtcNow.AddMinutes(5).ToOffset(TimeSpan.FromHours(2));
        var job = Job.CreateScheduled(NewJob().Definition, runAt, Clock.UtcNow);
        await _store.CreateAsync(job);

        (await DequeueAsync()).Found.Should().BeFalse();
        Clock.Advance(TimeSpan.FromMinutes(5));
        (await DequeueAsync()).Job.Id.Should().Be(job.Id);
    }

    [Fact]
    public async Task DequeueShouldDescribeTheLease()
    {
        Job job = await AddJobAsync();

        JobLease lease = (await DequeueAsync()).Lease;

        lease.JobId.Should().Be(job.Id);
        lease.WorkerId.Should().Be("w");
        lease.LeaseToken.Should().NotBeNullOrWhiteSpace();
        lease.ExpiresAtUtc.Should().Be(Clock.UtcNow + LeaseDuration);
    }

    [Fact]
    public async Task DequeueShouldReturnAbandonedRunningJobsUnchanged()
    {
        Job job = await AddJobAsync();
        string token = (await DequeueAsync()).Lease.LeaseToken;
        Job running = job.TransitionTo(JobStatus.Running, Clock.UtcNow);
        (await _store.MarkRunningAsync(job.Id, token, running)).Should().BeTrue();

        Clock.Advance(LeaseDuration - TimeSpan.FromSeconds(1));
        (await DequeueAsync()).Found.Should().BeFalse("the lease is still active");
        Clock.Advance(TimeSpan.FromSeconds(1));
        DequeueJobResult recovered = await DequeueAsync();

        recovered.Job.Should().BeEquivalentTo(running);
        recovered.Lease.LeaseToken.Should().NotBe(token);
        (await _store.RenewLeaseAsync(job.Id, token, LeaseDuration)).Should().BeFalse("the first worker lost it");
        (await _store.CompleteAsync(job.Id, token, running)).Should().BeFalse("the first worker lost it");
    }

    [Theory]
    [InlineData(JobStatus.Succeeded)]
    [InlineData(JobStatus.Failed)]
    [InlineData(JobStatus.Cancelled)]
    [InlineData(JobStatus.Paused)]
    [InlineData(JobStatus.DeadLettered)]
    public async Task DequeueShouldNotReturnJobsThatAreFinishedOrPaused(JobStatus status)
    {
        Job job = NewJob();
        await _store.CreateAsync(job with { State = job.State with { Status = status } });

        (await DequeueAsync()).Found.Should().BeFalse();
    }

    [Fact]
    public async Task DequeueShouldHonourTheStatusFilter()
    {
        await AddJobAsync();
        var request = new DequeueJobRequest { WorkerId = "w", Statuses = [JobStatus.Scheduled, JobStatus.Running] };

        (await _store.DequeueAsync(request)).Found.Should().BeFalse();
        (await _store.DequeueAsync(request with { Statuses = [JobStatus.Queued] })).Found.Should().BeTrue();
    }

    [Fact]
    public async Task RenewedLeaseShouldExpireOneLeaseDurationAfterTheRenewal()
    {
        Job job = await AddJobAsync();
        string token = (await DequeueAsync()).Lease.LeaseToken;
        for (int i = 0; i < 3; i++)
        {
            Clock.Advance(LeaseDuration / 2);
            (await _store.RenewLeaseAsync(job.Id, token, LeaseDuration)).Should().BeTrue();
        }

        Clock.Advance(LeaseDuration);

        (await _store.RenewLeaseAsync(job.Id, token, LeaseDuration)).Should().BeFalse();
    }

    [Theory]
    [InlineData("someone-else")]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("")]
    public async Task OnlyTheLeaseHolderShouldChangeAJob(string token)
    {
        Job job = await AddJobAsync();
        await DequeueAsync();
        Job changed = job.TransitionTo(JobStatus.Running, Clock.UtcNow);

        (await _store.MarkRunningAsync(job.Id, token, changed)).Should().BeFalse();
        (await _store.CompleteAsync(job.Id, token, changed)).Should().BeFalse();
        (await _store.FailAsync(job.Id, token, changed)).Should().BeFalse();
        (await _store.RenewLeaseAsync(job.Id, token, LeaseDuration)).Should().BeFalse();
        (await _store.GetAsync(job.Id)).State.Status.Should().Be(JobStatus.Queued);
    }

    [Fact]
    public async Task OutcomeShouldBeRejectedAfterTheLeaseExpired()
    {
        Job job = await AddJobAsync();
        string token = (await DequeueAsync()).Lease.LeaseToken;
        Clock.Advance(LeaseDuration);

        (await _store.CompleteAsync(job.Id, token, job)).Should().BeFalse();
        (await _store.FailAsync(job.Id, token, job)).Should().BeFalse();
    }

    [Fact]
    public async Task CompleteShouldSaveTheOutcomeAndReleaseTheLease()
    {
        Job job = await AddJobAsync();
        string token = (await DequeueAsync()).Lease.LeaseToken;
        Job done = job.TransitionTo(JobStatus.Running, Clock.UtcNow).TransitionTo(JobStatus.Succeeded, Clock.UtcNow);

        (await _store.CompleteAsync(job.Id, token, done)).Should().BeTrue();

        (await _store.GetAsync(job.Id)).State.Status.Should().Be(JobStatus.Succeeded);
        (await _store.RenewLeaseAsync(job.Id, token, LeaseDuration)).Should().BeFalse();
    }

    [Fact]
    public async Task FailShouldMakeTheJobAvailableForItsRetry()
    {
        Job job = await AddJobAsync();
        string token = (await DequeueAsync()).Lease.LeaseToken;
        Job retry = job.TransitionTo(JobStatus.Running, Clock.UtcNow)
            .TransitionTo(JobStatus.Failed, Clock.UtcNow)
            .ScheduleAt(Clock.UtcNow.AddSeconds(5), Clock.UtcNow);

        (await _store.FailAsync(job.Id, token, retry)).Should().BeTrue();

        (await DequeueAsync()).Found.Should().BeFalse();
        Clock.Advance(TimeSpan.FromSeconds(5));
        (await DequeueAsync()).Job.Id.Should().Be(job.Id);
    }

    [Fact]
    public async Task CancelShouldRevokeTheLease()
    {
        Job job = await AddJobAsync();
        string token = (await DequeueAsync()).Lease.LeaseToken;

        (await _store.CancelAsync(job.Id)).Should().BeTrue();

        Job running = job.TransitionTo(JobStatus.Running, Clock.UtcNow);
        (await _store.MarkRunningAsync(job.Id, token, running)).Should().BeFalse();
        (await _store.GetAsync(job.Id)).State.Status.Should().Be(JobStatus.Cancelled);
        (await _store.CancelAsync(job.Id)).Should().BeFalse("it is already cancelled");
    }

    [Fact]
    public async Task CancelShouldLeaveFinishedAndUnknownJobsAlone()
    {
        Job job = NewJob();
        await _store.CreateAsync(job with { State = job.State with { Status = JobStatus.Succeeded } });

        (await _store.CancelAsync(job.Id)).Should().BeFalse();
        (await _store.CancelAsync(JobId.New())).Should().BeFalse();
        (await _store.GetAsync(job.Id)).State.Status.Should().Be(JobStatus.Succeeded);
    }

    [Fact]
    public async Task PausedJobsShouldWaitUntilTheyAreResumed()
    {
        Job job = await AddJobAsync();

        (await _store.ResumeAsync(job.Id)).Should().BeFalse("it is not paused");
        (await _store.PauseAsync(job.Id)).Should().BeTrue();
        (await DequeueAsync()).Found.Should().BeFalse();
        (await _store.ResumeAsync(job.Id)).Should().BeTrue();
        (await DequeueAsync()).Job.State.Status.Should().Be(JobStatus.Queued);
    }

    [Fact]
    public async Task ResumedJobsShouldKeepAFutureRunTime()
    {
        var job = Job.CreateScheduled(NewJob().Definition, Clock.UtcNow.AddMinutes(5), Clock.UtcNow);
        await _store.CreateAsync(job);

        await _store.PauseAsync(job.Id);
        await _store.ResumeAsync(job.Id);

        (await _store.GetAsync(job.Id)).State.Should().BeEquivalentTo(job.State);
        (await DequeueAsync()).Found.Should().BeFalse();
    }

    [Fact]
    public async Task RunningJobsShouldNotBePaused()
    {
        Job job = await AddJobAsync();
        string token = (await DequeueAsync()).Lease.LeaseToken;
        await _store.MarkRunningAsync(job.Id, token, job.TransitionTo(JobStatus.Running, Clock.UtcNow));

        (await _store.PauseAsync(job.Id)).Should().BeFalse();
        (await _store.RenewLeaseAsync(job.Id, token, LeaseDuration)).Should().BeTrue();
    }

    [Fact]
    public async Task QueryShouldCombineTypeStatusCorrelationAndDateFilters()
    {
        Clock.Advance(TimeSpan.FromTicks(7));
        Job job = await AddJobAsync();
        var matching = new JobQuery
        {
            Types = ["x"],
            Statuses = [JobStatus.Queued],
            CorrelationId = "corr",
            CreatedFromUtc = Clock.UtcNow.ToOffset(TimeSpan.FromHours(2)),
            CreatedToUtc = Clock.UtcNow.ToOffset(TimeSpan.FromHours(-2)),
        };

        (await _store.QueryAsync(matching)).Items.Should().ContainSingle().Which.Id.Should().Be(job.Id);
        (await _store.QueryAsync(matching with { Types = ["other"] })).Items.Should().BeEmpty();
        (await _store.QueryAsync(matching with { Statuses = [JobStatus.Paused] })).Items.Should().BeEmpty();
        (await _store.QueryAsync(matching with { CorrelationId = "CORR" })).Items.Should().BeEmpty();
        (await _store.QueryAsync(matching with { CorrelationId = "corr " })).Items.Should().BeEmpty();
        (await _store.QueryAsync(matching with { CreatedFromUtc = Clock.UtcNow.AddDays(1) })).Items.Should().BeEmpty();
        (await _store.QueryAsync(matching with { CreatedToUtc = Clock.UtcNow.AddDays(-1) })).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task QueryShouldMatchAllRequestedTags()
    {
        await AddJobAsync(tags: new Dictionary<string, string> { ["tenant"] = "a" });
        await AddJobAsync(tags: new Dictionary<string, string> { ["tenant"] = "A", ["env"] = "prod" });
        Job match = await AddJobAsync(tags: new Dictionary<string, string> { ["tenant"] = "a", ["env"] = "prod" });

        PagedResult<Job> result = await _store.QueryAsync(
            new JobQuery
            {
                Tags = new Dictionary<string, string> { ["env"] = "prod", ["tenant"] = "a" },
            });

        result.Items.Should().ContainSingle().Which.Id.Should().Be(match.Id);
    }

    [Theory]
    [InlineData("a&b=c", "100%")]
    [InlineData("under_score", "[x]")]
    [InlineData("größe", "日本 🚀")]
    [InlineData("empty", "")]
    public async Task QueryShouldFindTagsWithSpecialCharacters(string name, string value)
    {
        await AddJobAsync(tags: new Dictionary<string, string> { [name] = value + "x", ["a"] = "b", ["underXscore"] = "x" });
        Job match = await AddJobAsync(tags: new Dictionary<string, string> { [name] = value });

        PagedResult<Job> result = await _store.QueryAsync(
            new JobQuery
            {
                Tags = new Dictionary<string, string> { [name] = value },
            });

        result.Items.Should().ContainSingle().Which.Id.Should().Be(match.Id);
    }

    [Fact]
    public async Task ContinuationTokenShouldWalkEveryJobOnceNewestFirst()
    {
        // Jobs share a timestamp in pairs, so paging must break ties deterministically. The steps are smaller than
        // what PostgreSQL can store.
        for (int i = 0; i < 7; i++)
        {
            await AddJobAsync();
            if (i % 2 == 1)
            {
                Clock.Advance(TimeSpan.FromTicks(13));
            }
        }

        var seen = new List<Job>();
        string token = null;
        do
        {
            PagedResult<Job> page = await _store.QueryAsync(new JobQuery { PageSize = 2, ContinuationToken = token });
            page.Items.Count.Should().BeInRange(1, 2);
            seen.AddRange(page.Items);
            token = page.ContinuationToken;
        }
        while (token is not null && seen.Count < 100);

        seen.Should().HaveCount(7);
        seen.Select(j => j.Id).Should().OnlyHaveUniqueItems();
        seen.Select(j => j.State.CreatedAtUtc).Should().BeInDescendingOrder();
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("1_nope")]
    public async Task MalformedContinuationTokenShouldBeRejected(string token)
    {
        await FluentActions.Awaiting(() => _store.QueryAsync(new JobQuery { ContinuationToken = token }))
            .Should().ThrowAsync<ArgumentException>();
    }

    protected abstract IJobStore CreateStore(IClock clock);

    protected Job NewJob(JobPriority priority = JobPriority.Normal, IReadOnlyDictionary<string, string> tags = null)
    {
        var job = Job.CreateQueued(new JobDefinition(new JobPayload("X", "{}")) { Priority = priority }, Clock.UtcNow);
        return job with
        {
            State = job.State with
            {
                CorrelationId = "corr",
                Tags = tags ?? new Dictionary<string, string>(),
            },
        };
    }

    private Task<DequeueJobResult> DequeueAsync()
    {
        return _store.DequeueAsync(new DequeueJobRequest { WorkerId = "w", LeaseDuration = LeaseDuration });
    }

    private async Task<Job> AddJobAsync(
        JobPriority priority = JobPriority.Normal,
        IReadOnlyDictionary<string, string> tags = null)
    {
        Job job = NewJob(priority, tags);
        await _store.CreateAsync(job);
        return job;
    }
}

/// <summary>
///     Shows that the contract tests describe the reference store too.
/// </summary>
public sealed class InMemoryJobStoreContractTests : JobStoreContractTests
{
    protected override IJobStore CreateStore(IClock clock)
    {
        return new InMemoryJobStore(clock);
    }
}