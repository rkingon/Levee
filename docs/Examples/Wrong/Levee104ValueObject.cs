// fires: LEVEE104
// role: Contracts
using System.Text.Json;
using System.Text.Json.Serialization;
using Levee;

namespace Examples.Wrong.Levee104ValueObject;

// begin-snippet: value-object-wrong
[Operation("parts.find", "member", Summary = "A part by its code.", Unscoped = true)]
public sealed record FindPart(PartCode Code) : IOperation<string>;

// Written by its own converter, but nothing says as what: every schema shows the member as anything at all.
[JsonConverter(typeof(PartCodeJson))]
public readonly record struct PartCode(string Value);
// end-snippet

internal sealed class PartCodeJson : JsonConverter<PartCode>
{
    public override PartCode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, PartCode value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}
