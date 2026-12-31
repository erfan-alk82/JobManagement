using JobManagement.Abstractions.Serialization;
using JobManagement.Domain.ValueObjects;
using System.Reflection;

namespace JobManagement.Execution;

/// <summary>
///     Maps payload objects to stored payloads.
/// </summary>
internal static class TypedPayload
{
    /// <summary>
    ///     Gets the job type of a payload type.
    /// </summary>
    /// <returns>The name from <see cref="JobTypeAttribute" />, otherwise the class name.</returns>
    public static string GetJobType<TPayload>()
    {
        Type type = typeof(TPayload);
        if (type.GetCustomAttribute<JobTypeAttribute>(inherit: false) is { } attribute)
        {
            return attribute.Name;
        }

        return type.IsGenericType
            ? throw new ArgumentException($"The generic payload type '{type}' needs a [JobType] attribute.")
            : type.Name;
    }

    /// <summary>
    ///     Rejects payloads whose static type differs from their real one: the serializer would drop the properties
    ///     of the derived type, and the job would go to the wrong handler.
    /// </summary>
    public static void EnsureExactType<TPayload>(TPayload payload)
        where TPayload : notnull
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.GetType() != typeof(TPayload))
        {
            throw new ArgumentException(
                $"The payload is a '{payload.GetType()}' but was passed as '{typeof(TPayload)}'. Pass its own type.",
                nameof(payload));
        }
    }

    /// <summary>
    ///     Serializes a payload object.
    /// </summary>
    /// <returns>The payload to store.</returns>
    public static JobPayload Create<TPayload>(TPayload payload, IJobPayloadSerializer serializer)
        where TPayload : notnull
    {
        EnsureExactType(payload);
        return new JobPayload(GetJobType<TPayload>(), serializer.Serialize(payload));
    }
}