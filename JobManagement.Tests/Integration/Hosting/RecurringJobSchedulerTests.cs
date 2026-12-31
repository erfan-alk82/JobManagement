using AwesomeAssertions;
using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Persistence;
using JobManagement.Abstractions.Telemetry;
using JobManagement.DependencyInjection;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.ValueObjects;
using JobManagement.Scheduling;
using JobManagement.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace JobManagement.Tests.Integration.Hosting;

public sealed class RecurringJobSchedulerTests : IDisposable
{
    private static readonly DateTimeOffset Midnight = new(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);

    private readonly TestClock _clock = new(Midnight);
    private readonly RecordingEventSink _events = new();
    private readonly List<ServiceProvider> _processes = [];
    private readonly RacingStore _store;

    public RecurringJobSchedulerTests()
    {
        _store = new RacingStore(new TestJobStore(_clock));
    }

    public void Dispose()
    {
        _processes.ForEach(p => p.Dispose());
    }

    [Fact]
    public async Task ShouldEnqueueEachRunWithItsOptions()
    {
        RecurringJobScheduler scheduler = StartProcess(o =>
        {
            o.Priority = JobPriority.High;
            o.RetryPolicy = RetryPolicy.NoRetry;
            o.AttemptTimeout = TimeSpan.FromMinutes(1);
        });

        (await scheduler.EnqueueDueAsync(CancellationToken.None)).Should().BeTrue();
        (await GetJobsAsync()).Should().BeEmpty();

        _clock.Set(Midnight.AddHours(2));
        await scheduler.EnqueueDueAsync(CancellationToken.None);
        await scheduler.EnqueueDueAsync(CancellationToken.None);

        Job job = (await GetJobsAsync()).Should().ContainSingle().Subject;
        job.State.Status.Should().Be(JobStatus.Queued);
        job.State.Tags.Should().Contain("recurring-job", "report");
        job.Definition.DisplayName.Should().Be("report");
        job.Definition.Payload.Type.Should().Be("Report");
        job.Definition.Payload.Body.Should().Be("""{"kind":"full"}""");
        job.Definition.Priority.Should().Be(JobPriority.High);
        job.Definition.RetryPolicy.Should().Be(RetryPolicy.NoRetry);
        job.Definition.AttemptTimeout.Should().Be(TimeSpan.FromMinutes(1));
        _events.Names.Should().Equal("job.enqueued");

        _clock.Set(Midnight.AddDays(1).AddHours(2).AddSeconds(1));
        await scheduler.EnqueueDueAsync(CancellationToken.None);

        (await GetJobsAsync()).Should().HaveCount(2);
    }

    /// <summary>
    ///     Every process finds no job and then inserts at the same moment, which is the worst case for a store that
    ///     only has the default TryCreateAsync.
    /// </summary>
    [Fact]
    public async Task ManyProcessesShouldEnqueueARunOnce()
    {
        const int processes = 8;
        var schedulers = Enumerable.Range(0, processes).Select(_ => StartProcess()).ToList();
        _clock.Set(Midnight.AddHours(2));
        _store.InsertTogether = new Barrier(processes);

        bool[] results = await Task.WhenAll(
            schedulers.Select(s => Task.Factory.StartNew(
                () => s.EnqueueDueAsync(CancellationToken.None),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).Unwrap()));

        results.Should().OnlyContain(succeeded => succeeded);
        _store.RejectedInserts.Should().Be(processes - 1);
        (await GetJobsAsync()).Should().ContainSingle();
        _events.Names.Should().Equal("job.enqueued");
    }

    [Theory]
    [InlineData(5, 4, 1)]
    [InlineData(5, 6, 0)]
    [InlineData(0, 1, 0)]
    public async Task RestartShouldMakeUpForARecentRun(int windowMinutes, int minutesLate, int expected)
    {
        _clock.Set(Midnight.AddHours(2).AddMinutes(minutesLate));

        RecurringJobScheduler scheduler = StartProcess(o => o.CatchUpWindow = TimeSpan.FromMinutes(windowMinutes));
        await scheduler.EnqueueDueAsync(CancellationToken.None);

        (await GetJobsAsync()).Should().HaveCount(expected);
    }

    [Fact]
    public async Task UnlimitedCatchUpShouldEnqueueOnlyTheLatestRun()
    {
        _clock.Set(Midnight.AddDays(30));

        RecurringJobScheduler scheduler = StartProcess(o => o.CatchUpWindow = TimeSpan.MaxValue);
        await scheduler.EnqueueDueAsync(CancellationToken.None);

        (await GetJobsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task RestartShouldNotRepeatAFinishedRun()
    {
        _clock.Set(Midnight.AddHours(2));
        await StartProcess().EnqueueDueAsync(CancellationToken.None);
        Job job = (await GetJobsAsync()).Single();
        await _store.CancelAsync(job.Id);

        await StartProcess().EnqueueDueAsync(CancellationToken.None);

        (await GetJobsAsync()).Should().ContainSingle().Which.State.Status.Should().Be(JobStatus.Cancelled);
    }

    [Fact]
    public async Task StoreErrorsShouldBeRetriedUntilTheRunIsTooOld()
    {
        RecurringJobScheduler scheduler = StartProcess(o => o.CatchUpWindow = TimeSpan.Zero);
        _clock.Set(Midnight.AddHours(2));
        _store.IsDown = true;
        (await scheduler.EnqueueDueAsync(CancellationToken.None)).Should().BeFalse();

        _store.IsDown = false;
        _clock.Advance(TimeSpan.FromSeconds(5));
        (await scheduler.EnqueueDueAsync(CancellationToken.None)).Should().BeTrue();
        (await GetJobsAsync()).Should().ContainSingle();

        _clock.Set(Midnight.AddDays(1).AddHours(5));
        (await scheduler.EnqueueDueAsync(CancellationToken.None)).Should().BeTrue();
        (await GetJobsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task SlowPollingShouldNotLoseRuns()
    {
        RecurringJobScheduler scheduler = StartProcess(o => o.CatchUpWindow = TimeSpan.Zero, "* * * * * *");
        await scheduler.EnqueueDueAsync(CancellationToken.None);

        for (int i = 0; i < 4; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(2.5));
            await scheduler.EnqueueDueAsync(CancellationToken.None);
        }

        (await GetJobsAsync()).Should().HaveCount(10);
    }

    [Fact]
    public async Task ShortOutagesShouldNotLoseRunsAndLongOnesShouldKeepTheLatest()
    {
        RecurringJobScheduler scheduler = StartProcess(cron: "*/10 * * * * *");
        await scheduler.EnqueueDueAsync(CancellationToken.None);
        int before = (await GetJobsAsync()).Count;

        await FailUntilAsync(TimeSpan.FromSeconds(50));
        await scheduler.EnqueueDueAsync(CancellationToken.None);
        (await GetJobsAsync()).Should().HaveCount(before + 5);

        await FailUntilAsync(TimeSpan.FromMinutes(3));
        await scheduler.EnqueueDueAsync(CancellationToken.None);
        (await GetJobsAsync()).Should().HaveCount(before + 6);

        async Task FailUntilAsync(TimeSpan duration)
        {
            _store.IsDown = true;
            _clock.Advance(duration);
            (await scheduler.EnqueueDueAsync(CancellationToken.None)).Should().BeFalse();
            _store.IsDown = false;
        }
    }

    [Fact]
    public async Task ACorrectedClockShouldNotLoseOrRepeatRuns()
    {
        RecurringJobScheduler scheduler = StartProcess();
        _clock.Set(Midnight.AddHours(3));
        await scheduler.EnqueueDueAsync(CancellationToken.None);

        _clock.Set(Midnight.AddHours(1));
        await scheduler.EnqueueDueAsync(CancellationToken.None);
        _clock.Set(Midnight.AddHours(2));
        await scheduler.EnqueueDueAsync(CancellationToken.None);
        await scheduler.EnqueueDueAsync(CancellationToken.None);

        (await GetJobsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task HostShouldRunRecurringJobs()
    {
        var handled = new TaskCompletionSource<Report>(TaskCreationOptions.RunContinuationsAsynchronously);
        using IHost host = new HostBuilder()
            .ConfigureServices(services => services
                .AddJobManagement()
                .AddInMemoryJobStore()
                .AddSingleton(handled)
                .AddJobHandler<Report, ReportHandler>()
                .AddRecurringJob("report", "* * * * * *", new Report("full"))
                .AddRecurringJob("yearly", "@yearly", new Report("yearly"), o => o.CatchUpWindow = TimeSpan.Zero)
                .AddJobWorker(o => o.IdleDelay = TimeSpan.FromMilliseconds(10)))
            .Build();

        await host.StartAsync();
        Report report = await handled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await host.StopAsync();

        report.Kind.Should().Be("full");
        host.Services.GetServices<IHostedService>().OfType<RecurringJobScheduler>().Should().ContainSingle();
    }

    private RecurringJobScheduler StartProcess(
        Action<RecurringJobOptions> configure = null,
        string cron = "0 2 * * *")
    {
        ServiceProvider process = new ServiceCollection()
            .AddSingleton<IClock>(_clock)
            .AddSingleton<IJobEventSink>(_events)
            .AddSingleton<IJobStore>(_store)
            .AddSingleton<ILogger<RecurringJobScheduler>>(new TestLogger<RecurringJobScheduler>())
            .AddJobManagement()
            .AddRecurringJob("report", cron, new Report("full"), configure)
            .BuildServiceProvider();
        _processes.Add(process);
        return process.GetServices<IHostedService>().OfType<RecurringJobScheduler>().Single();
    }

    private async Task<IReadOnlyList<Job>> GetJobsAsync()
    {
        return (await _store.QueryAsync(new JobQuery { PageSize = 100 })).Items;
    }

    private sealed record Report(string Kind);

    private sealed class ReportHandler(TaskCompletionSource<Report> handled) : IJobHandler<Report>
    {
        public Task HandleAsync(Report payload, Job job, CancellationToken cancellationToken)
        {
            handled.TrySetResult(payload);
            return Task.CompletedTask;
        }
    }
}