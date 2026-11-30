using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;

namespace Levee.Cli.Tests;

/// <summary>
/// The values a generated test's fixtures are made of: one for every member type the contract language allows, each read
/// back by the wire as the platform writes it, and a hole named for what it can't make one of.
/// </summary>
public sealed class SamplesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-samples-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>What a row's members may be made of besides the framework's: an enum, a record, a choice, value objects.</summary>
    private const string Declared = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Levee;

        namespace App.Contracts;

        public enum Plan { Free, Pro }

        public sealed record Line(string Sku, int Quantity);

        [JsonDerivedType(typeof(Card), "card")]
        [JsonDerivedType(typeof(Cash), "cash")]
        public abstract record Payment;

        public sealed record Card(string Last4) : Payment;

        public sealed record Cash() : Payment;

        [JsonConverter(typeof(EmailJson))]
        [ValueObject(typeof(string), Format = "email")]
        public readonly record struct Email(string Value);

        public sealed class EmailJson : JsonConverter<Email>
        {
            public override Email Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
                reader.GetString() is { } text && text.Contains('@') ? new(text) : throw new JsonException("An email has an @.");

            public override void Write(Utf8JsonWriter writer, Email value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
        }

        [JsonConverter(typeof(CountJson))]
        [ValueObject(typeof(int))]
        public readonly record struct Count(int Value);

        public sealed class CountJson : JsonConverter<Count>
        {
            public override Count Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
                reader.GetInt32() is > 0 and var value ? new(value) : throw new JsonException("A count is positive.");

            public override void Write(Utf8JsonWriter writer, Count value, JsonSerializerOptions options) => writer.WriteNumberValue(value.Value);
        }

        [JsonConverter(typeof(ZipJson))]
        [ValueObject(typeof(string), Pattern = "^[0-9]{5}$")]
        public readonly record struct Zip(string Value);

        public sealed class ZipJson : JsonConverter<Zip>
        {
            public override Zip Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);

            public override void Write(Utf8JsonWriter writer, Zip value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
        }

        """;

    /// <summary>Every member type the language allows, as a row's members, but the one held to a pattern.</summary>
    private static readonly (string Type, string Json)[] Types =
    [
        ("byte", "1"), ("sbyte", "1"), ("short", "1"), ("ushort", "1"), ("int", "1"), ("uint", "1"), ("long", "1"), ("ulong", "1"),
        ("decimal", "1"), ("double", "1"), ("float", "1"),
        ("bool", "true"),
        ("char", "\"a\""),
        ("string", "\"Value 1\""),
        ("Guid", "\"00000000-0000-0000-0000-000000000001\""),
        ("DateOnly", "\"2026-11-29\""),
        ("TimeOnly", "\"09:00:00\""),
        ("DateTimeOffset", "\"2026-11-29T09:00:00+00:00\""),
        ("DateTime", "\"2026-11-29T09:00:00Z\""),
        ("TimeSpan", "\"00:05:00\""),
        ("Uri", "\"https://example.com/1\""),
        ("Version", "\"1.1\""),
        ("byte[]", "\"AQ==\""),
        ("Plan", "\"free\""),
        ("uint?", "1"),
        ("string?", "\"Value 1\""),
        ("Plan?", "\"free\""),
        ("Line?", "{\"sku\":\"Sku 1\",\"quantity\":1}"),
        ("Line", "{\"sku\":\"Sku 1\",\"quantity\":1}"),
        ("Payment", "{\"$type\":\"card\",\"last4\":\"Last4 1\"}"),
        ("Email", "\"value1@example.com\""),
        ("Count", "1"),
        ("IReadOnlyList<string>", "[\"Value 1\"]"),
        ("string[]", "[\"Value 1\"]"),
        ("List<Line>", "[{\"sku\":\"Sku 1\",\"quantity\":1}]"),
        ("IReadOnlyList<IReadOnlyList<int>>", "[[1]]"),
        ("IReadOnlyDictionary<string, int>", "{\"Value 1\":1}"),
        ("Dictionary<Guid, Line>", "{\"00000000-0000-0000-0000-000000000001\":{\"sku\":\"Sku 1\",\"quantity\":1}}"),
        ("IReadOnlyDictionary<Plan, Count>", "{\"free\":1}"),
    ];

    public static TheoryData<string, string> Members => [.. Types];

    private Samples Read(string contracts, out ContractTypes types)
    {
        var project = Path.Combine(_dir, "App.Contracts.csproj");
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(Path.Combine(_dir, "Contracts.cs"), contracts);
        types = ContractTypes.Read(project);
        return new Samples(types);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void A_member_of_each_type_the_language_allows_has_a_value_as_the_wire_writes_it(string type, string json)
    {
        var samples = Read(Declared + $"public sealed record Row({type} Value);\n", out var types);

        Assert.Equal($"{{\"value\":{json}}}", samples.Of(types.Find("Row")!, 1));
        Assert.Empty(samples.Holes);
    }

    [Fact]
    public void Each_sample_is_read_back_by_the_wire_and_written_again_as_it_was()
    {
        var members = string.Join(", ", Types.Select((m, i) => $"{m.Type} M{i}"));
        var source = Declared + $"public sealed record Row({members});\n";
        var samples = Read(source, out var types);
        using var build = new Generated();
        var path = build.Compile("Contracts", "App.Contracts", [.. Generated.Framework(Generated.Runtime), .. build.Levee()], Generated.Usings, source);
        var row = Assembly.LoadFrom(path).GetType("App.Contracts.Row", throwOnError: true)!;

        foreach (var n in new[] { 1, 2 })
        {
            var json = samples.Of(types.Find("Row")!, n);
            var read = JsonSerializer.Deserialize(json, row, LeveeJson.Options);

            Assert.Equal(json, JsonSerializer.Serialize(read, row, LeveeJson.Options));
        }
        Assert.Empty(samples.Holes);
    }

    [Fact]
    public void A_member_it_cant_make_a_value_of_is_a_method_the_test_calls_named_for_it_that_throws_until_its_written()
    {
        var samples = Read(Declared + "public sealed record Home(Guid Id, Zip Area, Vendor Seller, IReadOnlyList<Zip> Nearby);\n", out var types);

        var json = samples.Of(types.Find("Home")!, 2);
        var (expression, constant) = Samples.CSharp(json);

        Assert.False(constant);
        Assert.Equal("\"\"\"{\"id\":\"00000000-0000-0000-0000-000000000002\",\"area\":\"\"\" + HomeArea(2) + \"\"\",\"seller\":\"\"\" + HomeSeller(2) + \"\"\",\"nearby\":[\"\"\" + HomeNearby(2) + \"\"\"]}\"\"\"",
            expression);
        Assert.Equal(["Home.Area", "Home.Seller", "Home.Nearby"], samples.Holes.Select(h => h.Member));
        Assert.Contains("written as a string matching ^[0-9]{5}$", samples.Holes.First().Why, StringComparison.Ordinal);
        Assert.Contains("Vendor isn't declared in Contracts", samples.Holes.ElementAt(1).Why, StringComparison.Ordinal);
        Assert.Contains("private static string HomeArea(int n) => throw new NotImplementedException(\"Home.Area is a Zip this test has no value of: write HomeArea,",
            samples.Methods("    "), StringComparison.Ordinal);
    }

    [Fact]
    public void A_fixture_with_no_hole_is_a_constant_and_one_with_text_C_sharp_cant_hold_raw_is_escaped()
    {
        Assert.Equal(("\"\"\"[{\"a\":1}]\"\"\"", true), Samples.CSharp("[{\"a\":1}]"));
        Assert.Equal(("\"\\\"Text 1\\\"\"", true), Samples.CSharp("\"Text 1\""));
        Assert.Equal("\"data: {\\\"a\\\":1}\\n\\n\"", Samples.Literal("data: {\"a\":1}\n\n"));
    }

    [Fact]
    public void A_member_written_under_its_own_name_is_sampled_under_it()
    {
        var samples = Read("""
            using System.Text.Json.Serialization;

            namespace App.Contracts;

            public sealed record Row([property: JsonPropertyName("sku_code")] string Sku, int Count = 1);
            """, out var types);

        Assert.Equal("{\"sku_code\":\"Sku 1\",\"count\":1}", samples.Of(types.Find("Row")!, 1));
        Assert.Equal([false, true], types.Find("Row")!.Positional!.Select(m => m.Defaulted));
    }
}
