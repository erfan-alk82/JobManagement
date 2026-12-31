using JobManagement.Domain.Requests;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics.CodeAnalysis;

namespace JobManagement.EntityFrameworkCore;

/// <summary>
///     Translates a <see cref="JobQuery" /> to conditions on the job table.
/// </summary>
internal static class JobRecordQueries
{
    /// <summary>
    ///     Keeps the jobs that match every filter of the query.
    /// </summary>
    /// <returns>The filtered jobs.</returns>
    [SuppressMessage("Globalization", "CA1304", Justification = "Runs in the database, which knows no culture.")]
    [SuppressMessage("Globalization", "CA1311", Justification = "Runs in the database, which knows no culture.")]
    public static IQueryable<JobRecord> Matching(
        this IQueryable<JobRecord> jobs,
        JobQuery query,
        string? exactCollation)
    {
        if (query.Statuses is { Count: > 0 } statuses)
        {
            jobs = jobs.Where(j => statuses.Contains(j.Status));
        }

        if (query.Types is { Count: > 0 })
        {
            List<string> types = [.. query.Types.Select(t => t.ToUpperInvariant())];
            jobs = jobs.Where(j => types.Contains(j.Type.ToUpper()));
        }

        if (query.CreatedFromUtc is { } from)
        {
            DateTimeOffset fromUtc = from.ToUniversalTime();
            jobs = jobs.Where(j => j.CreatedAtUtc >= fromUtc);
        }

        if (query.CreatedToUtc is { } to)
        {
            DateTimeOffset toUtc = to.ToUniversalTime();
            jobs = jobs.Where(j => j.CreatedAtUtc <= toUtc);
        }

        if (!string.IsNullOrWhiteSpace(query.CorrelationId))
        {
            jobs = jobs.WithCorrelationId(query.CorrelationId, exactCollation);
        }

        return (query.Tags ?? new Dictionary<string, string>())
            .Select(JobTags.EncodeFilter)
            .Aggregate(jobs, (current, tag) => current.WithTag(tag, exactCollation));
    }

    /// <summary>
    ///     Keeps the jobs that come after the given position.
    /// </summary>
    /// <returns>The filtered jobs.</returns>
    public static IQueryable<JobRecord> After(this IQueryable<JobRecord> jobs, PageCursor? cursor)
    {
        if (cursor is null)
        {
            return jobs;
        }

        (DateTimeOffset createdAt, Guid id) = cursor;
        return jobs.Where(j => j.CreatedAtUtc < createdAt || (j.CreatedAtUtc == createdAt && j.Id.CompareTo(id) > 0));
    }

    private static IQueryable<JobRecord> WithCorrelationId(
        this IQueryable<JobRecord> jobs,
        string correlationId,
        string? exactCollation)
    {
        // The first condition can use the index, the second one makes the match exact. SQL Server ignores spaces at
        // the end, so both sides get another end.
        string exactMatch = correlationId + "|";
        IQueryable<JobRecord> matches = jobs.Where(j => j.CorrelationId == correlationId);
        return exactCollation is null
            ? matches
            : matches.Where(j => EF.Functions.Collate(j.CorrelationId + "|", exactCollation) == exactMatch);
    }

    private static IQueryable<JobRecord> WithTag(
        this IQueryable<JobRecord> jobs,
        string tag,
        string? exactCollation)
    {
        return exactCollation is null
            ? jobs.Where(j => j.Tags!.Contains(tag))
            : jobs.Where(j => j.Tags != null && EF.Functions.Collate(j.Tags, exactCollation).Contains(tag));
    }
}