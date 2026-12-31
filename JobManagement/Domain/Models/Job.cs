using JobManagement.Domain.Enums;
using JobManagement.Domain.Exceptions;
using JobManagement.Domain.Identifiers;

namespace JobManagement.Domain.Models;

/// <summary>
///     Main aggregate root representing a job in the system.
///     Persistence is intentionally not included in this package.
/// </summary>
public sealed record Job
{
    /// <summary>
    ///     Initializes a new instance of the <see cref="Job" /> class.
    /// </summary>
    /// <param name="id">Job id.</param>
    /// <param name="definition">Job definition.</param>
    /// <param name="state">Job state.</param>
    /// <exception cref="ArgumentNullException">If required parameters are null.</exception>
    public Job(JobId id, JobDefinition definition, JobState state)
    {
        Id = id;
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        State = state ?? throw new ArgumentNullException(nameof(state));
    }

    /// <summary>
    ///     Gets the job id.
    /// </summary>
    public JobId Id { get; init; }

    /// <summary>
    ///     Gets the job definition (payload, retry policy, priority, etc).
    /// </summary>
    public JobDefinition Definition { get; init; }

    /// <summary>
    ///     Gets the current job state.
    /// </summary>
    public JobState State { get; init; }

    /// <summary>
    ///     Creates a new queued job with a generated id.
    /// </summary>
    /// <returns>The queued job.</returns>
    public static Job CreateQueued(JobDefinition definition, DateTimeOffset nowUtc)
    {
        return new Job(
            JobId.New(),
            definition,
            new JobState
            {
                Status = JobStatus.Queued,
                CreatedAtUtc = nowUtc,
                UpdatedAtUtc = nowUtc,
                RunAtUtc = null,
            });
    }

    /// <summary>
    ///     Creates a new scheduled job with a generated id.
    /// </summary>
    /// <returns>The scheduled job.</returns>
    public static Job CreateScheduled(JobDefinition definition, DateTimeOffset runAtUtc, DateTimeOffset nowUtc)
    {
        return new Job(
            JobId.New(),
            definition,
            new JobState
            {
                Status = JobStatus.Scheduled,
                CreatedAtUtc = nowUtc,
                UpdatedAtUtc = nowUtc,
                RunAtUtc = runAtUtc,
            });
    }

    /// <summary>
    ///     Returns whether the job may transition to the next status. Staying in the current status is allowed.
    /// </summary>
    /// <param name="next">Next status.</param>
    /// <returns>True if the transition is allowed.</returns>
    public bool CanTransitionTo(JobStatus next)
    {
        JobStatus current = State.Status;
        return current == next || current switch
        {
            JobStatus.Scheduled => next is JobStatus.Queued or JobStatus.Cancelled or JobStatus.Paused,
            JobStatus.Queued => next is JobStatus.Running or JobStatus.Cancelled or JobStatus.Paused,
            JobStatus.Running => next is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled,
            JobStatus.Failed => next is JobStatus.Queued or JobStatus.Scheduled or JobStatus.DeadLettered,
            JobStatus.Paused => next is JobStatus.Queued or JobStatus.Scheduled or JobStatus.Cancelled,
            JobStatus.Succeeded or JobStatus.Cancelled or JobStatus.DeadLettered => false,
            _ => false,
        };
    }

    /// <summary>
    ///     Returns a copy of this job that is scheduled to run at the given time.
    /// </summary>
    /// <param name="runAtUtc">When the job becomes eligible to run (UTC).</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The scheduled job.</returns>
    /// <exception cref="JobStateTransitionException">If the job cannot be scheduled from its status.</exception>
    public Job ScheduleAt(DateTimeOffset runAtUtc, DateTimeOffset nowUtc)
    {
        Job scheduled = TransitionTo(JobStatus.Scheduled, nowUtc);
        return scheduled with
        {
            State = scheduled.State with
            {
                RunAtUtc = runAtUtc,
            },
        };
    }

    /// <summary>
    ///     Validates whether the job may transition to the next status.
    /// </summary>
    /// <param name="next">Next status.</param>
    /// <exception cref="JobStateTransitionException">If the transition is not allowed.</exception>
    public void EnsureCanTransitionTo(JobStatus next)
    {
        if (!CanTransitionTo(next))
        {
            throw new JobStateTransitionException(Id, State.Status, next);
        }
    }

    /// <summary>
    ///     Returns a copy of this job with updated state and status.
    /// </summary>
    /// <param name="nextStatus">Next status.</param>
    /// <param name="nowUtc">Current time (UTC).</param>
    /// <returns>The updated job.</returns>
    /// <exception cref="JobStateTransitionException">If the transition is not allowed.</exception>
    public Job TransitionTo(JobStatus nextStatus, DateTimeOffset nowUtc)
    {
        EnsureCanTransitionTo(nextStatus);

        JobState nextState = State with
        {
            Status = nextStatus,
            UpdatedAtUtc = nowUtc,
        };

        // If it becomes queued, clear RunAt for immediate pickup (optional design choice).
        if (nextStatus == JobStatus.Queued)
        {
            nextState = nextState with
            {
                RunAtUtc = null,
            };
        }

        return this with
        {
            State = nextState,
        };
    }
}