using System.Text.Json;

namespace Levee;

public sealed partial class Dispatcher
{
    /// <summary>
    /// Where it was asked (its scope's kind), and the input as the wire carried it (as it was received, or written once from
    /// a typed send), its objects' members in one order (a dictionary's entries in any order are the same input; a member
    /// sent twice was refused as it was read), its arrays' as they are: what a key's repeat is compared by. Never read and
    /// written again, so a converter that writes something new each time can't make a repeat another request.
    /// </summary>
    // byValue: each number written by its value, whoever wrote it (a value object's own converter), as the canonical form's are.
    // keyed: the run's keyed hash, in place of SHA-256, where what's hashed holds a secret.
    internal static byte[] Hash(WorkScope scope, JsonElement input, bool byValue = false, Func<byte[], byte[]>? keyed = null)
    {
        // From the element, not a JsonObject: members that differ only in case ("ABC", "abc") are two members on the wire.
        void Write(Utf8JsonWriter writer, JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var member in element.EnumerateObject().OrderBy(m => m.Name, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(member.Name);
                        Write(writer, member.Value);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var item in element.EnumerateArray())
                    {
                        Write(writer, item);
                    }
                    writer.WriteEndArray();
                    break;
                case JsonValueKind.Number when byValue:
                    writer.WriteRawValue(element.TryGetDecimal(out var number)
                        ? number == 0 ? "0" : number.ToString("G29", System.Globalization.CultureInfo.InvariantCulture)
                        : element.GetDouble() is var real && real == 0 ? "0" : element.GetDouble().ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                    break;
                default:
                    element.WriteTo(writer);
                    break;
            }
        }
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            // Where it was asked, by kind: a platform's and an unscoped request share an empty scope key, and aren't one request.
            writer.WriteStartArray();
            writer.WriteStringValue(scope.Kind);
            // Its parent's, so one key never answers another parent's request, however its input spells it.
            if (scope.Parent is { } parent)
            {
                writer.WriteStringValue(parent);
            }
            // No input at all reads as an empty object, so it's that.
            if (input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                writer.WriteStartObject();
                writer.WriteEndObject();
            }
            else
            {
                Write(writer, input);
            }
            writer.WriteEndArray();
        }
        return keyed is null ? System.Security.Cryptography.SHA256.HashData(buffer.WrittenSpan) : keyed(buffer.WrittenSpan.ToArray());
    }

    /// <summary>
    /// What a key's repeat is compared by, as the key keeps it: <see cref="Hash"/> of the wire, each value a [Secret] is at
    /// written as its marker, so no digest of a secret is kept to try values against, and a repeat that differs only in a
    /// secret is the same request. Where a secret's place isn't in the wire (left to its default), the input as written.
    /// </summary>
    private static byte[] KeptHash(WorkScope scope, IOperation operation, Type type, JsonElement sent) =>
        LeveeJson.WithoutSecrets(operation, type) is not { } unsecret ? Hash(scope, sent)
        : Unsecret(sent, unsecret) is { } masked ? Hash(scope, masked)
        : Hash(scope, unsecret, byValue: true);

    /// <summary>
    /// <paramref name="sent"/> as it was received, each value <paramref name="unsecret"/> holds a marker at written as that
    /// marker, members matched case-blind as they're read; null unless every marker found its place.
    /// </summary>
    private static JsonElement? Unsecret(JsonElement sent, JsonElement unsecret)
    {
        const string Marker = "[secret]";
        var placed = 0;
        void Write(Utf8JsonWriter writer, JsonElement value, JsonElement? marked)
        {
            if (marked is { ValueKind: JsonValueKind.String } mark && mark.ValueEquals(Marker))
            {
                writer.WriteStringValue(Marker);
                placed++;
                return;
            }
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var member in value.EnumerateObject())
                    {
                        writer.WritePropertyName(member.Name);
                        Write(writer, member.Value, marked is { ValueKind: JsonValueKind.Object } holder ? Member(holder, member.Name) : null);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    var at = 0;
                    foreach (var item in value.EnumerateArray())
                    {
                        Write(writer, item, marked is { ValueKind: JsonValueKind.Array } items && at < items.GetArrayLength() ? items[at] : null);
                        at++;
                    }
                    writer.WriteEndArray();
                    break;
                default:
                    value.WriteTo(writer);
                    break;
            }
        }
        static JsonElement? Member(JsonElement holder, string name)
        {
            foreach (var member in holder.EnumerateObject())
            {
                if (string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return member.Value;
                }
            }
            return null;
        }
        static int Markers(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.String => element.ValueEquals(Marker) ? 1 : 0,
            JsonValueKind.Object => element.EnumerateObject().Sum(m => Markers(m.Value)),
            JsonValueKind.Array => element.EnumerateArray().Sum(Markers),
            _ => 0,
        };
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, sent, unsecret);
        }
        if (placed != Markers(unsecret))
        {
            return null;
        }
        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// What a process's step's write is: its input read as it was read, written canonically (<see cref="LeveeJson.Canonical"/>),
    /// so an equal value however it was written, and a member added since with its default, is the same write.
    /// </summary>
    internal static byte[] StepHash(WorkScope scope, object input, Type type) =>
        Hash(scope, JsonSerializer.SerializeToElement(input, type, LeveeJson.Canonical), byValue: true);

    /// <summary>
    /// What a step's write is keyed by: <see cref="StepHash"/>, or, where its input carries a [Secret], the run's keyed hash
    /// of it, so two writes that differ only in a secret stay two and no digest of one is kept to try values against.
    /// </summary>
    private static byte[] StepInput(OperationDescriptor descriptor, ProcessStep step, WorkScope scope, IOperation operation, ResultSeal? seal)
    {
        if (LeveeJson.FindSecretIn(operation, descriptor.InputType, LeveeJson.Options) is not { } secret)
        {
            return StepHash(scope, operation, descriptor.InputType);
        }
        return seal is null
            ? throw new InvalidOperationException(ProcessChecks.StepWriteSecretInputUnsealed.Format(descriptor.Name, step.Name, secret))
            : Hash(scope, JsonSerializer.SerializeToElement(operation, descriptor.InputType, LeveeJson.Canonical), byValue: true, seal.Key);
    }
}
