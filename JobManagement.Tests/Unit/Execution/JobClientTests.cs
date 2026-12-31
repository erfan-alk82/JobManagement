using AwesomeAssertions;
using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Persistence;
using JobManagement.DependencyInjection;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.ValueObjects;
using JobManagement.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JobManagement.Tests.Unit.Execution;

public sealed class JobClientTests : IDisposable
{
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly ServiceProvider _provider;

    public JobClientTests()
    {
        _provider = new ServiceCollection()
            .AddSingleton<IClock>(_clock)
            .AddJobManagement()
            .AddInMemoryJobStore()
            .BuildServiceProvider();
    }

    private IJobClient Client => _provider.GetRequiredService<IJobClient>();

    public void Dispose()
    {
        _provider.Dispose();
    }

    [Fact]
    public async Task EnqueueShouldUseTheClassNameAndTheDefaults()
    {
        Job job = await GetAsync(await Client.EnqueueAsync(new Greeting("Ada")));

        job.Definition.Payload.Type.Should().Be("Greeting");
        job.Definition.Payload.Body.Should().Be("""{"name":"Ada"}""");
        job.Definition.Priority.Should().Be(JobPriority.Normal);
        job.Definition.RetryPolicy.Should().Be(RetryPolicy.Default);
        job.State.Status.Should().Be(JobStatus.Queued);
    }

    [Fact]
    public async Task EnqueueShouldUseTheJobTypeAttribute()
    {
        Job job = await GetAsync(await Client.EnqueueAsync(new Renamed()));

        job.Definition.Payload.Type.Should().Be("old-name");
    }

    [Fact]
    public async Task EnqueueShouldApplyEveryOption()
    {
        var options = new EnqueueOptions
        {
            Delay = TimeSpan.FromMinutes(10),
            Priority = JobPriority.High,
            RetryPolicy = RetryPolicy.NoRetry,
            AttemptTimeout = TimeSpan.FromSeconds(30),
            CorrelationId = "order-42",
            DisplayName = "Greet Ada",
            Tags = new Dictionary<string, string> { ["tenant"] = "acme" },
        };

        Job job = await GetAsync(await Client.EnqueueAsync(new Greeting("Ada"), options));

        job.State.Status.Should().Be(JobStatus.Scheduled);
        job.State.RunAtUtc.Should().Be(_clock.UtcNow.AddMinutes(10));
        job.Definition.Priority.Should().Be(JobPriority.High);
        job.Definition.RetryPolicy.Should().Be(RetryPolicy.NoRetry);
        job.Definition.AttemptTimeout.Should().Be(TimeSpan.FromSeconds(30));
        job.Definition.DisplayName.Should().Be("Greet Ada");
        job.State.CorrelationId.Should().Be("order-42");
        job.State.Tags.Should().Contain("tenant", "acme");
    }

    [Fact]
    public async Task EnqueueShouldAcceptAFixedRunTime()
    {
        DateTimeOffset runAt = _clock.UtcNow.AddDays(1);

        Job job = await GetAsync(
            await Client.EnqueueAsync(new Greeting("Ada"), new EnqueueOptions { RunAtUtc = runAt }));

        job.State.RunAtUtc.Should().Be(runAt);
    }

    [Fact]
    public async Task EnqueueShouldRejectDelayTogetherWithRunAtUtc()
    {
        var options = new EnqueueOptions { Delay = TimeSpan.FromMinutes(1), RunAtUtc = _clock.UtcNow };

        await FluentActions.Awaiting(() => Client.EnqueueAsync(new Greeting("Ada"), options))
            .Should().ThrowAsync<ArgumentException>().WithParameterName("options");
    }

    [Fact]
    public async Task EnqueueShouldRejectPayloadsThatWouldLoseData()
    {
        object payload = new Greeting("Ada");

        await FluentActions.Awaiting(() => Client.EnqueueAsync(payload)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => Client.EnqueueAsync<Greeting>(null))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task EnqueueShouldRejectGenericPayloadsWithoutAName()
    {
        await FluentActions.Awaiting(() => Client.EnqueueAsync(new List<int>()))
            .Should().ThrowAsync<ArgumentException>().WithMessage("*[JobType]*");
    }

    [Fact]
    public async Task CreateJobShouldReturnTheJobThatEnqueueWouldStore()
    {
        var options = new EnqueueOptions { Delay = TimeSpan.FromMinutes(10), CorrelationId = "order-42" };

        Job created = Client.CreateJob(new Greeting("Ada"), options);
        Job enqueued = await GetAsync(await Client.EnqueueAsync(new Greeting("Ada"), options));

        created.Should().BeEquivalentTo(enqueued, o => o.Excluding(j => j.Id));
        (await GetAsync(created.Id)).Should().BeNull("the job is only created, not stored");
    }

    [Fact]
    public void CreateJobShouldRejectWhatEnqueueRejects()
    {
        var options = new EnqueueOptions { Delay = TimeSpan.FromMinutes(1), RunAtUtc = _clock.UtcNow };

        FluentActions.Invoking(() => Client.CreateJob(new Greeting("Ada"), options))
            .Should().Throw<ArgumentException>().WithParameterName("options");
        FluentActions.Invoking(() => Client.CreateJob<Greeting>(null)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void ClientsWrittenForOlderVersionsShouldStillCompile()
    {
        IJobClient client = new OlderClient();

        FluentActions.Invoking(() => client.CreateJob(new Greeting("Ada")))
            .Should().Throw<NotSupportedException>().WithMessage("*OlderClient*CreateJob*");
    }

    private Task<Job> GetAsync(JobId id)
    {
        return _provider.GetRequiredService<IJobStore>().GetAsync(id);
    }

    private sealed class OlderClient : IJobClient
    {
        public Task<JobId> EnqueueAsync<TPayload>(
            TPayload payload,
            EnqueueOptions options = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(JobId.New());
        }
    }

    private sealed record Greeting(string Name);

    [JobType(" old-name ")]
    private sealed record Renamed;
}