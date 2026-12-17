using Examples.Contracts;
using Examples.Composition;
using Levee;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

/// <summary>A tenant's notes read every way the catalog offers, each as the member whose tenant they are.</summary>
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

    /// <summary>
    /// The page past <paramref name="after"/> once nothing is held back: the horizon is the database's, so another test's
    /// transaction still running holds this tenant's notes back too, for as long as it runs.
    /// </summary>
    private async Task<NotesPage> SettledAsync(Member member, FeedCursor after)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var page = await Dispatcher.SendAsync(new NotesSince(member.Tenant, after), member, Ct);
            Assert.True(page.IsSuccess, page.Error?.Message);
            if (!page.Value.Pending)
            {
                return page.Value;
            }
            Assert.True(DateTime.UtcNow < deadline, "The feed still holds notes back after 30 seconds.");
            await Task.Delay(100, Ct);
        }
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

        var page = await SettledAsync(ada, FeedCursor.Start);

        Assert.Equal([note.Id], page.Notes.Select(n => n.Id));
    }

    /// <summary>A note committed behind a write still running is held back, and the page says so; once it ends, it's read.</summary>
    [Fact]
    public async Task The_feed_says_a_note_is_held_back_and_a_reader_from_now_gets_only_what_comes_after()
    {
        var ada = NewMember();
        await WriteAsync(ada, "Before");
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
        var since = await SettledAsync(ada, now.Value);

        // The horizon is the cluster's: another test's transaction may hold back more, never less.
        Assert.True(page.Value.Pending);
        Assert.DoesNotContain(after.Id, page.Value.Notes.Select(n => n.Id));
        Assert.Equal([after.Id], since.Notes.Select(n => n.Id));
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
    public async Task A_follow_reads_the_tenants_notes_from_its_feed_then_each_one_posted()
    {
        var ada = NewMember();
        var first = await WriteAsync(ada, "Hello");
        using var following = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        following.CancelAfter(TimeSpan.FromSeconds(60));

        var followed = await Dispatcher.SubscribeAsync(new FollowNotes(ada.Tenant), ada, following.Token);

        Assert.True(followed.IsSuccess, followed.Error?.Message);
        await using var notes = followed.Value.GetAsyncEnumerator(following.Token);
        Assert.True(await notes.MoveNextAsync());
        Assert.Equal(first.Id, notes.Current.Id);
        var posted = await Dispatcher.SendAsync(new PostNote(Guid.CreateVersion7(), ada.Tenant, "Again"), ada, Ct);
        Assert.True(posted.IsSuccess, posted.Error?.Message);
        Assert.True(await notes.MoveNextAsync());
        Assert.Equal(posted.Value.Id, notes.Current.Id);
        await following.CancelAsync();
    }

    [Fact]
    public async Task A_restore_with_a_line_too_long_is_refused_by_its_kind_and_code()
    {
        var ada = NewMember();

        var restored = await Dispatcher.SendAsync(new RestoreNotes(ada.Tenant, "export-1", [new string('x', 2001)]), ada, Ct);

        Outcomes.Failed(restored, ErrorKind.Validation, "notes.too_long");
    }
}
