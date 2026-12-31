namespace JobManagement;

/// <summary>
///     Sets the job type of a payload. Without it the class name is used, and renaming the class would orphan
///     the jobs that are already stored.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class JobTypeAttribute : Attribute
{
    /// <summary>
    ///     Initializes a new instance of the <see cref="JobTypeAttribute" /> class.
    /// </summary>
    /// <param name="name">Job type, for example "send-email".</param>
    /// <exception cref="ArgumentException">If <paramref name="name" /> is empty.</exception>
    public JobTypeAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }

    /// <summary>
    ///     Gets the job type.
    /// </summary>
    public string Name { get; }
}