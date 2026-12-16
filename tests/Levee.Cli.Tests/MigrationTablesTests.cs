using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Cli.Tests;

/// <summary>
/// A table's isolation as its migrations install it, read from their IL as compiled: known only where every run of
/// <c>Up</c> proves it, and unknown, saying why, wherever SQL, a helper, a branch or a computed name could change it.
/// </summary>
public sealed class MigrationTablesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-migrations-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly string[] Ef =
    [
        "Levee.dll", "Levee.EntityFrameworkCore.dll", "Microsoft.EntityFrameworkCore.dll", "Microsoft.EntityFrameworkCore.Relational.dll",
        "Microsoft.EntityFrameworkCore.Abstractions.dll",
    ];

    private const string Head = """
        using System;
        using Levee.EntityFrameworkCore;
        using Microsoft.EntityFrameworkCore;
        using Microsoft.EntityFrameworkCore.Infrastructure;
        using Microsoft.EntityFrameworkCore.Migrations;
        namespace App;
        public sealed class AppDb : DbContext { }
        public static class Names { public static string Notes() => "notes"; }
        public static class Helpers { public static void Install(MigrationBuilder builder) => builder.EnableScopeIsolation("notes", "Tenant"); }
        """;

    /// <summary>Each migration's Up body, in order, as one assembly; a body may hold a whole class's members after a <c>|</c>.</summary>
    private IReadOnlyList<TableNode> Read(params string[] ups) => Whole(ups).Nodes;

    private MigrationTables.Tables Whole(params string[] ups)
    {
        var migrations = ups.Select((up, i) => $$"""
            [DbContext(typeof(AppDb))]
            [Migration("{{i:000}}_M{{i}}")]
            public sealed class M{{i}} : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    {{up.Split('|')[0]}}
                }
                {{(up.Contains('|', StringComparison.Ordinal) ? up.Split('|')[1] : "")}}
            }
            """);
        var compilation = CSharpCompilation.Create("App.Adapters", [CSharpSyntaxTree.ParseText(Head + string.Join('\n', migrations))],
            [.. Generated.Framework(Generated.Runtime), .. Ef.Select(dll => MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, dll)))],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var path = Path.Combine(_dir, "App.Adapters.dll");
        var emitted = compilation.Emit(path);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return MigrationTables.Read(path, [.. Ef.Select(dll => Path.Combine(AppContext.BaseDirectory, dll))]);
    }

    private const string Notes = """
        migrationBuilder.CreateTable(name: "notes", columns: t => new { Id = t.Column<Guid>(type: "uuid", nullable: false), Tenant = t.Column<string>(type: "text", nullable: false) });
        """;

    private static string Create(params string[] tables) => string.Concat(tables.Select(t =>
        $$"""migrationBuilder.CreateTable(name: "{{t}}", columns: c => new { Id = c.Column<Guid>(nullable: false) });"""));

    [Fact]
    public void Each_installer_is_read_as_what_it_installs()
    {
        var tables = Read(Notes + Create("connections", "plans", "members", "rates", "operators", "lines") + """
            migrationBuilder.EnableScopeIsolation("notes", "Tenant");
            migrationBuilder.EnableFeed("notes", "Id");
            migrationBuilder.EnableScopePartitionIsolation("connections", "Partition");
            migrationBuilder.EnableScopePartitionReadOnly("plans", "Partition");
            migrationBuilder.EnableScopeParentIsolation("members", "Organization");
            migrationBuilder.ShareAcrossScopes("rates");
            migrationBuilder.EnablePlatformOnly("operators");
            migrationBuilder.MakeAppendOnly("rates");
            migrationBuilder.EnableScopeIsolation("lines", "tenant");
            migrationBuilder.HoldChildToRoot("lines", "note_id", "notes", "Id", "tenant");
            migrationBuilder.EnableScopeParents("plans", "Partition", "Organization");
            """);

        var notes = tables.Single(t => t.Name == "notes");
        Assert.Equal(Evidence.Of(new IsolationView("scope", "Tenant"), "EnableScopeIsolation in 000_M0"), notes.Isolation);
        Assert.Equal(Evidence.Of(true, "EnableFeed in 000_M0"), notes.Feed);
        Assert.Equal(("App.AppDb", "App.Adapters", "000_M0"), (notes.Context, notes.Assembly, notes.Migration));
        Assert.Equal(new IsolationView("partition", "Partition"), tables.Single(t => t.Name == "connections").Isolation.Value);
        Assert.Equal(new IsolationView("partition-read-only", "Partition"), tables.Single(t => t.Name == "plans").Isolation.Value);
        Assert.Equal(new IsolationView("parent", "Organization"), tables.Single(t => t.Name == "members").Isolation.Value);
        Assert.Equal(new IsolationView("shared", null), tables.Single(t => t.Name == "rates").Isolation.Value);
        Assert.Equal(Evidence.Of(true, "MakeAppendOnly in 000_M0"), tables.Single(t => t.Name == "rates").AppendOnly);
        Assert.Equal(new IsolationView("platform", null), tables.Single(t => t.Name == "operators").Isolation.Value);
        Assert.Equal(new ChildView("notes", "note_id", "Id", "tenant"), tables.Single(t => t.Name == "lines").Child.Value);
        Assert.Equal(new ParentsView("Partition", "Organization"), tables.Single(t => t.Name == "plans").Parents.Value);
        Assert.False(notes.Writers.Known);
    }

    [Fact]
    public void A_table_its_migrations_dont_make_may_carry_what_made_it()
    {
        var notes = Assert.Single(Read("""migrationBuilder.EnableScopeIsolation("notes", "Tenant");"""));

        Assert.Equal(Evidence.Unknown<IsolationView>("EnableScopeIsolation in 000_M0, after made where its migrations don't show, first named in 000_M0"), notes.Isolation);
        Assert.Equal(new IsolationView("scope", "Tenant"), notes.Declared);
        Assert.False(notes.Child.Known);
    }

    [Fact]
    public void A_table_its_migrations_make_and_isolate_nowhere_is_unknown()
    {
        var notes = Assert.Single(Read(Notes));

        Assert.Equal(Evidence.Unknown<IsolationView>("none of its migrations installs Levee's isolation on it"), notes.Isolation);
        Assert.Equal(Evidence.Of<ChildView?>(null, "none of its migrations holds it to a root"), notes.Child);
    }

    [Fact]
    public void Down_is_never_read()
    {
        var notes = Assert.Single(Read(Notes + """migrationBuilder.EnableScopeIsolation("notes", "Tenant");"""
            + """|protected override void Down(MigrationBuilder migrationBuilder) { migrationBuilder.DropTable(name: "notes"); }"""));

        Assert.True(notes.Isolation.Known);
    }

    [Fact]
    public void A_table_dropped_or_renamed_is_read_as_it_is_after()
    {
        var tables = Read(Notes + """migrationBuilder.EnableScopeIsolation("notes", "Tenant");""",
            """migrationBuilder.RenameTable(name: "notes", newName: "memos");""",
            Create("drafts") + """migrationBuilder.DropTable(name: "drafts");""");

        var memos = Assert.Single(tables);
        Assert.Equal(("memos", "001_M1"), (memos.Name, memos.Migration));
        Assert.Equal(new IsolationView("scope", "Tenant"), memos.Isolation.Value);
    }

    [Fact]
    public void A_branch_proves_nothing_it_installs()
    {
        var notes = Assert.Single(Read(Notes, """if (Environment.ProcessorCount > 64) { migrationBuilder.EnableScopeIsolation("notes", "Tenant"); }"""));

        Assert.Equal(Evidence.Unknown<IsolationView>("001_M1's Up branches, so what it installs isn't proved to run"), notes.Isolation);
        Assert.Equal(new IsolationView("scope", "Tenant"), notes.Declared);
    }

    [Fact]
    public void An_early_return_proves_nothing_after_it()
    {
        var notes = Assert.Single(Read(Notes, """if (Environment.ProcessorCount > 64) { return; } migrationBuilder.EnableScopeIsolation("notes", "Tenant");"""));

        Assert.False(notes.Isolation.Known);
    }

    [Fact]
    public void A_table_named_at_run_time_leaves_every_tables_isolation_unknown()
    {
        var notes = Assert.Single(Read(Notes + """migrationBuilder.EnableScopeIsolation("notes", "Tenant");""",
            """migrationBuilder.ShareAcrossScopes(Names.Notes());"""));

        Assert.Equal(Evidence.Unknown<IsolationView>("001_M1 installs isolation on a table it names at run time"), notes.Isolation);
    }

    [Fact]
    public void Raw_sql_leaves_what_came_before_unknown_and_what_comes_after_declared()
    {
        var tables = Read(Notes + Create("lines") + """
                migrationBuilder.EnableScopeIsolation("notes", "Tenant");
                migrationBuilder.EnableScopeIsolation("lines", "Tenant");
                migrationBuilder.HoldChildToRoot("lines", "note_id", "notes", "Id", "Tenant");
                """,
            """migrationBuilder.Sql("alter table lines drop constraint lines_note;");""",
            """migrationBuilder.EnableScopeIsolation("notes", "Tenant");""");

        // The SQL may have dropped lines: it isn't listed as if it were there. notes, acted on after it, is.
        Assert.DoesNotContain(tables, t => t.Name == "lines");
        // Levee's installer adds its policy beside whatever the SQL left: installed, not proved alone.
        var notes = tables.Single(t => t.Name == "notes");
        Assert.Equal(Evidence.Unknown<IsolationView>("EnableScopeIsolation in 002_M2, after raw SQL in 001_M1, which the reader doesn't read"), notes.Isolation);
        Assert.Equal(new IsolationView("scope", "Tenant"), notes.Declared);
    }

    [Fact]
    public void A_table_dropped_and_made_again_after_raw_sql_is_proved_afresh()
    {
        var notes = Assert.Single(Read(Notes, """migrationBuilder.Sql("update notes set tenant = 'a';");""",
            """migrationBuilder.DropTable(name: "notes");""" + Notes + """migrationBuilder.EnableScopeIsolation("notes", "Tenant");"""));

        Assert.Equal(Evidence.Of(new IsolationView("scope", "Tenant"), "EnableScopeIsolation in 002_M2"), notes.Isolation);
    }

    [Fact]
    public void A_table_raw_sql_makes_is_read_where_it_makes_nothing_else()
    {
        var tables = Read("""
            migrationBuilder.Sql("create table digests (tenant text not null, day date not null, primary key (tenant, day));");
            migrationBuilder.EnableScopeIsolation("digests", "tenant");
            """);

        Assert.Equal(new IsolationView("scope", "tenant"), Assert.Single(tables).Isolation.Value);
    }

    [Theory]
    [InlineData("create table digests (tenant text not null, day date not null, primary key (tenant, day));", "digests")]
    [InlineData("  CREATE TABLE IF NOT EXISTS billing.\"Invoices\" (id uuid primary key)", "billing.Invoices")]
    [InlineData("create table copies as select * from notes;", null)]
    [InlineData("create table copies (id uuid) ; drop table notes;", null)]
    [InlineData("create table copies (id uuid) inherits (notes)", null)]
    [InlineData("create table copies (id uuid default (select 1))", null)]
    [InlineData("do $$ begin create table copies (id uuid); end $$;", null)]
    [InlineData("alter table notes enable row level security;", null)]
    public void Only_sql_that_makes_one_table_and_nothing_else_is_read(string sql, string? table) =>
        Assert.Equal(table, MigrationTables.CreatedBySql(sql));

    [Theory]
    // The drop goes through a copy the reader doesn't follow: notes may be gone.
    [InlineData("""var builder = migrationBuilder; builder.DropTable(name: "notes");""")]
    // The drop is on a builder of its own, not the one EF runs: notes is still there.
    [InlineData("""migrationBuilder = new MigrationBuilder("Npgsql"); migrationBuilder.DropTable(name: "notes");""")]
    public void A_context_whose_builder_is_copied_or_written_over_has_no_list_of_its_tables(string second)
    {
        var read = Whole(Notes + """migrationBuilder.EnableScopeIsolation("notes", "Tenant");""", second);

        Assert.Empty(read.Nodes);
        var inventory = Assert.Single(read.Inventories);
        Assert.Equal(Evidence.Unknown<int>("001_M1 keeps its MigrationBuilder in a local, a field or another slot, or writes over it, and the reader follows no copy of it"),
            inventory.Tables);
    }

    [Fact]
    public void A_context_read_whole_counts_its_tables()
    {
        var read = Whole(Notes, Create("drafts"));

        Assert.Equal(Evidence.Of(2, "every migration of it read, every table it makes, drops or renames proved"), Assert.Single(read.Inventories).Tables);
    }

    [Fact]
    public void An_apps_own_helper_given_the_builder_may_install_anything()
    {
        var read = Whole(Notes + """migrationBuilder.EnableScopeIsolation("notes", "Tenant");""", "Helpers.Install(migrationBuilder);");

        // The helper may have dropped notes as well as installed on it: neither it nor a count is given as proved.
        Assert.Empty(read.Nodes);
        Assert.Equal(Evidence.Unknown<int>("001_M1 hands its MigrationBuilder to App.Helpers.Install, which the reader doesn't read"), Assert.Single(read.Inventories).Tables);
    }

    [Fact]
    public void A_table_raw_sql_may_have_dropped_is_neither_listed_nor_counted()
    {
        var read = Whole(Notes, """migrationBuilder.Sql("drop table notes;");""");

        Assert.Empty(read.Nodes);
        Assert.Equal(Evidence.Unknown<int>("raw SQL in 001_M1, which the reader doesn't read"), Assert.Single(read.Inventories).Tables);
    }

    [Fact]
    public void A_call_under_a_branch_never_lists_again_a_table_raw_sql_may_have_dropped()
    {
        var read = Whole(Notes, """migrationBuilder.Sql("drop table notes;");""",
            """if (Environment.ProcessorCount > 64) { migrationBuilder.EnableScopeIsolation("notes", "Tenant"); migrationBuilder.EnableFeed("notes", "Id"); }""");

        Assert.Empty(read.Nodes);
    }

    [Fact]
    public void A_table_first_named_under_a_branch_is_neither_listed_nor_counted()
    {
        var read = Whole(Notes, """if (Environment.ProcessorCount > 64) { migrationBuilder.EnableScopeIsolation("drafts", "Tenant"); }""");

        Assert.Equal("notes", Assert.Single(read.Nodes).Name);
        Assert.Equal(Evidence.Unknown<int>("001_M1's Up branches, so what it installs isn't proved to run"), Assert.Single(read.Inventories).Tables);
    }

    [Fact]
    public void A_table_made_if_not_exists_after_raw_sql_may_still_be_the_one_before()
    {
        var read = Whole(Notes + """migrationBuilder.EnableFeed("notes", "Id");""", """migrationBuilder.Sql("update notes set tenant = 'a';");""",
            """migrationBuilder.Sql("create table if not exists notes (id uuid, tenant text);");""");

        Assert.Empty(read.Nodes);
    }

    [Fact]
    public void A_table_made_if_not_exists_after_unread_sql_may_carry_what_that_installed()
    {
        var notes = Assert.Single(Read("""migrationBuilder.Sql("select levee_install();");""",
            """migrationBuilder.Sql("create table if not exists notes (id uuid, tenant text);"); migrationBuilder.EnableScopeIsolation("notes", "tenant");"""));

        Assert.Equal(Evidence.Unknown<IsolationView>("EnableScopeIsolation in 001_M1, after raw SQL in 000_M0, which the reader doesn't read"), notes.Isolation);
    }

    [Fact]
    public void A_table_raw_sql_names_is_read_as_postgres_folds_its_name_and_proves_none_made_again()
    {
        // Postgres folds the unquoted name: notes, a table of its own beside "Notes".
        var other = Whole(Create("Notes"), """migrationBuilder.Sql("drop table \"Notes\";");""", """migrationBuilder.Sql("create table Notes (id uuid);");""");
        // The same notes, made again by SQL the reader doesn't hold to the one before.
        var same = Whole(Create("notes"), """migrationBuilder.Sql("drop table notes;");""", """migrationBuilder.Sql("create table Notes (id uuid);");""");

        Assert.Equal("notes", Assert.Single(other.Nodes).Name);
        Assert.Empty(same.Nodes);
    }

    [Fact]
    public void A_table_made_if_not_exists_after_unread_sql_isnt_proved_a_table()
    {
        var read = Whole("""migrationBuilder.Sql("create view notes as select 1 as id;");""",
            """migrationBuilder.Sql("create table if not exists notes (id integer);");""");

        Assert.Empty(read.Nodes);
    }

    [Fact]
    public void A_call_chained_on_what_levees_installer_hands_back_is_on_the_builder()
    {
        var read = Whole(Notes, """
            migrationBuilder.UpgradeLeveeSchema().DropTable(name: "notes");
            migrationBuilder.Sql(LeveeSchema.CredentialLeads(new Levee.CredentialLeads { ApiKeys = new("acme_") }));
            """);

        Assert.Empty(read.Nodes);
        Assert.Equal(Evidence.Of(0, "every migration of it read, every table it makes, drops or renames proved"), Assert.Single(read.Inventories).Tables);
    }

    [Fact]
    public void A_table_made_and_installed_on_under_one_branching_up_is_never_proved()
    {
        Assert.Empty(Read(Notes + """if (Environment.ProcessorCount > 64) { migrationBuilder.EnableScopeIsolation("notes", "Tenant"); }"""));
    }

    [Fact]
    public void A_table_raw_sql_may_have_dropped_and_made_again_is_listed_afresh()
    {
        var read = Whole(Notes, """migrationBuilder.Sql("drop table notes;");""", Notes + """migrationBuilder.EnableScopeIsolation("notes", "Tenant");""");

        var notes = Assert.Single(read.Nodes);
        Assert.Equal(("notes", "002_M2"), (notes.Name, notes.Migration));
        Assert.Equal(Evidence.Of(new IsolationView("scope", "Tenant"), "EnableScopeIsolation in 002_M2"), notes.Isolation);
        Assert.Equal(Evidence.Unknown<int>("raw SQL in 001_M1, which the reader doesn't read"), Assert.Single(read.Inventories).Tables);
    }

    [Fact]
    public void Levees_own_sql_for_the_credential_leads_makes_no_table_of_the_apps()
    {
        const string Leads = """LeveeSchema.CredentialLeads(new Levee.CredentialLeads { ApiKeys = new("acme_") })""";

        var read = Whole(Notes, $"migrationBuilder.UpgradeLeveeSchema(); migrationBuilder.Sql({Leads});");
        var added = Whole(Notes, $$"""migrationBuilder.Sql({{Leads}} + "drop table notes;");""");

        Assert.Equal("notes", Assert.Single(read.Nodes).Name);
        Assert.Equal(Evidence.Of(1, "every migration of it read, every table it makes, drops or renames proved"), Assert.Single(read.Inventories).Tables);
        Assert.Empty(added.Nodes);
        Assert.Equal(Evidence.Unknown<int>("raw SQL in 001_M1, which the reader doesn't read"), Assert.Single(added.Inventories).Tables);
    }

    [Fact]
    public void An_operation_on_a_tables_columns_leaves_that_table_unknown()
    {
        var tables = Read(Notes + Create("lines") + """
                migrationBuilder.EnableScopeIsolation("notes", "Tenant");
                migrationBuilder.ShareAcrossScopes("lines");
                """,
            """migrationBuilder.RenameColumn(name: "Tenant", table: "notes", newName: "Owner");""");

        Assert.Equal(Evidence.Unknown<IsolationView>("001_M1's RenameColumn may undo what was installed on it"), tables.Single(t => t.Name == "notes").Isolation);
        Assert.True(tables.Single(t => t.Name == "lines").Isolation.Known);
    }

    private const string TargetModel = """
        |protected override void BuildTargetModel(ModelBuilder modelBuilder)
        {
            modelBuilder.HasAnnotation("ProductVersion", "10.0.0");
            modelBuilder.Entity("App.Note", b =>
            {
                b.Property<string>("Tenant").IsRequired().HasColumnType("text").HasColumnName("tenant_id");
                b.ToTable("notes", (string)null);
                b.HasAnnotation("Levee:ScopeIsolation", "Tenant");
            });
            SECOND
        }
        """;

    [Fact]
    public void Declared_isolation_is_read_from_the_migrations_own_target_model_on_its_column()
    {
        var notes = Assert.Single(Read(Notes + "migrationBuilder.EnableDeclaredIsolation(TargetModel);" + TargetModel.Replace("SECOND", "", StringComparison.Ordinal)));

        Assert.Equal(Evidence.Of(new IsolationView("scope", "tenant_id"), "HasScopeIsolation, installed by EnableDeclaredIsolation in 000_M0"), notes.Isolation);
    }

    [Fact]
    public void Declared_isolation_proves_what_it_installs_after_raw_sql()
    {
        var notes = Assert.Single(Read(Notes, """migrationBuilder.Sql("alter table notes enable row level security;");""",
            "migrationBuilder.EnableDeclaredIsolation(TargetModel);" + TargetModel.Replace("SECOND", "", StringComparison.Ordinal)));

        Assert.True(notes.Isolation.Known);
        Assert.Null(notes.Declared);
    }

    [Fact]
    public void Two_callbacks_for_one_entity_are_read_together()
    {
        var renamed = Assert.Single(Read(Notes + "migrationBuilder.EnableDeclaredIsolation(TargetModel);"
            + TargetModel.Replace("SECOND", """modelBuilder.Entity("App.Note", b => b.Property<string>("Tenant").HasColumnName("tenant_key"));""", StringComparison.Ordinal)));
        var joined = Assert.Single(Read(Notes + "migrationBuilder.EnableDeclaredIsolation(TargetModel);"
            + TargetModel.Replace(".HasColumnName(\"tenant_id\")", "", StringComparison.Ordinal)
                .Replace("SECOND", """modelBuilder.Entity("App.Note", b => b.Property<string>("Tenant").HasColumnName("tenant_key"));""", StringComparison.Ordinal)));

        Assert.False(renamed.Isolation.Known);
        Assert.Equal(new IsolationView("scope", "tenant_key"), joined.Isolation.Value);
    }

    [Fact]
    public void Declared_isolation_of_a_model_built_at_run_time_leaves_every_table_unknown()
    {
        var notes = Assert.Single(Read(Notes + """migrationBuilder.EnableScopeIsolation("notes", "Tenant");""",
            "migrationBuilder.EnableDeclaredIsolation(Model());|private static Microsoft.EntityFrameworkCore.Metadata.IModel Model() => null;"));

        Assert.Equal(Evidence.Unknown<IsolationView>("001_M1 installs what a model it builds at run time declares"), notes.Isolation);
    }
}
