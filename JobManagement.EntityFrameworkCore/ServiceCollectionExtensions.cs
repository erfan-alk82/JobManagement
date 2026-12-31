using JobManagement.Abstractions.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobManagement.EntityFrameworkCore;

/// <summary>
///     Dependency injection extensions for the Entity Framework Core store.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    ///     Registers a durable <see cref="IJobStore" /> that keeps jobs in the database of
    ///     <typeparamref name="TContext" />. PostgreSQL and SQL Server are supported.
    /// </summary>
    /// <remarks>
    ///     Register the context as usual, for example with <c>AddDbContext</c>, and call
    ///     <see cref="ModelBuilderExtensions.AddJobManagement" /> in its <c>OnModelCreating</c>. Each operation uses a
    ///     context of its own.
    /// </remarks>
    /// <typeparam name="TContext">Context whose model contains the job table.</typeparam>
    /// <param name="services">Service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddEntityFrameworkCoreJobStore<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddSingleton<IJobStore, EntityFrameworkCoreJobStore<TContext>>();
    }
}