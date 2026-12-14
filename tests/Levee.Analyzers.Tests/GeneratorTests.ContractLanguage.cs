using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

public sealed partial class GeneratorTests
{
    private static Task<Probe.Output> Compile(string role, string source, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing Levee;\n" + source, assembly, [Levee, Di, Configuration, .. more]);

    private static Task<Probe.Output> CompileCheck(string types, string members) =>
        Probe.CompileAsync("Contracts", $$"""
            using Levee;
            {{types}}
            [Operation("audit.check", "member", Platform = true)] public sealed record Check({{members}}) : IOperation<int>;
            """, "App.Contracts", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

    /// <summary>A unit says what a number is counted in: one naming nothing, or on what isn't a number, gives a reader nothing to count by.</summary>
    [Theory]
    [InlineData("decimal Amount", "\"USD\"", null)]
    [InlineData("long? Months", "\"month\"", null)]
    [InlineData("double Rate", "\"percent\"", null)]
    [InlineData("decimal Amount", "\" \"", "Amount carries a [Unit] that names none")]
    [InlineData("string Amount", "\"USD\"", "Amount carries [Unit(\"USD\")] but is a string, not a number")]
    [InlineData("System.DateOnly Due", "\"day\"", "Due carries [Unit(\"day\")] but is a System.DateOnly, not a number")]
    [InlineData("decimal Amount", "null!", "Amount carries a [Unit] that names none")]
    [InlineData("System.Collections.Generic.IReadOnlyList<decimal?> Amounts", "\"USD\"", null)]
    [InlineData("int[] Months", "\"month\"", null)]
    [InlineData("byte?[] Levels", "\"percent\"", null)]
    [InlineData("System.Collections.Generic.List<byte> Levels", "\"percent\"", null)]
    [InlineData("byte[] Levels", "\"percent\"", "Levels carries [Unit(\"percent\")] but is a byte[], not a number or a list of them")]
    [InlineData("System.Collections.Generic.IReadOnlyList<string> Codes", "\"USD\"", "Codes carries [Unit(\"USD\")] but is a System.Collections.Generic.IReadOnlyList<string>, not a number")]
    [InlineData("System.Collections.Generic.IReadOnlyList<System.Collections.Generic.IReadOnlyList<decimal>> Amounts", "\"USD\"", "not a number or a list of them")]
    [InlineData("System.Collections.Generic.IReadOnlyDictionary<string, decimal> Amounts", "\"USD\"", "not a number or a list of them")]
    [InlineData("Rate Apr", "\"percent\"", null)]
    [InlineData("System.Collections.Generic.IReadOnlyList<Rate?> Aprs", "\"percent\"", null)]
    [InlineData("Money Total", "\"USD\"", null)]
    [InlineData("Money Total", "\"EUR\"", "Total carries [Unit(\"EUR\")], but its type Money is counted in USD, so a reader can't tell which it is")]
    [InlineData("System.Collections.Generic.IReadOnlyList<Money> Totals", "\"EUR\"", "Totals carries [Unit(\"EUR\")], but its type Money is counted in USD")]
    public async Task A_unit_is_named_and_on_a_number(string member, string unit, string? refused)
    {
        var output = await CompileCheck(Valued("Rate", "decimal") + Valued("Money", "decimal", "[Unit(\"USD\")]"), $"[property: Unit({unit})] {member}");

        var found = output.Errors.Where(e => e.Id == "LEVEE104").Select(e => e.GetMessage(CultureInfo.InvariantCulture)).ToList();
        if (refused is null)
        {
            Assert.Empty(found);
            return;
        }
        Assert.Contains(refused, Assert.Single(found), StringComparison.Ordinal);
    }

    /// <summary>A value object written as a number, by its own converter, with what its type says.</summary>
    private static string Valued(string name, string wire, string attributes = "") => $$"""
        [System.Text.Json.Serialization.JsonConverter(typeof({{name}}Json))][ValueObject(typeof({{wire}}))]{{attributes}} public readonly record struct {{name}}({{wire}} Value);
        public sealed class {{name}}Json : System.Text.Json.Serialization.JsonConverter<{{name}}>
        {
            public override {{name}} Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => throw new System.NotSupportedException();
            public override void Write(System.Text.Json.Utf8JsonWriter w, {{name}} v, System.Text.Json.JsonSerializerOptions o) => throw new System.NotSupportedException();
        }

        """;

    /// <summary>A value object's own unit counts it wherever it's carried: one naming none, or on a value not written as a number, gives a reader nothing to count by.</summary>
    [Theory]
    [InlineData("decimal", "[Unit(\"USD\")]", "Money Total", null)]
    [InlineData("long", "[Unit(\"cent\")]", "System.Collections.Generic.IReadOnlyList<Money?> Totals", null)]
    [InlineData("decimal", "[Unit(\" \")]", "Money Total", "Total carries a [Unit] that names none")]
    [InlineData("string", "[Unit(\"USD\")]", "Money Total", "Total is a value object written as string that carries [Unit(\"USD\")]")]
    [InlineData("System.Guid", "[Unit(\"USD\")]", "Money Total", "Total is a value object written as System.Guid that carries [Unit(\"USD\")]")]
    public async Task A_value_objects_unit_is_named_and_on_a_number(string wire, string unit, string member, string? refused)
    {
        var output = await CompileCheck(Valued("Money", wire, unit), member);

        var found = output.Errors.Where(e => e.Id == "LEVEE104").Select(e => e.GetMessage(CultureInfo.InvariantCulture)).ToList();
        if (refused is null)
        {
            Assert.Empty(found);
            return;
        }
        Assert.Contains(refused, Assert.Single(found), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[Unit(\"USD\")]", "carries [Unit(\"USD\")], but a record isn't a number")]
    [InlineData("", null)]
    public async Task A_records_type_is_no_number_to_count(string unit, string? refused)
    {
        var output = await CompileCheck($"{unit} public sealed record Line(decimal Amount);", "Line Line");

        var found = output.Errors.Where(e => e.Id == "LEVEE104").Select(e => e.GetMessage(CultureInfo.InvariantCulture)).ToList();
        if (refused is null)
        {
            Assert.Empty(found);
            return;
        }
        Assert.Contains(refused, Assert.Single(found), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public sealed record ListNotes : IOperation<int>;", false)]
    [InlineData("public record ListNotes : IOperation<int>;", true)]
    public async Task Operations_are_sealed(string declaration, bool refused)
    {
        var output = await CompileAgainstLevee("Contracts", $"[Operation(\"notes.list\", \"member\", Platform = true)] {declaration}");

        Assert.Equal(refused, output.Ids.Contains("LEVEE104"));
    }

    [Theory]
    [InlineData("IOperation<int>, IOperation<string>", true)]
    [InlineData("IOperation<int>, ISubscription<int>", true)]
    [InlineData("IOperation<int>", false)]
    public async Task An_operation_declares_one_contract(string contracts, bool refused)
    {
        var output = await Probe.CompileAsync("Contracts", $$"""
            using Levee;
            [Operation("audit.count", "member")] public sealed record Count(int From) : {{contracts}};
            """, "App.Contracts", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Equal(refused, output.Ids.Contains("LEVEE104"));
    }

    [Theory]
    [InlineData("Contracts", "", false)]
    [InlineData("Application", ", Internal = true", false)]
    [InlineData("Application", "", true)]
    [InlineData("Adapter", "", true)]
    [InlineData("Domain", "", true)]
    public async Task Operations_are_declared_in_contracts_or_the_application(string role, string @internal, bool refused)
    {
        var output = await Compile(role, $$"""[Operation("notes.list", "member", Platform = true{{@internal}})] public sealed record ListNotes : IOperation<int>;""");

        Assert.Equal(refused, output.Ids.Contains("LEVEE104"));
    }

    [Theory]
    [InlineData("public sealed record Note(object Payload) : IOperation<int>;", true)]
    [InlineData("public sealed record Note(Inner Body) : IOperation<int>;\npublic sealed record Inner(System.Text.Json.JsonElement Raw);", true)]
    [InlineData("public sealed record Note(System.Collections.Generic.IReadOnlyList<Inner> Body) : IOperation<int>;\npublic sealed record Inner(string Text);", false)]
    public async Task An_inputs_members_are_typed_all_the_way_down(string declaration, bool refused)
    {
        var output = await CompileAgainstLevee("Contracts", $"[Operation(\"notes.create\", \"member\", Platform = true)] {declaration}");

        Assert.True(refused == output.Ids.Contains("LEVEE104"), string.Join("\n", output.Errors.Select(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture))));
    }

    [Theory]
    [InlineData("public sealed record Note(System.Collections.ArrayList Items) : IOperation<int>;", true)]
    [InlineData("public sealed record Note(System.Collections.Hashtable Items) : IOperation<int>;", true)]
    [InlineData("public sealed record Note(System.Collections.IEnumerable Items) : IOperation<int>;", true)]
    [InlineData("public sealed record Note(Array Items) : IOperation<int>;", true)]
    [InlineData("public sealed record Note(System.Dynamic.ExpandoObject Bag) : IOperation<int>;", true)]
    [InlineData("public sealed record Note(string Text) : IOperation<int> { [System.Text.Json.Serialization.JsonInclude] public object? Extra; }", true)]
    [InlineData("public sealed record Note(Contact Who) : IOperation<int>;\n[System.Text.Json.Serialization.JsonDerivedType(typeof(Other))] public record Contact;\npublic sealed record Other(object Raw) : Contact;", true)]
    [InlineData("public sealed record Note(Child Who) : IOperation<int>;\npublic record Parent(object Raw);\npublic sealed record Child(object Raw, int N) : Parent(Raw);", true)]
    [InlineData("public sealed record Note(System.Collections.Generic.Dictionary<DateOnly, string> ByDay, int[] Counts) : IOperation<int>;", false)]
    [InlineData("public sealed record Note(IChild Body) : IOperation<int>;\npublic interface IBase { object Raw { get; } }\npublic interface IChild : IBase;", true)]
    public async Task Untyped_containers_and_included_fields_are_refused(string declaration, bool refused)
    {
        var output = await CompileAgainstLevee("Contracts", $"[Operation(\"notes.create\", \"member\", Platform = true)] {declaration}");

        Assert.True(refused == output.Ids.Contains("LEVEE104"), string.Join("\n", output.Errors.Select(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture))));
    }

    [Fact]
    public async Task A_collection_of_the_apps_own_is_typed_by_its_items()
    {
        var output = await CompileAgainstLevee("Contracts", """
            [Operation("notes.create", "member", Platform = true)] public sealed record Note(Bag Items) : IOperation<int>;
            public sealed class Bag : System.Collections.Generic.IEnumerable<object>
            {
                public System.Collections.Generic.IEnumerator<object> GetEnumerator() => null!;
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => null!;
            }
            """);

        Assert.Contains("LEVEE104", output.Ids);
    }

    [Fact]
    public async Task A_collection_of_the_apps_own_with_no_item_type_is_untyped()
    {
        var output = await CompileAgainstLevee("Contracts", """
            [Operation("notes.create", "member", Platform = true)] public sealed record Note(Bag Items) : IOperation<int>;
            public sealed class Bag : System.Collections.IEnumerable { public System.Collections.IEnumerator GetEnumerator() => null!; }
            """);

        Assert.Contains("LEVEE104", output.Ids);
    }

    [Theory]
    [InlineData("public sealed record Watch(string Topic, [property: Secret] string Key) : ISubscription<int>;", true)]
    [InlineData("public sealed record Watch(Auth Auth) : ISubscription<int>;\npublic sealed record Auth([property: Secret] string Key);", true)]
    [InlineData("public sealed record Watch(string Topic) : ISubscription<int>;", false)]
    [InlineData("public sealed record Item([property: Secret] string Key);\npublic sealed record Watch(string Topic) : ISubscription<Item>;", false)]
    [InlineData("public sealed record Watch(Auth Auth) : ISubscription<int>;\n[System.Text.Json.Serialization.JsonDerivedType(typeof(KeyAuth), \"key\")] public abstract record Auth;\npublic sealed record KeyAuth([property: Secret] string Key) : Auth;", true)]
    [InlineData("public sealed record Watch(string Topic) : ISubscription<int> { [Secret] private string? Kept { get; init; } }", false)]
    [InlineData("public interface IKeyed { [Secret] string Key { get; } }\npublic sealed record Watch(string Key) : ISubscription<int>, IKeyed;", true)]
    public async Task A_subscriptions_input_holds_no_secret(string declaration, bool refused)
    {
        // The attribute goes on the subscription itself, wherever the declaration puts it among its helpers.
        var attributed = declaration.Replace("public sealed record Watch(", "[Operation(\"topics.watch\", \"member\", Platform = true)] public sealed record Watch(", StringComparison.Ordinal);
        var output = await CompileAgainstLevee("Contracts", attributed);

        Assert.True(refused == output.Errors.Any(e => e.Id == "LEVEE104" && e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("is a [Secret]", StringComparison.Ordinal)),
            string.Join("\n", output.Errors.Select(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture))));
        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE104" && !e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("is a [Secret]", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public Label Shown => new(Query);", true)]
    [InlineData("[JsonIgnore] public Label Derived => new(Query);", true)]
    [InlineData("[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Label? Sometimes { get; init; }", true)]
    [InlineData("[JsonInclude] public Label? Extra;", true)]
    [InlineData("[JsonInclude] internal Label? Hidden { get; init; }", true)]
    [InlineData("internal Label? Unwritten { get; init; }", false)]
    public async Task A_converter_is_checked_on_the_members_System_Text_Json_writes(string member, bool refused)
    {
        var output = await CompileNamedByRole("Contracts", $$"""
            using Levee;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            [JsonConverter(typeof(LabelConverter))] public sealed record Label(string Text);
            public sealed class LabelConverter : JsonConverter<Label>
            {
                public override Label Read(ref Utf8JsonReader r, System.Type t, JsonSerializerOptions o) => new(r.GetString()!);
                public override void Write(Utf8JsonWriter w, Label v, JsonSerializerOptions o) => w.WriteStringValue(v.Text);
            }
            [Operation("audit.search", "member", Platform = true)] public sealed record Search(string Query) : IOperation<int>
            {
                {{member}}
            }
            """);

        Assert.Equal(refused ? ["LEVEE104"] : [], output.Ids.Distinct());
    }

    [Fact]
    public async Task A_derived_converter_attribute_requires_a_wire_declaration_in_contracts()
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), """
            using Levee;
            using System;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            public sealed class VendorCodeFormatAttribute() : JsonConverterAttribute(typeof(CodeJson));
            public readonly record struct Code(int Value);
            public sealed class CodeJson : JsonConverter<Code>
            {
                public override Code Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => new(r.GetInt32());
                public override void Write(Utf8JsonWriter w, Code c, JsonSerializerOptions o) => w.WriteNumberValue(c.Value);
            }
            [Operation("audit.read_code", "member", Platform = true)]
            public sealed record ReadCode([property: VendorCodeFormat] Code Value) : IOperation<int>;
            """, "Third.Contracts", GeneratorTests.Levee);
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Contains("LEVEE104", output.Ids);
    }

    private const string ZipJson = """
        public sealed class ZipJson : System.Text.Json.Serialization.JsonConverter<Zip>
        {
            public override Zip Read(ref System.Text.Json.Utf8JsonReader reader, System.Type type, System.Text.Json.JsonSerializerOptions options) => new(reader.GetString()!);
            public override void Write(System.Text.Json.Utf8JsonWriter writer, Zip value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
        }

        """;

    [Theory]
    [InlineData(ZipJson + "[System.Text.Json.Serialization.JsonConverter(typeof(ZipJson))] public readonly record struct Zip(string Value);", "Zip? Area", true)]
    [InlineData(ZipJson + "[System.Text.Json.Serialization.JsonConverter(typeof(ZipJson))][ValueObject(typeof(string), Pattern = \"^[0-9]{5}$\")] public readonly record struct Zip(string Value);", "Zip? Area", false)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value);", "[property: System.Text.Json.Serialization.JsonConverter(typeof(ZipJson))] Zip Area", true)]
    // A struct of the app's is a value object or nothing; a JSON attribute, any, is outside the contract language.
    [InlineData(ZipJson + "public readonly record struct Zip(string Value);", "Zip Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value);", "[property: System.Text.Json.Serialization.JsonNumberHandling(System.Text.Json.Serialization.JsonNumberHandling.WriteAsString)] int Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value);", "[property: System.Text.Json.Serialization.JsonNumberHandling(System.Text.Json.Serialization.JsonNumberHandling.Strict)] int Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value);", "[property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value);", "[property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)] int Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value);", "[property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWriting)] int Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value);", "[property: System.Text.Json.Serialization.JsonIgnore] int Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); public abstract record Counts(int Ordered, int Delivered); public sealed record Quantities(int Ordered, int Delivered) : Counts(Delivered, Ordered);", "Quantities Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); public abstract record Counts(int Ordered, int Delivered); public sealed record Quantities(int Ordered, int Delivered) : Counts(Ordered, Delivered);", "Quantities Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); [System.Text.Json.Serialization.JsonDerivedType(typeof(Bundle), \"bundle\")] public record Price(int Amount); public sealed record Bundle(int Amount, System.Collections.ObjectModel.ReadOnlyCollection<int> Parts) : Price(Amount);", "Price Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); ", "System.Collections.Generic.IReadOnlySet<int> Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); ", "int[,] Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); ", "int[][] Area", false)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); public sealed record Quantities { public int Ordered { get; } public int Delivered { get; } public Quantities(int ordered, int delivered) { Ordered = delivered; Delivered = ordered; } }", "Quantities Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); public sealed record Quantities(int Ordered, int Delivered) { public int Ordered { get; } = Delivered; }", "Quantities Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); public sealed record Quantities(int Ordered, int Delivered) { public int Ordered { get; } = Ordered > 0 ? Ordered : throw new System.ArgumentException(nameof(Ordered)); }", "Quantities Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); public sealed record Price { public int Amount { get; } public Price(int amount) => Amount = amount; public Price(string amount) : this(int.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)) { } }", "Price Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); public sealed record Price { public int Amount { get; } [System.Text.Json.Serialization.JsonConstructor] public Price(int amount) => Amount = amount; public Price(string amount) : this(int.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)) { } }", "Price Area", true)]
    [InlineData(ZipJson + "public readonly record struct Zip(string Value); [System.Text.Json.Serialization.JsonDerivedType(typeof(Exact), \"exact\")] public abstract record Spot; public sealed record Exact(int Lot) : Spot { [System.Text.Json.Serialization.JsonIgnore] public string? Note { get; init; } }", "Spot Area", true)]
    [InlineData("[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<Zip>))] public enum Zip { North, South }", "Zip Area", true)]
    [InlineData(ZipJson + "[System.Text.Json.Serialization.JsonConverter(typeof(ZipJson))][ValueObject(typeof(System.Text.Json.JsonElement))] public readonly record struct Zip(string Value);", "Zip Area", true)]
    [InlineData(ZipJson + "[System.Text.Json.Serialization.JsonConverter(typeof(ZipJson))][ValueObject(typeof(string[]))] public readonly record struct Zip(string Value);", "Zip Area", true)]
    [InlineData(ZipJson + "[System.Text.Json.Serialization.JsonConverter(typeof(ZipJson))][ValueObject(typeof(System.DateOnly?))] public readonly record struct Zip(string Value);", "Zip Area", false)]
    public async Task A_value_written_by_its_own_converter_says_what_it_writes(string zip, string member, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $$"""
            using Levee;
            {{zip}}
            [Operation("homes.find", "member", Platform = true)] public sealed record FindHomes({{member}}) : IOperation<int>;
            """, "App.Contracts", GeneratorTests.Levee);

        Assert.Equal(refused ? ["LEVEE104"] : [], output.Ids.Distinct());
    }

    private const string Size = "public enum Size { Small, Large }";

    private const string TierValue = """
        public enum Plan { Pro, Free }
        [System.Text.Json.Serialization.JsonConverter(typeof(TierJson))][ValueObject(typeof(Plan))] public readonly record struct Tier(Plan Value);
        public sealed class TierJson : System.Text.Json.Serialization.JsonConverter<Tier>
        {
            public override Tier Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => new(System.Text.Json.JsonSerializer.Deserialize<Plan>(ref r, o));
            public override void Write(System.Text.Json.Utf8JsonWriter w, Tier v, System.Text.Json.JsonSerializerOptions o) => System.Text.Json.JsonSerializer.Serialize(w, v.Value, o);
        }
        """;

    [Theory]
    [InlineData("public enum Size { Small = 1, Large = 1 }", "Size A", "names Small and Large the one value")]
    [InlineData("public enum Size { Small, Large, Big = Large }", "Size A", "names Large and Big the one value")]
    [InlineData("", "int B, System.Guid A = default", "defaults to System.Guid's zero (= default)")]
    [InlineData(Size, "Size A = (Size)5", "defaults to 5, which names no member of Size")]
    [InlineData("", "double A = double.NaN", "defaults to NaN, which the wire can't write")]
    [InlineData("", "float A = float.PositiveInfinity", "defaults to Infinity, which the wire can't write")]
    // Round two: what the wire writes as one name, and a default it can't write back.
    [InlineData("public enum Plan { Pro, PRO }", "Plan A", "writes Pro and PRO by one name, pro")]
    [InlineData("public sealed record Line([property: System.Text.Json.Serialization.JsonPropertyName(\"sku\")] int Code, int Sku);", "Line A", "writes Code and Sku under one name, sku")]
    [InlineData("", "int Ab, int AB", "writes Ab and AB under one name, ab")]
    [InlineData("", "string A = null!", "defaults to null, which the member doesn't take")]
    [InlineData("public sealed record Box<T>(T Item = default!) where T : class;", "Box<string> A", "defaults to null, which the member doesn't take")]
    [InlineData("", "string A = \"\\ud800\"", "defaults to text with half a surrogate pair")]
    [InlineData("", "char A = '\\udc00'", "defaults to half a surrogate pair")]
    // Round three: an enum is its members' names and nothing else, however it's carried.
    [InlineData("public enum Plan { [System.Text.Json.Serialization.JsonStringEnumMemberName(\"pro-plan\")] Pro, Free }", "Plan A", "carries [JsonStringEnumMemberName]")]
    [InlineData("[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<Plan>))] public enum Plan { Pro, Free }", "Plan A", "carries [JsonConverter]")]
    [InlineData("[System.Flags] public enum Tags { None = 0, Red = 1, Blue = 2 }", "Tags A", "is [Flags]")]
    [InlineData("[System.Flags] public enum Tags { None = 0, Red = 1, Blue = 2 }", "System.Collections.Generic.Dictionary<Tags, int> A", "is [Flags]")]
    [InlineData(TierValue, "Tier A", "is a value object written as the enum Plan")]
    // Round four: a choice whose cases a reader can't tell apart.
    [InlineData(TwoAsOne, "Shape A", "names Circle and Square by one discriminator, \"x\"")]
    // Round five: a case under two names, which the wire can't write.
    [InlineData(OneAsTwo, "Shape A", "names Circle by \"a\" and \"b\"")]
    // Its verification: a case is a record, as the catalog's parse reads one, never a value object.
    [InlineData(ValueCase, "Shape A", "names Code as a case, which is a value object")]
    public async Task What_the_catalog_cant_show_as_the_wire_writes_it_is_outside_the_language(string types, string members, string problem)
    {
        var output = await CompileCheck(types, members);

        var refused = Assert.Single(output.Errors, e => e.Id == "LEVEE104").GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(problem, refused, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refused, StringComparison.Ordinal);
    }

    private const string TwoAsOne = """
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "x")][System.Text.Json.Serialization.JsonDerivedType(typeof(Square), "x")]
        public abstract record Shape;
        public sealed record Circle(int R) : Shape;
        public sealed record Square(int Side) : Shape;
        """;

    private const string OneAsTwo = """
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "a")][System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "b")]
        public abstract record Shape;
        public sealed record Circle(int R) : Shape;
        """;

    internal const string ValueCase = """
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "c")][System.Text.Json.Serialization.JsonDerivedType(typeof(Code), "k")]
        public abstract record Shape;
        public sealed record Circle(int R) : Shape;
        [System.Text.Json.Serialization.JsonConverter(typeof(CodeJson))][ValueObject(typeof(string))] public sealed record Code(string Value) : Shape;
        public sealed class CodeJson : System.Text.Json.Serialization.JsonConverter<Code>
        {
            public override Code Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => new(r.GetString()!);
            public override void Write(System.Text.Json.Utf8JsonWriter w, Code v, System.Text.Json.JsonSerializerOptions o) => w.WriteStringValue(v.Value);
        }
        """;

    private const string StringAndNumber = """
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "1")][System.Text.Json.Serialization.JsonDerivedType(typeof(Square), 1)]
        public abstract record Shape;
        public sealed record Circle(int R) : Shape;
        public sealed record Square(int Side) : Shape;
        """;

    [Theory]
    [InlineData(StringAndNumber, "Shape A")]
    [InlineData(Size, "Size A = Size.Large, Size? B = null, Size? C = Size.Small")]
    [InlineData("", "int A = 0, int B = default, int? C = default, string? D = null, System.Guid? E = null, double F = 0.5")]
    [InlineData("public enum Plan { ProPlan, Free }", "Plan A = Plan.ProPlan, System.Collections.Generic.Dictionary<Plan, int> B")]
    [InlineData("public sealed record Line([property: System.Text.Json.Serialization.JsonPropertyName(\"code\")] int Sku, int Size);", "Line A")]
    [InlineData("public sealed record Box<T>(T Item = default!);", "Box<string?> A, string B = \"\\ud83d\\ude00\"")]
    public async Task A_default_the_wire_writes_and_an_enum_whose_values_are_its_own_are_in_it(string types, string members) =>
        Assert.DoesNotContain("LEVEE104", (await CompileCheck(types, members)).Ids);

    [Theory]
    [InlineData("public sealed record Input(string Tenant);", false)]
    [InlineData("public sealed record Input(int Cents) { public int Cents { get; init; } = Cents * 100; }", true)]
    [InlineData("public sealed record Input(string Tenant, object Payload);", true)]
    public async Task What_a_process_is_started_with_is_in_the_contract_language(string input, bool refused)
    {
        var output = await Probe.CompileAsync("Application", $$"""
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            {{input}}
            public sealed class Run : IProcess<Input>
            {
                public Task RunAsync(Input input, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Equal(refused, output.Ids.Contains("LEVEE115"));
    }

    [Fact]
    public async Task Every_input_a_process_is_started_with_is_in_the_contract_language()
    {
        var output = await Probe.CompileAsync("Application", """
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            public sealed record Input(string Tenant);
            public sealed record Other(int Cents) { public int Cents { get; init; } = Cents * 100; }
            public sealed class Run : IProcess<Input>, IProcess<Other>
            {
                public Task RunAsync(Input input, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
                public Task RunAsync(Other input, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Contains("LEVEE115", output.Ids);
    }

    [Theory]
    [InlineData("public sealed record Receipt(int Number);", false)]
    [InlineData("public sealed record Receipt(int Number) { public string? Confirmation { get; init; } }", true)]
    [InlineData("[Retired(\"number\")] public sealed record Receipt(int Number);", true)]
    [InlineData("[Retired(\"total\")] public sealed record Receipt(int Number);", false)]
    public async Task What_a_step_answers_is_in_the_contract_language(string result, bool refused)
    {
        var output = await Probe.CompileAsync("Application", $$"""
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            {{result}}
            public sealed record Input(string Tenant);
            public sealed class Run : IProcess<Input>
            {
                public async Task RunAsync(Input input, ProcessContext context, CancellationToken ct) =>
                    await context.StepAsync("pay", _ => Task.FromResult(Result<Receipt>.Success(new Receipt(1))), ct);
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Equal(refused, output.Ids.Contains("LEVEE115"));
    }

    [Fact]
    public async Task A_step_that_sends_an_operation_answers_its_contracts_view()
    {
        var contracts = await Probe.CompileAsync("Contracts", """
            using Levee;
            public sealed record NoteView(System.Guid Id, string Text);
            [Operation("notes.create", "member", Effects = Effects.Write, Idempotency = Idempotency.Conflicts, Platform = true)]
            public sealed record CreateNote(System.Guid Id, string Text) : IOperation<NoteView>;
            """, "App.Contracts", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);
        Assert.Empty(contracts.Errors);

        var application = await Probe.CompileAsync("Application", """
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            public sealed record Input(string Tenant);
            public sealed class Run : IProcess<Input>
            {
                public async Task RunAsync(Input input, ProcessContext context, CancellationToken ct) =>
                    await context.StepAsync("note", token => context.SendAsync(new CreateNote(System.Guid.NewGuid(), "x"), token), ct);
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, contracts.Reference()]);

        Assert.Empty(application.Errors);
    }

    [Theory]
    [InlineData("")]
    [InlineData("""
        public sealed record Reference<T>(System.Guid Id);
        [Operation("fees.find", "member", Platform = true)] public sealed record FindFee(System.Guid Id) : IOperation<Reference<Fee>>;
        """)]
    public async Task A_step_that_answers_a_contracts_record_no_operation_carries_is_judged_as_its_own(string alongside)
    {
        var contracts = await Probe.CompileAsync("Contracts", $$"""
            using Levee;
            public sealed record Fee(int Cents) { public int Cents { get; init; } = Cents * 100; }
            {{alongside}}
            """, "App.Contracts", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);
        Assert.Empty(contracts.Errors);

        var application = await Probe.CompileAsync("Application", """
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            public sealed record Input(string Tenant);
            public sealed class Run : IProcess<Input>
            {
                public async Task RunAsync(Input input, ProcessContext context, CancellationToken ct) =>
                    await context.StepAsync("fee", _ => Task.FromResult(Result<Fee>.Success(new Fee(1))), ct);
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, contracts.Reference()]);

        Assert.Contains(application.Errors, e => e.Id == "LEVEE115" && e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("no operation there carries it", StringComparison.Ordinal)
            && e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("as a plain positional record beside the process", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_a_job_keeps_is_held_to_the_same()
    {
        var output = await Probe.CompileAsync("Application", """
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            public enum Plan { Free = 0, Basic = 0 }
            public sealed record Input(string Tenant, Plan Plan);
            public sealed class Run : IProcess<Input>
            {
                public Task RunAsync(Input input, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
            }
            """, "App.Application", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Contains(output.Errors, e => e.Id == "LEVEE115" && e.GetMessage(CultureInfo.InvariantCulture).Contains("names Free and Basic the one value", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""[Operation("activity.watch", "member", Platform = true)]""", false)]
    [InlineData("""[Operation("activity.watch", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.None)]""", true)]
    public async Task A_subscription_only_reads(string attribute, bool refused)
    {
        var output = await CompileWithCollections("PipelineTest", $$"""
            namespace App;
            public sealed record Signal(string Kind);
            {{attribute}} public sealed record Watch : ISubscription<Signal>;
            internal sealed class WatchHandler : ISubscriptionHandler<Watch, Signal>
            {
                public async IAsyncEnumerable<Signal> SubscribeAsync(Watch subscription, SubscriptionContext context, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
                {
                    await Task.Yield();
                    yield return new Signal("turn");
                }
            }
            """, "App.Tests");

        Assert.Equal(refused, output.Ids.Contains("LEVEE104"));
        if (!refused)
        {
            Assert.Empty(output.Errors);
            Assert.Contains("CreateSubscription<global::App.Watch, global::App.Signal>", output.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
        }
    }
}
