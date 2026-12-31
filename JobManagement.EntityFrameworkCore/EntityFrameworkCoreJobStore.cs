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
///     Durable <see cref="IJobStore" /> on Entity Framework Core. Every change is a single conditional statement,
///     so it needs no transactions and works with retrying execution strategies.
/// </summary>
/// <typeparam name="TContext">Context whose model contains the job table.</typeparam>
/// <param name="scopes">Creates a scope, and with it a context, for each operation.</param>
/// <param name="clock">Clock used for scheduling and lease expiration.</param>
internal sealed class EntityFrameworkCoreJobStore<TContext>(IServiceScopeFactory scopes, IClock clock) : IJobStore
    where TContext : DbContext
{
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
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        JobRecord? record = await FindAsync(GetContext(scope), jobId, cancellationToken).ConfigureAwait(false);
        return record?.ToJob();
    }

    /// <inheritdoc />
    public async Task UpdateAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        IQueryable<JobRecord> target = WithId(GetContext(scope), job.Id);
        if (!await SaveAsync(target, job, releaseLease: false, cancellationToken).ConfigureAwait(false))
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
        List<JobRecord> found = await context.Set<JobRecord>()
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
                LeaseToken = FormatToken(token),
                WorkerId = request.WorkerId,
                ExpiresAtUtc = expiresAt,
            });
    }

    /// <inheritdoc />
    public async Task<bool> RenewLeaseAsync(
        JobId jobId,
        string leaseToken,
        TimeSpan additionalTime,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseToken(leaseToken, out Guid token))
        {
            return false;
        }

        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        DateTimeOffset? expiresAt = UtcNow().Add(additionalTime);
        int renewed = await WithLease(GetContext(scope), jobId, token)
            .ExecuteUpdateAsync(set => set.SetProperty(j => j.LeaseExpiresAtUtc, expiresAt), cancellationToken)
            .ConfigureAwait(false);
        return renewed > 0;
    }

    /// <inheritdoc />
    public Task<bool> MarkRunningAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default)
    {
        return SaveIfLeasedAsync(jobId, leaseToken, jobSnapshot, releaseLease: false, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> CompleteAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default)
    {
        return SaveIfLeasedAsync(jobId, leaseToken, jobSnapshot, releaseLease: true, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> FailAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default)
    {
        // The snapshot already carries the outcome, so both cases save it and release the lease.
        return SaveIfLeasedAsync(jobId, leaseToken, jobSnapshot, releaseLease: true, cancellationToken);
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

    private static string FormatToken(Guid token)
    {
        return token.ToString("N");
    }

    private static bool TryParseToken(string leaseToken, out Guid token)
    {
        return Guid.TryParseExact(leaseToken, "N", out token);
    }

    private static IQueryable<JobRecord> WithId(TContext context, JobId jobId)
    {
        Guid id = jobId.Value;
        return context.Set<JobRecord>().Where(j => j.Id == id);
    }

    private static Task<JobRecord?> FindAsync(TContext context, JobId jobId, CancellationToken cancellationToken)
    {
        return WithId(context, jobId).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
    }

    private static async Task<bool> SaveAsync(
        IQueryable<JobRecord> target,
        Job job,
        bool releaseLease,
        CancellationToken cancellationToken)
    {
        var next = JobRecord.FromJob(job);
        int saved = await target.ExecuteUpdateAsync(
                set => set
                    .SetProperty(j => j.Type, next.Type)
                    .SetProperty(j => j.Status, next.Status)
                    .SetProperty(j => j.Priority, next.Priority)
                    .SetProperty(j => j.CorrelationId, next.CorrelationId)
                    .SetProperty(j => j.Tags, next.Tags)
                    .SetProperty(j => j.CreatedAtUtc, next.CreatedAtUtc)
                    .SetProperty(j => j.UpdatedAtUtc, next.UpdatedAtUtc)
                    .SetProperty(j => j.ReadyAtUtc, next.ReadyAtUtc)
                    .SetProperty(j => j.Document, next.Document)
                    .SetProperty(j => j.Version, j => j.Version + 1)
                    .SetProperty(j => j.LeaseToken, j => releaseLease ? null : j.LeaseToken)
                    .SetProperty(j => j.LeaseOwner, j => releaseLease ? null : j.LeaseOwner)
                    .SetProperty(j => j.LeaseExpiresAtUtc, j => releaseLease ? null : j.LeaseExpiresAtUtc),
                cancellationToken)
            .ConfigureAwait(false);
        return saved > 0;
    }

    private DateTimeOffset UtcNow()
    {
        return clock.UtcNow.ToUniversalTime();
    }

    private IQueryable<JobRecord> WithLease(TContext context, JobId jobId, Guid token)
    {
        DateTimeOffset now = UtcNow();
        return WithId(context, jobId).Where(j => j.LeaseToken == token && j.LeaseExpiresAtUtc > now);
    }

    private async Task<bool> SaveIfLeasedAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        bool releaseLease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobSnapshot);
        if (!TryParseToken(leaseToken, out Guid token))
        {
            return false;
        }

        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        IQueryable<JobRecord> target = WithLease(GetContext(scope), jobId, token);
        return await SaveAsync(target, jobSnapshot, releaseLease, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> TryTransitionAsync(
        JobId jobId,
        Func<Job, JobStatus> selectNext,
        CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        TContext context = GetContext(scope);

        // Repeats only when someone else changed the job in between, which decides anew whether it is allowed.
        while (true)
        {
            JobRecord? current = await FindAsync(context, jobId, cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                return false;
            }

            Job job = current.ToJob();
            JobStatus next = selectNext(job);
            if (next == job.State.Status || !job.CanTransitionTo(next))
            {
                return false;
            }

            int version = current.Version;
            IQueryable<JobRecord> target = WithId(context, jobId).Where(j => j.Version == version);
            Job changed = job.TransitionTo(next, clock.UtcNow);
            if (await SaveAsync(target, changed, releaseLease: true, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }
        }
    }
}