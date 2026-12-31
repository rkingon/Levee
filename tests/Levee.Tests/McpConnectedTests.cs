using System.Text.Json;
using Levee.Generated;
using Levee.Mcp;

namespace Levee.Tests;

/// <summary>A client a member connected to a whole organization: told which organization by the server, never asked for it.</summary>
public sealed class McpConnectedTests
{
    private sealed record Connected(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;

    private static readonly Connected Claudia = new("ada", "acme-org", "client", new HashSet<string>());

    private static OperationTool Tool(string name, params string[] bound) =>
        OperationTool.For(LeveeComposition.Catalog, new LeveeMcpOptions { BoundInputs = bound }).Single(t => t.ProtocolTool.Name == name);

    private static Dictionary<string, JsonElement> Sent(string name, string? value) => new() { [name] = JsonSerializer.SerializeToElement(value) };

    private static string Text(IDictionary<string, JsonElement>? arguments) => JsonSerializer.Serialize(arguments);

    [Fact]
    public void The_organization_a_client_named_none_of_is_its_connections_own()
    {
        var org = Tool("here_org");

        Assert.Equal("""{"organization":"acme-org"}""", Text(org.Filled(null, Claudia)));
        Assert.Equal("""{"extra":"x","organization":"acme-org"}""", Text(org.Filled(Sent("extra", "x"), Claudia)));
    }

    [Theory]
    [InlineData("organization", "other-org")]
    [InlineData("ORGANIZATION", "other-org")]
    [InlineData("organization", "")]
    [InlineData("organization", null)]
    public void One_the_client_named_goes_on_as_it_came(string name, string? value)
    {
        var sent = Sent(name, value);

        Assert.Same(sent, Tool("here_org").Filled(sent, Claudia));
    }

    [Fact]
    public void Anyone_else_and_any_other_tool_is_filled_nothing()
    {
        Assert.Null(Tool("here_org").Filled(null, new Member("ada", "acme", Admin: true)));
        Assert.Null(Tool("here_org").Filled(null, null));
        Assert.Null(Tool("probe_echo").Filled(null, Claudia));
        // Bound by the app, it's the app's to fill; joined from two inputs, no one of them carries it.
        Assert.Null(Tool("here_org", "Organization").Filled(null, Claudia));
        Assert.Null(Tool("mcp_probe_joined_org").Filled(null, Claudia));
        // Read from another input where one's unset: filled, it would outrank the organization the client did name.
        var sent = Sent("organization", "other-org");
        Assert.Same(sent, Tool("mcp_probe_either_org").Filled(sent, Claudia));
    }

    [Fact]
    public void The_tool_is_shown_without_it_and_the_one_every_session_shares_keeps_it()
    {
        var org = Tool("here_org");
        var joined = Tool("mcp_probe_joined_org");

        var shown = org.Connected(org.ProtocolTool);

        Assert.False(shown.InputSchema.GetProperty("properties").TryGetProperty("organization", out _));
        Assert.DoesNotContain("organization", shown.InputSchema.GetRawText(), StringComparison.Ordinal);
        Assert.Equal((org.ProtocolTool.Name, org.ProtocolTool.Description, org.ProtocolTool.Annotations!.ReadOnlyHint), (shown.Name, shown.Description, shown.Annotations!.ReadOnlyHint));
        Assert.True(org.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("organization", out _));
        Assert.Same(joined.ProtocolTool, joined.Connected(joined.ProtocolTool));
    }
}

/// <summary>Its organization joined from two inputs: no one of them carries it.</summary>
[Operation("mcp_probe.joined_org", "here.org", Level = ScopeLevel.Parent)]
public sealed record McpJoinedOrg(string Region, string Name) : IOperation<int>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Region + Name;
}

/// <summary>Its organization read from whichever of two inputs is set.</summary>
[Operation("mcp_probe.either_org", "here.org", Level = ScopeLevel.Parent)]
public sealed record McpEitherOrg(string? Override, string? Organization) : IOperation<int>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Override ?? Organization!;
}

internal sealed class McpEitherOrgHandler : IOperationHandler<McpEitherOrg, int>
{
    public Task<Result<int>> HandleAsync(McpEitherOrg operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
}

internal sealed class McpJoinedOrgHandler : IOperationHandler<McpJoinedOrg, int>
{
    public Task<Result<int>> HandleAsync(McpJoinedOrg operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
}
