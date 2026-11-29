using System.Reflection;

namespace Levee.Analyzers.Tests;

/// <summary>
/// The contract language is checked twice, by LEVEE104 over the source and by the catalog over the wire's metadata at start:
/// each case here goes through both, and the two must agree (but for what only source shows, a constructor's body).
/// </summary>
public sealed class ContractLanguageParityTests
{
    private const string Vo = """
        [System.Text.Json.Serialization.JsonConverter(typeof(QtyJson))][ValueObject(typeof(int))] public readonly record struct Qty(int Value);
        public sealed class QtyJson : System.Text.Json.Serialization.JsonConverter<Qty>
        {
            public override Qty Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => new(r.GetInt32());
            public override void Write(System.Text.Json.Utf8JsonWriter w, Qty q, System.Text.Json.JsonSerializerOptions o) => w.WriteNumberValue(q.Value);
        }

        """;

    private const string TierValue = """
        public enum Plan { Pro, Free }
        [System.Text.Json.Serialization.JsonConverter(typeof(TierJson))][ValueObject(typeof(Plan))] public readonly record struct Tier(Plan Value);
        public sealed class TierJson : System.Text.Json.Serialization.JsonConverter<Tier>
        {
            public override Tier Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => new(System.Text.Json.JsonSerializer.Deserialize<Plan>(ref r, o));
            public override void Write(System.Text.Json.Utf8JsonWriter w, Tier v, System.Text.Json.JsonSerializerOptions o) => System.Text.Json.JsonSerializer.Serialize(w, v.Value, o);
        }

        """;

    // A framework name on a type of the app's: System.Partner.Guid is the app's, whatever its last name says.
    private const string Partner = """
        namespace System { public static class Partner { public readonly record struct Guid(int Value); } }

        """;

    private const string PartnerWire = Partner + """
        [System.Text.Json.Serialization.JsonConverter(typeof(CodeJson))][ValueObject(typeof(System.Partner.Guid))] public readonly record struct Code(int Value);
        public sealed class CodeJson : System.Text.Json.Serialization.JsonConverter<Code>
        {
            public override Code Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => new(r.GetInt32());
            public override void Write(System.Text.Json.Utf8JsonWriter w, Code v, System.Text.Json.JsonSerializerOptions o) => w.WriteNumberValue(v.Value);
        }

        """;

    [Theory]
    // In the language.
    [InlineData("", "int A, string? B, System.Guid C, System.DateOnly D, System.TimeSpan E, System.Version F, System.Uri G", false, false)]
    [InlineData("public enum Size { Small, Large }", "Size A, Size? B", false, false)]
    [InlineData(Vo, "Qty A, Qty? B, System.Collections.Generic.List<Qty> C", false, false)]
    [InlineData("", "int[][] A, System.Collections.Generic.IReadOnlyList<int> B, System.Collections.Generic.HashSet<string> C", false, false)]
    [InlineData("", "System.Collections.Generic.Dictionary<System.Version, int> A, System.Collections.Generic.IReadOnlyDictionary<System.Guid, string> B", false, false)]
    [InlineData("public sealed record Folder(string Name, Folder? Parent = null);", "Folder A", false, false)]
    [InlineData("public sealed record Line(int Sku, [property: System.Text.Json.Serialization.JsonPropertyName(\"qty\")] int Quantity);", "Line A", false, false)]
    [InlineData("[System.Text.Json.Serialization.JsonDerivedType(typeof(Card), \"card\")] public abstract record Pay; public sealed record Card(string Last4) : Pay;", "Pay A", false, false)]
    [InlineData("public enum Size { Small, Large }", "Size A = Size.Large, Size? B = null, int C = 2, string? D = null", false, false)]
    [InlineData("[Levee.Retired(\"score\")] public sealed record Player(string Name, string Grade = \"\");", "Player A", false, false)]
    // Outside it, in both.
    [InlineData("public enum Size { Small = 1, Large = 1 }", "Size A", true, false)]
    [InlineData("", "int B, System.Guid A = default", true, false)]
    [InlineData("public enum Size { Small, Large }", "Size A = (Size)5", true, false)]
    [InlineData("", "double A = double.NaN", true, false)]
    [InlineData("public enum Plan { Pro, PRO }", "Plan A", true, false)]
    [InlineData("public enum Plan { [System.Text.Json.Serialization.JsonStringEnumMemberName(\"basic\")] Free, Basic }", "Plan A", true, false)]
    [InlineData("", "int Ab, int AB", true, false)]
    [InlineData("public sealed record Line([property: System.Text.Json.Serialization.JsonPropertyName(\"sku\")] int Code, int Sku);", "Line A", true, false)]
    [InlineData("public sealed record Line([property: System.Text.Json.Serialization.JsonPropertyName(\"Sku\")] int Code, int Sku);", "Line A", true, false)]
    [InlineData("", "string A = null!", true, false)]
    [InlineData("[Levee.Retired(\"score\")] public sealed record Player(string Score);", "Player A", true, false)]
    [InlineData("[Levee.Retired(null!)] public sealed record Player(string Name);", "Player A", true, false)]
    [InlineData("[Levee.Retired(\"\")] public sealed record Player(string Name);", "Player A", true, false)]
    [InlineData("[Levee.Retired(\"score\")] public sealed record Player([property: System.Text.Json.Serialization.JsonPropertyName(\"Score\")] int Points);", "Player A", true, false)]
    [InlineData("[Levee.Retired(\"cash\")][System.Text.Json.Serialization.JsonDerivedType(typeof(Card), \"card\")] public abstract record Pay; public sealed record Card(string Last4) : Pay;", "Pay A", true, false)]
    [InlineData("public sealed record Box<T>(T Item = default!) where T : class;", "Box<string> A", true, false)]
    [InlineData("", "string A = \"\\ud800\"", true, false)]
    [InlineData("", "System.Collections.Generic.Dictionary<Levee.Unit, int> A", true, false)]
    [InlineData("", "System.Collections.Generic.IReadOnlySet<int> A", true, false)]
    [InlineData("", "int[,] A", true, false)]
    [InlineData("", "System.Collections.ObjectModel.ReadOnlyCollection<int> A", true, false)]
    [InlineData("", "object A", true, false)]
    [InlineData("public interface IThing { int Size { get; } }", "IThing A", true, false)]
    [InlineData("public readonly record struct Point(int X, int Y);", "Point A", true, false)]
    [InlineData("public sealed class Bag { public int Size { get; set; } }", "Bag A", true, false)]
    [InlineData("[System.Text.Json.Serialization.JsonDerivedType(typeof(Card))] public abstract record Pay; public sealed record Card(string Last4) : Pay;", "Pay A", true, false)]
    [InlineData("[System.Text.Json.Serialization.JsonDerivedType(typeof(Card), \"card\")] public abstract record Pay(int Amount); public sealed record Card(int Amount, string Last4) : Pay(Amount);", "Pay A", true, false)]
    [InlineData("[System.Text.Json.Serialization.JsonDerivedType(typeof(Card), \"card\")] public abstract record Pay { public int Amount { get; init; } } public sealed record Card(string Last4) : Pay;", "Pay A", true, false)]
    [InlineData("public record Counts(int Ordered); public sealed record Q(int Ordered, int Delivered) : Counts(Ordered);", "Q A", true, false)]
    [InlineData("public sealed record Order(int Quantity, int Price) { public int Total => Quantity * Price; }", "Order A", true, false)]
    [InlineData("public sealed record Amount { public int Value { get; init; } }", "Amount A", true, false)]
    [InlineData("public sealed record Money { public int Amount { get; } public Money(int amount) => Amount = amount; }", "Money A", true, true)]
    [InlineData("[System.Flags] public enum Tags { None = 0, Red = 1, Blue = 2 }", "Tags A", true, false)]
    [InlineData("[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<Plan>))] public enum Plan { Pro, Free }", "Plan A", true, false)]
    [InlineData("public enum Plan { [System.Text.Json.Serialization.JsonStringEnumMemberName(\"pro-plan\")] Pro, Free }", "Plan A", true, false)]
    [InlineData(TierValue, "Tier A, Tier? B", true, false)]
    [InlineData("[System.Text.Json.Serialization.JsonDerivedType(typeof(Card), \"x\")][System.Text.Json.Serialization.JsonDerivedType(typeof(Cash), \"x\")] public abstract record Pay; public sealed record Card(string Last4) : Pay; public sealed record Cash(int Amount) : Pay;", "Pay A", true, false)]
    [InlineData("[System.Text.Json.Serialization.JsonDerivedType(typeof(Card), \"a\")][System.Text.Json.Serialization.JsonDerivedType(typeof(Card), \"b\")] public abstract record Pay; public sealed record Card(string Last4) : Pay;", "Pay A", true, false)]
    [InlineData("[System.Text.Json.Serialization.JsonDerivedType(typeof(Card), \"1\")][System.Text.Json.Serialization.JsonDerivedType(typeof(Cash), 1)] public abstract record Pay; public sealed record Card(string Last4) : Pay; public sealed record Cash(int Amount) : Pay;", "Pay A", false, false)]
    [InlineData("public sealed record Line([property: System.Text.Json.Serialization.JsonIgnore] int Sku);", "Line A", true, false)]
    [InlineData(Alpha4AuditTests.ValueCase, "Shape A", true, false)]
    [InlineData(PartnerWire, "Code A", true, false)]
    [InlineData(Partner, "System.Partner.Guid A", true, false)]
    [InlineData("namespace System { public readonly record struct Guid(int Value); }", "System.Guid A", true, false)]
    [InlineData("[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip)] public sealed record Line(int Sku);", "Line A", true, false)]
    // What only the source shows: a parameter's member declared again, set from something else.
    [InlineData("public sealed record Q(int Ordered, int Delivered) { public int Ordered { get; init; } = Delivered; }", "Q A", true, true)]
    public async Task The_build_and_the_catalog_agree_on_the_contract_language(string types, string members, bool refused, bool sourceOnly)
    {
        var name = $"Parity{(types + members).GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $$"""
            using Levee;
            {{types}}
            [Operation("parity.check", "member", Platform = true)] public sealed record Check({{members}}) : IOperation<int>;
            """, name, GeneratorTests.Levee);
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        var built = output.Ids.Contains("LEVEE104");

        using var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var check = Assembly.Load(image.ToArray()).GetType("Check", throwOnError: true)!;
        var prove = typeof(OperationCatalog).GetMethod("Prove", BindingFlags.NonPublic | BindingFlags.Static, [typeof(IEnumerable<(string, Type)>), typeof(bool)])!;
        var started = Record.Exception(() => prove.Invoke(null, [new[] { ("parity.check", check) }, true])) is null;

        Assert.Equal(refused, built);
        Assert.Equal(sourceOnly ? true : !refused, started);
    }

    /// <summary>Every scalar of the language, as Levee's own <c>ContractLanguage</c> lists it, with whether a value object may write it.</summary>
    public static TheoryData<string, bool> Scalars()
    {
        var language = typeof(OperationCatalog).Assembly.GetType("Levee.ContractLanguage", throwOnError: true)!;
        var scalars = (HashSet<string>)language.GetField("Scalars")!.GetValue(null)!;
        var wires = (HashSet<string>)language.GetField("ValueWires")!.GetValue(null)!;
        var data = new TheoryData<string, bool>();
        foreach (var scalar in scalars.Order(StringComparer.Ordinal))
        {
            data.Add(scalar, wires.Contains(scalar));
        }
        return data;
    }

    /// <summary>A value object's wire: the build and the catalog at start admit the one set (<c>ContractLanguage.ValueWires</c>).</summary>
    [Theory]
    [MemberData(nameof(Scalars))]
    public async Task The_build_and_the_catalog_agree_on_what_a_value_object_writes(string wire, bool admitted)
    {
        var name = $"Wire{wire.GetHashCode(StringComparison.Ordinal):x8}";
        var output = await Probe.CompileAsync(new Probe.Settings("Contracts"), $$"""
            using Levee;
            [System.Text.Json.Serialization.JsonConverter(typeof(VJson))][ValueObject(typeof({{wire}}))] public readonly record struct V(int Value);
            public sealed class VJson : System.Text.Json.Serialization.JsonConverter<V>
            {
                public override V Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => throw new System.NotSupportedException();
                public override void Write(System.Text.Json.Utf8JsonWriter w, V v, System.Text.Json.JsonSerializerOptions o) => throw new System.NotSupportedException();
            }
            [Operation("parity.wire", "member", Platform = true)] public sealed record Check(V A) : IOperation<int>;
            """, name, GeneratorTests.Levee);
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));

        using var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var check = Assembly.Load(image.ToArray()).GetType("Check", throwOnError: true)!;
        var prove = typeof(OperationCatalog).GetMethod("Prove", BindingFlags.NonPublic | BindingFlags.Static, [typeof(IEnumerable<(string, Type)>), typeof(bool)])!;
        var started = Record.Exception(() => prove.Invoke(null, [new[] { ("parity.wire", check) }, true])) is null;

        Assert.Equal(!admitted, output.Ids.Contains("LEVEE104"));
        Assert.Equal(admitted, started);
    }
}

public sealed class ReferencedOperationTests
{
    [Theory]
    [InlineData("public sealed record Amount(int Value);", false)]
    [InlineData("public sealed record Amount { public int Value { get; } }", true)]
    public async Task An_operation_composed_from_another_assembly_is_judged_where_its_declared_and_never_left_out(string amount, bool refused)
    {
        var contracts = await Probe.CompileAsync(new Probe.Settings("Contracts"), $$"""
            using Levee;
            {{amount}}
            [Operation("prices.set", "member", Platform = true)] public sealed record SetPrice(Amount Price) : IOperation<int>;
            """, "Acme.Contracts", GeneratorTests.Levee);
        var composition = await Probe.CompileAsync(new Probe.Settings("Composition"), "internal static class Wiring;", "Acme.Composition",
            GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, contracts.Reference());

        // Judged where it's declared, from its source; where it's composed, metadata hides its private members, so it's
        // carried as declared and the catalog checks it again at start.
        Assert.Equal(refused, contracts.Ids.Contains("LEVEE104"));
        Assert.DoesNotContain("LEVEE104", composition.Ids);
        Assert.Contains("prices.set", composition.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
    }
}
