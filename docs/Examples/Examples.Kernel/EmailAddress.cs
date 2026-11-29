using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Levee;

namespace Examples.Kernel;

// begin-snippet: value-object
[JsonConverter(typeof(EmailAddressJson))]
[ValueObject(typeof(string), Format = "email")]
public readonly partial record struct EmailAddress
{
    private EmailAddress(string value) => Value = value;

    public string Value { get; }

    // Only what "email" names: a dot-atom local part, at most 64 long, at a domain of labels, 254 in all.
    public static bool TryParse(string? text, out EmailAddress address)
    {
        var valid = text is { Length: <= 254 } && Mailbox().Match(text) is { Success: true } match && match.Length == text.Length
            && text.IndexOf('@') <= 64;
        address = valid ? new EmailAddress(text!.ToLowerInvariant()) : default;
        return valid;
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+(\.[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+)*@[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)+$")]
    private static partial Regex Mailbox();
}

internal sealed class EmailAddressJson : JsonConverter<EmailAddress>
{
    public override EmailAddress Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        EmailAddress.TryParse(reader.GetString(), out var address) ? address : throw new JsonException("Not an email address.");

    public override void Write(Utf8JsonWriter writer, EmailAddress value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}
// end-snippet
