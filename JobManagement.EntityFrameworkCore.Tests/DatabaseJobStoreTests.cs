using AwesomeAssertions;
using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Persistence;
using JobManagement.DependencyInjection;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.ValueObjects;
using JobManagement.EntityFrameworkCore.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Collections.Concurrent;
using Xunit;

namespace JobManagement.EntityFrameworkCore.Tests;

/// <summary>
///     Tests that need a real database, mostly because several workers share it.
/// </summary>
[Trait("Category", "Database")]
public abstract class DatabaseJobStoreTests(DatabaseFixture database) : JobStoreContractTests
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await database.DeleteAllJobsAsync();
    }

    [Fact]
    public async Task TwoWorkersShouldRunEveryJobExactlyOnce()
    {
        const int jobCount = 200;
        var runs = new ConcurrentQueue<(JobId Job, string Worker)>();
        IJobEngine[] engines = [CreateEngine("worker-1", runs), CreateEngine("worker-2", runs)];
        for (int i = 0; i < jobCount; i++)
        {
            await engines[0].EnqueueAsync(new EnqueueJobRequest(new JobPayload(RecordingHandler.JobType, "{}")));
        }

        await Task.WhenAll(engines.SelectMany(engine => Enumerable.Repeat(engine, 4)).Select(ProcessAllAsync));

        runs.Select(r => r.Job).Should().OnlyHaveUniqueItems().And.HaveCount(jobCount);
        runs.Select(r => r.Worker).Distinct().Should().HaveCount(2, "both workers should get a share");
        IJobStore store = CreateStore(new SystemClock());
        (await store.QueryAsync(new JobQuery { Statuses = [JobStatus.Succeeded], PageSize = 1000 })).Items
            .Should().HaveCount(jobCount);
    }

    [Fact]
    public async Task AJobOfACrashedWorkerShouldBeRecoveredByAnother()
    {
        IJobStore crashed = CreateStore(Clock);
        Job job = NewJob();
        await crashed.CreateAsync(job);
        DequeueJobResult taken = await crashed.DequeueAsync(new DequeueJobRequest { WorkerId = "crashed" });
        Job running = job.TransitionTo(JobStatus.Running, Clock.UtcNow);
        running = running with { State = running.State with { Attempts = [JobAttempt.Start(1, Clock.UtcNow)] } };
        await crashed.MarkRunningAsync(job.Id, taken.Lease.LeaseToken, running);
        IJobEngine other = CreateEngine("other", [], Clock);

        (await other.TryProcessOneAsync()).Should().BeFalse("the lease is still active");
        Clock.Advance(TimeSpan.FromMinutes(1));
        (await other.TryProcessOneAsync()).Should().BeTrue();

        Job recovered = await crashed.GetAsync(job.Id);
        recovered.State.Status.Should().Be(JobStatus.Scheduled);
        recovered.State.LastAttempt.Error.Should().Be("LeaseExpired");
        (await crashed.CompleteAsync(job.Id, taken.Lease.LeaseToken, running)).Should().BeFalse();
    }

    [Fact]
    public async Task RecurringRunsShouldBeSharedByTwoApplications()
    {
        const int expectedRuns = 3;
        var runs = new ConcurrentQueue<JobId>();
        IHostedService[] services = [.. CreateRecurringApplication(runs), .. CreateRecurringApplication(runs)];

        await Task.WhenAll(services.Select(s => s.StartAsync(CancellationToken.None)));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (runs.Count < expectedRuns)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
        }

        await Task.WhenAll(services.Select(s => s.StopAsync(CancellationToken.None)));

        runs.Should().OnlyHaveUniqueItems();
        IReadOnlyList<Job> jobs = (await CreateStore(new SystemClock()).QueryAsync(new JobQuery())).Items;
        jobs.Should().OnlyContain(j => j.State.Tags["recurring-job"] == "tick");
        jobs.Select(j => j.State.Attempts.Count).Should().OnlyContain(count => count <= 1);
        runs.Should().BeSubsetOf(jobs.Select(j => j.Id));
    }

    [Fact]
    public async Task CancellingAndCompletingAtOnceShouldHaveOneWinner()
    {
        IJobStore worker = CreateStore(Clock);
        IJobStore user = CreateStore(Clock);
        for (int i = 0; i < 25; i++)
        {
            Job job = NewJob();
            await worker.CreateAsync(job);
            DequeueJobResult taken = await worker.DequeueAsync(new DequeueJobRequest { WorkerId = "w" });
            Job running = job.TransitionTo(JobStatus.Running, Clock.UtcNow);
            await worker.MarkRunningAsync(job.Id, taken.Lease.LeaseToken, running);
            Job done = running.TransitionTo(JobStatus.Succeeded, Clock.UtcNow);

            bool[] results = await Task.WhenAll(
                Task.Run(() => worker.CompleteAsync(job.Id, taken.Lease.LeaseToken, done)),
                Task.Run(() => user.CancelAsync(job.Id)),
                Task.Run(() => user.CancelAsync(job.Id)));

            results.Count(won => won).Should().Be(1);
            (await user.GetAsync(job.Id)).State.Status
                .Should().Be(results[0] ? JobStatus.Succeeded : JobStatus.Cancelled);
        }
    }

    [Fact]
    public async Task NamesAndConventionsOfTheApplicationShouldBeSupported()
    {
        IJobStore store = database.CreateStore<OpinionatedContext>(Clock);
        Job low = NewJob(JobPriority.Low);
        Job critical = NewJob(JobPriority.Critical);
        low = low with { State = low.State with { CorrelationId = "größer als zwanzig Zeichen 🚀" } };
        await store.CreateAsync(low);
        await store.CreateAsync(critical);

        await RunOneJobAsync(store, NewJob(JobPriority.High), expectedFirst: critical);

        (await store.GetAsync(low.Id)).State.CorrelationId.Should().Be(low.State.CorrelationId);
        (await store.QueryAsync(new JobQuery { CorrelationId = low.State.CorrelationId })).Items.Should().ContainSingle();
    }

    [Fact]
    public async Task RetryingExecutionStrategiesShouldBeSupported()
    {
        await RunOneJobAsync(database.CreateStore<TestContext>(Clock, retryOnFailure: true), NewJob());
    }

    [Fact]
    public async Task ContextPoolsAndFactoriesShouldBeSupported()
    {
        Action<IServiceCollection>[] registrations =
        [
            s => s.AddDbContextPool<TestContext>(o => database.Configure(o, nameof(TestContext))),
            s => s.AddDbContextFactory<TestContext>(o => database.Configure(o, nameof(TestContext))),
        ];
        foreach (Action<IServiceCollection> register in registrations)
        {
            ServiceProvider application = database.CreateApplication(services =>
            {
                register(services);
                services.AddSingleton<IClock>(Clock).AddEntityFrameworkCoreJobStore<TestContext>();
            });

            await RunOneJobAsync(application.GetRequiredService<IJobStore>(), NewJob());
        }
    }

    [Fact]
    public async Task AJobEnqueuedOnSaveShouldAppearWhenTheTransactionIsCommitted()
    {
        IJobStore worker = CreateStore(Clock);
        using IServiceScope request = CreateShop().CreateScope();
        TestContext db = request.ServiceProvider.GetRequiredService<TestContext>();
        IJobClient jobs = request.ServiceProvider.GetRequiredService<IJobClient>();
        var order = new Order();
        Job other = NewJob();
        await worker.CreateAsync(other);

        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();
        db.Add(order);
        await db.SaveChangesAsync();
        JobId id = jobs.EnqueueOnSave(db, new Ship(order.Id), new EnqueueOptions { CorrelationId = "order" });
        await db.SaveChangesAsync();

        // Workers must neither see the job nor wait for the transaction, and go on with other jobs.
        var dequeue = new DequeueJobRequest { WorkerId = "w" };
        (await worker.DequeueAsync(dequeue).WaitAsync(TimeSpan.FromSeconds(10))).Job.Id.Should().Be(other.Id);
        (await worker.DequeueAsync(dequeue).WaitAsync(TimeSpan.FromSeconds(10))).Found.Should().BeFalse();
        await transaction.CommitAsync();
        DequeueJobResult taken = await worker.DequeueAsync(dequeue);

        taken.Job.Id.Should().Be(id);
        taken.Job.Definition.Payload.Should().BeEquivalentTo(new JobPayload("Ship", $"{{\"orderId\":{order.Id}}}"));
        taken.Job.State.CorrelationId.Should().Be("order");
    }

    [Fact]
    public async Task AJobEnqueuedOnSaveShouldDisappearWithARollback()
    {
        using IServiceScope request = CreateShop().CreateScope();
        TestContext db = request.ServiceProvider.GetRequiredService<TestContext>();
        IJobClient jobs = request.ServiceProvider.GetRequiredService<IJobClient>();

        await using (IDbContextTransaction transaction = await db.Database.BeginTransactionAsync())
        {
            jobs.EnqueueOnSave(db, new Ship(1));
            await db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }

        (await CreateStore(Clock).QueryAsync(new JobQuery())).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task AJobEnqueuedOnSaveShouldNotSurviveAFailedSave()
    {
        ServiceProvider shop = CreateShop();
        IJobClient jobs = shop.GetRequiredService<IJobClient>();
        var number = Guid.NewGuid();

        await SaveOrderAsync();
        await FluentActions.Awaiting(SaveOrderAsync).Should().ThrowAsync<DbUpdateException>("the number is taken");

        (await CreateStore(Clock).QueryAsync(new JobQuery())).Items.Should().ContainSingle();

        async Task SaveOrderAsync()
        {
            using IServiceScope request = shop.CreateScope();
            TestContext db = request.ServiceProvider.GetRequiredService<TestContext>();
            db.Add(new Order { Number = number });
            jobs.EnqueueOnSave(db, new Ship(1));
            await db.SaveChangesAsync();
        }
    }

    /// <summary>
    ///     The pattern in docs/entity-framework-core.md. Without clearing the context, the job of the failed attempt
    ///     would still be pending and be saved by the next one.
    /// </summary>
    [Fact]
    public async Task ARetriedTransactionShouldEnqueueOneJob()
    {
        using IServiceScope request = CreateShop(retryOnFailure: true).CreateScope();
        TestContext db = request.ServiceProvider.GetRequiredService<TestContext>();
        IJobClient jobs = request.ServiceProvider.GetRequiredService<IJobClient>();
        int attempts = 0;

        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();
            var order = new Order();
            db.Add(order);
            await db.SaveChangesAsync();
            jobs.EnqueueOnSave(db, new Ship(order.Id));
            if (++attempts == 1)
            {
                throw new TimeoutException("Both providers retry after this exception.");
            }

            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        });

        attempts.Should().Be(2);
        (await CreateStore(Clock).QueryAsync(new JobQuery())).Items.Should().ContainSingle();
    }

    [Fact]
    public async Task EnqueueOnSaveShouldSupportNamesAndConventionsOfTheApplication()
    {
        ServiceProvider application = database.CreateApplication(services => services
            .AddSingleton<IClock>(Clock)
            .AddDbContext<OpinionatedContext>(o => database.Configure(o, nameof(OpinionatedContext)))
            .AddJobManagement()
            .AddEntityFrameworkCoreJobStore<OpinionatedContext>());
        using IServiceScope request = application.CreateScope();
        OpinionatedContext db = request.ServiceProvider.GetRequiredService<OpinionatedContext>();

        JobId id = request.ServiceProvider.GetRequiredService<IJobClient>().EnqueueOnSave(db, new Ship(1));
        await db.SaveChangesAsync();

        (await application.GetRequiredService<IJobStore>().GetAsync(id)).State.Status.Should().Be(JobStatus.Queued);
    }

    protected override IJobStore CreateStore(IClock clock)
    {
        return database.CreateStore<TestContext>(clock);
    }

    private static async Task ProcessAllAsync(IJobEngine engine)
    {
        while (await engine.TryProcessOneAsync())
        {
            // Continue until no job is left.
        }
    }

    private async Task RunOneJobAsync(IJobStore store, Job job, Job expectedFirst = null)
    {
        var request = new DequeueJobRequest { WorkerId = "w", Statuses = [JobStatus.Queued] };
        await store.CreateAsync(job);
        if (expectedFirst is not null)
        {
            (await store.DequeueAsync(request)).Job.Id.Should().Be(expectedFirst.Id);
        }

        DequeueJobResult taken = await store.DequeueAsync(request);
        Job running = job.TransitionTo(JobStatus.Running, Clock.UtcNow);

        taken.Job.Id.Should().Be(job.Id);
        (await store.MarkRunningAsync(job.Id, taken.Lease.LeaseToken, running)).Should().BeTrue();
        (await store.CancelAsync(job.Id)).Should().BeTrue();
        (await store.QueryAsync(new JobQuery { CorrelationId = "corr", Statuses = [JobStatus.Cancelled] })).Items
            .Should().Contain(j => j.Id == job.Id);
    }

    private ServiceProvider CreateShop(bool retryOnFailure = false)
    {
        return database.CreateApplication(services => services
            .AddSingleton<IClock>(Clock)
            .AddDbContext<TestContext>(o => database.Configure(o, nameof(TestContext), retryOnFailure))
            .AddJobManagement()
            .AddEntityFrameworkCoreJobStore<TestContext>());
    }

    private IEnumerable<IHostedService> CreateRecurringApplication(ConcurrentQueue<JobId> runs)
    {
        return database.CreateApplication(services => services
                .AddLogging()
                .AddSingleton(runs)
                .AddDbContext<TestContext>(o => database.Configure(o, nameof(TestContext)))
                .AddJobManagement()
                .AddEntityFrameworkCoreJobStore<TestContext>()
                .AddJobHandler<Tick, TickHandler>()
                .AddRecurringJob("tick", "* * * * * *", new Tick("tock"))
                .AddJobWorker(o => o.IdleDelay = TimeSpan.FromMilliseconds(50)))
            .GetServices<IHostedService>();
    }

    private IJobEngine CreateEngine(
        string worker,
        ConcurrentQueue<(JobId Job, string Worker)> runs,
        IClock clock = null)
    {
        return database.CreateApplication(services => services
                .AddSingleton(clock ?? new SystemClock())
                .AddDbContext<TestContext>(o => database.Configure(o, nameof(TestContext)))
                .AddJobManagement(o => o.WorkerId = worker)
                .AddEntityFrameworkCoreJobStore<TestContext>()
                .AddSingleton<IJobHandler>(new RecordingHandler(worker, runs)))
            .GetRequiredService<IJobEngine>();
    }

    private sealed record Tick(string Text);

    private sealed record Ship(int OrderId);

    /// <summary>
    ///     Uses the context of the application, which is a scoped service.
    /// </summary>
    private sealed class TickHandler(TestContext context, ConcurrentQueue<JobId> runs) : IJobHandler<Tick>
    {
        public async Task HandleAsync(Tick payload, Job job, CancellationToken cancellationToken)
        {
            Guid id = job.Id.Value;
            if (payload.Text == "tock" && await context.Set<JobRecord>().AnyAsync(j => j.Id == id, cancellationToken))
            {
                runs.Enqueue(job.Id);
            }
        }
    }

    private sealed class RecordingHandler(string worker, ConcurrentQueue<(JobId Job, string Worker)> runs)
        : IJobHandler
    {
        public const string JobType = "record";

        public string Type => JobType;

        public async Task<JobExecutionResult> HandleAsync(Job job, CancellationToken cancellationToken = default)
        {
            runs.Enqueue((job.Id, worker));
            await Task.Yield();
            return JobExecutionResult.Success();
        }
    }
}

public sealed class PostgreSqlJobStoreTests(PostgreSqlFixture database)
    : DatabaseJobStoreTests(database), IClassFixture<PostgreSqlFixture>;

public sealed class SqlServerJobStoreTests(SqlServerFixture database)
    : DatabaseJobStoreTests(database), IClassFixture<SqlServerFixture>
{
    [Fact]
    public async Task OpenTransactionsShouldNotBlockWorkersWithoutRowVersioning()
    {
        await database.SetRowVersioningAsync(enabled: false);
        try
        {
            await AJobEnqueuedOnSaveShouldAppearWhenTheTransactionIsCommitted();
        }
        finally
        {
            await database.SetRowVersioningAsync(enabled: true);
        }
    }

    /// <summary>
    ///     Databases made by Entity Framework Core use row versioning, older ones often do not. Readers and writers
    ///     then block each other, which must not end in deadlocks.
    /// </summary>
    [Fact]
    public async Task WorkersAndReadersShouldNotDeadlockWithoutRowVersioning()
    {
        await database.SetRowVersioningAsync(enabled: false);
        try
        {
            IJobStore reader = CreateStore(new SystemClock());
            Task workers = TwoWorkersShouldRunEveryJobExactlyOnce();
            while (!workers.IsCompleted)
            {
                await reader.QueryAsync(new JobQuery { CorrelationId = "none" });
                await reader.QueryAsync(new JobQuery());
            }

            await workers;
        }
        finally
        {
            await database.SetRowVersioningAsync(enabled: true);
        }
    }
}