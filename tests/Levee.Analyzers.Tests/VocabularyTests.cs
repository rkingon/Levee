using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// An assembly's vocabulary describes each contract member by its wire name, in the contract the generator writes; a member
/// that says otherwise, and under a Required vocabulary one with no term, are refused (LEVEE122).
/// </summary>
public sealed class VocabularyTests
{
    private const string Terms = """
        public static class Terms
        {
            public const string LastName = "Surname as on record.";
            [System.Text.Json.Serialization.JsonPropertyName("dob")] public const string DateOfBirth = "Date of birth, YYYY-MM-DD.";
        }
        """;

    private static Task<Probe.Output> Compile(string contracts, string vocabulary = "[assembly: Vocabulary(typeof(App.Terms))]", string terms = Terms) =>
        Probe.CompileAsync("Contracts", $$"""
            using System.ComponentModel;
            using System.Collections.Generic;
            using Levee;
            {{vocabulary}}
            namespace App;
            {{terms}}
            {{contracts}}
            """, "App", GeneratorTests.Levee);

    private static string Contract(Probe.Output output, string operation) =>
        (string)output.Compilation.Assembly.GetAttributes()
            .Single(a => a.AttributeClass?.ToDisplayString() == "Levee.LeveeContractAttribute"
                && ((INamedTypeSymbol)a.ConstructorArguments[0].Value!).ToDisplayString() == operation)
            .ConstructorArguments[1].Value!;

    [Fact]
    public async Task A_member_is_described_by_its_wire_names_term_in_its_assembly_and_its_own_description_agrees_or_is_left_off()
    {
        var output = await Compile("""
            public sealed record Person(string LastName, [property: System.Text.Json.Serialization.JsonPropertyName("dob")] System.DateOnly Born, string Nickname);
            [Operation("people.find", "member", Platform = true)]
            public sealed record FindPerson([property: Description(Terms.LastName)] string LastName, List<Person> Known) : IOperation<Person>;
            """);

        Assert.Empty(output.Errors);
        var contract = Contract(output, "App.FindPerson");
        Assert.Contains("""{"name":"lastName","type":"string","description":"Surname as on record."},{"name":"known","type":"list<App.Person?>"}""", contract, StringComparison.Ordinal);
        Assert.Contains("""[{"name":"lastName","type":"string","description":"Surname as on record."},{"name":"dob","type":"DateOnly","description":"Date of birth, YYYY-MM-DD."},{"name":"nickname","type":"string"}]""",
            contract, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_vocabulary_a_contract_is_as_it_was()
    {
        var output = await Compile("""
            [Operation("people.find", "member", Platform = true)]
            public sealed record FindPerson(string LastName) : IOperation<int>;
            """, vocabulary: "");

        Assert.Empty(output.Errors);
        Assert.Contains("""[{"name":"lastName","type":"string"}]""", Contract(output, "App.FindPerson"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_members_own_description_that_says_otherwise_than_its_term_is_refused()
    {
        var output = await Compile("""
            public sealed record Person([property: Description("The family's name.")] string LastName);
            [Operation("people.find", "member", Platform = true)]
            public sealed record FindPerson(int Id) : IOperation<Person>;
            """);

        var refused = Assert.Single(output.Errors, e => e.Id == "LEVEE122");
        Assert.Equal("Person.LastName is written as lastName, which Terms describes as \"Surname as on record.\", but its own [Description] says \"The family's name.\": "
            + "one wire name would mean two things in one contract. Fix: take [Description] off Person.LastName, so its term describes it; where it means something else, "
            + "name it for what it is, a wire name of its own (dotnet levee explain LEVEE122)", refused.GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains("Description(\"The family's name.\")", refused.Location.SourceTree!.ToString().Substring(refused.Location.SourceSpan.Start, refused.Location.SourceSpan.Length),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""
        [Operation("people.find", "member", Platform = true)]
        public sealed record FindPerson(string LastName, [property: System.Text.Json.Serialization.JsonPropertyName("dob")] System.DateOnly Born) : IOperation<int>;
        """)]
    [InlineData("""
        public sealed record Unreached(string Anything);
        [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonConverter<Code>))][ValueObject(typeof(string))] public sealed record Code(string Value);
        [Operation("people.find", "member", Platform = true)]
        public sealed record FindPerson(string LastName) : IOperation<int>;
        """)]
    public async Task A_required_vocabulary_holds_every_member_its_contract_reaches_and_nothing_else(string contracts)
    {
        var output = await Compile(contracts, vocabulary: "[assembly: Vocabulary(typeof(App.Terms), Required = true)]");

        Assert.DoesNotContain("LEVEE122", output.Ids);
    }

    [Theory]
    [InlineData("public sealed record Person(string Nickname);", "Person.Nickname is written as nickname", "public const string Nickname = \"<YourDescription>\"")]
    [InlineData("public sealed record Person([property: System.Text.Json.Serialization.JsonPropertyName(\"nick_name\")] string Nickname);", "Person.Nickname is written as nick_name",
        "[JsonPropertyName(\"nick_name\")] public const string Nickname = \"<YourDescription>\"")]
    public async Task A_required_vocabulary_refuses_a_member_with_no_term(string person, string member, string term)
    {
        var output = await Compile(person + """
            [Operation("people.find", "member", Platform = true)]
            public sealed record FindPerson(string LastName) : IOperation<Person>;
            """, vocabulary: "[assembly: Vocabulary(typeof(App.Terms), Required = true)]");

        var refused = Assert.Single(output.Errors, e => e.Id == "LEVEE122").GetMessage(CultureInfo.InvariantCulture);
        Assert.StartsWith(member, refused, StringComparison.Ordinal);
        Assert.Contains($"Fix: add the term to Terms, {term}; ", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_product_events_members_are_held_too()
    {
        var output = await Compile("""
            [ProductEvent("People Found")]
            public sealed record PeopleFound(int Count);
            [Operation("people.find", "member", Platform = true)]
            public sealed record FindPerson(string LastName) : IOperation<int>;
            """, vocabulary: "[assembly: Vocabulary(typeof(App.Terms), Required = true)]");

        Assert.StartsWith("PeopleFound.Count is written as count", Assert.Single(output.Errors, e => e.Id == "LEVEE122").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public sealed class Terms { public const string LastName = \"Surname.\"; }", "isn't a static class")]
    [InlineData("public static class Terms { public static readonly string LastName = \"Surname.\"; }", "has LastName, which isn't a const string")]
    [InlineData("public static class Terms { public const int Age = 3; }", "has Age, which isn't a const string")]
    [InlineData("public static class Terms { public const string LastName = \" \"; }", "has LastName, which says nothing, though every member written as lastName would show it")]
    [InlineData("public static class Terms { public const string LastName = \"Surname.\"; [System.Text.Json.Serialization.JsonPropertyName(\"LASTNAME\")] public const string Surname = \"Surname.\"; }",
        "has LastName and Surname, each a term for lastName, which the wire reads whatever its case. Fix: keep one term for lastName")]
    [InlineData("public static class Terms { [System.Text.Json.Serialization.JsonPropertyName(null!)] public const string LastName = \"Surname.\"; }",
        "has LastName, whose [JsonPropertyName] names no wire name. Fix: ")]
    public async Task A_vocabulary_is_a_static_class_of_const_strings_that_say_something_one_per_wire_name(string terms, string problem)
    {
        var output = await Compile("""
            [Operation("people.find", "member", Platform = true)]
            public sealed record FindPerson(string LastName) : IOperation<int>;
            """, terms: terms);

        var refused = Assert.Single(output.Errors, e => e.Id == "LEVEE122").GetMessage(CultureInfo.InvariantCulture);
        Assert.StartsWith("App.Terms, this assembly's [assembly: Vocabulary], ", refused, StringComparison.Ordinal);
        Assert.Contains(problem, refused, StringComparison.Ordinal);
        Assert.Contains("Fix: ", refused, StringComparison.Ordinal);
    }

    /// <summary>A registration that names no class is refused, never read as no vocabulary, so Required isn't dropped with it.</summary>
    [Theory]
    [InlineData("[assembly: Vocabulary(typeof(string[]), Required = true)]", "string[], this assembly's [assembly: Vocabulary], names no class of terms. Fix: ")]
    [InlineData("[assembly: Vocabulary(null!, Required = true)]", "null, this assembly's [assembly: Vocabulary], names no class of terms. Fix: ")]
    public async Task A_vocabulary_that_names_no_class_is_refused(string vocabulary, string refusal)
    {
        var output = await Compile("""
            [Operation("people.find", "member", Platform = true)]
            public sealed record FindPerson(string Nickname) : IOperation<int>;
            """, vocabulary: vocabulary);

        Assert.StartsWith(refusal, Assert.Single(output.Errors, e => e.Id == "LEVEE122").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    /// <summary>
    /// Another assembly's terms are read from its metadata, which has no private ones, and the running app may load a later
    /// build of it: the registration is refused, and neither the catalog nor the schemas take its terms.
    /// </summary>
    [Fact]
    public async Task Another_assemblys_vocabulary_is_refused_and_describes_nothing()
    {
        var kernel = (await Probe.CompileAsync("Kernel", """
            namespace Shared;
            public static class Terms
            {
                public const string LastName = "Surname as on record.";
                private const string Nickname = "What friends call them.";
            }
            """, "Shared", GeneratorTests.Levee)).Reference();
        var output = await Probe.CompileAsync("Contracts", """
            using Levee;
            [assembly: Vocabulary(typeof(Shared.Terms))]
            namespace App;
            [Operation("people.find", "member", Platform = true)]
            public sealed record FindPerson(string LastName, string Nickname) : IOperation<int>;
            """, "App", GeneratorTests.Levee, kernel);

        Assert.StartsWith("Shared.Terms, this assembly's [assembly: Vocabulary], is Shared's", Assert.Single(output.Errors, e => e.Id == "LEVEE122").GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
        Assert.Contains("""[{"name":"lastName","type":"string"},{"name":"nickname","type":"string"}]""", Contract(output, "App.FindPerson"), StringComparison.Ordinal);
    }

    /// <summary>Required holds every record the contract reaches, however: a generic one closed, a map's values, one that holds itself, a choice's cases.</summary>
    [Theory]
    [InlineData("public sealed record Page<T>(IReadOnlyList<T> LastName); public sealed record Row(string Shade);", "Page<Row>", "Row.Shade")]
    [InlineData("public sealed record Row(string Shade);", "Dictionary<string, Row>", "Row.Shade")]
    [InlineData("public sealed record Node(string LastName, Node? Shade);", "Node", "Node.Shade")]
    [InlineData("""
        [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "circle")] public abstract record Shape;
        public sealed record Circle(int Shade) : Shape;
        """, "Shape", "Circle.Shade")]
    public async Task A_required_vocabulary_reaches_every_record_its_contract_does(string types, string result, string member)
    {
        var output = await Compile(types + $$"""

            [Operation("people.find", "member", Platform = true)]
            public sealed record FindPerson(string LastName) : IOperation<{{result}}>;
            """, vocabulary: "[assembly: Vocabulary(typeof(App.Terms), Required = true)]");

        Assert.Equal([$"{member} is written as shade"], output.Errors.Where(e => e.Id == "LEVEE122")
            .Select(e => e.GetMessage(CultureInfo.InvariantCulture)[..$"{member} is written as shade".Length]));
    }
}
