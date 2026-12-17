using System.Text.Json;
using Levee.Fixtures.Tally;
using Levee.Generated;
using Levee.Mcp;

namespace Levee.Tests;

/// <summary>
/// A module's contracts referenced where its module isn't composed: the root's catalog holds none of its operations, and an MCP
/// projection shows none, over the wire or in-process, whatever catalog it's handed.
/// </summary>
public sealed class ModuleOperationsTests
{
    private static readonly OperationCatalog Contracts = Levee.Fixtures.Tally.Contracts.LeveeCatalog.Catalog;

    [Fact]
    public void A_root_composing_its_contracts_without_the_module_serves_none_of_it()
    {
        Assert.NotNull(Contracts.Find(typeof(CountTallyIn)));
        Assert.Null(LeveeComposition.Catalog.Find(typeof(CountTallyIn)));
        Assert.Null(LeveeComposition.Catalog.Find("levee.tally.forget"));
    }

    [Fact]
    public void A_remote_MCP_server_projects_none_of_a_modules_staff_operations_and_an_in_process_one_only_what_its_Host_serves()
    {
        static Task<Result<JsonElement>> Never() => throw new InvalidOperationException("Not sent.");
        var staff = new LeveeMcpOptions { Principal = _ => ValueTask.FromResult<Principal?>(new SystemPrincipal("levee.test")) };

        var remote = OperationTool.For(Contracts, new LeveeMcpOptions { Send = (_, _, _, _) => Never() });
        var absent = OperationTool.For(Contracts, staff, serving: LeveeComposition.Catalog);
        var none = OperationTool.For(Contracts, staff);

        Assert.Empty(remote);
        Assert.Empty(absent);
        Assert.Empty(none);
    }
}
