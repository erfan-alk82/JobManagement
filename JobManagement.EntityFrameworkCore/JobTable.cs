using Microsoft.EntityFrameworkCore;

namespace JobManagement.EntityFrameworkCore;

/// <summary>
///     Checks the setup of the application.
/// </summary>
internal static class JobTable
{
    /// <summary>
    ///     Explains what to do if the model of a context has no job table.
    /// </summary>
    /// <param name="context">Context of the application.</param>
    public static void EnsureMapped(DbContext context)
    {
        if (context.Model.FindEntityType(typeof(JobRecord)) is null)
        {
            throw new InvalidOperationException(
                $"The job table is missing from the model of {context.GetType().Name}. Call " +
                $"modelBuilder.{nameof(ModelBuilderExtensions.AddJobManagement)}() in its OnModelCreating method.");
        }
    }
}