using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Persistence;
using JobManagement.Abstractions.Serialization;
using JobManagement.Abstractions.Telemetry;
using JobManagement.Execution;
using JobManagement.Hosting;
using JobManagement.Stores.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Diagnostics.CodeAnalysis;

namespace JobManagement.DependencyInjection;

/// <summary>
///     Dependency injection extensions for JobManagement.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    ///     Registers JobManagement core services (engine, clock, telemetry, serializer, handler registry).
    ///     You must also register an <see cref="IJobStore" /> (e.g. via <see cref="AddInMemoryJobStore" />).
    ///     Services you registered before this call are kept.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configure">Optional engine options configuration.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddJobManagement(
        this IServiceCollection services,
        Action<JobEngineOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new JobEngineOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);

        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton<IJobEventSink, NullJobEventSink>();
        services.TryAddSingleton<IJobPayloadSerializer>(_ => new JsonJobPayloadSerializer());
        services.TryAddSingleton<IJobHandlerRegistry>(sp =>
            new InMemoryJobHandlerRegistry(sp.GetServices<IJobHandler>()));
        services.TryAddSingleton<IJobEngine, JobEngine>();

        return services;
    }

    /// <summary>
    ///     Registers the in-memory store as <see cref="IJobStore" />.
    ///     Intended for demos/tests; not production multi-node persistence.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configure">Optional store options configuration.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddInMemoryJobStore(
        this IServiceCollection services,
        Action<InMemoryJobStoreOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new InMemoryJobStoreOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);

        services.AddSingleton<IJobStore>(sp =>
            new InMemoryJobStore(
                sp.GetRequiredService<IClock>(),
                sp.GetRequiredService<InMemoryJobStoreOptions>()));

        return services;
    }

    /// <summary>
    ///     Registers a job handler implementation as a singleton.
    /// </summary>
    /// <typeparam name="THandler">Handler type.</typeparam>
    /// <param name="services">Service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddJobHandler<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        this IServiceCollection services)
        where THandler : class, IJobHandler
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IJobHandler, THandler>();
        return services;
    }

    /// <summary>
    ///     Adds the background worker that continuously processes jobs.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configure">Optional worker options configuration.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddJobWorker(
        this IServiceCollection services,
        Action<JobWorkerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new JobWorkerOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);
        services.AddHostedService<JobWorker>();

        return services;
    }
}

/// <summary>
///     Dependency injection extensions for JobManagement logging.
/// </summary>
public static class JobManagementLoggingExtensions
{
    /// <summary>
    ///     Registers a logger-backed <see cref="IJobEventSink" /> that prints engine events.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddJobManagementLogging(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IJobEventSink, LoggingJobEventSink>();
        return services;
    }
}