using AwesomeAssertions;
using JobManagement.Abstractions.Persistence;
using JobManagement.DependencyInjection;
using JobManagement.EntityFrameworkCore.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JobManagement.EntityFrameworkCore.Tests;

public sealed class RegistrationTests
{
    [Fact]
    public void StoreShouldBeASingletonLikeTheEngine()
    {
        using ServiceProvider services = CreateServices<TestContext>();

        services.GetRequiredService<IJobStore>().Should().BeSameAs(services.GetRequiredService<IJobStore>());
    }

    [Fact]
    public async Task MissingJobTableShouldBeExplained()
    {
        await using ServiceProvider services = CreateServices<ContextWithoutJobs>();
        IJobStore store = services.GetRequiredService<IJobStore>();

        await FluentActions.Awaiting(() => store.DequeueAsync(new DequeueJobRequest()))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*AddJobManagement()*OnModelCreating*");
    }

    [Fact]
    public async Task UnsupportedDatabaseShouldBeExplained()
    {
        await using ServiceProvider services = CreateServices<TestContext>();
        IJobStore store = services.GetRequiredService<IJobStore>();

        await FluentActions.Awaiting(() => store.DequeueAsync(new DequeueJobRequest()))
            .Should().ThrowAsync<NotSupportedException>().WithMessage("*PostgreSQL and SQL Server*InMemory*");
    }

    [Fact]
    public async Task EnqueueOnSaveShouldExplainAMissingJobTable()
    {
        await using ServiceProvider services = CreateServices<ContextWithoutJobs>();
        using IServiceScope scope = services.CreateScope();
        ContextWithoutJobs context = scope.ServiceProvider.GetRequiredService<ContextWithoutJobs>();
        IJobClient jobs = services.GetRequiredService<IJobClient>();

        FluentActions.Invoking(() => jobs.EnqueueOnSave(context, new Ping()))
            .Should().Throw<InvalidOperationException>().WithMessage("*AddJobManagement()*OnModelCreating*");
    }

    [Fact]
    public async Task EnqueueOnSaveShouldRejectMissingArguments()
    {
        await using ServiceProvider services = CreateServices<TestContext>();
        using IServiceScope scope = services.CreateScope();
        TestContext context = scope.ServiceProvider.GetRequiredService<TestContext>();
        IJobClient jobs = services.GetRequiredService<IJobClient>();

        FluentActions.Invoking(() => ((IJobClient)null).EnqueueOnSave(context, new Ping()))
            .Should().Throw<ArgumentNullException>().WithParameterName("jobs");
        FluentActions.Invoking(() => jobs.EnqueueOnSave(null, new Ping()))
            .Should().Throw<ArgumentNullException>().WithParameterName("context");
        FluentActions.Invoking(() => jobs.EnqueueOnSave<Ping>(context, null))
            .Should().Throw<ArgumentNullException>().WithParameterName("payload");
    }

    private static ServiceProvider CreateServices<TContext>()
        where TContext : DbContext
    {
        return new ServiceCollection()
            .AddDbContext<TContext>(o => o.UseInMemoryDatabase("registration"))
            .AddJobManagement()
            .AddEntityFrameworkCoreJobStore<TContext>()
            .BuildServiceProvider(validateScopes: true);
    }

    private sealed record Ping(int Number = 1);
}