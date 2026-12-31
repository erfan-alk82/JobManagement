using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace JobManagement.Abstractions.Serialization;

/// <summary>
///     Default <see cref="IJobPayloadSerializer" /> based on System.Text.Json with web defaults
///     (camelCase names, case-insensitive reads).
/// </summary>
/// <remarks>
///     Trimmed and native AOT apps must pass options whose <see cref="JsonSerializerOptions.TypeInfoResolver" />
///     is a source-generated <c>JsonSerializerContext</c> that knows the payload types. Create that context with
///     <see cref="JsonSerializerDefaults.Web" />, otherwise payloads written with the defaults are read as empty.
///     Platforms that keep reflection-based JSON on while trimming, such as Blazor WebAssembly, must keep the
///     payload types from being trimmed or use such a context as well.
/// </remarks>
/// <param name="options">Optional serializer options.</param>
public sealed class JsonJobPayloadSerializer(JsonSerializerOptions? options = null) : IJobPayloadSerializer
{
    private const string ReflectionIsOptIn =
        "Trimmed and AOT apps turn reflection-based JSON off by default, so this throws instead of losing data.";

    private readonly JsonSerializerOptions _options = options ?? new JsonSerializerOptions(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public string Serialize<T>(T value)
    {
        return JsonSerializer.Serialize(value, GetTypeInfo<T>());
    }

    /// <inheritdoc />
    public T? Deserialize<T>(string body)
    {
        return JsonSerializer.Deserialize(body, GetTypeInfo<T>());
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = ReflectionIsOptIn)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = ReflectionIsOptIn)]
    private JsonTypeInfo<T> GetTypeInfo<T>()
    {
        if (!_options.IsReadOnly)
        {
            _options.MakeReadOnly(populateMissingResolver: true);
        }

#if NET11_0_OR_GREATER
        return _options.GetTypeInfo<T>();
#else
        return (JsonTypeInfo<T>)_options.GetTypeInfo(typeof(T));
#endif
    }
}