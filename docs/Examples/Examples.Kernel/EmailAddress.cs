using System.Text.Json;
using System.Text.Json.Serialization;
using Levee;

namespace Examples.Kernel;

// begin-snippet: value-object
[JsonConverter(typeof(EmailAddressJson))]
[ValueObject(typeof(string), Format = "email")]
public readonly record struct EmailAddress
{
    private EmailAddress(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse(string? text, out EmailAddress address)
    {
        var value = text?.Trim().ToLowerInvariant();
        var at = value?.IndexOf('@') ?? -1;
        var valid = value is { Length: <= 254 } && at > 0 && at == value.LastIndexOf('@') && at < value.Length - 1;
        address = valid ? new EmailAddress(value!) : default;
        return valid;
    }

    public override string ToString() => Value;
}

internal sealed class EmailAddressJson : JsonConverter<EmailAddress>
{
    public override EmailAddress Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        EmailAddress.TryParse(reader.GetString(), out var address) ? address : throw new JsonException("Not an email address.");

    public override void Write(Utf8JsonWriter writer, EmailAddress value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}
// end-snippet
