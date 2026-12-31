using System.Text.Json;
using Levee.Assistant;
using Levee.Client;
using Levee.Fixtures.Tally;
using Levee.Generated;
using Levee.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Modules.Tests;

/// <summary>
/// One web's assistant, for a member and for the platform's staff: each given only their own tools over the web's client, a
/// module's staff operation among staff's, every call the ordinary pipeline's as that person, a destructive one still a
/// person's to approve, and each audited as an HTTP call the assistant reports it sent.
/// </summary>
public sealed class AssistantTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LeveeAssistant Assistant(WebApplication app, string caller, Action<LeveeAssistantOptions>? configure = null) => new ServiceCollection()
        .AddSingleton(new LeveeClient(StaffOnlyTests.As(app, caller), LeveeComposition.Catalog))
        .AddLeveeAssistant(configure)
        .BuildServiceProvider()
        .GetRequiredService<LeveeAssistant>();

    private static async Task<IReadOnlyList<AIFunction>> ToolsAsync(WebApplication app, string caller, AssistantPlace place, Action<LeveeAssistantOptions>? configure = null)
    {
        var tools = await Assistant(app, caller, configure).ToolsAsync(place, Ct);
        Assert.True(tools.IsSuccess, tools.Error?.Message);
        return tools.Value;
    }

    private static ValueTask<object?> CallAsync(AIFunction tool, object arguments) =>
        tool.InvokeAsync(new AIFunctionArguments(JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone())), Ct);

    [Fact]
    public async Task A_member_and_staff_in_one_web_are_each_given_their_own_tools_a_modules_staff_operation_among_staffs()
    {
        await using var postgres = await StaffOnlyTests.StartAsync();
        await using var app = StaffOnlyTests.Host(postgres);
        await app.StartAsync(Ct);
        var tenant = $"w-{Guid.NewGuid():N}";
        await StaffOnlyTests.NoteAsync(app.Services.GetRequiredService<Dispatcher>(), tenant);

        var member = await ToolsAsync(app, $"member:bob@{tenant}", AssistantPlace.Project(tenant));
        var staff = await ToolsAsync(app, "staff:ada", AssistantPlace.Project(tenant));
        var count = staff.Single(t => t.Name == "levee_tally_count_in");
        var counted = await CallAsync(count, new { tenant = "someone-else" });

        Assert.Contains(member, t => t.Name == "tally_note");
        Assert.DoesNotContain(member, t => t.Name.StartsWith("levee_tally_", StringComparison.Ordinal));
        Assert.Contains(staff, t => t.Name == "levee_tally_forget");
        Assert.Equal(1, Assert.IsType<JsonElement>(counted).GetInt64());
        Assert.DoesNotContain(await ToolsAsync(app, "staff:ada", AssistantPlace.None), t => t.Name == "levee_tally_count_in");
    }

    [Fact]
    public async Task A_members_call_is_audited_as_theirs_over_http_reported_as_the_assistants()
    {
        await using var postgres = await StaffOnlyTests.StartAsync();
        await using var app = StaffOnlyTests.Host(postgres);
        await app.StartAsync(Ct);
        var tenant = $"a-{Guid.NewGuid():N}";
        var note = (await ToolsAsync(app, $"member:bob@{tenant}", AssistantPlace.Project(tenant))).Single(t => t.Name == "tally_note");

        Assert.IsType<JsonElement>(await CallAsync(note, new { id = Guid.NewGuid(), body = "from the chat" }));
        await StaffOnlyTests.NoteAsync(app.Services.GetRequiredService<Dispatcher>(), tenant);

        await using var owner = new NpgsqlConnection(postgres.Owner);
        await owner.OpenAsync(Ct);
        await using var read = new NpgsqlCommand(
            "select subject, entry, coalesce(http->>'origin', '-') from public.levee_audit where scope = @tenant and operation = 'tally.note' order by at", owner);
        read.Parameters.AddWithValue("tenant", tenant);
        await using var rows = await read.ExecuteReaderAsync(Ct);
        List<(string, string, string)> audited = [];
        while (await rows.ReadAsync(Ct))
        {
            audited.Add((rows.GetString(0), rows.GetString(1), rows.GetString(2)));
        }
        Assert.Equal([($"bob@{tenant}", "http", "assistant"), ($"ada@{tenant}", "app", "-")], audited);
    }

    [Fact]
    public async Task A_destructive_tool_is_still_a_persons_to_approve_the_apps_own_approval_granting_nothing()
    {
        await using var postgres = await StaffOnlyTests.WithApprovalsAsync();
        await using var app = StaffOnlyTests.Approving(postgres);
        await app.StartAsync(Ct);
        var tenant = $"d-{Guid.NewGuid():N}";
        var line = await StaffOnlyTests.NoteAsync(app.Services.GetRequiredService<Dispatcher>(), tenant);
        var forget = (await ToolsAsync(app, "staff:ada", AssistantPlace.Project(tenant), o => o.RequiresApproval = d => d.Destructive))
            .Single(t => t.Name == "levee_tally_forget");

        // What the app's chat does once its person approved the tool: invoke it. The platform still asks for its own approval.
        var refused = Assert.IsType<JsonElement>(await CallAsync(forget, new { id = line }));
        var receipt = System.Text.RegularExpressions.Regex.Match(refused.GetProperty("detail").GetString()!, "receipt is ([0-9a-f]{64})").Groups[1].Value;
        var kept = await StaffOnlyTests.KeptAsync(postgres, line);
        await StaffOnlyTests.ApproveAsync(postgres, receipt, "ada");
        var approved = Assert.IsType<JsonElement>(await CallAsync(forget, new { id = line }));

        Assert.IsType<ApprovalRequiredAIFunction>(forget);
        Assert.Equal(LeveeErrors.ApprovalRequired, refused.GetProperty("code").GetString());
        Assert.True(kept);
        Assert.Equal(JsonValueKind.Object, approved.ValueKind);
        Assert.False(approved.TryGetProperty("code", out _));
        Assert.False(await StaffOnlyTests.KeptAsync(postgres, line));
    }
}
