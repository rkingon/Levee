using Examples.Contracts;
using Examples.Host;
using Levee;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Examples.Tests.Notes;

// begin-snippet: pipeline-test
[Collection(PipelineFixture.Name)]
public sealed class CreateNoteTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task A_member_writes_a_note_in_their_own_tenant()
    {
        var ada = NewMember();

        var created = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Hello"), ada, Ct);

        Assert.True(created.IsSuccess, created.Error?.Message);
        Assert.Equal("Hello", created.Value.Text);
    }

    [Fact]
    public async Task A_member_is_refused_another_tenant()
    {
        var ada = NewMember();

        var created = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), $"globex-{Guid.NewGuid():N}", "Hello"), ada, Ct);

        Assert.Equal((ErrorKind.Forbidden, "access.denied"), (created.Error!.Kind, created.Error.Code));
    }

    [Fact]
    public async Task A_note_too_long_is_refused_and_nothing_is_written()
    {
        var ada = NewMember();

        var created = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, new string('x', 2001)), ada, Ct);

        Assert.Equal((ErrorKind.Validation, "notes.too_long"), (created.Error!.Kind, created.Error.Code));
        Assert.Equal(0L, await NotesIn(ada.Tenant));
    }

    // As the owner: what's there, whatever row-level security would show a caller.
    private async Task<long> NotesIn(string tenant)
    {
        await using var owner = new NpgsqlConnection(pipeline.Owner);
        await owner.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("select count(*) from notes where \"Tenant\" = $1", owner) { Parameters = { new() { Value = tenant } } };
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }
}
// end-snippet
