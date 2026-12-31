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

    private static JsonElement Input(string json) => JsonDocument.Parse(json).RootElement;

    private static string Sent(OperationTool tool, string json, Principal? caller) => tool.Filled(Input(json), caller).GetRawText();

    [Theory]
    [InlineData("here_org", """{}""", """{"organization":"acme-org"}""")]
    [InlineData("here_org", """{"extra":"x"}""", """{"extra":"x","organization":"acme-org"}""")]
    [InlineData("mcp_probe_either_org", """{}""", """{"override":"acme-org"}""")]
    [InlineData("mcp_probe_fallback_org", """{"region":"other"}""", """{"region":"other"}""")]
    public void The_organization_a_client_named_none_of_is_its_connections_own(string tool, string sent, string filled) =>
        Assert.Equal(filled, Sent(Tool(tool), sent, Claudia));

    [Theory]
    [InlineData("here_org", """{"organization":"other-org"}""")]
    [InlineData("here_org", """{"ORGANIZATION":"other-org"}""")]
    [InlineData("here_org", """{"organization":""}""")]
    [InlineData("here_org", """{"organization":null}""")]
    // Named by the input that stands in for the one unset: filling that one would outrank it, and move a write.
    [InlineData("mcp_probe_either_org", """{"organization":"other-org"}""")]
    [InlineData("mcp_probe_fallback_org", """{"region":"other","name":"org"}""")]
    // Joined from two: no one of them carries it.
    [InlineData("mcp_probe_joined_org", """{}""")]
    public void One_the_client_named_goes_on_as_it_came(string tool, string sent) => Assert.Equal(sent, Sent(Tool(tool), sent, Claudia));

    [Fact]
    public void Anyone_else_and_any_other_tool_is_filled_nothing()
    {
        Assert.Equal("{}", Sent(Tool("here_org"), "{}", new Member("ada", "acme", Admin: true)));
        Assert.Equal("{}", Sent(Tool("here_org"), "{}", null));
        Assert.Equal("{}", Sent(Tool("probe_echo"), "{}", Claudia));
        // Bound by the app, it's the app's to fill.
        Assert.Equal("{}", Sent(Tool("here_org", "Organization"), "{}", Claudia));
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
public sealed record McpEitherOrg(string? Override = null, string? Organization = null) : IOperation<int>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Override ?? Organization!;
}

/// <summary>Its organization joined from two inputs where the one that names it is unset.</summary>
[Operation("mcp_probe.fallback_org", "here.org", Level = ScopeLevel.Parent)]
public sealed record McpFallbackOrg(string? Region = null, string? Name = null, string? Organization = null) : IOperation<int>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization ?? $"{Region}-{Name}";
}

internal sealed class McpFallbackOrgHandler : IOperationHandler<McpFallbackOrg, int>
{
    public Task<Result<int>> HandleAsync(McpFallbackOrg operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
}

internal sealed class McpEitherOrgHandler : IOperationHandler<McpEitherOrg, int>
{
    public Task<Result<int>> HandleAsync(McpEitherOrg operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
}

internal sealed class McpJoinedOrgHandler : IOperationHandler<McpJoinedOrg, int>
{
    public Task<Result<int>> HandleAsync(McpJoinedOrg operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
}
