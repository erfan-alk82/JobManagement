using Microsoft.EntityFrameworkCore;

namespace JobManagement.EntityFrameworkCore;

/// <summary>
///     Model configuration for the job table.
/// </summary>
public static class ModelBuilderExtensions
{
    private const int MaxIndexedTextLength = 450;
    private const int Unlimited = -1;

    /// <summary>
    ///     Adds the job table and its indexes to the model. Call this in <see cref="DbContext.OnModelCreating" />,
    ///     then add a migration.
    /// </summary>
    /// <remarks>
    ///     The table keeps its column types even if the application has conventions of its own, such as storing enums
    ///     as text or limiting the length of all strings.
    /// </remarks>
    /// <param name="modelBuilder">Model builder.</param>
    /// <param name="tableName">Name of the job table.</param>
    /// <param name="schema">Schema of the job table, or null for the default schema of the model.</param>
    /// <returns>The same model builder, for chaining.</returns>
    public static ModelBuilder AddJobManagement(
        this ModelBuilder modelBuilder,
        string tableName = "BackgroundJobs",
        string? schema = null)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        return modelBuilder.Entity<JobRecord>(job =>
        {
            job.ToTable(tableName, schema);

            job.HasKey(j => j.Id);
            job.Property(j => j.Id).ValueGeneratedNever().HasConversion<Guid>();
            job.Property(j => j.Type).HasMaxLength(MaxIndexedTextLength).IsUnicode();
            job.Property(j => j.Status).HasConversion<int>();
            job.Property(j => j.Priority).HasConversion<int>();
            job.Property(j => j.CorrelationId).HasMaxLength(MaxIndexedTextLength).IsUnicode();
            job.Property(j => j.Tags).HasMaxLength(Unlimited).IsUnicode();
            job.Property(j => j.CreatedAtUtc).HasConversion<DateTimeOffset>();
            job.Property(j => j.UpdatedAtUtc).HasConversion<DateTimeOffset>();
            job.Property(j => j.Document).HasMaxLength(Unlimited).IsUnicode();
            job.Property(j => j.Version).IsConcurrencyToken();
            job.Property(j => j.LeaseToken).HasConversion<Guid?>();
            job.Property(j => j.LeaseOwner).HasMaxLength(Unlimited).IsUnicode();
            job.Property(j => j.LeaseExpiresAtUtc).HasConversion<DateTimeOffset?>();

            // The name is fixed because the index filter below refers to it.
            job.Property(j => j.ReadyAtUtc)
                .HasConversion<DateTimeOffset?>()
                .HasColumnName(nameof(JobRecord.ReadyAtUtc));

            // The queue. Finished jobs are left out, so taking the next job stays fast however many are kept.
            job.HasIndex(j => new { j.Priority, j.ReadyAtUtc, j.LeaseExpiresAtUtc })
                .IsDescending(true, false, false)
                .HasFilter($"\"{nameof(JobRecord.ReadyAtUtc)}\" IS NOT NULL");

            job.HasIndex(j => new { j.CreatedAtUtc, j.Id }).IsDescending(true, false);
            job.HasIndex(j => j.CorrelationId);
        });
    }
}