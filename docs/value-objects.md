# Value objects

## Levee decides

A value with rules of its own (an email address, a postcode, a typed id, a code or identifier with a fixed format) is a
type in Kernel, never a string a handler checks. Its converter is its check and it declares the one JSON scalar it's
written as, so every schema shows what a caller sends, and input that isn't one is refused on the wire, naming the member,
before any handler runs.

## You write

The value in Kernel: a type the app owns, made by its own parse, with a converter on the type that reads it through that
parse and refuses what doesn't. `[ValueObject]` says what the converter writes, and what the value takes (`Format`): a
promise every client reads, so the parse accepts only what the format names. A struct also has `default`, which no parse
made; Levee refuses to write one as anything its schema doesn't allow (below), so the converter needn't guard it.

<!-- snippet: value-object -->
```csharp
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
```
<!-- end-snippet -->

A code or identifier with a fixed format declares it, `Pattern = ...`, from the same constant its converter matches
against, so the pattern every schema shows is the one the converter holds a value to. A schema's pattern is read against
the whole string, as JavaScript reads `$`; .NET's `$` also matches before a final newline, so the parse holds the match to
the whole value:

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

**Held:** a contract's type written by a converter of its own declares `[ValueObject]`, one JSON scalar, with its
converter on the type ([LEVEE104](rules.md#levee104-operations-are-declared-whole)); Kernel references only the BCL, the
abstractions, Levee and a pure library it allows by name
([LEVEE008](rules.md#levee008-the-core-and-a-web-reference-only-the-packages-they-may)); the wire hands the converter
only the scalar it declares, and what it refuses is `input.invalid` before any handler runs. Nothing holds the parse to
its `Format` or `Pattern`: one constant and a test of the converter do. **You decide:** the value's rules: what it
accepts, how it's normalized, its pattern.

## Where it lives

In Kernel, the one role Contracts, Domain and Application all reference ([roles](reference/roles.md)): Contracts can't see
Domain, so a value that both a contract and an aggregate carry is declared below both. Kernel references nothing but the
BCL, `Microsoft.Extensions.*.Abstractions`, Levee and a pure library it names in `<LeveeAllowedReferences>` (LEVEE008),
so a value's rules are its own and nothing else's. A
value only the domain uses, which no contract carries (an aggregate's typed id that never crosses the wire, as
[Aggregates](aggregates.md#you-write)' `TeamId`), can stay in Domain; it moves to Kernel the day a contract carries it.

What isn't one value isn't a value object. A value with members of its own (an address, an amount and its currency) is
two types: the contract's, a plain positional record declared beside its operations in Contracts, which the serializer
writes with no converter; and the domain's, in Domain or Kernel, with its rules. The handler maps one to the other.
LEVEE104 refuses the domain's type as the contract's record, Kernel's included: the wire reads a record by its parameters
and runs none of its rules, so a handler would be handed an address nobody checked, of the type that says one was. A set of names is an enum, which the catalog lists by name and never carries behind
a value object.

The converter is the wire, and only the wire. How the database stores the value is the context's choice, made apart from
it: a value conversion to one column, as [Aggregates](aggregates.md#you-write) maps `TeamId`, or columns of its own.

### A record several modules carry

In an app split into modules, each with its Contracts project, a record several of them carry (an address) is declared once,
in a Contracts project they all reference, and marked:

<!-- snippet: shared-record -->
```csharp
[SharedRecord]
public sealed record PostalAddress(string Line1, string? Line2, string City, string Region, string PostalCode);
```
<!-- end-snippet -->

Any operation there or in a project referencing it carries it as its own: one type in `catalog.json` and in each generated
client, and one mapper to the domain's type, which stays in Kernel with its rules. Every record it carries is marked too.
Changing it changes each operation that carries it, and `dotnet levee diff` says so for each. A record only one module's
operations carry stays unmarked, so no other module takes it by accident.

**Held:** another Contracts project's record is refused unless it's marked, and a marked one is judged where it's
declared, with every record it carries
([LEVEE104](rules.md#levee104-operations-are-declared-whole)); the start check refuses the same. **You decide:** which
records are shared, and which Contracts project declares them.

## On the wire

What the converter writes is the value: a caller never sees the type, only the scalar `[ValueObject]` names. That's one
JSON scalar a schema names: a string, a number, a bool, a `Guid`, a date or time, a `Uri`. A `Guid`, date, time or `Uri`
takes its format from its type (`uuid`, `date`, `date-time`); `Format` adds one a string doesn't have (`email`).

`catalog.json` lists each value object once, among the operation's types, as what it's written as:

```json
"Examples.Kernel.EmailAddress": { "kind": "value", "wire": "string", "format": "email", "pattern": null },
"Examples.Kernel.SerialNumber": { "kind": "value", "wire": "string", "format": null, "pattern": "^[A-Z]{3}-[0-9]{6}$" }
```

A value written as a number says what it's counted in on its type, `[Unit("cent")]`, and the catalog publishes it with
its scalar, read wherever the type is carried (a member, a list's items, a result), so no member says it again:

<!-- snippet: value-object-unit -->
```csharp
[JsonConverter(typeof(CentsJson))]
[ValueObject(typeof(long))]
[Unit("cent")]
public readonly record struct Cents(long Value);

internal sealed class CentsJson : JsonConverter<Cents>
{
    public override Cents Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetInt64());

    public override void Write(Utf8JsonWriter writer, Cents value, JsonSerializerOptions options) => writer.WriteNumberValue(value.Value);
}
```
<!-- end-snippet -->

```json
"Examples.Kernel.Cents": { "kind": "value", "wire": "long", "format": null, "pattern": null, "unit": "cent" }
```

`dotnet levee diff` holds it as a member's unit ([Product events](events.md#in-the-catalog)): said where none was strands
no one; changed or no longer said is breaking, at every number it counts. A value whose unit varies from one to the next
(an amount in its own currency) has no unit of its type: it's a record of the amount and its currency.

Every JSON schema (`GET /ops`, OpenAPI, each MCP tool's input) shows the member as that scalar, with its format, its
pattern, its unit (`x-levee-unit`) and the member's `[Description]`, so a client or an agent sends a matching value
without reading the converter:

```json
"serial": { "type": "string", "pattern": "^[A-Z]{3}-[0-9]{6}$", "description": "As printed on the device." }
```

On the way in, JSON of another kind (a number where a string is written) is refused before the converter sees it, so a
converter that would take anything can't make its schema a lie. A `JsonException` the converter throws is
`input.invalid`, a validation failure whose fields name the member it broke on (`$.serial`); over HTTP, a 400
`application/problem+json`.

A value nothing but the handler may keep (a tax id) is written by its converter as any other: the member that carries it
is `[property: Secret]` ([an input only the handler reads](security.md#an-input-only-the-handler-reads)). A converter that
refuses to write it keeps every operation carrying it out of `LeveeClient` and the queue.

A scalar wrapped in a value object that declares no format or pattern, or unwrapped back, changes nothing a caller
sends, so it isn't breaking. A format or pattern added, changed or removed is breaking, and `diff` says so
([What strands whom](clients.md#members-values-and-cases)): a caller, a queued job or a kept answer may hold a value the
new one refuses, and a client may hold one to what the old one promised. So a string made a `SerialNumber` with its
pattern is a breaking change to every operation that carries it.

## What holds it

- **The build:** [LEVEE104](rules.md#levee104-operations-are-declared-whole) refuses a contract's type written by a
  converter of its own without `[ValueObject]` (no schema can read a converter, so it would be shown as anything at all),
  a `[ValueObject]` with no converter on the type, one written as something that isn't one JSON scalar (`JsonElement`, a
  record, `Version`), an enum behind a value object, a converter on a member instead of the type, where it would
  outrank the type's and its check, and a `[Unit]` on a value object not written as a number, or one naming nothing.

<!-- snippet: value-object-wrong -->
```csharp
[Operation("parts.find", "member", Summary = "A part by its code.", Unscoped = true)]
public sealed record FindPart(PartCode Code) : IOperation<string>;

// Written by its own converter, but nothing says as what: every schema shows the member as anything at all.
[JsonConverter(typeof(PartCodeJson))]
public readonly record struct PartCode(string Value);
```
<!-- end-snippet -->

- **Startup:** the catalog, as the Host starts, refuses a value object (`[ValueObject]` with a converter on its type)
  written as an enum or as anything but one JSON scalar ([startup checks](reference/startup-checks.md)). That the two
  attributes come together is the build's alone: a type with `[ValueObject]` and no converter passes the start and is
  written as an object.
- **The wire, reading:** Levee's one contract wire hands a converter only the JSON its `[ValueObject]` says it writes, so
  `null` or a member left out where the member takes none is refused before the converter sees it.
- **The wire, writing:** a struct's `default`, never made by its parse, written as anything its `[ValueObject]` doesn't
  say (the `null` a string's default holds, or an exception from a converter that never expected one), is refused:
  [Unset value object](reference/run-time-checks.md#unset-value-object), `internal`, since an unset value is a bug of
  whatever made it. A result rolls back with it; an input sent typed runs nothing. A default its converter writes as its
  scalar (a count of 0) is written as it is.
- **What nothing holds:** that the converter matches the pattern or format it declares. One constant for both, as above,
  and a test of the converter keep them together:

<!-- snippet: value-object-test -->
```csharp
[Theory]
[InlineData("abc-123456")]
[InlineData("ABC123456")]
[InlineData("ABC-12345")]
[InlineData(" ABC-123456")]
[InlineData(@"ABC-123456\n")]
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
