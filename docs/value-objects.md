# Value objects

## Levee decides

A value with rules of its own (an email address, a postcode, a typed id, a code or identifier with a fixed format) is a
type in Kernel, never a string a handler checks. Its converter is its check and it declares the one JSON scalar it's
written as, so every schema shows what a caller sends, and input that isn't one is refused on the wire, naming the member,
before any handler runs.

## You write

The value in Kernel: a type the app owns, made only by its own parse, with a converter on the type that reads it through
that parse and refuses what doesn't. `[ValueObject]` says what the converter writes, and what the value takes (`Format`).

<!-- snippet: value-object -->
```csharp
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
```
<!-- end-snippet -->

A code or identifier with a fixed format declares it, `Pattern = ...`, from the same constant its converter matches
against, so the pattern every schema shows is the one the converter holds a value to:

<!-- snippet: value-object-pattern -->
```csharp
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
        var valid = text is not null && Matches().IsMatch(text);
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
```
<!-- end-snippet -->

The contract carries the type, in its input and its result:

<!-- snippet: value-object-contract -->
```csharp
[Operation("devices.find", "member", Summary = "The device with a serial number.", Errors = ["devices.unknown"])]
public sealed record FindDevice(string Tenant, [property: Description("As printed on the device.")] SerialNumber Serial)
    : IOperation<DeviceView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record DeviceView(SerialNumber Serial, EmailAddress Owner);
```
<!-- end-snippet -->

And the handler takes it as it is, with nothing left to check:

<!-- snippet: value-object-handler -->
```csharp
internal sealed class FindDeviceHandler(IDevices devices) : IOperationHandler<FindDevice, DeviceView>
{
    // The serial is one already: the converter refused anything else before the pipeline began.
    public async Task<Result<DeviceView>> HandleAsync(FindDevice operation, OperationContext context, CancellationToken ct) =>
        await devices.FindAsync(operation.Serial, ct) is { } device
            ? device
            : Error.NotFound("devices.unknown", $"No device has serial number {operation.Serial}.");
}
```
<!-- end-snippet -->

## Where it lives

In Kernel, the one role Contracts, Domain and Application all reference ([roles](reference/roles.md)): Contracts can't see
Domain, so a value that both a contract and an aggregate carry is declared below both. Kernel references nothing but the
BCL, `Microsoft.Extensions.*.Abstractions` and Levee (LEVEE008), so a value's rules are its own and nothing else's. A value only the domain uses, which no contract carries (an aggregate's typed id that never crosses the
wire, as [Aggregates](aggregates.md#you-write)' `TeamId`), can stay in Domain; it moves to Kernel the day a contract
carries it.

What isn't one value isn't a value object: a value with members of its own (an address, an amount and its currency) is a
plain positional record the serializer writes, with no converter. A set of names is an enum, which the catalog lists by
name and never carries behind a value object.

The database stores what the converter writes: the context maps the type to its column with a value conversion, as
[Aggregates](aggregates.md#you-write) maps `TeamId`.

## On the wire

What the converter writes is the value: a caller never sees the type, only the scalar `[ValueObject]` names. That's one
JSON scalar a schema names: a string, a number, a bool, a `Guid`, a date or time, a `Uri`. A `Guid`, date, time or `Uri`
takes its format from its type (`uuid`, `date`, `date-time`); `Format` adds one a string doesn't have (`email`).

`catalog.json` lists each value object once, among the operation's types, as what it's written as:

```json
"Examples.Kernel.EmailAddress": { "kind": "value", "wire": "string", "format": "email", "pattern": null },
"Examples.Kernel.SerialNumber": { "kind": "value", "wire": "string", "format": null, "pattern": "^[A-Z]{3}-[0-9]{6}$" }
```

Every JSON schema (`GET /ops`, each MCP tool's input) shows the member as that scalar, with its format, its pattern and
the member's `[Description]`, so a client or an agent sends a matching value without reading the converter:

```json
"serial": { "type": "string", "pattern": "^[A-Z]{3}-[0-9]{6}$", "description": "As printed on the device." }
```

On the way in, JSON of another kind (a number where a string is written) is refused before the converter sees it, so a
converter that would take anything can't make its schema a lie. A `JsonException` the converter throws is
`input.invalid`, a validation failure whose fields name the member it broke on (`$.serial`); over HTTP, a 400
`application/problem+json`.

A value object for the scalar it writes, or back, changes nothing a caller sends, so it isn't breaking. A format or
pattern changed is breaking ([What strands whom](clients.md#members-values-and-cases)): a caller, a queued job or a kept
answer may hold a value the new one refuses.

## What holds it

- **The build:** [LEVEE104](rules.md#levee104-operations-are-declared-whole) refuses a contract's type written by a
  converter of its own without `[ValueObject]` (no schema can read a converter, so it would be shown as anything at all),
  a `[ValueObject]` with no converter on the type, one written as something that isn't one JSON scalar (`JsonElement`, a
  record, `Version`), an enum behind a value object, and a converter on a member instead of the type, where it would
  outrank the type's and its check.

<!-- snippet: value-object-wrong -->
```csharp
[Operation("parts.find", "member", Summary = "A part by its code.", Unscoped = true)]
public sealed record FindPart(PartCode Code) : IOperation<string>;

// Written by its own converter, but nothing says as what: every schema shows the member as anything at all.
[JsonConverter(typeof(PartCodeJson))]
public readonly record struct PartCode(string Value);
```
<!-- end-snippet -->

- **Startup:** the catalog holds the same as the Host starts, from the wire's own metadata
  ([startup checks](reference/startup-checks.md)).
- **The wire:** Levee's one contract wire hands a converter only the JSON its `[ValueObject]` says it writes.
- **What nothing holds:** that the converter matches the pattern it declares. One constant for both, as above, and a test
  of the converter keep them together:

<!-- snippet: value-object-test -->
```csharp
[Theory]
[InlineData("abc-123456")]
[InlineData("ABC123456")]
[InlineData("ABC-12345")]
[InlineData(" ABC-123456")]
public void A_serial_number_that_doesnt_match_its_pattern_is_refused_on_the_wire(string serial)
{
    var sent = $$"""{ "tenant": "acme", "serial": "{{serial}}" }""";

    var refused = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FindDevice>(sent, LeveeJson.Options));

    Assert.Equal("$.serial", refused.Path);
}
```
<!-- end-snippet -->

## Your choice

The values and their rules: what an email address is to the app, how a code is normalized, what its pattern is. A pure
package that writes value objects (a source generator, a units library) may be allowed in Kernel by name
(`<LeveeAllowedReferences>`, [The shape of an app](shape.md#roles)); a library's attribute deriving
`JsonConverterAttribute` is a converter, held as the app's own. That a value object is one scalar, declared, in Kernel,
with its converter on its type, is Levee's.

## Not here

None yet.
