using AwesomeAssertions;
using JobManagement.Abstractions.Persistence;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.Results;
using JobManagement.Domain.ValueObjects;
using JobManagement.Stores.InMemory;
using JobManagement.Tests.Infrastructure;
using Xunit;

namespace JobManagement.Tests.Unit.Stores;

public sealed class InMemoryJobStoreTests
{
    private static readonly IReadOnlyDictionary<string, string> NoTags = new Dictionary<string, string>();

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly InMemoryJobStore _store;

    public InMemoryJobStoreTests()
    {
        _store = new InMemoryJobStore(_clock);
    }

    [Fact]
    public async Task CreateShouldRejectDuplicateIds()
    {
        Job job = await AddJobAsync();

        await FluentActions.Awaiting(() => _store.CreateAsync(job))
            .Should().ThrowAsync<InvalidOperationException>();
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
        await AddJobAsync(priority: JobPriority.Low);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Job older = await AddJobAsync(priority: JobPriority.High);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Job newer = await AddJobAsync(priority: JobPriority.High);

        (await DequeueAsync()).Job.Id.Should().Be(older.Id);
        (await DequeueAsync()).Job.Id.Should().Be(newer.Id);
    }

    [Fact]
    public async Task DequeueShouldHonourTheStatusFilter()
    {
        await AddJobAsync();

        DequeueJobResult result = await _store.DequeueAsync(
            new DequeueJobRequest
            {
                WorkerId = "w",
                Statuses = [JobStatus.Scheduled],
            });

        result.Found.Should().BeFalse();
    }

    [Fact]
    public async Task RenewedLeaseShouldExpireOneLeaseDurationAfterTheRenewal()
    {
        Job job = await AddJobAsync();
        string token = (await DequeueAsync()).Lease.LeaseToken;
        for (int i = 0; i < 10; i++)
        {
            (await _store.RenewLeaseAsync(job.Id, token, TimeSpan.FromSeconds(30))).Should().BeTrue();
        }

        _clock.Advance(TimeSpan.FromSeconds(31));

        (await _store.RenewLeaseAsync(job.Id, token, TimeSpan.FromSeconds(30))).Should().BeFalse();
    }

    [Fact]
    public async Task CompleteShouldRejectAnUnknownLeaseToken()
    {
        Job job = await AddJobAsync();
        await DequeueAsync();

        (await _store.CompleteAsync(job.Id, "someone-else", job)).Should().BeFalse();
    }

    [Fact]
    public async Task QueryShouldMatchAllRequestedTags()
    {
        await AddJobAsync(tags: new Dictionary<string, string> { ["tenant"] = "a" });
        Job match = await AddJobAsync(tags: new Dictionary<string, string> { ["tenant"] = "a", ["env"] = "prod" });

        PagedResult<Job> result = await _store.QueryAsync(
            new JobQuery
            {
                Tags = new Dictionary<string, string> { ["tenant"] = "a", ["env"] = "prod" },
            });

        result.Items.Should().ContainSingle().Which.Id.Should().Be(match.Id);
    }

    [Fact]
    public async Task QueryShouldCombineTypeStatusCorrelationAndDateFilters()
    {
        Job job = await AddJobAsync();
        var matching = new JobQuery
        {
            Types = ["x"],
            Statuses = [JobStatus.Queued],
            CorrelationId = "corr",
            CreatedFromUtc = _clock.UtcNow,
            CreatedToUtc = _clock.UtcNow,
        };

        (await _store.QueryAsync(matching)).Items.Should().ContainSingle().Which.Id.Should().Be(job.Id);
        (await _store.QueryAsync(matching with { Types = ["other"] })).Items.Should().BeEmpty();
        (await _store.QueryAsync(matching with { CorrelationId = "other" })).Items.Should().BeEmpty();
        (await _store.QueryAsync(matching with { CreatedFromUtc = _clock.UtcNow.AddDays(1) })).Items.Should().BeEmpty();
        (await _store.QueryAsync(matching with { CreatedToUtc = _clock.UtcNow.AddDays(-1) })).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task ContinuationTokenShouldWalkEveryJobOnce()
    {
        // Jobs share a timestamp in pairs, so paging must break ties deterministically.
        var expected = new List<Guid>();
        for (int i = 0; i < 7; i++)
        {
            expected.Add((await AddJobAsync()).Id.Value);
            if (i % 2 == 1)
            {
                _clock.Advance(TimeSpan.FromSeconds(1));
            }
        }

        var seen = new List<Guid>();
        string token = null;
        do
        {
            PagedResult<Job> page = await _store.QueryAsync(new JobQuery { PageSize = 2, ContinuationToken = token });
            seen.AddRange(page.Items.Select(j => j.Id.Value));
            token = page.ContinuationToken;
        }
        while (token is not null && seen.Count < 100);

        seen.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task MalformedContinuationTokenShouldBeRejected()
    {
        await FluentActions.Awaiting(() => _store.QueryAsync(new JobQuery { ContinuationToken = "nope" }))
            .Should().ThrowAsync<ArgumentException>();
    }

    private Task<DequeueJobResult> DequeueAsync()
    {
        return _store.DequeueAsync(
            new DequeueJobRequest
            {
                WorkerId = "w",
                LeaseDuration = TimeSpan.FromSeconds(30),
            });
    }

    private Job NewJob(JobPriority priority = JobPriority.Normal, IReadOnlyDictionary<string, string> tags = null)
    {
        var job = Job.CreateQueued(new JobDefinition(new JobPayload("X", "{}")) { Priority = priority }, _clock.UtcNow);
        return job with
        {
            State = job.State with
            {
                CorrelationId = "corr",
                Tags = tags ?? NoTags,
            },
        };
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