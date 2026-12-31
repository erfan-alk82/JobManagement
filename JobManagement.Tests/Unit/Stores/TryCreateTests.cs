using AwesomeAssertions;
using JobManagement.Abstractions.Persistence;
using JobManagement.Domain.Models;
using JobManagement.Domain.ValueObjects;
using JobManagement.Stores.InMemory;
using JobManagement.Tests.Infrastructure;
using Xunit;

namespace JobManagement.Tests.Unit.Stores;

public sealed class TryCreateTests
{
    private readonly TestClock _clock = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShouldInsertAJobOnlyOnce(bool useDefaultImplementation)
    {
        var inMemory = new InMemoryJobStore(_clock);
        IJobStore store = useDefaultImplementation ? new RacingStore(inMemory) : inMemory;
        Job first = CreateJob("first");
        Job second = CreateJob("second") with { Id = first.Id };

        (await store.TryCreateAsync(first)).Should().BeTrue();
        (await store.TryCreateAsync(second)).Should().BeFalse();

        (await store.GetAsync(first.Id)).Should().Be(first);
    }

    [Fact]
    public async Task DefaultImplementationShouldReportStoreErrors()
    {
        var store = new RacingStore(new InMemoryJobStore(_clock)) { IsDown = true };

        await FluentActions.Awaiting(() => ((IJobStore)store).TryCreateAsync(CreateJob("any")))
            .Should().ThrowAsync<TimeoutException>();
    }

    private Job CreateJob(string type)
    {
        return Job.CreateQueued(new JobDefinition(new JobPayload(type, "{}")), _clock.UtcNow);
    }
}