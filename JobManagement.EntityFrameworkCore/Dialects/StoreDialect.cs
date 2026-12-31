using JobManagement.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace JobManagement.EntityFrameworkCore.Dialects;

/// <summary>
///     The parts of the store that LINQ cannot express for every database.
/// </summary>
internal abstract class StoreDialect
{
    private static readonly PostgreSqlDialect PostgreSql = new();
    private static readonly SqlServerDialect SqlServer = new();

    /// <summary>
    ///     Gets the collation that compares text exactly, or null if the database does so by default.
    /// </summary>
    public abstract string? ExactCollation { get; }

    /// <summary>
    ///     Selects the dialect for the database of a context.
    /// </summary>
    /// <returns>The dialect.</returns>
    public static StoreDialect For(DbContext context)
    {
        return context.Database.ProviderName switch
        {
            "Npgsql.EntityFrameworkCore.PostgreSQL" => PostgreSql,
            "Microsoft.EntityFrameworkCore.SqlServer" => SqlServer,
            string other => throw new NotSupportedException(
                $"The job store supports PostgreSQL and SQL Server, not the provider '{other}'."),
            null => throw new NotSupportedException("The job store needs a relational database provider."),
        };
    }

    /// <summary>
    ///     Builds the statement that leases the next job and returns its row, as one atomic step.
    ///     Parameters: {0} lease token, {1} lease owner, {2} end of the lease, {3} current time.
    /// </summary>
    /// <param name="columns">Names in the job table.</param>
    /// <param name="statuses">Statuses to choose from; empty for all.</param>
    /// <returns>The SQL statement.</returns>
    public abstract string BuildDequeueSql(DequeueColumns columns, IReadOnlyCollection<JobStatus> statuses);

    /// <summary>
    ///     Builds the condition for jobs that a worker may take now.
    /// </summary>
    /// <returns>The SQL condition.</returns>
    protected static string BuildReadyCondition(DequeueColumns columns, IReadOnlyCollection<JobStatus> statuses)
    {
        string condition = $"{columns.ReadyAt} <= {{3}} " +
                           $"AND ({columns.LeaseExpiresAt} IS NULL OR {columns.LeaseExpiresAt} <= {{3}})";
        if (statuses.Count == 0)
        {
            return condition;
        }

        IEnumerable<string> values = statuses.Select(s => ((int)s).ToString(CultureInfo.InvariantCulture));
        return $"{condition} AND {columns.Status} IN ({string.Join(", ", values)})";
    }
}