using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Persistence;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.Results;
using JobManagement.EntityFrameworkCore.Dialects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace JobManagement.EntityFrameworkCore;

/// <summary>
///     Durable <see cref="IJobStore" /> on Entity Framework Core. A job is taken with one atomic statement. Every other
///     change loads the row and saves it only if nobody changed it in between (<see cref="JobRecord.Version" />), so
///     it needs no transactions and works with retrying execution strategies.
/// </summary>
/// <typeparam name="TContext">Context whose model contains the job table.</typeparam>
/// <param name="scopes">Creates a scope, and with it a context, for each operation.</param>
/// <param name="clock">Clock used for scheduling and lease expiration.</param>
internal sealed class EntityFrameworkCoreJobStore<TContext>(IServiceScopeFactory scopes, IClock clock) : IJobStore
    where TContext : DbContext
{
    private const string LeaseTokenFormat = "N";

    /// <inheritdoc />
    public async Task CreateAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        TContext context = GetContext(scope);
        context.Add(JobRecord.FromJob(job));
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex)
        {
            if (await GetAsync(job.Id, cancellationToken).ConfigureAwait(false) is null)
            {
                throw;
            }

            throw new InvalidOperationException($"Job with id '{job.Id}' already exists.", ex);
        }
    }

    /// <inheritdoc />
    public async Task<Job?> GetAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        Guid id = jobId.Value;
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        JobRecord? record = await Jobs(GetContext(scope))
            .AsNoTracking()
            .SingleOrDefaultAsync(j => j.Id == id, cancellationToken)
            .ConfigureAwait(false);
        return record?.ToJob();
    }

    /// <inheritdoc />
    public async Task UpdateAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        bool updated = await TryChangeAsync(
                job.Id,
                record =>
                {
                    record.Apply(job);
                    return true;
                },
                cancellationToken)
            .ConfigureAwait(false);
        if (!updated)
        {
            throw new InvalidOperationException($"Cannot update job '{job.Id}' because it does not exist.");
        }
    }

    /// <inheritdoc />
    public async Task<PagedResult<Job>> QueryAsync(JobQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        PageCursor? after = string.IsNullOrEmpty(query.ContinuationToken)
            ? null
            : PageCursor.Parse(query.ContinuationToken);
        int pageSize = Math.Clamp(query.PageSize, 1, int.MaxValue - 1);

        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        TContext context = GetContext(scope);

        // Fetch one job more than requested to know whether another page exists.
        List<JobRecord> found = await Jobs(context)
            .AsNoTracking()
            .Matching(query, StoreDialect.For(context).ExactCollation)
            .After(after)
            .OrderByDescending(j => j.CreatedAtUtc)
            .ThenBy(j => j.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        List<JobRecord> page = found.Count > pageSize ? found.GetRange(0, pageSize) : found;

        // The position comes from the columns: a database may store times less precisely than the document.
        return new PagedResult<Job>
        {
            Items = page.ConvertAll(record => record.ToJob()),
            ContinuationToken = found.Count > pageSize
                ? new PageCursor(page[^1].CreatedAtUtc, page[^1].Id).ToString()
                : null,
        };
    }

    /// <inheritdoc />
    public async Task<DequeueJobResult> DequeueAsync(
        DequeueJobRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        TContext context = GetContext(scope);
        IEntityType jobs = context.Set<JobRecord>().EntityType;
        string sql = StoreDialect.For(context)
            .BuildDequeueSql(DequeueColumns.Resolve(context, jobs), request.Statuses ?? []);

        var token = Guid.NewGuid();
        DateTimeOffset now = UtcNow();
        DateTimeOffset expiresAt = now.Add(request.LeaseDuration);

        List<JobRecord> taken = await context.Set<JobRecord>()
            .FromSqlRaw(sql, token, request.WorkerId, expiresAt, now)
            .IgnoreQueryFilters()
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (taken.Count == 0)
        {
            return DequeueJobResult.Empty();
        }

        Job job = taken[0].ToJob();
        return DequeueJobResult.Success(
            job,
            new JobLease
            {
                JobId = job.Id,
                LeaseToken = token.ToString(LeaseTokenFormat),
                WorkerId = request.WorkerId,
                ExpiresAtUtc = expiresAt,
            });
    }

    /// <inheritdoc />
    public Task<bool> RenewLeaseAsync(
        JobId jobId,
        string leaseToken,
        TimeSpan additionalTime,
        CancellationToken cancellationToken = default)
    {
        return TryChangeLeasedAsync(
            jobId,
            leaseToken,
            record => record.ExtendLease(UtcNow().Add(additionalTime)),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> MarkRunningAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobSnapshot);
        return TryChangeLeasedAsync(jobId, leaseToken, record => record.Apply(jobSnapshot), cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> CompleteAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobSnapshot);
        return TryChangeLeasedAsync(
            jobId,
            leaseToken,
            record =>
            {
                record.Apply(jobSnapshot);
                record.ReleaseLease();
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> FailAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default)
    {
        // The snapshot already carries the outcome, so both cases save it and release the lease.
        return CompleteAsync(jobId, leaseToken, jobSnapshot, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> CancelAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        return TryTransitionAsync(jobId, _ => JobStatus.Cancelled, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> PauseAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        return TryTransitionAsync(jobId, _ => JobStatus.Paused, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> ResumeAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        // Only paused jobs can be resumed; the unchanged status makes TryTransitionAsync reject any other.
        return TryTransitionAsync(
            jobId,
            job => job.State switch
            {
                { Status: not JobStatus.Paused } => job.State.Status,
                { RunAtUtc: { } runAt } when runAt > clock.UtcNow => JobStatus.Scheduled,
                _ => JobStatus.Queued,
            },
            cancellationToken);
    }

    private static TContext GetContext(AsyncServiceScope scope)
    {
        TContext context = scope.ServiceProvider.GetRequiredService<TContext>();
        return context.Model.FindEntityType(typeof(JobRecord)) is null
            ? throw new InvalidOperationException(
                $"The job table is missing from the model of {typeof(TContext).Name}. Call " +
                $"modelBuilder.{nameof(ModelBuilderExtensions.AddJobManagement)}() in its OnModelCreating method.")
            : context;
    }

    private static IQueryable<JobRecord> Jobs(TContext context)
    {
        // Filters of the application, for example by tenant, must not hide jobs from the workers.
        return context.Set<JobRecord>().IgnoreQueryFilters();
    }

    private DateTimeOffset UtcNow()
    {
        return clock.UtcNow.ToUniversalTime();
    }

    private async Task<bool> TryChangeAsync(
        JobId jobId,
        Func<JobRecord, bool> tryChange,
        CancellationToken cancellationToken)
    {
        Guid id = jobId.Value;
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        TContext context = GetContext(scope);

        // Repeats only when someone else changed the job in between, and then decides anew whether it is allowed.
        while (true)
        {
            JobRecord? record = await Jobs(context)
                .AsTracking()
                .SingleOrDefaultAsync(j => j.Id == id, cancellationToken)
                .ConfigureAwait(false);
            if (record is null || !tryChange(record))
            {
                return false;
            }

            record.IncrementVersion();

            // The application may have turned off automatic detection.
            context.ChangeTracker.DetectChanges();
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                context.ChangeTracker.Clear();
            }
        }
    }

    private async Task<bool> TryChangeLeasedAsync(
        JobId jobId,
        string leaseToken,
        Action<JobRecord> change,
        CancellationToken cancellationToken)
    {
        return Guid.TryParseExact(leaseToken, LeaseTokenFormat, out Guid token) &&
               await TryChangeAsync(
                       jobId,
                       record =>
                       {
                           if (!record.IsLeasedWith(token, UtcNow()))
                           {
                               return false;
                           }

                           change(record);
                           return true;
                       },
                       cancellationToken)
                   .ConfigureAwait(false);
    }

    private Task<bool> TryTransitionAsync(
        JobId jobId,
        Func<Job, JobStatus> selectNext,
        CancellationToken cancellationToken)
    {
        return TryChangeAsync(
            jobId,
            record =>
            {
                Job job = record.ToJob();
                JobStatus next = selectNext(job);
                if (next == job.State.Status || !job.CanTransitionTo(next))
                {
                    return false;
                }

                record.Apply(job.TransitionTo(next, clock.UtcNow));
                record.ReleaseLease();
                return true;
            },
            cancellationToken);
    }
}