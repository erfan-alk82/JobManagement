using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Persistence;
using JobManagement.Abstractions.Serialization;
using JobManagement.Abstractions.Telemetry;
using JobManagement.Domain.Requests;
using JobManagement.Execution;
using JobManagement.Hosting;
using JobManagement.Scheduling;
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
    ///     Registers JobManagement core services (client, engine, clock, telemetry, serializer, handler registry).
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
        services.TryAddSingleton<IJobClient, JobClient>();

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
    ///     Registers the handler for jobs with a payload of type <typeparamref name="TPayload" />. Every attempt gets
    ///     its own dependency injection scope, so the handler can use scoped services such as a <c>DbContext</c>.
    /// </summary>
    /// <typeparam name="TPayload">Payload type. See <see cref="JobTypeAttribute" /> for its job type.</typeparam>
    /// <typeparam name="THandler">Handler type. Registered as scoped unless it already is registered.</typeparam>
    /// <param name="services">Service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="ArgumentException">If the job type already has another handler.</exception>
    public static IServiceCollection AddJobHandler<TPayload, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        this IServiceCollection services)
        where TPayload : notnull
        where THandler : class, IJobHandler<TPayload>
    {
        ArgumentNullException.ThrowIfNull(services);

        var added = new HandlerRegistration(TypedPayload.GetJobType<TPayload>(), typeof(TPayload), typeof(THandler));
        HandlerRegistration? existing = FindInstances<HandlerRegistration>(services)
            .FirstOrDefault(r => string.Equals(r.JobType, added.JobType, StringComparison.OrdinalIgnoreCase));
        if (existing == added)
        {
            return services;
        }

        if (existing is not null)
        {
            throw new ArgumentException(
                $"'{typeof(THandler)}' cannot handle the job type '{added.JobType}': '{existing.Handler}' already " +
                $"handles it for the payload '{existing.Payload}'. Use [JobType] to tell payloads apart.");
        }

        services.AddSingleton(added);
        services.TryAddScoped<THandler>();
        services.AddSingleton<IJobHandler, ScopedJobHandler<TPayload, THandler>>();
        return services;
    }

    /// <summary>
    ///     Enqueues a job on a schedule. Register it in every process that should keep the schedule running: each run
    ///     is still enqueued only once, as long as the processes share a store.
    /// </summary>
    /// <typeparam name="TPayload">Payload type.</typeparam>
    /// <param name="services">Service collection.</param>
    /// <param name="name">Unique name. Runs get the tag <c>recurring-job</c> with this value.</param>
    /// <param name="cron">
    ///     Cron expression: minute, hour, day of month, month, day of week. Seconds can be added in front.
    /// </param>
    /// <param name="payload">Payload every run is enqueued with.</param>
    /// <param name="configure">Optional time zone, catch-up window, priority and more.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="ArgumentException">
    ///     If the name is empty or taken, or the cron expression or the options are not valid.
    /// </exception>
    public static IServiceCollection AddRecurringJob<TPayload>(
        this IServiceCollection services,
        string name,
        string cron,
        TPayload payload,
        Action<RecurringJobOptions>? configure = null)
        where TPayload : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(cron);
        TypedPayload.EnsureExactType(payload);
        _ = TypedPayload.GetJobType<TPayload>();

        if (FindInstances<RecurringJob>(services).Any(j => j.Name == name))
        {
            throw new ArgumentException($"A recurring job named '{name}' is already registered.", nameof(name));
        }

        var options = new RecurringJobOptions();
        configure?.Invoke(options);
        if (options.TimeZone is null || options.CatchUpWindow < TimeSpan.Zero)
        {
            throw new ArgumentException("TimeZone is required and CatchUpWindow cannot be negative.", nameof(configure));
        }

        services.AddSingleton(new RecurringJob(name, cron, options, CreateRequest));
        services.AddHostedService<RecurringJobScheduler>();
        return services;

        EnqueueJobRequest CreateRequest(IJobPayloadSerializer serializer)
        {
            return new EnqueueJobRequest(TypedPayload.Create(payload, serializer))
            {
                Priority = options.Priority,
                RetryPolicy = options.RetryPolicy,
                AttemptTimeout = options.AttemptTimeout,
                DisplayName = name,
                Tags = new Dictionary<string, string> { ["recurring-job"] = name },
            };
        }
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

    private static IEnumerable<T> FindInstances<T>(IServiceCollection services)
        where T : class
    {
        return services
            .Where(d => !d.IsKeyedService && d.ServiceType == typeof(T))
            .Select(d => d.ImplementationInstance)
            .OfType<T>();
    }

    private sealed record HandlerRegistration(string JobType, Type Payload, Type Handler);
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