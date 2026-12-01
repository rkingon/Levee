using System.Net;
using Levee;
using Levee.Caching;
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

/// <summary>A member of one tenant, as the app's host establishes them.</summary>
public sealed record Member(string Subject, string Tenant) : Principal(Subject);

/// <summary>The app's access policy, as these tests compose it: a member acts in their own tenant.</summary>
[Refuses("access.tenant")]
internal sealed class TenantAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(
        request.Principal is Member m && request.Scope.Key == m.Tenant ? null : Error.Forbidden("access.tenant", "Not your tenant."));
}

/// <summary>Postgres as production has it, with the Sample's schema: one for every test here.</summary>
public sealed class SampleDatabase : IAsyncLifetime
{
    public LeveePostgres Postgres { get; private set; } = null!;

    public async ValueTask InitializeAsync() =>
        Postgres = await LeveePostgres.StartAsync(new LeveePostgresOptions
        {
            Image = Environment.GetEnvironmentVariable("LEVEE_POSTGRES_IMAGE") ?? "postgres:17-alpine",
            Sql = SampleDbContext.Sql,
        });

    public async ValueTask DisposeAsync() => await Postgres.DisposeAsync();
}

/// <summary>
/// <c>notes.translate</c> sent through the dispatcher, as a client sends it: the note read in its tenant under row-level
/// security, its text translated by Lingo over a fake of Lingo's wire, and the view the handler makes of it.
/// </summary>
public sealed class TranslateNoteTests(SampleDatabase database) : IClassFixture<SampleDatabase>, IAsyncDisposable
{
    private VendorWire _lingo = null!;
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
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Sample:BannedWords"] = "none",
            ["Sample:Translations"] = "lingo",
            ["Lingo:Url"] = "https://lingo.test/",
            ["Lingo:Key"] = "key-1",
            ["Lingo:Calls:RetryDelay"] = "00:00:00",
        }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create(database.Postgres.App));
        services.AddDbContext<SampleDbContext>((s, o) => o.UseNpgsql(s.GetRequiredService<NpgsqlDataSource>()));
        services.AddLeveeOperations(configuration);
        services.AddLeveePostgres<SampleDbContext>();
        services.AddLeveeCaching();
        services.AddSingleton<IAccessPolicy, TenantAccess>();
        _lingo = services.AddLeveeVendorWire("lingo");
        _provider = services.BuildServiceProvider();
        return _provider.GetRequiredService<Dispatcher>();
    }

    [Fact]
    public async Task A_note_is_translated_into_its_view_in_the_language_asked_for()
    {
        var dispatcher = Dispatcher();
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Hello"), ada, Ct)).Value;
        _lingo.AnswersJson(HttpStatusCode.OK, """{"translated_text":"Bonjour","detected_source_lang":"en"}""");

        var translated = await dispatcher.SendAsync(new TranslateNote(note.Id, ada.Tenant, "FR"), ada, Ct);

        Assert.Equal(new TranslationView(note.Id, "fr", "Bonjour"), translated.Value);
        var sent = Assert.Single(_lingo.Sent);
        Assert.Equal(("v1/translations", """{"text":"Hello","target_lang":"fr"}"""), (sent.Path, sent.Body));
    }

    [Fact]
    public async Task Another_tenants_note_isnt_there_to_translate_and_Lingo_is_sent_nothing()
    {
        var dispatcher = Dispatcher();
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var hank = new Member("hank", $"globex-{Guid.NewGuid():N}");
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Hello"), ada, Ct)).Value;

        var translated = await dispatcher.SendAsync(new TranslateNote(note.Id, hank.Tenant, "fr"), hank, Ct);

        Assert.Equal("note.missing", translated.Error!.Code);
        Assert.Empty(_lingo.Sent);
    }

    [Fact]
    public async Task A_language_that_isnt_one_is_refused_before_the_note_is_read()
    {
        var dispatcher = Dispatcher();
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");

        var translated = await dispatcher.SendAsync(new TranslateNote(Guid.CreateVersion7(), ada.Tenant, "not a language"), ada, Ct);

        Assert.Equal("language.invalid", translated.Error!.Code);
        Assert.Empty(_lingo.Sent);
    }

    [Fact]
    public async Task A_text_Lingo_translated_is_asked_of_Lingo_once_per_tenant()
    {
        var dispatcher = Dispatcher();
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var hank = new Member("hank", $"globex-{Guid.NewGuid():N}");
        var first = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Good morning"), ada, Ct)).Value;
        var again = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Good morning"), ada, Ct)).Value;
        var theirs = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), hank.Tenant, "Good morning"), hank, Ct)).Value;
        // One translation for each tenant: a third send would find nothing queued.
        _lingo.AnswersJson(HttpStatusCode.OK, """{"translated_text":"Bonjour","detected_source_lang":"en"}""")
            .AnswersJson(HttpStatusCode.OK, """{"translated_text":"Bonjour","detected_source_lang":"en"}""");

        await dispatcher.SendAsync(new TranslateNote(first.Id, ada.Tenant, "fr"), ada, Ct);
        var cached = await dispatcher.SendAsync(new TranslateNote(again.Id, ada.Tenant, "fr"), ada, Ct);
        await dispatcher.SendAsync(new TranslateNote(theirs.Id, hank.Tenant, "fr"), hank, Ct);

        Assert.Equal(new TranslationView(again.Id, "fr", "Bonjour"), cached.Value);
        Assert.Equal(2, _lingo.Sent.Count);
    }

    [Fact]
    public async Task A_translation_Lingo_refused_is_asked_again()
    {
        var dispatcher = Dispatcher();
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var note = (await dispatcher.SendAsync(new CreateNote(Guid.CreateVersion7(), ada.Tenant, "Hello"), ada, Ct)).Value;
        _lingo.AnswersJson(HttpStatusCode.UnprocessableEntity, """{"code":"unsupported_target","message":"No Klingon."}""")
            .AnswersJson(HttpStatusCode.UnprocessableEntity, """{"code":"unsupported_target","message":"No Klingon."}""");

        await dispatcher.SendAsync(new TranslateNote(note.Id, ada.Tenant, "tl"), ada, Ct);
        var again = await dispatcher.SendAsync(new TranslateNote(note.Id, ada.Tenant, "tl"), ada, Ct);

        Assert.Equal("translation.unsupported", again.Error!.Code);
        Assert.Equal(2, _lingo.Sent.Count);
    }
}
