using AwesomeAssertions;
using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Telemetry;
using JobManagement.DependencyInjection;
using JobManagement.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JobManagement.Tests.Unit.DependencyInjection;

public sealed class ServiceRegistrationTests
{
    [Fact]
    public void AddJobManagementShouldKeepServicesRegisteredBefore()
    {
        var clock = new TestClock();
        var sink = new RecordingEventSink();

        using ServiceProvider provider = new ServiceCollection()
            .AddSingleton<IClock>(clock)
            .AddSingleton<IJobEventSink>(sink)
            .AddJobManagement()
            .AddInMemoryJobStore(o => o.LeaseCleanupInterval = TimeSpan.Zero)
            .BuildServiceProvider();

        provider.GetRequiredService<IClock>().Should().BeSameAs(clock);
        provider.GetRequiredService<IJobEventSink>().Should().BeSameAs(sink);
        provider.GetRequiredService<IJobEngine>().Should().NotBeNull();
    }

    [Theory]
    [InlineData("", 60, 20)]
    [InlineData("w", 0, -1)]
    [InlineData("w", 10, 20)]
    public void InconsistentEngineOptionsShouldBeRejected(string workerId, int leaseSeconds, int renewSeconds)
    {
        using ServiceProvider provider = new ServiceCollection()
            .AddJobManagement(o =>
            {
                o.WorkerId = workerId;
                o.DefaultLeaseDuration = TimeSpan.FromSeconds(leaseSeconds);
                o.LeaseRenewInterval = TimeSpan.FromSeconds(renewSeconds);
            })
            .AddInMemoryJobStore()
            .BuildServiceProvider();

        FluentActions.Invoking(() => provider.GetRequiredService<IJobEngine>()).Should().Throw<ArgumentException>();
    }
}