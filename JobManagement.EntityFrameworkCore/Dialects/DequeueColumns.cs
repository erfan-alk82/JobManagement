using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace JobManagement.EntityFrameworkCore.Dialects;

/// <summary>
///     Quoted table and column names of the job table, as configured in the model of the application.
/// </summary>
internal sealed record DequeueColumns
{
    private DequeueColumns(ISqlGenerationHelper sql, IEntityType jobs)
    {
        string table = jobs.GetTableName()
                       ?? throw new InvalidOperationException("The job entity must be mapped to a table.");
        string? schema = jobs.GetSchema();
        var storeObject = StoreObjectIdentifier.Table(table, schema);

        Table = sql.DelimitIdentifier(table, schema);
        Id = Quote(nameof(JobRecord.Id));
        Status = Quote(nameof(JobRecord.Status));
        Priority = Quote(nameof(JobRecord.Priority));
        ReadyAt = Quote(nameof(JobRecord.ReadyAtUtc));
        Version = Quote(nameof(JobRecord.Version));
        LeaseToken = Quote(nameof(JobRecord.LeaseToken));
        LeaseOwner = Quote(nameof(JobRecord.LeaseOwner));
        LeaseExpiresAt = Quote(nameof(JobRecord.LeaseExpiresAtUtc));

        string Quote(string property)
        {
            string? column = jobs.FindProperty(property)?.GetColumnName(storeObject);
            return sql.DelimitIdentifier(
                column ?? throw new InvalidOperationException($"The property '{property}' is not mapped to a column."));
        }
    }

    /// <summary>
    ///     Gets the name of the table, with its schema.
    /// </summary>
    public string Table { get; }

    /// <summary>
    ///     Gets the name of the id column.
    /// </summary>
    public string Id { get; }

    /// <summary>
    ///     Gets the name of the status column.
    /// </summary>
    public string Status { get; }

    /// <summary>
    ///     Gets the name of the priority column.
    /// </summary>
    public string Priority { get; }

    /// <summary>
    ///     Gets the name of the column with the time a job is ready.
    /// </summary>
    public string ReadyAt { get; }

    /// <summary>
    ///     Gets the name of the version column.
    /// </summary>
    public string Version { get; }

    /// <summary>
    ///     Gets the name of the lease token column.
    /// </summary>
    public string LeaseToken { get; }

    /// <summary>
    ///     Gets the name of the lease owner column.
    /// </summary>
    public string LeaseOwner { get; }

    /// <summary>
    ///     Gets the name of the column with the end of the lease.
    /// </summary>
    public string LeaseExpiresAt { get; }

    /// <summary>
    ///     Reads the names from the model of a context.
    /// </summary>
    /// <returns>The quoted names.</returns>
    public static DequeueColumns Resolve(DbContext context, IEntityType jobs)
    {
        return new DequeueColumns(context.GetService<ISqlGenerationHelper>(), jobs);
    }
}