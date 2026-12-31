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

    private static ServiceProvider CreateServices<TContext>()
        where TContext : DbContext
    {
        return new ServiceCollection()
            .AddDbContext<TContext>(o => o.UseInMemoryDatabase("registration"))
            .AddJobManagement()
            .AddEntityFrameworkCoreJobStore<TContext>()
            .BuildServiceProvider(validateScopes: true);
    }
}