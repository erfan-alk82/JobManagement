using System.Text.Json;

namespace JobManagement.Abstractions.Serialization;

/// <summary>
///     Default <see cref="IJobPayloadSerializer" /> based on System.Text.Json with web defaults
///     (camelCase names, case-insensitive reads).
/// </summary>
/// <param name="options">Optional serializer options.</param>
public sealed class JsonJobPayloadSerializer(JsonSerializerOptions options = null) : IJobPayloadSerializer
{
    private readonly JsonSerializerOptions _options = options ?? JsonSerializerOptions.Web;

    /// <inheritdoc />
    public string Serialize<T>(T value)
    {
        return JsonSerializer.Serialize(value, _options);
    }

    /// <inheritdoc />
    public T Deserialize<T>(string body)
    {
        return JsonSerializer.Deserialize<T>(body, _options);
    }
}