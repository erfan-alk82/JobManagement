using System.Diagnostics.CodeAnalysis;

namespace JobManagement.Abstractions.Handlers;

/// <summary>
///     Resolves handlers by payload type.
/// </summary>
public interface IJobHandlerRegistry
{
    /// <summary>
    ///     Gets all registered handlers.
    /// </summary>
    IReadOnlyCollection<IJobHandler> Handlers { get; }

    /// <summary>
    ///     Tries to resolve a handler for a given payload type.
    /// </summary>
    /// <param name="type">Payload type string.</param>
    /// <param name="handler">Resolved handler.</param>
    /// <returns>True if a handler was found.</returns>
    bool TryResolve(string type, [NotNullWhen(true)] out IJobHandler? handler);
}