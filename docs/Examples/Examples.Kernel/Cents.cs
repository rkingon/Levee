using System.Text.Json;
using System.Text.Json.Serialization;
using Levee;

namespace Examples.Kernel;

// begin-snippet: value-object-unit
// Counted in cents wherever a contract carries it: the catalog publishes the unit once, on the type.
[JsonConverter(typeof(CentsJson))]
[ValueObject(typeof(long))]
[Unit("cent")]
public readonly record struct Cents(long Value);

internal sealed class CentsJson : JsonConverter<Cents>
{
    public override Cents Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetInt64());

    public override void Write(Utf8JsonWriter writer, Cents value, JsonSerializerOptions options) => writer.WriteNumberValue(value.Value);
}
// end-snippet
