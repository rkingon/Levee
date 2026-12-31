using System.Text.Json;
using Levee.Assistant;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A member's assistant in a Host: its tools held to the project the app binds, though the person may reach another, each
/// call judged by their roles as it's made and audited as the assistant's. As the runtime role.
/// </summary>
public sealed partial class MembershipTests
{
    private static async Task<IReadOnlyList<AIFunction>> ToolsAsync(IHost host, Principal person, AssistantPlace place)
    {
        var assistant = new ServiceCollection()
            .AddSingleton(host.Services.GetRequiredService<Dispatcher>())
            .AddLeveeAssistant(o => o.Include = d => d.Name.StartsWith("membership.", StringComparison.Ordinal))
            .BuildServiceProvider()
            .GetRequiredService<LeveeAssistant>();
        var tools = await assistant.ToolsAsync(person, place, Ct);
        Assert.True(tools.IsSuccess, tools.Error?.Message);
        return tools.Value;
    }

    private static ValueTask<object?> CallAsync(AIFunction tool, object arguments) =>
        tool.InvokeAsync(new AIFunctionArguments(JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone())), Ct);

    private static async Task<long> NotesAsync(Database db, string workspace)
    {
        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"select count(*) from member_notes where workspace = '{workspace}'", connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task An_assistant_bound_to_one_project_never_reaches_another_the_person_may_also_reach()
    {
        var db = await DatabaseAsync();
        await BootstrapAsync(db.Owner, Globex, "ada", "owner");
        using var host = Build(db);
        var tools = await ToolsAsync(host, new Person("ada"), AssistantPlace.Project(Acme));
        var globexBefore = await NotesAsync(db, Globex);

        var wrote = await CallAsync(tools.Single(t => t.Name == "membership_note_add"), new { Workspace = Globex, text = "steered" });
        var read = await CallAsync(tools.Single(t => t.Name == "membership_notes"), new { WORKSPACE = Globex });

        Assert.Equal(JsonValueKind.Object, Assert.IsType<JsonElement>(wrote).ValueKind);
        Assert.Equal(3, Assert.IsType<JsonElement>(read).GetProperty("notes").GetInt64());
        Assert.Equal(globexBefore, await NotesAsync(db, Globex));
        Assert.Equal(3, await NotesAsync(db, Acme));
    }

    [Fact]
    public async Task A_role_lowered_after_the_tools_were_made_refuses_the_assistants_call()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var dispatcher = host.Services.GetRequiredService<Dispatcher>();
        Assert.True((await dispatcher.SendAsync(new GrantMember(Acme, "dee", "writer"), new Person("ada"), Ct)).IsSuccess);
        var add = (await ToolsAsync(host, new Person("dee"), AssistantPlace.Project(Acme))).Single(t => t.Name == "membership_note_add");

        Assert.True((await dispatcher.SendAsync(new GrantMember(Acme, "dee", "reader"), new Person("ada"), Ct)).IsSuccess);
        var refused = Assert.IsType<JsonElement>(await CallAsync(add, new { text = "too late" }));

        Assert.Equal(LeveeErrors.RoleRefused, refused.GetProperty("code").GetString());
        Assert.Equal(2, await NotesAsync(db, Acme));
    }

    [Fact]
    public async Task An_assistants_call_in_process_is_audited_as_the_assistants_for_the_person()
    {
        var db = await DatabaseAsync();
        using var host = Build(db);
        var add = (await ToolsAsync(host, new Person("ada"), AssistantPlace.Project(Acme))).Single(t => t.Name == "membership_note_add");

        await CallAsync(add, new { text = "audited" });

        await using var connection = new NpgsqlConnection(db.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("select subject || '/' || entry || '/' || coalesce(http::text, '-') from levee_audit where operation = 'membership.note_add'", connection);
        Assert.Equal("ada/assistant/-", (string)(await command.ExecuteScalarAsync(Ct))!);
    }
}
