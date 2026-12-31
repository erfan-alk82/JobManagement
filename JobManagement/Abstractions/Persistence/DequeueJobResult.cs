using JobManagement.Domain.Models;
using System.Diagnostics.CodeAnalysis;

namespace JobManagement.Abstractions.Persistence;

/// <summary>
///     Represents the result of a dequeue operation.
/// </summary>
public sealed record DequeueJobResult
{
    /// <summary>
    ///     Gets a value indicating whether a job was dequeued successfully.
    /// </summary>
    [MemberNotNullWhen(true, nameof(Job), nameof(Lease))]
    public bool Found { get; init; }

    /// <summary>
    ///     Gets the dequeued job, if <see cref="Found" /> is true.
    /// </summary>
    public Job? Job { get; init; }

    /// <summary>
    ///     Gets the lease information for the dequeued job, if <see cref="Found" /> is true.
    /// </summary>
    public JobLease? Lease { get; init; }

    /// <summary>
    ///     Creates an empty result (no job available).
    /// </summary>
    /// <returns>The empty result.</returns>
    public static DequeueJobResult Empty()
    {
        return new DequeueJobResult
        {
            Found = false,
        };
    }

    /// <summary>
    ///     Creates a successful result.
    /// </summary>
    /// <returns>The success result.</returns>
    public static DequeueJobResult Success(Job job, JobLease lease)
    {
        return new DequeueJobResult
        {
            Found = true,
            Job = job,
            Lease = lease,
        };
    }
}