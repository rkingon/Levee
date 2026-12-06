using Examples.Contracts;
using Examples.Composition;
using Levee;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests.Notes;

/// <summary>The record a restore sends through Composition commits on its own, whatever the restore comes to.</summary>
[Collection(PipelineFixture.Name)]
public sealed class RestoreNotesTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task A_restore_that_fails_after_recording_its_attempt_keeps_the_attempt_and_none_of_its_notes()
    {
        var ada = NewMember();

        var restored = await Dispatcher.SendAsync(new RestoreNotes(ada.Tenant, "export-1", ["first", new string('x', 2001)]), ada, Ct);

        Assert.Equal("notes.too_long", restored.Error?.Code);
        Assert.Equal(0L, await CountAsync("select count(*) from notes where \"Tenant\" = $1", ada.Tenant));
        Assert.Equal(1L, await CountAsync(
            "select count(*) from restore_attempts where \"Tenant\" = $1 and \"Export\" = 'export-1' and \"Lines\" = 2 and \"TriedBy\" = 'ada'", ada.Tenant));
        Assert.Equal(1L, await CountAsync(
            "select count(*) from levee_audit where scope = $1 and operation = 'notes.restore_attempted' and subject = 'restore-log' and subject_kind = 'system'", ada.Tenant));
    }

    [Fact]
    public async Task A_restore_that_commits_keeps_its_attempt_and_its_notes()
    {
        var ada = NewMember();

        var restored = await Dispatcher.SendAsync(new RestoreNotes(ada.Tenant, "export-2", ["first", "second"]), ada, Ct);

        Assert.Equal(2, restored.Value);
        Assert.Equal(2L, await CountAsync("select count(*) from notes where \"Tenant\" = $1", ada.Tenant));
        Assert.Equal(1L, await CountAsync("select count(*) from restore_attempts where \"Tenant\" = $1", ada.Tenant));
    }

    // As the owner: what's there, whatever row-level security would show a caller.
    private async Task<long> CountAsync(string sql, string tenant)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var count = new NpgsqlCommand(sql, owner) { Parameters = { new() { Value = tenant } } };
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }
}
