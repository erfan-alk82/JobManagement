using JobManagement.Domain.Enums;

namespace JobManagement.EntityFrameworkCore.Dialects;

/// <summary>
///     SQL Server: workers pass over rows that another worker is just taking (<c>READPAST</c>).
/// </summary>
internal sealed class SqlServerDialect : StoreDialect
{
    /// <inheritdoc />
    /// <remarks>Most SQL Server databases ignore case by default.</remarks>
    public override string? ExactCollation => "Latin1_General_100_BIN2";

    /// <inheritdoc />
    public override string BuildDequeueSql(DequeueColumns columns, IReadOnlyCollection<JobStatus> statuses)
    {
        return $"""
                WITH next_job AS (
                    SELECT TOP (1) *
                    FROM {columns.Table} WITH (UPDLOCK, READPAST, ROWLOCK)
                    WHERE {BuildReadyCondition(columns, statuses)}
                    ORDER BY {columns.Priority} DESC, {columns.ReadyAt}
                )
                UPDATE next_job
                SET {columns.LeaseToken} = {"{0}"}, {columns.LeaseOwner} = {"{1}"}, {columns.LeaseExpiresAt} = {"{2}"},
                    {columns.Version} = {columns.Version} + 1
                OUTPUT inserted.*
                """;
    }
}