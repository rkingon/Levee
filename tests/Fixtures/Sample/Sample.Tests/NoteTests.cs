using Levee;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Sample.Tests;

/// <summary>The notes' operations sent through the dispatcher, as a client sends them, on the Sample's schema under row-level security.</summary>
public sealed class NoteTests(SampleDatabase database) : IClassFixture<SampleDatabase>, IAsyncDisposable
{
    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }
    }

    private Dispatcher Dispatcher()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Sample:BannedWords"] = "list" }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create(database.Postgres.App));
        services.AddDbContext<SampleDbContext>((s, o) => o.UseNpgsql(s.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(configuration);
        services.AddLeveePostgres<SampleDbContext>();
        services.AddSingleton<IAccessPolicy, TenantAccess>();
        _provider = services.BuildServiceProvider();
        return _provider.GetRequiredService<Dispatcher>();
    }

    private static Member NewMember() => new("ada", $"acme-{Guid.NewGuid():N}");

    [Fact]
    public async Task A_note_written_is_listed_and_counted_in_its_tenant()
    {
        var dispatcher = Dispatcher();
        var ada = NewMember();
        Assert.True((await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "  Hello  "), ada, Ct)).IsSuccess);

        var listed = await dispatcher.SendAsync(new ListNotes(ada.Tenant), ada, Ct);
        var counted = await dispatcher.SendAsync(new CountNotes(ada.Tenant), ada, Ct);

        Assert.Equal("Hello", Assert.Single(listed.Value).Text);
        Assert.Equal(1, counted.Value);
    }

    [Fact]
    public async Task A_note_with_no_text_or_a_banned_word_is_refused_on_create_and_on_edit()
    {
        var dispatcher = Dispatcher();
        var ada = NewMember();
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Hello"), ada, Ct)).Value;

        Outcomes.Failed(await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "   "), ada, Ct), ErrorKind.Validation, "note.empty");
        Outcomes.Failed(await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "buy spam"), ada, Ct), ErrorKind.Validation, "note.banned");
        Outcomes.Failed(await dispatcher.SendAsync(new EditNote(note.Id, ada.Tenant, "", note.Version), ada, Ct), ErrorKind.Validation, "note.empty");
        Outcomes.Failed(await dispatcher.SendAsync(new EditNote(note.Id, ada.Tenant, "spam again", note.Version), ada, Ct), ErrorKind.Validation, "note.banned");
        Assert.Equal(1, (await dispatcher.SendAsync(new CountNotes(ada.Tenant), ada, Ct)).Value);
    }

    [Fact]
    public async Task An_edit_rewrites_the_note_and_its_history_names_both_writes()
    {
        var dispatcher = Dispatcher();
        var ada = NewMember();
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Hello"), ada, Ct)).Value;

        var edited = await dispatcher.SendAsync(new EditNote(note.Id, ada.Tenant, "Goodbye", note.Version), ada, Ct);
        var history = await dispatcher.SendAsync(new NoteHistory(note.Id, ada.Tenant), ada, Ct);

        Assert.Equal("Goodbye", edited.Value.Text);
        Assert.Equal(["notes.create", "notes.edit"], history.Value.Select(c => c.Operation));
    }

    [Fact]
    public async Task An_edit_of_a_note_another_tenant_holds_finds_none()
    {
        var dispatcher = Dispatcher();
        var ada = NewMember();
        var hank = new Member("hank", $"globex-{Guid.NewGuid():N}");
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Hello"), ada, Ct)).Value;

        var edited = await dispatcher.SendAsync(new EditNote(note.Id, hank.Tenant, "Mine now", note.Version), hank, Ct);

        Outcomes.Failed(edited, ErrorKind.NotFound, "note.missing");
    }
}
