using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Levee;

namespace Examples.Kernel;

/// <summary>
/// A US taxpayer id, nine digits. Written as any value object is: what keeps it out of the audit, outcomes, events and
/// every kept hash is the [Secret] on the member that carries it, not this type.
/// </summary>
[JsonConverter(typeof(TaxIdJson))]
[ValueObject(typeof(string), Pattern = Format)]
public readonly partial record struct TaxId
{
    public const string Format = "^[0-9]{3}-?[0-9]{2}-?[0-9]{4}$";

    private readonly string _digits;

    private TaxId(string digits) => _digits = digits;

    public static bool TryParse(string? text, out TaxId id)
    {
        var valid = text is not null && Matches().Match(text) is { Success: true } match && match.Length == text.Length;
        id = valid ? new TaxId(text!.Replace("-", "", StringComparison.Ordinal)) : default;
        return valid;
    }

    public string Digits() => _digits;

    // Interpolated into a log line or an exception, it shows nothing of itself.
    public override string ToString() => "[secret]";

    [GeneratedRegex(Format)]
    private static partial Regex Matches();
}

internal sealed class TaxIdJson : JsonConverter<TaxId>
{
    public override TaxId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        TaxId.TryParse(reader.GetString(), out var id) ? id : throw new JsonException("A tax id is nine digits: 123-45-6789.");

    public override void Write(Utf8JsonWriter writer, TaxId value, JsonSerializerOptions options) => writer.WriteStringValue(value.Digits());
}
