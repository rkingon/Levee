using View = Levee.Cli.CatalogCommand.OperationView;

namespace Levee.Cli.Tests;

/// <summary>The published catalog's own language: how it names a type, and the one way it's written.</summary>
public sealed class CatalogFileTests
{
    [Theory]
    [InlineData("string")]
    [InlineData("int?")]
    [InlineData("Unit")]
    [InlineData("list<App.Line?>")]
    [InlineData("map<string, list<int?>>?")]
    [InlineData("App.Page<App.Line?>?")]
    [InlineData("App.Pair<map<Guid, string?>, int>")]
    [InlineData("global::Guid")]
    [InlineData("bytes?")]
    [InlineData("App.Outer<int>.Row")]
    [InlineData("App.Outer<map<string, int?>>.Row<App.Line?>?")]
    public void A_type_reads_back_as_it_was_written(string type) => Assert.Equal(type, TypeRef.Parse(type).ToString());

    [Fact]
    public void A_type_is_a_scalar_a_collection_or_one_of_the_apps()
    {
        Assert.Equal(new ScalarRef("Guid", false), TypeRef.Parse("Guid"));
        Assert.Equal(new NamedRef("global::Guid", false), TypeRef.Parse("global::Guid"));
        Assert.Equal(new MapRef(new ScalarRef("string", false), new ListRef(new NamedRef("App.Line", true), false), true), TypeRef.Parse("map<string, list<App.Line?>>?"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Line")]
    [InlineData("list<int")]
    [InlineData("list<int>>")]
    [InlineData("map<int>")]
    [InlineData("string<int>")]
    [InlineData("list <int>")]
    [InlineData("map<string,int>")]
    public void What_isnt_a_type_is_refused(string type) => Assert.Throws<FormatException>(() => TypeRef.Parse(type));

    private static View Ping(string result = "App.Pong") => new("health.ping", "anyone", Effects.Read, Idempotency.Safe, Platform: false, OperationScope.Unscoped, Internal: false, Streams: false,
        Handled: true, "Answers.", "App.Ping", TypeRef.Parse(result), Replayable: true, [], ["access.unconfigured"],
        new Dictionary<string, TypeShape>(StringComparer.Ordinal) { ["App.Ping"] = new RecordShape([]), ["App.Pong"] = new RecordShape([new("at", TypeRef.Parse("DateTimeOffset"))]) });

    [Fact]
    public void It_is_written_one_way_indented_with_its_own_line_endings_and_reads_back()
    {
        var text = CatalogFile.Serialize(new([Ping()]));

        Assert.StartsWith("[\n  {\n    \"name\": \"health.ping\",\n", text, StringComparison.Ordinal);
        Assert.EndsWith("]\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        Assert.Contains("\"result\": \"App.Pong\"", text, StringComparison.Ordinal);
        Assert.Equal(text, CatalogFile.Serialize(CatalogFile.Parse(text, "catalog.json")));
    }

    [Theory]
    [InlineData("\"summary\": \"Answers.\",", "\"summary\": \"Answers.\", \"owner\": \"me\",", "owner")]
    [InlineData("\"result\": \"App.Pong\"", "\"result\": \"App.Gone\"", "health.ping names App.Gone, which its types don't describe")]
    [InlineData("\"result\": \"App.Pong\"", "\"result\": \"Pong\"", "Pong is neither a scalar")]
    [InlineData("\"idempotency\": \"safe\"", "\"idempotency\": \"maybe\"", "$[0].idempotency")]
    [InlineData("\"effects\": \"read\"", "\"effects\": \"read|teleport\"", "'teleport' isn't an effect")]
    [InlineData("\"effects\": \"read\"", "\"effects\": \"write|read\"", "isn't how the catalog writes read|write")]
    [InlineData("\"scope\": \"unscoped\"", "\"scope\": \"tenant\"", "$[0].scope")]
    [InlineData("\"refusals\": [\n      \"access.unconfigured\"\n    ]", "\"refusals\": [null]", "health.ping: its refusals hold null")]
    [InlineData("\"errors\": []", "\"errors\": [null]", "health.ping: its errors hold null")]
    [InlineData("\"members\": []", "\"members\": [null]", "health.ping: its type App.Ping holds null")]
    [InlineData("\"name\": \"at\",", "\"name\": \"at\", \"type\": \"string\" }, { \"name\": \"AT\",", "health.ping: its type App.Pong names at and AT twice")]
    public void One_edited_by_hand_into_something_else_is_refused(string from, string to, string why)
    {
        var text = CatalogFile.Serialize(new([Ping()])).Replace(from, to, StringComparison.Ordinal);

        var refused = Assert.Throws<CliException>(() => CatalogFile.Parse(text, "catalog.json"));

        Assert.StartsWith("catalog.json isn't a catalog dotnet levee catalog writes", refused.Message, StringComparison.Ordinal);
        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: write it again, dotnet levee catalog --write, and review the change.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_default_holding_a_line_or_paragraph_separator_is_written_as_it_is_and_reads_back()
    {
        // Escaped in the source, so the record's default is the separators themselves, which JSON carries unescaped.
        var separators = $"a{(char)0x2028}b{(char)0x2029}c";
        var escaped = separators.Replace(((char)0x2028).ToString(), "\\" + "u2028", StringComparison.Ordinal)
            .Replace(((char)0x2029).ToString(), "\\" + "u2029", StringComparison.Ordinal);
        var put = Generated.Published($$"""
            using Levee;
            namespace App;
            [Operation("notes.put", "member", Platform = true)] public sealed record Put(string Mark = "{{escaped}}") : IOperation<int>;
            """);

        var text = CatalogFile.Serialize(put);
        var read = CatalogFile.Parse(text, "catalog.json");

        Assert.Equal(text, CatalogFile.Serialize(read));
        Assert.Equal(separators, System.Text.Json.JsonDocument.Parse(((RecordShape)read.Operations.Single().Types["App.Put"]).Members.Single().Default!.Json).RootElement.GetString());
        // What's written is what diff compares: the build against its own catalog, as committed and as a CRLF checkout has it.
        Assert.Empty(CatalogDiff.Of(text, "catalog.json", put));
        Assert.Empty(CatalogDiff.Of(text.Replace("\n", "\r\n", StringComparison.Ordinal), "catalog.json", put));
    }

    [Theory]
    [InlineData("[null]", "an operation is null")]
    [InlineData("null", "it's null")]
    public void One_that_holds_null_where_its_writer_never_does_is_refused_never_thrown_on(string text, string why)
    {
        var refused = Assert.Throws<CliException>(() => CatalogFile.Parse(text, "catalog.json"));

        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void One_naming_an_operation_twice_is_refused()
    {
        var refused = Assert.Throws<CliException>(() => CatalogFile.Parse(CatalogFile.Serialize(new([Ping(), Ping()])), "catalog.json"));

        Assert.Contains("health.ping is in it twice", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_choice_naming_two_cases_by_one_discriminator_is_no_catalog_and_diff_says_so_rather_than_throwing()
    {
        var choice = Ping("App.Shape") with
        {
            Types = new Dictionary<string, TypeShape>(StringComparer.Ordinal)
            {
                ["App.Ping"] = new RecordShape([]),
                ["App.Shape"] = new ChoiceShape([new(new("x", null), new NamedRef("App.Circle", false)), new(new("x", null), new NamedRef("App.Square", false))]),
                ["App.Circle"] = new RecordShape([]),
                ["App.Square"] = new RecordShape([]),
            },
        };
        var text = CatalogFile.Serialize(new([choice]));

        var refused = Assert.Throws<CliException>(() => CatalogDiff.Of(text, "catalog.json", new([choice])));

        Assert.Contains("health.ping: its type App.Shape names x twice", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_choice_naming_one_case_by_two_discriminators_is_no_catalog()
    {
        var choice = Ping("App.Shape") with
        {
            Types = new Dictionary<string, TypeShape>(StringComparer.Ordinal)
            {
                ["App.Ping"] = new RecordShape([]),
                ["App.Shape"] = new ChoiceShape([new(new("a", null), new NamedRef("App.Circle", false)), new(new("b", null), new NamedRef("App.Circle", false))]),
                ["App.Circle"] = new RecordShape([]),
            },
        };

        var refused = Assert.Throws<CliException>(() => CatalogDiff.Of(CatalogFile.Serialize(new([choice])), "catalog.json", new([choice])));

        Assert.Contains("health.ping: its type App.Shape names App.Circle twice", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A case is a subtype, never null: <c>App.Circle?</c> beside <c>App.Circle</c> is the one subtype under two names.</summary>
    [Theory]
    [InlineData(true, "A choice's case is one of the app's records, never null, and App.Circle? isn't")]
    [InlineData(false, "health.ping's choice names App.Line as a case, which is an enum")]
    public void A_choice_case_that_isnt_a_record_never_null_is_no_catalog(bool nullable, string why)
    {
        var choice = Ping("App.Shape") with
        {
            Types = new Dictionary<string, TypeShape>(StringComparer.Ordinal)
            {
                ["App.Ping"] = new RecordShape([]),
                ["App.Shape"] = new ChoiceShape([new(new("a", null), new NamedRef("App.Circle", false)),
                    new(new("b", null), nullable ? new NamedRef("App.Circle", true) : new NamedRef("App.Line", false))]),
                ["App.Circle"] = new RecordShape([]),
                ["App.Line"] = new EnumShape(["straight"]),
            },
        };

        var refused = Assert.Throws<CliException>(() => CatalogDiff.Of(CatalogFile.Serialize(new([choice])), "catalog.json", new([choice])));

        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A value object is a scalar on the wire, so a wire that's anything else, itself included, is no catalog, and never walked.</summary>
    [Theory]
    [InlineData("App.Pong")]
    [InlineData("string?")]
    [InlineData("list<int>")]
    [InlineData("Unit")]
    [InlineData("Version")]
    public void A_value_whose_wire_isnt_one_scalar_is_no_catalog(string wire)
    {
        var value = Ping() with
        {
            Types = new Dictionary<string, TypeShape>(StringComparer.Ordinal) { ["App.Ping"] = new RecordShape([]), ["App.Pong"] = new ValueShape(new("string", false), null, null) },
        };
        var text = CatalogFile.Serialize(new([value])).Replace("\"wire\": \"string\"", $"\"wire\": \"{wire}\"", StringComparison.Ordinal);

        var refused = Assert.Throws<CliException>(() => CatalogDiff.Of(text, "catalog.json", new([value])));

        Assert.Contains("A value object's wire is one scalar", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The catalog reads a value object's wire by the generator's own set (<c>ContractLanguage.ValueWires</c>), every scalar judged.</summary>
    [Fact]
    public void A_value_objects_wire_is_read_by_the_set_the_generator_writes_by()
    {
        foreach (var (metadata, name) in ContractLanguage.ScalarNames)
        {
            var value = Ping() with
            {
                Types = new Dictionary<string, TypeShape>(StringComparer.Ordinal) { ["App.Ping"] = new RecordShape([]), ["App.Pong"] = new ValueShape(new(name, false), null, null) },
            };
            var text = CatalogFile.Serialize(new([value]));

            var read = Record.Exception(() => CatalogDiff.Of(text, "catalog.json", new([value]))) is null;

            Assert.True(ContractLanguage.ValueWires.Contains(metadata) == read, $"{name}: read {read}");
        }
    }
}
