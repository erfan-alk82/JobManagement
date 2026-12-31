using JobManagement.Abstractions.Persistence;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.Results;

namespace JobManagement.Tests.Infrastructure;

/// <summary>
///     A store written before TryCreateAsync existed: it implements only the required members. Inserts can be
///     held until several callers reached them, and the store can be taken down.
/// </summary>
internal sealed class RacingStore(IJobStore inner) : IJobStore
{
    private int _rejectedInserts;

    public Barrier InsertTogether { get; set; }

    public bool IsDown { get; set; }

    public int RejectedInserts => _rejectedInserts;

    public async Task CreateAsync(Job job, CancellationToken cancellationToken = default)
    {
        if (IsDown)
        {
            throw new TimeoutException("store is down");
        }

        InsertTogether?.SignalAndWait(TimeSpan.FromSeconds(10), cancellationToken);
        try
        {
            await inner.CreateAsync(job, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            Interlocked.Increment(ref _rejectedInserts);
            throw;
        }
    }

    public Task<Job> GetAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        return inner.GetAsync(jobId, cancellationToken);
    }

    public Task UpdateAsync(Job job, CancellationToken cancellationToken = default)
    {
        return inner.UpdateAsync(job, cancellationToken);
    }

    public Task<PagedResult<Job>> QueryAsync(JobQuery query, CancellationToken cancellationToken = default)
    {
        return inner.QueryAsync(query, cancellationToken);
    }

    public Task<DequeueJobResult> DequeueAsync(DequeueJobRequest request, CancellationToken cancellationToken = default)
    {
        return inner.DequeueAsync(request, cancellationToken);
    }

    public Task<bool> RenewLeaseAsync(
        JobId jobId,
        string leaseToken,
        TimeSpan additionalTime,
        CancellationToken cancellationToken = default)
    {
        return inner.RenewLeaseAsync(jobId, leaseToken, additionalTime, cancellationToken);
    }

    public Task<bool> CompleteAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default)
    {
        return inner.CompleteAsync(jobId, leaseToken, jobSnapshot, cancellationToken);
    }

    public Task<bool> FailAsync(
        JobId jobId,
        string leaseToken,
        Job jobSnapshot,
        CancellationToken cancellationToken = default)
    {
        return inner.FailAsync(jobId, leaseToken, jobSnapshot, cancellationToken);
    }

    public Task<bool> CancelAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        return inner.CancelAsync(jobId, cancellationToken);
    }
}