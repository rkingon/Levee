using Microsoft.CodeAnalysis;

namespace Levee.Cli.Tests;

/// <summary>
/// What a process's job keeps, in the published catalog: its input and each step's recorded result, compiled with Levee's
/// generator in an Application project and read as a build is. A run outlives the deploy, so <c>diff</c> and <c>check</c>
/// hold what it keeps as they hold a queued job's input and a step's kept answer.
/// </summary>
public sealed class ProcessCatalogTests
{
    private const string Contracts = """
        namespace App;
        [Operation("digests.read", "member", Platform = true, Internal = false)] public sealed record ReadNotes : IOperation<int>;
        """;

    /// <summary>The catalog an Application project publishes: its processes, beside the Contracts it handles.</summary>
    private static CatalogCommand.CatalogView Published(string application, string contracts = Contracts)
    {
        using var build = new Generated();
        List<MetadataReference> framework = [.. Generated.Framework(Generated.Runtime), .. build.Levee()];
        var compiled = build.Compile("Contracts", "App.Contracts", framework, Generated.Usings, "using Levee;\n" + contracts);
        build.Compile("Application", "App.Application", [.. framework, MetadataReference.CreateFromFile(compiled)], Generated.Usings, """
            using Levee;
            namespace App;
            public sealed class ReadNotesHandler : IOperationHandler<ReadNotes, int>
            {
                public Task<Result<int>> HandleAsync(ReadNotes operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
            }
            """ + application);
        return CatalogCommand.Read(build.Directory);
    }

    private static string Digest(string input = "public sealed record DigestDue(string Tenant, DateOnly Day);", string steps = Steps, string results = Results) => $$"""
        {{input}}
        {{results}}
        public sealed class SendDigest : IProcess<DigestDue>
        {
            public async Task RunAsync(DigestDue due, ProcessContext context, CancellationToken ct)
            {
                {{steps}}
            }
        }
        """;

    private const string Results = "public sealed record Sent(string To, int Count);";

    private const string Steps = """
        await context.StepAsync("read", t => Task.FromResult<Result<IReadOnlyList<string>>>(new List<string>()), ct);
        await context.StepAsync($"mail:{due.Day}", t => Task.FromResult<Result<Sent>>(new Sent("a", 1)), ct);
        """;

    private static IReadOnlyList<CatalogChange> Changes(string was, string now) => CatalogDiff.Between(Published(was), Published(now));

    [Fact]
    public void A_process_is_published_with_its_input_and_each_steps_result_by_name_or_template()
    {
        var catalog = Published(Digest());

        var process = Assert.Single(catalog.Processes);
        Assert.Equal(("App.DigestDue, App.Application", "App.DigestDue"), (process.Name, process.Input.ToString()));
        // Read back by its runtime type alone, a step's own type's arguments take null, as the wire holds them.
        Assert.Equal([new("mail:{}", TypeRef.Parse("App.Sent")), new("read", TypeRef.Parse("list<string?>"))], process.Steps);
        Assert.Equal([new("tenant", TypeRef.Parse("string")), new("day", TypeRef.Parse("DateOnly"))], ((RecordShape)process.Types["App.DigestDue"]).Members);

        var text = CatalogFile.Serialize(catalog);
        Assert.Contains("\"processes\": [", text, StringComparison.Ordinal);
        Assert.Equal(text, CatalogFile.Serialize(CatalogFile.Parse(text, CatalogFile.Name)));
        Assert.Empty(CatalogDiff.Of(text, CatalogFile.Name, catalog));
    }

    /// <summary>A step's name is its <c>name</c> argument wherever it's written, so naming the arguments changes nothing <c>diff</c> holds.</summary>
    [Fact]
    public void A_steps_name_is_read_by_its_parameter_not_its_position()
    {
        const string Port = """
            [Port(RunsLong = true)] public interface IBuilds { Task<Result<Sent>> BuildAsync(CancellationToken ct); }
            public sealed record Sent(string To, int Count);
            """;
        const string Positional = """
            await context.StepAsync("read", t => Task.FromResult<Result<IReadOnlyList<string>>>(new List<string>()), ct);
            await context.StepAsync($"mail:{due.Day}", t => Task.FromResult<Result<Sent>>(new Sent("a", 1)), ct);
            await context.LongStepAsync<IBuilds, Sent>("build", (builds, t) => builds.BuildAsync(t), ct);
            await context.EachPageAsync("pages", "first", cursor => new QueueNotes(cursor), ct);
            """;
        const string Named = """
            await context.StepAsync(run: t => Task.FromResult<Result<IReadOnlyList<string>>>(new List<string>()), ct: ct, name: "read");
            await context.StepAsync(ct: ct, run: t => Task.FromResult<Result<Sent>>(new Sent("a", 1)), name: $"mail:{due.Day}");
            await context.LongStepAsync<IBuilds, Sent>(run: (builds, t) => builds.BuildAsync(t), name: "build", ct: ct);
            await context.EachPageAsync(start: "first", page: cursor => new QueueNotes(cursor), name: "pages", ct: ct);
            """;

        const string Paged = Contracts + """
            public sealed record NotesQueued(int Queued, string Next, bool Done) : IPageQueued<string>;
            [Operation("notes.queue", "member", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record QueueNotes(string After) : IOperation<NotesQueued>;
            """;
        const string Queues = """
            public sealed class QueueNotesHandler : IOperationHandler<QueueNotes, NotesQueued>
            {
                public Task<Result<NotesQueued>> HandleAsync(QueueNotes operation, OperationContext context, CancellationToken ct) =>
                    Task.FromResult<Result<NotesQueued>>(new NotesQueued(0, operation.After, true));
            }
            """;

        var positional = Assert.Single(Published(Queues + Digest(steps: Positional, results: Port), Paged).Processes).Steps;
        var named = Assert.Single(Published(Queues + Digest(steps: Named, results: Port), Paged).Processes).Steps;

        Assert.Equal(["build", "mail:{}", "pages:{}", "read"], positional.Select(s => s.Name));
        Assert.Equal(positional, named);
        Assert.Empty(CatalogDiff.Between(Published(Queues + Digest(steps: Positional, results: Port), Paged), Published(Queues + Digest(steps: Named, results: Port), Paged)));
    }

    [Fact]
    public void A_catalog_with_no_process_reads_and_writes_as_it_always_has()
    {
        var catalog = Published("");

        Assert.Empty(catalog.Processes);
        Assert.StartsWith("[", CatalogFile.Serialize(catalog), StringComparison.Ordinal);
        Assert.Empty(CatalogFile.Parse(CatalogFile.Serialize(catalog), CatalogFile.Name).Processes);
    }

    [Fact]
    public void A_retirement_dropped_from_what_a_process_keeps_strands_a_run_in_flight()
    {
        const string Retired = "[Retired(\"count\")] public sealed record Sent(string To);";

        var oneMember = Steps.Replace("new Sent(\"a\", 1)", "new Sent(\"a\")", StringComparison.Ordinal);
        var dropped = Changes(Digest(steps: oneMember, results: Retired), Digest(steps: oneMember, results: "public sealed record Sent(string To);"));
        var gone = Changes(Digest(input: "public sealed record DigestDue(string Tenant, DateOnly Day, int Hour = 0);"), Digest());

        Assert.Contains(dropped, c => c.Breaking && c.Process == "App.DigestDue, App.Application"
            && c.Message.StartsWith("step 'mail:{}' no longer retires count", StringComparison.Ordinal));
        Assert.Contains(gone, c => c.Breaking && c.Message.StartsWith("input.hour is gone", StringComparison.Ordinal)
            && c.Message.Contains("a run queued before the deploy carries it, and a member the platform doesn't know is refused", StringComparison.Ordinal));
    }

    [Fact]
    public void A_step_gone_strands_nothing_unless_its_name_is_computed_and_a_process_gone_strands_every_queued_run()
    {
        const string Computed = """
            var name = due.Tenant;
            await context.StepAsync(name, t => Task.FromResult<Result<Sent>>(new Sent("a", 1)), ct);
            """;
        const string Other = "public sealed record Sent(string To, int Count); public sealed record Mailed(string To);";

        var named = Assert.Single(Changes(Digest(), Digest(steps: "await context.StepAsync(\"read\", t => Task.FromResult<Result<IReadOnlyList<string>>>(new List<string>()), ct);")));
        var computed = Changes(Digest(steps: Computed), Digest(steps: Computed.Replace("Result<Sent>>(new Sent(\"a\", 1))", "Result<Mailed>>(new Mailed(\"a\"))", StringComparison.Ordinal), results: Other));
        var process = Assert.Single(Changes(Digest(), ""));

        Assert.Equal((false, "step 'mail:{}' is gone: what it recorded is never read again."), (named.Breaking, named.Message));
        Assert.Contains(computed, c => c.Breaking && c.Message.StartsWith("a step whose name is computed, recording App.Sent, is gone or records another type now", StringComparison.Ordinal));
        Assert.True(process.Breaking);
        Assert.Equal("process App.DigestDue, App.Application: removed, or its input renamed. A run still queued names it by its input's type, and is cancelled. "
            + "Fix: keep App.DigestDue and an IProcess of it until no run of it is queued; a new input is a process of its own.", Diff.Line(process));
    }

    /// <summary>What a run keeps is read by its unit after the deploy: a value object's changed reaches its input and each step's items alike.</summary>
    [Fact]
    public void A_value_objects_unit_changed_strands_a_run_in_flight_where_it_keeps_one()
    {
        static string Counted(string unit) => Contracts + $$"""

            [System.Text.Json.Serialization.JsonConverter(typeof(MoneyJson))][ValueObject(typeof(decimal))][Unit("{{unit}}")] public readonly record struct Money(decimal Value);
            public sealed class MoneyJson : System.Text.Json.Serialization.JsonConverter<Money>
            {
                public override Money Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => throw new NotSupportedException();
                public override void Write(System.Text.Json.Utf8JsonWriter w, Money v, System.Text.Json.JsonSerializerOptions o) => throw new NotSupportedException();
            }
            """;
        var digest = Digest(input: "public sealed record DigestDue(string Tenant, Money Paid);",
            steps: "await context.StepAsync(\"totals\", t => Task.FromResult<Result<IReadOnlyList<Money>>>(new List<Money>()), ct);");

        var changes = CatalogDiff.Between(Published(digest, Counted("USD")), Published(digest, Counted("EUR")));

        Assert.Equal([("input.paid is counted in EUR, was USD", true), ("step 'totals'[] is counted in EUR, was USD", true)],
            changes.Where(c => c.Process == "App.DigestDue, App.Application").Select(c => (c.Message[..c.Message.IndexOf(':', StringComparison.Ordinal)], c.Breaking))
                .Order());
        Assert.All(changes, c => Assert.Equal("App.DigestDue, App.Application", c.Process));
    }

    /// <summary>A step written in a process's generic base, or in a helper the process hands its context to, is the process's too.</summary>
    [Fact]
    public void A_step_in_a_base_or_a_helper_is_published_with_the_process()
    {
        var catalog = Published("""
            public sealed record DigestDue(string Tenant);
            public sealed record Sent(string To);
            public abstract class Stepping<TResult> : IProcess<DigestDue>
                where TResult : notnull
            {
                public async Task RunAsync(DigestDue due, ProcessContext context, CancellationToken ct)
                {
                    await context.StepAsync("base", t => Make(t), ct);
                    await Helper.MailAsync(context, ct);
                }

                protected abstract Task<Result<TResult>> Make(CancellationToken ct);
            }
            public sealed class SendDigest : Stepping<Sent>
            {
                protected override Task<Result<Sent>> Make(CancellationToken ct) => Task.FromResult<Result<Sent>>(new Sent("a"));
            }
            public static class Helper
            {
                public static Task<Result<int>> MailAsync(ProcessContext context, CancellationToken ct) => context.StepAsync("helped", t => Task.FromResult<Result<int>>(1), ct);
            }
            """);

        Assert.Equal([new("base", TypeRef.Parse("App.Sent")), new("helped", TypeRef.Parse("int"))], Assert.Single(catalog.Processes).Steps);
    }

    [Fact]
    public void A_catalogs_process_that_names_a_type_it_doesnt_describe_or_twice_is_refused()
    {
        var text = CatalogFile.Serialize(Published(Digest()));

        var undescribed = Assert.Throws<CliException>(() => CatalogFile.Parse(text.Replace("\"result\": \"App.Sent\"", "\"result\": \"App.Gone\"", StringComparison.Ordinal), CatalogFile.Name));
        Assert.Contains("the process App.DigestDue, App.Application names App.Gone, which its types don't describe", undescribed.Message, StringComparison.Ordinal);
        var processes = text[text.IndexOf("\"processes\": [", StringComparison.Ordinal)..];
        var entry = processes[(processes.IndexOf('[', StringComparison.Ordinal) + 1)..processes.LastIndexOf(']')].Trim();
        var twice = Assert.Throws<CliException>(() => CatalogFile.Parse(text.Replace(entry, entry + ",\n" + entry, StringComparison.Ordinal), CatalogFile.Name));
        Assert.Contains("the process App.DigestDue, App.Application is in it twice", twice.Message, StringComparison.Ordinal);
    }

    /// <summary>A process's input may be any type of the contract language, a scalar or a list included, read back as the catalog names it.</summary>
    [Fact]
    public void A_scalar_or_a_lists_process_input_is_published_and_read_back()
    {
        var catalog = Published("""
            public sealed class Counts : IProcess<int>
            {
                public Task RunAsync(int count, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
            }
            public sealed class Names : IProcess<IReadOnlyList<string>>
            {
                public Task RunAsync(IReadOnlyList<string> names, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
            }
            """);

        Assert.Equal(["int", "list<string?>"], catalog.Processes.Select(p => p.Input.ToString()).Order(StringComparer.Ordinal));
        var text = CatalogFile.Serialize(catalog);
        Assert.Empty(CatalogDiff.Of(text, CatalogFile.Name, CatalogFile.Parse(text, CatalogFile.Name)));
    }

    /// <summary>A parameter held to not-null takes none at every place it's used, though the step's own arguments are lost at run time.</summary>
    [Fact]
    public void A_parameter_held_to_not_null_takes_none_in_a_steps_list_as_the_wire_holds_it()
    {
        var catalog = Published("""
            public sealed record DigestDue(string Tenant);
            public sealed record Page<T>(IReadOnlyList<T> Items) where T : class;
            public sealed class SendDigest : IProcess<DigestDue>
            {
                public async Task RunAsync(DigestDue due, ProcessContext context, CancellationToken ct) =>
                    await context.StepAsync("page", t => Task.FromResult<Result<Page<string>>>(new Page<string>([])), ct);
            }
            """);

        var process = Assert.Single(catalog.Processes);
        Assert.Equal("App.Page<string>", Assert.Single(process.Steps).Result.ToString());
        Assert.Equal("list<string>", ((RecordShape)process.Types["App.Page<string>"]).Members.Single().Type.ToString());
    }
}
