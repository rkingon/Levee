using System.Text.Json;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Mcp;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// Staff's admin over an MCP client, as an agent reaches it in-process: the tools listed to staff and to no one else, a read
/// answered by name with what a person may see, a member refused by name too, and a change made only as the call a person approved.
/// </summary>
public sealed class StaffAdminMcpTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly StaffMember Staff = new("ops@platform.test", "session-mcp");

    private IHost Build()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddLeveeOxbow(null).AddLeveeJobs();
        builder.Services.AddSingleton<IAccessPolicy, StaffAdminAccess>();
        builder.Services.AddScoped<IApprovals, ApproveAll>();
        return builder.Build();
    }

    [Fact]
    public async Task Staff_alone_see_the_admin_tools_and_call_them_by_name_a_change_as_the_call_approved()
    {
        using var host = Build();
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        var tenant = $"t{Guid.CreateVersion7():N}";
        var ada = new Member($"ada@{tenant}", tenant);
        var id = Guid.CreateVersion7();
        var job = (await dispatcher.SendAsync(new QueueCancellable(tenant, id, DateTimeOffset.UtcNow.AddDays(1), CancellableWork.UntilReleased), ada, Ct)).Value;
        await postgres.ExecuteAsync($"""
            update oxbow_job set errors = array[jsonb_build_object('attempt', 1, 'at', now(), 'error', 'InvalidOperationException: sk_live_LEAKED')]
            where id = {job}
            """);
        // In-process, as the Host's own server projects its catalog: its staff's tools are what that catalog serves.
        var catalog = host.Services.GetRequiredService<OperationCatalog>();
        var tools = OperationTool.For(catalog, new LeveeMcpOptions { Principal = _ => ValueTask.FromResult<Principal?>(Staff) }, serving: catalog)
            .ToDictionary(t => t.ProtocolTool.Name);
        await using var server = McpServer.Create(new StreamServerTransport(Stream.Null, Stream.Null), new McpServerOptions());

        async Task<List<string>> ListedTo(Principal who)
        {
            var request = new RequestContext<ListToolsRequestParams>(server, new JsonRpcRequest { Method = "tools/list" }, new ListToolsRequestParams())
            {
                Services = host.Services,
            };
            var listed = await OperationTool.ListAsync(new ListToolsResult { Tools = [.. tools.Values.Select(t => t.ProtocolTool)] }, request, tools,
                new LeveeMcpOptions { Principal = _ => ValueTask.FromResult<Principal?>(who) }, host.Services, Ct);
            return [.. listed.Tools.Select(t => t.Name).Where(n => n.StartsWith("levee_", StringComparison.Ordinal))];
        }

        async Task<string> Call(Principal who, string tool, Dictionary<string, JsonElement> arguments)
        {
            var answered = await tools[tool].CallAsync((name, input, ct) => dispatcher.SendFromClientAsync(Entry.Mcp, name, input, who, ct), arguments, null, Ct);
            return (answered.IsError == true ? "error:" : "") + Assert.IsType<TextContentBlock>(Assert.Single(answered.Content)).Text;
        }

        var toStaff = await ListedTo(Staff);
        var toAda = await ListedTo(ada);
        var inspected = await Call(Staff, "levee_jobs_inspect", new() { ["job"] = JsonSerializer.SerializeToElement(job) });
        var byAda = await Call(ada, "levee_jobs_inspect", new() { ["job"] = JsonSerializer.SerializeToElement(job) });
        var cancelled = await Call(Staff, "levee_jobs_cancel", new() { ["job"] = JsonSerializer.SerializeToElement(job), ["attemptedAt"] = JsonSerializer.SerializeToElement<DateTimeOffset?>(null) });

        Assert.Contains("levee_jobs_cancel", toStaff);
        Assert.Contains("levee_audit_query", toStaff);
        Assert.Empty(toAda);
        Assert.True(tools["levee_jobs_cancel"].ProtocolTool.Annotations!.DestructiveHint);
        Assert.Contains("probe.run_cancellable", inspected, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_live_LEAKED", inspected, StringComparison.Ordinal);
        Assert.StartsWith("error:", byAda, StringComparison.Ordinal);
        Assert.Contains(LeveeErrors.StaffOnly, byAda, StringComparison.Ordinal);
        Assert.Equal("\"waiting\"", cancelled);
        Assert.Contains(ApproveAll.Asked, a => a.Operation.Name == "levee.jobs.cancel" && a.Principal == Staff && a.Input.Contains($"{job}", StringComparison.Ordinal));
        Assert.Equal("cancelled", await postgres.TextAsync("select state::text from oxbow_job where id = $1", job));
    }
}
