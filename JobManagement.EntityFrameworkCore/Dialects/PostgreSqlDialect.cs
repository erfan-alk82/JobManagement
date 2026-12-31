using JobManagement.Domain.Enums;

namespace JobManagement.EntityFrameworkCore.Dialects;

/// <summary>
///     PostgreSQL: workers pass over rows that another worker is just taking (<c>SKIP LOCKED</c>).
/// </summary>
internal sealed class PostgreSqlDialect : StoreDialect
{
    /// <inheritdoc />
    public override string? ExactCollation => null;

    /// <inheritdoc />
    public override string BuildDequeueSql(DequeueColumns columns, IReadOnlyCollection<JobStatus> statuses)
    {
        return $"""
                UPDATE {columns.Table}
                SET {columns.LeaseToken} = {"{0}"}, {columns.LeaseOwner} = {"{1}"}, {columns.LeaseExpiresAt} = {"{2}"},
                    {columns.Version} = {columns.Version} + 1
                WHERE {columns.Id} = (
                    SELECT {columns.Id}
                    FROM {columns.Table}
                    WHERE {BuildReadyCondition(columns, statuses)}
                    ORDER BY {columns.Priority} DESC, {columns.ReadyAt}
                    LIMIT 1
                    FOR UPDATE SKIP LOCKED
                )
                RETURNING *
                """;
    }
}