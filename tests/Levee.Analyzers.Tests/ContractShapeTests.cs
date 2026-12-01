using System.Text.Json;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// What the generator writes of each operation's contract, for <c>dotnet levee catalog</c> to read from the build: the wire's
/// shape, as only the source knows it.
/// </summary>
public sealed class ContractShapeTests
{
    private const string Order = """
        using System.Collections.Generic;
        using System.Text.Json.Serialization;
        using Levee;
        namespace App;
        public enum Tier { Free, ProPlus }
        [JsonConverter(typeof(ZipJson))][ValueObject(typeof(string), Pattern = "^[0-9]{5}$")] public readonly record struct Zip(string Value);
        public sealed class ZipJson : JsonConverter<Zip>
        {
            public override Zip Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => new(r.GetString()!);
            public override void Write(System.Text.Json.Utf8JsonWriter w, Zip z, System.Text.Json.JsonSerializerOptions o) => w.WriteStringValue(z.Value);
        }
        [JsonDerivedType(typeof(Card), "card")][JsonDerivedType(typeof(Cash), 2)] public abstract record Pay;
        public sealed record Card(string Last4) : Pay;
        public sealed record Cash : Pay;
        public sealed record Folder(string Name, Folder? Parent = null);
        public sealed record Page<T>(IReadOnlyList<T> Items, T First, int Total);
        public sealed record Line(int Sku, [property: JsonPropertyName("qty")] int Quantity);
        [Operation("orders.place", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
        public sealed record PlaceOrder(string URLValue, Tier Tier, Zip? Zip, Pay Pay, Folder Folder, List<Line> Lines, Dictionary<string, int?> Counts,
            Tier[] Tiers, string? Note = null, int Size = 1) : IOperation<Page<Line>?>;
        """;

    private static readonly JsonSerializerOptions Unescaped = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Compact(string json) => JsonSerializer.Serialize(JsonDocument.Parse(json).RootElement, Unescaped);

    private static string Contract(Probe.Output output, string operation) =>
        (string)output.Compilation.Assembly.GetAttributes()
            .Single(a => a.AttributeClass?.ToDisplayString() == "Levee.LeveeContractAttribute"
                && ((INamedTypeSymbol)a.ConstructorArguments[0].Value!).ToDisplayString() == operation)
            .ConstructorArguments[1].Value!;

    [Fact]
    public async Task Each_operation_carries_its_contract_as_the_wire_holds_it()
    {
        var output = await Probe.CompileAsync("Contracts", Order, "App", GeneratorTests.Levee);

        Assert.Empty(output.Errors);
        Assert.Equal(Compact("""
            {
              "input": "App.PlaceOrder",
              "result": "App.Page<App.Line?>?",
              "replayable": true,
              "types": {
                "App.Card": { "kind": "record", "members": [{ "name": "last4", "type": "string" }] },
                "App.Cash": { "kind": "record", "members": [] },
                "App.Folder": { "kind": "record", "members": [
                  { "name": "name", "type": "string" },
                  { "name": "parent", "type": "App.Folder?", "default": null }] },
                "App.Line": { "kind": "record", "members": [
                  { "name": "sku", "type": "int" },
                  { "name": "qty", "type": "int" }] },
                "App.Page<App.Line?>": { "kind": "record", "members": [
                  { "name": "items", "type": "list<App.Line?>" },
                  { "name": "first", "type": "App.Line?" },
                  { "name": "total", "type": "int" }] },
                "App.Pay": { "kind": "choice", "cases": [
                  { "discriminator": "card", "type": "App.Card" },
                  { "discriminator": 2, "type": "App.Cash" }] },
                "App.PlaceOrder": { "kind": "record", "members": [
                  { "name": "urlValue", "type": "string" },
                  { "name": "tier", "type": "App.Tier" },
                  { "name": "zip", "type": "App.Zip?" },
                  { "name": "pay", "type": "App.Pay" },
                  { "name": "folder", "type": "App.Folder" },
                  { "name": "lines", "type": "list<App.Line?>" },
                  { "name": "counts", "type": "map<string, int?>" },
                  { "name": "tiers", "type": "list<App.Tier>" },
                  { "name": "note", "type": "string?", "default": null },
                  { "name": "size", "type": "int", "default": 1 }] },
                "App.Tier": { "kind": "enum", "values": ["free", "proPlus"] },
                "App.Zip": { "kind": "value", "wire": "string", "format": null, "pattern": "^[0-9]{5}$" }
              }
            }
            """), Contract(output, "App.PlaceOrder"));
    }

    [Fact]
    public async Task A_members_description_is_its_own_else_its_wire_names_term_in_its_assemblys_vocabulary()
    {
        var output = await Probe.CompileAsync("Contracts", """
            using System.ComponentModel;
            using System.Text.Json.Serialization;
            using Levee;
            [assembly: Vocabulary(typeof(App.Terms))]
            namespace App;
            public static class Terms
            {
                [Description("Given name, e.g. 'Avery'.")] public const string FirstName = "firstName";
                [Description("Family name.")] public const string LastName = "lastName";
                [Description("The ZIP the person lives at.")] public const string Zip = "zip_code";
                public const string Undescribed = "nickname";
            }
            [Operation("people.find", "member", Platform = true)]
            public sealed record FindPerson(string FirstName, [property: Description("Surname as on record.")] string LastName,
                [property: JsonPropertyName("zip_code")] string Zip, string Nickname, string Unlisted) : IOperation<int>;
            """, "App", GeneratorTests.Levee);

        Assert.Empty(output.Errors);
        Assert.Contains(Compact("""
            [{ "name": "firstName", "type": "string", "description": "Given name, e.g. 'Avery'." },
             { "name": "lastName", "type": "string", "description": "Surname as on record." },
             { "name": "zip_code", "type": "string", "description": "The ZIP the person lives at." },
             { "name": "nickname", "type": "string" },
             { "name": "unlisted", "type": "string" }]
            """), Contract(output, "App.FindPerson"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_byte_array_is_named_as_the_base64_string_the_wire_writes_and_any_other_array_as_a_list()
    {
        var output = await Probe.CompileAsync("Contracts", """
            using System.Collections.Generic;
            using Levee;
            namespace App;
            [Operation("files.put", "member", Platform = true)] public sealed record Put(byte[] Body, byte[]? Thumb, List<byte> Raw, int[] Sizes) : IOperation<int>;
            """, "App", GeneratorTests.Levee);

        Assert.Empty(output.Errors);
        Assert.Contains("""[{"name":"body","type":"bytes"},{"name":"thumb","type":"bytes?"},{"name":"raw","type":"list<byte>"},{"name":"sizes","type":"list<int>"}]""",
            Contract(output, "App.Put"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("System.Memory<byte>")]
    [InlineData("System.ReadOnlyMemory<byte>")]
    public async Task Bytes_the_wire_writes_as_a_string_but_no_list_reads_back_are_outside_the_language(string member)
    {
        var output = await Probe.CompileAsync("Contracts", $$"""
            using Levee;
            namespace App;
            [Operation("files.put", "member", Platform = true)] public sealed record Put({{member}} Body) : IOperation<int>;
            """, "App", GeneratorTests.Levee);

        Assert.Contains("LEVEE104", output.Ids);
    }

    [Fact]
    public async Task A_type_in_the_global_namespace_is_named_so_it_never_reads_as_a_scalar()
    {
        var output = await Probe.CompileAsync("Contracts", """
            using Levee;
            public sealed record Guid(string Value);
            [Operation("ids.make", "member", Platform = true)] public sealed record MakeId : IOperation<Guid>;
            """, "App", GeneratorTests.Levee);

        Assert.Empty(output.Errors);
        Assert.Contains("\"result\":\"global::Guid\"", Contract(output, "MakeId"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_members_name_is_cased_as_the_wire_cases_it()
    {
        string[] names = ["Id", "IDs", "URLValue", "IOStream", "already", "X", "ABC", "A1b", "TenantKey"];
        var output = await Probe.CompileAsync("Contracts", $$"""
            using Levee;
            namespace App;
            [Operation("names.check", "member", Platform = true)] public sealed record Names({{string.Join(", ", names.Select(n => $"int {n}"))}}) : IOperation<int>;
            """, "App", GeneratorTests.Levee);

        Assert.Empty(output.Errors);
        var members = JsonDocument.Parse(Contract(output, "App.Names")).RootElement.GetProperty("types").GetProperty("App.Names").GetProperty("members");
        Assert.Equal(names.Select(JsonNamingPolicy.CamelCase.ConvertName), members.EnumerateArray().Select(m => m.GetProperty("name").GetString()));
    }

    [Theory]
    [InlineData("[assembly: Levee.LeveeContract(typeof(App.Ping), \"{}\")]", true)]
    [InlineData("[assembly: Levee.LeveeHandles(typeof(App.Ping))]", true)]
    [InlineData("[assembly: Levee.LeveeRefuses(\"access.denied\")]", true)]
    [InlineData("[assembly: Levee.LeveeServes(typeof(App.Ping))]", true)]
    [InlineData("[assembly: Levee.LeveeEvent(typeof(App.Ping), \"{}\")]", true)]
    [InlineData("[assembly: System.Reflection.AssemblyDescription(\"pings\")]", false)]
    public async Task What_the_generator_writes_on_an_assembly_is_never_written_by_hand(string attribute, bool refused)
    {
        var output = await Probe.CompileAsync("Contracts", $$"""
            {{attribute}}
            namespace App;
            [Levee.Operation("health.ping", "anyone", Unscoped = true)] public sealed record Ping : Levee.IOperation<int>;
            """, "App", GeneratorTests.Levee);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused ? ["LEVEE020"] : [], output.Ids.Distinct());
    }
}
