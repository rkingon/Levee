using System.Buffers;
using System.Buffers.Text;
using System.Text.Json;

namespace Levee;

/// <summary>
/// A Development token's format (<c>DevelopmentCredential</c>): compiled into Levee, which makes and reads it, and into the
/// tool, which mints one for a caller with no web to sign in through (curl, an MCP client).
/// </summary>
internal static class DevelopmentToken
{
    /// <summary>Where a Development token starts: never a JWT's (three dotted parts), so a Host's own bearer handler and this one tell them apart.</summary>
    public const string Prefix = "levee-dev.";

    private const int MaxLength = 4096;

    /// <summary>A token carrying <paramref name="values"/>, in the order given: at least one, each named once and none blank.</summary>
    public static string Make(IEnumerable<KeyValuePair<string, string>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            HashSet<string> named = new(StringComparer.Ordinal);
            foreach (var (name, value) in values)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(values));
                ArgumentException.ThrowIfNullOrWhiteSpace(value, nameof(values));
                if (!named.Add(name))
                {
                    throw new ArgumentException($"'{name}' is named twice.", nameof(values));
                }
                json.WriteString(name, value);
            }
            if (named.Count == 0)
            {
                throw new ArgumentException("A Development token carries at least one value.", nameof(values));
            }
            json.WriteEndObject();
        }
        return Prefix + Base64Url.EncodeToString(buffer.WrittenSpan);
    }

    /// <summary>
    /// The values a Development token carries, in its order; null for one that isn't (a JWT, anything malformed, a value that
    /// isn't a string, a name twice, or none at all).
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>>? Read(string? token)
    {
        if (token is null || token.Length > MaxLength || !token.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }
        try
        {
            using var json = JsonDocument.Parse(Base64Url.DecodeFromChars(token.AsSpan(Prefix.Length)));
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            List<KeyValuePair<string, string>> values = [];
            HashSet<string> named = new(StringComparer.Ordinal);
            foreach (var property in json.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() is not { } value
                    || string.IsNullOrWhiteSpace(property.Name) || string.IsNullOrWhiteSpace(value) || !named.Add(property.Name))
                {
                    return null;
                }
                values.Add(new(property.Name, value));
            }
            return values.Count == 0 ? null : values;
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return null;
        }
    }
}
