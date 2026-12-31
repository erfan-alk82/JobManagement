using Microsoft.EntityFrameworkCore;

namespace JobManagement.EntityFrameworkCore.Tests.Infrastructure;

internal sealed class TestContext(DbContextOptions<TestContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddJobManagement();
    }
}

/// <summary>
///     An application with its own schema and naming rules.
/// </summary>
internal sealed class CustomNamesContext(DbContextOptions<CustomNamesContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddJobManagement("my jobs", "background");
        modelBuilder.Entity<JobRecord>(job =>
        {
            job.Property(j => j.Id).HasColumnName("job_id");
            job.Property(j => j.Priority).HasColumnName("order");
            job.Property(j => j.LeaseToken).HasColumnName("lease token");
        });
    }
}

internal sealed class ContextWithoutJobs(DbContextOptions<ContextWithoutJobs> options) : DbContext(options);