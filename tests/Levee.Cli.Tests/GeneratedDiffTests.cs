using System.Text.Json;

namespace Levee.Cli.Tests;

/// <summary>
/// Two versions of one contract, each compiled with Levee's generator and read as a build is, then compared: what the diff
/// sees is what the generator wrote, so a shape the generator names wrong is a change the diff can't see.
/// </summary>
public sealed class GeneratedDiffTests
{
    private static string Put(string members, string types = "") => $$"""
        using Levee;
        namespace App;
        {{types}}
        [Operation("files.put", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
        public sealed record Put({{members}}) : IOperation<int>;
        """;

    private static IReadOnlyList<CatalogChange> Changes(string was, string now) => CatalogDiff.Between(Generated.Published(was), Generated.Published(now));

    private const string Converter = """
        public sealed class CodeJson : System.Text.Json.Serialization.JsonConverter<Code>
        {
            public override Code Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => throw new System.NotSupportedException();
            public override void Write(System.Text.Json.Utf8JsonWriter w, Code v, System.Text.Json.JsonSerializerOptions o) => throw new System.NotSupportedException();
        }
        """;

    private const string Choice = """
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "1")][System.Text.Json.Serialization.JsonDerivedType(typeof(Square), 1)]
        public abstract record Shape;
        public sealed record Circle(int R) : Shape;
        public sealed record Square(int Side, Shape? Inner = null) : Shape;
        """;

    private const string ValueCase = """
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "c")][System.Text.Json.Serialization.JsonDerivedType(typeof(Code), "k")]
        public abstract record Shape;
        public sealed record Circle(int R) : Shape;
        [System.Text.Json.Serialization.JsonConverter(typeof(CodeJson))][ValueObject(typeof(string))] public sealed record Code(string Value) : Shape;
        """ + Converter;

    private const string Partner = "namespace System { public static class Partner { public readonly record struct Guid(int Value); } }";

    private const string Values = """
        public enum Size { Small, Large }
        [System.Text.Json.Serialization.JsonConverter(typeof(CodeJson))][ValueObject(typeof(System.Guid), Format = "uuid")] public readonly record struct Code(System.Guid Value);
        namespace App { public static class Outer<T> { public sealed record Row(T Value, int Count = 2); } }
        """ + Converter;

    /// <summary>
    /// What the build publishes, its own parse reads: each refusal the catalog's parse makes of a shape, the generator makes of
    /// the source that would publish it, so no clean build writes a catalog its next <c>diff</c> refuses.
    /// </summary>
    [Theory]
    [InlineData(Choice, "Shape A", false)]
    [InlineData(Values, "Size A, Code B, Code? C, App.Outer<int>.Row D, Dictionary<Size, Code> E, byte[] F, string G = \"a\\u2028b\", Size? H = Size.Large", false)]
    [InlineData(ValueCase, "Shape A", true)]
    [InlineData(Partner, "System.Partner.Guid A", true)]
    [InlineData(Partner + "\n[System.Text.Json.Serialization.JsonConverter(typeof(CodeJson))][ValueObject(typeof(System.Partner.Guid))] public readonly record struct Code(int Value);\n" + Converter, "Code A", true)]
    public void What_the_generator_publishes_its_own_parse_reads_or_the_generator_refuses_it(string types, string members, bool refused)
    {
        var source = $$"""
            using Levee;
            {{types}}
            namespace App
            {
                [Operation("files.put", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
                public sealed record Put({{members}}) : IOperation<int>;
            }
            """;

        if (refused)
        {
            Assert.Contains("LEVEE104", Generated.Refusals(source));
            return;
        }
        Assert.Empty(Generated.Refusals(source));
        var catalog = Generated.Published(source);
        Assert.Empty(CatalogDiff.Of(CatalogFile.Serialize(catalog), CatalogFile.Name, catalog));
    }

    private static string Edit(string versioned) => $$"""
        using Levee;
        namespace App;
        [Operation("notes.edit", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
        public sealed record Edit(Guid Id, string Text, uint ExpectedVersion) : IOperation<int>{{versioned}};
        """;

    private const string Versioned = ", IVersionedOperation<Guid> { Guid IVersionedOperation<Guid>.RootId => Id; }";

    /// <summary>
    /// The input's shape is the same either way, so only the catalog's record of the precondition sees it dropped: the client
    /// still sends the version it saw, and a stale edit it sends is applied.
    /// </summary>
    [Fact]
    public void A_version_precondition_dropped_from_a_published_operation_is_breaking()
    {
        var published = Generated.Published(Edit(Versioned));
        Assert.True(Assert.Single(published.Operations).Versioned);
        Assert.Contains("\"versioned\": true", CatalogFile.Serialize(published), StringComparison.Ordinal);
        Assert.DoesNotContain("versioned", CatalogFile.Serialize(Generated.Published(Edit(""))), StringComparison.Ordinal);

        var dropped = Assert.Single(Changes(Edit(Versioned), Edit("")));
        var added = Assert.Single(Changes(Edit(""), Edit(Versioned)));

        Assert.True(dropped.Breaking);
        Assert.StartsWith("no longer held to the version its caller saw (IVersionedOperation)", dropped.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: keep App.Edit an IVersionedOperation<YourRootId>", dropped.Message, StringComparison.Ordinal);
        Assert.False(added.Breaking);
        Assert.Empty(CatalogDiff.Of(CatalogFile.Serialize(published), CatalogFile.Name, CatalogFile.Parse(CatalogFile.Serialize(published), CatalogFile.Name)));
    }

    private static string Described(string vocabulary) => $$"""
        using Levee;
        {{(vocabulary.Length == 0 ? "" : "[assembly: Vocabulary(typeof(App.Terms))]")}}
        namespace App;
        public static class Terms { {{vocabulary}} }
        [Operation("people.find", "member", Platform = true)]
        public sealed record FindPerson(string LastName) : IOperation<int>;
        """;

    /// <summary>A term is the description of every member written under its name: adding, changing or dropping one strands no one.</summary>
    [Fact]
    public void A_vocabularys_term_reaches_the_catalog_and_its_change_is_never_breaking()
    {
        const string Surname = "public const string LastName = \"Surname as on record.\";";
        var described = Generated.Published(Described(Surname));
        Assert.Contains("\"description\": \"Surname as on record.\"", CatalogFile.Serialize(described), StringComparison.Ordinal);
        Assert.DoesNotContain("description", CatalogFile.Serialize(Generated.Published(Described(""))), StringComparison.Ordinal);

        var added = Assert.Single(Changes(Described(""), Described(Surname)));
        var changed = Assert.Single(Changes(Described(Surname), Described("public const string LastName = \"Family name.\";")));
        var gone = Assert.Single(Changes(Described(Surname), Described("")));

        Assert.Equal(("input.lastName's description is new.", false), (added.Message, added.Breaking));
        Assert.Equal(("input.lastName's description changed.", false), (changed.Message, changed.Breaking));
        Assert.Equal(("input.lastName's description is gone.", false), (gone.Message, gone.Breaking));
    }

    [Fact]
    public void A_byte_array_is_the_wires_base64_string_so_one_made_a_list_of_bytes_is_a_change_of_type()
    {
        // The wire writes the one as a string and the other as an array of numbers.
        Assert.Equal("\"AQI=\"", JsonSerializer.Serialize(new byte[] { 1, 2 }, LeveeJson.Options));
        Assert.Equal("[1,2]", JsonSerializer.Serialize(new List<byte> { 1, 2 }, LeveeJson.Options));

        var change = Assert.Single(Changes(Put("byte[] Body"), Put("List<byte> Body")));

        Assert.True(change.Breaking);
        Assert.StartsWith("input.body is list<byte>, was bytes", change.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("int[] Sizes", "List<int> Sizes")]
    [InlineData("byte[] Body", "byte[] Body")]
    [InlineData("IReadOnlyList<string> Names", "string[] Names")]
    public void Collections_the_wire_writes_alike_are_no_change(string was, string now) => Assert.Empty(Changes(Put(was), Put(now)));

    private const string Outer = "public static class Outer<T> { public sealed record Row(T Value); }";

    [Fact]
    public void A_record_nested_in_a_generic_type_is_named_with_its_holders_arguments()
    {
        var put = Assert.Single(Generated.Catalog(Put("Outer<int>.Row A, Outer<string>.Row B", Outer)));

        Assert.Equal(new RecordShape([new("value", TypeRef.Parse("int"))]), put.Types["App.Outer<int>.Row"], ShapeOf.Records);
        Assert.Equal(new RecordShape([new("value", TypeRef.Parse("string"))]), put.Types["App.Outer<string>.Row"], ShapeOf.Records);
    }

    [Fact]
    public void Changing_only_the_second_of_two_nested_records_from_different_holders_is_seen()
    {
        var changes = Changes(Put("Outer<int>.Row A, Outer<string>.Row B", Outer), Put("Outer<int>.Row A, Outer<long>.Row B", Outer));

        Assert.Contains(changes, c => c.Breaking && c.Message.StartsWith("input.b.value is long, was string", StringComparison.Ordinal));
        Assert.DoesNotContain(changes, c => c.Message.StartsWith("input.a", StringComparison.Ordinal));
    }

    [Fact]
    public void Distinct_shapes_of_one_generic_record_are_each_described()
    {
        var put = Assert.Single(Generated.Catalog(Put("Page<int> Numbers, Page<string> Words, Page<string?> Maybe", "public sealed record Page<T>(IReadOnlyList<T> Items);")));

        Assert.Equal("list<int>", ((RecordShape)put.Types["App.Page<int>"]).Members.Single().Type.ToString());
        Assert.Equal("list<string>", ((RecordShape)put.Types["App.Page<string>"]).Members.Single().Type.ToString());
        Assert.Equal("list<string?>", ((RecordShape)put.Types["App.Page<string?>"]).Members.Single().Type.ToString());
    }

    public sealed record Box<T>(T Item);

    public sealed record ClassBox<T>(T Item)
        where T : class;

    /// <summary>A generic record's member typed by its parameter takes null as its argument says, which the wire holds though System.Text.Json alone wouldn't.</summary>
    [Fact]
    public void A_type_parameters_member_takes_null_as_its_argument_says_so_an_argument_made_not_null_is_seen()
    {
        Assert.Null(JsonSerializer.Deserialize<Box<string>>("""{"item":null}""", LeveeJson.Options)!.Item);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ClassBox<string>>("""{"item":null}""", LeveeJson.Options));

        var changes = Changes(Put("Box<string?> A", "public sealed record Box<T>(T Item);"), Put("Box<string> A", "public sealed record Box<T>(T Item);"));

        Assert.Contains(changes, c => c.Breaking && c.Message.StartsWith("input.a.item no longer takes null", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Box<string>", "", "T Item", "string")]
    [InlineData("Box<string?>", "", "T Item", "string?")]
    [InlineData("Box<string>", "", "T? Item", "string?")]
    [InlineData("Box<string>", "where T : notnull", "T Item", "string")]
    [InlineData("Box<string>", "where T : class", "T? Item", "string?")]
    [InlineData("Box<string>", "where T : class?", "T Item", "string")]
    [InlineData("Box<string?>", "where T : class?", "T Item", "string?")]
    [InlineData("Box<string>", "where T : System.IComparable", "T Item", "string")]
    public void A_type_parameters_member_takes_null_as_the_wire_reads_it(string argument, string constraint, string member, string type)
    {
        var put = Assert.Single(Generated.Catalog(Put($"{argument} A", $"public sealed record Box<T>({member}) {constraint};")));

        Assert.Equal(type, ((RecordShape)put.Types[$"App.{argument}"]).Members.Single().Type.ToString());
    }

    public sealed record Order(int Copies = 1);

    [Fact]
    public void An_input_default_changed_sends_a_caller_that_leaves_it_out_as_something_else_so_its_a_break()
    {
        Assert.Equal(1, JsonSerializer.Deserialize<Order>("{}", LeveeJson.Options)!.Copies);

        var change = Assert.Single(Changes(Put("int Copies = 1"), Put("int Copies = 2")));

        Assert.True(change.Breaking);
        Assert.StartsWith("input.copies defaults to 2, was 1", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_default_is_in_the_catalog_as_the_wire_writes_it()
    {
        var put = Assert.Single(Generated.Catalog(Put(
            "int Size, int Copies = 1, string? Note = null, string Kind = \"a\\\"b\", Tier Tier = Tier.ProPlan, Tier? Was = Tier.Free, double Rate = 0.1, decimal Price = 1.50m, char Mark = 'x', bool Rush = true",
            "public enum Tier { Free, ProPlan }")));

        var defaults = ((RecordShape)put.Types["App.Put"]).Members.Select(m => m.Default?.Json).ToList();

        Assert.Equal([null, "1", "null", "\"a\\\"b\"", "\"proPlan\"", "\"free\"", "0.1", "1.50", "\"x\"", "true"], defaults);
        object?[] wire = [1, null, "a\"b", Tier.ProPlan, Tier.Free, 0.1, 1.50m, 'x', true];
        Assert.All(wire.Select((value, i) => (value, i)), d =>
            Assert.True(JsonElement.DeepEquals(JsonDocument.Parse(defaults[d.i + 1]!).RootElement, JsonSerializer.SerializeToElement(d.value, LeveeJson.Options)), defaults[d.i + 1]));
    }

    public enum Tier
    {
        Free,
        ProPlan,
    }

    private static string Issue(string issued) => $$"""
        using Levee;
        namespace App;
        public sealed record Issued({{issued}});
        [Operation("keys.issue", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
        public sealed record Issue(string Name) : IOperation<Issued>;
        """;

    [Fact]
    public void A_result_that_comes_to_carry_a_secret_is_kept_no_longer_so_a_keyed_retry_is_refused()
    {
        Assert.True(Assert.Single(Generated.Catalog(Issue("string Key"))).Replayable);
        Assert.False(Assert.Single(Generated.Catalog(Issue("[property: Secret] string Key"))).Replayable);

        var lost = Changes(Issue("string Key"), Issue("[property: Secret] string Key"));
        var gained = Changes(Issue("[property: Secret] string Key"), Issue("string Key"));

        var refused = Assert.Single(lost, c => c.Breaking);
        Assert.Contains("idempotency.replayed", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refused.Message, StringComparison.Ordinal);
        Assert.NotEmpty(gained);
        Assert.DoesNotContain(gained, c => c.Breaking);
    }

    /// <summary>
    /// Three releases: a member added with a default, then its default taken away. Each step looks safe against the one
    /// before, but an answer kept under a key by the first is read by the third, without the member: a kept answer may be
    /// from any release before.
    /// </summary>
    [Fact]
    public void A_result_member_that_loses_its_default_strands_an_answer_kept_before_it_was_added()
    {
        var first = Issue("string Key");
        var second = Issue("string Key, int Count = 0");
        var third = Issue("string Key, int Count");

        Assert.DoesNotContain(Changes(first, second), c => c.Breaking);
        var lost = Assert.Single(Changes(second, third));
        Assert.True(lost.Breaking);
        Assert.Contains("an answer kept under its key before (a retry's replay) may be without it, written before it was added", lost.Message, StringComparison.Ordinal);
    }

    private static string Scored(string issued, string retired = "") => $$"""
        using Levee;
        namespace App;
        {{retired}}
        public sealed record Issued({{issued}});
        [Operation("keys.issue", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
        public sealed record Issue(string Name) : IOperation<Issued>;
        """;

    /// <summary>
    /// The alpha.4 audit's open item: a result member removed (it had a default) and added again with another type (it has
    /// one) passed each step's diff, and an answer kept before both read the old shape under the new name. A removal now
    /// retires its name on the record, which the build then refuses to take again, and dropping the retirement is a break.
    /// </summary>
    [Fact]
    public void A_result_members_name_once_retired_never_comes_back_as_another_shape()
    {
        var first = Scored("string Key, int Score = 0");
        var retired = Scored("string Key", "[Retired(\"score\")]");

        var unretired = Assert.Single(Changes(first, Scored("string Key")));
        Assert.True(unretired.Breaking);
        Assert.Contains("an answer kept under its key before (a retry's replay) holds it as int, and its name, not retired, may come back as another shape", unretired.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: retire its name, [Retired(\"score\")] on App.Issued, so nothing takes it again with another shape.", unretired.Message, StringComparison.Ordinal);
        Assert.Equal(new CatalogChange("keys.issue", false, "result.score is gone, its name retired."), Assert.Single(Changes(first, retired)));

        // The record carries its history: the catalog lists what it retired, read back as written.
        var published = Generated.Published(retired);
        Assert.Equal(["score"], ((RecordShape)Assert.Single(published.Operations).Types["App.Issued"]).Retired);
        Assert.Contains("\"retired\": [\n", CatalogFile.Serialize(published), StringComparison.Ordinal);
        Assert.Equal(CatalogFile.Serialize(published), CatalogFile.Serialize(CatalogFile.Parse(CatalogFile.Serialize(published), CatalogFile.Name)));
        Assert.Empty(Changes(retired, retired));

        Assert.Contains("LEVEE104", Generated.Refusals(Scored("string Key, string Score = \"\"", "[Retired(\"score\")]")));
        var back = Changes(retired, Scored("string Key, string Score = \"\""));
        Assert.Contains(back, c => c.Breaking && c.Message.StartsWith("result no longer retires score, so another member may take it: ", StringComparison.Ordinal)
            && c.Message.Contains("an answer kept under its key before (a retry's replay) may hold score as the member it retired was", StringComparison.Ordinal)
            && c.Message.EndsWith("Fix: keep [Retired(\"score\")] on App.Issued: a retired name stays retired.", StringComparison.Ordinal));
        Assert.Contains(back, c => !c.Breaking && c.Message == "result.score is new, with a default.");
    }

    private static string Watched(string item, string retired = "") => $$"""
        using Levee;
        namespace App;
        {{retired}}
        public sealed record Item({{item}});
        [Operation("scores.watch", "member", Platform = true)]
        public sealed record Watch(string Name) : ISubscription<Item>;
        """;

    public sealed record ItemBefore(int Score = 0);

    public sealed record ItemAfter(string Score = "gold");

    /// <summary>
    /// A stream's item is kept nowhere, but its client is built on some catalog: one built before a name was retired holds the
    /// member it retired, so a retirement dropped strands it, as it does what was kept.
    /// </summary>
    [Fact]
    public void A_retirement_dropped_from_a_stream_item_strands_a_client_built_before_it()
    {
        var first = Watched("int Score = 0");
        var second = Watched("", "[Retired(\"score\")]");
        var third = Watched("string Score = \"gold\"");

        Assert.DoesNotContain(Changes(first, second), c => c.Breaking);
        var dropped = Assert.Single(Changes(second, third), c => c.Breaking);
        Assert.StartsWith("result no longer retires score, so another member may take it: a client built on catalog.json, or one built before it, may hold score as the member it retired was",
            dropped.Message, StringComparison.Ordinal);

        // The first release's client reading the third's item, as it reads every answer: tolerant of a member it doesn't know (LeveeJson.Answers).
        var answers = new JsonSerializerOptions(LeveeJson.Options) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip };
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ItemBefore>(JsonSerializer.Serialize(new ItemAfter(), LeveeJson.Options), answers));
    }

    /// <summary>A fix prints the attribute to write, so it's C# whatever the wire name holds: a quote, a backslash, a line break.</summary>
    [Fact]
    public void A_removals_fix_is_the_attribute_as_CSharp_writes_it()
    {
        const string Name = "x\"y\\z\n\u2028";
        var issued = $$"""[property: System.Text.Json.Serialization.JsonPropertyName({{Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(Name, quote: true)}})] int Points = 0""";

        var fix = Assert.Single(Changes(Scored($"string Key, {issued}"), Scored("string Key"))).Message;

        var attribute = fix[fix.IndexOf("[Retired(", StringComparison.Ordinal)..(fix.IndexOf(")] on App.Issued", StringComparison.Ordinal) + 2)];
        Assert.Empty(Generated.Refusals(Scored("string Key", attribute)));
        Assert.Equal([Name], ((RecordShape)Assert.Single(Generated.Catalog(Scored("string Key", attribute))).Types["App.Issued"]).Retired);
    }

    private static string Expire(string members) => $$"""
        using Levee;
        namespace App;
        [Operation("keys.expire", "platform", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
        public sealed record Expire({{members}}) : IOperation<Unit>;
        """;

    /// <summary>A job queued under any release before is read by this one, so an input that loses its default strands it, internal or not.</summary>
    [Fact]
    public void An_input_member_that_loses_its_default_strands_a_job_queued_before_it_was_added()
    {
        var first = Expire("string Key");
        // Added nullable, as a write a process may send takes one: a step's key leaves a null out, as it was without it.
        var second = Expire("string Key, int? Days = null");
        var third = Expire("string Key, int? Days");

        Assert.DoesNotContain(Changes(first, second), c => c.Breaking);
        var lost = Assert.Single(Changes(second, third));
        Assert.True(lost.Breaking);
        Assert.Contains("a job queued under catalog.json may be without it, written before it was added", lost.Message, StringComparison.Ordinal);
    }

    private static string Issued(string effects, string idempotency) => $$"""
        using Levee;
        namespace App;
        public sealed record Issued(string Key);
        [Operation("keys.issue", "member", Platform = true, Effects = {{effects}}, Idempotency = Idempotency.{{idempotency}})]
        public sealed record Issue(string Name) : IOperation<Issued>;
        """;

    [Fact]
    public void A_write_become_a_read_keeps_nothing_under_a_key_so_a_keyed_retry_is_answered_otherwise()
    {
        var changes = Changes(Issued("Effects.Write", "Idempotent"), Issued("Effects.Read", "Safe"));

        var lost = Assert.Single(changes, c => c.Breaking);
        Assert.Contains("it's a read now, whose key is ignored", lost.Message, StringComparison.Ordinal);
        // The other way, a key keeping its answer now is what its new effects already say.
        Assert.StartsWith("declares write (idempotent), was read (safe)", Assert.Single(Changes(Issued("Effects.Read", "Safe"), Issued("Effects.Write", "Idempotent"))).Message,
            StringComparison.Ordinal);
    }

    private static string Purge(string idempotency, string members) => $$"""
        using Levee;
        namespace App;
        [Operation("notes.purge", "member", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.{{idempotency}})]
        public sealed record Purge({{members}}) : IOperation<int>;
        """;

    [Fact]
    public void Only_an_operation_a_job_may_run_has_a_queued_job_to_strand()
    {
        // Internal, so no caller outside the build: what's left to strand is a job queued under the catalog.
        var unqueued = Changes(Purge("None", "string Tenant"), Purge("None", "string Tenant, int Days"));
        var queued = Changes(Purge("Conflicts", "string Tenant"), Purge("Conflicts", "string Tenant, int Days"));

        Assert.DoesNotContain(unqueued, c => c.Breaking);
        Assert.Contains(queued, c => c.Breaking && c.Message.Contains("a job queued under catalog.json", StringComparison.Ordinal));
    }

    private sealed class ShapeOf : IEqualityComparer<TypeShape>
    {
        public static readonly ShapeOf Records = new();

        public bool Equals(TypeShape? x, TypeShape? y) => x is RecordShape a && y is RecordShape b && a.Members.SequenceEqual(b.Members);

        public int GetHashCode(TypeShape obj) => 0;
    }
}
