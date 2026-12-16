namespace Levee.Cli.Tests;

/// <summary>A model drawn: only what it proves, each edge named for what proves it, the same text every time.</summary>
public sealed class ArchMermaidTests
{
    [Theory]
    [InlineData("modules")]
    [InlineData("roles")]
    [InlineData("operations")]
    [InlineData("data")]
    public void Each_view_draws_the_same_model_the_same_way(string view) =>
        Assert.Equal(ArchMermaid.Render(DiagramTests.Model(), view), ArchMermaid.Render(DiagramTests.Model(), view));

    [Fact]
    public void Names_that_differ_only_in_punctuation_are_two_nodes()
    {
        var model = DiagramTests.Model() with
        {
            Roles = [new("A.B", "Contracts", "host", [], []), new("A_B", "Contracts", "host", ["A.B"], [])],
            Modules = [],
        };

        var drawn = ArchMermaid.Render(model, "roles");

        Assert.Contains("a0[\"A.B\"]", drawn, StringComparison.Ordinal);
        Assert.Contains("a1[\"A_B\"]", drawn, StringComparison.Ordinal);
        Assert.Contains("a1 --> a0", drawn, StringComparison.Ordinal);
    }

    [Fact]
    public void A_label_is_never_read_as_mermaid()
    {
        Assert.Equal("List#lt;Note#gt; #quot;a#quot; #35;1", ArchMermaid.Label("List<Note> \"a\" #1"));
    }

    [Fact]
    public void A_tables_isolation_is_drawn_as_known_declared_or_unknown()
    {
        var drawn = ArchMermaid.Render(DiagramTests.Model(), "data");

        Assert.Contains("t0[(\"notes<br/>scope(Tenant) · feed\")]", drawn, StringComparison.Ordinal);
        Assert.Contains("t1[(\"notes.archive<br/>declared scope(Tenant), not proved\")]", drawn, StringComparison.Ordinal);
        // A context whose tables aren't proved is drawn as that, not left out as if it had none.
        Assert.Contains("u0[\"App.ArchiveDb · App.Adapters<br/>tables unknown: 003_Move keeps its MigrationBuilder", drawn, StringComparison.Ordinal);
        Assert.Contains("class t1,u0 unknown", drawn, StringComparison.Ordinal);
    }

    [Fact]
    public void The_modules_view_draws_ports_adapters_and_vendors_by_what_proves_each()
    {
        var drawn = ArchMermaid.Render(DiagramTests.Model(), "modules");

        Assert.Contains("p0{{\"App.IRates\"}}", drawn, StringComparison.Ordinal);
        Assert.Contains("a1 -->|declares port| p0", drawn, StringComparison.Ordinal);
        Assert.Contains("a0 -->|implements as acme| p0", drawn, StringComparison.Ordinal);
        Assert.Contains("a0 -->|declares provider| v0", drawn, StringComparison.Ordinal);
        // Found in the solution, not referenced by the Host: dashed.
        Assert.Contains("class a3 solution", drawn, StringComparison.Ordinal);
    }

    [Fact]
    public void The_operations_view_draws_a_client_to_the_contracts_it_references()
    {
        var model = DiagramTests.Model() with
        {
            Roles = [.. DiagramTests.Model().Roles, new("App.Contracts", "Contracts", "host", [], [])],
        };

        var drawn = ArchMermaid.Render(model, "operations");

        Assert.Contains("subgraph a4[\"App.Contracts\"]", drawn, StringComparison.Ordinal);
        Assert.Contains("o0[\"notes.create<br/>member · read|write · input\"]", drawn, StringComparison.Ordinal);
        Assert.Contains("a3 -->|references| a4", drawn, StringComparison.Ordinal);
    }

    [Fact]
    public void The_containers_are_what_runs_and_what_it_proves_it_reaches()
    {
        var c4 = ArchMermaid.C4(DiagramTests.Model());

        Assert.Contains("Container(a2, \"App.Host\", \"Host\", \"1 operation, 0 subscriptions\")", c4, StringComparison.Ordinal);
        Assert.Contains("ContainerDb(db, \"PostgreSQL\", \"\", \"2 tables its migrations make, and those of 1 context(s) not proved\")", c4, StringComparison.Ordinal);
        Assert.Contains("Rel(a2, db, \"migrations in App.Adapters\")", c4, StringComparison.Ordinal);
        Assert.Contains("Rel(a3, a2, \"references App.Contracts\")", c4, StringComparison.Ordinal);
        Assert.Contains("Rel(a2, v0, \"declares provider\")", c4, StringComparison.Ordinal);
    }
}
