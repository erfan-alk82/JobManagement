using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Persistence;
using JobManagement.Abstractions.Serialization;
using JobManagement.Abstractions.Telemetry;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Execution;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace JobManagement.Scheduling;

/// <summary>
///     Enqueues recurring jobs when they are due. It may run in any number of processes: they all derive the same
///     job id for a run, and <see cref="IJobStore.TryCreateAsync" /> lets only one of them create it.
/// </summary>
internal sealed class RecurringJobScheduler : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan ErrorDelay = TimeSpan.FromSeconds(5);

    /// <summary>
    ///     Up to this long after the last successful check, every run since then is enqueued. A slow poll or a short
    ///     store outage therefore loses nothing. After a longer gap only the latest run is made up for.
    /// </summary>
    private static readonly TimeSpan MaximumGap = TimeSpan.FromMinutes(1);

    private readonly IClock _clock;
    private readonly IJobEventSink _events;
    private readonly ILogger<RecurringJobScheduler> _logger;
    private readonly List<Entry> _entries;
    private readonly IJobStore _store;

    /// <summary>
    ///     Initializes a new instance of the <see cref="RecurringJobScheduler" /> class.
    /// </summary>
    /// <param name="jobs">Registered recurring jobs.</param>
    /// <param name="store">Persistence adapter.</param>
    /// <param name="serializer">Serializer for the payloads.</param>
    /// <param name="clock">Clock abstraction.</param>
    /// <param name="events">Telemetry sink.</param>
    /// <param name="logger">Logger.</param>
    public RecurringJobScheduler(
        IEnumerable<RecurringJob> jobs,
        IJobStore store,
        IJobPayloadSerializer serializer,
        IClock clock,
        IJobEventSink events,
        ILogger<RecurringJobScheduler> logger)
    {
        _store = store;
        _clock = clock;
        _events = events;
        _logger = logger;

        DateTimeOffset now = clock.UtcNow;
        _entries = [.. jobs.Select(job => new Entry(job, job.CreateRequest(serializer), GetStart(now, job.CatchUpWindow)))];
    }

    /// <summary>
    ///     Enqueues every run that became due since the last call.
    /// </summary>
    /// <returns>False if a run could not be enqueued. The next call tries it again.</returns>
    internal async Task<bool> EnqueueDueAsync(CancellationToken cancellationToken)
    {
        bool succeeded = true;
        foreach (Entry entry in _entries)
        {
            try
            {
                await EnqueueDueAsync(entry, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                succeeded = false;
                _logger.LogError(ex, "Recurring job {Name} could not be enqueued; trying again.", entry.Job.Name);
            }
        }

        return succeeded;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                bool succeeded = await EnqueueDueAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(succeeded ? PollInterval : ErrorDelay, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is shutting down.
        }
    }

    private static DateTimeOffset GetStart(DateTimeOffset nowUtc, TimeSpan catchUpWindow)
    {
        // TimeSpan.MaxValue is a reasonable way to ask for an unlimited window.
        return catchUpWindow >= nowUtc - DateTimeOffset.UnixEpoch ? DateTimeOffset.UnixEpoch : nowUtc - catchUpWindow;
    }

    private async Task EnqueueDueAsync(Entry entry, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _clock.UtcNow;
        if (entry.IsStarting || now - entry.CheckedUntilUtc > MaximumGap)
        {
            await CatchUpAsync(entry, now, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            foreach (DateTimeOffset occurrence in entry.Job.GetOccurrences(entry.CheckedUntilUtc, now))
            {
                await EnqueueAsync(entry, occurrence, now, cancellationToken).ConfigureAwait(false);
            }
        }

        // Only now, so that everything is tried again after an error; runs that were enqueued already keep their id.
        // This also follows a clock that was set back.
        entry.CheckedUntilUtc = now;
        entry.IsStarting = false;
    }

    /// <summary>
    ///     Makes up for the time this process was down, asleep or without its store: only the latest run counts.
    /// </summary>
    private async Task CatchUpAsync(Entry entry, DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset? latest = entry.Job.GetLatestOccurrence(entry.CheckedUntilUtc, now);
        if (latest is null)
        {
            return;
        }

        TimeSpan tolerance = entry.Job.CatchUpWindow > MaximumGap ? entry.Job.CatchUpWindow : MaximumGap;
        if (now - latest.Value > tolerance)
        {
            _logger.LogWarning("Recurring job {Name} skipped its run at {Occurrence:O}.", entry.Job.Name, latest.Value);
            return;
        }

        await EnqueueAsync(entry, latest.Value, now, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnqueueAsync(
        Entry entry,
        DateTimeOffset occurrence,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        Job job = JobFactory.Create(entry.Request, now) with
        {
            Id = entry.Job.GetJobId(occurrence),
        };
        if (await _store.TryCreateAsync(job, cancellationToken).ConfigureAwait(false))
        {
            _events.Emit(job.Id, "job.enqueued", now, $"recurring={entry.Job.Name} occurrence={occurrence:O}");
        }
    }

    private sealed class Entry(RecurringJob job, EnqueueJobRequest request, DateTimeOffset checkedUntilUtc)
    {
        public RecurringJob Job => job;

        public EnqueueJobRequest Request => request;

        public DateTimeOffset CheckedUntilUtc { get; set; } = checkedUntilUtc;

        public bool IsStarting { get; set; } = true;
    }
}