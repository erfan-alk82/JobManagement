using JobManagement.Abstractions.Clock;
using JobManagement.Abstractions.Execution;
using JobManagement.Abstractions.Handlers;
using JobManagement.Abstractions.Persistence;
using JobManagement.Abstractions.Telemetry;
using JobManagement.Domain.Enums;
using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using JobManagement.Domain.Requests;
using JobManagement.Domain.Results;
using JobManagement.Domain.ValueObjects;
using JobManagement.Execution.Exceptions;
using System.Collections.Concurrent;

namespace JobManagement.Execution;

/// <summary>
///     Default implementation of <see cref="IJobEngine" />.
///     Orchestrates enqueueing, dequeue with leasing, handler execution, retries, and state transitions.
/// </summary>
/// <remarks>
///     Execution is at-least-once: a job whose worker dies is picked up again once its lease expires,
///     so handlers should be idempotent.
/// </remarks>
public sealed class JobEngine : IJobEngine
{
    private readonly IClock _clock;
    private readonly IJobEventSink _events;
    private readonly IJobHandlerRegistry _handlers;
    private readonly JobEngineOptions _options;
    private readonly ConcurrentDictionary<JobId, CancellationTokenSource> _running = new();
    private readonly IJobStore _store;

    /// <summary>
    ///     Initializes a new instance of the <see cref="JobEngine" /> class.
    /// </summary>
    /// <param name="store">Persistence adapter.</param>
    /// <param name="handlers">Handler registry.</param>
    /// <param name="clock">Clock abstraction.</param>
    /// <param name="events">Telemetry sink.</param>
    /// <param name="options">Engine options.</param>
    /// <exception cref="ArgumentNullException">If required parameters are null.</exception>
    /// <exception cref="ArgumentException">If <paramref name="options" /> are inconsistent.</exception>
    public JobEngine(
        IJobStore store,
        IJobHandlerRegistry handlers,
        IClock clock,
        IJobEventSink? events = null,
        JobEngineOptions? options = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _events = events ?? new NullJobEventSink();
        _options = options ?? new JobEngineOptions();

        if (string.IsNullOrWhiteSpace(_options.WorkerId))
        {
            throw new ArgumentException("WorkerId must be provided.", nameof(options));
        }

        if (_options.DefaultLeaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentException("DefaultLeaseDuration must be positive.", nameof(options));
        }

        if (_options.LeaseRenewInterval >= _options.DefaultLeaseDuration)
        {
            throw new ArgumentException(
                "LeaseRenewInterval must be shorter than DefaultLeaseDuration, otherwise leases expire mid-job.",
                nameof(options));
        }
    }

    /// <inheritdoc />
    public async Task<EnqueueJobResult> EnqueueAsync(
        EnqueueJobRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        DateTimeOffset now = _clock.UtcNow;

        var def = new JobDefinition(request.Payload)
        {
            Priority = request.Priority,
            RetryPolicy = request.RetryPolicy ?? RetryPolicy.Default,
            AttemptTimeout = request.AttemptTimeout,
            DisplayName = request.DisplayName,
        };

        Job job = request.RunAtUtc is not null
            ? Job.CreateScheduled(def, request.RunAtUtc.Value, now)
            : Job.CreateQueued(def, now);

        Dictionary<string, string> tags = request.Tags is null
            ? []
            : new Dictionary<string, string>(request.Tags);

        job = job with
        {
            State = job.State with
            {
                CorrelationId = string.IsNullOrWhiteSpace(request.CorrelationId) ? null : request.CorrelationId,
                Tags = tags,
            },
        };

        await _store.CreateAsync(job, cancellationToken).ConfigureAwait(false);

        _events.Emit(job.Id, "job.enqueued", now, job.State.Status.ToString());

        return new EnqueueJobResult(job.Id);
    }

    /// <inheritdoc />
    public async Task<bool> CancelAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        if (!await _store.CancelAsync(jobId, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        _events.Emit(jobId, "job.cancelled", _clock.UtcNow);

        // Jobs running in other processes are stopped by their next lease renewal instead.
        if (_running.TryGetValue(jobId, out CancellationTokenSource? attempt))
        {
            await StopAttemptAsync(attempt).ConfigureAwait(false);
        }

        return true;
    }

    /// <inheritdoc />
    public async Task<bool> PauseAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        bool paused = await _store.PauseAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (paused)
        {
            _events.Emit(jobId, "job.paused", _clock.UtcNow);
        }

        return paused;
    }

    /// <inheritdoc />
    public async Task<bool> ResumeAsync(JobId jobId, CancellationToken cancellationToken = default)
    {
        bool resumed = await _store.ResumeAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (resumed)
        {
            _events.Emit(jobId, "job.resumed", _clock.UtcNow);
        }

        return resumed;
    }

    /// <inheritdoc />
    public async Task<bool> TryProcessOneAsync(CancellationToken cancellationToken = default)
    {
        DequeueJobResult dequeue = await _store.DequeueAsync(
                new DequeueJobRequest
                {
                    WorkerId = _options.WorkerId,
                    LeaseDuration = _options.DefaultLeaseDuration,
                },
                cancellationToken)
            .ConfigureAwait(false);

        if (!dequeue.Found || dequeue.Job is null || dequeue.Lease is null)
        {
            return false;
        }

        Job job = dequeue.Job;
        JobLease lease = dequeue.Lease;
        DateTimeOffset now = _clock.UtcNow;

        _events.Emit(job.Id, "job.dequeued", now, $"worker={_options.WorkerId}");

        if (job.State.Status == JobStatus.Running)
        {
            // The worker that owned this job died or lost its lease before reporting an outcome.
            await HandleFailureAsync(
                    job,
                    lease,
                    "LeaseExpired",
                    "The previous worker stopped renewing its lease before the attempt finished.")
                .ConfigureAwait(false);
            return true;
        }

        // Register the attempt before it is visible as running, so that CancelAsync can always reach it.
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _running[job.Id] = attempt;
        try
        {
            await RunAttemptAsync(StartAttempt(job, now), lease, attempt, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _running.TryRemove(KeyValuePair.Create(job.Id, attempt));
        }

        return true;
    }

    private static bool CanRetry(Job job)
    {
        RetryPolicy policy = job.Definition.RetryPolicy ?? RetryPolicy.Default;
        return job.State.AttemptCount < policy.MaxAttempts;
    }

    private static Job StartAttempt(Job job, DateTimeOffset nowUtc)
    {
        // Stores may hand out a due job that is still marked Scheduled.
        Job ready = job.State.Status == JobStatus.Scheduled ? job.TransitionTo(JobStatus.Queued, nowUtc) : job;
        Job running = ready.TransitionTo(JobStatus.Running, nowUtc);
        var attempt = JobAttempt.Start(running.State.AttemptCount + 1, nowUtc);

        return running with
        {
            State = running.State with
            {
                Attempts = [.. running.State.Attempts, attempt],
            },
        };
    }

    private static Job ReplaceLastAttempt(Job job, Func<JobAttempt, JobAttempt> replace)
    {
        IReadOnlyList<JobAttempt> attempts = job.State.Attempts;
        if (attempts.Count == 0)
        {
            return job;
        }

        return job with
        {
            State = job.State with
            {
                Attempts = [.. attempts.Take(attempts.Count - 1), replace(attempts[^1])],
            },
        };
    }

    private static DateTimeOffset AddWithoutOverflow(DateTimeOffset value, TimeSpan delay)
    {
        return delay >= DateTimeOffset.MaxValue - value ? DateTimeOffset.MaxValue : value.Add(delay);
    }

    private static async Task StopAttemptAsync(CancellationTokenSource attempt)
    {
        try
        {
            await attempt.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The attempt finished between the lookup and the cancellation; there is nothing left to stop.
        }
    }

    private async Task RunAttemptAsync(
        Job job,
        JobLease lease,
        CancellationTokenSource attempt,
        CancellationToken cancellationToken)
    {
        bool started = await _store.MarkRunningAsync(job.Id, lease.LeaseToken, job, cancellationToken)
            .ConfigureAwait(false);
        if (!started)
        {
            await HandleLostLeaseAsync(job.Id, lease).ConfigureAwait(false);
            return;
        }

        _events.Emit(job.Id, "job.running", _clock.UtcNow, $"attempt={job.State.AttemptCount}");

        JobExecutionResult result = await ExecuteHandlerAsync(job, lease, attempt, cancellationToken)
            .ConfigureAwait(false);

        if (result.Succeeded)
        {
            await HandleSuccessAsync(job, lease).ConfigureAwait(false);
        }
        else
        {
            await HandleFailureAsync(job, lease, result.Error ?? "HandlerFailure", result.ErrorDetails)
                .ConfigureAwait(false);
        }
    }

    private async Task<JobExecutionResult> ExecuteHandlerAsync(
        Job job,
        JobLease lease,
        CancellationTokenSource attempt,
        CancellationToken cancellationToken)
    {
        string payloadType = job.Definition.Payload.Type;
        if (!_handlers.TryResolve(payloadType, out IJobHandler? handler))
        {
            return JobExecutionResult.Fail("HandlerNotFound", $"No handler registered for type '{payloadType}'.");
        }

        if (attempt.IsCancellationRequested)
        {
            return JobExecutionResult.Fail("Cancelled", "Cancelled before the handler was started.");
        }

        using var timeout = new CancellationTokenSource();
        using var handlerStop = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token, timeout.Token);
        using var renewalStop = new CancellationTokenSource();

        Task renewal = RenewLeaseUntilStoppedAsync(job.Id, lease, attempt, renewalStop.Token);

        try
        {
            if (job.Definition.AttemptTimeout > TimeSpan.Zero)
            {
                timeout.CancelAfter(job.Definition.AttemptTimeout.Value);
            }

            return await handler.HandleAsync(job, handlerStop.Token).ConfigureAwait(false)
                   ?? JobExecutionResult.Fail("HandlerReturnedNull", "The handler returned null instead of a result.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return JobExecutionResult.Fail("Cancelled", "Processing cancelled by caller.");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return JobExecutionResult.Fail("Timeout", $"The attempt exceeded {job.Definition.AttemptTimeout}.");
        }
        catch (Exception ex)
        {
            return JobExecutionResult.Fail("UnhandledException", ex.ToString());
        }
        finally
        {
            await renewalStop.CancelAsync().ConfigureAwait(false);
            await renewal.ConfigureAwait(false);
        }
    }

    private async Task RenewLeaseUntilStoppedAsync(
        JobId jobId,
        JobLease lease,
        CancellationTokenSource attempt,
        CancellationToken stop)
    {
        if (_options.LeaseRenewInterval <= TimeSpan.Zero)
        {
            return;
        }

        while (true)
        {
            bool renewed;
            try
            {
                await Task.Delay(_options.LeaseRenewInterval, stop).ConfigureAwait(false);
                renewed = await _store
                    .RenewLeaseAsync(jobId, lease.LeaseToken, _options.DefaultLeaseDuration, stop)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // A transient store error is not a lost lease: keep trying until the store says otherwise.
                _events.Emit(jobId, "job.lease_renew_failed", _clock.UtcNow, ex.Message);
                continue;
            }

            if (!renewed)
            {
                _events.Emit(jobId, "job.lease_lost", _clock.UtcNow, $"worker={_options.WorkerId}");
                await StopAttemptAsync(attempt).ConfigureAwait(false);
                return;
            }

            _events.Emit(jobId, "job.lease_renewed", _clock.UtcNow, $"worker={_options.WorkerId}");
        }
    }

    // Outcomes are written without the caller's token: a shutdown must not discard a finished attempt.
    private async Task HandleSuccessAsync(Job job, JobLease lease)
    {
        DateTimeOffset now = _clock.UtcNow;
        Job finalJob = ReplaceLastAttempt(job, attempt => attempt.Succeed(now))
            .TransitionTo(JobStatus.Succeeded, now);

        bool ok = await _store.CompleteAsync(finalJob.Id, lease.LeaseToken, finalJob, CancellationToken.None)
            .ConfigureAwait(false);
        if (!ok)
        {
            await HandleLostLeaseAsync(finalJob.Id, lease).ConfigureAwait(false);
            return;
        }

        _events.Emit(finalJob.Id, "job.succeeded", now, $"attempt={finalJob.State.AttemptCount}");
    }

    private async Task HandleFailureAsync(Job job, JobLease lease, string error, string? details)
    {
        DateTimeOffset now = _clock.UtcNow;
        Job failedJob = ReplaceLastAttempt(job, attempt => attempt.Fail(now, error, details))
            .TransitionTo(JobStatus.Failed, now);
        int attempts = failedJob.State.AttemptCount;

        Job nextJob;
        string nextEvent;
        string nextDetails;
        if (!CanRetry(failedJob))
        {
            nextJob = failedJob.TransitionTo(JobStatus.DeadLettered, now);
            nextEvent = "job.deadlettered";
            nextDetails = $"attempts={attempts}";
        }
        else
        {
            RetryPolicy policy = failedJob.Definition.RetryPolicy ?? RetryPolicy.Default;
            TimeSpan delay = policy.ComputeDelay(attempts + 1);
            if (delay > TimeSpan.Zero)
            {
                DateTimeOffset runAt = AddWithoutOverflow(now, delay);
                nextJob = failedJob.ScheduleAt(runAt, now);
                nextEvent = "job.retry_scheduled";
                nextDetails = $"runAtUtc={runAt:O}";
            }
            else
            {
                nextJob = failedJob.TransitionTo(JobStatus.Queued, now);
                nextEvent = "job.retry_queued";
                nextDetails = "immediate";
            }
        }

        bool ok = await _store.FailAsync(nextJob.Id, lease.LeaseToken, nextJob, CancellationToken.None)
            .ConfigureAwait(false);
        if (!ok)
        {
            await HandleLostLeaseAsync(nextJob.Id, lease).ConfigureAwait(false);
            return;
        }

        _events.Emit(nextJob.Id, "job.failed_attempt", now, $"attempt={attempts} error={error}");
        _events.Emit(nextJob.Id, nextEvent, now, nextDetails);
    }

    private async Task HandleLostLeaseAsync(JobId jobId, JobLease lease)
    {
        Job? current = await _store.GetAsync(jobId, CancellationToken.None).ConfigureAwait(false);
        if (current?.State.Status is JobStatus.Cancelled or JobStatus.Paused)
        {
            // Someone deliberately took the job away; discarding this attempt is the expected outcome.
            return;
        }

        throw new JobLeaseLostException(jobId, lease.LeaseToken);
    }
}