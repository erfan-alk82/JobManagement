using AwesomeAssertions;
using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Persistence;
using JobManagement.Abstractions.Serialization;
using JobManagement.DependencyInjection;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.Results;
using JobManagement.Domain.ValueObjects;
using JobManagement.Execution.Exceptions;
using JobManagement.Hosting;
using JobManagement.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace JobManagement.Tests.Integration.Hosting;

public sealed class JobWorkerTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task HostedWorkerShouldRunTypedHandlersInParallel()
    {
        const int concurrency = 3;
        using IHost host = new HostBuilder()
            .ConfigureServices(services => services
                .AddJobManagement()
                .AddJobManagementLogging()
                .AddInMemoryJobStore()
                .AddSingleton(new Barrier(concurrency))
                .AddJobHandler<BarrierHandler>()
                .AddJobWorker(o =>
                {
                    o.MaxConcurrency = concurrency;
                    o.IdleDelay = TimeSpan.FromMilliseconds(10);
                }))
            .Build();
        IJobEngine engine = host.Services.GetRequiredService<IJobEngine>();
        IJobPayloadSerializer serializer = host.Services.GetRequiredService<IJobPayloadSerializer>();
        var ids = new List<JobId>();
        for (int i = 0; i < concurrency; i++)
        {
            string body = serializer.Serialize(new BarrierPayload("expected"));
            EnqueueJobResult result = await engine.EnqueueAsync(new EnqueueJobRequest(new JobPayload("Barrier", body)));
            ids.Add(result.JobId);
        }

        await host.StartAsync();

        // The barrier only opens when all jobs run at the same time.
        IJobStore store = host.Services.GetRequiredService<IJobStore>();
        await WaitUntilAsync(async () =>
            (await store.QueryAsync(new JobQuery { Statuses = [JobStatus.Succeeded] })).Items.Count == ids.Count);
        await host.StopAsync();

        foreach (JobId id in ids)
        {
            (await store.GetAsync(id)).State.AttemptCount.Should().Be(1);
        }
    }

    [Fact]
    public async Task WorkerShouldKeepRunningAfterEngineErrors()
    {
        var engine = new FaultyEngine();
        var logger = new TestLogger<JobWorker>();
        var options = new JobWorkerOptions
        {
            IdleDelay = TimeSpan.FromMilliseconds(1),
            ErrorDelay = TimeSpan.FromMilliseconds(1),
        };
        using var worker = new JobWorker(engine, options, logger);

        await worker.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => Task.FromResult(engine.Calls > 3));
        await worker.StopAsync(CancellationToken.None);

        logger.Messages.Should().Contain(m => m.StartsWith("Error"));
        logger.Messages.Should().Contain(m => m.StartsWith("Warning") && m.Contains("lease"));
        logger.Messages.Should().Contain(m => m.Contains("stopped"));
    }

    [Fact]
    public void WorkerShouldRejectZeroConcurrency()
    {
        FluentActions.Invoking(() => new JobWorker(
                new FaultyEngine(),
                new JobWorkerOptions { MaxConcurrency = 0 },
                new TestLogger<JobWorker>()))
            .Should().Throw<ArgumentException>();
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        while (!await condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed record BarrierPayload(string Text);

    private sealed class BarrierHandler(IJobPayloadSerializer serializer, Barrier barrier)
        : JobHandler<BarrierPayload>(serializer)
    {
        public override string Type => "Barrier";

        protected override Task<JobExecutionResult> HandleAsync(
            BarrierPayload payload,
            Job job,
            CancellationToken cancellationToken)
        {
            bool met = barrier.SignalAndWait(TestTimeout, cancellationToken);
            return Task.FromResult(
                met && payload.Text == "expected"
                    ? JobExecutionResult.Success()
                    : JobExecutionResult.Fail("NotParallel"));
        }
    }

    private sealed class FaultyEngine : IJobEngine
    {
        private int _calls;

        public int Calls => _calls;

        public Task<bool> TryProcessOneAsync(CancellationToken cancellationToken = default)
        {
            return Interlocked.Increment(ref _calls) switch
            {
                1 => throw new InvalidOperationException("store is down"),
                2 => throw new JobLeaseLostException(JobId.New(), "token"),
                _ => Task.FromResult(false),
            };
        }

        public Task<EnqueueJobResult> EnqueueAsync(
            EnqueueJobRequest request,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool> CancelAsync(JobId jobId, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool> PauseAsync(JobId jobId, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool> ResumeAsync(JobId jobId, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }
}