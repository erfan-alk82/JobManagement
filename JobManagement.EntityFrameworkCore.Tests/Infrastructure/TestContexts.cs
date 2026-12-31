using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace JobManagement.EntityFrameworkCore.Tests.Infrastructure;

internal sealed class TestContext(DbContextOptions<TestContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddJobManagement();
        modelBuilder.Entity<Order>().HasIndex(o => o.Number).IsUnique();
    }
}

/// <summary>
///     Data of the application. The database generates the id.
/// </summary>
internal sealed class Order
{
    public int Id { get; set; }

    public Guid Number { get; set; } = Guid.NewGuid();
}

/// <summary>
///     An application with its own names and conventions, which must not break the store.
/// </summary>
internal sealed class OpinionatedContext : DbContext
{
    public OpinionatedContext(DbContextOptions<OpinionatedContext> options)
        : base(options)
    {
        ChangeTracker.AutoDetectChangesEnabled = false;
        ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<Enum>().HaveConversion<string>();
        configurationBuilder.Properties<Guid>().HaveConversion<string>();
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToStringConverter>();
        configurationBuilder.Properties<string>().AreUnicode(false).HaveMaxLength(20);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddJobManagement("my jobs", "background");
        modelBuilder.Entity<JobRecord>(job =>
        {
            job.HasQueryFilter(j => j.CorrelationId == "of another tenant");
            job.Property(j => j.Id).HasColumnName("job_id");
            job.Property(j => j.Priority).HasColumnName("order");
            job.Property(j => j.LeaseToken).HasColumnName("lease token");
        });
    }
}

internal sealed class ContextWithoutJobs(DbContextOptions<ContextWithoutJobs> options) : DbContext(options);