using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Levee;

namespace Examples.Kernel;

// begin-snippet: value-object-pattern
[JsonConverter(typeof(SerialNumberJson))]
[ValueObject(typeof(string), Pattern = Format)]
public readonly partial record struct SerialNumber
{
    // One pattern: what every schema shows and what the converter holds a value to.
    public const string Format = "^[A-Z]{3}-[0-9]{6}$";

    private SerialNumber(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse(string? text, out SerialNumber serial)
    {
        // The whole string, as a schema's pattern reads it: .NET's $ also matches before a final newline.
        var valid = text is not null && Matches().Match(text) is { Success: true } match && match.Length == text.Length;
        serial = valid ? new SerialNumber(text!) : default;
        return valid;
    }

    public override string ToString() => Value;

    [GeneratedRegex(Format)]
    private static partial Regex Matches();
}

internal sealed class SerialNumberJson : JsonConverter<SerialNumber>
{
    public override SerialNumber Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        SerialNumber.TryParse(reader.GetString(), out var serial)
            ? serial
            : throw new JsonException("A serial number is three capitals, a dash and six digits: ABC-123456.");

    public override void Write(Utf8JsonWriter writer, SerialNumber value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}
// end-snippet
