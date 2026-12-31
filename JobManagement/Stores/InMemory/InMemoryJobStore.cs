using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Persistence;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.Results;
using System.Globalization;

namespace JobManagement.Stores.InMemory;

/// <summary>
///     In-memory implementation of <see cref="IJobStore" />.
///     Intended for demos, tests, and local development.
///     Not suitable for distributed or multiprocess production usage: jobs are lost when the process exits,
///     and finished jobs are kept until then.
/// </summary>
/// <remarks>
///     Initializes a new instance of the <see cref="InMemoryJobStore" /> class.
/// </remarks>
/// <param name="clock">Clock used for scheduling and lease expiration.</param>
/// <param name="options">Optional configuration options.</param>
public sealed class InMemoryJobStore(
    IClock clock,
    InMemoryJobStoreOptions? options = null) : IJobStore
{
    private readonly IClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    // Every operation takes this lock: selecting a job and leasing it must be a single atomic step.
#if NET9_0_OR_GREATER
    private readonly Lock _gate = new();
#else
    private readonly object _gate = new();
#endif
    private readonly Dictionary<JobId, Job> _jobs = [];
    private readonly Dictionary<JobId, LeaseEntry> _leases = [];
    private DateTimeOffset _lastLeaseCleanupUtc;

    /// <summary>
    ///     Gets the options this store was created with.
    /// </summary>
    public InMemoryJobStoreOptions Options { get; } = options ?? new InMemoryJobStoreOptions();

    /// <inheritdoc />
    public Task<Job?> GetAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(_jobs.GetValueOrDefault(jobId));
        }
    }

    /// <inheritdoc />
    public Task CreateAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_jobs.TryAdd(job.Id, job))
            {
                throw new InvalidOperationException($"Job with id '{job.Id}' already exists.");
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> TryCreateAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_jobs.TryAdd(job.Id, job));
        }
    }

    /// <inheritdoc />
    public Task UpdateAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_jobs.ContainsKey(job.Id))
            {
                throw new InvalidOperationException($"Cannot update job '{job.Id}' because it does not exist.");
            }

            _jobs[job.Id] = job;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<PagedResult<Job>> QueryAsync(
        JobQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();

        PageCursor? after = string.IsNullOrEmpty(query.ContinuationToken)
            ? null
            : PageCursor.Parse(query.ContinuationToken);
        int pageSize = Math.Max(1, query.PageSize);

        List<Job> snapshot;
        lock (_gate)
        {
            snapshot = [.. _jobs.Values];
        }

        // Fetch one job more than requested to know whether another page exists.
        var found = snapshot
            .Where(j => Matches(j, query) && (after is null || after.Value.IsBefore(j)))
            .OrderByDescending(j => j.State.CreatedAtUtc)
            .ThenBy(j => j.Id.Value)
            .Take(pageSize + 1L > int.MaxValue ? int.MaxValue : pageSize + 1)
            .ToList();
        List<Job> items = found.Count > pageSize ? found.GetRange(0, pageSize) : found;

        return Task.FromResult(
            new PagedResult<Job>
            {
                Items = items,
                ContinuationToken = found.Count > pageSize ? PageCursor.For(items[^1]).ToString() : null,
            });
    }

    /// <inheritdoc />
    public Task<DequeueJobResult> DequeueAsync(
        DequeueJobRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            DateTimeOffset now = _clock.UtcNow;
            CleanupExpiredLeases(now);

            Job? job = _jobs.Values
                .Where(j => IsReadyToRun(j, now) && !IsLeased(j.Id, now) && IsRequestedStatus(j, request))
                .OrderByDescending(j => j.Definition.Priority)
                .ThenBy(j => j.State.RunAtUtc ?? j.State.CreatedAtUtc)
                .FirstOrDefault();
            if (job is null)
            {
                return Task.FromResult(DequeueJobResult.Empty());
            }

            if (job.State.Status == JobStatus.Scheduled)
            {
                job = job.TransitionTo(JobStatus.Queued, now);
                _jobs[job.Id] = job;
            }

            var lease = new JobLease
            {
                JobId = job.Id,
                LeaseToken = Guid.NewGuid().ToString("N"),
                WorkerId = request.WorkerId,
                ExpiresAtUtc = now.Add(request.LeaseDuration),
            };
            _leases[job.Id] = new LeaseEntry(lease.LeaseToken, lease.ExpiresAtUtc);

            return Task.FromResult(DequeueJobResult.Success(job, lease));
        }
    }

    /// <inheritdoc />
    public Task<bool> RenewLeaseAsync(
        JobId jobId,
        string leaseToken,
        TimeSpan additionalTime,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!HoldsLease(jobId, leaseToken))
            {
                return Task.FromResult(false);
            }

            _leases[jobId] = new LeaseEntry(leaseToken, _clock.UtcNow.Add(additionalTime));
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<bool> MarkRunningAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(SaveIfLeased(jobId, leaseToken, jobSnapshot, releaseLease: false));
    }

    /// <inheritdoc />
    public Task<bool> CompleteAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(SaveIfLeased(jobId, leaseToken, jobSnapshot, releaseLease: true));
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
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(TryTransition(jobId, _ => JobStatus.Cancelled));
    }

    /// <inheritdoc />
    public Task<bool> PauseAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(TryTransition(jobId, _ => JobStatus.Paused));
    }

    /// <inheritdoc />
    public Task<bool> ResumeAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Only paused jobs can be resumed; the unchanged status makes TryTransition reject any other.
        return Task.FromResult(
            TryTransition(
                jobId,
                job => job.State switch
                {
                    { Status: not JobStatus.Paused } => job.State.Status,
                    { RunAtUtc: { } runAt } when runAt > _clock.UtcNow => JobStatus.Scheduled,
                    _ => JobStatus.Queued,
                }));
    }

    private static bool IsReadyToRun(Job job, DateTimeOffset now)
    {
        return job.State.Status switch
        {
            // A running job without an active lease was abandoned by its worker.
            JobStatus.Queued or JobStatus.Running => true,
            JobStatus.Scheduled => job.State.RunAtUtc <= now,
            JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled or JobStatus.Paused or JobStatus.DeadLettered
                => false,
            _ => false,
        };
    }

    private static bool IsRequestedStatus(Job job, DequeueJobRequest request)
    {
        return request.Statuses is not { Count: > 0 } || request.Statuses.Contains(job.State.Status);
    }

    private static bool Matches(Job job, JobQuery query)
    {
        JobState state = job.State;
        return (query.Statuses is not { Count: > 0 } || query.Statuses.Contains(state.Status)) &&
               (query.Types is not { Count: > 0 } ||
                query.Types.Contains(job.Definition.Payload.Type, StringComparer.OrdinalIgnoreCase)) &&
               (string.IsNullOrWhiteSpace(query.CorrelationId) || state.CorrelationId == query.CorrelationId) &&
               (query.CreatedFromUtc is null || state.CreatedAtUtc >= query.CreatedFromUtc) &&
               (query.CreatedToUtc is null || state.CreatedAtUtc <= query.CreatedToUtc) &&
               (query.Tags is null || query.Tags.All(tag =>
                   state.Tags.TryGetValue(tag.Key, out string? value) && value == tag.Value));
    }

    private bool TryTransition(JobId jobId, Func<Job, JobStatus> selectNext)
    {
        lock (_gate)
        {
            if (!_jobs.TryGetValue(jobId, out Job? job))
            {
                return false;
            }

            JobStatus next = selectNext(job);
            if (next == job.State.Status || !job.CanTransitionTo(next))
            {
                return false;
            }

            _jobs[jobId] = job.TransitionTo(next, _clock.UtcNow);
            _leases.Remove(jobId);
            return true;
        }
    }

    private bool SaveIfLeased(JobId jobId, string leaseToken, Job jobSnapshot, bool releaseLease)
    {
        ArgumentNullException.ThrowIfNull(jobSnapshot);

        lock (_gate)
        {
            if (!HoldsLease(jobId, leaseToken))
            {
                return false;
            }

            _jobs[jobId] = jobSnapshot;
            if (releaseLease)
            {
                _leases.Remove(jobId);
            }

            return true;
        }
    }

    private bool IsLeased(JobId jobId, DateTimeOffset now)
    {
        return _leases.TryGetValue(jobId, out LeaseEntry lease) && now < lease.ExpiresAtUtc;
    }

    private bool HoldsLease(JobId jobId, string leaseToken)
    {
        return _leases.TryGetValue(jobId, out LeaseEntry lease) &&
               string.Equals(lease.Token, leaseToken, StringComparison.Ordinal) &&
               _clock.UtcNow < lease.ExpiresAtUtc;
    }

    private void CleanupExpiredLeases(DateTimeOffset now)
    {
        if (now - _lastLeaseCleanupUtc < Options.LeaseCleanupInterval)
        {
            return;
        }

        _lastLeaseCleanupUtc = now;
        var expired = _leases.Where(l => now >= l.Value.ExpiresAtUtc).Select(l => l.Key).ToList();
        expired.ForEach(id => _leases.Remove(id));
    }

    private readonly record struct LeaseEntry(string Token, DateTimeOffset ExpiresAtUtc);

    /// <summary>
    ///     Position of the last returned job in the (created descending, id ascending) order.
    /// </summary>
    private readonly record struct PageCursor(long CreatedAtUtcTicks, Guid Id)
    {
        public static PageCursor For(Job job)
        {
            return new PageCursor(job.State.CreatedAtUtc.UtcTicks, job.Id.Value);
        }

        public static PageCursor Parse(string token)
        {
            string[] parts = token.Split('_');
            if (parts.Length == 2 &&
                long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) &&
                Guid.TryParseExact(parts[1], "N", out Guid id))
            {
                return new PageCursor(ticks, id);
            }

            throw new ArgumentException("The continuation token is not valid for this store.", nameof(token));
        }

        public bool IsBefore(Job job)
        {
            long ticks = job.State.CreatedAtUtc.UtcTicks;
            return ticks < CreatedAtUtcTicks || (ticks == CreatedAtUtcTicks && job.Id.Value.CompareTo(Id) > 0);
        }

        public override string ToString()
        {
            return string.Create(CultureInfo.InvariantCulture, $"{CreatedAtUtcTicks}_{Id:N}");
        }
    }
}