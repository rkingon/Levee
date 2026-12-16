namespace Levee.Cli.Tests;

/// <summary>A Contracts project's types as the tool reads them from its source: what the compiler reads, a comment never.</summary>
public sealed class ContractTypesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-contracts-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private ContractTypes Read(string source, string? another = null)
    {
        var project = Path.Combine(_dir, "App.Contracts.csproj");
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(Path.Combine(_dir, "Contracts.cs"), source);
        if (another is not null)
        {
            File.WriteAllText(Path.Combine(_dir, "More.cs"), another);
        }
        return ContractTypes.Read(project);
    }

    [Fact]
    public void A_declaration_a_symbol_may_keep_out_is_never_read_for_the_one_that_builds()
    {
        // The retired one comes after another type inside its #if: nothing before it alone shows it's conditional.
        var types = Read("""
            namespace App;

            #if RETIRED
            public sealed record Gone(string Text);
            [Operation("notes.retired", "member")]
            public sealed record ListNotes(string Text) : IOperation<Unit>;
            #else
            [Operation("notes.list", "member")]
            public sealed record ListNotes(string Text) : IOperation<Unit>;
            #endif
            """);

        Assert.All(types.Types.Where(t => t.Name == "ListNotes"), t => Assert.Null(t.Operation));
        Assert.Contains("its file has a preprocessor directive (a line beginning #)", Assert.Throws<CliException>(() => types.Find("ListNotes")!.Served).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_directive_after_a_comment_a_bare_carriage_return_ends_is_one()
    {
        // To C#, the comment ends at the \r and #if RETIRED is a directive: ListNotes isn't built.
        var types = Read("namespace App;\n// retired below\r#if RETIRED\n[Operation(\"notes.retired\", \"member\")]\npublic sealed record ListNotes(string Text) : IOperation<Unit>;\n#endif\n");

        var list = Assert.Single(types.Types);
        Assert.Null(list.Operation);
        Assert.Contains("its file has a preprocessor directive", Assert.Throws<CliException>(() => list.Served).Message, StringComparison.Ordinal);
        // And the comment's blanked to its \r alone, the directive after it kept.
        Assert.Equal("    \r#if X\n", ContractTypes.Code("// a\r#if X\n"));
    }

    [Fact]
    public void A_type_declared_twice_has_no_one_operation_read()
    {
        var types = Read("""
            namespace App;

            [Operation("notes.list", "member")]
            public sealed partial record ListNotes(string Text) : IOperation<Unit>;
            """, """
            namespace App;

            [Operation("notes.other", "member")]
            public sealed partial record ListNotes;
            """);

        Assert.All(types.Types, t => Assert.Null(t.Operation));
        Assert.Contains("it's declared more than once", Assert.Throws<CliException>(() => types.Find("ListNotes")!.Served).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_operations_name_is_its_attributes_never_a_comments_after_it()
    {
        var types = Read("""
            namespace App;

            [Operation("notes.create", "member", Summary = "Writes a note: see https://example.com/notes//create.")]
            // Was [Operation("notes.ghost", "staff")], before the rename.
            /* [Operation("notes.older", "staff")] */
            public sealed record CreateNote(System.Guid Id, string Text) : IOperation<Unit>;

            // public sealed record Commented(string Gone);
            """);

        var create = Assert.Single(types.Types);
        Assert.Equal(("notes.create", "member", "notes.create"), (create.Operation, create.Access, create.Served));
        Assert.Same(create, types.Named("notes.create", "IOperation"));
        Assert.Null(types.Named("notes.ghost", "IOperation"));
    }

    [Theory]
    [InlineData("\"notes\\u002Ecreate\"")]
    [InlineData("Names.Create")]
    public void A_name_thats_not_a_plain_literal_is_refused_rather_than_read_as_its_text(string named)
    {
        var types = Read($$"""
            namespace App;

            [Operation({{named}}, "member")]
            public sealed record CreateNote(string Text) : IOperation<Unit>;
            """);

        var create = Assert.Single(types.Types);
        Assert.Null(create.Operation);
        Assert.Contains("names it otherwise than by a literal", Assert.Throws<CliException>(() => create.Served).Message, StringComparison.Ordinal);
    }

    private const string Directive = "its file has a preprocessor directive (a line beginning #), so which declarations build isn't knowable here";

    public static TheoryData<string, string> Unreadable => new()
    {
        {
            "[Operation(\"notes.create\", \"member\", Summary = \"\"\"Was [Operation(\"notes.old\", \"staff\")].\"\"\")]",
            "more than one [Operation] is written before it"
        },
        { "[Operation(\"notes.create\", \"member\", Summary = \"\"\"Writes a note.\"\"\")]", "a raw or interpolated string, or a verbatim one with an escape, is in it" },
        { "[Operation(\"notes.create\", \"member\", Summary = $\"Writes {Kind} notes.\")]", "a raw or interpolated string, or a verbatim one with an escape, is in it" },
        { "[Operation(\"notes.create\", \"member\", Summary = @\"Writes C:\\notes.\")]", "a raw or interpolated string, or a verbatim one with an escape, is in it" },
        { "#if OLD\n[Operation(\"notes.old\", \"staff\")]\n#else\n[Operation(\"notes.create\", \"member\")]\n#endif", Directive },
        { "#if NEW\n[Operation(\"notes.create\", \"member\")]\n#endif", Directive },
        // A form feed is whitespace to C#: the directive is one, whatever comes before it on its line.
        { "\f#if RETIRED\n[Operation(\"notes.retired\", \"member\")]\n\f#else\n[Operation(\"notes.create\", \"member\")]\n#endif", Directive },
        // Any directive at all, never told one from another.
        { "#nullable enable\n[Operation(\"notes.create\", \"member\")]", Directive },
        { "\u2028#region notes\n[Operation(\"notes.create\", \"member\")]", Directive },
        { "[Operation(\"notes.old\", \"staff\")]\ninternal sealed record Old(string Text);", "something other than attributes is between it and the declaration" },
    };

    [Theory]
    [MemberData(nameof(Unreadable))]
    public void An_operation_whose_attribute_text_cant_settle_is_refused_never_guessed(string before, string why)
    {
        var types = Read($$"""
            namespace App;

            {{before}}
            public sealed record CreateNote(string Text) : IOperation<Unit>;
            """);

        var create = Assert.Single(types.Types, t => t.Name == "CreateNote");
        Assert.Null(create.Operation);
        Assert.Contains($"CreateNote's [Operation] isn't read from its source alone ({why})", Assert.Throws<CliException>(() => create.Served).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[Operation(\"notes.create\", \"member\", Errors = [\"notes.missing\"], Summary = \"Writes [one] note.\")]")]
    [InlineData("[Levee.OperationAttribute(\"notes.create\", \"member\")]\n[JsonDerivedType(typeof(CreateNote), \"create\")]")]
    [InlineData("[Obsolete(\"use notes.write\"), Operation(\"notes.create\", \"member\")]")]
    [InlineData("[Operation(@\"notes.create\", \"member\", Summary = @\"Writes a note.\")]")]
    public void One_attribute_of_plain_literals_is_read(string before)
    {
        var types = Read($$"""
            namespace App;

            {{before}}
            public sealed record CreateNote(string Text) : IOperation<Unit>;
            """);

        Assert.Equal("notes.create", Assert.Single(types.Types).Served);
    }

    [Fact]
    public void A_literal_keeps_what_looks_like_a_comment_in_it()
    {
        const string Source = "var a = \"// kept\"; var b = @\"/* kept \"\" too */\"; var c = \"\"\"// raw\"\"\"; var d = '\"'; // gone\n/* gone */ var e = 1;";

        Assert.Equal("var a = \"// kept\"; var b = @\"/* kept \"\" too */\"; var c = \"\"\"// raw\"\"\"; var d = '\"';        \n           var e = 1;",
            ContractTypes.Code(Source));
    }
}
