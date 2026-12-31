using JobManagement.Domain.Identifiers;
using JobManagement.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace JobManagement.EntityFrameworkCore;

/// <summary>
///     Enqueues jobs together with the changes of the application.
/// </summary>
public static class JobClientExtensions
{
    /// <summary>
    ///     Adds a job to a context. It is enqueued when the changes of the context are saved, in the same transaction:
    ///     either both are stored, or neither is.
    /// </summary>
    /// <remarks>
    ///     Nothing happens until <c>SaveChanges</c> is called. If saving fails, the job stays pending in the context
    ///     like any other change: clear the change tracker or use a new context before you try again, otherwise the job
    ///     is enqueued twice. The context must use the same job table as the workers, which is not checked.
    ///     The event <c>job.enqueued</c> is not emitted, because only the application knows whether its transaction
    ///     was committed.
    /// </remarks>
    /// <typeparam name="TPayload">
    ///     Payload type. Its class name is the job type, unless it has a <see cref="JobTypeAttribute" />.
    /// </typeparam>
    /// <param name="jobs">Job client.</param>
    /// <param name="context">Context whose changes are saved together with the job.</param>
    /// <param name="payload">Payload passed to the handler.</param>
    /// <param name="options">Optional delay, priority, retry policy and more.</param>
    /// <returns>Id of the new job.</returns>
    /// <exception cref="ArgumentException">
    ///     If the payload is an instance of a derived type, or <paramref name="options" /> are inconsistent.
    /// </exception>
    /// <exception cref="InvalidOperationException">If the model of the context has no job table.</exception>
    public static JobId EnqueueOnSave<TPayload>(
        this IJobClient jobs,
        DbContext context,
        TPayload payload,
        EnqueueOptions? options = null)
        where TPayload : notnull
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(context);
        JobTable.EnsureMapped(context);

        Job job = jobs.CreateJob(payload, options);
        context.Add(JobRecord.FromJob(job));
        return job.Id;
    }
}