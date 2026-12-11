using Examples.Contracts;
using Examples.Composition;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>A tenant's notes read every way the catalog offers, each as the member whose tenant they are.</summary>
[Collection(PipelineFixture.Name)]
public sealed class NoteReadsTests(PipelineFixture pipeline)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Dispatcher => pipeline.Host.Services.GetRequiredService<Dispatcher>();

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    private async Task<NoteView> WriteAsync(Member member, string text)
    {
        var created = await Dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), member.Tenant, text), member, Ct);
        Assert.True(created.IsSuccess, created.Error?.Message);
        return created.Value;
    }

    [Fact]
    public async Task A_note_is_read_back_by_its_id_and_one_that_isnt_there_is_not_found()
    {
        var ada = NewMember();
        var note = await WriteAsync(ada, "Hello");

        var found = await Dispatcher.SendAsync(new GetNote(note.Id, ada.Tenant), ada, Ct);
        var missing = await Dispatcher.SendAsync(new GetNote(Guid.CreateVersion7(), ada.Tenant), ada, Ct);

        Assert.Equal(note, found.Value);
        Outcomes.Failed(missing, ErrorKind.NotFound, "notes.not_found");
    }

    [Fact]
    public async Task An_import_writes_a_note_per_line_and_the_list_and_counts_see_them()
    {
        var ada = NewMember();

        var imported = await Dispatcher.SendAsync(new ImportNotes(ada.Tenant, "a spreadsheet", ["first", "second"]), ada, Ct);
        var listed = await Dispatcher.SendAsync(new ListNotes(ada.Tenant), ada, Ct);
        var counted = await Dispatcher.SendAsync(new CountNotes(ada.Tenant), ada, Ct);
        var summary = await Dispatcher.SendAsync(new NoteSummary(ada.Tenant), ada, Ct);

        Assert.Equal(2, imported.Value);
        Assert.Equal(["first", "second"], listed.Value.Select(n => n.Text).Order());
        Assert.Equal(2, counted.Value);
        Assert.Equal(new NoteSummaryView(2), summary.Value);
    }

    [Fact]
    public async Task The_feed_hands_a_tenants_notes_from_its_start()
    {
        var ada = NewMember();
        var note = await WriteAsync(ada, "Hello");

        var page = await Dispatcher.SendAsync(new NotesSince(ada.Tenant, FeedCursor.Start), ada, Ct);

        Assert.Equal([note.Id], page.Value.Notes.Select(n => n.Id));
    }

    /// <summary>A note committed behind a write still running is held back, and the page says so; once it ends, it's read.</summary>
    [Fact]
    public async Task The_feed_says_a_note_is_held_back_and_a_reader_from_now_gets_only_what_comes_after()
    {
        var ada = NewMember();
        var before = await WriteAsync(ada, "Before");
        var now = await Dispatcher.SendAsync(new NotesNow(ada.Tenant), ada, Ct);
        await using var running = new Npgsql.NpgsqlConnection(pipeline.App);
        await running.OpenAsync(Ct);
        await using var held = await running.BeginTransactionAsync(Ct);
        foreach (var sql in new[] { "select set_config('levee.scope', $1, true)",
            "insert into notes (\"Id\", \"Tenant\", \"Text\", \"CreatedAt\") values (gen_random_uuid(), $1, 'held', now())" })
        {
            await using var command = new Npgsql.NpgsqlCommand(sql, running, held);
            command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = ada.Tenant });
            await command.ExecuteNonQueryAsync(Ct);
        }
        var after = await WriteAsync(ada, "After");

        var page = await Dispatcher.SendAsync(new NotesSince(ada.Tenant, FeedCursor.Start), ada, Ct);
        await held.RollbackAsync(Ct);
        var since = await Dispatcher.SendAsync(new NotesSince(ada.Tenant, now.Value), ada, Ct);

        // The horizon is the cluster's: another test's transaction may hold back more, never less.
        Assert.True(page.Value.Pending);
        Assert.DoesNotContain(after.Id, page.Value.Notes.Select(n => n.Id));
        Assert.DoesNotContain(before.Id, since.Value.Notes.Select(n => n.Id));
        Assert.True(since.Value.Notes.Count == 1 || since.Value.Pending);
    }

    [Fact]
    public async Task A_watch_opens_with_the_tenants_notes()
    {
        var ada = NewMember();
        var note = await WriteAsync(ada, "Hello");
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var watched = await Dispatcher.SubscribeAsync(new WatchNotes(ada.Tenant), ada, watching.Token);

        Assert.True(watched.IsSuccess, watched.Error?.Message);
        await using var notes = watched.Value.GetAsyncEnumerator(watching.Token);
        Assert.True(await notes.MoveNextAsync());
        Assert.Equal(note.Id, notes.Current.Id);
        await watching.CancelAsync();
    }

    [Fact]
    public async Task A_restore_with_a_line_too_long_is_refused_by_its_kind_and_code()
    {
        var ada = NewMember();

        var restored = await Dispatcher.SendAsync(new RestoreNotes(ada.Tenant, "export-1", [new string('x', 2001)]), ada, Ct);

        Outcomes.Failed(restored, ErrorKind.Validation, "notes.too_long");
    }
}
