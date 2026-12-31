using DotNet.Testcontainers.Containers;
using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;
using Xunit;

namespace JobManagement.EntityFrameworkCore.Tests.Infrastructure;

/// <summary>
///     A real database server in a container, shared by the tests of one class.
/// </summary>
public abstract class DatabaseFixture : IAsyncLifetime
{
    private readonly List<ServiceProvider> _providers = [];

    protected abstract DockerContainer Container { get; }

    public async Task InitializeAsync()
    {
        await Container.StartAsync();
        await CreateDatabaseAsync<TestContext>();
        await CreateDatabaseAsync<OpinionatedContext>();
    }

    public async Task DisposeAsync()
    {
        foreach (ServiceProvider provider in _providers)
        {
            await provider.DisposeAsync();
        }

        await Container.DisposeAsync();
    }

    /// <summary>
    ///     Configures a context to use the database of that context type.
    /// </summary>
    public abstract void Configure(DbContextOptionsBuilder options, string database, bool retryOnFailure = false);

    /// <summary>
    ///     Builds the services of one application. Two of them share nothing but the database, like two processes.
    /// </summary>
    public ServiceProvider CreateApplication(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        configure(services);
        ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        lock (_providers)
        {
            _providers.Add(provider);
        }

        return provider;
    }

    internal IJobStore CreateStore<TContext>(IClock clock, bool retryOnFailure = false)
        where TContext : DbContext
    {
        return CreateApplication(services => services
                .AddSingleton(clock)
                .AddDbContext<TContext>(o => Configure(o, typeof(TContext).Name, retryOnFailure))
                .AddEntityFrameworkCoreJobStore<TContext>())
            .GetRequiredService<IJobStore>();
    }

    internal async Task DeleteAllJobsAsync()
    {
        await using TestContext context = CreateContext<TestContext>();
        await context.Set<JobRecord>().ExecuteDeleteAsync();
    }

    protected TContext CreateContext<TContext>()
        where TContext : DbContext
    {
        var options = new DbContextOptionsBuilder<TContext>();
        Configure(options, typeof(TContext).Name);
        return (TContext)Activator.CreateInstance(typeof(TContext), options.Options);
    }

    private async Task CreateDatabaseAsync<TContext>()
        where TContext : DbContext
    {
        await using TContext context = CreateContext<TContext>();
        await context.Database.EnsureCreatedAsync();
    }
}

public sealed class PostgreSqlFixture : DatabaseFixture
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    protected override DockerContainer Container => _container;

    public override void Configure(DbContextOptionsBuilder options, string database, bool retryOnFailure = false)
    {
        var connection = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = database };
        options.UseNpgsql(
            connection.ConnectionString,
            npgsql =>
            {
                if (retryOnFailure)
                {
                    npgsql.EnableRetryOnFailure();
                }
            });
    }
}

public sealed class SqlServerFixture : DatabaseFixture
{
    private readonly MsSqlContainer _container =
        new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    protected override DockerContainer Container => _container;

    public override void Configure(DbContextOptionsBuilder options, string database, bool retryOnFailure = false)
    {
        var connection = new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = database };
        options.UseSqlServer(
            connection.ConnectionString,
            sqlServer =>
            {
                if (retryOnFailure)
                {
                    sqlServer.EnableRetryOnFailure();
                }
            });
    }

    public async Task SetRowVersioningAsync(bool enabled)
    {
        await using TestContext context = CreateContext<TestContext>();
        await context.Database.ExecuteSqlRawAsync(
            enabled
                ? "ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE"
                : "ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT OFF WITH ROLLBACK IMMEDIATE");
    }
}