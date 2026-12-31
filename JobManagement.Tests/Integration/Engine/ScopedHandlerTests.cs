using AwesomeAssertions;
using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Persistence;
using JobManagement.DependencyInjection;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.ValueObjects;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JobManagement.Tests.Integration.Engine;

public sealed class ScopedHandlerTests
{
    private static readonly EnqueueOptions RetryAtOnce = new()
    {
        RetryPolicy = new RetryPolicy(3, TimeSpan.Zero, TimeSpan.Zero),
    };

    [Fact]
    public async Task EveryAttemptShouldGetItsOwnScope()
    {
        var log = new AttemptLog { FailuresLeft = 1 };
        await using ServiceProvider provider = CreateProvider(log);
        IJobEngine engine = provider.GetRequiredService<IJobEngine>();
        JobId id = await provider.GetRequiredService<IJobClient>().EnqueueAsync(new Work("a"), RetryAtOnce);

        await engine.TryProcessOneAsync();
        await engine.TryProcessOneAsync();

        Job job = await provider.GetRequiredService<IJobStore>().GetAsync(id);
        job.State.Status.Should().Be(JobStatus.Succeeded);
        job.State.Attempts.Should().HaveCount(2);
        job.State.Attempts[0].Error.Should().Be("UnhandledException");
        log.Payloads.Should().Equal("a", "a");
        log.JobIds.Should().Equal(id, id);
        log.Scopes.Should().HaveCount(2).And.OnlyHaveUniqueItems();
        log.Scopes.Should().OnlyContain(s => s.IsDisposed);
        log.DisposedWhileRunning.Should().BeFalse();
    }

    [Fact]
    public async Task JobsEnqueuedWithTheOldApiShouldReachTheNewHandler()
    {
        var log = new AttemptLog();
        await using ServiceProvider provider = CreateProvider(log);
        IJobEngine engine = provider.GetRequiredService<IJobEngine>();
        await engine.EnqueueAsync(new EnqueueJobRequest(new JobPayload("Work", """{"name":"old"}""")));

        await engine.TryProcessOneAsync();

        log.Payloads.Should().Equal("old");
    }

    [Fact]
    public async Task AnEmptyPayloadShouldFailTheAttempt()
    {
        var log = new AttemptLog();
        await using ServiceProvider provider = CreateProvider(log);
        IJobEngine engine = provider.GetRequiredService<IJobEngine>();
        var request = new EnqueueJobRequest(new JobPayload("Work", "null")) { RetryPolicy = RetryPolicy.NoRetry };
        JobId id = (await engine.EnqueueAsync(request)).JobId;

        await engine.TryProcessOneAsync();

        Job job = await provider.GetRequiredService<IJobStore>().GetAsync(id);
        job.State.Status.Should().Be(JobStatus.DeadLettered);
        job.State.Attempts[0].Error.Should().Be("EmptyPayload");
        log.Payloads.Should().BeEmpty();
    }

    [Fact]
    public void AJobTypeShouldHaveOnlyOneHandler()
    {
        IServiceCollection services = new ServiceCollection().AddJobHandler<Work, WorkHandler>();
        int count = services.Count;

        services.AddJobHandler<Work, WorkHandler>().Should().HaveCount(count);
        FluentActions.Invoking(() => services.AddJobHandler<Work, OtherWorkHandler>())
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => services.AddJobHandler<SameName, SameNameHandler>())
            .Should().Throw<ArgumentException>().WithMessage("*work*[JobType]*");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASingletonHandlerForTheSameJobTypeShouldBeRejected(bool singletonFirst)
    {
        IServiceCollection services = new ServiceCollection().AddJobManagement().AddInMemoryJobStore();
        services = singletonFirst
            ? services.AddJobHandler<SingletonWorkHandler>().AddJobHandler<Work, OtherWorkHandler>()
            : services.AddJobHandler<Work, OtherWorkHandler>().AddJobHandler<SingletonWorkHandler>();
        using ServiceProvider provider = services.BuildServiceProvider();

        FluentActions.Invoking(() => provider.GetRequiredService<IJobEngine>())
            .Should().Throw<ArgumentException>().WithMessage("*'Work'*");
    }

    private static ServiceProvider CreateProvider(AttemptLog log)
    {
        return new ServiceCollection()
            .AddJobManagement()
            .AddInMemoryJobStore()
            .AddSingleton(log)
            .AddScoped<FakeDbContext>()
            .AddJobHandler<Work, WorkHandler>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private sealed record Work(string Name);

    [JobType("work")]
    private sealed record SameName;

    private sealed class AttemptLog
    {
        public int FailuresLeft { get; set; }

        public bool DisposedWhileRunning { get; set; }

        public List<string> Payloads { get; } = [];

        public List<JobId> JobIds { get; } = [];

        public List<FakeDbContext> Scopes { get; } = [];
    }

    // Like a DbContext, it supports asynchronous disposal only when the scope is disposed asynchronously.
    private sealed class FakeDbContext : IAsyncDisposable
    {
        public bool IsDisposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class WorkHandler(FakeDbContext db, AttemptLog log) : IJobHandler<Work>
    {
        public async Task HandleAsync(Work payload, Job job, CancellationToken cancellationToken)
        {
            await Task.Yield();
            log.Payloads.Add(payload.Name);
            log.JobIds.Add(job.Id);
            log.Scopes.Add(db);
            log.DisposedWhileRunning |= db.IsDisposed;
            if (log.FailuresLeft-- > 0)
            {
                throw new InvalidOperationException("planned");
            }
        }
    }

    private sealed class SingletonWorkHandler : IJobHandler
    {
        public string Type => "Work";

        public Task<JobExecutionResult> HandleAsync(Job job, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(JobExecutionResult.Success());
        }
    }

    private sealed class OtherWorkHandler : IJobHandler<Work>
    {
        public Task HandleAsync(Work payload, Job job, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class SameNameHandler : IJobHandler<SameName>
    {
        public Task HandleAsync(SameName payload, Job job, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}