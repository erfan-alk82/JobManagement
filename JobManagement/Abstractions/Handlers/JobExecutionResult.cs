namespace JobManagement.Abstractions.Handlers;

/// <summary>
///     Represents the outcome of a job handler execution.
/// </summary>
public sealed record JobExecutionResult
{
    /// <summary>
    ///     Gets a value indicating whether the execution succeeded.
    /// </summary>
    public bool Succeeded { get; init; }

    /// <summary>
    ///     Gets the optional error message for failures.
    /// </summary>
    public string? Error { get; init; }

    /// <summary>
    ///     Gets the optional error details (stack trace, etc).
    /// </summary>
    public string? ErrorDetails { get; init; }

    /// <summary>
    ///     Creates a success result.
    /// </summary>
    /// <returns>The success result.</returns>
    public static JobExecutionResult Success()
    {
        return new JobExecutionResult
        {
            Succeeded = true,
        };
    }

    /// <summary>
    ///     Creates a failure result.
    /// </summary>
    /// <returns>The failure result.</returns>
    public static JobExecutionResult Fail(string error, string? details = null)
    {
        return new JobExecutionResult
        {
            Succeeded = false,
            Error = error,
            ErrorDetails = details,
        };
    }
}