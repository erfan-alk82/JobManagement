using AwesomeAssertions;
using JobManagement.Abstractions.Serialization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace JobManagement.Tests.Unit.Abstractions;

/// <summary>
///     Partial because the JSON source generator extends the nested context.
/// </summary>
public sealed partial class JsonJobPayloadSerializerTests
{
    [Fact]
    public void DefaultsShouldWriteCamelCaseAndReadAnyCase()
    {
        var serializer = new JsonJobPayloadSerializer();

        serializer.Serialize(new Payload("a", 1)).Should().Be("""{"name":"a","count":1}""");
        serializer.Deserialize<Payload>("""{"NAME":"a","Count":1}""").Should().Be(new Payload("a", 1));
        serializer.Deserialize<Payload>("null").Should().BeNull();
    }

    [Fact]
    public void CustomOptionsWithoutAResolverShouldUseReflection()
    {
        var serializer = new JsonJobPayloadSerializer(new JsonSerializerOptions());

        string body = serializer.Serialize(new Payload("a", 1));

        body.Should().Be("""{"Name":"a","Count":1}""");
        serializer.Deserialize<Payload>(body).Should().Be(new Payload("a", 1));
    }

    [Fact]
    public void SourceGeneratedOptionsShouldBeUsedWithoutFallingBackToReflection()
    {
        var serializer = new JsonJobPayloadSerializer(PayloadContext.Default.Options);

        // Jobs queued by the default serializer must stay readable after switching to a context.
        string queued = new JsonJobPayloadSerializer().Serialize(new Payload("a", 1));
        serializer.Deserialize<Payload>(queued).Should().Be(new Payload("a", 1));
        serializer.Serialize(new Payload("a", 1)).Should().Be(queued);
        FluentActions.Invoking(() => serializer.Serialize(new Unknown(1))).Should().Throw<NotSupportedException>();
    }

    internal sealed record Payload(string Name, int Count);

    internal sealed record Unknown(int Value);

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(Payload))]
    private sealed partial class PayloadContext : JsonSerializerContext;
}